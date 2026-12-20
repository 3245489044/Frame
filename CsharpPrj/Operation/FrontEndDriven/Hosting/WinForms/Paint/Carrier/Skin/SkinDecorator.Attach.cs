#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Common.Diagnostics;
using ContractFramework.Runtime;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Carrier.Execution;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Planning;
using FrontEndDriven.WinForms.Paint.Carrier.Present;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using FrontEndDriven.WinForms.Paint.Kernel;
using FrontEndDriven.WinForms.Paint.Ports;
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
/// 皮肤装饰器·装配分部：挂载/卸除判据、绘制钩子与外阴影溢出通道的挂拆、整窗合成路径迁移。
/// <para>本分部不解析材质像素、不做三空间换算（分别见 Material / Paint 分部）。</para>
/// </summary>
public static partial class SkinDecorator
{
    /// <summary>边归属（**唯一派生**）：矩阵列优先，未登记族保持旧默认（零回归）。</summary>
    /// <param name="family">控件族声明（可空）。</param>
    private static SurfaceEdgeMode EdgeModeOf(SurfaceControlFamilySpec? family)
        => family is null
            ? SurfaceEdgeMode.Material
            : SurfaceNodeMatrix.Resolve(family.MaterialSlot, SurfaceNodeMatrix.Root).EdgeMode;

    /// <summary>
    /// 重挂判据（**与 <see cref="Attach"/> 共用同一把键、不解析材质指纹**）。
    /// <para>用途：渲染属性阶段把 <see cref="Attach"/> 收进属性差异门。此处只做结构化键比较（描述符标识 + SkinRefs 序列 + 两个枚举 + 代次/DPI），
    /// 不做材质解析与 <c>FingerprintOf</c>（对整页静止控件逐帧重算是「1 事件 → 整 scope 全量扫描」的主放大点）。</para>
    /// </summary>
    internal static bool NeedsAttach(Control? control, ISurfaceDescriptor? descriptor)
    {
        if (control is null) return false;
        if (!Enabled) return true; // 关闭期不做挂载判断：交给 Attach 自己走「卸除」路径
        // 已释放控件不可挂载：判据与执行必须一致（Attach 入口同样拒绝，见 ERR-08）。
        if (control.IsDisposed) return false;

        var family = WinFormsControlFamilyMap.Resolve(control, descriptor?.Type);
        var channel = ResolveChannelOf(family);
        var key = KeyOf(control, descriptor, channel, EdgeModeOf(family));
        return !IsCurrent(control, key, channel);
    }

