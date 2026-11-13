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
using MathematicalAlgorithms.Lighting;
using MathematicalAlgorithms.Surface;
using Modules.CapabilityResolution;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint;
using Share.SurfacePaint.Geometry;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Hosting;
using Share.SurfacePaint.Materials;
using SurfacePaint.Contracts;
using UiBackend;
// 缺口判定的唯一实现已迁到 Materials；Compat 只留同名转发别名，此处显式取框架实现，避免两处同名歧义。
using SurfaceMaterialGap = Share.SurfacePaint.Materials.SurfaceMaterialGap;

namespace FrontEndDriven.WinForms.Paint;

/// <summary>
/// 皮肤装饰器（**WinForms 薄绑定层**，owner-draw 接线）：按 <see cref="ISurfaceDescriptor.SkinRefs"/> 取层栈绘制。
/// <para>绘制编排/缓存/阶段/报告 = <see cref="SurfacePaintSession"/>（Share.SurfacePaint，载体无关）；
/// 本类只做：材质选择、Paint 事件挂载、视口/快照/光端口装配、定时失效与诊断记账。</para>
/// <para>默认关闭（<see cref="Enabled"/>=false）：未接线时回到纯属性着色，零行为变化。</para>
/// </summary>
public static class SkinDecorator
{
    // 运行期可变状态（开关/端口/诊断节流）收进实例载体：静态侧只保留 readonly 引用与转发入口（CW-09）。
    private static readonly SkinDecoratorState Runtime = new();

    /// <summary>是否启用 owner-draw（回退开关；默认关闭）。</summary>
    public static bool Enabled { get => Runtime.Enabled; set => Runtime.Enabled = value; }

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

    private static readonly ConditionalWeakTable<Control, SkinState> States = new();

    /// <summary>
    /// 缺面补面请求次数（E-04 可数判据）：代次守卫生效后，同一快照代次内重复 Paint 只会计 1 次；
    /// 该数应与「缺面且出现新代次的次数」一致，而不是与 Paint 次数一致。
    /// </summary>
    private static long s_missingFaceRequests;

    /// <summary>缺面补面请求累计次数（判据：远小于该控件 Paint 次数，且与快照代次变化次数同阶）。</summary>
    internal static long MissingFaceRequestCount => System.Threading.Interlocked.Read(ref s_missingFaceRequests);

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

    /// <summary>
    /// 重挂幂等键（**唯一判据**）：输入 = 所有会改变绘制结果的可变状态。
    /// <para><see cref="ReadinessKey"/> 承载「清册代次 + 控件 DPI + 描述符材质输入签名 + 边缘归类 + 绘制通道」；
    /// <see cref="DeclaredMaterial"/> 承载「描述符携带的材质值」（同 id 换内容 / 换档必须重挂）。</para>
    /// <para>刻意**不含** <c>FingerprintOf(material)</c>：那是逐层排序拼串，若放进闸门，整页静止控件每趟都要重算
    /// （W4 已治的放大点会回退）。材质内容变化由「清册代次（每次发布必增）+ 描述符材质值」覆盖。</para>
    /// </summary>
    private readonly record struct AttachKey(ReadinessKey Readiness, ResolvedMaterial? DeclaredMaterial);

    private static void StampAttached(Control control, in AttachKey key)
        => Attached.AddOrUpdate(control, new AttachStamp { Key = key });

    /// <summary>
    /// 描述符的材质输入签名（廉价值语义）：类型 + 标识 + 各 SkinRefs 键与材质 id。
    /// <para>材质解析的输入 = 类型（族回查）+ Id/Name（属性槽与容器键回查）+ SkinRefs；任一变化都可能换材质，
    /// 故全部并入签名。清册内容本身不进签名（由 <see cref="SkinMaterialCatalog.Revision"/> 覆盖）。</para>
    /// <para>用途是补上「配置里换了 skin 引用、但投影到 WinForms 的属性值没变」这一洞：属性差异门看不到它。</para>
    /// <para>顺序不排序：顺序抖动只会多挂一次（正确但慢），不会漏挂。</para>
    /// </summary>
    private static string SkinSignature(ISurfaceDescriptor? descriptor)
    {
        if (descriptor is null) return string.Empty;
        var builder = new System.Text.StringBuilder(descriptor.Type, 48)
            .Append('|').Append(descriptor.Id)
            .Append('|').Append(descriptor.Name);
        if (descriptor.SkinRefs is not { Count: > 0 } refs) return builder.ToString();
        foreach (var pair in refs)
        {
            builder.Append('|').Append(pair.Key).Append('=').Append(pair.Value?.MaterialId ?? "<none>");
        }

        return builder.ToString();
    }

    /// <summary>
    /// 重挂幂等键的**唯一构造点**（<see cref="NeedsAttach"/> 与 <see cref="Attach"/> 共用，禁止第二份判据）。
    /// </summary>
    /// <param name="control">目标控件（提供 DPI）。</param>
    /// <param name="descriptor">控件描述符（提供材质输入与声明的强调色）。</param>
    /// <param name="channel">绘制通道（换通道 ⇒ 装配产物不同）。</param>
    /// <param name="edgeMode">族声明的边缘归类（档位变化会改绘制结果）。</param>
    private static AttachKey KeyOf(
        Control control, ISurfaceDescriptor? descriptor, SurfaceChannelKind channel, SurfaceEdgeMode edgeMode)
        => new(
            new ReadinessKey(
                SkinSignature(descriptor)
                + "|edge=" + edgeMode
                + "|ch=" + channel
                + "|back=" + (descriptor?.BackColor ?? string.Empty),
                SkinMaterialCatalog.Revision,
                "dpi=" + control.DeviceDpi),
            descriptor?.SkinRefs is { Count: > 0 } refs ? SelectMaterial(refs) : null);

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

