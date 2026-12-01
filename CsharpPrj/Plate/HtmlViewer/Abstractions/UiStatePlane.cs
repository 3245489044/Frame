#nullable enable

using System;
using System.Collections.Generic;
using System.Text.Json;

namespace UiBackend.Abstractions;

/// <summary>UI 状态面分区受控词（C2-D1 五分区）。</summary>
public enum UiStatePartitionKind
{
    /// <summary>页面声明标量槽 + 框架输入通道。</summary>
    Page = 0,

    /// <summary>导航选择（slot → 选中键）。</summary>
    Selection = 1,

    /// <summary>内容选择（facet → 键集）。</summary>
    TextSelection = 2,

    /// <summary>浮层（只读投影，源自 page 标量 <c>overlay</c>）。</summary>
    Overlay = 3,

    /// <summary>交互态（只读投影，源自 page 标量 <c>control</c>）。</summary>
    Control = 4,
}

/// <summary>
/// 写入上下文：<b>WriterId 必填</b>——没有写者的写入无法归因，冲突事后不可查。
/// </summary>
public readonly record struct UiWriteContext
{
    public UiWriteContext(string writerId, UiStatePartitionKind partition)
    {
        if (string.IsNullOrWhiteSpace(writerId))
            throw new ArgumentException("写入必须携带 WriterId（冲突归因依赖它）。", nameof(writerId));
        WriterId = writerId;
        Partition = partition;
    }

    /// <summary>写入者标识（稳定、可检索；不得含时间戳等易变值）。</summary>
    public string WriterId { get; }

    /// <summary>目标分区。</summary>
    public UiStatePartitionKind Partition { get; }
}

/// <summary>
/// 一次槽写入的留痕（append-only）：<see cref="OldValue"/> 使「后写胜出」事后可查，
/// <see cref="Conflict"/> 标记「值相同但写者不同」的覆盖，<see cref="NoOp"/> 标记版本未推进的写。
/// </summary>
public sealed record UiSlotChange(
    string Partition,
    string Slot,
    string? OldValue,
    string? NewValue,
    string WriterId,
    string? SupersededWriterId,
    bool Conflict,
    bool NoOp,
    long Version,
    long Sequence);

/// <summary>只读分区视图。</summary>
public interface IUiStatePartition
{
    /// <summary>分区受控词。</summary>
    UiStatePartitionKind Kind { get; }

    /// <summary>分区累计「值真正变化」的次数（排序/观测用；非单槽版本）。</summary>
    long Version { get; }

    /// <summary>读取槽值；未置位 / 清空 ⇒ <c>false</c>。</summary>
    bool TryRead(string slot, out string? value);
}

/// <summary>可写分区视图（overlay/control 不实现本接口 = 只读投影）。</summary>
public interface IUiWritablePartition : IUiStatePartition
{
    /// <summary>写入槽值；<paramref name="value"/> 为空白 ⇒ 清空。</summary>
    bool TryWrite(string slot, string? value, UiWriteContext context);

    /// <summary>变更日志快照（旧→新，含冲突/空操作标记）。</summary>
    IReadOnlyList<UiSlotChange> Journal { get; }
}

/// <summary>
/// UI 状态面（C2）：五分区单一入口。后写胜出 + 版本可观测 + 每次写入必带 WriterId。
/// <para>分区口径：Page/Selection/TextSelection 可写；Overlay/Control 为只读投影
/// （从 page 标量 <c>overlay</c> / <c>control</c> 解析，不提供写路径）。</para>
/// <para>历史：每可写分区 append-only 环形日志（容量 <see cref="JournalCapacity"/>），
/// 溢出丢最旧并计入 <see cref="DroppedChanges"/>。</para>
/// </summary>
public sealed class UiStatePlane : IUiStatePlane
{
    /// <summary>单分区日志容量。</summary>
    public const int JournalCapacity = 4096;

    private readonly WritablePartition _page;
    private readonly WritablePartition _selection;
    private readonly WritablePartition _textSelection;
    private readonly HashSet<string> _declaredPageSlots = new(StringComparer.Ordinal);
    private readonly object _declarationGate = new();
    private readonly ProjectionPartition _overlay;
    private readonly ProjectionPartition _control;
    private long _conflicts;
    private long _noOps;
    private long _dropped;

