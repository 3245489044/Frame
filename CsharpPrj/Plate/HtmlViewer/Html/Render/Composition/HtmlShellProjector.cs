#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Modules.Parsing.Markup;
using UiBackend.Abstractions;

namespace UiBackend.Html;

/// <summary>
/// 通用页面布局壳投影器 —— 把「布局壳模板（layoutShell）+ 切换器（seg）+ 浮层拼接（overlay）」的通用模板投影下沉到通用框架：
/// 纯模板投影 + 片段拼接，**零领域类型依赖**（不感知视图枚举 / 业务数据模型）。
/// 切换器项（key/label）与领域树/历史片段由宿主提供；布局结构由模板承担（改模板即改 UI，不改 C#）。
/// [下沉自 Agent.Launcher ConversationPageRenderer 的 Render/RenderSelector 通用部分，已通用化]
/// </summary>
public static class HtmlShellProjector
{
    /// <summary>
    /// 渲染切换器（segGroup 模板）：<paramref name="items"/> 为 (键, 标签) 列表，当前项（= <paramref name="currentKey"/>）标 .active。
    /// <para>
    /// 选中态同时投影为 <c>selected</c>（配合模板 <c>data-select-slot="view"</c> + <c>{?selected} data-selected{/}</c>），
    /// 使「当前作用域」成为可回投的选择态（页面回投 <c>uiState.select</c> 的 view 槽），
    /// 不再依赖后端进程级全局槽猜当前视图。
    /// </para>
    /// </summary>
    public static UiMarkup RenderSelector(
        IReadOnlyDictionary<string, string> templates,
        IReadOnlyList<(string Key, string Label)> items,
        string currentKey,
        UiComponentCatalog? catalog = null,
        string? rowComponent = null)
    {
        var rows = new List<object?>(items?.Count ?? 0);
        if (items is not null)
        {
            foreach (var (key, label) in items)
            {
                var isCurrent = key == currentKey;
                var model = UiModel.New();
                model["type"] = key;
                // 锚点由声明视图键派生（唯一出口）：禁止模板再自拼 viewType-{type} 这类无渲染来源的字面量。
                model["anchor"] = "view-" + key;
                model["label"] = label;
                model["currentView"] = currentKey;
                model["active"] = UiModel.Flag(isCurrent);
                model["selected"] = UiModel.Flag(isCurrent);
                rows.Add(catalog?.Apply(rowComponent, model) ?? model);
            }
        }

        return HtmlTemplateEngine.RenderMarkup(templates, "segGroup",
            new Dictionary<string, object?> { ["items"] = rows });
    }

    /// <summary>
    /// 渲染「上下分栏」壳（<c>splitShell</c> 模板）：上栏（<c>{nodes|raw}</c>）+ 下栏（<c>{history|raw}</c>）。
    /// 典型用途：观测面板（节点聚拢）叠于会话流之上；两栏片段由宿主已渲染好，本方法只做模板拼接。
    /// 缺模板 → 返回空片段（调用方据此回退纯内容）。
    /// </summary>
    /// <param name="templates">模板集（含 <c>splitShell</c> 键）。</param>
    /// <param name="primary">上栏片段（如节点面板）。</param>
    /// <param name="secondary">下栏片段（如会话历史 / 对话流）。</param>
    public static UiMarkup RenderPaneSplit(
        IReadOnlyDictionary<string, string> templates,
        UiMarkup primary,
        UiMarkup secondary)
        => HtmlTemplateEngine.RenderMarkup(templates, "splitShell",
            new Dictionary<string, object?>
            {
                ["nodes"] = primary,
                ["history"] = secondary,
            });

    /// <summary>
    /// 视图根包装：根携带 <c>data-view-root</c> + 稳定键（视图键缺失 ⇒ 抛，禁止无根降级）。
    /// <para>C6：窄档容器查询 CSS 由声明驱动动态注入（<see cref="UiLayoutProjection.NarrowCss"/>），
    /// 资源 CSS 内不再存在阈值字面量回落。</para>
    /// </summary>
    public static string RenderViewRoot(string shellHtml, string? viewKey, UiLayoutSpec? layout = null)
    {
        if (string.IsNullOrWhiteSpace(viewKey))
            throw new ArgumentException("视图根必须携带视图键（无根降级已下线）", nameof(viewKey));
        var narrowCss = layout is null ? string.Empty : UiLayoutProjection.NarrowCss(layout);
        var narrowStyle = narrowCss.Length == 0
            ? string.Empty
            : "<style data-layout-narrow=\"true\">" + narrowCss + "</style>";
        return UiViewSkeleton.Wrap(viewKey!.Trim(), narrowStyle + shellHtml);
    }