    /// <summary>
    /// 重挂判据（**与 <see cref="Attach"/> 共用同一把键、不解析材质指纹**）。
    /// <para>用途：渲染属性阶段把 <see cref="Attach"/> 收进属性差异门。此处只比两个整数 + 一个短串 + 两个枚举，
    /// 不做材质解析与 <c>FingerprintOf</c>（对整页静止控件逐帧重算是「1 事件 → 整 scope 全量扫描」的主放大点）。</para>
    /// </summary>
    internal static bool NeedsAttach(Control? control, ISurfaceDescriptor? descriptor)
    {
        if (control is null) return false;
        if (!Enabled) return true; // 关闭期不做挂载判断：交给 Attach 自己走「卸除」路径
        if (control.IsDisposed) return true;

        var family = WinFormsControlFamilyMap.Resolve(control, descriptor?.Type);
        var channel = SurfaceChannelPolicy.ChannelOf(family);
        var key = KeyOf(control, descriptor, channel, family?.EdgeMode ?? SurfaceEdgeMode.Material);
        return !IsCurrent(control, key, channel);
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

    /// <summary>按描述符挂载/更新绘制（幂等；未启用/无材质/不支持 ⇒ 卸除，禁残留旧绘制）。</summary>
    public static void Attach(Control? control, ISurfaceDescriptor descriptor)
    {
        if (control is null) return;
        if (!Enabled)
        {
            Detach(control);
            return;
        }

        // 帧宿主必须在「同材质早退」之前启动：首次 Attach 常早于 MainForm 装配（FindForm()==null），
        // 统一走 EnsureFor 的延迟重试，不能静默空转后被永久掐断；属性通道路径同样保证窗口帧可用
        // （指针光/环境光来自窗口帧，而不是某个控件的绘制）。
        SurfaceRefreshHost.EnsureFor(control);

        // 族声明的材质槽优先：结构宿主（host_surface）不得被背景槽（panel_surface→panel_frost）顶替，
        // 否则 SplitContainer 自身与两个 SplitterPanel 会把整窗铺成同一块玻璃面（panelToPage → 1.0）。
        var family = WinFormsControlFamilyMap.Resolve(control, descriptor.Type);
        // B4-3：绘制通道目录分发已取消（合成归 Composer）；自绘外壳只按族策略判定。
        var customShell = family is { Strategy: SurfaceStrategy.CustomPaint };
        // 声明材质仅用于诊断/属性通道；绘制像素来自窗口帧快照。
        var channel = ResolveChannel(control, descriptor, family);
        var edgeMode = family?.EdgeMode ?? SurfaceEdgeMode.Material;

        // 重挂唯一判据（key 由 NeedsAttach / Attach 共用，见 AttachKey）：owner-draw 的装配产物是绘制钩子，
        // 键相等 ⇒ 不解析材质、不重挂、不重绘（含整窗合成的「无绘制」路径）。
        // 属性通道的装配产物是控件属性（强调色随描述符 BackColor 变），调用即重放，不在此早退。
        var key = KeyOf(control, descriptor, channel, edgeMode);
        if (channel == SurfaceChannelKind.OwnerDraw && IsCurrent(control, key, channel)) return;

        // 需要绘制材质 = owner-draw 通道，或自绘外壳族（族 draw 材质同时充当属性面底色）。
        // 纯属性通道不解析、不产生 binding、不记缺口（属性面由投影器着色，与绘制材质无关）。
        var needsDrawMaterial = channel == SurfaceChannelKind.OwnerDraw || customShell;
        var material = ResolveDeclaredMaterial(control, descriptor, family, needsDrawMaterial);

        // 文本/内容控件禁止不透明 owner-draw：Button/Label 在自身 OnPaint 末尾才触发 Paint 事件，
        // 在事件里铺不透明面会把控件自己画的文字盖掉（实测按钮文字消失）。
        // 自绘外壳族改用「属性面材质色（familyDraw）+ 原生文字」，文字永不经过材质绘制。
        if (channel != SurfaceChannelKind.OwnerDraw)
        {
            if (customShell) PrepareCustomShell(control);
            int? tint = null;
            ResolvedMaterial? propertyMaterial;
            if (family is { Strategy: SurfaceStrategy.PropertyFace or SurfaceStrategy.CustomPaint })
            {
                // B 类：族级 control_face（glass_fill）优先；不再因 FallbackUsed 换 GlobalProperty(row_surface)。
                propertyMaterial = SkinMaterialCatalog.FamilyProperty(family.MaterialSlot)
                                   ?? SelectPropertyMaterial(descriptor);
                // 自绘外壳族：面材质取族 draw 材质（与材质声明同槽），文字仍由控件自绘。
                if (customShell) propertyMaterial = material ?? propertyMaterial;
                tint = SurfaceStyleBridge.TintFor(descriptor, family.StyleRole);
                // C2：RequireGlassFace 族不得越过声明最低档。
                // 一次判定产出两个事实（belowMinimum / glassSimulationLost），只落一条日志——
                // 两个谓词在 MinimumStep=L2SolidFace 时等价，不能各判一次再靠去重表互相吞。
                if (propertyMaterial is { } glassFace)
                {
                    LogFaceDegradation(control, family, glassFace);
                }
            }
            else
            {
                // 未登记族保持旧路径（零回归）：降级才换全局实心材质。
                propertyMaterial = SelectPropertyMaterial(descriptor);
                if (propertyMaterial is { FallbackUsed.Length: > 0 } && SkinMaterialCatalog.GlobalProperty is { } propertyFallback)
                {
                    propertyMaterial = propertyFallback;
                }
            }

            var themed = propertyMaterial is not null && ApplyFallbackTheme(control, propertyMaterial, tint);
            Detach(control);
            if (!themed)
            {
                FrontEndDrivenLog.Log("SkinDecorator_unsupported", new
                {
                    type = control.GetType().Name,
                    material = propertyMaterial?.MaterialId,
                    channel = WinFormsPropertyProjector.ChannelId,
                });
            }

            StampAttached(control, key);
            return;
        }

        // B4：owner-draw 容器不再要求绘制材质（像素由快照提供）；声明材质可为空。
        var state = States.GetValue(control, static _ => new SkinState());
        state.Descriptor = descriptor;
        // 结构宿主改用 host_surface(flat) 后自身材质不再带 stroke；族声明 FrameHost 的控件由边框宿主补 1px 内衬边。
        state.EdgeMode = edgeMode;
        if (state.EdgeMode == SurfaceEdgeMode.FrameHost && (material is null || SurfaceFrameHost.EdgeStrokeFor(material) is null))
        {
            FrontEndDrivenLog.Log("SkinDecorator_frame_host_unavailable", new
            {
                type = control.GetType().Name,
                family = family?.TypeKey,
                material = material?.MaterialId,
                reason = "stroke-source-missing",
            });
        }

        // 解析期问题可见化（回退/不支持/模拟；禁静默）。
        if (descriptor.Issues is { Count: > 0 } issues)
        {
            FrontEndDrivenLog.Log("SkinDecorator_issues", new
            {
                type = control.GetType().Name,
                material = material?.MaterialId,
                issues = string.Join(";", issues.Take(4).Select(issue => issue.Code + ":" + issue.Detail)),
            });
        }

        if (state.Session is null)
        {
            var host = new WinFormsSurfaceHost(control);
            // B4：合成/采集/光采样全部归 Composer；会话只保留贴图入口。
            state.Session = new SurfacePaintSession(
                SurfaceAmbient.IdOf(control), host, log: WinFormsSurfacePorts.Log);
            // 首挂：双缓冲失败只记账不抛（绘制仍正确，仅闪烁风险，禁静默）。
            host.PrepareSurface();
        }

        // C1：自绘外壳族先去平台 3D 边（只影响外观，不接管内容绘制）。
        if (customShell) PrepareCustomShell(control);
        state.Session.Attach(material, state.EdgeMode);

        // 整窗合成路径（构造期定值）：控件退化为命中区域——不自绘、不挂外阴影带，像素由合成层负责。
        if (SurfaceRefreshHost.ComposedWindow(control.FindForm()))
        {
            EnterPaintFree(control, state);
            WatchGeometry(control);
            StampAttached(control, key);
            SurfaceRefreshHost.MarkDirty(control, "theme");
            return;
        }

        if (state.Handler is null)
        {
            var target = control;
            state.Handler = (_, e) => PaintControl(target, state, e);
            control.Paint += state.Handler;
            control.Disposed += (_, _) => Detach(target);
            SkinDiagnostics.RecordAttach(true);
        }

        // 外阴影溢出通道：控件客户区会裁掉负坐标阴影，外扩部分改由父画布落笔（挖掉控件矩形，不双画）。
        EnsureShadowOverflow(control, state);

        // 窗口级刷新：一次 tick 生产一帧；控件不再各建 Timer。
        // 宿主已在方法入口通过 EnsureFor 启动（含延迟重试），此处只补一次脏标记。
        SurfaceRefreshHost.MarkDirty(control, "theme");

        WatchGeometry(control);
        StampAttached(control, key);
        control.Invalidate();
    }


    /// <summary>关闭 owner-draw 并卸除全部已挂绘制（开关关闭 ⇒ 回到纯属性着色，零残留）。</summary>
    public static void Disable()
    {
        Enabled = false;
        SurfaceAmbient.Reset();
        // 关肤后属性通道归还声明侧：清空接管标记，否则声明颜色会被永久剥离（E2 豁免失效）。
        PropertyOwned.Clear();
        // 接管标记被清 ⇒ 已装配事实不再成立：幂等键必须一并作废，否则重新开肤时「键相同」会让属性面停在未着色态。
        Attached.Clear();
        // 先快照：Detach 会从 States 中移除条目，直接枚举会破坏表。
        var attached = new List<Control>();
        foreach (var pair in States) attached.Add(pair.Key);
        foreach (var control in attached) Detach(control);
    }

    /// <summary>卸除绘制（控件复用/材质消失/开关关闭；幂等）。</summary>
    public static void Detach(Control? control)
    {
        if (control is null || !States.TryGetValue(control, out var state)) return;
        if (state.Handler is not null) control.Paint -= state.Handler;
        state.Handler = null;
        if (state.PaintFree)
        {
            // 归还平台绘制：离开合成路径后控件必须能自己画出内容（否则留白）。
            state.PaintFree = false;
            SkinDoubleBuffer.TryRestorePainting(control, out _);
        }
        ReleaseShadowOverflow(control, state);
        state.Session?.Dispose();
        state.Session = null;
        SurfaceAmbient.Release(control);
        States.Remove(control);
        Attached.Remove(control);
        SkinDiagnostics.RecordAttach(false);
    }

    /// <summary>
    /// 外阴影溢出：控件自身的 WM_PAINT 按客户区裁剪，画到负坐标的外阴影必被切掉。
    /// <para>做法 = 父画布补一笔：把子控件的背板位图按原坐标画到父级 <see cref="Graphics"/>，
    /// 裁剪区取「外扩矩形 − 控件矩形」，只落外阴影带；控件矩形内仍由子控件自己画 ⇒ 不双画、不残影。</para>
    /// </summary>
    private static void EnsureShadowOverflow(Control control, SkinState state)
    {
        var parent = control.Parent;
        if (parent is null)
        {
            ReleaseShadowOverflow(control, state);
            return;
        }

        if (state.ShadowHost is not null && ReferenceEquals(state.ShadowHost, parent)) return;
        ReleaseShadowOverflow(control, state);

        if (!ShadowPasses.TryGetValue(parent, out var pass))
        {
            pass = new ShadowParentPass();
            var host = parent;
            pass.Handler = (_, e) => PaintChildShadowOverflow(host, e);
            parent.Paint += pass.Handler;
            parent.Disposed += (_, _) => UnhookShadowPass(host);
            ShadowPasses.Add(parent, pass);
        }

        pass.Users++;
        EventHandler invalidate = (_, _) => InvalidateShadowBand(control, state);
        control.LocationChanged += invalidate;
        control.SizeChanged += invalidate;
        control.VisibleChanged += invalidate;
        state.ShadowHost = parent;
        state.ShadowInvalidate = invalidate;
        InvalidateShadowBand(control, state);
    }

    /// <summary>断开某控件的外阴影溢出通道（幂等）；父级引用计数归零时摘掉父画布的 Paint 钩子。</summary>
    private static void ReleaseShadowOverflow(Control control, SkinState state)
    {
        // 卸除前先显式擦掉旧带：摘掉订阅后没有人再为这条带负责（E-01）。
        if (state.ShadowHost is { IsDisposed: false } lastHost && lastHost.IsHandleCreated)
            InvalidateLastBand(state, lastHost);
        else
            state.LastBandPx = Rectangle.Empty;

        if (state.ShadowInvalidate is not null)
        {
            control.LocationChanged -= state.ShadowInvalidate;
            control.SizeChanged -= state.ShadowInvalidate;
            control.VisibleChanged -= state.ShadowInvalidate;
            state.ShadowInvalidate = null;
        }

        if (state.ShadowHost is null) return;
        if (ShadowPasses.TryGetValue(state.ShadowHost, out var pass))
        {
            pass.Users--;
            if (pass.Users <= 0) UnhookShadowPass(state.ShadowHost);
        }

        state.ShadowHost = null;
    }

    private static void UnhookShadowPass(Control parent)
    {
        if (!ShadowPasses.TryGetValue(parent, out var pass)) return;
        if (pass.Handler is not null) parent.Paint -= pass.Handler;
        pass.Handler = null;
        ShadowPasses.Remove(parent);
    }

    /// <summary>父画布上的外阴影带：只画控件矩形之外的那圈（同一父级只挂一个钩子，避免 N 次重画）。</summary>
    private static void PaintChildShadowOverflow(Control parent, PaintEventArgs e)
    {
        if (SurfaceWindowBackdropSource.IsCapturing) return;
        var form = parent.FindForm();
        if (form is null) return;
        // 四态查找（D1）：NoHost/NotProduced 都意味着「没有卡面可补」，显式返回；不再用 Empty 冒充空卡表。
        var lookup = SurfaceRefreshHost.LookupSnapshot(form);
        if (lookup.Snapshot is not { } snapshot) return;

        PaintShadowBands(parent, e.Graphics, snapshot.Cards);
    }

    /// <summary>
    /// 按卡面补外阴影带（绘制回调内的唯一循环）。
    /// <para>卡面缺失（<see cref="SurfaceCardFace.Face"/> 为 null / 已释放 / 零尺寸）⇒ 跳过该卡，
    /// 其余卡照常落笔：绘制回调里一次异常会中断整个父容器本次 Paint。</para>
    /// </summary>
    /// <param name="parent">承载子控件的父画布。</param>
    /// <param name="graphics">父画布绘制面（已按父级坐标系）。</param>
    /// <param name="cards">窗口帧卡片面（键 = <see cref="SurfaceAmbient.IdOf"/>）。</param>
    internal static void PaintShadowBands(
        Control parent, Graphics graphics, IReadOnlyDictionary<string, SurfaceCardFace> cards)
    {
        foreach (Control child in parent.Controls)
        {
            if (!States.TryGetValue(child, out var state) || state.Session is null) continue;
            if (!child.Visible || child.Width <= 0 || child.Height <= 0) continue;
            if (!cards.TryGetValue(SurfaceAmbient.IdOf(child), out var card)) continue;

            var face = card.Face;
            // 卡面缺失（快照尚未合成该卡）：跳过本卡外阴影，不抛到 WinForms 绘制回调里。
            if (face is null || face.Width <= 0 || face.Height <= 0) continue;
            // 卡矩形 = 卡本地客户区矩形 → **父容器客户区**（唯一换算入口；尺寸取 ClientSize 而非 Size）；
            // 外盒与裁剪带都取自框架几何（SurfaceShadowBand.FromFace 的唯一对外形态），宿主不再自算外扩。
            var space = SpaceOf(child);
            var cardRect = space.CardInParent(child.ClientSize);
            // 与贴图门**同一契约**：覆盖 + 尺寸匹配才补带（面偏大/偏小同样拒画，否则整条彩环按旧面尺寸
            // 落到父画布上）；期望面尺寸与子控件贴图门同一算法（卡面自报 DIP 几何 + 当前客户区像素）。
            var expectedFace = SurfaceFaceGeometry.ExpectedFaceSizeOfCard(
                card.FaceBoundsDip, card.Bounds, child.ClientSize, space.Scale);
            var fit = SurfaceFaceGeometry.FitOfFace(cardRect, face.Size, expectedFace);
            if (!fit.Matches) continue;
            using var band = SurfaceFaceGeometry.ShadowBandOfFace(cardRect, face.Size);
            var saved = graphics.Save();
            try
            {
                graphics.SetClip(band, CombineMode.Intersect);
                graphics.DrawImageUnscaled(face, fit.OuterPx.Location);
            }
            finally
            {
                graphics.Restore(saved);
            }
        }
    }

    /// <summary>该控件是否已挂上父画布外阴影通道（装配判据）。</summary>
    internal static bool HasShadowOverflowPass(Control control)
        => States.TryGetValue(control, out var state) && state.ShadowHost is not null;

    private static void InvalidateShadowBand(Control child, SkinState state)
    {
        var parent = state.ShadowHost;
        if (parent is null || parent.IsDisposed || !parent.IsHandleCreated) return;

        // 旧带显式失效（E-01）：控件移动/滚动/隐藏后，旧位置的带没有任何新几何可正算，
        // 只能按上一次真实失效过的矩形擦除；否则去掉整窗失效即留下残影。
        if (!child.Visible || child.Width <= 0 || child.Height <= 0)
        {
            InvalidateLastBand(state, parent);
            return;
        }

        // 外扩正算单源 = SurfaceFaceGeometry.ComputePadPx；DPI 口径统一走 ViewportOf（不再自算 DeviceDpi/96）。
        var pad = SurfaceFaceGeometry.ComputePadPx(
            state.Session?.Material, SurfaceAmbient.ViewportOf(child).Scale);
        // 位图外扩取「材质可达半径」与「实际背板外扩」的较大者；取不到时保守 32px（不整屏重绘）。
        if (pad <= 0) pad = 32;
        // 失效范围与绘制带读**同一份**几何（SurfaceShadowBand），且卡矩形与绘制侧同源（父客户区 + ClientSize）：
        // 任一不同源都会表现为「画了带没失效」或「失效了带没画」。
        var cardRect = SpaceOf(child).CardInParent(child.ClientSize);
        var current = SurfaceShadowBand.FromPad(cardRect, pad).OuterPx;
        var union = state.LastBandPx.IsEmpty ? current : Rectangle.Union(state.LastBandPx, current);
        parent.Invalidate(union);
        state.LastBandPx = current;
    }

    /// <summary>
    /// 显式失效「最近一次真实画过/失效过的外阴影带」并清空记录（飞行层起飞前调用）：
    /// 不再依赖 <c>Visible=false</c> 的 VisibleChanged 回调去补旧带（E-01 的硬补通道）。
    /// </summary>
    internal static void InvalidateShadowBandOf(Control? child)
    {
        if (child is null || !States.TryGetValue(child, out var state)) return;
        var parent = state.ShadowHost;
        if (parent is null || parent.IsDisposed || !parent.IsHandleCreated) return;
        InvalidateLastBand(state, parent);
    }

    /// <summary>失效并清空已记录的阴影带（唯一实现；旧带矩形只在这里与 <see cref="InvalidateShadowBand"/> 中维护）。</summary>
    private static void InvalidateLastBand(SkinState state, Control parent)
    {
        if (state.LastBandPx.IsEmpty) return;
        parent.Invalidate(state.LastBandPx);
        state.LastBandPx = Rectangle.Empty;
    }

    /// <summary>
    /// 控件三空间矩形（<see cref="SurfaceRectSpaceKind.CardLocal"/> / <see cref="SurfaceRectSpaceKind.ParentClient"/> /
    /// <see cref="SurfaceRectSpaceKind.FormClient"/>）的换算入口：**本方法是全类唯一**做
    /// <c>PointToScreen/PointToClient</c> 换算的地方（采集、外阴影带、失效范围都只经它取矩形）。
    /// </summary>
    /// <param name="control">目标控件。</param>
    /// <param name="form">已知窗体（可空 ⇒ 现查 <see cref="Control.FindForm"/>；查不到时按控件自身）。</param>
    private static SurfaceRectSpace SpaceOf(Control control, Form? form = null)
    {
        var host = form ?? control.FindForm() ?? control;
        // 客户区原点（屏幕像素）：父/窗体两处换算都以它为准，**不用** Control.Location
        // （后者是窗口原点，带边框/滚动条的控件与非客户区宽度不同）。
        var clientOrigin = control.PointToScreen(Point.Empty);
        var originInForm = host.PointToClient(clientOrigin);
        var parent = control.Parent;
        var originInParent = parent is null ? originInForm : parent.PointToClient(clientOrigin);
        return new SurfaceRectSpace(originInParent, originInForm)
        {
            // 像素 / DIP = DipsToPixels(1)（单一换算入口，与 SurfaceViewport.Scale 同值）。
            // 这里直接算而不调 ViewportOf：本方法在父画布每次 Paint 的逐控件循环里，不引额外 PointToScreen。
            Scale = BorderUnits.DipsToPixels(1f, control.DeviceDpi),
        };
    }

    /// <summary>
    /// 按最新材质目录重挂全部已附加控件（装配/换档/画质应用后调用）。
    /// <para>Install 只换目录；已挂控件仍持有旧材质的会话 ⇒ 不重挂就看不到新档位（切 show 后仍是 quiet）。</para>
    /// </summary>
    internal static void RefreshAttached()
    {
        // 一次显式重挂遍历 = 一个批次：进入前先收口上一批，结束时再收口本批（各一条汇总）。
        FlushMaterialSummary();
        var pending = new List<(Control Control, ISurfaceDescriptor Descriptor)>();
        foreach (var pair in States)
        {
            if (pair.Key.IsDisposed || pair.Value.Descriptor is null) continue;
            pending.Add((pair.Key, pair.Value.Descriptor!));
        }

        foreach (var (control, descriptor) in pending)
        {
            // 显式重挂入口：无条件作废幂等键（本入口的语义就是「不看键、重放一次」）。
            Attached.Remove(control);
            // 目录换代后允许重新落一条 miss（历史 miss 不顶替当前状态）。
            MaterialMissLogged.Forget(control);
            Attach(control, descriptor);
        }

        FlushMaterialSummary();
    }

    /// <summary>控件当前生效材质（未挂载 ⇒ null；断言/诊断读取面）。</summary>
    /// <param name="control">目标控件。</param>
    public static ResolvedMaterial? MaterialOf(Control? control)
        => control is not null && States.TryGetValue(control, out var state) ? state.Session?.Material : null;

    /// <summary>
    /// 把本窗口已挂控件切换到「不绘制命中区」（整窗合成路径的进入动作；幂等）。
    /// <para>控件可能早于宿主构造就已 Attach（那时还不知道呈现模型），因此必须有一次统一迁移，
    /// 否则这些控件会继续自绘旧面并盖住合成层。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static void EnterComposedWindow(Form? form)
    {
        if (form is null) return;
        foreach (var pair in States)
        {
            var control = pair.Key;
            if (control.IsDisposed || !ReferenceEquals(control.FindForm(), form)) continue;
            EnterPaintFree(control, pair.Value);
        }
    }

    /// <summary>本窗口的合成输入（窗体客户区像素）：卡矩形 + 祖先裁剪；不含排序（顺序取快照）。</summary>
    /// <param name="form">窗口根。</param>
    internal static List<SurfaceComposedCard> ComposedCardsOf(Form? form)
    {
        var cards = new List<SurfaceComposedCard>();
        if (form is null || form.IsDisposed) return cards;

        foreach (var pair in States)
        {
            var control = pair.Key;
            if (control.IsDisposed || !control.Visible || pair.Value.Session is null) continue;
            if (!ReferenceEquals(control.FindForm(), form)) continue;

            var clientSize = control.ClientSize;
            if (clientSize.Width <= 0 || clientSize.Height <= 0) continue;

            var space = SpaceOf(control, form);
            cards.Add(new SurfaceComposedCard(
                SurfaceAmbient.IdOf(control),
                space.CardInForm(clientSize),
                ClipInForm(control, form),
                clientSize,
                space.Scale));
        }

        return cards;
    }

    /// <summary>控件祖先裁剪（窗体客户区像素；逐级取父容器 ClientRectangle 交）。</summary>
    private static Rectangle ClipInForm(Control control, Form form)
    {
        var clip = form.ClientRectangle;
        for (var parent = control.Parent; parent is not null && !ReferenceEquals(parent, form); parent = parent.Parent)
        {
            if (parent.IsDisposed) break;
            var origin = form.PointToClient(parent.PointToScreen(Point.Empty));
            clip = Rectangle.Intersect(clip, new Rectangle(origin, parent.ClientSize));
            if (clip.Width <= 0 || clip.Height <= 0) return Rectangle.Empty;
        }

        return clip;
    }

    /// <summary>放弃自绘（摘绘制回调 + 摘外阴影带 + 置不擦底不自绘）。</summary>
    private static void EnterPaintFree(Control control, SkinState state)
    {
        if (state.PaintFree) return;
        state.PaintFree = true;
        if (state.Handler is not null)
        {
            control.Paint -= state.Handler;
            state.Handler = null;
        }

        ReleaseShadowOverflow(control, state);
        if (!SkinDoubleBuffer.TryMakeNonPainting(control, out var reason))
        {
            FrontEndDrivenLog.Log("SkinDecorator_paint_free_unavailable", new
            {
                type = control.GetType().Name,
                control = control.Name,
                reason,
            });
        }

        control.Invalidate();
    }

    /// <summary>
    /// 按窗口帧卡片键失效（仅命中本窗口已挂载控件；供 <see cref="SurfaceRefreshHost"/> 的逐卡片失效使用）。
    /// </summary>
    internal static void InvalidateCards(Form? form, IReadOnlyCollection<string> keys)
    {
        if (form is null || keys.Count == 0) return;

        var wanted = new HashSet<string>(keys, StringComparer.Ordinal);
        foreach (var pair in States)
        {
            var control = pair.Key;
            if (control.IsDisposed || !ReferenceEquals(control.FindForm(), form)) continue;
            if (!wanted.Contains(SurfaceAmbient.IdOf(control))) continue;
            control.Invalidate();
        }
    }

    /// <summary>
    /// 采集窗口级帧输入（**UI 线程**）：控件/材质/视口 → 不可变请求集；组合器随后可在后台执行。
    /// <para>不再逐控件抓背景：背景由窗口级事实/后续批次统一提供。</para>
    /// </summary>
    internal static SurfaceFrameInput? CaptureWindow(Form form) => CaptureWindow(form, null);

    /// <summary>
    /// 采集窗口级帧输入（**UI 线程**）：控件/材质/视口 → 不可变请求集；组合器随后可在后台执行。
    /// <para>不再逐控件抓背景：背景由窗口级事实/后续批次统一提供。</para>
    /// <para><paramref name="cache"/> 非空 ⇒ 只对脏控件重算几何（PointToScreen/ClientSize 等 Win32 换算），
    /// 其余直接复用缓存；null ⇒ 全量重算（旧行为，测试/无缓存调用）。</para>
    /// </summary>
    internal static SurfaceFrameInput? CaptureWindow(Form form, SurfaceCardCache? cache)
    {
        // 帧边界 = 装饰批次的收口点：渲染阶段（Attach→ResolveDeclaredMaterial）累计的判定在这里压成一条汇总，
        // 不再按控件逐条落 Info。即使本次采集随后早退（无窗体/无卡），批次也已收口，不会跨拍累积。
        FlushMaterialSummary();

        if (form is null || form.IsDisposed) return null;

        var windowViewport = SurfaceAmbient.ViewportOf(form);
        if (!windowViewport.IsValid) return null;

        var full = cache is null || cache.IsFull;
        var cards = new List<SurfaceCardGeometry>();
        var recomputed = 0;
        HashSet<Control>? live = cache is null ? null : new HashSet<Control>();
        foreach (var pair in States)
        {
            var control = pair.Key;
            var state = pair.Value;
            if (control.IsDisposed || !control.IsHandleCreated || !control.Visible) continue;
            if (!ReferenceEquals(control.FindForm(), form)) continue;
            live?.Add(control);

            // 增量命中：几何与材质槽都沿用上次结果（材质槽只在 Attach/MarkDirty 时可能变化）。
            if (!full && cache!.Reuse(control) is { } cached)
            {
                cards.Add(cached);
                continue;
            }

            var viewport = SurfaceAmbient.ViewportOf(control);
            if (!viewport.IsValid)
            {
                // 该控件本次不可成像：同时清掉缓存，避免「本次丢弃、下次又复用旧几何」的抖动。
                cache?.Forget(control);
                continue;
            }

            // 采集期只取几何 + 槽名（不解析材质、不采样光）。几何一律 DIP（px 在非 96 DPI 下会让光斑/引擎偏移二次缩放）。
            recomputed++;
            var dpi = BorderUnits.NormalizeDpi(control.DeviceDpi);
            var scale = BorderUnits.BaseDpi / dpi;
            // 卡矩形与父画布外阴影带同源：卡本地客户区 → **窗体客户区**（唯一换算入口），再按控件 DPI 换 DIP。
            var cardFormPx = SpaceOf(control, form).CardInForm(control.ClientSize);
            var bounds = new Rectangle(
                (int)Math.Round(cardFormPx.X * scale),
                (int)Math.Round(cardFormPx.Y * scale),
                Math.Max(1, (int)Math.Round(cardFormPx.Width * scale)),
                Math.Max(1, (int)Math.Round(cardFormPx.Height * scale)));
            var slot = state.Session?.Material?.Slot ?? SurfaceCardGeometry.NoMaterial;
            // B6-3：容器键 = 控件声明名（与 surface.ushar 的 key 对齐）；空名 ⇒ 视图根直属。
            var containerKey = string.IsNullOrWhiteSpace(control.Name) ? null : control.Name;
            var card = new SurfaceCardGeometry(
                SurfaceAmbient.IdOf(control), bounds, "control", containerKey, DepthHint: 0, MaterialSlot: slot);
            cards.Add(card);
            cache?.Store(control, card);
        }

        // 精确统计本次真正做 Win32 换算的控件数（判据「每次封送处理的控件数」；全量时 = 全部已挂控件）。
        cache?.NoteComputed(recomputed);
        cache?.Complete(live, cards.Count > 0);
        if (cards.Count == 0) return null;

        // 窗口级背景：唯一 producer（2s 节流 + 重入闸）；失败为显式 Unavailable，不伪造像素。
        // 分层累加（B 路线）底座必须不含子控件；关闭分层时退回含子控件的旧采集（玻璃后的原生文字不丢）。
        var backdrop = SurfaceLayerComposite.LayeredBackdropEnabled
            ? SurfaceWindowBackdropSource.CaptureBackground(form)
            : SurfaceWindowBackdropSource.Capture(form);
        SurfaceHostFacts.DeclareBackdrop(backdrop);

        return new SurfaceFrameInput(
            SurfaceAmbient.IdOf(form),
            windowViewport,
            // B5-1：光只由 Composer 的 SurfaceLightPointer.Apply 采样一次；采集期不再持有光态。
            Light: null,
            cards,
            Array.Empty<string>(),
            backdrop)
        {
            Pointer = WinFormsPointerSource.Instance.Read(),
        };
    }

    /// <summary>
    /// 控件所属换肤通道（唯一判据入口：绘制与断言共用；禁在断言侧再组合白名单 + 材质）。
    /// <para>取值域 = 框架 <see cref="SurfaceChannelKind"/>，判定 = <see cref="SurfaceChannelPolicy.ChannelOf"/>；
    /// 本方法只补「控件 → 族」这一层载体事实，宿主不再持有自己的通道枚举。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    public static SurfaceChannelKind ResolveChannel(Control? control) => ResolveChannel(control, null, null);

    /// <summary>同一判据的带族重载（装配期已有族声明时禁再解析一次）。</summary>
    private static SurfaceChannelKind ResolveChannel(
        Control? control, ISurfaceDescriptor? descriptor, SurfaceControlFamilySpec? family)
    {
        if (control is null) return SurfaceChannelKind.Unsupported;
        family ??= WinFormsControlFamilyMap.Resolve(control, descriptor?.Type);
        return SurfaceChannelPolicy.ChannelOf(family);
    }

    /// <summary>是否属于 owner-draw 白名单（**兼容别名**：委托 <see cref="ResolveChannel"/>，不构成第二套判据）。</summary>
    /// <param name="control">目标控件。</param>
    public static bool IsOwnerDrawSupported(Control? control)
        => ResolveChannel(control) == SurfaceChannelKind.OwnerDraw;

    /// <summary>
    /// 单控件换肤判据（断言/诊断的唯一读取面）：按通道给出"该通道下是否达成"。
    /// <para>owner-draw ⇒ 绘制材质必须挂载；property ⇒ **只判结构归属，不产出 Pass**：
    /// 「属性被投影器写过」不构成像素证据，渲染正确性在该通道下不可判定（NotApplicable），
    /// 需要像素导出 / 区域采样 / 期望色（金样）另行判定。</para>
    /// <para>目录未装载（<c>catalog=0</c>）判 <c>Pending</c>（⊥，不是"未挂载材质"）。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    public static JudgmentFact Judge(Control? control)
    {
        const string axis = "skin.channel";
        var subject = SubjectOf(control);
        if (control is null)
        {
            return JudgmentFact.NotApplicable(axis, subject, "no-control", "控件为 null（无判据主体）");
        }

        if (!Enabled)
        {
            return JudgmentFact.Fail(axis, subject, "skin.disabled", "皮肤装饰未启用（Enabled=false）");
        }

        var catalog = SkinMaterialCatalog.Count;
        switch (ResolveChannel(control))
        {
            case SurfaceChannelKind.Property:
            {
                var owned = IsPropertyChannelOwned(control);
                if (!owned)
                {
                    var counts = JudgmentCounts.Of(("catalog", catalog), ("propertyOwned", 0));
                    return JudgmentFact.Fail(axis, subject, "skin.property-channel-unowned",
                        $"控件 '{subject}' 走属性通道但材质投影未接管", counts);
                }

                // 属性通道不产出像素：PropertyOwned 只证明 BackColor 被写过一次，不证明渲染正确。
                // 结论必须是「不适用/不可判定」，不得再以结构事实冒充像素判据的 Pass。
                return JudgmentFact.NotApplicable(
                    axis, subject, "skin.property-channel-pixels-undecidable",
                    $"控件 '{subject}' 的属性通道已接管（propertyOwned=1, catalog={catalog}），"
                    + "但该通道不产出像素证据：渲染正确性不可判定；"
                    + "需要像素导出 / 区域采样 / 期望色（金样 PNG）才能判定");
            }

            case SurfaceChannelKind.OwnerDraw:
            {
                var material = MaterialOf(control);
                var counts = JudgmentCounts.Of(("catalog", catalog), ("material", material is null ? 0 : 1));
                if (material is not null)
                {
                    return JudgmentFact.Pass(axis, subject, counts, "owner-draw:" + material.MaterialId);
                }

                return catalog == 0
                    ? JudgmentFact.Pending(axis, subject, "skin.catalog-not-ready",
                        "材质目录尚未装载（catalog=0；装饰早于目录）", counts)
                    : JudgmentFact.Fail(axis, subject, "skin.material-unresolved",
                        $"目录已装载 {catalog} 条，但控件 '{subject}' 无绘制通道材质", counts);
            }

            default:
                return JudgmentFact.Fail(axis, subject, "skin.unsupported-control",
                    $"控件类型 {control.GetType().Name} 不在任何换肤通道（永不换肤）");
        }
    }

    private static string SubjectOf(Control? control)
        => control is null
            ? "(null)"
            : string.IsNullOrWhiteSpace(control.Name) ? control.GetType().Name : control.Name;

    /// <summary>该控件的属性通道（BackColor）是否已由材质投影器接管（唯一写者判据）。</summary>
    /// <param name="control">目标控件。</param>
    public static bool IsPropertyChannelOwned(Control? control)
        => control is not null && PropertyOwned.TryGetValue(control, out _);

    /// <summary>
    /// 非 owner-draw 控件的属性级换肤：**委托属性通道投影器**（唯一写点；不透明化与幂等比对都在投影器内）。
    /// </summary>
    private static bool ApplyFallbackTheme(Control control, ResolvedMaterial material, int? tintArgb = null)
    {
        if (!WinFormsPropertyProjector.TryApply(control, material, tintArgb, out _)) return false;
        PropertyOwned.Remove(control);
        PropertyOwned.Add(control, PropertyOwnedMarker);
        return true;
    }

    /// <summary>一帧绘制：委托 <see cref="SurfacePaintSession"/>；本层只做重入闸、异常隔离与诊断记账。</summary>
    private static void PaintControl(Control control, SkinState state, PaintEventArgs e)
    {
        // 窗口级背板采集期间会被父级 WM_PRINT 重入；此时留白（父级背景即「背后」），防递归。
        if (SurfaceWindowBackdropSource.IsCapturing) return;

        var session = state.Session;
        if (session is null) return;

        // 失败后不再走绘制通道（避免同帧反复抛）；保持属性实心面。
        if (state.Failed)
        {
            ApplyDegradedFace(control, state);
            return;
        }

        try
        {
            var bounds = new Rectangle(Point.Empty, control.ClientSize);
            // E-3：三态查找，禁止把 NoHost/NotProduced 压平成 Empty 后当「有快照但缺面」。
            var lookup = SurfaceRefreshHost.LookupSnapshot(control.FindForm());
            var snapshot = lookup.Snapshot;
            var result = session.Paint(e.Graphics, bounds, snapshot);
            var report = result.Report;

            // 探针只读：绘制由探针触发时不得改写生产状态（释放窗口帧/推进诊断账）。
            var probing = SkinPixelProbe.IsProbing;
            if (!probing)
            {
                if (snapshot is not null) SurfaceRefreshHost.ReleaseConsumed(control, snapshot);
                SkinDiagnostics.RecordFrame(report);

                // F-06：缺面不是「只记一次」的终点——按**帧代次**登记一次待补面请求。
                // E-04：原判据用 session.Frame（每次 Paint 自增）与上一次 Paint 帧号比较，下一次必然不等 ⇒ 守卫恒真。
                // 现在只随「新快照代次」重开一次：同一代次内反复 Paint 不再自激 MarkDirty。
                var missingFace = IsCardFaceMissing(report);
                var missingGeneration = snapshot?.Generation ?? -1L;
                if (missingFace
                    && lookup.Kind != SurfaceRefreshHost.SurfaceSnapshotKind.NoHost
                    && state.LastMissingRequestGeneration != missingGeneration)
                {
                    state.LastMissingRequestGeneration = missingGeneration;
                    System.Threading.Interlocked.Increment(ref s_missingFaceRequests);
                    SurfaceRefreshHost.MarkDirty(control, "paint-missing");
                }
                if (session.Material is { } material)
                {
                    SkinDiagnostics.RecordPaintCount(material.MaterialId, report, SurfaceAmbient.IdOf(control));
                }
            }

            if (report.Details.Count > 0 && !probing
                && Runtime.TryTakeSkippedReport(Environment.TickCount64, out var suppressed))
            {
                // 明细是结构化降级清单：宿主不再拼判定串，只把结构体投影成日志字段。
                FrontEndDrivenLog.Log("SkinDecorator_skipped", new
                {
                    material = session.Material?.MaterialId,
                    // 旧形态保留（既有模板/分析按 skipped=<码> 命中）；结构化事实另走下面两个字段。
                    skipped = report.Details.RenderItems(),
                    degradationKinds = report.Details.RenderKinds(),
                    degradationSubjects = report.Details.RenderSubjects(),
                    suppressed,
                });
            }
        }
        catch (Exception ex)
        {
            // P2-2：绘制链异常不得穿透消息泵；记账后降级到属性实心面。
            state.Failed = true;
            FrontEndDrivenLog.Log("SkinDecorator_paint_failed", new
            {
                type = control.GetType().Name,
                control = control.Name,
                material = session.Material?.MaterialId,
                exception = ex.ToString(),
            });
            ApplyDegradedFace(control, state);
        }
    }

    /// <summary>本帧报告里是否有「本卡卡面不可用」这一条降级（按码精确判）。</summary>
    /// <para>两类都要请求补面：<c>snapshot-face-missing</c>（没有面）与
    /// <c>snapshot-face-stale</c>（面尺寸不再覆盖当前控件矩形，贴图门已拒绝落笔）。</para>
    /// <para>为什么必须用 <see cref="SurfaceDegradationSet.ContainsCode"/> 而不是 <see cref="SurfaceDegradationSet.ContainsKind"/> 或文本包含：</para>
    /// <list type="bullet">
    /// <item>文本包含（旧 <c>Contains("snapshot-face-missing")</c>）会命中「细节里提到同义词」的任意条目，且码一改名就静默失效；</item>
    /// <item><c>snapshot-face-missing</c> <b>不在受控词表内</b>，结构化后落成 <see cref="SurfaceReason.Unspecified"/> +
    /// 原文 Detail；<c>ContainsKind</c> 只能判到 <c>unspecified</c>，会把所有未入词表的旧码混成一类（误触发重绘）；</item>
    /// <item><see cref="SurfaceDegradationSet.ContainsCode"/> 走归一后的码文本，序数全等（含未入词表的旧码原文），
    /// 既是精确判又能在改名时由编译期常量收口。</item>
    /// </list>
    /// </summary>
    /// <param name="report">本帧绘制报告。</param>
    private static bool IsCardFaceMissing(SurfacePaintReport report)
        => report.Details.ContainsCode("snapshot-face-missing")
           || report.Details.ContainsCode("snapshot-face-stale");

    /// <summary>绘制失败后的属性通道降级（唯一写点仍走投影器；失败只记账）。</summary>
    private static void ApplyDegradedFace(Control control, SkinState state)
    {
        var material = state.Session?.Material;
        if (material is null) return;

        try
        {
            ApplyFallbackTheme(control, material);
        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("SkinDecorator_paint_failed", new
            {
                type = control.GetType().Name,
                control = control.Name,
                material = material.MaterialId,
                exception = ex.ToString(),
            });
        }
    }

    /// <summary>冻结一帧输入（探针：绘制期间不再自行解析时间/光标/快照）。</summary>
    internal static IDisposable PinInputs(Control control, SurfaceRenderInputs inputs)
        => States.TryGetValue(control, out var state) && state.Session is { } session
            ? session.PinInputs(inputs)
            : NoopScope.Instance;

    /// <summary>构建一帧动态输入（运行时光 + 背后快照）；探针用它冻结「实际/期望」同一份输入。</summary>
    internal static SurfaceRenderInputs BuildRenderInputs(
        Control control, ResolvedMaterial material, SurfaceLightState? light = null)
        => States.TryGetValue(control, out var state) && state.Session is { } session
            ? session.BuildRenderInputs(SurfaceAmbient.ViewportOf(control), light)
            : SurfaceRenderInputs.Create(light, null, 0);

    /// <summary>最近一帧证据（探针据此区分「没画」与「画了但颜色错」）。</summary>
    internal static SkinFrameReport LastFrameOf(Control? control)
        => control is not null && States.TryGetValue(control, out var state) && state.Session is { } session
            ? new SkinFrameReport(session.Frame, session.LastReport)
            : new SkinFrameReport(0, SurfacePaintReport.Empty);

    /// <summary>帧证据（帧序号 + 结构化报告）。</summary>
    internal readonly record struct SkinFrameReport(long Frame, SurfacePaintReport Report);

    /// <summary>测试/诊断用可控光源（转发载体光源端口）。</summary>
    internal static Func<Control, SurfaceLightState?>? LightOverride
    {
        get => WinFormsLightSource.Override;
        set => WinFormsLightSource.Override = value;
    }

    private sealed class NoopScope : IDisposable
    {
        internal static readonly NoopScope Instance = new();

        public void Dispose() { }
    }

    /// <summary>
    /// 声明材质：**一次 <see cref="SurfaceMaterialResolver.Resolve"/> 调用**得到闭合三态（不再手工三级 if）。
    /// <para>段序与键规则全在框架：声明 → 族槽 → 目录 → 全局 → Pending/Unresolved；宿主只负责把
    /// 「各级是否命中 + 命中到什么」查成结构事实（<see cref="SurfaceMaterialQuery"/>）。</para>
    /// <para>通道分流在调用前完成：<paramref name="needsDrawMaterial"/> 为 false（纯属性通道）时
    /// 不进 Resolver、不产生 binding、不记缺口；逐控件行只留 Debug，Info 面由一次遍历一条汇总承担。</para>
    /// </summary>
    private static ResolvedMaterial? ResolveDeclaredMaterial(
        Control control, ISurfaceDescriptor descriptor, SurfaceControlFamilySpec? family, bool needsDrawMaterial)
    {
        var controlType = control.GetType().Name;
        if (!needsDrawMaterial)
        {
            // 属性通道不需要绘制材质：这不是缺口，也不占 MaterialMissLogged 的「每控件一条」去重位。
            MaterialMissLogged.Forget(control);
            MaterialBatch.Note(controlType, MaterialDecisionKind.NotApplicable);
            if (MaterialNotApplicableLogged.TryMark(control))
            {
                FrontEndDrivenLog.Log("SkinDecorator_material_not_applicable", new
                {
                    type = controlType,
                    descriptorType = descriptor.Type,
                    id = descriptor.Id,
                    name = descriptor.Name,
                    channel = "property",
                });
            }

            return null;
        }

        var byName = SkinMaterialCatalog.For(descriptor.Name);
        var binding = SurfaceMaterialResolver.Resolve(new SurfaceMaterialQuery
        {
            DeclaredCount = descriptor.SkinRefs is { Count: > 0 } refs ? refs.Count : 0,
            Declared = descriptor.SkinRefs is { Count: > 0 } skinRefs ? SelectMaterial(skinRefs) : null,
            FamilySlot = family?.MaterialSlot,
            FamilySlotMaterial = family is null ? null : SkinMaterialCatalog.FamilyDraw(family.MaterialSlot),
            CatalogKey = descriptor.Name,
            CatalogContainerHit = byName is not null,
            CatalogMaterial = SelectMaterial(byName),
            CatalogCount = SkinMaterialCatalog.Count,
            Global = SkinMaterialCatalog.Global,
        });

        switch (binding)
        {
            case SurfaceMaterialBinding.Bound bound:
                MaterialBatch.Note(controlType, MaterialDecisionKind.Applicable);
                MarkResolved(control, bound);
                return bound.Material;

            case SurfaceMaterialBinding.Pending pending:
                MaterialBatch.Note(controlType, MaterialDecisionKind.Pending);
                if (MaterialMissLogged.TryMark(control))
                {
                    // Pending 不是缺口：不调 RecordGap，只提示「目录还没装载」。
                    LogMaterialBinding(
                        "SkinDecorator_material_pending", control, descriptor, family,
                        pending.Trace, SurfaceGapKind.CatalogNotReady);
                }

                return null;

            case SurfaceMaterialBinding.Unresolved unresolved:
                MaterialBatch.Note(controlType, MaterialDecisionKind.Unresolved);
                if (MaterialMissLogged.TryMark(control))
                {
                    var gap = unresolved.Reason switch
                    {
                        SurfaceMaterialMissReason.NoBackgroundSlot => SurfaceGapKind.NoBackgroundSlot,
                        _ => SurfaceGapKind.KeyNamespaceMismatch,
                    };
                    // 真缺口才入账；「非缺口不入账」的闸门仍在 RecordGap 内部（自带 IsGap）。
                    SkinDiagnostics.RecordGap(gap);
                    LogMaterialBinding(
                        "SkinDecorator_material_unresolved", control, descriptor, family, unresolved.Trace, gap);
                }

                return null;

            default:
                // 三态闭合（构造私有），不可达。
                return null;
        }
    }

    /// <summary>缺口/Pending 的统一日志载荷（码、逐级证据与尝试链都取自框架 trace，宿主不重算）。</summary>
    private static void LogMaterialBinding(
        string eventId, Control control, ISurfaceDescriptor descriptor, SurfaceControlFamilySpec? family,
        SurfaceMaterialTrace trace, SurfaceGapKind gap)
    {
        FrontEndDrivenLog.Log(eventId, new
        {
            type = control.GetType().Name,
            descriptorType = descriptor.Type,
            id = descriptor.Id,
            name = descriptor.Name,
            skinRefs = trace.DeclaredCount,
            family = family?.TypeKey,
            familySlot = trace.FamilySlot,
            catalogKey = trace.CatalogKey,
            catalogMiss = SurfaceMaterialGap.Code(gap),
            catalogEntries = trace.CatalogCount,
            fallback = trace.Render(),
            attempts = string.Join(",", trace.Attempts),
        });
    }

    /// <summary>
    /// 解析成功：撤销 miss 标记，并在「此前记过 miss」或「首次命中全局回退」时补一条 resolved。
    /// <para>日志是事件流，不得让历史 miss 顶替当前状态；<c>source=global</c> 让「全局回退命中」可见
    /// （渲染后端会用它落笔，绑定必须与渲染同口径）。</para>
    /// </summary>
    private static void MarkResolved(Control control, SurfaceMaterialBinding.Bound bound)
    {
        var recovered = MaterialMissLogged.Forget(control);
        MaterialNotApplicableLogged.Forget(control);

        var globalHit = bound.Source == SurfaceMaterialSource.Global;
        var globalFirst = globalHit && GlobalFallbackLogged.TryMark(control);
        // 离开全局回退后重置，下一次回退才能再报一次（命中期间不重置，避免每次重挂都刷）。
        if (!globalHit) GlobalFallbackLogged.Forget(control);
        if (!recovered && !globalFirst) return;

        // 「恢复/首次回退」是本批的可解释子集：随汇总回填 resolved，逐控件行只留 Debug 明细。
        MaterialBatch.Resolved++;
        FrontEndDrivenLog.Log("SkinDecorator_material_resolved", new
        {
            type = control.GetType().Name,
            name = control.Name,
            material = bound.Material.MaterialId,
            source = bound.Source.ToString().ToLowerInvariant(),
        });
    }

    /// <summary>槽优先选择（唯一实现：<see cref="SurfaceSlotSelection"/>）。</summary>
    private static ResolvedMaterial? SelectMaterial(IReadOnlyDictionary<string, ResolvedMaterial>? materials)
        => SurfaceSlotSelection.SelectBackground(materials);

    /// <summary>
    /// 面降级诊断去重（每控件一条，键 = 族|材质|档位|两个判定位）。
    /// <para>与 <see cref="MaterialMissLogged"/> 分表；键随材质/档位变化，换档后仍能重新提示。</para>
    /// </summary>
    private static readonly ConditionalWeakTable<Control, FaceDiagnosticState> FaceDiagnosticLogged = new();

    /// <summary>
    /// 一次装饰遍历的材质判定汇总（P13）：逐控件 28+9 条 Info ⇒ 一条批汇总。
    /// <para>批次边界 = 帧采集入口（<see cref="CaptureWindow(Form, SurfaceCardCache?)"/>）与显式重挂遍历
    /// （<see cref="RefreshAttached"/>）。装饰发生在渲染阶段、采集在随后一拍收口，因此二者之间不跨批。</para>
    /// <para>计数口径与逐控件行一致：每个进入 <see cref="ResolveDeclaredMaterial"/> 的控件记一次，
    /// <c>byType</c> 之和恒等于 <c>total</c>（判据可复算，不靠正文解析）。只在本层的 UI 线程调用点读写。</para>
    /// </summary>
    private static readonly MaterialDecisionBatch MaterialBatch = new();

    /// <summary>本批材质判定去向（互斥闭集；四者之和 = 遍历控件数）。</summary>
    private enum MaterialDecisionKind
    {
        /// <summary>需要绘制材质且解析为 Bound。</summary>
        Applicable,

        /// <summary>属性通道：不需要绘制材质（非缺口）。</summary>
        NotApplicable,

        /// <summary>目录未就绪（Pending，不是缺口）。</summary>
        Pending,

        /// <summary>真缺口（Unresolved，已入账）。</summary>
        Unresolved,
    }

    /// <summary>材质判定批次累加器（一次遍历 → 一条汇总；逐控件行只留 Debug 明细）。</summary>
    private sealed class MaterialDecisionBatch
    {
        internal int Applicable;
        internal int NotApplicable;
        internal int Pending;
        internal int Unresolved;
        internal int Resolved;
        internal readonly Dictionary<string, int> ByType = new(StringComparer.Ordinal);

        internal void Note(string type, MaterialDecisionKind kind)
        {
            switch (kind)
            {
                case MaterialDecisionKind.Applicable: Applicable++; break;
                case MaterialDecisionKind.NotApplicable: NotApplicable++; break;
                case MaterialDecisionKind.Pending: Pending++; break;
                default: Unresolved++; break;
            }

            ByType.TryGetValue(type, out var count);
            ByType[type] = count + 1;
        }

        internal void Reset()
        {
            Applicable = NotApplicable = Pending = Unresolved = Resolved = 0;
            ByType.Clear();
        }
    }

    /// <summary>
    /// 收口一次装饰遍历：把本批计数压成一条 Info（<c>SkinDecorator_material_summary</c>）。
    /// <para>空批不落盘（没有遍历 ⇒ 没有汇总，禁「无事件也报一条」）。</para>
    /// </summary>
    private static void FlushMaterialSummary()
    {
        var batch = MaterialBatch;
        if (batch.ByType.Count == 0) return;

        // 先取值再清零：汇总行必须对应「已结束的批」，清零后的新批不得混入本条。
        var applicable = batch.Applicable;
        var notApplicable = batch.NotApplicable;
        var pending = batch.Pending;
        var unresolved = batch.Unresolved;
        var resolved = batch.Resolved;
        var byType = string.Join(
            ",",
            batch.ByType.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Key + "=" + pair.Value));
        var total = applicable + notApplicable + pending + unresolved;
        batch.Reset();

        FrontEndDrivenLog.Log("SkinDecorator_material_summary", new
        {
            total,
            applicable,
            notApplicable,
            pending,
            unresolved,
            resolved,
            byType,
        });
    }