    /// <summary>按描述符挂载/更新绘制（幂等；未启用/无材质/不支持 ⇒ 卸除，禁残留旧绘制）。</summary>
    public static void Attach(Control? control, ISurfaceDescriptor descriptor)
    {
        if (control is null) return;
        // 已释放控件不再建状态/会话、不订阅 Paint（与 NeedsAttach 的判据一致）。
        if (control.IsDisposed) return;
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
        // 边归属（INV-2）= 矩阵唯一列；族声明只作输入（未登记族保持旧 Material），键与绘制共用本值。
        var edgeMode = EdgeModeOf(family);
        // 像素归属（INV-1）= 矩阵裁决（槽 → Composer/Property/Platform），attach 期定稿；绘制期只读。
        var renderOwner = SurfaceNodeMatrix.RenderOwnerOfSlot(family?.MaterialSlot);
        // 写者分派（**唯一裁决**：归属 × 声明面形态）：attach 期与 owner 同点定稿，绘制期只读。
        // 声明面形态缺失/未登记 ⇒ UndeclaredWriter（结构事实，供判据读取）。
        var writerPlan = SurfacePixelPlanRules.WriterOf(
            renderOwner,
            SurfaceNodeMatrix.SurfaceFormOfSlot(family?.MaterialSlot),
            SurfacePixelPlanRules.WindowCompositeOwns(control.FindForm()));
        var slot = family?.MaterialSlot ?? string.Empty;
        // 共有事实必须在任何通道分支之前落账：属性通道不创建 DrawState，也必须能读槽/归属/描述符。
        RecordAttachmentFacts(control, descriptor, slot, renderOwner, writerPlan.Writer, channel);

        // 重挂唯一判据（key 由 NeedsAttach / Attach 共用，见 AttachKey）：owner-draw 的装配产物是绘制钩子，
        // 键相等 ⇒ 不解析材质、不重挂、不重绘（含整窗合成的「无绘制」路径）。
        // 属性通道的装配产物是控件属性（强调色随描述符 BackColor 变），调用即重放，不在此早退。
        var key = KeyOf(control, descriptor, channel, edgeMode);
        if (channel == SurfaceChannelKind.OwnerDraw && IsCurrent(control, key, channel)) return;

        // 需要绘制材质 = owner-draw 通道（族策略已由通道判据折算，不再另加族分支）。
        // 纯属性通道不解析、不产生 binding、不记缺口（属性面由投影器着色，与绘制材质无关）。
        var needsDrawMaterial = channel == SurfaceChannelKind.OwnerDraw;
        var material = ResolveDeclaredMaterial(control, descriptor, family, channel, needsDrawMaterial);

        // 未登记族：不在任何换肤通道（永不换肤）。必须与 Judge / 材质台账读**同一个**通道事实：
        // 旧实现在这里把「非 owner-draw」一律当属性通道，于是 Unsupported 控件被投影器着色，
        // 而判据同一控件却报 skin.unsupported-control（三处互斥）。
        if (channel == SurfaceChannelKind.Unsupported)
        {
            // 声明 surface=none：不落笔由执行端口执行（计划可用时）；计划缺失 ⇒ 同义卸除，两侧都留痕。
            var executed = false;
            try
            {
                executed = CardUiPlanHost.TryExecuteNone(control, family?.MaterialSlot);
            }
            catch (Exception error)
            {
                FrontEndDrivenLog.Log("UiCardPlan_unavailable_at_attach", new { reason = error.GetType().Name });
            }

            if (!executed) Detach(control);
            return;
        }

        // 文本/内容控件禁止不透明 owner-draw：Button/Label 在自身 OnPaint 末尾才触发 Paint 事件，
        // 在事件里铺不透明面会把控件自己画的文字盖掉（实测按钮文字消失）。
        // 自绘外壳族改用「属性面材质色（familyDraw）+ 原生文字」，文字永不经过材质绘制。
        if (channel == SurfaceChannelKind.Property)
        {
            int? tint = null;
            ResolvedMaterial? propertyMaterial;
            // 属性通道材质（限制项按它枚举）：通道限制只能由属性通道的解析结果给出。
            ResolvedMaterial? propertyFaceMaterial;
            if (family is { Strategy: SurfaceStrategy.PropertyFace })
            {
                // C4 fail-closed：属性通道控件必须先有显式面（不得静默保持系统白底孤岛）。
                var resolvedFace = SurfaceControlFace.Resolve(
                    family.TypeKey, family.MaterialSlot, SurfaceCarrierProfile.WinFormsProperty);
                if (!resolvedFace.IsMaterial)
                {
                    if (PropertyThemeFailureLogged.TryMark(control))
                    {
                        FrontEndDrivenLog.Log("SkinDecorator_unsupported", new
                        {
                            type = control.GetType().Name,
                            material = string.Empty,
                            channel = WinFormsPropertyProjector.ChannelId,
                            reason = resolvedFace.Reason,
                        });
                    }

                    Detach(control);
                    return;
                }

                // B 类：族级 control_face（glass_fill）优先；不再因 FallbackUsed 换 GlobalProperty(row_surface)。
                propertyMaterial = SkinMaterialCatalog.FamilyProperty(family.MaterialSlot)
                                   ?? SelectPropertyMaterial(descriptor);
                propertyFaceMaterial = propertyMaterial;
                tint = SurfaceStyleRolePolicy.TintFor(descriptor.BackColor, family.StyleRole);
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

                propertyFaceMaterial = propertyMaterial;
            }

            // 玻璃归属在**落笔之前**定稿：能否兑现玻璃只由该材质的可透档位决定（fail-closed），与写没写成功无关。
            // 落笔失败只影响 themed，不得改写归属结论；断言读同一份事实（见 Judge）。
            var face = PropertyFaceOf(control, family, propertyFaceMaterial);

            // 先卸旧装配（含属性通道接管解除），再投影：Apply 成功才重新接管，失败即保持「未接管」。
            Detach(control);
            // Detach 会清除共有事实；重放属性通道前恢复本拍裁决，供投影器读取槽级 alpha/出口。
            RecordAttachmentFacts(control, descriptor, slot, renderOwner, writerPlan.Writer, channel);
            // Detach 已删签名；此时再 Observe 才能保证同路径决策重新安装执行端。
            TextInputPathBinding.Observe(control);
            var themed = propertyMaterial is not null && ApplyFallbackTheme(control, propertyMaterial, tint);
            if (!themed)
            {
                // 失败可见但每控件只落一次：不置「已最新」意味着下一拍会重试，不能每拍刷一行。
                if (PropertyThemeFailureLogged.TryMark(control))
                {
                    FrontEndDrivenLog.Log("SkinDecorator_unsupported", new
                    {
                        type = control.GetType().Name,
                        material = propertyMaterial?.MaterialId,
                        channel = WinFormsPropertyProjector.ChannelId,
                    });
                }
            }
            else
            {
                // 恢复后重新武装：下一次失败必须重新可见。
                PropertyThemeFailureLogged.Forget(control);
            }

            // 属性面不是「一律实心」：按属性通道契约的逐槽裁决 + 解析器档位给出本控件的玻璃归属。
            // 不建会话是**结构结论**而非通道早退：原生控件的客户区由控件类自绘（无独立绘制面、尺寸由布局器后置决定），
            // Control.BackColor 只能叠色、不能承接 backdrop 像素 ⇒ backdrop 层无处可挂；
            // 该限制必须显式记账，不能以「emulated」冒充已兑现。
            RecordPropertyFace(control, face, themed);
            LogPropertyFace(control, family, propertyFaceMaterial, face, themed);
            // 「已最新」只在投影真的落地时置位：失败不盖章 ⇒ 键不变也会在下一拍重试（ERR-03）。
            if (themed)
                StampAttached(control, key);
            return;
        }

        // B4：owner-draw 容器不再要求绘制材质（像素由快照提供）；声明材质可为空。
        // 换族到 owner-draw：属性通道接管必须在此归还（属性面不再由投影器着色），否则声明色仍被永久剥离（ERR-02）。
        ReleasePropertyOwnership(control);
        var state = States.GetValue(control, static _ => new SkinState());
        state.Descriptor = descriptor;
        state.RenderOwner = renderOwner;
        state.Writer = writerPlan.Writer;
        // 槽/归属的唯一读取面已迁到 AttachmentFactTable；此处保留绘制期状态快照，避免两条路径各自推导。
        state.Slot = slot;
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
            // 分工（E-04 注释对账）：合成/采集/光采样归 Composer；本会话只保留**载体贴图**入口，
            // 即非 composed 路径把 card face 画到控件画布（composed 路径改由整窗合成图切片承接）。
            state.Session = new SurfacePaintSession(
                SurfaceAmbient.IdOf(control), host, log: WinFormsSurfacePorts.Log);
            // 首挂：双缓冲失败只记账不抛（绘制仍正确，仅闪烁风险，禁静默）。
            host.PrepareSurface();
        }

