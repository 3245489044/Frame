#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using ContractFramework.Runtime;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using MathematicalAlgorithms.Lighting;
using MathematicalAlgorithms.Surface;
using Modules.CapabilityResolution;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint;
using Share.SurfacePaint.Carrier;
using Share.SurfacePaint.Geometry;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Hosting;
using Share.SurfacePaint.Materials;
using SurfacePaint.Contracts;
using UiBackend;
// 缺口判定的唯一实现已迁到 Materials；Compat 只留同名转发别名，此处显式取框架实现，避免两处同名歧义。
using SurfaceMaterialGap = Share.SurfacePaint.Materials.SurfaceMaterialGap;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// 皮肤装饰器（**WinForms 薄绑定层**，owner-draw 接线）：按 <see cref="ISurfaceDescriptor.SkinRefs"/> 取层栈绘制。
/// <para>绘制编排/缓存/阶段/报告 = <see cref="SurfacePaintSession"/>（Share.SurfacePaint，载体无关）；
/// 本类只做：材质选择、Paint 事件挂载、视口/快照/光端口装配、定时失效与诊断记账。</para>
/// <para>默认关闭（<see cref="Enabled"/>=false）：未接线时回到纯属性着色，零行为变化。</para>
/// <para>文件划分（同一类型的分部，按职责；状态与幂等键留在本文件）：
/// <c>SkinDecorator.Attach.cs</c>（挂载/卸除/外阴影通道装配）、<c>SkinDecorator.Paint.cs</c>（绘制/采集/失效/三空间换算）、
/// <c>SkinDecorator.Material.cs</c>（材质解析/批次汇总/降级可见化）、<c>SkinDecorator.Judge.cs</c>（单控件判据读取面）。</para>
/// </summary>
public static partial class SkinDecorator
{
    // 运行期可变状态（开关/端口/诊断节流）收进实例载体：静态侧只保留 readonly 引用与转发入口（CW-09）。
    private static readonly SkinDecoratorState Runtime = new();

    /// <summary>是否启用 owner-draw（回退开关；默认关闭）。</summary>
    public static bool Enabled { get => Runtime.Enabled; set => Runtime.Enabled = value; }

    /// <summary>设置 owner-draw（**唯一生产入口**：不暴露可写属性给装配端口）。</summary>
    /// <param name="value">是否启用。</param>
    public static void SetEnabled(bool value) => Runtime.Enabled = value;

    /// <summary>
    /// 窗口帧视图声明端口（装配期由组合根注入一次；null ⇒ 渲染器走显式回退并记
    /// <c>surface-frame-view-unavailable</c>）。
    /// </summary>
    public static ISurfaceFrameGatherSource? FrameGatherSource => Runtime.FrameGatherSource;

    /// <summary>
    /// 窗口帧宿主子模块装配端口（装配期由组合根注入一次；null ⇒ 渲染器只用 Frame 侧子模块并可见降级）。
    /// </summary>
    public static ISurfaceFrameModuleSource? FrameModuleSource => Runtime.FrameModuleSource;

    /// <summary>
    /// 端口唯一写入点（依赖倒置：消费方定义持有者，组合根 = Agent.Ui <c>SurfaceThemeBinding</c> 填充）。
    /// <para>禁在 Frame 侧反向依赖 Agent.Ui；装配期调用一次，幂等。</para>
    /// </summary>
    /// <param name="gatherSource">窗口帧视图声明端口（null ⇒ 显式回退）。</param>
    /// <param name="moduleSource">窗口帧宿主子模块装配端口（null ⇒ 可见降级）。</param>
    public static void ConfigureFrameSources(
        ISurfaceFrameGatherSource? gatherSource, ISurfaceFrameModuleSource? moduleSource)
        => Runtime.ConfigureFrameSources(gatherSource, moduleSource);

    /// <summary>
    /// 端口安装 + 视图声明体检（组合根唯一入口）：机制、幂等门与诊断发射全在 Frame；
    /// 宿主只提供端口实例，不再自带 warm 门闩/日志（见 <see cref="SurfaceFrameSourceDiagnostics"/>）。
    /// </summary>
    /// <param name="gatherSource">窗口帧视图声明端口。</param>
    /// <param name="moduleSource">窗口帧宿主子模块装配端口。</param>
    public static void EnsureFrameSources(
        ISurfaceFrameGatherSource? gatherSource, ISurfaceFrameModuleSource? moduleSource)
        => Runtime.EnsureFrameSources(gatherSource, moduleSource);

    private static readonly ConditionalWeakTable<Control, SkinState> States = new();

