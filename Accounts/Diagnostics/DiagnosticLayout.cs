namespace Accounts.Diagnostics;

public static class DiagnosticLayout
{
    public const string ProductionRoot = @"D:\LTMS-Diagnostics";

    public static readonly string[] Categories =
    [
        "API-Requests",
        "Authentication",
        "SQL-Performance",
        "Errors",
        "Concurrency",
        "IIS-Health",
        "Alerts"
    ];

    public static string ResolveRoot(DiagnosticOptions options, string contentRoot, string? webRoot)
    {
        _ = contentRoot;
        var configured = string.IsNullOrWhiteSpace(options.Directory) ? ProductionRoot : options.Directory.Trim();
        if (!Path.IsPathRooted(configured))
            configured = DefaultRoot();

        var candidate = Path.GetFullPath(configured);
        if (IsWebExposed(candidate, webRoot))
            candidate = DefaultRoot();

        var drive = Path.GetPathRoot(candidate);
        if (string.IsNullOrEmpty(drive) || !Directory.Exists(drive))
            candidate = DevFallback();

        return candidate;
    }

    public static bool IsWebExposed(string candidate, string? webRoot)
    {
        if (!IsBelow(candidate, webRoot))
            return false;
        var root = Trim(Path.GetFullPath(webRoot!));
        return root.EndsWith("\\wwwroot", StringComparison.OrdinalIgnoreCase)
            || root.Contains("\\wwwroot\\", StringComparison.OrdinalIgnoreCase);
    }

    public static string DefaultRoot()
    {
        if (Directory.Exists(@"D:\"))
            return ProductionRoot;
        return DevFallback();
    }

    public static bool IsProductionRoot(string path)
    {
        return string.Equals(Trim(path), Trim(ProductionRoot), StringComparison.OrdinalIgnoreCase);
    }

    public static string Bucket(DiagnosticEvent evt)
    {
        if (evt.Category is FailureClassifier.SqlTimeout or FailureClassifier.SqlDeadlock or FailureClassifier.SqlConnection)
            return "SQL-Performance";
        if (evt.Kind == "hang" || evt.Category == FailureClassifier.SemaphoreWait)
            return "Concurrency";
        if (evt.Path.StartsWith("/api/auth", StringComparison.OrdinalIgnoreCase)
            || evt.Category is FailureClassifier.Authentication or FailureClassifier.TokenRefresh)
            return "Authentication";
        if (evt.Status >= 500 || (evt.Category.Length > 0 && evt.Confidence == FailureClassifier.Confirmed))
            return "Errors";
        return "API-Requests";
    }

    public static double CpuPercent(double cpuMilliseconds, double wallMilliseconds, int processors)
    {
        if (wallMilliseconds <= 0 || processors <= 0 || cpuMilliseconds <= 0)
            return 0;
        var percent = cpuMilliseconds / (wallMilliseconds * processors) * 100d;
        if (percent > 100)
            return 100;
        return Math.Round(percent, 1);
    }

    public static bool IsIncidentFile(string path)
    {
        var name = Path.GetFileName(path);
        if (name.StartsWith("incident-", StringComparison.OrdinalIgnoreCase))
            return true;
        var parent = Path.GetFileName(Path.GetDirectoryName(path) ?? string.Empty);
        return parent.Equals("Alerts", StringComparison.OrdinalIgnoreCase);
    }

    private static string DevFallback()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local))
            local = Path.GetTempPath();
        return Path.Combine(local, "LTMS-Diagnostics");
    }

    private static bool IsBelow(string candidate, string? parent)
    {
        if (string.IsNullOrWhiteSpace(parent))
            return false;
        var root = Trim(Path.GetFullPath(parent));
        var full = Trim(candidate);
        return full.Equals(root, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static string Trim(string path) => Path.GetFullPath(path).TrimEnd('\\');
}
