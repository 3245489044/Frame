#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Modules.Node.Frame;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 帧语义（机制侧注入面）：kind → 角色/徽标 + 分组文案 + 呈现词面目录。
/// <para>域侧由 <c>FramePolicy</c> 适配；机制只按词面取判据，不持有域枚举与域记录。</para>
/// </summary>
/// <param name="Kinds">kind → 角色/徽标（组内分组与徽标；不决定呈现身份）。</param>
/// <param name="Labels">分组文案。</param>
/// <param name="Catalog">呈现词面目录（类清单 + 事实映射）。</param>
public sealed record FrameSemantics(
    IReadOnlyDictionary<string, FrameRoleSpec> Kinds,
    FrameGroupLabels Labels,
    IPresentationCatalog Catalog)
{
    private static readonly IReadOnlyDictionary<string, FrameRoleSpec> NoKinds =
        new Dictionary<string, FrameRoleSpec>(StringComparer.Ordinal);

    /// <summary>无 kind 语义（一切按普通帧）。</summary>
    /// <param name="catalog">呈现词面目录。</param>
    public static FrameSemantics Of(IPresentationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return new FrameSemantics(NoKinds, FrameGroupLabels.Default, catalog);
    }
}

/// <summary>呈现身份（词面 + 来源词）的机制裁决（六步短路单源 = <see cref="FramePresentation"/>）。</summary>
internal static class FrameClassIdentity
{
    /// <summary>按渲染项词面解析呈现类与来源词（来源词保持既有可见词形：fact/declared/legacy/unknown 的首字母大写）。</summary>
    /// <param name="catalog">呈现词面目录。</param>
    /// <param name="item">渲染项。</param>
    public static (string ClassId, string Origin) Resolve(IPresentationCatalog catalog, IFrameRenderItem item)
    {
        var (classId, origin) = FramePresentation.Resolve(
            catalog.ClassIds,
            catalog.TerminalClass,
            item.ChannelWord,
            catalog.OperationChannelWord,
            catalog.OperationClass,
            catalog.ProcessChannelWord,
            catalog.ProcessClass,
            catalog.RoleFallbackClassOf(item.RoleWord),
            item.PresentationWord,
            item.Terminal);
        return (classId, OriginWord(origin));
    }

    /// <summary>来源结构词 → 既有可见词形（写侧事实 / 声明投影 / 旧数据兜底 / 未知）。</summary>
    private static string OriginWord(string origin)
        => origin switch
        {
            FramePresentation.OriginFact => "Fact",
            FramePresentation.OriginDeclared => "Declared",
            FramePresentation.OriginLegacy => "Legacy",
            _ => "Unknown",
        };
}

/// <summary>
/// 过程帧计划（机制侧）：把渲染项词面交给 <see cref="FrameSequencer{T}"/> 分组/配对/锚点。
/// <para>域侧适配器（<c>AttachPlanner</c>）只做词面投影，算法与实现单源仍在本类下游的 <c>Modules.Node.Frame</c>。</para>
/// </summary>
public static class FrameItemPlanner
{
    /// <summary>顶层分组（含前导折叠集）。</summary>
    /// <param name="items">渲染项（源序）。</param>
    /// <param name="semantics">帧语义。</param>
    public static FrameTopLevelPlan<IFrameRenderItem> Plan(
        IReadOnlyList<IFrameRenderItem> items, FrameSemantics semantics)
        => Sequencer(semantics).Plan(items);

    /// <summary>顺序分组（边界开组 / 收束只收本类 / 调用与结果配对）。</summary>
    /// <param name="attach">附加帧（源序）。</param>
    /// <param name="semantics">帧语义。</param>
    public static FrameAttachPlan<IFrameRenderItem> PlanGroups(
        IReadOnlyList<IFrameRenderItem> attach, FrameSemantics semantics)
        => Sequencer(semantics).PlanGroups(attach);