        // C1：自绘外壳族先去平台 3D 边（只影响外观，不接管内容绘制）。
        if (customShell) PrepareCustomShell(control);
        state.CustomShell = customShell;
        // 自绘外壳的悬停/按下反馈由叶子自己落墨（不等整窗合成帧）；事件只订阅一次。
        if (customShell) EnsureLeafStateChannel(control);
        state.Session.Attach(material, state.EdgeMode, state.RenderOwner);

        // 绘制回调常驻：进入 composed 只置 PaintFree，回调改走「从整窗合成图拷本控件区域」。
        // 若在进入时摘掉订阅，退回就必须重挂——重挂会叠加 Disposed 订阅且漏挂外阴影带。
        if (state.Handler is null)
        {
            var target = control;
            if (customShell && writerPlan.Writer == SurfaceWriterKind.Composer)
            {
                // 叶子自绘外壳：原生控件在文字/勾选之前绘制 BackgroundImage。
                // 不在 Paint 事件里落笔（那会盖掉控件自己画的文字，见上方 C1 注释）。
                state.SliceViewport = true;
                state.Handler = (_, _) =>
                {
                    // 写者守卫（INV-1）：只有 ComposerSlice 才允许贴切片；其余写者不写像素。
                    if (state.Writer != SurfaceWriterKind.Composer) return;
                    SurfaceLeafFace.Apply(target);
                };
            }
            else
            {
                state.Handler = (_, e) =>
                {
                    // PaintFree = 整窗合成已接管像素：控件不再是像素生产者，只把合成图里属于自己的那块拷上来。
                    // 子控件是独立 HWND，窗体的贴图压不到它们之上——不走这一步，接管后这些区域会停在旧像素（或纯黑）。
                    // 合成图缺失/停滞时返回 false 并回报状态机，本拍立即回退自绘（不存在「谁都不画」的真空）。
                    if (state.PaintFree)
                    {
                        if (SurfacePresentHost.TryPaintComposed(target, e.Graphics, out var composedPaintReason)) return;
                        // 合成图不可用不是「本拍设计内」的终点：按缺失回报一次。
                        // 连续多拍即由状态机退回 legacy（否则回退只报警、不迁移，永久卡在 composed）。
                        // composed-face-missing / inherited-face-missing 是「合成图本身有效，仅本卡缺面」：
                        // 只回退本控件自绘，不得因此把整窗模型打回 legacy（否则单卡缺面会触发 composed↔legacy 翻转）。
                        if (composedPaintReason is not ("model-legacy" or "no-host" or "control-disposed"
                            or "composed-face-missing" or "inherited-face-missing" or "blank-face"))
                        {
                            SurfaceRefreshHost.ObservePresent(target.FindForm(), composed: false);
                        }
                        // 真正回退自绘，而不是「return 不落笔」：旧实现在此直接 return，控件停在旧像素或纯黑，
                        // 与上一行注释承诺相反，属失败路径黑洞。回退只作用于本拍，不切模型——
                        // composed/self-draw 的迁移仍由 SurfaceRefreshHost 状态机裁决（避免逐帧模型翻转）。
                        ReportComposedPaintFallback(target, composedPaintReason);
                        // 不落空：先铺控件底色作为确定的下界，再由绘制通道覆盖（通道异常/采集重入时仍有非空像素）。
                        e.Graphics.Clear(target.BackColor);
                        PaintControl(target, state, e);
                        return;
                    }
                    PaintControl(target, state, e);
                };
            }

            control.Paint += state.Handler;
            state.DisposedHandler = (_, _) => Detach(target);
            control.Disposed += state.DisposedHandler;
            SkinDiagnostics.RecordAttach(true);
        }

