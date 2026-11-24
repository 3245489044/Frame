using System;
using System.Collections.Generic;

namespace Modules.Node.Frame;

/// <summary>帧编辑态受控词（框架出状态，UI 出文案）。</summary>
public enum FrameEditStateId
{
    /// <summary>可编辑。</summary>
    Editable = 0,

    /// <summary>只读（必须带原因）。</summary>
    Readonly = 1,

    /// <summary>未知（缺声明/未装配；须可见占位）。</summary>
    Unknown = 2,
}

/// <summary>帧编辑态（状态 + 原因码；原因码单源 = <see cref="FrameEditReasonIds"/>）。</summary>
/// <param name="State">编辑态受控词。</param>
/// <param name="Reason">只读原因（可编辑时为空）。</param>
public sealed record FrameEditState(FrameEditStateId State, string? Reason = null)
{
    /// <summary>可编辑态。</summary>
    public static readonly FrameEditState Editable = new(FrameEditStateId.Editable);

    /// <summary>只读态（原因必填；空原因按未知处理，禁静默）。</summary>
    public static FrameEditState Readonly(string reason)
        => new(FrameEditStateId.Readonly, string.IsNullOrWhiteSpace(reason) ? FrameEditReasonIds.DeclarationMissing : reason);

    /// <summary>未知态（可见占位）。</summary>
    public static readonly FrameEditState Unknown = new(FrameEditStateId.Unknown, FrameEditReasonIds.DeclarationMissing);

    /// <summary>是否可编辑。</summary>
    public bool IsEditable => State == FrameEditStateId.Editable;

    /// <summary>状态受控词（渲染角标；UI 映射 loc）。</summary>
    public string Id => State switch
    {
        FrameEditStateId.Editable => "editable",
        FrameEditStateId.Readonly => "readonly",
        _ => "unknown",
    };
}

/// <summary>
/// 帧文本槽取值袋（宿主投影的字段名 → 值）。
/// <para>零领域词：键由声明给出（<see cref="FrameKindPolicy.ValueField"/>），框架只取不猜。</para>
/// </summary>
public sealed class FrameSlotValues
{
    private readonly IReadOnlyDictionary<string, string?> _fields;

    /// <summary>按字段袋构造（缺键 = 未知，不伪造空串）。</summary>
    public FrameSlotValues(IReadOnlyDictionary<string, string?> fields)
        => _fields = fields ?? throw new ArgumentNullException(nameof(fields));

    /// <summary>空袋。</summary>
    public static FrameSlotValues Empty { get; } =
        new(new Dictionary<string, string?>(StringComparer.Ordinal));

    /// <summary>按字段名取值（缺失 ⇒ null；不回落，回落口径由宿主投影时决定）。</summary>
    public string? Read(string? field)
        => field is not null && _fields.TryGetValue(field, out var value) ? value : null;
}