    /// <summary>段首分组（与 <see cref="PlanGroups"/> 同一分组实现）。</summary>
    /// <param name="lead">段首帧（源序）。</param>
    /// <param name="semantics">帧语义。</param>
    public static FrameAttachPlan<IFrameRenderItem> PlanLead(
        IReadOnlyList<IFrameRenderItem> lead, FrameSemantics semantics)
        => Sequencer(semantics).PlanLead(lead);

    /// <summary>气泡锚点判定（唯一判据 = 声明面的结构面）。</summary>
    /// <param name="item">渲染项。</param>
    /// <param name="catalog">呈现词面目录。</param>
    public static bool IsBubbleAnchor(IFrameRenderItem item, IPresentationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(catalog);
        var (classId, _) = FrameClassIdentity.Resolve(catalog, item);
        return catalog.IsBubbleSurface(classId);
    }

    private static FrameSequencer<IFrameRenderItem> Sequencer(FrameSemantics semantics)
    {
        ArgumentNullException.ThrowIfNull(semantics);
        var labels = semantics.Labels;
        return new FrameSequencer<IFrameRenderItem>(
            semantics.Kinds,
            new FrameGroupText(labels.Lead, labels.Iteration, labels.Trailer, labels.PostTrailer),
            static item => new FrameItem(
                item.Kind,
                item.Round,
                item.Text ?? string.Empty,
                item.PresentationWord,
                null,
                item.Terminal),
            item => IsBubbleAnchor(item, semantics.Catalog),
            categoryOf: item => semantics.Catalog.CategoryOf(
                FrameClassIdentity.Resolve(semantics.Catalog, item).ClassId),
            categoryLabelOf: semantics.Catalog.CategoryLabel,
            groupingMode: semantics.Catalog.GroupingMode);
    }
}

/// <summary>
/// 帧字段契约（声明 <c>frame-kinds.json</c> 的 <c>fields[]</c> 单向投影）。
/// <param name="Name">呈现字段名（字段词表的键）。</param>
/// <param name="From">来源词形（原始观测帧字段；<c>message</c> 为 text 的唯一来源）。</param>
/// <param name="ApplicableWhen">适用条件（受控词 <c>always / message-present / field-present</c>）。</param>
/// </summary>
public sealed record FrameFieldContract(string Name, string From, string ApplicableWhen)
{
    /// <summary>恒适用（缺失值以可见 unknown 呈现）。</summary>
    public const string Always = "always";

    /// <summary>仅当消息体存在时适用。</summary>
    public const string MessagePresent = "message-present";

    /// <summary>仅当来源字段存在时适用。</summary>
    public const string FieldPresent = "field-present";

    /// <summary>受控词（门禁与解析共用）。</summary>
    public static readonly IReadOnlyList<string> Words =
        new[] { Always, MessagePresent, FieldPresent };
}

/// <summary>合成用声明注入（宿主装配；框架零领域词）。</summary>
/// <param name="Presentation">呈现词面目录。</param>
/// <param name="Fields">字段词表。</param>
/// <param name="KindFields">kind → 需呈现的字段名（有序）。</param>
public sealed record FrameComposerOptions(
    IPresentationCatalog Presentation,
    FieldDeclaration Fields,
    IReadOnlyDictionary<string, IReadOnlyList<string>> KindFields)
{
    /// <summary>
    /// kind → 字段契约（from/applicableWhen）。空 ⇒ 回退 <see cref="KindFields"/>（可见降级）。
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<FrameFieldContract>> FieldContracts { get; init; }
        = new Dictionary<string, IReadOnlyList<FrameFieldContract>>(StringComparer.Ordinal);

    /// <summary>
    /// kind → 字段口径（声明键集；<see cref="FrameFieldSchema.Empty"/> ⇒ 旧口径）。
    /// </summary>
    public FrameFieldSchema Schema { get; init; } = FrameFieldSchema.Empty;

    /// <summary>
    /// 行身份事实名（**宿主声明**；命中的帧字段复制进行节点 <see cref="UiSurfaceNode.Facts"/>，
    /// 载体据此落 <c>data-fact-*</c>）。空 ⇒ 零行为变更（框架不持有领域键名）。
    /// </summary>
    public IReadOnlyList<string> RowFactNames { get; init; } = Array.Empty<string>();

    /// <summary>强调规则（声明面，唯一求值器 = <see cref="SurfaceEmphasis"/>；空 ⇒ 仅类静态兜底）。</summary>
    public IReadOnlyList<EmphasisRule> EmphasisRules { get; init; } = Array.Empty<EmphasisRule>();

    /// <summary>空声明（一切字段 unknown、无气泡面）。</summary>
    public static readonly FrameComposerOptions Empty = new(
        EmptyPresentationCatalog.Instance,
        FieldDeclaration.Empty,
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal));
}