    /// <summary>材质未命中的逐级诊断（每控件一条；与面降级分表，互不吞并）。</summary>
    private static readonly PerControlOnce<Control> MaterialMissLogged = new();

    /// <summary>「属性通道不需要绘制材质」的逐控件明细（每控件一条；**不是缺口**，不占 <see cref="MaterialMissLogged"/>）。</summary>
    private static readonly PerControlOnce<Control> MaterialNotApplicableLogged = new();

    /// <summary>首次命中全局回退（每控件一条；离开回退后重置，再次回退可再报）。</summary>
    private static readonly PerControlOnce<Control> GlobalFallbackLogged = new();

    private sealed class FaceDiagnosticState
    {
        /// <summary>最近一次已落盘的降级键（空 = 当前无降级）。</summary>
        internal string Key = string.Empty;
    }

    /// <summary>C1：自绘外壳族的原生控件准备（去平台 3D 边；内容仍由控件自身绘制）。</summary>
    private static void PrepareCustomShell(Control control)
    {
        switch (control)
        {
            case Button button:
                button.FlatStyle = FlatStyle.Flat;
                button.UseVisualStyleBackColor = false;
                button.FlatAppearance.BorderSize = 0;
                break;
            case CheckBox checkBox:
                checkBox.FlatStyle = FlatStyle.Flat;
                checkBox.UseVisualStyleBackColor = false;
                break;
        }
    }

