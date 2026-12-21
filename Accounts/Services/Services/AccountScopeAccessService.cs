using System.Collections.Concurrent;
using System.Diagnostics;
using Accounts.Concurrency;
using Accounts.Data;
using Accounts.Diagnostics;
using Accounts.Services.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;

namespace Accounts.Services.Services
{
    public sealed class AccountScopeAccessService : IAccountScopeAccessService
    {
        /// <summary>
        /// Cache, lock wait, stored procedure, EF fallback, and ancestor checks
        /// share this budget. A caller that exceeds it is denied. A cancelled HTTP
        /// request is not cached and is not turned into a denial.
        /// </summary>
        internal static readonly TimeSpan ValidationBudget = TimeSpan.FromSeconds(5);

        private static int _abandonedValidations;
        internal static int AbandonedValidations => Volatile.Read(ref _abandonedValidations);
        internal static void ResetAbandonedValidations() => Interlocked.Exchange(ref _abandonedValidations, 0);

        private static readonly KeyedSingleFlight ValidationGates = new();
        private static readonly ConcurrentDictionary<string, byte> CachedUserIds = new(StringComparer.Ordinal);

        private readonly ApplicationDbContext _db;
        private readonly ILogger<AccountScopeAccessService> _logger;
        private readonly IMemoryCache _cache;
        private readonly IHttpContextAccessor _http;
        private readonly TimeSpan _allowedCacheTtl;

        public AccountScopeAccessService(
            ApplicationDbContext db,
            ILogger<AccountScopeAccessService> logger,
            IMemoryCache cache,
            IConfiguration configuration,
            IHttpContextAccessor http)
        {
            _db = db;
            _logger = logger;
            _cache = cache;
            _http = http;
            var seconds = configuration.GetValue("Performance:AccountScopeCacheSeconds", 60);
            _allowedCacheTtl = TimeSpan.FromSeconds(Math.Clamp(seconds, 5, 300));
        }

        public async Task<AccountScopeAccessResult> ValidateAsync(
            string userId, CancellationToken cancellationToken = default)
        {
            var cacheKey = CacheKey(userId);
            if (TryGetCached(cacheKey, out var cached))
                return cached;

            // Page loads fire many API calls at once. Without this gate every
            // call misses the cache together and runs the same SQL. The budget
            // covers the lock wait, the procedure, the EF fallback, and the
            // ancestor query. SqlClient does not stop a pre-login handshake when
            // this token fires, so the connection timeout is tightened as well.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            budget.CancelAfter(ValidationBudget);
            var total = Stopwatch.StartNew();
            var originalConnection = TightenSqlConnect();
            try
            {
                var wait = Stopwatch.StartNew();
                using var gate = await ValidationGates.AcquireAsync(userId, budget.Token);
                wait.Stop();
                RequestTrace.AddStage(_http.HttpContext, "scope-lock", wait.ElapsedMilliseconds);
                if (TryGetCached(cacheKey, out cached))
                    return cached;

                // OpenAsync can block a thread for the whole handshake and ignore
                // the cancellation token until Connect Timeout. The timer runs
                // first. When it wins, the connection is closed so that blocked
                // open unwinds, and this method waits for that unwind before it
                // returns. The request does not keep a background SQL attempt.
                var delay = Task.Delay(ValidationBudget, cancellationToken);
                var pending = Task.Run(() => ValidateCoreAsync(userId, budget.Token), CancellationToken.None);
                var finished = await Task.WhenAny(pending, delay);
                if (finished != pending)
                {
                    AbortSqlConnection();
                    try
                    {
                        await pending.WaitAsync(TimeSpan.FromSeconds(8));
                    }
                    catch (Exception)
                    {
                    }

                    if (!pending.IsCompleted)
                    {
                        Interlocked.Increment(ref _abandonedValidations);
                        Observe(pending);
                    }

                    if (cancellationToken.IsCancellationRequested)
                        throw new OperationCanceledException(cancellationToken);
                    throw new OperationCanceledException(budget.Token);
                }

                Observe(delay);
                var result = await pending;
                Remember(userId, cacheKey, result);
                return result;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning(
                    "Account scope validation timed out for user {UserId} after {BudgetMs}ms",
                    userId,
                    (int)ValidationBudget.TotalMilliseconds);
                return AccountScopeAccessResult.TransientDenied(
                    "Account access could not be verified in time. Please try again.");
            }
            catch (Exception exception) when (exception is SqlException or TimeoutException)
            {
                _logger.LogWarning(exception, "Account scope validation failed for user {UserId}", userId);
                return AccountScopeAccessResult.TransientDenied(
                    "Account access could not be verified. Try again.");
            }
            finally
            {
                total.Stop();
                RequestTrace.AddStage(_http.HttpContext, "scope-total", total.ElapsedMilliseconds);
                RestoreSqlConnect(originalConnection);
            }
        }

