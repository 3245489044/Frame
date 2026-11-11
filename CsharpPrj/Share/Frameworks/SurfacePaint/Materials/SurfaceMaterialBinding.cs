#nullable enable

using System;
using Share.Conversation.Rendering.Surface;

namespace Share.SurfacePaint.Materials;

/// <summary>
/// 材质解析的**闭合三态**（Bound / Pending / Unresolved）：一次解析只可能落在其中一支。
/// <para>为什么必须闭合：旧实现返回 <c>ResolvedMaterial?</c> + 旁路 <c>gap</c>，类型上允许
/// 「有材质但 gap 是错误」「null 但 gap 是 Resolved」，调用方只能约定俗成地把 <c>null</c> 当未解析，
/// 于是 Pending（目录未就绪）与 Unresolved（真缺口）在同一事件名下混记，统计不可复算。</para>
/// <para>构造约束：基类构造函数私有 ⇒ 外部无法新增第四态；三个子类型的构造函数私有 + 各自静态工厂 ⇒
/// 外部只能经工厂拿到三态之一；三态各用独立枚举（<see cref="SurfaceMaterialSource"/> /
/// <see cref="SurfaceMaterialPendingReason"/> / <see cref="SurfaceMaterialMissReason"/>），
/// 「Pending 当成 Unresolved 上报」在类型上就传不进去。</para>
/// </summary>
public abstract record SurfaceMaterialBinding
{
    private SurfaceMaterialBinding() { }

    /// <summary>命中：材质可用，来源见 <see cref="Source"/>。</summary>
    public sealed record Bound : SurfaceMaterialBinding
    {
        private Bound(ResolvedMaterial material, SurfaceMaterialSource source, SurfaceMaterialTrace trace)
        {
            Material = material;
            Source = source;
            Trace = trace;
        }

        /// <summary>生效材质（非空）。</summary>
        public ResolvedMaterial Material { get; }

        /// <summary>命中层级（Declared / FamilySlot / Catalog / Global）。</summary>
        public SurfaceMaterialSource Source { get; }

        /// <summary>逐级证据。</summary>
        public SurfaceMaterialTrace Trace { get; }

        /// <summary>唯一构造入口。</summary>
        /// <param name="material">生效材质（非空）。</param>
        /// <param name="source">命中层级。</param>
        /// <param name="trace">逐级证据。</param>
        public static Bound Create(
            ResolvedMaterial material, SurfaceMaterialSource source, SurfaceMaterialTrace trace)
            => new(material, source, trace);
    }

    /// <summary>未就绪：目录尚未装载（待装配后再解析，不是错误）。</summary>
    public sealed record Pending : SurfaceMaterialBinding
    {
        private Pending(SurfaceMaterialPendingReason reason, SurfaceMaterialTrace trace)
        {
            Reason = reason;
            Trace = trace;
        }

        /// <summary>未就绪原因（当前只有 <see cref="SurfaceMaterialPendingReason.CatalogNotReady"/>）。</summary>
        public SurfaceMaterialPendingReason Reason { get; }

        /// <summary>逐级证据。</summary>
        public SurfaceMaterialTrace Trace { get; }

        /// <summary>唯一构造入口。</summary>
        /// <param name="reason">未就绪原因。</param>
        /// <param name="trace">逐级证据。</param>
        public static Pending Create(SurfaceMaterialPendingReason reason, SurfaceMaterialTrace trace)
            => new(reason, trace);
    }

    /// <summary>未解析：目录已装载但取不到可用材质（真缺口，需可见化）。</summary>
    public sealed record Unresolved : SurfaceMaterialBinding
    {
        private Unresolved(SurfaceMaterialMissReason reason, SurfaceMaterialTrace trace)
        {
            Reason = reason;
            Trace = trace;
        }

        /// <summary>未解析原因。</summary>
        public SurfaceMaterialMissReason Reason { get; }

        /// <summary>逐级证据。</summary>
        public SurfaceMaterialTrace Trace { get; }

        /// <summary>唯一构造入口。</summary>
        /// <param name="reason">未解析原因。</param>
        /// <param name="trace">逐级证据。</param>
        public static Unresolved Create(SurfaceMaterialMissReason reason, SurfaceMaterialTrace trace)
            => new(reason, trace);
    }

    /// <summary>命中材质（非 Bound ⇒ null；绘制路径只读本属性）。</summary>
    public ResolvedMaterial? MaterialOrNull => this is Bound bound ? bound.Material : null;

    /// <summary>逐级证据（任意一支都有）。</summary>
    public SurfaceMaterialTrace TraceOf => this switch
    {
        Bound bound => bound.Trace,
        Pending pending => pending.Trace,
        Unresolved unresolved => unresolved.Trace,
        _ => throw new InvalidOperationException("未覆盖的 SurfaceMaterialBinding 分支"),
    };
}
