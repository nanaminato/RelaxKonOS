namespace RelaxKonOS.Client.Services;

/// <summary>One view's read slots. Begin, invalidation and publication run on the same UI dispatcher.</summary>
internal sealed class ObservationRequestCoordinator : IDisposable
{
    private readonly Dictionary<string, Ticket> _slots = new(StringComparer.Ordinal);
    private bool _disposed;

    public Ticket Begin(string key, CancellationToken lifetime)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lifetime.ThrowIfCancellationRequested();
        var next = new Ticket(this, key, lifetime);
        _slots.TryGetValue(key, out var previous);
        _slots[key] = next;
        previous?.Cancel();
        return next;
    }

    public void Invalidate()
    {
        var previous = _slots.Values.ToArray();
        _slots.Clear();
        foreach (var ticket in previous) ticket.Cancel();
    }

    public void Dispose()
    {
        _disposed = true;
        Invalidate();
    }

    internal sealed class Ticket : IDisposable
    {
        private readonly ObservationRequestCoordinator _owner;
        private readonly string _key;
        private readonly CancellationTokenSource _source;
        public CancellationToken Token { get; }

        internal Ticket(ObservationRequestCoordinator owner, string key, CancellationToken lifetime)
        {
            _owner = owner;
            _key = key;
            _source = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            Token = _source.Token;
        }

        public bool IsCurrent => !Token.IsCancellationRequested && _owner._slots.GetValueOrDefault(_key) == this;

        internal void Cancel()
        {
            if (!Token.IsCancellationRequested) _source.Cancel();
        }

        public void Dispose()
        {
            if (_owner._slots.GetValueOrDefault(_key) == this) _owner._slots.Remove(_key);
            _source.Dispose();
        }
    }
}
