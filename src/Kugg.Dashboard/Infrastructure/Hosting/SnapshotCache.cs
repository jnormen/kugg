namespace Kugg.Dashboard.Infrastructure.Hosting;

/// <summary>Coalesce requests for the same visible data. Never hold the cache lock while reading boards.</summary>
internal sealed class SnapshotCache
{
    private const int MaxScopes = 32;
    private const int Budget = 32 * 1024 * 1024;
    private readonly Lock _gate = new();
    private readonly List<Slot> _recent = [];
    private long _revision = -1;

    internal sealed class Slot(IReadOnlySet<string>? scope, string content)
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public long Created { get; set; }
        public WeakReference<byte[]>? Bytes { get; set; }
        public byte[]? Retained { get; set; }
        /// <summary>What the bytes were made from, for content that is checked against its source instead of its age.</summary>
        public string? Version { get; set; }

        public bool Matches(IReadOnlySet<string>? requested, string requestedContent) => content == requestedContent &&
            (scope == null ? requested == null : requested != null && scope.SetEquals(requested));
    }

    internal Slot For(long revision, IReadOnlySet<string>? scope, string content = "")
    {
        lock (_gate)
        {
            if (revision < _revision) return new(scope, content);
            if (revision > _revision)
            {
                _recent.Clear();
                _revision = revision;
            }
            for (var i = 0; i < _recent.Count; i++)
            {
                var slot = _recent[i];
                if (!slot.Matches(scope, content)) continue;
                if (i > 0)
                {
                    _recent.RemoveAt(i);
                    _recent.Insert(0, slot);
                }
                return slot;
            }
            if (_recent.Count == MaxScopes) _recent.RemoveAt(MaxScopes - 1);
            var created = new Slot(scope, content);
            _recent.Insert(0, created);
            return created;
        }
    }

    // Only the most recent scopes fitting the shared budget hold strong references.
    // Other responses can still be reused while a client is receiving them.
    internal void Publish(Slot slot, byte[] bytes)
    {
        slot.Bytes = new(bytes);
        lock (_gate)
        {
            if (!_recent.Contains(slot)) return;
            slot.Retained = bytes;
            var remaining = Budget;
            foreach (var item in _recent)
            {
                if (item.Retained == null) continue;
                if (item.Retained.Length > remaining) item.Retained = null;
                else remaining -= item.Retained.Length;
            }
        }
    }
}
