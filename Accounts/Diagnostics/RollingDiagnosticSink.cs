using System.Globalization;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Options;

namespace Accounts.Diagnostics;

public sealed record DiagnosticEvent(
    string Kind,
    string CorrelationId,
    string Method,
    string Path,
    int Status,
    long DurationMs,
    long ActionMs,
    long DatabaseMs,
    int DatabaseCommands,
    long ConnectionMs,
    long LockMs,
    string Category,
    string Confidence,
    string Stages,
    string Procedure,
    string Database,
    string Subject,
    int ActiveRequests,
    int ActiveLogins,
    int ActiveRefreshes);

/// <summary>
/// One background reader owns the channel and the JSONL streams.
/// Request threads only enqueue. Retention runs on a timer, not on each event.
/// An abrupt process kill, or an IIS recycle that does not run host shutdown,
/// loses events still in the channel and a line whose write has not returned.
/// A finished write is flushed immediately. StopAsync drains the queue for at most
/// FlushSeconds. Events still queued after that bound are counted as dropped.
/// </summary>
public sealed class RollingDiagnosticSink : BackgroundService, IDiagnosticSink
{
    public const string RetentionLockFile = ".retention.lock";
    public const string IncidentStateFile = "incident-state.json";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly DiagnosticOptions _options;
    private readonly IWebHostEnvironment _environment;
    private readonly ActiveRequestTracker _tracker;
    private readonly ILogger<RollingDiagnosticSink> _logger;
    private readonly Channel<DiagnosticEvent> _channel;
    private readonly Dictionary<string, WriterSlot> _writers = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _io = new(1, 1);
    private readonly SemaphoreSlim _drain = new(1, 1);
    private readonly object _sync = new();
    private int _dropped;
    private int _storageFailures;
    private int _loopRunning;
    private int _inWrite;
    private int _cleanupRunning;
    private long _lastObservedBytes;
    private int _protectedQuotaExceeded;

    public RollingDiagnosticSink(
        IOptions<DiagnosticOptions> options,
        IWebHostEnvironment environment,
        ActiveRequestTracker tracker,
        ILogger<RollingDiagnosticSink> logger)
    {
        _options = options.Value;
        _environment = environment;
        _tracker = tracker;
        _logger = logger;
        var capacity = Math.Clamp(_options.QueueCapacity, 100, 20_000);
        _channel = Channel.CreateBounded<DiagnosticEvent>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
    }

    public int Dropped => Volatile.Read(ref _dropped);
    public int StorageFailures => Volatile.Read(ref _storageFailures);
    public int QueueDepth => _channel.Reader.Count;
    internal long LastObservedBytes => Interlocked.Read(ref _lastObservedBytes);
    internal bool ProtectedQuotaExceeded => Volatile.Read(ref _protectedQuotaExceeded) == 1;

    internal void UseDirectory(string directory) => _options.Directory = directory;

    internal async Task ReleaseWriterAsync()
    {
        await _io.WaitAsync().ConfigureAwait(false);
        try { await DisposeWritersAsync().ConfigureAwait(false); }
        finally { _io.Release(); }
    }

