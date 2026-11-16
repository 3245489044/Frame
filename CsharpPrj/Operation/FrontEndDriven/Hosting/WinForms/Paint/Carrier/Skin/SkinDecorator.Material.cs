#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using Card.Contract.Plan;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using ContractFramework.Runtime;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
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

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// 皮肤装饰器·材质分部：材质解析（声明→族槽→目录→全局）、批次汇总、降级可见化与通道判定。
/// <para>解析只调一次 <see cref="SurfaceMaterialResolver.Resolve"/>；宿主只把「各级命中情况」查成结构事实。</para>
/// </summary>
public static partial class SkinDecorator
{
    /// <summary>控件当前生效材质（未挂载 ⇒ null；断言/诊断读取面）。</summary>
    /// <param name="control">目标控件。</param>
    public static ResolvedMaterial? MaterialOf(Control? control)
        => control is not null && States.TryGetValue(control, out var state) ? state.Session?.Material : null;

    /// <summary>
    /// 控件所属换肤通道（唯一判据入口：绘制与断言共用；禁在断言侧再组合白名单 + 材质）。
    /// <para>取值域 = 框架 <see cref="SurfaceChannelKind"/>，判定 = <see cref="UiChannelPolicy"/>；
    /// 本方法只补「控件 → 族」这一层载体事实，宿主不再持有通道规则。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    public static SurfaceChannelKind ResolveChannel(Control? control) => ResolveChannel(control, null, null);

    /// <summary>同一判据的带族重载（装配期已有族声明时禁再解析一次）。</summary>
    private static SurfaceChannelKind ResolveChannel(
        Control? control, ISurfaceDescriptor? descriptor, SurfaceControlFamilySpec? family)
    {
        if (control is null) return SurfaceChannelKind.Unsupported;
        family ??= WinFormsControlFamilyMap.Resolve(control, descriptor?.Type);
        return ResolveChannelOf(family);
    }

    /// <summary>
    /// 族声明 → 通道（**唯一映射**：判定在 Card，机制层只把结果翻成对外词）。
    /// </summary>
    /// <param name="family">族声明（可空 ⇒ 不支持）。</param>
    public static SurfaceChannelKind ResolveChannelOf(SurfaceControlFamilySpec? family)
        => ToChannelKind(UiChannelPolicy.Decide(StrategyWordOf(family?.Strategy)));

    /// <summary>族策略 → Card 中性词（唯一映射点；不构成第二套判定）。</summary>
    private static UiControlStrategy StrategyWordOf(SurfaceStrategy? strategy) => strategy switch
    {
        SurfaceStrategy.OwnerDrawContainer => UiControlStrategy.OwnerDrawContainer,
        SurfaceStrategy.PropertyFace => UiControlStrategy.PropertyFace,
        SurfaceStrategy.NativeSubclass => UiControlStrategy.NativeSubclass,
        SurfaceStrategy.CustomPaint => UiControlStrategy.CustomPaint,
        SurfaceStrategy.InheritParent => UiControlStrategy.InheritParent,
        _ => UiControlStrategy.Unsupported,
    };

    /// <summary>Card 通道词 → 对外枚举（唯一翻译点）。</summary>
    private static SurfaceChannelKind ToChannelKind(UiPipelineChannel channel) => channel switch
    {
        UiPipelineChannel.OwnerDraw => SurfaceChannelKind.OwnerDraw,
        UiPipelineChannel.Property => SurfaceChannelKind.Property,
        _ => SurfaceChannelKind.Unsupported,
    };

    /// <summary>通道 → 对外词（**唯一翻译点**）：台账/明细载荷都读它，禁在别处手写 <c>"property"</c>。</summary>
    /// <param name="channel">换肤通道。</param>
    private static string ChannelWord(SurfaceChannelKind channel) => channel switch
    {
        SurfaceChannelKind.OwnerDraw => "owner-draw",
        SurfaceChannelKind.Property => "property",
        _ => "unsupported",
    };

