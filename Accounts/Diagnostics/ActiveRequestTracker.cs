using System.Collections.Concurrent;
using System.Diagnostics;

namespace Accounts.Diagnostics;

public sealed class ActiveRequestTracker
{
    private readonly ConcurrentDictionary<string, long> _started = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _alerted = new(StringComparer.Ordinal);
    private int _active;
    private int _logins;
    private int _refreshes;
    private int _overflow;

    public int Active => Volatile.Read(ref _active);
    public int Logins => Volatile.Read(ref _logins);
    public int Refreshes => Volatile.Read(ref _refreshes);
    public int Overflow => Volatile.Read(ref _overflow);

    public void Enter(string correlationId, string kind)
    {
        Interlocked.Increment(ref _active);
        if (kind == "login") Interlocked.Increment(ref _logins);
        else if (kind == "refresh") Interlocked.Increment(ref _refreshes);

        if (string.IsNullOrEmpty(correlationId))
            return;
        if (_started.Count >= 4_000)
        {
            Interlocked.Increment(ref _overflow);
            return;
        }

        _started.TryAdd(correlationId, Stopwatch.GetTimestamp());
    }

    public void Exit(string correlationId, string kind)
    {
        Interlocked.Decrement(ref _active);
        if (kind == "login") Interlocked.Decrement(ref _logins);
        else if (kind == "refresh") Interlocked.Decrement(ref _refreshes);
        if (string.IsNullOrEmpty(correlationId))
            return;
        _started.TryRemove(correlationId, out _);
        _alerted.TryRemove(correlationId, out _);
    }

    public IReadOnlyList<(string CorrelationId, long ElapsedMs)> TakeNewlyOverdue(int thresholdMs)
    {
        var found = new List<(string, long)>(8);
        foreach (var entry in _started)
        {
            var elapsed = (long)Stopwatch.GetElapsedTime(entry.Value).TotalMilliseconds;
            if (elapsed < thresholdMs)
                continue;
            if (!_alerted.TryAdd(entry.Key, 0))
                continue;
            found.Add((entry.Key, elapsed));
            if (found.Count == 50)
                break;
        }

        return found;
    }

    public static string KindFor(PathString path)
    {
        var value = path.Value ?? string.Empty;
        if (value.Equals("/api/auth/login", StringComparison.OrdinalIgnoreCase)) return "login";
        if (value.Equals("/api/auth/refresh", StringComparison.OrdinalIgnoreCase)) return "refresh";
        if (value.Equals("/api/auth/logout", StringComparison.OrdinalIgnoreCase)) return "logout";
        if (value.StartsWith("/api/health", StringComparison.OrdinalIgnoreCase)) return "health";
        return "other";
    }
}