/// <summary>
/// 帧合成器（唯一实现）：渲染项 + 声明 → RenderPlan（字段不压平）。
/// 分组/配对/锚点经 <see cref="FrameItemPlanner"/>；本类只做字段投影。
/// </summary>
public static class FrameComposer
{
    /// <summary>折叠种类：段横幅（单行摘要，收起不渲染段体）。</summary>
    public const string BannerFoldKind = "banner";

    /// <summary>折叠种类：行摘要（首个字段为主，展开见其余字段）。</summary>
    public const string RowFoldKind = "row";

    /// <summary>合成计划（items 源序；semantics 可空 ⇒ 扁平）。</summary>
    public static RenderPlan Compose(
        IReadOnlyList<IFrameRenderItem> items,
        FrameSemantics? semantics,
        FrameComposerOptions options,
        string viewKey = "")
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(options);

        var effective = semantics ?? FrameSemantics.Of(options.Presentation);

        // 锚点判定与合成必须用**同一份**生效语义：曾用原始 semantics（可空）做 Plan，
        // 却用 effective 做字段合成 ⇒ 为空时全部落入 lead，终答恒为 fieldRow（气泡永不成立）。
        var top = FrameItemPlanner.Plan(items, effective);
        var roots = new List<UiSurfaceNode>();
        var diagnostics = new List<UnknownFieldRecord>();
        // 计数单源：行/合并由同一分组实现产出（禁第二套聚合）。
        var rowCount = 0;
        var mergedCount = 0;

        if (top.Lead.Count > 0)
        {
            var leadPlan = FrameItemPlanner.PlanLead(top.Lead, effective);
            var segmented = leadPlan.Groups.Count > 1
                           || (leadPlan.Groups.Count == 1
                               && !string.Equals(leadPlan.Groups[0].Kind, "lead", StringComparison.Ordinal));
            // 桶序号（= 组在分段计划中的序数）必须进键：同类不连续段会开多个桶，
            // 只按 kind 命名会让 3 个 lead:category:runtime 撞成同键（duplicate-key ⇒ 整节不落地）。
            for (var bucket = 0; bucket < leadPlan.Groups.Count; bucket++)
            {
                var group = leadPlan.Groups[bucket];
                var categoryId = CategoryOfKind(group.Kind, options.Presentation);
                var leadRows = new List<UiSurfaceNode>(group.Rows.Count);
                for (var i = 0; i < group.Rows.Count; i++)
                {
                    var row = group.Rows[i];
                    leadRows.Add(BuildRow(
                        row.Source,
                        segmented ? $"lead:{group.Kind}:{bucket}:{i}" : $"lead:{group.Kind}:{i}",
                        options, row.ResultText, row.ResultLabel, diagnostics, categoryId));
                }

                rowCount += leadRows.Count;
                if (IsStream(categoryId, options.Presentation))
                {
                    // 流式段（思考）：不建组节点，行直接挂父级（保持源序）。
                    roots.AddRange(leadRows);
                    continue;
                }

                var key = segmented ? $"lead:{group.Kind}:{bucket}" : "lead";
                roots.Add(BuildGroupNode(key, group.Label, leadRows, group.Rows, categoryId, options.Presentation));
            }

            mergedCount += leadPlan.MergedCount;
        }