    /// <summary>所有通道共有的装配事实；不强制属性通道创建仅 owner-draw 使用的 <see cref="SkinState"/>。</summary>
    private static readonly ConditionalWeakTable<Control, AttachmentFacts> AttachmentFactTable = new();

    /// <summary>
    /// 该控件的像素归属（attach 期裁定一次；绘制期只读）。
    /// <para>未装配（无事实）⇒ null：调用方据此区分「未裁决」与「已裁决」，禁把 null 当 Platform。</para>
    /// </summary>
    /// <param name="control">目标控件（可空）。</param>
    internal static SurfaceRenderOwner? RenderOwnerOf(Control? control)
        => control is not null && AttachmentFactTable.TryGetValue(control, out var facts) ? facts.RenderOwner : null;

    /// <summary>该控件装配期定稿的材质槽（未装配 ⇒ 空串）。</summary>
    /// <param name="control">目标控件（可空）。</param>
    internal static string SlotOf(Control? control)
        => control is not null && AttachmentFactTable.TryGetValue(control, out var facts) ? facts.Slot : string.Empty;

    /// <summary>决策读取所用的槽（纯事实转发，便于离线验证属性通道不再读空槽）。</summary>
    internal static string DecisionSlotOf(Control? control) => SlotOf(control);

    /// <summary>记录/更新所有通道共有的装配事实（描述符供全通道刷新重放）。</summary>
    private static void RecordAttachmentFacts(
        Control control, ISurfaceDescriptor descriptor, string slot,
        SurfaceRenderOwner? renderOwner, SurfaceWriterKind writer, SurfaceChannelKind channel)
        => AttachmentFactTable.AddOrUpdate(control, new AttachmentFacts(
            slot, renderOwner, writer, descriptor, channel));

    /// <summary>清除共有事实；owner-draw 绘制状态由 <see cref="States"/> 另行清理。</summary>
    private static void ClearAttachmentFacts(Control control) => AttachmentFactTable.Remove(control);

    /// <summary>是否仍存在幂等附着记录（执行端核验 Visibility 的实际结果）。</summary>
    internal static bool IsAttached(Control control) => Attached.TryGetValue(control, out _);

    private sealed class AttachmentFacts
    {
        internal AttachmentFacts(
            string slot, SurfaceRenderOwner? renderOwner, SurfaceWriterKind writer,
            ISurfaceDescriptor? descriptor = null, SurfaceChannelKind channel = SurfaceChannelKind.Unsupported)
        {
            Descriptor = descriptor;
            Slot = slot;
            RenderOwner = renderOwner;
            Writer = writer;
            Channel = channel;
        }

        internal ISurfaceDescriptor? Descriptor { get; }

        internal string Slot { get; }

        internal SurfaceRenderOwner? RenderOwner { get; }

        internal SurfaceWriterKind Writer { get; }

        internal SurfaceChannelKind Channel { get; }
    }

    /// <summary>
    /// 该控件的写出口决策（**唯一读取面**：Card 计划按槽给出；未登记 ⇒ null）。
    /// <para>绘制/采集/属性三处只读本方法，禁各自再判「透不透 / 能不能采」。</para>
    /// </summary>
    /// <param name="control">目标控件（可空）。</param>
    internal static Card.Contract.Plan.UiSurfaceDecision? DecisionOf(Control? control)
        => FrontEndDriven.WinForms.Paint.Carrier.Planning.CardUiPlanHost.SurfaceDecisionFor(SlotOf(control));

    /// <summary>
    /// 载体采集准入（逐游标；未裁决 ⇒ 取载体登记事实；仍未登记 ⇒ Unknown，不据此否决）。
    /// <para>为什么需要登记表兜底：窗口化 WebView2 从未进入 <c>States</c>（无槽/无装饰），
    /// 只读决策会得到 Unknown，从而被当成普通节点 <c>WM_PRINT</c>（零像素 ⇒ 整窗误判 flat，
    /// 分析 11.17 E13）。载体能力是结构事实，必须由登记表给出，禁按类型名猜。</para>
    /// </summary>
    /// <param name="control">目标控件（可空）。</param>
    internal static Ui.Vocabulary.UiCapabilityLevel CaptureAdmissionOf(Control? control)
    {
        if (control is null) return Ui.Vocabulary.UiCapabilityLevel.Unknown;
        var decided = DecisionOf(control)?.Capture;
        if (decided is { } capture && capture != Ui.Vocabulary.UiCapabilityLevel.Unknown) return capture;

        var byCarrier = SurfaceCarrierRegistry.ForControl(
            FrontEndDriven.WinForms.Paint.Carrier.Foundation.WinFormsControlFamilyMap.RuntimeKey(control));
        return byCarrier?.Capture ?? Ui.Vocabulary.UiCapabilityLevel.Unknown;
    }

