using System.Collections.Concurrent;

namespace Accounts.Concurrency;

/// <summary>
/// One-at-a-time execution per key. Different keys run together.
/// A key is removed only after its waiter count reaches zero, and the semaphore is left
/// undisposed so a caller that already holds the instance cannot use a disposed lock.
/// </summary>
internal sealed class KeyedSingleFlight
{
    internal sealed class Slot
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public int Waiters;
    }

    private readonly ConcurrentDictionary<string, Slot> _slots = new(StringComparer.Ordinal);

    public int TrackedKeyCount => _slots.Count;

    public async Task<Releaser> AcquireAsync(string key, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            var slot = _slots.GetOrAdd(key, _ => new Slot());
            var claimed = false;
            lock (slot)
            {
                if (_slots.TryGetValue(key, out var current) && ReferenceEquals(current, slot))
                {
                    slot.Waiters++;
                    claimed = true;
                }
            }

            if (!claimed)
                continue;

            try
            {
                await slot.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                return new Releaser(this, key, slot);
            }
            catch
            {
                Abandon(key, slot);
                throw;
            }
        }
    }

    private void Release(string key, Slot slot)
    {
        slot.Gate.Release();
        Abandon(key, slot);
    }

    private void Abandon(string key, Slot slot)
    {
        lock (slot)
        {
            slot.Waiters--;
            if (slot.Waiters == 0)
                _slots.TryRemove(new KeyValuePair<string, Slot>(key, slot));
        }
    }

    internal readonly struct Releaser : IDisposable
    {
        private readonly KeyedSingleFlight _owner;
        private readonly string _key;
        private readonly Slot _slot;

        internal Releaser(KeyedSingleFlight owner, string key, Slot slot)
        {
            _owner = owner;
            _key = key;
            _slot = slot;
        }

        public void Dispose() => _owner.Release(_key, _slot);
    }
}