        var anchorIndex = 0;
        foreach (var entry in top.Entries)
        {
            var resolved = FrameClassIdentity.Resolve(options.Presentation, entry.Anchor);
            var role = options.Presentation.IsBubbleSurface(resolved.ClassId)
                ? SurfaceRoleIds.Bubble
                : SurfaceRoleIds.FieldRow;

            var children = new List<UiSurfaceNode>();
            var attachPlan = FrameItemPlanner.PlanGroups(entry.Attach, effective);
            // 与 lead 段同一规则：桶序号必须进组键与行键。同类不连续段会开多个桶
            // （如多个 category:runtime / iteration 组），只按 group.Kind 命名会撞键
            // ⇒ reconcile 报 duplicate-key 并把整节判为未落地。
            for (var bucket = 0; bucket < attachPlan.Groups.Count; bucket++)
            {
                var group = attachPlan.Groups[bucket];
                var categoryId = CategoryOfKind(group.Kind, options.Presentation);
                var rows = new List<UiSurfaceNode>(group.Rows.Count);
                for (var i = 0; i < group.Rows.Count; i++)
                {
                    var row = group.Rows[i];
                    rows.Add(BuildRow(
                        row.Source, $"{group.Kind}:{bucket}:{i}", options, row.ResultText, row.ResultLabel, diagnostics, categoryId));
                }

                if (IsStream(categoryId, options.Presentation))
                {
                    // 流式段：行直接挂父级（不建组节点，源序不变）。
                    children.AddRange(rows);
                    continue;
                }

                children.Add(BuildGroupNode(
                    $"group:{group.Kind}:{bucket}", group.Label, rows, group.Rows, categoryId, options.Presentation));
            }

            // 行数 = 组内行；合并数 = 输入帧 - 行（同一实现给出，禁差值倒推）。
            rowCount += 1 + attachPlan.RowCount;
            mergedCount += entry.Attach.Count - attachPlan.RowCount;

            roots.Add(new UiSurfaceNode(
                role,
                $"anchor:{anchorIndex}",
                options.Presentation.SurfaceWordOf(resolved.ClassId),
                resolved.ClassId,
                BuildFields(entry.Anchor, resolved.Origin, options, null, null, diagnostics),
                children,
                UiNodeState.Open,
                new[] { "toggleFold" })
            {
                // 锚点行（气泡本体）同样下发身份事实：否则终答消息拿不到写身份。
                Facts = RowFacts(entry.Anchor, options.RowFactNames),
                Emphasis = SurfaceEmphasis.Evaluate(
                    resolved.ClassId,
                    options.Presentation.SurfaceWordOf(resolved.ClassId),
                    entry.Anchor.Terminal,
                    options.EmphasisRules,
                    options.Presentation.EmphasisOf(resolved.ClassId)),
            });
            anchorIndex++;
        }