    /// <summary>
    /// Queues an event. The line is not durable until the background writer finishes it.
    /// A full queue, a crash, or a full disk drops the event. TryWrite does not scan the disk.
    /// </summary>
    public void TryWrite(DiagnosticEvent evt)
    {
        if (!_options.Enabled || evt == null)
            return;
        try
        {
            if (!_channel.Writer.TryWrite(evt))
                Interlocked.Increment(ref _dropped);
        }
        catch
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
            return;

        await _drain.WaitAsync(stoppingToken).ConfigureAwait(false);
        Volatile.Write(ref _loopRunning, 1);
        var hangScan = new PeriodicTimer(TimeSpan.FromSeconds(5));
        var retentionTimer = new PeriodicTimer(TimeSpan.FromSeconds(RetentionInterval()));
        var scan = ScanAsync(hangScan, stoppingToken);
        var retention = RetentionLoopAsync(retentionTimer, stoppingToken);
        try
        {
            while (true)
            {
                if (!TryDequeue(out var evt))
                {
                    if (!await _channel.Reader.WaitToReadAsync(stoppingToken).ConfigureAwait(false))
                        break;
                    continue;
                }

                try { await WriteOneAsync(evt).ConfigureAwait(false); }
                finally { FinishWrite(); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            hangScan.Dispose();
            retentionTimer.Dispose();
            try { await scan.ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
            try { await retention.ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
            await DrainBoundedAsync().ConfigureAwait(false);
            await _io.WaitAsync().ConfigureAwait(false);
            try { await DisposeWritersAsync().ConfigureAwait(false); }
            finally { _io.Release(); }
            Volatile.Write(ref _loopRunning, 0);
            _drain.Release();
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _channel.Writer.TryComplete();
        await base.StopAsync(CancellationToken.None).ConfigureAwait(false);
    }

    public async Task FlushAsync()
    {
        if (Volatile.Read(ref _loopRunning) == 1 || !await _drain.WaitAsync(0).ConfigureAwait(false))
        {
            var deadline = Environment.TickCount64 + FlushBoundMs();
            while (!IsIdle() && Environment.TickCount64 < deadline)
                await Task.Delay(1).ConfigureAwait(false);
            await FlushStreamsAsync().ConfigureAwait(false);
            return;
        }

        try
        {
            while (TryDequeue(out var evt))
            {
                try { await WriteOneAsync(evt).ConfigureAwait(false); }
                finally { FinishWrite(); }
            }
            await FlushStreamsAsync().ConfigureAwait(false);
        }
        finally
        {
            _drain.Release();
        }
    }

    internal Task RunRetentionOnceAsync()
    {
        if (Interlocked.CompareExchange(ref _cleanupRunning, 1, 0) != 0)
            return Task.CompletedTask;
        return CleanupAndReleaseAsync();
    }

    private async Task CleanupAndReleaseAsync()
    {
        try { await ApplyRetentionAsync().ConfigureAwait(false); }
        finally { Interlocked.Exchange(ref _cleanupRunning, 0); }
    }

    private async Task ScanAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                foreach (var overdue in _tracker.TakeNewlyOverdue(_options.HangMilliseconds))
                {
                    TryWrite(new DiagnosticEvent(
                        "hang", overdue.CorrelationId, string.Empty, string.Empty, 0,
                        overdue.ElapsedMs, 0, 0, 0, 0, 0,
                        FailureClassifier.HttpTimeout, FailureClassifier.Suspected,
                        string.Empty, string.Empty, string.Empty, string.Empty,
                        _tracker.Active, _tracker.Logins, _tracker.Refreshes));
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private async Task RetentionLoopAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                await RunRetentionOnceAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private async Task WriteOneAsync(DiagnosticEvent evt)
    {
        await _io.WaitAsync().ConfigureAwait(false);
        try { await AppendCoreAsync(evt).ConfigureAwait(false); }
        finally { _io.Release(); }
    }

    private async Task AppendCoreAsync(DiagnosticEvent evt)
    {
        try
        {
            var root = DiagnosticLayout.ResolveRoot(_options, _environment.ContentRootPath, _environment.WebRootPath);
            if (!Directory.Exists(root))
            {
                if (DiagnosticLayout.IsProductionRoot(root))
                    throw new DirectoryNotFoundException("Production diagnostic root has not been created.");
                Directory.CreateDirectory(root);
            }

            var bucket = DiagnosticLayout.Bucket(evt);
            var directory = Path.Combine(root, bucket);
            Directory.CreateDirectory(directory);
            var line = JsonSerializer.Serialize(evt, Json);
            if (!_writers.TryGetValue(bucket, out var slot) || slot.Bytes + line.Length + 2 > Math.Max(256, _options.MaxFileBytes))
            {
                if (slot != null)
                    await slot.Writer.DisposeAsync().ConfigureAwait(false);
                slot = Open(directory);
                _writers[bucket] = slot;
            }

            await slot.Writer.WriteLineAsync(line).ConfigureAwait(false);
            slot.Bytes += line.Length + 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or DirectoryNotFoundException)
        {
            Interlocked.Increment(ref _storageFailures);
            _logger.LogWarning("Diagnostic storage is unavailable ({ExceptionType}). Request processing continues.", ex.GetType().Name);
        }
    }

    private static WriterSlot Open(string directory)
    {
        var name = "ltms-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture) + "-" + Environment.ProcessId + ".jsonl";
        var path = Path.Combine(directory, name);
        var writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            AutoFlush = true
        };
        return new WriterSlot(writer, path, new FileInfo(path).Length);
    }

    private async Task FlushStreamsAsync()
    {
        await _io.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var slot in _writers.Values)
            {
                try { await slot.Writer.FlushAsync().ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    Interlocked.Increment(ref _storageFailures);
                }
            }
        }
        finally { _io.Release(); }
    }

    private async Task DisposeWritersAsync()
    {
        foreach (var slot in _writers.Values)
        {
            try { await slot.Writer.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                Interlocked.Increment(ref _storageFailures);
            }
        }
        _writers.Clear();
    }

    private async Task DrainBoundedAsync()
    {
        var deadline = Environment.TickCount64 + FlushBoundMs();
        while (TryDequeue(out var evt))
        {
            if (Environment.TickCount64 > deadline)
            {
                Interlocked.Increment(ref _dropped);
                FinishWrite();
                while (TryDequeue(out _))
                {
                    Interlocked.Increment(ref _dropped);
                    FinishWrite();
                }
                return;
            }

            try { await WriteOneAsync(evt).ConfigureAwait(false); }
            finally { FinishWrite(); }
        }
    }

    private async Task ApplyRetentionAsync()
    {
        string root;
        try
        {
            root = DiagnosticLayout.ResolveRoot(_options, _environment.ContentRootPath, _environment.WebRootPath);
            if (!Directory.Exists(root))
                return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Interlocked.Increment(ref _storageFailures);
            return;
        }

        FileStream? lease;
        try
        {
            lease = new FileStream(
                Path.Combine(root, RetentionLockFile),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        using (lease)
        {
            string[] openPaths;
            await _io.WaitAsync().ConfigureAwait(false);
            try { openPaths = _writers.Values.Select(slot => slot.Path).ToArray(); }
            finally { _io.Release(); }

            List<CleanupFile> files;
            try { files = ListCleanupFiles(root); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Interlocked.Increment(ref _storageFailures);
                return;
            }

            var retention = TimeSpan.FromDays(Math.Clamp(_options.RetentionDays, 1, 3650));
            var incidentRetention = TimeSpan.FromDays(Math.Clamp(Math.Max(_options.IncidentRetentionDays, _options.RetentionDays), 1, 3650));
            var grace = TimeSpan.FromSeconds(Math.Clamp(_options.ActiveFileGraceSeconds, 1, 3600));
            var now = DateTime.UtcNow;
            var open = new HashSet<string>(openPaths, StringComparer.OrdinalIgnoreCase);
            files.Sort((left, right) => left.WrittenUtc.CompareTo(right.WrittenUtc));

            long total = 0;
            foreach (var file in files)
                total += file.Length;

            foreach (var file in files)
            {
                if (open.Contains(file.Path) || IsProtectedState(file.Path))
                    continue;
                var incident = DiagnosticLayout.IsIncidentFile(file.Path);
                var age = now - file.WrittenUtc;
                var fresh = age < grace;
                var expired = !fresh && (incident ? age > incidentRetention : age > retention);
                var overBudget = !incident && !fresh && total > _options.MaxDirectoryBytes;
                if (!expired && !overBudget)
                    continue;
                if (await IsOpenAsync(file.Path).ConfigureAwait(false))
                    continue;

                try
                {
                    total -= file.Length;
                    File.Delete(file.Path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    total += file.Length;
                    Interlocked.Increment(ref _storageFailures);
                }
            }

            Interlocked.Exchange(ref _lastObservedBytes, total);
            var over = total > _options.MaxDirectoryBytes;
            Volatile.Write(ref _protectedQuotaExceeded, over ? 1 : 0);
            if (over)
            {
                _logger.LogWarning(
                    "Diagnostic storage is {TotalBytes} bytes, above the {BudgetBytes} byte target. Protected incident evidence was not deleted.",
                    total,
                    _options.MaxDirectoryBytes);
            }
        }
    }

    private async Task<bool> IsOpenAsync(string path)
    {
        await _io.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var slot in _writers.Values)
            {
                if (string.Equals(slot.Path, path, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
        finally { _io.Release(); }
    }

    private static List<CleanupFile> ListCleanupFiles(string root)
    {
        var files = new List<CleanupFile>();
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (!CountsTowardQuota(path))
                continue;
            var info = new FileInfo(path);
            files.Add(new CleanupFile(path, info.Length, info.LastWriteTimeUtc));
        }
        return files;
    }

    private static bool CountsTowardQuota(string path)
    {
        var name = Path.GetFileName(path);
        if (name.Equals(RetentionLockFile, StringComparison.OrdinalIgnoreCase))
            return false;
        if (name.Equals(IncidentStateFile, StringComparison.OrdinalIgnoreCase))
            return true;
        if (name.StartsWith(IncidentStateFile + ".bad-", StringComparison.OrdinalIgnoreCase))
            return true;
        return name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsProtectedState(string path)
    {
        var name = Path.GetFileName(path);
        return name.Equals(IncidentStateFile, StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(IncidentStateFile + ".bad-", StringComparison.OrdinalIgnoreCase);
    }

    private bool TryDequeue(out DiagnosticEvent evt)
    {
        lock (_sync)
        {
            if (!_channel.Reader.TryRead(out var read) || read == null)
            {
                evt = null!;
                return false;
            }

            evt = read;
            _inWrite++;
            return true;
        }
    }

    private void FinishWrite()
    {
        lock (_sync) _inWrite--;
    }

    private bool IsIdle()
    {
        lock (_sync) return _channel.Reader.Count == 0 && _inWrite == 0;
    }

    private int RetentionInterval() => Math.Clamp(_options.RetentionIntervalSeconds, 30, 86_400);

    private int FlushBoundMs() => Math.Clamp(_options.FlushSeconds, 1, 30) * 1000;

    private sealed class WriterSlot(StreamWriter writer, string path, long bytes)
    {
        public StreamWriter Writer { get; } = writer;
        public string Path { get; } = path;
        public long Bytes { get; set; } = bytes;
    }

    private readonly record struct CleanupFile(string Path, long Length, DateTime WrittenUtc);
}

public interface IDiagnosticSink
{
    void TryWrite(DiagnosticEvent evt);
    int Dropped { get; }
    int StorageFailures { get; }
}