    /// <summary>壳槽位值（**类型化**：片段 vs 纯文本在编译期分开）。整页壳与区域节点装配共用本记录 ⇒ 单源。</summary>
    public sealed record UiShellSlots(
        UiMarkup Selector,
        UiText Title,
        UiMarkup Subtitle,
        UiMarkup Tree,
        UiMarkup Composer,
        UiMarkup Overlay,
        UiMarkup? PollAttrs = null)
    {
        /// <summary>空壳（未声明的槽全部为空）。</summary>
        public static UiShellSlots Empty { get; } = new(
            UiMarkup.Empty, new UiText(string.Empty), UiMarkup.Empty,
            UiMarkup.Empty, UiMarkup.Empty, UiMarkup.Empty);
    }

    /// <summary>
    /// 声明驱动的容器壳（视图作用域）：容器集来自视图程序（<c>containers[]</c>），内容按容器键供给；
    /// 未声明的容器不产出（结构上不存在 ⇒ 无需清理）。
    /// <para>框架只认结构位（<c>main</c> 为内容壳；<c>seg/head/subhead/aside/overlay</c> 为壳槽），零领域视图词。</para>
    /// <para>槽位值类型化（<see cref="UiShellSlots"/>）：纯文本槽只能给 <see cref="UiText"/>，片段槽只能给
    /// <see cref="UiMarkup"/> ⇒ 「片段当文本再编码」在编译期不可表达。</para>
    /// </summary>
    public static string RenderContainerShell(
        IReadOnlyDictionary<string, string> templates,
        IReadOnlyList<UiViewContainer> containers,
        UiShellSlots slots,
        IReadOnlyDictionary<string, UiMarkup> contents,
        IReadOnlyList<(string Key, UiNode Root)> bubbles,
        string? refreshTitle = null,
        string? viewKey = null,
        IReadOnlyDictionary<string, SurfaceContainerMarkup>? markup = null,
        Func<string, string>? materialClassForSlot = null,
        LayoutPlan? plan = null,
        IReadOnlyDictionary<string, string>? absent = null,
        string? layoutError = null)
        => RenderContainerShellNodes(
            templates, containers, slots, ToNodeContents(contents), bubbles, refreshTitle, viewKey,
            markup, materialClassForSlot, plan, absent, layoutError);

    /// <summary>
    /// 声明驱动容器壳（**节点内容版**）：主区内容已为 <see cref="UiNode"/> 语义树（零 HTML→节点回解析）；
    /// 只在此处做最终载体序列化（唯一字符串出口）。
    /// </summary>
    public static string RenderContainerShellNodes(
        IReadOnlyDictionary<string, string> templates,
        IReadOnlyList<UiViewContainer> containers,
        UiShellSlots slots,
        IReadOnlyDictionary<string, IReadOnlyList<UiNode>> contents,
        IReadOnlyList<(string Key, UiNode Root)> bubbles,
        string? refreshTitle = null,
        string? viewKey = null,
        IReadOnlyDictionary<string, SurfaceContainerMarkup>? markup = null,
        Func<string, string>? materialClassForSlot = null,
        LayoutPlan? plan = null,
        IReadOnlyDictionary<string, string>? absent = null,
        string? layoutError = null)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var present = new HashSet<string>(containers.Select(static c => c.Key), StringComparer.Ordinal);

        string Slot(string suffix) => UiViewContainerSlots.RegionKey(suffix);

        SurfaceContainerMarkup? Structure(string key)
            => markup is not null && markup.TryGetValue(key, out var found) ? found : null;