    public UiStatePlane()
    {
        _page = new WritablePartition(UiStatePartitionKind.Page, OnConflict, OnNoOp, OnDropped);
        _selection = new WritablePartition(UiStatePartitionKind.Selection, OnConflict, OnNoOp, OnDropped);
        _textSelection = new WritablePartition(UiStatePartitionKind.TextSelection, OnConflict, OnNoOp, OnDropped);
        _overlay = new ProjectionPartition(UiStatePartitionKind.Overlay, _page, "overlay");
        _control = new ProjectionPartition(UiStatePartitionKind.Control, _page, "control");
    }

    private void OnConflict() => System.Threading.Interlocked.Increment(ref _conflicts);

    private void OnNoOp() => System.Threading.Interlocked.Increment(ref _noOps);

    private void OnDropped() => System.Threading.Interlocked.Increment(ref _dropped);

    /// <inheritdoc />
    public long ConflictCount => System.Threading.Interlocked.Read(ref _conflicts);

    /// <inheritdoc />
    public long NoOpWrites => System.Threading.Interlocked.Read(ref _noOps);

    /// <inheritdoc />
    public long DroppedChanges => System.Threading.Interlocked.Read(ref _dropped);

    /// <summary>浮层只读投影（page 标量 <c>overlay</c>；缺省 = 关闭）。</summary>
    public UiOverlayState Overlay
    {
        get
        {
            if (!_page.TryRead("overlay", out var raw) || string.IsNullOrWhiteSpace(raw))
                return UiOverlayState.Closed;

            try
            {
                using var doc = JsonDocument.Parse(raw!);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return UiOverlayState.Closed;
                var key = ReadString(doc.RootElement, "key");
                var open = ReadBool(doc.RootElement, "open") ?? !string.IsNullOrWhiteSpace(key);
                return key is null && !open ? UiOverlayState.Closed : new UiOverlayState(key, open);
            }
            catch (JsonException)
            {
                return UiOverlayState.Closed;
            }
        }
    }

    /// <summary>交互态只读投影（page 标量 <c>control</c>；缺省 = 全空）。</summary>
    public UiControlState Control
    {
        get
        {
            if (!_page.TryRead("control", out var raw) || string.IsNullOrWhiteSpace(raw))
                return new UiControlState();

            try
            {
                using var doc = JsonDocument.Parse(raw!);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return new UiControlState();

                (int Start, int End)? selection = null;
                if (doc.RootElement.TryGetProperty("selection", out var sel) && sel.ValueKind == JsonValueKind.Object)
                {
                    var start = ReadInt(sel, "start");
                    var end = ReadInt(sel, "end");
                    if (start is not null && end is not null) selection = (start.Value, end.Value);
                }

                return new UiControlState(
                    Open: ReadBool(doc.RootElement, "open"),
                    ScrollTop: ReadDouble(doc.RootElement, "scrollTop"),
                    ScrollLeft: ReadDouble(doc.RootElement, "scrollLeft"),
                    Focus: ReadBool(doc.RootElement, "focus"),
                    Selection: selection);
            }
            catch (JsonException)
            {
                return new UiControlState();
            }
        }
    }

    /// <inheritdoc />
    public IUiStatePartition Get(UiStatePartitionKind kind) => kind switch
    {
        UiStatePartitionKind.Page => _page,
        UiStatePartitionKind.Selection => _selection,
        UiStatePartitionKind.TextSelection => _textSelection,
        UiStatePartitionKind.Overlay => _overlay,
        UiStatePartitionKind.Control => _control,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未知 UI 状态分区"),
    };

    /// <summary>登记 page 声明槽（幂等；未登记槽写入被拒绝）。</summary>
    public void DeclarePageSlots(IEnumerable<string> slots)
    {
        lock (_declarationGate)
        {
            foreach (var slot in slots)
            {
                if (!string.IsNullOrWhiteSpace(slot)) _declaredPageSlots.Add(slot);
            }
        }
    }

    /// <summary>page 声明槽数（框架输入通道是否可承载的判据）。</summary>
    public int DeclaredPageSlotCount
    {
        get { lock (_declarationGate) return _declaredPageSlots.Count; }
    }

    /// <summary>是否已声明某个 page 槽。</summary>
    public bool IsPageSlotDeclared(string slot)
    {
        lock (_declarationGate) return _declaredPageSlots.Contains(slot);
    }

