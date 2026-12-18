#nullable enable

using System.Security.Cryptography;
using System.Text;

namespace Modules.Frameworks.BaseMaintenance;

public sealed class InMemoryMaintenanceStore : IMaintenanceStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, MaintenanceRunReport> _runs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MaintenanceDomainProgress> _progress = new(StringComparer.Ordinal);
    private readonly List<MaintenanceBatchOutcome> _batches = new();

    public void SaveRun(MaintenanceRunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (string.IsNullOrWhiteSpace(report.RunId)) throw new ArgumentException("maintenance-run-id-empty");
        lock (_gate) _runs[report.RunId] = report;
    }

    public MaintenanceRunReport? GetRun(string runId)
    {
        lock (_gate) return _runs.TryGetValue(runId, out var report) ? report : null;
    }

    public void SaveDomainProgress(MaintenanceDomainProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (string.IsNullOrWhiteSpace(progress.RunId)) throw new ArgumentException("maintenance-run-id-empty");
        if (string.IsNullOrWhiteSpace(progress.DomainId)) throw new ArgumentException("maintenance-domain-id-empty");
        lock (_gate) _progress[Key(progress.RunId, progress.DomainId)] = progress;
    }

    public MaintenanceDomainProgress? GetDomainProgress(string runId, string domainId)
    {
        lock (_gate) return _progress.TryGetValue(Key(runId, domainId), out var progress) ? progress : null;
    }

    public void SaveBatch(MaintenanceBatchOutcome batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (string.IsNullOrWhiteSpace(batch.RunId)) throw new ArgumentException("maintenance-run-id-empty");
        if (string.IsNullOrWhiteSpace(batch.DomainId)) throw new ArgumentException("maintenance-domain-id-empty");
        lock (_gate) _batches.Add(batch);
    }

    public IReadOnlyList<MaintenanceBatchOutcome> ListBatches(string runId, string? domainId = null)
    {
        lock (_gate)
        {
            return _batches
                .Where(b => string.Equals(b.RunId, runId, StringComparison.Ordinal)
                            && (string.IsNullOrWhiteSpace(domainId) || string.Equals(b.DomainId, domainId, StringComparison.Ordinal)))
                .OrderBy(static b => b.BatchNumber)
                .ToArray();
        }
    }

    public IReadOnlyList<string> RunIds
    {
        get { lock (_gate) return _runs.Keys.ToArray(); }
    }

    private static string Key(string runId, string domainId) => runId + "\u001f" + domainId;
}

public sealed class InMemoryMaintenanceSnapshotStore : IMaintenanceSnapshotStore
{
    private readonly object _gate = new();
    private readonly IMaintenanceClock _clock;
    private readonly Action<MaintenanceSnapshot>? _onRestore;
    private readonly Dictionary<string, MaintenanceSnapshot> _snapshots = new(StringComparer.Ordinal);
    private readonly List<MaintenanceSnapshot> _restored = new();
    private readonly List<string> _discarded = new();
    private int _counter;

    public InMemoryMaintenanceSnapshotStore(IMaintenanceClock? clock = null, Action<MaintenanceSnapshot>? onRestore = null)
    {
        _clock = clock ?? new SystemMaintenanceClock();
        _onRestore = onRestore;
    }

    public IReadOnlyList<MaintenanceSnapshot> Snapshots
    {
        get { lock (_gate) return _snapshots.Values.OrderBy(static s => s.CreatedAtUtc).ToArray(); }
    }

    public IReadOnlyList<MaintenanceSnapshot> Restored
    {
        get { lock (_gate) return _restored.ToArray(); }
    }

    public IReadOnlyList<string> Discarded
    {
        get { lock (_gate) return _discarded.ToArray(); }
    }

    public MaintenanceSnapshot Create(string runId, string label, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(runId)) throw new ArgumentException("maintenance-run-id-empty");
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var id = "snap-" + (++_counter).ToString("D4") + "-" + runId;
            var snapshot = new MaintenanceSnapshot(id, runId, string.IsNullOrWhiteSpace(label) ? "maintenance" : label.Trim(), _clock.UtcNow);
            _snapshots[id] = snapshot;
            return snapshot;
        }
    }

    public void Restore(string snapshotId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(snapshotId)) throw new ArgumentException("maintenance-snapshot-id-empty");
        cancellationToken.ThrowIfCancellationRequested();
        MaintenanceSnapshot snapshot;
        lock (_gate)
        {
            if (!_snapshots.TryGetValue(snapshotId, out snapshot!))
                throw new InvalidOperationException("maintenance-snapshot-not-found:" + snapshotId);
            _restored.Add(snapshot);
        }
        _onRestore?.Invoke(snapshot);
    }

    public void Discard(string snapshotId)
    {
        if (string.IsNullOrWhiteSpace(snapshotId)) throw new ArgumentException("maintenance-snapshot-id-empty");
        lock (_gate)
        {
            if (_snapshots.Remove(snapshotId)) _discarded.Add(snapshotId);
        }
    }
}