        // 未声明壳槽的可见回退：文本类槽（head/subhead）缺容器时不得整段消失（结构性槽不声明即不存在）。
        // 回退节点作为主区前置子节点进入同一棵树 ⇒ 整页壳与写回树共用一次装配。
        var prefix = new List<UiNode>(2);
        if (!present.Contains(Slot("head")) && !slots.Title.IsEmpty)
            prefix.Add(UndeclaredSlotNode(Slot("head"), MarkupTag.Text(slots.Title)));
        if (!present.Contains(Slot("subhead")) && !slots.Subtitle.IsEmpty)
            prefix.Add(UndeclaredSlotNode(Slot("subhead"), ShellSlotValue(slots, UiViewContainerSlot.SubHead).Html));

        // 主区内容 = 与增量写回同一棵子树（容器循环 / 流跳过 / 缺席 / 格位只有一份实现）。
        var main = UiFragmentWriter.Serialize(ComposeMainRootNodes(
            containers, slots, contents, bubbles, markup, materialClassForSlot,
            plan, absent, layoutError, prefix.Count == 0 ? null : prefix));

        string ShellSlot(string key, string fallbackClass, UiMarkup body, string surfaceSlot)
            => UiFragmentWriter.Serialize(BuildContainerNode(
                key, fallbackClass, new[] { UiNode.Markup(body) }, Structure(key), surfaceSlot, materialClassForSlot));

        var selectorRegion = present.Contains(Slot("seg"))
            ? ShellSlot(Slot("seg"), "seg region", slots.Selector, string.Empty)
            : string.Empty;
        var titleRegion = present.Contains(Slot("head"))
            ? MarkupPresets.LabelledSpan(Slot("head"), ShellSlotValue(slots, UiViewContainerSlot.Head).Html)
            : string.Empty;
        var subtitleRegion = present.Contains(Slot("subhead"))
            ? MarkupPresets.LabelledSpan(Slot("subhead"), ShellSlotValue(slots, UiViewContainerSlot.SubHead).Html)
            : string.Empty;
        var treeRegion = present.Contains(Slot("aside"))
            ? ShellSlot(Slot("aside"), "region", slots.Tree, SurfaceSlotOf(UiViewContainerSlot.Aside))
            : string.Empty;
        var overlayRegion = present.Contains(Slot("overlay"))
            ? ShellSlot(Slot("overlay"), "region", slots.Overlay, SurfaceSlotOf(UiViewContainerSlot.Overlay))
            : string.Empty;

        var html = HtmlTemplateEngine.Render(templates, "layoutShell",
            new Dictionary<string, object?>
            {
                ["selector"] = UiMarkup.Trusted(selectorRegion),
                ["title"] = UiMarkup.Trusted(titleRegion),
                ["subtitle"] = UiMarkup.Trusted(subtitleRegion),
                ["tree"] = UiMarkup.Trusted(treeRegion),
                ["history"] = UiMarkup.Trusted(main),
                ["overlay"] = UiMarkup.Trusted(overlayRegion),
                ["pollAttrs"] = slots.PollAttrs ?? UiMarkup.Empty,
                ["refreshTitle"] = refreshTitle ?? string.Empty,
                ["hasTree"] = present.Contains(Slot("aside")),
            });

