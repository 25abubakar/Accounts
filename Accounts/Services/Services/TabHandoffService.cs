using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Accounts.Services.Services
{
    /// <summary>
    /// Short-lived single-use proof that an already authenticated browser tab
    /// asked to open another tab. The code is not a refresh token. Redeeming it
    /// mints a new refresh token for the same user and a different cookie name.
    /// </summary>
    public sealed class TabHandoffService
    {
        public const int LifetimeSeconds = 20;
        public const int MaxOutstandingPerUser = 8;
        public const int MaxOutstanding = 500;

        private readonly record struct Entry(string UserId, Guid SessionId, string Proof, DateTime ExpiresOnUtc);

        private readonly ConcurrentDictionary<string, Entry> _entries = new();
        private readonly TimeProvider _clock;

        public TabHandoffService(TimeProvider clock)
        {
            _clock = clock;
        }

        public bool TryCreate(string userId, string? sessionId, string? proof, out string code)
        {
            code = string.Empty;
            if (string.IsNullOrWhiteSpace(userId)) return false;
            if (!Guid.TryParse(sessionId, out var session) || session == Guid.Empty) return false;
            if (!IsProof(proof)) return false;

            Prune();
            var owned = 0;
            foreach (var entry in _entries.Values)
            {
                if (string.Equals(entry.UserId, userId, StringComparison.Ordinal))
                    owned++;
            }

            if (owned >= MaxOutstandingPerUser || _entries.Count >= MaxOutstanding)
                return false;

            code = Base64Url(RandomNumberGenerator.GetBytes(32));
            var expires = _clock.GetUtcNow().UtcDateTime.AddSeconds(LifetimeSeconds);
            return _entries.TryAdd(Hash(code), new Entry(userId, session, proof!, expires));
        }

        public bool TryConsume(string? code, string? sessionId, string? proof, out string userId)
        {
            userId = string.Empty;
            if (string.IsNullOrWhiteSpace(code) || code.Length > 128) return false;
            if (!Guid.TryParse(sessionId, out var session) || session == Guid.Empty) return false;
            if (!IsProof(proof)) return false;

            var hash = Hash(code);
            if (!_entries.TryGetValue(hash, out var current)) return false;
            if (current.ExpiresOnUtc <= _clock.GetUtcNow().UtcDateTime)
            {
                _entries.TryRemove(hash, out _);
                return false;
            }

            // A wrong destination must not burn the real tab's code.
            if (current.SessionId != session || !FixedEquals(current.Proof, proof!)) return false;
            if (!_entries.TryRemove(hash, out var removed)) return false;
            if (removed.SessionId != session || !FixedEquals(removed.Proof, proof!) ||
                removed.ExpiresOnUtc <= _clock.GetUtcNow().UtcDateTime)
                return false;

            userId = removed.UserId;
            return true;
        }

        private static bool IsProof(string? proof) =>
            !string.IsNullOrWhiteSpace(proof) && proof.Length is >= 20 and <= 128;

        private static bool FixedEquals(string left, string right)
        {
            var leftBytes = Encoding.UTF8.GetBytes(left);
            var rightBytes = Encoding.UTF8.GetBytes(right);
            return leftBytes.Length == rightBytes.Length &&
                   CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
        }

        private void Prune()
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            foreach (var pair in _entries)
            {
                if (pair.Value.ExpiresOnUtc <= now)
                    _entries.TryRemove(pair.Key, out _);
            }
        }

        private static string Hash(string code) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));

        private static string Base64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