    /// <summary>
    /// 落一条「该出口只接受不透明」的可见记录（每控件同原因只一条）。
    /// <para>为什么必须记：Legacy 下按钮仍 A=255 是物理边界，静默压平等于把「不可透」伪装成「没要求透」。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    /// <param name="decision">写出口决策。</param>
    internal static void NoteOpaqueOnly(Control control, Card.Contract.Plan.UiSurfaceDecision decision)
    {
        if (decision.Alpha != Ui.Vocabulary.UiAlphaHandling.PrecompositeOpaque) return;
        var key = decision.Slot + "|" + decision.Reason;
        if (OpaqueLogged.TryGetValue(control, out var last) && string.Equals(last, key, StringComparison.Ordinal)) return;
        OpaqueLogged.AddOrUpdate(control, key);
        FrontEndDrivenLog.Log("SkinDecorator_alpha_opaque_only", new
        {
            type = control.GetType().Name,
            control = control.Name,
            slot = decision.Slot,
            outlet = decision.Outlet.ToString(),
            composition = decision.Composition.ToString(),
            reason = decision.Reason,
        });
    }

    private static readonly ConditionalWeakTable<Control, string> OpaqueLogged = new();

    /// <summary>父画布上的外阴影钩子（**每父级一个**，子级只记引用数；避免 N 个子控件各画一遍）。</summary>
    private static readonly ConditionalWeakTable<Control, ShadowParentPass> ShadowPasses = new();

    /// <summary>属性通道已由材质投影器接管的控件（单一写者判据：声明属性不得再写 BackColor）。</summary>
    private static readonly ConditionalWeakTable<Control, object> PropertyOwned = new();

    private static readonly object PropertyOwnedMarker = new();

    /// <summary>最近一次 Attach 的幂等键（<see cref="AttachKey"/>）：闸门与挂载共用的**唯一**判据载体。</summary>
    private static readonly ConditionalWeakTable<Control, AttachStamp> Attached = new();

    private sealed class AttachStamp
    {
        internal AttachKey Key;
    }

    /// <summary>SkinRefs 单条（槽键 + 材质 id）；序列相等按声明顺序比较（顺序抖动只会多挂一次，不会漏挂）。</summary>
    private readonly record struct SkinRefKey(string Key, string? MaterialId);