        private void AbortSqlConnection()
        {
            try
            {
                var connection = _db.Database.GetDbConnection();
                connection.Close();
            }
            catch (Exception exception)
            {
                _logger.LogDebug(exception, "Account-scope connection close did not complete.");
            }
        }

        private static void Observe(Task pending) =>
            _ = pending.ContinueWith(
                task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);

        private void Remember(string userId, string cacheKey, AccountScopeAccessResult result)
        {
            if (!result.IsAllowed && result.Code == AccountScopeAccessResult.ScopeCheckTimeoutCode)
                return;

            _cache.Set(cacheKey, result, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = result.IsAllowed
                    ? _allowedCacheTtl
                    : TimeSpan.FromSeconds(2),
                Size = 1
            });
            CachedUserIds.TryAdd(userId, 0);
        }

        private string? TightenSqlConnect()
        {
            var connection = _db.Database.GetDbConnection();
            if (connection is not SqlConnection sql || sql.State != System.Data.ConnectionState.Closed)
                return null;

            // Reading SqlConnection.ConnectionString drops the password unless
            // Persist Security Info is set. Writing that value back makes the
            // next Open attempt log in with an empty password.
            var configured = _db.Database.GetConnectionString();
            if (string.IsNullOrWhiteSpace(configured))
                return null;

            var bounded = BoundSqlConnectTimeout(configured, (int)ValidationBudget.TotalSeconds);
            if (string.Equals(bounded, configured, StringComparison.Ordinal))
                return null;

            sql.ConnectionString = bounded;
            return configured;
        }

        internal static string BoundSqlConnectTimeout(string connectionString, int budgetSeconds)
        {
            var builder = new SqlConnectionStringBuilder(connectionString);
            var seconds = Math.Max(1, budgetSeconds - 1);
            if (builder.ConnectTimeout <= seconds && builder.ConnectRetryCount == 0)
                return connectionString;

            builder.ConnectTimeout = Math.Min(builder.ConnectTimeout, seconds);
            builder.ConnectRetryCount = 0;
            builder.ConnectRetryInterval = 1;
            return builder.ConnectionString;
        }

        private void RestoreSqlConnect(string? original)
        {
            if (original == null)
                return;
            var connection = _db.Database.GetDbConnection();
            if (connection is SqlConnection sql && sql.State == System.Data.ConnectionState.Closed)
                sql.ConnectionString = original;
        }

        internal bool IsCached(string userId) => TryGetCached(CacheKey(userId), out _);

        public void InvalidateUser(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
                return;
            _cache.Remove(CacheKey(userId));
            CachedUserIds.TryRemove(userId, out _);
        }

        public void InvalidateAll()
        {
            foreach (var userId in CachedUserIds.Keys)
                _cache.Remove(CacheKey(userId));
            CachedUserIds.Clear();
        }

        private static string CacheKey(string userId) => $"account-scope:{userId}";

        private bool TryGetCached(string cacheKey, out AccountScopeAccessResult cached)
        {
            if (_cache.TryGetValue(cacheKey, out AccountScopeAccessResult? value) && value != null)
            {
                cached = value;
                return true;
            }

            cached = null!;
            return false;
        }

