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

    /// <summary>视图根包装：根携带 <c>data-view-root</c> + 稳定键（视图键缺失 ⇒ 抛，禁止无根降级）。</summary>
    public static string RenderViewRoot(string shellHtml, string? viewKey)
    {
        if (string.IsNullOrWhiteSpace(viewKey))
            throw new ArgumentException("视图根必须携带视图键（无根降级已下线）", nameof(viewKey));
        return UiViewSkeleton.Wrap(viewKey!.Trim(), shellHtml);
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
        IReadOnlyDictionary<string, UiPlacement>? placements = null,
        IReadOnlyDictionary<string, string>? absent = null,
        UiLayoutSpec? layout = null)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var present = new HashSet<string>(containers.Select(static c => c.Key), StringComparer.Ordinal);

        string Slot(string suffix) => UiViewContainerSlots.RegionKey(suffix);

        string Block(string key, string fallbackClass, UiMarkup body, string surfaceSlot = "", Action<MarkupAttrBatch>? extra = null)
        {
            var structure = markup is not null && markup.TryGetValue(key, out var found) ? found : null;
            var tag = string.IsNullOrWhiteSpace(structure?.Tag) ? "div" : structure!.Tag;
            // 元素级材质下沉（B1）：骨架结构位自带语义槽 ⇒ 材质类由当前档位解析，不依赖容器键是否命中。
            var materialClass = surfaceSlot.Length == 0
                ? string.Empty
                : materialClassForSlot?.Invoke(surfaceSlot) ?? string.Empty;
            var cssClass = string.Join(" ", new[] { fallbackClass, structure?.Class, materialClass }
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.Ordinal));
            var attrs = new MarkupAttrBatch().Class(cssClass, fallbackClass).Name(key);
            if (surfaceSlot.Length > 0) attrs.Data("surface", surfaceSlot);
            if (structure is not null)
            {
                foreach (var pair in structure.Attributes) attrs.Data(pair.Key, pair.Value);
            }

            // 格位单源（L3 零自动放置）：行/列/跨全落属性；缺席区域带 hidden + 原因 ⇒ 不占网格。
            if (placements is not null && placements.TryGetValue(key, out var placement))
            {
                var reason = absent is not null && absent.TryGetValue(key, out var reasonCode) ? reasonCode : null;
                UiLayoutProjection.Apply(attrs, placement, reason);
            }

            extra?.Invoke(attrs);

            return MarkupTag.Element(tag, attrs, body);
        }

        var bubbleHtml = new StringBuilder();
        foreach (var section in bubbles ?? Array.Empty<(string Key, UiNode Root)>())
            bubbleHtml.Append(UiFragmentWriter.Serialize(section.Root));

        // 元素级材质下沉：气泡/卡片的统一承载点。无内容不产出空卡（禁空壳）。
        // 材质类唯一来源 = 语义槽 → 当前档材质（F1：不再写字面量兜底，避免类名与档位漂移）；
        // 未解析 ⇒ 只有 data-surface 属性（属性与类同出这一处决策，两条通道不可能各说一套）。
        var cardClass = materialClassForSlot?.Invoke("panel_surface") ?? string.Empty;
        var bubbleFragment = bubbleHtml.Length == 0
            ? UiMarkup.Empty
            : UiMarkup.Trusted(
                "<div" + (cardClass.Length == 0 ? string.Empty : " class=\"" + cardClass + "\"")
                + " data-surface=\"panel_surface\">" + bubbleHtml + "</div>");
        var mainInner = new StringBuilder();
        foreach (var container in containers)
        {
            var slot = UiViewContainerSlots.Classify(container);
            if (slot == UiViewContainerSlot.Main || UiViewContainerSlots.IsShellSlot(slot)) continue;

            // 取值来源单源 = ComposeBody（与 ComposeContentNodes 同一条决策）：流容器只取气泡段。
            var body = ComposeBody(slot, container.Key, contents, slots, bubbleFragment);
            mainInner.Append(Block(
                container.Key,
                container.IsStream ? "region stream" : "region",
                body,
                SurfaceSlotOf(slot)));
        }

        // 未声明壳槽的可见回退：文本类槽（head/subhead）缺容器时不得整段消失（结构性槽不声明即不存在）。
        var undeclaredSlot = new StringBuilder();
        if (!present.Contains(Slot("head")) && !slots.Title.IsEmpty)
            undeclaredSlot.Append(UndeclaredSlot(Slot("head"), MarkupTag.Text(slots.Title)));
        if (!present.Contains(Slot("subhead")) && !slots.Subtitle.IsEmpty)
            undeclaredSlot.Append(UndeclaredSlot(Slot("subhead"), ShellSlotValue(slots, UiViewContainerSlot.SubHead).Html));

        var main = Block(Slot("main"), "region", UiMarkup.Trusted(undeclaredSlot.Append(mainInner).ToString()),
            SurfaceSlotOf(UiViewContainerSlot.Main),
            attrs => ApplyGrid(attrs, layout));
        var selectorRegion = present.Contains(Slot("seg"))
            ? Block(Slot("seg"), "seg region", slots.Selector)
            : string.Empty;
        var titleRegion = present.Contains(Slot("head"))
            ? MarkupPresets.LabelledSpan(Slot("head"), ShellSlotValue(slots, UiViewContainerSlot.Head).Html)
            : string.Empty;
        var subtitleRegion = present.Contains(Slot("subhead"))
            ? MarkupPresets.LabelledSpan(Slot("subhead"), ShellSlotValue(slots, UiViewContainerSlot.SubHead).Html)
            : string.Empty;
        var treeRegion = present.Contains(Slot("aside"))
            ? Block(Slot("aside"), "region", slots.Tree, SurfaceSlotOf(UiViewContainerSlot.Aside))
            : string.Empty;
        var overlayRegion = present.Contains(Slot("overlay"))
            ? Block(Slot("overlay"), "region", slots.Overlay, SurfaceSlotOf(UiViewContainerSlot.Overlay))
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
            });

        return RenderViewRoot(html, viewKey);
    }

    /// <summary>网格容器属性（值 = 视图键；样式唯一来源 = 声明 layout_*，禁第二份 CSS 常量）。</summary>
    private static void ApplyGrid(MarkupAttrBatch attrs, UiLayoutSpec? layout)
    {
        if (layout is null || !layout.IsDeclared) return;
        attrs.Add(UiLayoutProjection.GridAttribute, layout.ViewKey);
        attrs.Add("style", layout.GridStyle);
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

    /// <summary>
    /// 容器内容装配（节点出口，**唯一实现**）：<c>containers[] × 壳槽 × 按容器键内容 ⇒ 容器键 → 节点</c>。
    /// <para><b>唯一判定层</b>：受信片段在本边界一次 <see cref="HtmlNodeParser.Parse"/> 收敛为真元素 + 纯文本，
    /// 树中不再出现 <see cref="UiNode.Raw"/> 节点 ⇒ 下游任何通道都不可能把 HTML 串当文本物化。</para>
    /// <para>仅带 <see cref="SurfaceContainerMarkup"/> 的容器外套结构 <c>&lt;tag&gt;</c> 节点（属性序 = class → data-name → data-surface → data-*）。</para>
    /// <para>材质身份（F1 单源）：与 <see cref="RenderContainerShell"/> 同一套「语义槽 → 当前档材质类」解析，
    /// 元素上同时落 <c>class="material-*"</c> 与 <c>data-surface</c>；类不再由结构标记另算一遍。</para>
    /// <para>槽位取值只经 <see cref="ComposeBody"/>（与 <see cref="RenderContainerShell"/> 同源）⇒ 两条路径不可能分叉。</para>
    /// </summary>
    public static IReadOnlyDictionary<string, UiNode> ComposeContentNodes(
        IReadOnlyList<UiViewContainer> containers,
        UiShellSlots shellSlots,
        IReadOnlyDictionary<string, UiMarkup>? containerContents,
        IReadOnlyDictionary<string, SurfaceContainerMarkup>? markup = null,
        Func<string, string>? materialClassForSlot = null,
        IReadOnlyDictionary<string, UiPlacement>? placements = null,
        IReadOnlyDictionary<string, string>? absent = null)
    {
        ArgumentNullException.ThrowIfNull(containers);
        ArgumentNullException.ThrowIfNull(shellSlots);
        var contents = containerContents ?? new Dictionary<string, UiMarkup>(StringComparer.Ordinal);
        var composed = new Dictionary<string, UiNode>(StringComparer.Ordinal);

        foreach (var container in containers)
        {
            var slot = UiViewContainerSlots.Classify(container);
            if (slot is UiViewContainerSlot.Main or UiViewContainerSlot.Stream)
            {
                if (slot == UiViewContainerSlot.Stream)
                    EnsureStreamHasNoContent(container.Key, contents);
                continue;
            }

            var value = ComposeBody(slot, container.Key, contents, shellSlots, UiMarkup.Empty);
            // 一次解析（B）：装配边界即唯一判定层；之后只搬运节点（RawText 不再跨进程）。
            var parsed = HtmlNodeParser.Parse(value.Html, preserveWhitespace: true);
            SurfaceContainerMarkup? structure = null;
            var hasStructure = markup is not null && markup.TryGetValue(container.Key, out structure);
            // 格位属性必须落在每个容器上（无结构标记时也包一层 div）：L3 零自动放置的载体。
            composed[container.Key] = hasStructure || placements is not null
                ? WrapNode(container.Key, parsed, hasStructure ? structure : null, SurfaceSlotOf(slot),
                    materialClassForSlot, placements, absent)
                : parsed;
        }

        return composed;
    }

    /// <summary>
    /// 槽位 → 内容（**唯一决策**，两条出口共用）：壳槽取壳值；流槽取气泡段（同名内容 ⇒ 守卫 throw）；
    /// 其余取容器内容（缺 ⇒ 空片段）。<paramref name="streamBubbles"/> 仅流槽读取。
    /// </summary>
    private static UiMarkup ComposeBody(
        UiViewContainerSlot slot,
        string key,
        IReadOnlyDictionary<string, UiMarkup>? contents,
        UiShellSlots slots,
        UiMarkup streamBubbles)
    {
        if (UiViewContainerSlots.HasShellSource(slot)) return ShellSlotValue(slots, slot);
        if (slot == UiViewContainerSlot.Stream)
        {
            EnsureStreamHasNoContent(key, contents);
            return streamBubbles;
        }

        return contents is not null && contents.TryGetValue(key, out var value) ? value : UiMarkup.Empty;
    }

    /// <summary>流容器内容守卫（**唯一实现**）：流内容只允许经 bubbles 提供；同名键进 contents ⇒ 内容与气泡双拼。</summary>
    private static void EnsureStreamHasNoContent(string containerKey, IReadOnlyDictionary<string, UiMarkup>? contents)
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

    /// <summary>未声明壳槽的可见回退（文本类槽不得静默丢弃；结构性槽不声明即不存在）。</summary>
    private static string UndeclaredSlot(string key, string inner)
        => MarkupTag.Element(
            "div",
            new MarkupAttrBatch().Class("shell-title", "shell-title").Name(key).Data("degrade", "slot-undeclared"),
            UiMarkup.Trusted(inner));

    private static UiNode WrapNode(
        string key, UiNode content, SurfaceContainerMarkup? structure, string surfaceSlot,
        Func<string, string>? materialClassForSlot,
        IReadOnlyDictionary<string, UiPlacement>? placements = null,
        IReadOnlyDictionary<string, string>? absent = null)
    {
        var tag = string.IsNullOrWhiteSpace(structure?.Tag) ? "div" : structure!.Tag;
        // 类名去重：声明类若已含 region（如 "region panel"）不得拼成 "region region panel"。
        var tokens = new List<string> { "region" };
        if (structure is not null)
        {
            tokens.AddRange(structure.Class.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }

        // 材质身份单源：类与 data-surface 由同一个语义槽一次性决定（F1）；解析不到就不挂类，绝不用字面量兜底。
        var materialClass = surfaceSlot.Length == 0 ? string.Empty : materialClassForSlot?.Invoke(surfaceSlot) ?? string.Empty;
        if (materialClass.Length != 0) tokens.Add(materialClass);

        var cssClass = string.Join(" ", tokens.Distinct(StringComparer.Ordinal));
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["class"] = cssClass,
            ["data-name"] = key,
        };
        if (surfaceSlot.Length != 0) attributes["data-surface"] = surfaceSlot;
        if (structure is not null)
        {
            foreach (var pair in structure.Attributes) attributes["data-" + pair.Key] = pair.Value;
        }

        // 格位属性（节点路径唯一发射点；与字符串壳同一组属性名）。
        if (placements is not null && placements.TryGetValue(key, out var placement))
        {
            var reason = absent is not null && absent.TryGetValue(key, out var found) ? found : null;
            UiLayoutProjection.ApplyTo(attributes, placement, reason);
        }

        // 片段根（Tag=""）⇒ 透传其子节点；纯文本根 ⇒ 单文本节点（不得把片段再当 Raw 子节点）。
        var children = content.IsText
            ? (IReadOnlyList<UiNode>)new[] { content }
            : content.Children ?? Array.Empty<UiNode>();
        return UiNode.Element(tag, attributes: attributes, children: children);
    }
}