    /// <summary>
    /// C2 降级可见化（**一次判定、一条日志**）：
    /// <c>belowMinimum</c> = 越过族契约最低档；<c>glassSimulationLost</c> = 当前档位不再是玻璃仿真。
    /// <para>两者在 <c>MinimumStep=L2SolidFace</c> 时等价，但契约最低档为其它档时不等价；两个判定位都进去重键。</para>
    /// <para>去重键 = 族 + 材质 + 档位 + 两个判定位：换档/换材质会重新提示，状态恢复后再次降级也会重新提示。</para>
    /// </summary>
    private static void LogFaceDegradation(Control control, SurfaceControlFamilySpec family, ResolvedMaterial material)
    {
        var step = material.FallbackStep;
        var belowMinimum = !SurfaceFallbackStepPolicy.MeetsMinimum(step, family.MinimumStep);
        var glassSimulationLost = step > SurfaceFallbackStep.L2SolidFace;

        var state = FaceDiagnosticLogged.GetValue(control, static _ => new FaceDiagnosticState());
        if (!belowMinimum && !glassSimulationLost)
        {
            state.Key = string.Empty;
            return;
        }

        var key = string.Join(
            "|",
            family.TypeKey,
            material.MaterialId,
            step.ToString(),
            belowMinimum ? "1" : "0",
            glassSimulationLost ? "1" : "0");
        if (string.Equals(state.Key, key, StringComparison.Ordinal)) return;
        state.Key = key;

        // 模板占位符已冻结（L2）：按诊断择一发一条，不新增字段、不双写——
        // belowMinimum 用带 minimum/policy 的「越过最低档」；仅失去玻璃仿真才用 face_degraded。
        if (belowMinimum)
        {
            FrontEndDrivenLog.Log("SkinDecorator_fallback_below_minimum", new
            {
                type = control.GetType().Name,
                family = family.TypeKey,
                material = material.MaterialId,
                step = step.ToString(),
                minimum = family.MinimumStep.ToString(),
                policy = family.FallbackPolicy.ToString(),
            });
        }
        else
        {
            FrontEndDrivenLog.Log("SkinDecorator_face_degraded", new
            {
                type = control.GetType().Name,
                family = family.TypeKey,
                material = material.MaterialId,
                step = step.ToString(),
            });
        }
    }