        private async Task<AccountScopeAccessResult> ValidateCoreAsync(
            string userId, CancellationToken cancellationToken)
        {
            var principal = _http.HttpContext?.User;
            if (principal != null && TenantPermissionService.IsSuperAdmin(principal))
                return AccountScopeAccessResult.Allowed();

            if (_db.Database.IsSqlServer())
            {
                var procedure = await TryStoredProcedureAsync(userId, cancellationToken);
                if (procedure != null)
                    return procedure;
            }

            try
            {
            var user = await _db.Users.AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new
                {
                    u.IsSuperAdmin,
                    u.IsTenantAdmin,
                    u.TenantId,
                    u.LockoutEnabled,
                    u.LockoutEnd
                })
                .SingleOrDefaultAsync(cancellationToken);

            if (user == null)
                return AccountScopeAccessResult.Denied("This account no longer exists.");

            if (user.IsSuperAdmin)
                return AccountScopeAccessResult.Allowed();

            if (!user.IsTenantAdmin && user.LockoutEnabled && user.LockoutEnd.HasValue && user.LockoutEnd > DateTimeOffset.UtcNow)
                return AccountScopeAccessResult.Denied("This account is disabled or locked.");

            if (!user.TenantId.HasValue)
                return AccountScopeAccessResult.Denied("This account is not assigned to an active tenant.");

            var tenant = await _db.Tenants.AsNoTracking()
                .Where(t => t.Id == user.TenantId.Value)
                .Select(t => new
                {
                    t.IsActive,
                    TenantOrganizationTreeId = (int?)t.OrganizationTreeId
                })
                .SingleOrDefaultAsync(cancellationToken);

            if (tenant == null || tenant.IsActive != true ||
                !tenant.TenantOrganizationTreeId.HasValue)
                return AccountScopeAccessResult.Denied("Your tenant is currently disabled. Contact your administrator.");

            var person = await _db.Persons.IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.IdentityUserId == userId)
                .OrderByDescending(p => p.CreatedDate)
                .Select(p => new
                {
                    PersonIsActive = (bool?)p.IsActive,
                    EmployeeOrganizationId = p.Staff != null && p.Staff.Vacancy != null
                        ? (int?)p.Staff.Vacancy.OrganizationId
                        : null
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (!user.IsTenantAdmin && person?.PersonIsActive == false)
                return AccountScopeAccessResult.Denied("Your staff account is inactive. Contact your administrator.");

            try
            {
                var blocked = await FindInactiveAncestorAsync(
                    tenant.TenantOrganizationTreeId,
                    person?.EmployeeOrganizationId,
                    cancellationToken);
                if (blocked != null)
                    return blocked;
            }
            catch (SqlException exception) when (cancellationToken.IsCancellationRequested || IsUnavailable(exception))
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(
                        "Account-scope validation was cancelled because the HTTP request ended.",
                        exception,
                        cancellationToken);
                }

                return AccountScopeAccessResult.Denied("Account access could not be verified. Try again.");
            }
            catch (SqlException exception) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(exception, "Ancestor-chain query failed; walking organization parents one node at a time.");
                var tenantChain = await WalkAncestorsAsync(tenant.TenantOrganizationTreeId, cancellationToken);
                if (tenantChain != null)
                    return tenantChain;
                var employeeChain = await WalkAncestorsAsync(person?.EmployeeOrganizationId, cancellationToken);
                if (employeeChain != null)
                    return employeeChain;
            }

            return AccountScopeAccessResult.Allowed();
            }
            catch (SqlException exception) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(
                    "Account-scope validation was cancelled because the HTTP request ended.",
                    exception,
                    cancellationToken);
            }
            catch (Exception exception) when (exception is SqlException or TimeoutException)
            {
                return AccountScopeAccessResult.Denied("Account access could not be verified. Try again.");
            }
        }

        private async Task<AccountScopeAccessResult?> TryStoredProcedureAsync(
            string userId, CancellationToken cancellationToken)
        {
            var connection = _db.Database.GetDbConnection();
            var openedHere = connection.State != System.Data.ConnectionState.Open;
            try
            {
                if (openedHere)
                {
                    TightenSqlConnect();
                    await connection.OpenAsync(cancellationToken);
                }
                await using var command = connection.CreateCommand();
                command.CommandText = "dbo.usp_AccountScope_ValidateAccess";
                command.CommandType = System.Data.CommandType.StoredProcedure;
                command.CommandTimeout = Math.Max(1, (int)ValidationBudget.TotalSeconds - 1);
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@UserId";
                parameter.Value = userId;
                command.Parameters.Add(parameter);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                    return AccountScopeAccessResult.Denied("Unable to validate this account. Contact your administrator.");
                var allowed = !reader.IsDBNull(0) && reader.GetBoolean(0);
                var code = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                var message = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
                return allowed
                    ? AccountScopeAccessResult.Allowed()
                    : new AccountScopeAccessResult(
                        false,
                        string.IsNullOrWhiteSpace(code) ? "ACCOUNT_SCOPE_DISABLED" : code,
                        string.IsNullOrWhiteSpace(message) ? "This account is disabled or locked." : message);
            }
            catch (SqlException exception) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(
                    "Account-scope validation was cancelled because the HTTP request ended.",
                    exception,
                    cancellationToken);
            }
            catch (SqlException exception) when (exception.Number is 2812 or 208)
            {
                _logger.LogWarning(
                    "Account-scope procedure is unavailable (number {SqlNumber}); using the EF validation path.",
                    exception.Number);
                return null;
            }
            catch (Exception exception) when (exception is SqlException or TimeoutException)
            {
                if (exception is SqlException sql)
                    _logger.LogWarning(sql, "Account-scope SQL call failed with number {SqlNumber}.", sql.Number);
                else
                    _logger.LogWarning(exception, "Account-scope SQL call timed out.");
                return AccountScopeAccessResult.Denied("Account access could not be verified. Try again.");
            }
            finally
            {
                if (openedHere && connection.State == System.Data.ConnectionState.Open)
                    await connection.CloseAsync();
            }
        }

        private static bool IsUnavailable(SqlException exception) =>
            exception.Number is -2 or -1 or 2 or 53 or 64 or 233 or 258 or 10053 or 10054 or 10060 or 4060 or 18456;

        private async Task<AccountScopeAccessResult?> FindInactiveAncestorAsync(
            int? tenantNodeId,
            int? employeeNodeId,
            CancellationToken cancellationToken)
        {
            if (!tenantNodeId.HasValue && !employeeNodeId.HasValue)
                return null;

            var connection = _db.Database.GetDbConnection();
            var openedHere = connection.State != System.Data.ConnectionState.Open;
            if (openedHere)
                await connection.OpenAsync(cancellationToken);
            try
            {
                await using var command = connection.CreateCommand();
                command.CommandText =
                    """
                    ;WITH Seed AS (
                        SELECT @TenantNodeId AS Id WHERE @TenantNodeId IS NOT NULL
                        UNION
                        SELECT @EmployeeNodeId WHERE @EmployeeNodeId IS NOT NULL
                    ),
                    Ancestors AS (
                        SELECT node.Id, node.ParentId, node.IsActive, node.Name, node.Label, 0 AS Depth
                        FROM dbo.OrganizationTree AS node
                        INNER JOIN Seed AS seed ON seed.Id = node.Id
                        UNION ALL
                        SELECT parent.Id, parent.ParentId, parent.IsActive, parent.Name, parent.Label, child.Depth + 1
                        FROM dbo.OrganizationTree AS parent
                        INNER JOIN Ancestors AS child ON child.ParentId = parent.Id
                        WHERE child.Depth < 100
                    )
                    SELECT TOP (1) Name, Label
                    FROM Ancestors
                    WHERE ISNULL(IsActive, 0) = 0
                    ORDER BY Id
                    OPTION (MAXRECURSION 100);
                    """;
                var tenantParameter = command.CreateParameter();
                tenantParameter.ParameterName = "@TenantNodeId";
                tenantParameter.Value = tenantNodeId.HasValue ? tenantNodeId.Value : DBNull.Value;
                command.Parameters.Add(tenantParameter);
                var employeeParameter = command.CreateParameter();
                employeeParameter.ParameterName = "@EmployeeNodeId";
                employeeParameter.Value = employeeNodeId.HasValue ? employeeNodeId.Value : DBNull.Value;
                command.Parameters.Add(employeeParameter);

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                    return null;
                var name = reader.GetString(0);
                var label = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                return AccountScopeAccessResult.Denied(
                    $"Access is disabled for {name} ({label}). Contact your administrator.");
            }
            finally
            {
                if (openedHere)
                    await connection.CloseAsync();
            }
        }

        private async Task<AccountScopeAccessResult?> WalkAncestorsAsync(
            int? startId, CancellationToken cancellationToken)
        {
            var currentId = startId;
            var visited = new HashSet<int>();
            while (currentId.HasValue && visited.Add(currentId.Value))
            {
                var node = await _db.OrganizationTree.AsNoTracking()
                    .Where(n => n.Id == currentId.Value)
                    .Select(n => new OrganizationAccessNode
                    {
                        Id = n.Id,
                        ParentId = n.ParentId,
                        IsActive = n.IsActive,
                        Name = n.Name,
                        Label = n.Label
                    })
                    .FirstOrDefaultAsync(cancellationToken);
                if (node == null)
                    break;
                if (!node.IsActive)
                    return AccountScopeAccessResult.Denied(
                        $"Access is disabled for {node.Name} ({node.Label}). Contact your administrator.");
                currentId = node.ParentId;
            }

            return null;
        }

        private sealed class OrganizationAccessNode
        {
            public int Id { get; set; }
            public int? ParentId { get; set; }
            public bool IsActive { get; set; }
            public string Name { get; set; } = string.Empty;
            public string Label { get; set; } = string.Empty;
        }

        private sealed class AccountScopeValidationRow
        {
            public bool IsAllowed { get; set; }
            public string Code { get; set; } = string.Empty;
            public string Message { get; set; } = string.Empty;
        }
    }
}