        // 整窗合成**已接管**（生效模型 = composed）：控件退化为命中区域——不自绘、不挂外阴影带。
        // 叶子外壳例外：它用 BackgroundImage 承载切片（在原生文字之下），不进入 PaintFree（否则切片会盖掉文字）。
        // 判据是生效模型而不是构造期申请：申请了但还没成功合成过一帧时，控件必须继续自绘。
        if (EntersPaintFree(state)
            && SurfaceRefreshHost.ComposedWindow(control.FindForm()))
        {
            EnterPaintFree(control, state);
            WatchGeometry(control);
            StampAttached(control, key);
            SurfaceRefreshHost.MarkDirty(control, "theme");
            return;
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

    /// <summary>
    /// 合成落笔失败的回退事实（每个「窗口 + 控件」5s 一条）：回退本身必须可观测，
    /// 否则「合成失败 ⇒ 本拍回退自绘」与「合成成功」在日志上无法区分（窗口内重复由闸聚合，不另存计数）。
    /// 通道沿用既有判据事实（<see cref="JudgmentHub"/>），不新增日志模板。
    /// </summary>
    private static void ReportComposedPaintFallback(Control control, string reason)
    {
        // 回退事实的运行期载体：计数只在真实回退时增长，供健康快照判「合成落笔是否真的没兑现」。
        System.Threading.Interlocked.Increment(ref _composedPaintFallbacks);

        var form = control.FindForm();
        var key = $"fde:SkinDecorator_composed_paint_fallback|{form?.Name}|{control.Name}";
        if (!LogEmissionGate.ShouldEmit(key, 5000))
            return;

        JudgmentHub.Publish(JudgmentFact.Fail(
            "surface",
            "present-composed",
            "surface-present-composed-paint-fallback",
            $"PaintFree 控件无法从整窗合成图落笔（本拍回退自绘） — "
            + $"control={DiagnosticLabel.Or(control.Name, DiagnosticLabel.Unnamed)}, form={form?.Name ?? "<null>"}, "
            + $"reason={DiagnosticLabel.Or(reason, "unspecified")}, "
            + $"suppressed={LogEmissionGate.ConsumeSuppressed(key)}"));
    }

    private static long _composedPaintFallbacks;

    /// <summary>本进程「合成落笔失败 ⇒ 回退自绘」累计次数（健康快照的实跑判据）。</summary>
    internal static long ComposedPaintFallbackCount => System.Threading.Interlocked.Read(ref _composedPaintFallbacks);

    /// <summary>关闭 owner-draw 并卸除全部已挂绘制（开关关闭 ⇒ 回到纯属性着色，零残留）。</summary>
    public static void Disable()
    {
        var wasEnabled = Enabled;
        Enabled = false;
        SurfaceAmbient.Reset();
        // 关肤后属性通道归还声明侧：清空接管标记，否则声明颜色会被永久剥离（E2 豁免失效）。
        PropertyOwned.Clear();
        if (wasEnabled)
        {
            // 宿主销毁是一次批量解除：CWT 无法枚举，故落一条聚合事实（逐控件明细由各自的 Detach 承担）。
            JudgmentHub.Publish(JudgmentFact.Pass(
                "skin.channel",
                "skin.host",
                null,
                "宿主销毁：属性通道接管标记整体归还（声明 BackColor/ForeColor 交还声明侧）"));
        }

        PropertyOwnershipProbes = new ConditionalWeakTable<Control, PropertyOwnershipProbe>();
        // 先快照共有事实：Detach 会同时删除 AttachmentFactTable / Attached，直接枚举会破坏表。
        var attached = new List<Control>();
        foreach (var pair in AttachmentFactTable) attached.Add(pair.Key);
        // 兼容历史/测试中只有 DrawState 的条目，以及已写入 Attached 但尚未落 Facts 的窗口。
        foreach (var pair in States)
            if (!AttachmentFactTable.TryGetValue(pair.Key, out _) && !attached.Contains(pair.Key)) attached.Add(pair.Key);
        foreach (var control in attached) Detach(control);
        Attached.Clear();
        AttachmentFactTable.Clear();
    }

    /// <summary>卸除绘制（控件复用/材质消失/开关关闭；幂等）。</summary>
    public static void Detach(Control? control)
    {
        if (control is null) return;

        // 所有通道的通用清理必须在 DrawState 早退之前：属性控件没有 SkinState，
        // 但同样持有 Attached 幂等键、文本路径签名/子类、执行端位图与槽位事实。
        ReleasePropertyOwnership(control);
        TextInputPathBinding.Deactivate(control);
        WinFormsUiExecutionPort.ReleaseControlResources(control);
        Attached.Remove(control);
        ClearAttachmentFacts(control);

        if (!States.TryGetValue(control, out var state)) return;
        if (state.Handler is not null) control.Paint -= state.Handler;
        state.Handler = null;
        if (state.DisposedHandler is not null) control.Disposed -= state.DisposedHandler;
        state.DisposedHandler = null;
        SurfaceLeafFace.Reset(control);
        if (state.PaintFree)
        {
            // 归还平台绘制：离开合成路径后控件必须能自己画出内容（否则留白）。
            state.PaintFree = false;
            SkinDoubleBuffer.TryRestorePainting(control, out _);
        }
        ReleaseShadowOverflow(control, state);
        ReleaseLeafStateChannel(control);
        state.Session?.Dispose();
        state.Session = null;
        SurfaceAmbient.Release(control);
        States.Remove(control);
        SkinDiagnostics.RecordAttach(false);
    }

    /// <summary>属性通道投影失败的「每控件一条」可见化（恢复成功后重新武装，下一次失败仍可见）。</summary>
    private static readonly PerControlOnce<Control> PropertyThemeFailureLogged = new();

    /// <summary>属性通道接管期间的声明色剥离计数（弱点键：随控件回收）。</summary>
    private static ConditionalWeakTable<Control, PropertyOwnershipProbe> PropertyOwnershipProbes = new();

    /// <summary>单控件在接管期间被剥离的声明色次数（释放解除时随事实落出）。</summary>
    private sealed class PropertyOwnershipProbe
    {
        internal int BackColorStrips;
        internal int ForeColorStrips;
    }

    /// <summary>
    /// 记一次「声明色因属性通道接管而被剥离」（由 <c>WinFormApplier.Normalize</c> 调用；只计数不落日志）。
    /// <para>剥离每帧都可能发生，逐次落盘会把日志淹掉；故在解除接管时以聚合计数一次性可见——
    /// 「声明色确实被剥离过 N 次」成为可查痕迹，而不是静默行为。</para>
    /// </summary>
    /// <param name="control">被剥离声明的控件。</param>
    /// <param name="backColor">本次是否剥离了声明 BackColor。</param>
    /// <param name="foreColor">本次是否剥离了声明 ForeColor。</param>
    internal static void NoteDeclaredColorsStripped(Control control, bool backColor, bool foreColor)
    {
        if (!backColor && !foreColor) return;
        var probe = PropertyOwnershipProbes.GetValue(control, static _ => new PropertyOwnershipProbe());
        if (backColor) probe.BackColorStrips++;
        if (foreColor) probe.ForeColorStrips++;
    }

    /// <summary>
    /// 解除属性通道接管（幂等）：标记存在才落一条可查事实，并一并报出接管期间被剥离的声明色次数。
    /// <para>幂等性判据：第二次调用时 <c>PropertyOwned.Remove</c> 返回 false ⇒ 不再落第二条事实。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    private static void ReleasePropertyOwnership(Control control)
    {
        // 属性面事实随接管一起作废：否则换通道/卸除后断言仍读到上一次的归属结论（陈旧事实）。
        ClearPropertyFace(control);
        if (!PropertyOwned.Remove(control)) return;

        PropertyOwnershipProbes.TryGetValue(control, out var probe);
        PropertyOwnershipProbes.Remove(control);
        JudgmentHub.Publish(JudgmentFact.Pass(
            "skin.channel",
            SubjectOf(control),
            JudgmentCounts.Of(
                ("strippedBackColor", probe?.BackColorStrips ?? 0),
                ("strippedForeColor", probe?.ForeColorStrips ?? 0)),
            $"属性通道接管解除：声明 BackColor/ForeColor 交还声明侧 — type={control.GetType().Name}, "
            + $"form={control.FindForm()?.Name ?? "<null>"}"));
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

    /// <summary>
    /// 按最新材质目录重挂全部已附加控件（装配/换档/画质应用后调用）。
    /// <para>Install 只换目录；已挂控件仍持有旧材质的会话 ⇒ 不重挂就看不到新档位（切 show 后仍是 quiet）。</para>
    /// </summary>
    internal static void RefreshAttached()
    {
        var pending = new List<(Control Control, ISurfaceDescriptor Descriptor)>();
        foreach (var pair in AttachmentFactTable)
        {
            if (pair.Key.IsDisposed || pair.Value.Descriptor is null) continue;
            pending.Add((pair.Key, pair.Value.Descriptor!));
        }

        // 兼容只有 DrawState 的旧记录；正常路径描述符已在共有事实中。
        foreach (var pair in States)
        {
            if (pair.Key.IsDisposed || pair.Value.Descriptor is null) continue;
            if (pending.Exists(item => ReferenceEquals(item.Control, pair.Key))) continue;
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
    }

    /// <summary>
    /// 把本窗口已挂控件切换到「不绘制命中区」（呈现模型 legacy → composed 的唯一执行体；幂等）。
    /// <para>**只在成功合成过一帧之后**由状态机调用（<see cref="SurfaceRefreshHost.ObservePresent"/>）：
    /// 控件可能早于接管就已 Attach，故需要一次统一迁移；但迁移的前提是像素真的有人产出，
    /// 否则这些控件会集体进入「不擦底 + 不自绘 + 无人贴图」的真空。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static void EnterComposedWindow(Form? form)
    {
        if (form is null) return;
        foreach (var pair in States)
        {
            var control = pair.Key;
            if (control.IsDisposed || !ReferenceEquals(control.FindForm(), form)) continue;
            // 与装配入口共用同一判据：叶子外壳的像素经 BackgroundImage 切片承载，置为不绘制会抹掉原生文字。
            if (!EntersPaintFree(pair.Value)) continue;
            EnterPaintFree(control, pair.Value);
        }
    }

    /// <summary>
    /// 整窗合成已接管时请求一次逐控件重绘：控件只把合成图里属于自己的区域拷上来。
    /// <para>必须逐控件失效：它们是独立 HWND，窗体的失效不会让它们重画；不失效就会停在上一拍像素。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static void InvalidateComposedWindow(Form? form)
        => InvalidateComposedWindow(form, null);

    /// <summary>
    /// 失效合成视口（PaintFree / SliceViewport）；<paramref name="dirtyPx"/> 非空时只失效与其相交的控件。
    /// <para>null = 整窗（首次/尺寸变化/页场换代）；空矩形 = 无像素变化（不失效任何控件）。</para>
    /// </summary>
    internal static void InvalidateComposedWindow(Form? form, Rectangle? dirtyPx)
    {
        if (form is null) return;
        foreach (var pair in States)
        {
            var control = pair.Key;
            // 两类视口同权：整窗贴片（PaintFree）与切片视口（SliceViewport）都以合成图为像素来源。
            if (!pair.Value.PaintFree && !pair.Value.SliceViewport) continue;
            if (control.IsDisposed || !control.IsHandleCreated) continue;
            if (!ReferenceEquals(control.FindForm(), form)) continue;

            if (dirtyPx is { } dirty)
            {
                if (dirty.IsEmpty) continue;
                try
                {
                    // 三空间换算唯一入口（SpaceOf）：此处不再自行 PointToScreen/PointToClient。
                    if (!SpaceOf(control, form).CardInForm(control.ClientSize).IntersectsWith(dirty)) continue;
                }
                catch (InvalidOperationException)
                {
                    continue;
                }
            }

            control.Invalidate();
        }
    }

    /// <summary>
    /// 退回逐控件自绘（呈现模型 composed → legacy 的唯一执行体；幂等）。
    /// <para>必须把「不擦底 / 不自绘 / 无外阴影带」三项全部归还：任何一项没归还，控件就处于
    /// 「不擦底 + 不自绘 + 无人贴图」的真空，像素停在双缓冲初值（纯黑）。</para>
    /// </summary>
    /// <param name="form">窗口根。</param>
    internal static void ExitComposedWindow(Form? form)
    {
        if (form is null) return;
        // 先快照：退出过程会触发外阴影通道重挂与失效，直接枚举 States 不安全。
        var attached = new List<(Control Control, SkinState State)>();
        foreach (var pair in States)
        {
            if (pair.Key.IsDisposed || !ReferenceEquals(pair.Key.FindForm(), form)) continue;
            if (!pair.Value.PaintFree) continue;
            attached.Add((pair.Key, pair.Value));
        }

        foreach (var (control, state) in attached) ExitPaintFree(control, state);

        // 窗口级标脏一次（逐控件各标一次会把同一拍踢 N 次，调度器只是白做合并）。
        SurfaceRefreshHost.MarkDirty(form, "present-model");
    }

    /// <summary>归还自绘（恢复擦底 + 解除回调空转 + 重挂外阴影带；幂等）。</summary>
    /// <param name="control">目标控件。</param>
    /// <param name="state">该控件的装配状态。</param>
    private static void ExitPaintFree(Control control, SkinState state)
    {
        if (!state.PaintFree) return;
        state.PaintFree = false;

        if (!SkinDoubleBuffer.TryRestorePainting(control, out var reason))
        {
            // 恢复失败 ⇒ 控件仍然不擦底（会留黑）：必须可见，不得静默。
            FrontEndDrivenLog.Log("SkinDecorator_paint_free_unavailable", new
            {
                type = control.GetType().Name,
                control = control.Name,
                reason = "restore:" + reason,
            });
        }

        EnsureShadowOverflow(control, state);
        control.Invalidate();
    }

    /// <summary>
    /// 整窗合成接管时是否把该控件置为不绘制（**唯一判据**：装配入口与窗口迁移入口共用）。
    /// <para>自绘外壳例外：像素经 BackgroundImage 切片承载，置为不绘制会连原生文字一起抹掉。</para>
    /// </summary>
    private static bool EntersPaintFree(SkinState state)
        => state.Writer == SurfaceWriterKind.Composer && !state.CustomShell;

    /// <summary>放弃自绘（摘外阴影带 + 置不擦底不自绘）。</summary>
    /// <remarks>
    /// 不摘绘制回调：回调是常驻的，由 <see cref="SkinState.PaintFree"/> 空转。
    /// 这样退回 legacy 只需清标志，不必重挂订阅（重挂会叠加 Disposed 订阅）。
    /// </remarks>
    private static void EnterPaintFree(Control control, SkinState state)
    {
        if (state.PaintFree) return;
        state.PaintFree = true;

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

    /// <summary>C1：自绘外壳族的原生控件准备（去平台 3D 边；内容仍由控件自身绘制）。</summary>
    private static void PrepareCustomShell(Control control)
    {
        switch (control)
        {
            case Button button:
                button.FlatStyle = FlatStyle.Flat;
                button.UseVisualStyleBackColor = false;
                button.FlatAppearance.BorderSize = 0;
                button.BackgroundImageLayout = ImageLayout.Stretch;
                break;
            case CheckBox checkBox:
                checkBox.FlatStyle = FlatStyle.Flat;
                checkBox.UseVisualStyleBackColor = false;
                checkBox.BackgroundImageLayout = ImageLayout.Stretch;
                break;
        }
    }
}
