#nullable enable

using System;
using Share.Conversation.Rendering.Surface.Contract;

namespace Share.Conversation.Rendering.Surface.Contract.Backends;

/// <summary>
/// 载体材质后端基类（**唯一实现骨架**）：只答「这个算子能不能做、怎么兑现」，不判断材质名。
/// <para>能力查询一律带通道（<c>channel_op</c>），禁把 draw 的能力当成 property/css 的能力。</para>
/// </summary>
public abstract class SurfaceMaterialBackendBase : ISurfaceMaterialBackend
{
    private readonly SurfaceMaterialTable _table;

    /// <summary>基类构造。</summary>
    /// <param name="table">材质表（声明派生的唯一能力格）。</param>
    protected SurfaceMaterialBackendBase(SurfaceMaterialTable table)
        => _table = table ?? throw new ArgumentNullException(nameof(table));

    /// <inheritdoc />
    public abstract string Carrier { get; }

    /// <summary>该后端使用的通道（draw / property / css）。</summary>
    protected abstract string Channel { get; }

    /// <inheritdoc />
    public SurfaceCapabilityCell Capability(string opId) => _table.Capability(Carrier, Channel, opId);

    /// <inheritdoc />
    public virtual void Apply(in SurfaceMaterialPlan plan, ISurfaceMaterialTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (plan is null) return;
        foreach (var op in plan.Ops)
        {
            target.ApplyOp(op, plan.MaterialId, plan.Tier.TierId);
        }
    }
}

/// <summary>P1 · WinForms owner-draw 后端（GDI 自绘通道）。</summary>
public sealed class WinFormsOwnerDrawBackend : SurfaceMaterialBackendBase
{
    /// <summary>构造。</summary>
    /// <param name="table">材质表。</param>
    public WinFormsOwnerDrawBackend(SurfaceMaterialTable table) : base(table) { }

    /// <inheritdoc />
    public override string Carrier => "winforms";

    /// <inheritdoc />
    protected override string Channel => "draw";
}

/// <summary>P2 · WinForms 属性通道后端（逐控件属性写入；不承诺像素级兑现）。</summary>
public sealed class WinFormsPropertyBackend : SurfaceMaterialBackendBase
{
    /// <summary>构造。</summary>
    /// <param name="table">材质表。</param>
    public WinFormsPropertyBackend(SurfaceMaterialTable table) : base(table) { }

    /// <inheritdoc />
    public override string Carrier => "winforms";

    /// <inheritdoc />
    protected override string Channel => "property";
}

/// <summary>P3 · HTML CSS 后端（<c>css_*</c> 能力键）。</summary>
public sealed class HtmlCssBackend : SurfaceMaterialBackendBase
{
    /// <summary>构造。</summary>
    /// <param name="table">材质表。</param>
    public HtmlCssBackend(SurfaceMaterialTable table) : base(table) { }

    /// <inheritdoc />
    public override string Carrier => "html";

    /// <inheritdoc />
    protected override string Channel => "css";
}

/// <summary>
/// P4 · Engine 帧后端（Frame 侧边界投影：只把计划翻译成落笔指令，不让 Engine 引用 Share 接口）。
/// </summary>
public sealed class EngineFrameBackend : SurfaceMaterialBackendBase
{
    /// <summary>构造。</summary>
    /// <param name="table">材质表。</param>
    public EngineFrameBackend(SurfaceMaterialTable table) : base(table) { }

    /// <inheritdoc />
    public override string Carrier => "engine";

    /// <inheritdoc />
    protected override string Channel => "draw";
}