        return new RenderPlan(viewKey, roots)
        {
            Counts = new RenderPlanCounts(items.Count, rowCount, mergedCount)
            {
                ByCategory = CountCategories(items, options.Presentation),
                ByClass = CountClasses(items, options.Presentation),
            },
            Diagnostics = new RenderDiagnostics(diagnostics, Array.Empty<string>()),
        };
    }

    private static UiSurfaceNode BuildRow(
        IFrameRenderItem item,
        string key,
        FrameComposerOptions options,
        string? resultText,
        string? resultLabel,
        List<UnknownFieldRecord> diagnostics,
        string? categoryId)
    {
        var resolved = FrameClassIdentity.Resolve(options.Presentation, item);
        var rowFold = categoryId is not null && options.Presentation.CategoryRowFold(categoryId);
        var fields = BuildFields(item, resolved.Origin, options, resultText, resultLabel, diagnostics);
        if (rowFold)
        {
            fields = Prioritize(fields, options.Presentation.PrimaryOf(resolved.ClassId));
        }

        // 角色只表达载体形态：气泡/折叠行/普通行。结构面仍由声明面裁决（锚点判定不变）。
        var role = rowFold
            ? SurfaceRoleIds.Fold
            : options.Presentation.IsBubbleRender(resolved.ClassId)
                ? SurfaceRoleIds.Bubble
                : SurfaceRoleIds.FieldRow;

        return new UiSurfaceNode(
            role,
            $"row:{key}",
            options.Presentation.SurfaceWordOf(resolved.ClassId),
            resolved.ClassId,
            fields,
            Array.Empty<UiSurfaceNode>(),
            rowFold ? UiNodeState.Closed : UiNodeState.Open,
            new[] { "toggleFold", "copy" })
        {
            FoldKind = rowFold ? RowFoldKind : null,
            SummaryMaxChars = rowFold ? options.Presentation.RowFoldMaxChars : 0,
            Style = options.Presentation.StyleOf(resolved.ClassId),
            Emphasis = SurfaceEmphasis.Evaluate(
                resolved.ClassId,
                options.Presentation.SurfaceWordOf(resolved.ClassId),
                item.Terminal,
                options.EmphasisRules,
                options.Presentation.EmphasisOf(resolved.ClassId)),
            Facts = RowFacts(item, options.RowFactNames),
        };
    }

    /// <summary>
    /// 行身份事实（宿主声明的键名 → 帧字段值）：未声明/未命中/空值 ⇒ 不产事实（不伪造）。
    /// </summary>
    private static IReadOnlyDictionary<string, string>? RowFacts(
        IFrameRenderItem item, IReadOnlyList<string> names)
    {
        if (names.Count == 0 || item.Fields is not { Count: > 0 } fields) return null;
        Dictionary<string, string>? facts = null;
        foreach (var name in names)
        {
            if (string.IsNullOrEmpty(name)) continue;
            if (!fields.TryGetValue(name, out var value) || string.IsNullOrEmpty(value)) continue;
            facts ??= new Dictionary<string, string>(StringComparer.Ordinal);
            facts[name] = value;
        }

        return facts;
    }

    private static UiSurfaceNode BuildGroupNode(
        string key,
        string label,
        IReadOnlyList<UiSurfaceNode> children,
        IReadOnlyList<FrameRowSpec<IFrameRenderItem>> rows,
        string? categoryId,
        IPresentationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var abnormal = CountAbnormal(rows);
        var span = SpanOf(rows);

        // 折叠态：open ⇒ 展开；open-on-error ⇒ 有异常才展开；其余收起（旧行为不变）。
        var open = categoryId is not null
                   && (catalog.CategoryOpensByDefault(categoryId)
                       || (catalog.CategoryOpensOnError(categoryId) && abnormal > 0));

        // 段横幅：组头收敛为**单个** header 字段（count/span/abnormal 进结构事实，不再各占一行）。
        var banner = categoryId is not null
                     && string.Equals(
                         catalog.CategoryRenderOf(categoryId), PresentationWords.RenderBanner, StringComparison.Ordinal);
        var fields = banner
            ? new List<UiField>
            {
                new("header", SurfaceCellIds.Badge, HeaderText(label, rows.Count, span, abnormal)),
            }
            : LegacyFields(label, rows.Count, span, abnormal);

        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["count"] = rows.Count.ToString(CultureInfo.InvariantCulture),
        };
        if (span is not null) facts["span"] = span;
        if (abnormal > 0) facts["abnormal"] = abnormal.ToString(CultureInfo.InvariantCulture);

        return new UiSurfaceNode(
            SurfaceRoleIds.Group,
            key,
            PresentationWords.Process,
            // 分类组走分类类部件（class_group_<id>）；非分类段保留声明缺省组类。
            categoryId is { Length: > 0 }
                ? "group-" + categoryId
                : catalog.GroupClass is { Length: > 0 } declaredGroup ? declaredGroup : "process",
            fields,
            children,
            open ? UiNodeState.Open : UiNodeState.Closed,
            new[] { "toggleFold" })
        {
            FoldHint = open ? "open" : "closed",
            FoldKind = banner ? BannerFoldKind : null,
            Category = categoryId,
            Facts = facts,
        };
    }

    /// <summary>组头单行文本：<c>label count · span !abnormal</c>（缺省项不渲染）。</summary>
    private static string HeaderText(string label, int count, string? span, int abnormal)
    {
        var text = label + " " + count.ToString(CultureInfo.InvariantCulture);
        if (span is not null) text += " · " + span;
        if (abnormal > 0) text += " !" + abnormal.ToString(CultureInfo.InvariantCulture);
        return text;
    }

    /// <summary>旧口径组字段（非分类段/非 banner 段保持原样，零回归）。</summary>
    private static List<UiField> LegacyFields(string label, int count, string? span, int abnormal)
    {
        var fields = new List<UiField>
        {
            new("group", SurfaceCellIds.Badge, label),
            new("count", SurfaceCellIds.Badge, count.ToString(CultureInfo.InvariantCulture), "count"),
        };
        if (span is not null) fields.Add(new UiField("span", SurfaceCellIds.Duration, span, "span"));
        if (abnormal > 0)
        {
            fields.Add(new UiField(
                "abnormal", SurfaceCellIds.Badge, abnormal.ToString(CultureInfo.InvariantCulture), "abnormal"));
        }

        return fields;
    }

    /// <summary>把主字段移到首位（缺失/已是首位/声明 first-field ⇒ 保持原序）。</summary>
    private static IReadOnlyList<UiField> Prioritize(IReadOnlyList<UiField> fields, string primary)
    {
        if (fields.Count < 2
            || string.Equals(primary, PresentationWords.PrimaryFirstField, StringComparison.Ordinal))
        {
            return fields;
        }

        var index = -1;
        for (var i = 0; i < fields.Count; i++)
        {
            if (string.Equals(fields[i].Name, primary, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        if (index <= 0) return fields;

        var ordered = new List<UiField>(fields.Count) { fields[index] };
        for (var i = 0; i < fields.Count; i++)
        {
            if (i != index) ordered.Add(fields[i]);
        }

        return ordered;
    }

    /// <summary>分组段词 → 已声明分类标识（非分类段/未声明 ⇒ null）。</summary>
    private static string? CategoryOfKind(string groupKind, IPresentationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var categoryId = CategoryOfKindWord(groupKind);
        return categoryId is not null && catalog.HasCategory(categoryId) ? categoryId : null;
    }

    /// <summary>分组段词 → 分类标识（<c>category:&lt;id&gt;</c>；非分类段 ⇒ null）。</summary>
    private static string? CategoryOfKindWord(string kind)
        => kind.StartsWith("category:", StringComparison.Ordinal)
            ? kind.Substring("category:".Length)
            : null;

    /// <summary>是否流式段（不建组节点，行直接挂父级）。</summary>
    private static bool IsStream(string? categoryId, IPresentationCatalog catalog)
        => categoryId is not null
           && string.Equals(
               catalog.CategoryRenderOf(categoryId), PresentationWords.RenderStream, StringComparison.Ordinal);

    /// <summary>组内异常帧数（结构事实判据：帧字段 status/ok；禁文本叙述推断）。</summary>
    private static int CountAbnormal(IReadOnlyList<FrameRowSpec<IFrameRenderItem>> rows)
    {
        var count = 0;
        foreach (var row in rows)
        {
            if (IsAbnormal(row.Source)) count++;
        }

        return count;
    }

    private static bool IsAbnormal(IFrameRenderItem item)
    {
        if (item.Fields is null) return false;
        if (item.Fields.TryGetValue("status", out var status) && !string.IsNullOrEmpty(status))
        {
            return status.Contains("error", StringComparison.OrdinalIgnoreCase)
                   || status.Contains("fail", StringComparison.OrdinalIgnoreCase);
        }

        return item.Fields.TryGetValue("ok", out var ok)
               && string.Equals(ok, "false", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>组时间跨度（秒；有效 at 不足两个 ⇒ null，不渲染）。</summary>
    private static string? SpanOf(IReadOnlyList<FrameRowSpec<IFrameRenderItem>> rows)
    {
        long? min = null;
        long? max = null;
        foreach (var row in rows)
        {
            if (row.Source.Fields is null
                || !row.Source.Fields.TryGetValue("at_unix_ms", out var text)
                || !long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var at))
            {
                continue;
            }

            if (min is null || at < min.Value) min = at;
            if (max is null || at > max.Value) max = at;
        }

        if (min is null || max is null || max.Value <= min.Value) return null;
        var span = TimeSpan.FromMilliseconds(max.Value - min.Value);
        return span.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture) + "s";
    }

    /// <summary>分类计数（与段分组同一判据；未注册分类归 unknown，可见不静默）。</summary>
    private static IReadOnlyDictionary<string, int> CountCategories(
        IReadOnlyList<IFrameRenderItem> items, IPresentationCatalog catalog)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var classId = FrameClassIdentity.Resolve(catalog, item).ClassId;
            var category = catalog.CategoryOf(classId) ?? "unknown";
            counts[category] = counts.TryGetValue(category, out var current) ? current + 1 : 1;
        }

        return counts;
    }

    /// <summary>呈现类计数（与分类计数同一解析实现；供概览 by-class 与图例对账）。</summary>
    private static IReadOnlyDictionary<string, int> CountClasses(
        IReadOnlyList<IFrameRenderItem> items, IPresentationCatalog catalog)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var classId = FrameClassIdentity.Resolve(catalog, item).ClassId;
            counts[classId] = counts.TryGetValue(classId, out var current) ? current + 1 : 1;
        }

        return counts;
    }

    private static IReadOnlyList<UiField> BuildFields(
        IFrameRenderItem item,
        string originWord,
        FrameComposerOptions options,
        string? resultText,
        string? resultLabel,
        List<UnknownFieldRecord> diagnostics)
    {
        var fields = new List<UiField>();
        var kind = item.Kind;
        if (options.FieldContracts.TryGetValue(kind, out var contracts))
        {
            foreach (var contract in contracts)
            {
                if (!Applies(contract, item)) continue;
                var field = BuildField(item, kind, contract, originWord, options);
                if (field.IsNotApplicable) continue;
                RecordUnknown(diagnostics, kind, field);
                fields.Add(field);
            }
        }
        else if (options.KindFields.TryGetValue(kind, out var declared))
        {
            // 未声明字段契约 ⇒ 旧口径（name 即来源），保持既有可见性。
            foreach (var name in declared)
            {
                var field = BuildField(
                    item, kind, new FrameFieldContract(name, name, FrameFieldContract.Always), originWord, options);
                if (field.IsNotApplicable) continue;
                RecordUnknown(diagnostics, kind, field);
                fields.Add(field);
            }
        }

        if (resultText is not null)
        {
            fields.Add(new UiField("result", SurfaceCellIds.Code, resultText, resultLabel, new[] { "copy" }));
        }

        return fields;
    }

    /// <summary>未知字段记账（J4：每个未知必带 kind/key/reason 三元组）。</summary>
    private static void RecordUnknown(
        List<UnknownFieldRecord> diagnostics, string kind, UiField field)
    {
        if (!field.IsUnknown) return;
        diagnostics.Add(new UnknownFieldRecord(kind, field.Name, field.UnknownReason ?? SurfaceReasonCodes.MissingValue));
    }


    /// <summary>契约适用条件判定（不满足 ⇒ NotApplicable，不渲染）。</summary>
    private static bool Applies(FrameFieldContract contract, IFrameRenderItem item)
        => contract.ApplicableWhen switch
        {
            FrameFieldContract.MessagePresent =>
                !string.IsNullOrEmpty(item.Text) || FieldOf(item, "message") is not null,
            FrameFieldContract.FieldPresent => FieldOf(item, contract.From) is not null,
            _ => true,
        };

    private static UiField BuildField(
        IFrameRenderItem item, string kind, FrameFieldContract contract,
        string originWord, FrameComposerOptions options)
    {
        var name = contract.Name;
        var from = contract.From;
        var spec = options.Fields.Resolve(name);
        var value = ValueOf(item, from, originWord);
        var required = string.Equals(contract.ApplicableWhen, FrameFieldContract.Always, StringComparison.Ordinal);

        // 字段口径裁决（D 层唯一判据）：消费方禁再按「值是否存在」自行推断三态。
        switch (options.Schema.VerdictOf(kind, from, value is not null, required))
        {
            case FrameFieldVisibility.NotApplicable:
                return UiField.NotApplicable(name, spec.LabelKey, SurfaceReasonCodes.KindHasNoSuchKey);
            case FrameFieldVisibility.Unknown:
                return UiField.Unknown(name, spec.LabelKey, SurfaceReasonCodes.MissingValue, name);
        }

        if (value is null)
        {
            return UiField.Unknown(name, spec.LabelKey, SurfaceReasonCodes.MissingValue, name);
        }

        // 字段不压平：声明为 structured 的单元，其「紧凑 JSON 文本」在此反解析为结构值；
        // 形似 JSON 但解析失败 ⇒ 可见 unknown（禁把坏串当正常值继续传）。
        if (value is string text
            && string.Equals(spec.Shape, FieldDeclaration.StructuredShape, StringComparison.Ordinal)
            && LooksStructured(text))
        {
            return TryStructured(text, out var structured)
                ? new UiField(name, spec.Cell, structured, spec.LabelKey, spec.Caps)
                : UiField.Unknown(name, spec.LabelKey, SurfaceReasonCodes.StructuredParseFailed, name);
        }

        return new UiField(name, spec.Cell, value, spec.LabelKey, spec.Caps);
    }

    private static bool LooksStructured(string text)
    {
        var trimmed = text.TrimStart();
        return trimmed.Length > 0 && (trimmed[0] == '{' || trimmed[0] == '[');
    }

    /// <summary>JSON 文本 → 结构值（对象 = 键值表；数组 = 项表；其它 ⇒ 失败）。</summary>
    private static bool TryStructured(string text, out object? value)
    {
        value = null;
        try
        {
            var node = JsonNode.Parse(text);
            switch (node)
            {
                case JsonObject obj:
                    var map = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var pair in obj) map[pair.Key] = pair.Value?.ToJsonString() ?? string.Empty;
                    value = map;
                    return true;
                case JsonArray array:
                    var list = new List<string>(array.Count);
                    foreach (var element in array) list.Add(element?.ToJsonString() ?? string.Empty);
                    value = list;
                    return true;
                default:
                    return false;
            }
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static object? ValueOf(IFrameRenderItem item, string name, string originWord)
        => name switch
        {
            // 正文来源单源 = 帧字段袋（message 优先、text 兼容），**不回退 shaping summary**：
            // item.Text 已是塑形摘要（可能等于 stage 等其他字段），回退会造成同一行 `X · X` 重复。
            "text" => FieldOf(item, "text") ?? (string.IsNullOrWhiteSpace(item.Text) ? null : item.Text),
            "message" => FieldOf(item, "message") ?? FieldOf(item, "text"),
            "terminal" => item.Terminal,
            "archived" => item.Archived,
            "presentation" => item.PresentationWord,
            "origin" => originWord,
            _ => FieldOf(item, name),
        };

    private static object? FieldOf(IFrameRenderItem item, string name)
    {
        if (item.Fields is null || !item.Fields.TryGetValue(name, out var value) || string.IsNullOrEmpty(value))
        {
            return null;
        }

        return value;
    }
}