    /// <summary>应用 <c>uiState</c> 补丁（select → Selection；标量 → Page；input → Page 输入通道）。</summary>
    public UiStateApplyResult ApplyPatch(UiStatePatch patch, string writerId)
    {
        ArgumentNullException.ThrowIfNull(patch);
        var rejected = new List<string>();

        if (patch.Select.Count > 0)
            rejected.AddRange(ApplySelection(UiSelectionState.FromKeys(patch.Select), writerId));

        foreach (var kvp in patch.Scalars)
        {
            if (!TryWritePage(kvp.Key, kvp.Value, writerId))
                rejected.Add(kvp.Key);
        }

        foreach (var kvp in patch.Inputs)
        {
            if (!TryWriteInput(kvp.Key, kvp.Value, writerId))
                rejected.Add("input." + kvp.Key);
        }

        return new UiStateApplyResult(rejected, patch.Open);
    }

    /// <summary>写 page 声明槽（未声明 ⇒ 拒绝；归一化由上层 store 负责）。</summary>
    public bool TryWritePage(string slot, string? value, string writerId)
    {
        if (string.IsNullOrWhiteSpace(slot) || !IsPageSlotDeclared(slot)) return false;
        var context = new UiWriteContext(writerId, UiStatePartitionKind.Page);
        return _page.TryWrite(slot, value, context, allowUndeclared: true);
    }

    /// <summary>应用选择态（选择槽沿用既有口径：必须是已声明 page 槽；未声明 ⇒ 拒绝）。</summary>
    public IReadOnlyList<string> ApplySelection(UiSelectionState selection, string writerId)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var context = new UiWriteContext(writerId, UiStatePartitionKind.Selection);
        var rejected = new List<string>();
        foreach (var kvp in selection.Slots)
        {
            if (string.IsNullOrWhiteSpace(kvp.Key) || !IsPageSlotDeclared(kvp.Key))
            {
                rejected.Add(kvp.Key ?? string.Empty);
                continue;
            }

            _selection.TryWrite(kvp.Key, kvp.Value, context, allowUndeclared: true);
        }

