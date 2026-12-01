#nullable enable

using System;
using System.Collections.Generic;
using TConfig;

namespace UiBackend.Abstractions;

/// <summary>页面回投应用结果：未声明槽（差集报告）+ 需上层处理的展开键。</summary>
public sealed record UiStateApplyResult(IReadOnlyList<string> RejectedSlots, IReadOnlyList<string> Open);

/// <summary>
/// 页面受控态仓库（B2/C2）：声明面（<see cref="HtmlPageDeclaration.State"/>）之上挂
/// <see cref="UiStatePlane"/> 五分区（page / selection / text-select / overlay / control）。
/// <para>线程语义继承状态面（单槽后写胜出 + 版本可观测）；每次写入必须带 WriterId。
/// 未声明槽写入 → 明确拒绝并报告（禁隐式状态）。</para>
/// <para><b>持久化兼容（C2）</b>：本仓库全部为进程内内存，无任何序列化/落盘路径；
/// 旧会话的选择态由 Agent 侧 <c>ui_selection</c> 承载（键 = 作用域 × 槽），与 page 分区不共享字节。
/// 因此 selection 拆出 page 分区不改变持久化形态：老数据可读、零迁移、旧选择不会无声消失。</para>
/// </summary>
public sealed class UiPageStateStore
{
    private readonly UiStatePlane _plane = new();
    private readonly Dictionary<string, HtmlPageStateSlot> _declarations = new(StringComparer.Ordinal);

    public UiPageStateStore(IReadOnlyDictionary<string, HtmlPageStateSlot>? declarations = null)
        => Initialize(declarations);

    /// <summary>状态面只读视图（诊断/门禁读取冲突、空写、丢弃计数）。</summary>
    public IUiStatePlane Plane => _plane;

    /// <summary>按声明初始化槽键与默认值（重复调用幂等：已置位槽不被默认值覆盖）。</summary>
    public void Initialize(IReadOnlyDictionary<string, HtmlPageStateSlot>? declarations)
    {
        if (declarations == null) return;

        foreach (var kvp in declarations)
        {
            if (string.IsNullOrWhiteSpace(kvp.Key)) continue;
            var slot = kvp.Key;
            _declarations[slot] = kvp.Value ?? new HtmlPageStateSlot();
            _plane.DeclarePageSlots(new[] { slot });

            if (_plane.Get(UiStatePartitionKind.Page).TryRead(slot, out _)) continue;
            var defaultValue = kvp.Value?.Default?.ToString();
            if (!string.IsNullOrWhiteSpace(defaultValue))
                _plane.TryWritePage(slot, Normalize(kvp.Value, defaultValue), UiWriterIds.Declaration);
        }
    }

    /// <summary>读取槽值；未声明/未置位 → null。</summary>
    public string? Get(string slot)
        => _plane.Get(UiStatePartitionKind.Page).TryRead(slot, out var value) ? value : null;

    /// <summary>读取槽值（未置位时回落声明默认值）；未声明 → null。</summary>
    public string? GetWithDefault(string slot)
    {
        var value = Get(slot);
        if (!string.IsNullOrWhiteSpace(value)) return value;
        return _declarations.TryGetValue(slot, out var declaration)
            ? Normalize(declaration, declaration.Default?.ToString())
            : null;
    }

    /// <summary>写入槽值；未声明槽返回 false（可见化由调用方报告）。</summary>
    public bool TrySet(string slot, string? value, string writerId, HtmlPageStateSlot? declaration = null)
    {
        if (string.IsNullOrWhiteSpace(slot)) return false;
        if (!_declarations.ContainsKey(slot)) return false;

        var normalized = Normalize(declaration ?? _declarations[slot], value);
        return _plane.TryWritePage(slot, normalized, writerId);
    }

    /// <summary>当前选择态快照。</summary>
    public UiSelectionState Selection => _plane.SelectionSnapshot;

    /// <summary>写入输入框值（声明面以 <c>input</c> 槽为开关；未声明 ⇒ 拒绝并可见）。</summary>
    public bool TrySetInput(string name, string? value, string writerId)
        => _plane.TryWriteInput(name, value, writerId);

    /// <summary>读取输入框值（未声明/未置位 → null）。</summary>
    public string? GetInput(string name)
        => !string.IsNullOrWhiteSpace(name) && _plane.Get(UiStatePartitionKind.Page).TryRead("input." + name, out var value)
            ? value
            : null;

    /// <summary>当前输入态快照（供写回计划回放）。</summary>
    public IReadOnlyDictionary<string, string?> Inputs => _plane.InputSnapshot();

    /// <summary>应用页面回投的选择态（仅接受已声明槽；未声明槽忽略并暴露在返回值）。</summary>
    public IReadOnlyList<string> ApplySelection(UiSelectionState selection, string writerId)
        => _plane.ApplySelection(selection, writerId);

    /// <summary>
    /// 应用 <c>uiState</c> 补丁（R3 回投唯一入口）：select → 选择分区；其余标量 → page 分区；
    /// 未声明槽进差集（不落状态）；open 交回上层（展开态由既有 UiStateBinder 处理）。
    /// </summary>
    public UiStateApplyResult ApplyPatch(UiStatePatch patch, string writerId)
        => _plane.ApplyPatch(patch, writerId);

    /// <summary>声明槽集合（用于与页面回投 <c>uiState</c> 做差集报告）。</summary>
    public IReadOnlyCollection<string> DeclaredSlots => _declarations.Keys;

    private static string? Normalize(HtmlPageStateSlot? declaration, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        return string.Equals(declaration?.Normalize, "trim", StringComparison.OrdinalIgnoreCase)
            ? value!.Trim()
            : value;
    }
}
