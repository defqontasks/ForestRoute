namespace ForestRoute.Core.Temperatures;

/// <summary>One service per app session; only the visible page requests samples.</summary>
public sealed class TemperatureService : IAsyncDisposable
{
    private readonly SourceReader[] _readers;
    private readonly SensorTracker _tracker = new();
    private readonly Func<Task<TemperatureEnvironment>> _probe;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Task<TemperatureEnvironment>? _environmentTask;
    private TemperatureEnvironment? _environment;
    private bool _active, _disposed;
    private int _generation;
    public TemperatureSnapshot? Latest { get; private set; }
    public bool IsActive => _active;
    public static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(2);

    public TemperatureService(IEnumerable<ITemperatureSource> sources, Func<Task<TemperatureEnvironment>> probe,
        TimeSpan? sourceTimeout = null, TimeSpan? retryDelay = null)
    {
        _probe = probe;
        _readers = sources.Select(s => new SourceReader(s, sourceTimeout ?? TimeSpan.FromSeconds(3), retryDelay ?? TimeSpan.FromSeconds(30))).ToArray();
    }

    public void SetActive(bool active) { if (_active != active) { _active = active; _generation++; } }

    public async Task<TemperatureSnapshot?> SampleAsync()
    {
        if (_disposed || !_active || !await _gate.WaitAsync(0).ConfigureAwait(false)) return Latest;
        int generation = _generation;
        try
        {
            if (_environment is null)
            {
                _environmentTask ??= Task.Run(_probe);
                try { _environment = await _environmentTask.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                { _environment = new(false, false, null, "Hardware environment could not be checked: " + ex.Message); }
            }
            // A known guest must not open LHM or manufacture a temperature from virtual counters.
            var sources = _environment.IsVirtualMachine
                ? _readers.Select(r => new SourceSnapshot(r.Name, [], SensorAvailability.VirtualMachine, TemperatureMessages.VirtualMachine)).ToArray()
                : await Task.WhenAll(_readers.Select(r => r.ReadAsync())).ConfigureAwait(false);
            if (_disposed || !_active || generation != _generation) return Latest;
            var now = DateTimeOffset.UtcNow;
            Latest = TemperatureMessages.Create(now, _tracker.Sample(TemperatureMerger.Merge(sources), now), sources, _environment);
            return Latest;
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true; SetActive(false);
        // Native calls cannot safely be aborted. Cleanup is queued AFTER an outstanding call;
        // a broken driver never holds the UI/exit indefinitely or starts another worker.
        await Task.WhenAll(_readers.Select(r => r.CloseAsync())).ConfigureAwait(false);
    }

    private sealed class SourceReader(ITemperatureSource source, TimeSpan timeout, TimeSpan retryDelay)
    {
        private Task<SourceSnapshot>? _pending;
        private DateTimeOffset _retryAt;
        private SourceSnapshot? _failure;
        private bool _closed;
        public string Name => source.Name;

        public async Task<SourceSnapshot> ReadAsync()
        {
            if (_closed) return new(Name, [], SensorAvailability.NotPresent, "Sensor source is closed.");
            if (_failure is not null && (DateTimeOffset.UtcNow < _retryAt || _pending is { IsCompleted: false })) return _failure;
            // Observe a late fault, but discard late values rather than labelling them current.
            if (_pending is { IsCompleted: true }) { _ = _pending.Exception; _pending = null; }
            _pending = Task.Run(source.ReadAsync);
            try
            {
                var result = await _pending.WaitAsync(timeout).ConfigureAwait(false);
                _pending = null;
                var valid = result.Sensors.Where(SensorValidation.IsValid).ToArray();
                result = result with { Name = Name, Sensors = valid };
                if (valid.Length == 0 && result.Availability == SensorAvailability.Available)
                    result = result with { Availability = SensorAvailability.NotPresent, Reason = "No valid sensor readings were reported." };
                _failure = result.Availability == SensorAvailability.Error ? result : null;
                if (_failure is not null) _retryAt = DateTimeOffset.UtcNow + retryDelay;
                return result;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _retryAt = DateTimeOffset.UtcNow + retryDelay;
                return _failure = new(Name, [], ex is UnauthorizedAccessException ? SensorAvailability.NeedsAdministrator : SensorAvailability.Error,
                    ex is TimeoutException ? "Sensor source timed out; waiting before retrying." : ex.Message);
            }
        }

        public async Task CloseAsync()
        {
            _closed = true;
            var pending = _pending;
            var cleanup = Task.Run(async () =>
            {
                try { if (pending is not null) await pending.ConfigureAwait(false); } catch { /* observed */ }
                try
                {
                    if (source is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                    else if (source is IDisposable disposable) disposable.Dispose();
                }
                catch { /* Device removal must not crash shutdown. */ }
            });
            await Task.WhenAny(cleanup, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
        }
    }
}