        return rejected;
    }

    /// <summary>写框架输入通道（page 分区 <c>input.&lt;name&gt;</c>；声明数 = 0 ⇒ 拒绝）。</summary>
    public bool TryWriteInput(string name, string? value, string writerId)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (DeclaredPageSlotCount == 0) return false;

        var context = new UiWriteContext(writerId, UiStatePartitionKind.Page);
        return _page.TryWrite("input." + name, value, context, allowUndeclared: true);
    }

    /// <summary>Selection 分区快照（slot → 选中键）。</summary>
    public UiSelectionState SelectionSnapshot
        => new(_selection.Snapshot());

    /// <summary>page 输入通道快照（name → 值）。</summary>
    public IReadOnlyDictionary<string, string?> InputSnapshot()
    {
        var inputs = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var kvp in _page.Snapshot())
        {
            if (kvp.Key.StartsWith("input.", StringComparison.Ordinal) && kvp.Key.Length > 6)
                inputs[kvp.Key.Substring(6)] = kvp.Value;
        }

        return inputs;
    }

    private sealed class WritablePartition : IUiWritablePartition
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, SlotState> _slots = new(StringComparer.Ordinal);
        private readonly Queue<UiSlotChange> _journal = new();
        private readonly Action _onConflict;
        private readonly Action _onNoOp;
        private readonly Action _onDropped;
        private long _version;
        private long _sequence;

        public WritablePartition(UiStatePartitionKind kind, Action onConflict, Action onNoOp, Action onDropped)
        {
            Kind = kind;
            _onConflict = onConflict;
            _onNoOp = onNoOp;
            _onDropped = onDropped;
        }

        public UiStatePartitionKind Kind { get; }

        public long Version => System.Threading.Interlocked.Read(ref _version);

        public bool TryRead(string slot, out string? value)
        {
            if (string.IsNullOrWhiteSpace(slot)) { value = null; return false; }
            lock (_gate)
            {
                if (_slots.TryGetValue(slot, out var state) && state.Value is not null)
                {
                    value = state.Value;
                    return true;
                }

                value = null;
                return false;
            }
        }

        public bool TryWrite(string slot, string? value, UiWriteContext context)
            => TryWrite(slot, value, context, allowUndeclared: false);

        public bool TryWrite(string slot, string? value, UiWriteContext context, bool allowUndeclared)
        {
            if (string.IsNullOrWhiteSpace(slot)) return false;
            if (context.Partition != Kind)
                throw new ArgumentException($"写入上下文分区不一致：{context.Partition} ≠ {Kind}", nameof(context));

            var normalized = string.IsNullOrWhiteSpace(value) ? null : value;
            lock (_gate)
            {
                _slots.TryGetValue(slot, out var previous);
                if (previous is null && !allowUndeclared)
                {
                    // 声明约束由持有者（UiPageStateStore）在调用前判定；此处兜底拒绝未声明槽。
                    return false;
                }

                var oldValue = previous?.Value;
                var oldWriter = previous?.WriterId;
                _sequence++;

                if (string.Equals(oldValue, normalized, StringComparison.Ordinal))
                {
                    var sameWriter = string.Equals(oldWriter, context.WriterId, StringComparison.Ordinal);
                    var conflict = oldWriter is not null && !sameWriter;
                    var change = new UiSlotChange(
                        Kind.ToString(), slot, oldValue, normalized,
                        context.WriterId, oldWriter,
                        Conflict: conflict, NoOp: true,
                        Version: previous?.Version ?? 0, Sequence: _sequence);
                    Append(change);

                    if (conflict) _onConflict();
                    _onNoOp();
                    return true;
                }

                _version++;
                var nextVersion = (previous?.Version ?? 0) + 1;
                _slots[slot] = new SlotState(normalized, nextVersion, context.WriterId);
                Append(new UiSlotChange(
                    Kind.ToString(), slot, oldValue, normalized,
                    context.WriterId, oldWriter,
                    Conflict: false, NoOp: false,
                    Version: nextVersion, Sequence: _sequence));
                return true;
            }
        }

        public IReadOnlyList<UiSlotChange> Journal
        {
            get { lock (_gate) return _journal.ToArray(); }
        }

        public IReadOnlyDictionary<string, string?> Snapshot()
        {
            var snapshot = new Dictionary<string, string?>(StringComparer.Ordinal);
            lock (_gate)
            {
                foreach (var kvp in _slots) snapshot[kvp.Key] = kvp.Value.Value;
            }

            return snapshot;
        }

        private void Append(UiSlotChange change)
        {
            _journal.Enqueue(change);
            while (_journal.Count > JournalCapacity)
            {
                _journal.Dequeue();
                _onDropped();
            }
        }

        private sealed record SlotState(string? Value, long Version, string WriterId);
    }

    private sealed class ProjectionPartition : IUiStatePartition
    {
        private readonly WritablePartition _source;
        private readonly string _slot;

        public ProjectionPartition(UiStatePartitionKind kind, WritablePartition source, string slot)
        {
            Kind = kind;
            _source = source;
            _slot = slot;
        }

        public UiStatePartitionKind Kind { get; }

        public long Version => _source.Version;

        public bool TryRead(string slot, out string? value) => _source.TryRead(_slot, out value);
    }

    private static string? ReadString(JsonElement root, string name)
        => root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static bool? ReadBool(JsonElement root, string name)
        => root.TryGetProperty(name, out var p)
            ? p.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            }
            : null;

    private static double? ReadDouble(JsonElement root, string name)
        => root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var d) ? d : null;

    private static int? ReadInt(JsonElement root, string name)
        => root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var i) ? i : null;
}

/// <summary>UI 状态面只读契约。</summary>
public interface IUiStatePlane
{
    /// <summary>取分区视图（Overlay/Control 为只读投影）。</summary>
    IUiStatePartition Get(UiStatePartitionKind kind);

    /// <summary>累计冲突数（值相同但写者不同）。</summary>
    long ConflictCount { get; }

    /// <summary>累计空操作写数（版本未推进的写）。</summary>
    long NoOpWrites { get; }

    /// <summary>日志溢出丢弃条数。</summary>
    long DroppedChanges { get; }

    /// <summary>浮层只读投影。</summary>
    UiOverlayState Overlay { get; }

    /// <summary>交互态只读投影。</summary>
    UiControlState Control { get; }
}

/// <summary>框架写入者标识（单一来源；禁在调用点拼字面量）。</summary>
public static class UiWriterIds
{
    /// <summary>装配期声明默认值。</summary>
    public const string Declaration = "system.declaration";

    /// <summary>页面 <c>uiState</c> 回投桥。</summary>
    public const string BridgeUiState = "ui.bridge.uiState";

    /// <summary>输入框通道写回。</summary>
    public const string ComposerInput = "ui.composer.input";
}