    /// <summary>
    /// 重挂幂等键（**唯一判据**）：输入 = 所有会改变绘制结果的可变状态。
    /// <para>字段结构化而非拼接串——字段值含分隔符时拼接键会静默碰撞（如 Type 带 <c>|edge=</c> 片段）。</para>
    /// <para><see cref="DeclaredMaterial"/> 承载「描述符携带的材质值」（同 id 换内容 / 换档必须重挂）。</para>
    /// <para>刻意**不含** <c>FingerprintOf(material)</c>：那是逐层排序拼串，若放进闸门，整页静止控件每趟都要重算
    /// （W4 已治的放大点会回退）。材质内容变化由「清册代次（每次发布必增）+ 描述符材质值」覆盖。</para>
    /// </summary>
    private readonly struct AttachKey : IEquatable<AttachKey>
    {
        private readonly SkinRefKey[] _skinRefs;

        internal AttachKey(
            string? type,
            string? id,
            string? name,
            SkinRefKey[] skinRefs,
            SurfaceEdgeMode edgeMode,
            SurfaceChannelKind channel,
            string? backColor,
            long catalogRevision,
            int deviceDpi,
            ResolvedMaterial? declaredMaterial)
        {
            Type = type;
            Id = id;
            Name = name;
            _skinRefs = skinRefs;
            EdgeMode = edgeMode;
            Channel = channel;
            BackColor = backColor;
            CatalogRevision = catalogRevision;
            DeviceDpi = deviceDpi;
            DeclaredMaterial = declaredMaterial;
        }

        internal string? Type { get; }

        internal string? Id { get; }

        internal string? Name { get; }

        internal SurfaceEdgeMode EdgeMode { get; }

        internal SurfaceChannelKind Channel { get; }

        internal string? BackColor { get; }

        internal long CatalogRevision { get; }

        internal int DeviceDpi { get; }

        internal ResolvedMaterial? DeclaredMaterial { get; }

        public bool Equals(AttachKey other)
        {
            if (!string.Equals(Type, other.Type, StringComparison.Ordinal)
                || !string.Equals(Id, other.Id, StringComparison.Ordinal)
                || !string.Equals(Name, other.Name, StringComparison.Ordinal)
                || !string.Equals(BackColor, other.BackColor, StringComparison.Ordinal)
                || EdgeMode != other.EdgeMode
                || Channel != other.Channel
                || CatalogRevision != other.CatalogRevision
                || DeviceDpi != other.DeviceDpi
                || !EqualityComparer<ResolvedMaterial?>.Default.Equals(DeclaredMaterial, other.DeclaredMaterial))
            {
                return false;
            }

            var left = _skinRefs ?? Array.Empty<SkinRefKey>();
            var right = other._skinRefs ?? Array.Empty<SkinRefKey>();
            if (left.Length != right.Length) return false;
            for (var i = 0; i < left.Length; i++)
            {
                if (!left[i].Equals(right[i])) return false;
            }

            return true;
        }

        public override bool Equals(object? obj) => obj is AttachKey other && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(Type);
            hash.Add(Id);
            hash.Add(Name);
            hash.Add(BackColor);
            hash.Add(EdgeMode);
            hash.Add(Channel);
            hash.Add(CatalogRevision);
            hash.Add(DeviceDpi);
            hash.Add(DeclaredMaterial);
            foreach (var item in _skinRefs ?? Array.Empty<SkinRefKey>())
            {
                hash.Add(item.Key);
                hash.Add(item.MaterialId);
            }

            return hash.ToHashCode();
        }
    }

    private static void StampAttached(Control control, in AttachKey key)
        => Attached.AddOrUpdate(control, new AttachStamp { Key = key });

    /// <summary>
    /// 重挂幂等键的**唯一构造点**（<see cref="NeedsAttach"/> 与 <see cref="Attach"/> 共用，禁止第二份判据）。
    /// </summary>
    /// <param name="control">目标控件（提供 DPI）。</param>
    /// <param name="descriptor">控件描述符（提供材质输入与声明的强调色）。</param>
    /// <param name="channel">绘制通道（换通道 ⇒ 装配产物不同）。</param>
    /// <param name="edgeMode">族声明的边缘归类（档位变化会改绘制结果）。</param>
    private static AttachKey KeyOf(
        Control control, ISurfaceDescriptor? descriptor, SurfaceChannelKind channel, SurfaceEdgeMode edgeMode)
    {
        var refs = descriptor?.SkinRefs;
        var skinRefs = Array.Empty<SkinRefKey>();
        ResolvedMaterial? declaredMaterial = null;
        if (refs is { Count: > 0 })
        {
            skinRefs = new SkinRefKey[refs.Count];
            var index = 0;
            foreach (var pair in refs)
            {
                skinRefs[index++] = new SkinRefKey(pair.Key, pair.Value?.MaterialId);
            }

            declaredMaterial = SelectMaterial(refs);
        }

        return new AttachKey(
            descriptor?.Type,
            descriptor?.Id,
            descriptor?.Name,
            skinRefs,
            edgeMode,
            channel,
            descriptor?.BackColor,
            SkinMaterialCatalog.Revision,
            control.DeviceDpi,
            declaredMaterial);
    }

    /// <summary>该控件是否已处于这把键对应的装配态（闸门与 Attach 早退共用；禁第二份判据）。</summary>
    /// <param name="control">目标控件。</param>
    /// <param name="key">当前应得的幂等键。</param>
    /// <param name="channel">当前绘制通道。</param>
    private static bool IsCurrent(Control control, in AttachKey key, SurfaceChannelKind channel)
    {
        if (!Attached.TryGetValue(control, out var stamp) || !stamp.Key.Equals(key)) return false;
        // owner-draw 的装配产物是绘制回调（或整窗合成的「无绘制」标记）；键在而钩子被外部摘掉时必须重挂。
        if (channel != SurfaceChannelKind.OwnerDraw) return true;
        return States.TryGetValue(control, out var state) && (state.Handler is not null || state.PaintFree);
    }

    /// <summary>逐控件几何监听标记（只订阅一次，避免多次 Attach 叠加同一处理器）。</summary>
    private static readonly ConditionalWeakTable<Control, object> GeometryWatched = new();

    /// <summary>
    /// 订阅几何脏源：布局移动/尺寸变化/显隐/换父/句柄重建/释放 ⇒ 只让该控件的卡片重算。
    /// 增量采集的正确性依赖这组事件——窗口级事件（尺寸/DPI）覆盖不到「控件被布局挪动」。
    /// </summary>
    private static void WatchGeometry(Control control)
    {
        if (GeometryWatched.TryGetValue(control, out _)) return;
        GeometryWatched.Add(control, new object());
        control.LocationChanged += OnControlGeometryChanged;
        control.SizeChanged += OnControlGeometryChanged;
        control.VisibleChanged += OnControlGeometryChanged;
        control.ParentChanged += OnControlGeometryChanged;
        control.HandleCreated += OnControlGeometryChanged;
        control.Disposed += OnControlGeometryChanged;
    }

    private static void OnControlGeometryChanged(object? sender, EventArgs e)
        => SurfaceRefreshHost.MarkControlGeometry(sender as Control);

    private sealed class SkinState
    {
        /// <summary>最近一次装配用的描述符（换档重挂时按它重放，禁丢材质槽/SkinRefs）。</summary>
        internal ISurfaceDescriptor? Descriptor { get; set; }

        /// <summary>族声明的边缘归类（Material = 材质自带 stroke；FrameHost = 由边框宿主补边）。</summary>
        internal SurfaceEdgeMode EdgeMode { get; set; } = SurfaceEdgeMode.Material;

        /// <summary>
        /// 像素归属（**attach 期裁定一次**，绘制期只读；INV-1）。
        /// <para>三个写入口（绘制会话 / 属性投影 / 叶子贴面）各自先读本值，禁在绘制期改写。</para>
        /// </summary>
        internal SurfaceRenderOwner RenderOwner { get; set; } = SurfaceRenderOwner.Composer;

        /// <summary>
        /// 写者分派（attach 期与 <see cref="RenderOwner"/> 同点裁定；绘制期只读）。
        /// <para>由「归属 × 声明面形态」唯一决定（<see cref="SurfacePixelPlanRules.WriterOf"/>），
        /// 禁在绘制回调里再按族策略/控件类型分叉。</para>
        /// </summary>
        internal SurfaceWriterKind Writer { get; set; } = SurfaceWriterKind.Composer;

        /// <summary>装配期定稿的材质槽（写出口决策的键；未登记 ⇒ 空串）。</summary>
        internal string Slot { get; set; } = string.Empty;

        /// <summary>自绘外壳族（Button/CheckBox）：像素经 <c>BackgroundImage</c> 切片，悬停/按下由叶子自己落墨。</summary>
        internal bool CustomShell { get; set; }

        internal PaintEventHandler? Handler { get; set; }

        /// <summary>与 <see cref="Handler"/> 同寿命的 Disposed 退订委托；Detach 必须对称摘除。</summary>
        internal EventHandler? DisposedHandler { get; set; }

        /// <summary>
        /// 整窗合成路径下本控件只作命中区域（不自绘、无外阴影钩子）。
        /// <para>与 <see cref="Handler"/> 互斥：合成路径不挂绘制回调，故幂等判据要看本标志。</para>
        /// </summary>
        internal bool PaintFree { get; set; }

        /// <summary>
        /// 切片视口（自绘外壳：像素 = 整窗合成图的同代切片）。
        /// <para>与 <see cref="PaintFree"/> 互斥但**同权**：合成图换代后两者都必须被失效，
        /// 否则视口停在旧像素（透明按钮错位/悬停无反馈的同族成因）。</para>
        /// </summary>
        internal bool SliceViewport { get; set; }

        /// <summary>通用绘制会话（缓存/阶段/报告）。</summary>
        internal SurfacePaintSession? Session { get; set; }

        /// <summary>绘制链已失败（后续帧走属性实心面，不再重复抛）。</summary>
        internal bool Failed { get; set; }

        /// <summary>最近一次已请求补面的帧代次（同代次不重复请求；缺面守卫的判据载体不再是自增的 Paint 帧号）。</summary>
        internal long LastMissingRequestGeneration { get; set; } = long.MinValue;

        /// <summary>最近一次真实失效过的外阴影带（父客户区像素；空 ⇒ 无待擦除旧带）。</summary>
        internal Rectangle LastBandPx { get; set; } = Rectangle.Empty;

        /// <summary>外阴影溢出通道所在的父画布（null ⇒ 未挂）。</summary>
        internal Control? ShadowHost { get; set; }

        /// <summary>几何变化时的阴影带失效钩子（随 Detach 摘除）。</summary>
        internal EventHandler? ShadowInvalidate { get; set; }
    }

    /// <summary>父级外阴影钩子的共享状态（一个父级一条 Paint，引用计数归零即摘）。</summary>
    private sealed class ShadowParentPass
    {
        internal PaintEventHandler? Handler { get; set; }

        internal int Users { get; set; }
    }
}
