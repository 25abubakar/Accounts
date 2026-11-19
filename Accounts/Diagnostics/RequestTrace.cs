using System.Security.Cryptography;
using System.Text;

namespace Accounts.Diagnostics;

public static class SubjectPseudonym
{
    private static readonly byte[] ProcessKey = RandomNumberGenerator.GetBytes(32);

    public static string Format(string? userId, string? configuredKey)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return string.Empty;
        using var hmac = new HMACSHA256(KeyBytes(configuredKey));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(userId));
        return Convert.ToHexString(hash)[..12];
    }

    private static byte[] KeyBytes(string? configuredKey)
    {
        if (!string.IsNullOrWhiteSpace(configuredKey) && configuredKey.Trim().Length >= 16)
            return SHA256.HashData(Encoding.UTF8.GetBytes(configuredKey.Trim()));
        return ProcessKey;
    }
}

public static class RequestTrace
{
    public const string StagesKey = "ltms.stages";
    public const string CategoryKey = "ltms.category";
    public const string ConfidenceKey = "ltms.confidence";
    public const string LockMilliseconds = "ltms.lockMs";

    private static readonly HashSet<string> StageNames = new(StringComparer.Ordinal)
    {
        "password", "scope", "scope-lock", "token", "session", "refresh-lock", "refresh", "logout"
    };

    public static void AddStage(HttpContext? http, string name, long milliseconds)
    {
        if (http == null || !StageNames.Contains(name) || milliseconds < 0)
            return;

        var stages = http.Items[StagesKey] as List<string>;
        if (stages == null)
        {
            stages = new List<string>(8);
            http.Items[StagesKey] = stages;
        }

        if (stages.Count >= 12)
            return;
        stages.Add(name + ":" + milliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));

        if (name is "scope-lock" or "refresh-lock")
        {
            var total = (long)(http.Items[LockMilliseconds] ?? 0L);
            http.Items[LockMilliseconds] = total + milliseconds;
            if (milliseconds >= 1_000)
                Suspect(http, FailureClassifier.SemaphoreWait);
        }
    }

    public static void Confirm(HttpContext? http, string category)
    {
        if (http == null)
            return;
        http.Items[CategoryKey] = category;
        http.Items[ConfidenceKey] = FailureClassifier.Confirmed;
    }

    public static void Suspect(HttpContext? http, string category)
    {
        if (http == null || http.Items[ConfidenceKey] as string == FailureClassifier.Confirmed)
            return;
        http.Items[CategoryKey] = category;
        http.Items[ConfidenceKey] = FailureClassifier.Suspected;
    }

    public static string FormatStages(HttpContext http)
    {
        var stages = http.Items[StagesKey] as IReadOnlyList<string>;
        if (stages == null || stages.Count == 0)
            return string.Empty;
        return string.Join(",", stages);
    }

    public static string Subject(string? userId, string? key = null) => SubjectPseudonym.Format(userId, key);
}