public sealed class InMemoryMaintenanceLock : IMaintenanceLock
{
    private readonly object _gate = new();
    private string? _owner;

    public IDisposable? TryAcquire(string runId)
    {
        if (string.IsNullOrWhiteSpace(runId)) throw new ArgumentException("maintenance-run-id-empty");
        lock (_gate)
        {
            if (_owner is not null) return null;
            _owner = runId;
            return new Lease(this, runId);
        }
    }

    public string? CurrentOwner
    {
        get { lock (_gate) return _owner; }
    }

    private void Release(string runId)
    {
        lock (_gate)
        {
            if (string.Equals(_owner, runId, StringComparison.Ordinal)) _owner = null;
        }
    }

    private sealed class Lease : IDisposable
    {
        private InMemoryMaintenanceLock? _owner;
        private readonly string _runId;

        public Lease(InMemoryMaintenanceLock owner, string runId)
        {
            _owner = owner;
            _runId = runId;
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.Release(_runId);
        }
    }
}

public sealed class InMemoryMaintenanceWriterFence : IMaintenanceWriterFence
{
    private readonly object _gate = new();
    private string? _owner;

    public IDisposable? TryAcquire(string runId)
    {
        if (string.IsNullOrWhiteSpace(runId)) throw new ArgumentException("maintenance-run-id-empty");
        lock (_gate)
        {
            if (_owner is not null) return null;
            _owner = runId;
            return new Lease(this, runId);
        }
    }

    public string? CurrentOwner
    {
        get { lock (_gate) return _owner; }
    }

    private void Release(string runId)
    {
        lock (_gate)
        {
            if (string.Equals(_owner, runId, StringComparison.Ordinal)) _owner = null;
        }
    }

    private sealed class Lease : IDisposable
    {
        private InMemoryMaintenanceWriterFence? _owner;
        private readonly string _runId;

        public Lease(InMemoryMaintenanceWriterFence owner, string runId)
        {
            _owner = owner;
            _runId = runId;
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.Release(_runId);
        }
    }
}

public sealed class InMemoryMaintenanceArchiveStore : IMaintenanceArchiveStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, byte[]> _payloads = new(StringComparer.Ordinal);
    private readonly List<MaintenanceArchiveRef> _refs = new();
    private int _counter;

    public IReadOnlyList<MaintenanceArchiveRef> Refs
    {
        get { lock (_gate) return _refs.ToArray(); }
    }

    public MaintenanceArchiveRef Write(
        string runId,
        string domainId,
        int batchNumber,
        string key,
        byte[] payload,
        string contentType = "application/jsonl")
    {
        if (string.IsNullOrWhiteSpace(runId)) throw new ArgumentException("maintenance-run-id-empty");
        if (string.IsNullOrWhiteSpace(domainId)) throw new ArgumentException("maintenance-domain-id-empty");
        if (payload is null) throw new ArgumentNullException(nameof(payload));
        var bytes = payload.ToArray();
        var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var relative = domainId.Trim() + "/" + digest[..2] + "/" + digest + ".jsonl.gz";
        MaintenanceArchiveRef reference;
        lock (_gate)
        {
            _payloads[digest] = bytes;
            var id = "arc-" + (++_counter).ToString("D4");
            reference = new MaintenanceArchiveRef(
                id,
                runId,
                domainId,
                batchNumber,
                string.IsNullOrWhiteSpace(key) ? digest : key,
                digest,
                relative,
                bytes.LongLength,
                bytes.LongLength,
                contentType);
            _refs.Add(reference);
        }
        reference.Validate();
        return reference;
    }

    public bool Verify(MaintenanceArchiveRef reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        lock (_gate)
        {
            return _payloads.TryGetValue(reference.Digest, out var bytes)
                   && string.Equals(
                       Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                       reference.Digest,
                       StringComparison.OrdinalIgnoreCase);
        }
    }

    public byte[]? Read(MaintenanceArchiveRef reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        lock (_gate)
        {
            return _payloads.TryGetValue(reference.Digest, out var bytes) ? bytes.ToArray() : null;
        }
    }

    public IReadOnlyList<MaintenanceArchiveRef> List(string? runId = null, string? domainId = null)
    {
        lock (_gate)
        {
            return _refs
                .Where(r => (string.IsNullOrWhiteSpace(runId) || string.Equals(r.RunId, runId, StringComparison.Ordinal))
                            && (string.IsNullOrWhiteSpace(domainId) || string.Equals(r.DomainId, domainId, StringComparison.Ordinal)))
                .ToArray();
        }
    }
}
