using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;

namespace Accounts.Services.Services;

/// <summary>
/// Resolves chat attachment binaries under the API wwwroot layout documented in wwwroot/WWWROOT_LAYOUT.md
/// (uploads/chat for new messages, chat-uploads + App_Data/chat-uploads for legacy).
/// </summary>
internal static partial class ChatAttachmentStorage
{
    private static readonly Regex UploadsChatPath = UploadsChatPathRegex();

    internal static string GetWebRootPath(IWebHostEnvironment environment)
    {
        var wwwroot = environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot");
        if (!Directory.Exists(wwwroot))
        {
            var binCandidate = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "wwwroot"));
            if (Directory.Exists(binCandidate))
                wwwroot = binCandidate;
        }

        Directory.CreateDirectory(wwwroot);
        return Path.GetFullPath(wwwroot);
    }

    internal static IEnumerable<string> GetWebRootCandidates(IWebHostEnvironment environment)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string?[] candidates =
        [
            environment.WebRootPath,
            Path.Combine(environment.ContentRootPath, "wwwroot"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "wwwroot")),
        ];

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            var full = Path.GetFullPath(candidate);
            if (!Directory.Exists(full)) continue;
            if (seen.Add(full))
                yield return full;
        }
    }

    internal static string BuildRelativePath(int tenantId, long conversationId, long messageId, string extension)
    {
        if (string.IsNullOrWhiteSpace(extension)) extension = ".dat";
        if (!extension.StartsWith('.')) extension = "." + extension;
        return $"uploads/chat/{tenantId}/{conversationId}/{messageId}{extension}";
    }

    internal static string GetAbsolutePathForWrite(IWebHostEnvironment environment, string relativePath)
    {
        var normalized = NormalizeRelative(relativePath);
        var webRoot = GetWebRootPath(environment);
        var absolute = Path.GetFullPath(Path.Combine(webRoot, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!absolute.StartsWith(webRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid chat attachment path.");
        return absolute;
    }

    internal static bool TryResolvePhysicalPath(
        IWebHostEnvironment environment,
        string relativePath,
        string? originalFileName,
        out string fullPath)
    {
        fullPath = string.Empty;
        var normalizedUrl = NormalizeRelative(relativePath);
        var normalized = normalizedUrl.Replace('/', Path.DirectorySeparatorChar);

        if (normalizedUrl.StartsWith("uploads/chat/", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var webRoot in GetWebRootCandidates(environment))
            {
                var candidate = Path.GetFullPath(Path.Combine(webRoot, normalized));
                if (!candidate.StartsWith(webRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (File.Exists(candidate))
                {
                    fullPath = candidate;
                    return true;
                }
            }

            if (TryResolveLegacyFromUploadsChat(environment, normalizedUrl, out fullPath))
                return true;

            if (TryFindByStoredFileName(environment, normalizedUrl, originalFileName, out fullPath))
                return true;

            // Last resort: expected location on the canonical web root (for callers that inspect path existence).
            fullPath = GetAbsolutePathForWrite(environment, normalizedUrl);
            return false;
        }

        var appDataRoot = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "App_Data", "chat-uploads"));
        var appDataFile = Path.GetFullPath(Path.Combine(appDataRoot, normalized));
        if (appDataFile.StartsWith(appDataRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(appDataFile))
        {
            fullPath = appDataFile;
            return true;
        }

        foreach (var webRoot in GetWebRootCandidates(environment))
        {
            var legacyRoot = Path.Combine(webRoot, "chat-uploads");
            var legacyFile = Path.GetFullPath(Path.Combine(legacyRoot, normalized));
            if (!legacyFile.StartsWith(Path.GetFullPath(legacyRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue;
            if (File.Exists(legacyFile))
            {
                fullPath = legacyFile;
                return true;
            }
        }

        if (TryFindByStoredFileName(environment, normalizedUrl, originalFileName, out fullPath))
            return true;

        fullPath = appDataFile.StartsWith(appDataRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? appDataFile
            : Path.Combine(GetWebRootPath(environment), "chat-uploads", normalized);
        return false;
    }

    private static bool TryResolveLegacyFromUploadsChat(
        IWebHostEnvironment environment,
        string normalizedUrl,
        out string fullPath)
    {
        fullPath = string.Empty;
        var match = UploadsChatPath.Match(normalizedUrl);
        if (!match.Success) return false;

        var tenant = match.Groups["tenant"].Value;
        var conversation = match.Groups["conversation"].Value;
        var file = match.Groups["file"].Value;
        var legacySegments = new[]
        {
            $"2007/{conversation}/{file}",
            $"{tenant}/{conversation}/{file}",
            $"{conversation}/{file}",
            file,
        };

        foreach (var segment in legacySegments)
        {
            foreach (var webRoot in GetWebRootCandidates(environment))
            {
                var legacyRoot = Path.GetFullPath(Path.Combine(webRoot, "chat-uploads"));
                var candidate = Path.GetFullPath(Path.Combine(legacyRoot, segment.Replace('/', Path.DirectorySeparatorChar)));
                if (!candidate.StartsWith(legacyRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (File.Exists(candidate))
                {
                    fullPath = candidate;
                    return true;
                }
            }

            var appDataRoot = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "App_Data", "chat-uploads"));
            var appDataFile = Path.GetFullPath(Path.Combine(appDataRoot, segment.Replace('/', Path.DirectorySeparatorChar)));
            if (appDataFile.StartsWith(appDataRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(appDataFile))
            {
                fullPath = appDataFile;
                return true;
            }
        }

        return false;
    }

    private static bool TryFindByStoredFileName(
        IWebHostEnvironment environment,
        string normalizedUrl,
        string? originalFileName,
        out string fullPath)
    {
        fullPath = string.Empty;
        var match = UploadsChatPath.Match(normalizedUrl);
        var storedLeaf = match.Success ? match.Groups["file"].Value : Path.GetFileName(normalizedUrl);
        if (string.IsNullOrWhiteSpace(storedLeaf)) return false;

        IEnumerable<string> SearchRoots()
        {
            foreach (var webRoot in GetWebRootCandidates(environment))
            {
                yield return Path.Combine(webRoot, "uploads", "chat");
                yield return Path.Combine(webRoot, "chat-uploads");
            }

            yield return Path.Combine(environment.ContentRootPath, "App_Data", "chat-uploads");
        }

        foreach (var root in SearchRoots())
        {
            if (!Directory.Exists(root)) continue;

            if (match.Success)
            {
                var scoped = Path.Combine(root, match.Groups["tenant"].Value, match.Groups["conversation"].Value, storedLeaf);
                if (File.Exists(scoped))
                {
                    fullPath = scoped;
                    return true;
                }

                scoped = Path.Combine(root, "2007", match.Groups["conversation"].Value, storedLeaf);
                if (File.Exists(scoped))
                {
                    fullPath = scoped;
                    return true;
                }
            }

            foreach (var hit in Directory.EnumerateFiles(root, storedLeaf, SearchOption.AllDirectories))
            {
                fullPath = hit;
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(originalFileName))
        {
            var safeName = Path.GetFileName(originalFileName);
            foreach (var webRoot in GetWebRootCandidates(environment))
            {
                foreach (var sub in new[] { "chat-uploads", Path.Combine("uploads", "chat") })
                {
                    var root = Path.Combine(webRoot, sub);
                    if (!Directory.Exists(root)) continue;
                    foreach (var hit in Directory.EnumerateFiles(root, safeName, SearchOption.AllDirectories))
                    {
                        fullPath = hit;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static string NormalizeRelative(string relativePath) =>
        relativePath.Replace('\\', '/').TrimStart('/');

    [GeneratedRegex(@"^uploads/chat/(?<tenant>\d+)/(?<conversation>\d+)/(?<file>[^/]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex UploadsChatPathRegex();
}