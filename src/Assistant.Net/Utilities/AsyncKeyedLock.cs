namespace Assistant.Net.Utilities;

internal sealed class AsyncKeyedLock<TKey> where TKey : notnull
{
    private readonly Lock _gate = new();
    private readonly Dictionary<TKey, Entry> _entries = new();

    public async ValueTask<IDisposable> AcquireAsync(TKey key)
    {
        Entry entry;
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var existing))
            {
                existing = new Entry();
                _entries.Add(key, existing);
            }

            // A queued caller keeps the same entry alive as the current holder.
            existing.Users++;
            entry = existing;
        }

        try
        {
            await entry.Semaphore.WaitAsync().ConfigureAwait(false);
        }
        catch
        {
            RemoveUser(key, entry);
            throw;
        }

        return new Lease(this, key, entry);
    }

    private void RemoveUser(TKey key, Entry entry)
    {
        lock (_gate)
        {
            if (--entry.Users == 0)
            {
                _entries.Remove(key);
                entry.Semaphore.Dispose();
            }
        }
    }

    private sealed class Entry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int Users { get; set; }
    }

    private sealed class Lease(AsyncKeyedLock<TKey> owner, TKey key, Entry entry) : IDisposable
    {
        private Entry? _entry = entry;

        public void Dispose()
        {
            var held = Interlocked.Exchange(ref _entry, null);
            if (held is null) return;

            held.Semaphore.Release();
            owner.RemoveUser(key, held);
        }
    }
}