    /// <summary>属性通道材质：声明 Id/Name 槽 → 全局属性材质（属性面与旧路径共用同一梯度）。</summary>
    private static ResolvedMaterial? SelectPropertyMaterial(ISurfaceDescriptor descriptor)
        => SelectMaterial(
               SkinMaterialCatalog.ForProperty(descriptor.Id)
               ?? SkinMaterialCatalog.ForProperty(descriptor.Name))
           ?? SkinMaterialCatalog.GlobalProperty;

    private sealed class SkinState
    {
        /// <summary>最近一次装配用的描述符（换档重挂时按它重放，禁丢材质槽/SkinRefs）。</summary>
        internal ISurfaceDescriptor? Descriptor { get; set; }

        /// <summary>族声明的边缘归类（Material = 材质自带 stroke；FrameHost = 由边框宿主补边）。</summary>
        internal SurfaceEdgeMode EdgeMode { get; set; } = SurfaceEdgeMode.Material;

        internal PaintEventHandler? Handler { get; set; }

        /// <summary>
        /// 整窗合成路径下本控件只作命中区域（不自绘、无外阴影钩子）。
        /// <para>与 <see cref="Handler"/> 互斥：合成路径不挂绘制回调，故幂等判据要看本标志。</para>
        /// </summary>
        internal bool PaintFree { get; set; }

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