    /// <summary>是否属于 owner-draw 白名单（**兼容别名**：委托 <see cref="ResolveChannel"/>，不构成第二套判据）。</summary>
    /// <param name="control">目标控件。</param>
    public static bool IsOwnerDrawSupported(Control? control)
        => ResolveChannel(control) == SurfaceChannelKind.OwnerDraw;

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

    /// <summary>
    /// 声明材质：**一次 <see cref="SurfaceMaterialResolver.Resolve"/> 调用**得到闭合三态（不再手工三级 if）。
    /// <para>段序与键规则全在框架：声明 → 族槽 → 目录 → 全局 → Pending/Unresolved；宿主只负责把
    /// 「各级是否命中 + 命中到什么」查成结构事实（<see cref="SurfaceMaterialQuery"/>）。</para>
    /// <para>通道分流在调用前完成：<paramref name="needsDrawMaterial"/> 为 false（属性通道 / 未登记族）时
    /// 不进 Resolver、不产生 binding、不记缺口；逐控件行只留 Debug，Info 面由一次遍历一条汇总承担。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    /// <param name="descriptor">描述符。</param>
    /// <param name="family">族声明（可空 = 未登记族）。</param>
    /// <param name="channel">该控件的通道（<see cref="ResolveChannel"/> 的同一事实；台账与日志都读它）。</param>
    /// <param name="needsDrawMaterial">是否需要绘制材质（owner-draw 或自绘外壳族）。</param>
    private static ResolvedMaterial? ResolveDeclaredMaterial(
        Control control, ISurfaceDescriptor descriptor, SurfaceControlFamilySpec? family,
        SurfaceChannelKind channel, bool needsDrawMaterial)
    {
        var controlType = control.GetType().Name;
        if (!needsDrawMaterial)
        {
            // 不需要绘制材质：这不是缺口，也不占 MaterialMissLogged 的「每控件一条」去重位。
            // 通道必须是**实读**的（属性通道 / 未登记族），不得在日志里一律写 property——
            // 否则「台账说属性通道、Attach 却已经不给它着色、判据说永不换肤」三处再次互斥。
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
                    channel = ChannelWord(channel),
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
        // 材质身份入批（判据：backdrop 层只该出现在卡面这一层；区域层 0 层）。
        MaterialBatch.NoteMaterial(bound.Material);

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
    /// <para>批次边界 = 帧采集入口（<c>CaptureWindow(Form, IKeyedChangeCache&lt;Control, SurfaceCardGeometry&gt;?)</c>）与显式重挂遍历
    /// （<c>RefreshAttached</c>）。装饰发生在渲染阶段、采集在随后一拍收口，因此二者之间不跨批。</para>
    /// <para>计数口径与逐控件行一致：每个进入 <c>ResolveDeclaredMaterial</c> 的控件记一次，
    /// <c>byType</c> 之和恒等于 <c>total</c>（判据可复算，不靠正文解析）。只在本层的 UI 线程调用点读写。</para>
    /// </summary>
    private static readonly MaterialDecisionBatch MaterialBatch = new();

    /// <summary>本批材质判定去向（互斥闭集；四者之和 = 遍历控件数）。</summary>
    private enum MaterialDecisionKind
    {
        /// <summary>需要绘制材质且解析为 Bound。</summary>
        Applicable,

        /// <summary>不需要绘制材质（属性通道；或族未登记 ⇒ 同样不需要，但「永不换肤」的健康判据见 Judge）。</summary>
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

        /// <summary>材质身份 → 控件数（判据：套娃 = 同一屏上多个区域的材质各带 backdrop 层）。</summary>
        internal readonly Dictionary<string, int> ByMaterial = new(StringComparer.Ordinal);

        /// <summary>本批出现的材质里，层栈含 <c>backdrop</c> 的**去重**材质集合。</summary>
        internal readonly HashSet<string> BackdropMaterials = new(StringComparer.Ordinal);

        /// <summary>上述去重材质的 backdrop 层数之和（按材质去重 ⇒ 嵌套层数增加不会放大它）。</summary>
        internal int BackdropLayers;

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

        /// <summary>
        /// 记一次实际生效的材质（<c>byType</c> 只回答「什么控件」，材质身份必须单独记，
        /// 否则「谁带了 backdrop」永远看不见）。
        /// <para>判据（可证伪「又套回去了」）：卡面那层 <c>backdrop=1</c>，容器/区域层 <c>0</c>；
        /// 嵌套 n 从 1 变 3，<see cref="BackdropLayers"/> 不得变化（按材质去重，不按控件计）。</para>
        /// </summary>
        internal void NoteMaterial(ResolvedMaterial? material)
        {
            if (material is null) return;
            var id = material.MaterialId;
            if (string.IsNullOrEmpty(id)) id = material.Slot;
            if (string.IsNullOrEmpty(id)) return;

            ByMaterial.TryGetValue(id, out var count);
            ByMaterial[id] = count + 1;
            var layers = 0;
            var stack = material.Layers;
            for (var i = 0; i < stack.Count; i++)
            {
                if (string.Equals(stack[i].Primitive, "backdrop", StringComparison.OrdinalIgnoreCase)) layers++;
            }

            // 注释与代码必须同义：只有层栈里**真的含** backdrop 的材质才进这个集合。
            // 旧实现先 Add 再数层，于是「本批材质数」冒充「带 backdrop 的材质数」，
            // 判据「区域层 0 层 / 只有卡面那层有」不可复算（3 个材质、1 层 backdrop 也能同时成立）。
            if (layers == 0) return;
            if (!BackdropMaterials.Add(id)) return;
            BackdropLayers += layers;
        }

        internal void Reset()
        {
            Applicable = NotApplicable = Pending = Unresolved = Resolved = 0;
            ByType.Clear();
            ByMaterial.Clear();
            BackdropMaterials.Clear();
            BackdropLayers = 0;
        }
    }

    /// <summary>
    /// 上次已落盘汇总的内容键（<c>scope|total|resolved|byType|byMaterial</c>）：与本次逐字相同 ⇒ 本批不落盘，只计折叠。
    /// <para>键取内容而非时间：同一棵确定性子树无变更时，每帧重算出的汇总是逐字段相同的；
    /// 1 秒窗口挡不住它（两次采集本身就可能相隔数秒），只有「内容相同才折叠」才能消掉「同一条事实被当成两次观测」。</para>
    /// </summary>
    private static string? _lastMaterialSummaryKey;

    /// <summary>内容键未变而被折叠的批次数（随下一条汇总回填 <c>folded</c>，禁静默省略）。</summary>
    private static long _foldedMaterialSummaries;

    /// <summary>
    /// 收口一次装饰遍历：把本批计数压成一条 Info（<c>SkinDecorator_material_summary</c>）。
    /// <para>空批不落盘（没有遍历 ⇒ 没有汇总，禁「无事件也报一条」）。</para>
    /// <para><paramref name="scope"/> = 收口点（调用方方法名）：不同收口点的批次互不折叠，
    /// 同一收口点产出的相同汇总只落盘一次。</para>
    /// </summary>
    private static void FlushMaterialSummary([CallerMemberName] string scope = "")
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
        // 材质身份（按控件数降序、同数按 id）：`byType` 与材质无关，单看它永远看不出「区域也拿了卡面材质」。
        var byMaterial = string.Join(
            ",",
            batch.ByMaterial.OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Key + "=" + pair.Value));
        var backdropMaterials = batch.BackdropMaterials.Count;
        var backdropLayers = batch.BackdropLayers;
        var total = applicable + notApplicable + pending + unresolved;
        batch.Reset();

        // 折叠闸：汇总的每个字段都是这批遍历的确定函数 ⇒ 内容键相同即「没有新事实」。
        var key = scope + "|" + total + "|" + resolved + "|" + byType + "|" + byMaterial;
        if (string.Equals(key, _lastMaterialSummaryKey, StringComparison.Ordinal))
        {
            _foldedMaterialSummaries++;
            return;
        }
        _lastMaterialSummaryKey = key;
        var folded = _foldedMaterialSummaries;
        _foldedMaterialSummaries = 0;

        FrontEndDrivenLog.Log("SkinDecorator_material_summary", new
        {
            scope,
            total,
            applicable,
            notApplicable,
            pending,
            unresolved,
            resolved,
            byType,
            byMaterial,
            // 嵌套 n 层容器：backdropMaterials/backdropLayers 应恒为「只有卡面那层」的值（区域层 0 层）。
            backdropMaterials,
            backdropLayers,
            folded,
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

    /// <summary>解析器是否把该面记为「alpha 被压平」（唯一判据 = 材质 issues 的 face-degraded + alpha-opaque-only）。</summary>
    private static bool HasAlphaOpaqueFlattening(ResolvedMaterial material)
    {
        foreach (var issue in material.Issues)
        {
            if (!string.Equals(issue.Code, "face-degraded", StringComparison.Ordinal)) continue;
            if (issue.Detail.IndexOf(
                    UiAlphaPolicyRules.ReasonAlphaOpaqueOnly, StringComparison.Ordinal) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// C2 降级可见化（**一次判定、一条日志**）：
    /// <c>belowMinimum</c> = 越过族契约最低档；<c>glassSimulationLost</c> = 当前档位不再是玻璃仿真；
    /// <c>opaqueFlattened</c> = 属性通道的 alpha 被预合成（L2，诊断 07 A3 的静默平涂）。
    /// <para>三者在 <c>MinimumStep=L2SolidFace</c> 时并不等价（前两者都假、第三者为真），故三个判定位都进去重键。</para>
    /// <para>去重键 = 族 + 材质 + 档位 + 三个判定位：换档/换材质会重新提示，状态恢复后再次降级也会重新提示。</para>
    /// </summary>
    private static void LogFaceDegradation(Control control, SurfaceControlFamilySpec family, ResolvedMaterial material)
    {
        var step = material.FallbackStep;
        var belowMinimum = !SurfaceFallbackStepPolicy.MeetsMinimum(step, family.MinimumStep);
        var glassSimulationLost = step > SurfaceFallbackStep.L2SolidFace;
        // 第三判位（诊断 07 A3）：属性通道的 alpha 被预合成（L2）既不越过族最低档、也不「丢失玻璃仿真」，
        // 两道旧判位都为假 ⇒ 平涂静默。这里只认解析器给出的结构事实（issues 里的 alpha-opaque-only）。
        var opaqueFlattened = step == SurfaceFallbackStep.L2SolidFace
                              && ResolveChannelOf(family) == SurfaceChannelKind.Property
                              && HasAlphaOpaqueFlattening(material);

        var state = FaceDiagnosticLogged.GetValue(control, static _ => new FaceDiagnosticState());
        if (!belowMinimum && !glassSimulationLost && !opaqueFlattened)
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
            glassSimulationLost ? "1" : "0",
            opaqueFlattened ? "1" : "0");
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

    /// <summary>
    /// 属性通道材质：段序（声明 Id → 声明 Name → 全局属性材质）的**唯一实现在 <see cref="SurfacePropertyMaterialPolicy"/>**，此处只转发。
    /// <para>族属性槽与「未登记族的兼容回退」由装配分部（<c>Attach</c>）按族登记状态处理，故本入口按
    /// 「已登记族、无族槽」调用：既不在这里第二次决定族槽，也不重复兼容规则
    /// （该规则在 <see cref="SurfacePropertyMaterialSource.LegacyFallbackOverride"/> 处打标）。</para>
    /// </summary>
    private static ResolvedMaterial? SelectPropertyMaterial(ISurfaceDescriptor descriptor)
        => SurfacePropertyMaterialPolicy.Resolve(
            descriptor.Id, descriptor.Name, familySlot: null, familyRegistered: true).Material;
}