        return RenderViewRoot(html, viewKey, plan?.Grid);
    }

    /// <summary>结构槽 → 语义表面槽（材质类解析键；与容器派生槽同词表，禁第二套命名）。</summary>
    /// <param name="slot">容器结构槽。</param>
    private static string SurfaceSlotOf(UiViewContainerSlot slot)
        => slot switch
        {
            UiViewContainerSlot.Stream => "stream_surface",
            UiViewContainerSlot.Aside => "sidebar_surface",
            UiViewContainerSlot.Composer => "composer_surface",
            UiViewContainerSlot.Overlay => "overlay_surface",
            UiViewContainerSlot.Main => "panel_surface",
            // 区域容器（L2）只承载「一块有边界的区域底色」：槽位独立成 region_surface，
            // 不再复用卡面槽 panel_surface（否则整套 8 层材质 + 5 类 decor 在每个区域重复一遍）。
            UiViewContainerSlot.Content => "region_surface",
            // 无结构槽语义 ⇒ **显式哨兵**（不靠「当前档位恰好无映射」的缺失当机制）。
            _ => "material_none",
        };

    /// <summary>页面视图宿主（<c>data-name=ui-root</c>）：唯一挂载点；整页首挂载包一层，视图切换只投影其子集。</summary>
    public static string RenderViewHost(string viewRootHtml)
        => MarkupTag.Element(
            "div",
            new MarkupAttrBatch().Class("view-host", "view-host").Name(UiViewSkeleton.DefaultRootName),
            UiMarkup.Trusted(viewRootHtml));

    /// <summary>气泡段包裹（单源）：段根带稳定 <c>data-key</c> ⇒ 流原语可按段键定点更新/追加。</summary>
    public static string WrapStreamSection(string key, UiMarkup html)
        => MarkupPresets.StreamItem(key, html.Html);

    /// <summary>主区容器键（<c>region-main</c>）：网格容器 + 区域容器父级（唯一装配点）。</summary>
    public static readonly string MainRegionKey = UiViewContainerSlots.RegionKey("main");

    /// <summary>
    /// 主区根节点（**单树装配**）：<c>region-main</c> 的子节点 = 前置回退节点 + 本拍 present 的区域容器。
    /// <para>缺席 = 子树中不存在该容器（由键控对齐删除旧容器；不新增 remove 动词）；缺席集合以
    /// <c>data-absent="key:reason;…"</c> 挂在主区根上 ⇒ 否定结果仍有可见载体（TH-23）。</para>
    /// <para>整页壳与写回树共用本节点 ⇒ 容器循环 / 流跳过 / 缺席 / 格位只有一份实现。</para>
    /// </summary>
    public static UiNode ComposeMainRoot(
        IReadOnlyList<UiViewContainer> containers,
        UiShellSlots slots,
        IReadOnlyDictionary<string, UiMarkup>? contents,
        IReadOnlyList<(string Key, UiNode Root)>? bubbles,
        IReadOnlyDictionary<string, SurfaceContainerMarkup>? markup = null,
        Func<string, string>? materialClassForSlot = null,
        LayoutPlan? plan = null,
        IReadOnlyDictionary<string, string>? absent = null,
        string? layoutError = null,
        IReadOnlyList<UiNode>? prefixChildren = null)
        => ComposeMainRootNodes(
            containers, slots, ToNodeContents(contents), bubbles, markup, materialClassForSlot,
            plan, absent, layoutError, prefixChildren);

    /// <summary>主区根节点（**节点内容版**）：内容已是语义节点树，装配零解析。</summary>
    public static UiNode ComposeMainRootNodes(
        IReadOnlyList<UiViewContainer> containers,
        UiShellSlots slots,
        IReadOnlyDictionary<string, IReadOnlyList<UiNode>>? contents,
        IReadOnlyList<(string Key, UiNode Root)>? bubbles,
        IReadOnlyDictionary<string, SurfaceContainerMarkup>? markup = null,
        Func<string, string>? materialClassForSlot = null,
        LayoutPlan? plan = null,
        IReadOnlyDictionary<string, string>? absent = null,
        string? layoutError = null,
        IReadOnlyList<UiNode>? prefixChildren = null)
    {
        ArgumentNullException.ThrowIfNull(containers);
        ArgumentNullException.ThrowIfNull(slots);

        var streamNodes = BuildBubbleNodes(bubbles, materialClassForSlot);
        var regions = BuildRegionNodes(
            containers, slots, contents, streamNodes, markup, materialClassForSlot, plan?.Cells, absent);

        var surfaceSlot = SurfaceSlotOf(UiViewContainerSlot.Main);
        var structure = markup is not null && markup.TryGetValue(MainRegionKey, out var found) ? found : null;
        var (tag, attributes) = ContainerShape(
            MainRegionKey, "region", structure, surfaceSlot, materialClassForSlot, placement: null);

        if (plan is not null)
        {
            foreach (var pair in UiLayoutProjection.GridFaceAttributes(plan.Grid)) attributes.Add(pair);
        }

        // C6 fail-closed：网格面变量缺失时不得静默退化为块流/隐式列；把缺因并入可见错误出口。
        var gridProblems = new List<string>();
        if (plan is null && regions.Count > 0) gridProblems.Add("layout-plan-missing");
        else if (plan is not null) gridProblems.AddRange(UiLayoutProjection.GridStyleProblems(plan));
        var effectiveError = JoinLayoutCodes(layoutError, gridProblems);

        var absentSummary = AbsentSummary(containers, absent);
        if (absentSummary.Length != 0) attributes.Add(new KeyValuePair<string, string>("data-absent", absentSummary));
        if (!string.IsNullOrWhiteSpace(effectiveError))
            attributes.Add(new KeyValuePair<string, string>("data-layout-error", effectiveError));

        var children = new List<UiNode>((prefixChildren?.Count ?? 0) + regions.Count + 1);
        if (!string.IsNullOrWhiteSpace(effectiveError)) children.Add(LayoutErrorNode(effectiveError));
        if (prefixChildren is { Count: > 0 }) children.AddRange(prefixChildren);
        children.AddRange(regions);

        return NodeFrom(tag, attributes, children);
    }

    /// <summary>合并布局错误码（调用方既有码 + 网格面缺失码；去重保序）。</summary>
    private static string JoinLayoutCodes(string? existing, IReadOnlyList<string> extra)
    {
        if (extra.Count == 0) return existing ?? string.Empty;
        if (string.IsNullOrWhiteSpace(existing)) return string.Join("; ", extra);
        return existing + "; " + string.Join("; ", extra);
    }

    /// <summary>缺席摘要（否定结果的显式载体，TH-23）：<c>key:reason</c> 按声明序以 <c>;</c> 连接。</summary>
    private static string AbsentSummary(
        IReadOnlyList<UiViewContainer> containers,
        IReadOnlyDictionary<string, string>? absent)
    {
        if (absent is null || absent.Count == 0) return string.Empty;
        var parts = new List<string>(absent.Count);
        foreach (var container in containers)
        {
            if (absent.TryGetValue(container.Key, out var reason)) parts.Add(container.Key + ":" + reason);
        }

        return string.Join(";", parts);
    }

    /// <summary>气泡片段（唯一构造点）：空集 ⇒ 空集；材质类与 <c>data-surface</c> 同处决策。</summary>
    private static IReadOnlyList<UiNode> BuildBubbleNodes(
        IReadOnlyList<(string Key, UiNode Root)>? bubbles,
        Func<string, string>? materialClassForSlot)
    {
        if (bubbles is null || bubbles.Count == 0) return Array.Empty<UiNode>();

        var surfaceSlot = SurfaceSlotOf(UiViewContainerSlot.Main);
        var cardClass = materialClassForSlot?.Invoke(surfaceSlot) ?? string.Empty;
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (cardClass.Length != 0) attributes["class"] = cardClass;
        attributes["data-surface"] = surfaceSlot;

        var children = new List<UiNode>(bubbles.Count);
        foreach (var section in bubbles) children.Add(section.Root);
        return new[] { UiNode.Element("div", attributes: attributes, children: children) };
    }

    /// <summary>区域容器节点集（**唯一容器循环**）：壳槽/主区跳过；流容器只取气泡段；缺席不产容器。</summary>
    private static List<UiNode> BuildRegionNodes(
        IReadOnlyList<UiViewContainer> containers,
        UiShellSlots slots,
        IReadOnlyDictionary<string, IReadOnlyList<UiNode>>? containerContents,
        IReadOnlyList<UiNode> streamNodes,
        IReadOnlyDictionary<string, SurfaceContainerMarkup>? markup,
        Func<string, string>? materialClassForSlot,
        IReadOnlyDictionary<string, UiPlacement>? placements,
        IReadOnlyDictionary<string, string>? absent)
    {
        var contents = containerContents ?? new Dictionary<string, IReadOnlyList<UiNode>>(StringComparer.Ordinal);
        var composed = new List<UiNode>(containers.Count);
        foreach (var container in containers)
        {
            var slot = UiViewContainerSlots.Classify(container);
            if (slot == UiViewContainerSlot.Main || UiViewContainerSlots.IsShellSlot(slot)) continue;
            if (slot == UiViewContainerSlot.Stream) EnsureStreamHasNoContent(container.Key, contents);
            // 缺席 = 子树中不存在该容器（键控对齐删除旧容器；缺席集合由主区根 data-absent 承载）。
            if (absent is not null && absent.ContainsKey(container.Key)) continue;

            var children = ComposeBodyNodes(slot, container.Key, contents, slots, streamNodes);
            SurfaceContainerMarkup? structure = null;
            var hasStructure = markup is not null && markup.TryGetValue(container.Key, out structure);
            var placement = placements is not null && placements.TryGetValue(container.Key, out var found)
                ? found
                : (UiPlacement?)null;
            // 格位属性必须落在每个容器上（无结构标记时也包一层 div ⇒ 容器恒有 data-name 可键控删除）。
            composed.Add(BuildContainerNode(
                container.Key,
                container.IsStream ? "region stream" : "region",
                children,
                hasStructure ? structure : null,
                SurfaceSlotOf(slot),
                materialClassForSlot,
                placement));
        }

        return composed;
    }

    /// <summary>
    /// 槽位 → 内容（**唯一决策**，两条出口共用）：壳槽取壳值；流槽取气泡段（同名内容 ⇒ 守卫 throw）；
    /// 其余取容器内容（缺 ⇒ 空集）。<paramref name="streamNodes"/> 仅流槽读取。
    /// </summary>
    private static IReadOnlyList<UiNode> ComposeBodyNodes(
        UiViewContainerSlot slot,
        string key,
        IReadOnlyDictionary<string, IReadOnlyList<UiNode>> contents,
        UiShellSlots slots,
        IReadOnlyList<UiNode> streamNodes)
    {
        if (UiViewContainerSlots.HasShellSource(slot))
            return new[] { UiNode.Markup(ShellSlotValue(slots, slot)) };
        if (slot == UiViewContainerSlot.Stream)
        {
            EnsureStreamHasNoContent(key, contents);
            return streamNodes;
        }

        return contents.TryGetValue(key, out var value) ? value : Array.Empty<UiNode>();
    }

    /// <summary>流容器内容守卫（**唯一实现**）：流内容只允许经 bubbles 提供；同名键进 contents ⇒ 内容与气泡双拼。</summary>
    private static void EnsureStreamHasNoContent<T>(string containerKey, IReadOnlyDictionary<string, T>? contents)
    {
        if (contents is null || !contents.ContainsKey(containerKey)) return;
        throw new InvalidOperationException(
            $"流容器 '{containerKey}' 的 contents 已含同名键（内容与气泡双拼；Stream 内容只允许经 bubbles 提供）");
    }

    /// <summary>壳槽 → 类型化值（**唯一映射**；纯文本位在这里编码一次）。</summary>
    private static UiMarkup ShellSlotValue(UiShellSlots slots, UiViewContainerSlot slot) => slot switch
    {
        UiViewContainerSlot.Seg => slots.Selector,
        UiViewContainerSlot.Head => UiMarkup.Trusted(MarkupTag.Text(slots.Title)),
        UiViewContainerSlot.SubHead => slots.Subtitle,
        UiViewContainerSlot.Aside => slots.Tree,
        UiViewContainerSlot.Composer => slots.Composer,
        UiViewContainerSlot.Overlay => slots.Overlay,
        _ => UiMarkup.Empty,
    };

    /// <summary>布局违规的可见出口（D 类：降级 + 可见；禁用「catch ⇒ Skip 静默保留旧 DOM」）。</summary>
    private static UiNode LayoutErrorNode(string codes)
        => UiNode.Element(
            "div",
            attributes: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["class"] = "layout-assert-failed",
                ["data-layout-error"] = codes,
            },
            children: new[] { UiNode.TextNode("layout-assert-failed: " + codes) });

    /// <summary>未声明壳槽的可见回退（节点形态；文本类槽不得静默丢弃，结构性槽不声明即不存在）。</summary>
    private static UiNode UndeclaredSlotNode(string key, string innerHtml)
        => BuildContainerNode(
            key,
            "shell-title",
            new[] { UiNode.Markup(UiMarkup.Trusted(innerHtml)) },
            structure: null,
            surfaceSlot: string.Empty,
            materialClassForSlot: null,
            extraData: new Dictionary<string, string>(StringComparer.Ordinal) { ["degrade"] = "slot-undeclared" });

    /// <summary>
    /// 容器结构位（**唯一形状决策**）：tag + 有序属性（class → data-name → data-surface → data-* → 格位 → 扩展）。
    /// <para>字符串出口与节点出口都只消费本方法 ⇒ 属性名/取值/顺序不可能分叉（DUP-1 归零的判据载体）。</para>
    /// </summary>
    private static (string Tag, List<KeyValuePair<string, string>> Attributes) ContainerShape(
        string key,
        string fallbackClass,
        SurfaceContainerMarkup? structure,
        string surfaceSlot,
        Func<string, string>? materialClassForSlot,
        UiPlacement? placement,
        IReadOnlyDictionary<string, string>? extraData = null)
    {
        var tokens = new List<string>();
        tokens.AddRange(fallbackClass.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (structure is not null) tokens.AddRange(structure.Class.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        // 材质身份单源：类与 data-surface 由同一个语义槽一次性决定（F1）；解析不到就不挂类，绝不用字面量兜底。
        if (surfaceSlot.Length != 0)
        {
            var materialClass = materialClassForSlot?.Invoke(surfaceSlot) ?? string.Empty;
            if (materialClass.Length != 0) tokens.Add(materialClass);
        }

        var attributes = new List<KeyValuePair<string, string>>(8)
        {
            new("class", string.Join(" ", tokens.Distinct(StringComparer.Ordinal))),
            new("data-name", key),
        };
        if (surfaceSlot.Length != 0) attributes.Add(new("data-surface", surfaceSlot));
        if (structure is not null)
        {
            foreach (var pair in structure.Attributes) attributes.Add(new("data-" + pair.Key, pair.Value));
        }

        // 格位单源（L3 零自动放置）：行/列/跨全落属性（缺席容器不在此路径产出）。
        if (placement is not null)
        {
            foreach (var pair in UiLayoutProjection.Attributes(placement.Value)) attributes.Add(pair);
            // 尺寸/可读形态单源：声明 maxHeight/overflow/minWidth → CSS 变量（CSS 侧零字面量）。
            var cellStyle = UiLayoutProjection.CellStyle(placement.Value);
            if (cellStyle.Length != 0) attributes.Add(new KeyValuePair<string, string>("style", cellStyle));
        }

        if (extraData is not null)
        {
            foreach (var pair in extraData) attributes.Add(new("data-" + pair.Key, pair.Value));
        }

        return (string.IsNullOrWhiteSpace(structure?.Tag) ? "div" : structure!.Tag, attributes);
    }

    /// <summary>容器节点（**唯一节点构造点**）：区域容器、壳槽与回退节点都经本方法。</summary>
    private static UiNode BuildContainerNode(
        string key,
        string fallbackClass,
        IReadOnlyList<UiNode> children,
        SurfaceContainerMarkup? structure,
        string surfaceSlot,
        Func<string, string>? materialClassForSlot,
        UiPlacement? placement = null,
        IReadOnlyDictionary<string, string>? extraData = null)
    {
        var (tag, attributes) = ContainerShape(
            key, fallbackClass, structure, surfaceSlot, materialClassForSlot, placement, extraData);
        return NodeFrom(tag, attributes, children);
    }

    /// <summary>节点发射（**唯一点**）：属性表 → 有序属性字典 → <see cref="UiNode"/>。</summary>
    private static UiNode NodeFrom(string tag, List<KeyValuePair<string, string>> attributes, IReadOnlyList<UiNode> children)
        => UiNode.Element(tag, attributes: ToAttributeMap(attributes), children: children);

    private static Dictionary<string, string> ToAttributeMap(List<KeyValuePair<string, string>> attributes)
    {
        var map = new Dictionary<string, string>(attributes.Count, StringComparer.Ordinal);
        foreach (var pair in attributes) map[pair.Key] = pair.Value;
        return map;
    }

    /// <summary>
    /// 片段内容 → 节点内容（**兼容适配器**：仅旧片段入口使用；节点入口零解析）。
    /// <para>片段根（Tag=""）⇒ 透传其子节点；纯文本根 ⇒ 单文本节点。</para>
    /// </summary>
    private static IReadOnlyDictionary<string, IReadOnlyList<UiNode>> ToNodeContents(
        IReadOnlyDictionary<string, UiMarkup>? contents)
    {
        var map = new Dictionary<string, IReadOnlyList<UiNode>>(StringComparer.Ordinal);
        if (contents is null) return map;
        foreach (var pair in contents)
        {
            var parsed = HtmlNodeParser.Parse(pair.Value.Html, preserveWhitespace: true);
            map[pair.Key] = parsed.IsText
                ? new[] { parsed }
                : parsed.Children ?? Array.Empty<UiNode>();
        }

        return map;
    }
}
