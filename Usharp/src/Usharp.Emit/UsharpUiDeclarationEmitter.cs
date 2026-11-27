using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Plate.DslMethod.Usharp;
using Usharp.Semantics;
using Usharp.Syntax;

namespace Usharp.Emit;

/// <summary>
/// 一次 UI 声明发射的产物：<c>ui-declaration-v1</c> 规范化 JSON + 全字段指纹 + 发射期诊断。
/// <para>声明缺项 / 引用未声明区域 / 键集不闭合 ⇒ **不产出**（诊断可见化，不静默兜底）。</para>
/// </summary>
public sealed record UsharpUiDeclarationResult(
    string? Json,
    string? Fingerprint,
    IReadOnlyList<UsharpDiagnostic> Diagnostics) : UsharpEmitResultBase(Diagnostics);

/// <summary>
/// 一次 UI 区域声明发射的产物：<c>ui-regions-v1</c> 兼容视图（运行期与既有门禁的读取面）+ 诊断。
/// <para>由 <see cref="UsharpUiDeclarationEmitter.Emit"/> 的产物投影派生（**非第二真源**）。</para>
/// </summary>
public sealed record UsharpUiRegionsResult(
    string? Json,
    IReadOnlyList<UsharpDiagnostic> Diagnostics) : UsharpEmitResultBase(Diagnostics);

/// <summary>
/// UI 声明（<c>Config/ui/ui-view.ushar</c> + <c>Config/ui/ui-loc.ushar</c>）→ 中立 JSON。
/// <para>
/// 单一真源 = 声明面：<c>[Record] view_*</c>（视图/区域规则/迁移/呈现契约）与 <c>[Record] loc_*</c>（loc 属性）。
/// <c>containers</c> **不落声明**：仍由「壳槽 + 视图区域集」派生（派生单源保持）。
/// </para>
/// <para>
/// 指纹 = 正文（<c>schema/root/views/containers/locs/defaults</c>）紧凑 JSON 的 SHA256；
/// 序列化必须使用 <see cref="JavaScriptEncoder.UnsafeRelaxedJsonEscaping"/>（中文原样，禁 <c>\uXXXX</c>）。
/// </para>
/// </summary>
public static class UsharpUiDeclarationEmitter
{
    /// <summary>产物 schema 哨兵（唯一权威）。</summary>
    public const string Schema = "ui-declaration-v1";

    /// <summary>页面视图宿主名（唯一权威）。</summary>
    public const string Root = "ui-root";

    /// <summary>视图记录前缀（记录 id = <c>view_&lt;viewKey&gt;</c>）。</summary>
    public const string ViewRecordPrefix = "view_";

    /// <summary>区域记录前缀（记录 id = <c>region_&lt;kind&gt;</c>）。</summary>
    public const string RegionRecordPrefix = "region_";

    /// <summary>loc 记录前缀（记录 id = <c>loc_&lt;loc&gt;</c>）。</summary>
    public const string LocRecordPrefix = "loc_";

    /// <summary>视图表 id（<c>[Table]</c>；记录 <c>table=</c> 的唯一合法目标）。</summary>
    public const string ViewTable = "UiView";

    /// <summary>loc 表 id。</summary>
    public const string LocTable = "UiLoc";

    /// <summary>loc 坐标键空间 id（<c>[Space]</c>；与 <c>loc_*</c> 记录集必须键集相等）。</summary>
    public const string LocSpace = "UiLoc";

    /// <summary>区域表 id（<c>[Record] region_*</c> 的唯一合法目标；成员关系唯一 owner = <c>view</c> 列）。</summary>
    public const string RegionTable = "UiRegion";

    /// <summary>壳槽（每视图恒有；顺序即产物顺序）。</summary>
    private static readonly string[] ShellSlots = { "region-seg", "region-head", "region-subhead" };

    /// <summary>区域空态/标题 loc 的 kind 闭集（交叉校验用；区域只允许引用文案与原因码）。</summary>
    private static readonly HashSet<string> RegionTextKinds = new(StringComparer.Ordinal) { "text", "reason" };

    /// <summary>
    /// 视图记录字段白名单（未登记的键 ⇒ 诊断 + 不产出）。
    /// <para>负对照（U-B）：写 <c>gridColumn=</c> 必须 exit 1；白名单是唯一登记面。</para>
    /// </summary>
    private static readonly HashSet<string> ViewFields = new(StringComparer.Ordinal)
    {
        "view", "viewType", "typeKey", "scopeKey", "snapshot", "lifecycle", "stateMigration",
        "content", "anchor", "panel", "regionRules", "fields", "factPriority", "sidebar", "composer",
        "actorLevel", "titleLoc", "subtitleLoc", "gatherView", "board", "emptyShortCircuit",
        "sectionFilter", "renderMode", "face", "faces", "codeSource", "faceAction", "selectorOrder", "labelLoc",
    };

    /// <summary>区域记录字段白名单（未登记的键 ⇒ 诊断 + 不产出）。</summary>
    private static readonly HashSet<string> RegionFields = new(StringComparer.Ordinal)
    {
        "view", "key", "kind", "role", "requiresSurface", "producer", "column", "row", "span", "rowSpan",
        "maxHeight", "overflow", "minWidth", "readMode", "titleLoc", "emptyLoc", "reasonLoc", "actions", "loc", "order",
    };

    /// <summary>视图网格表 id（<c>[Table] UiViewLayout</c>；列/行轨道唯一来源）。</summary>
    public const string LayoutTable = "UiViewLayout";

    /// <summary>网格记录前缀（记录 id = <c>layout_&lt;viewKey&gt;</c>）。</summary>
    public const string LayoutRecordPrefix = "layout_";

    /// <summary>网格记录字段白名单（未登记 ⇒ 诊断；禁静默接收）。</summary>
    private static readonly HashSet<string> LayoutFields = new(StringComparer.Ordinal)
    {
        "view", "columns", "rows", "gap", "narrowColumns", "narrowBelow", "minContentWidth",
    };

    /// <summary>loc 记录字段白名单。</summary>
    private static readonly HashSet<string> LocFields = new(StringComparer.Ordinal)
    {
        "kind", "value", "onMiss", "matrix", "key",
    };

    /// <summary>loc 文案种类闭集（<c>kind=</c> 取值域）。</summary>
    private static readonly HashSet<string> LocKinds = new(StringComparer.Ordinal)
    {
        "text", "template", "class", "const", "leaf", "label", "label-text", "reason", "reason-alias",
    };

    /// <summary>承载受控键的 loc 种类（<c>key=</c> 必填：原因码 / 标签键 / 别名源码）。</summary>
    private static readonly HashSet<string> KeyedLocKinds = new(StringComparer.Ordinal)
    {
        "label", "label-text", "reason", "reason-alias",
    };

    /// <summary>区域受控形态（<c>role</c> 词表；与 Agent.Ui 的 WorkspaceRegionRoles 同词表）。</summary>
    private static readonly HashSet<string> RegionRoles = new(StringComparer.Ordinal)
    {
        "region", "panel", "stream",
    };

    /// <summary>动作作用域受控词（<c>actions</c> 列；空串 = 无动作条）。</summary>
    private static readonly HashSet<string> ActionScopes = new(StringComparer.Ordinal)
    {
        "", "Control", "Preview", "Explorer",
    };

    /// <summary>溢出受控词（<c>overflow</c> 列；空串 = 不设置）。</summary>
    private static readonly HashSet<string> OverflowModes = new(StringComparer.Ordinal)
    {
        "none", "auto", "hidden",
    };

    /// <summary>文本可读形态受控词（<c>readMode</c> 列；<c>none</c> = 不设置）。</summary>
    private static readonly HashSet<string> ReadModes = new(StringComparer.Ordinal)
    {
        "inline", "stacked", "none",
    };

    /// <summary>生效默认值表（单源可见化；运行期不再 ?? 兜底）。</summary>
    private static readonly (string Path, string Value)[] Defaults =
    {
        ("views[].typeKey", "<view>"),
        ("views[].scopeKey", "task"),
        ("views[].snapshot", "task"),
        ("views[].lifecycle", "on-demand"),
        ("views[].content.scope", "task"),
        ("views[].content.fold", ""),
        ("views[].anchor.onUnknown", "default"),
        ("views[].anchor.container", "none"),
        ("views[].panel.region", "Nodes"),
        ("views[].panel.mode", "none"),
        ("views[].sidebar", "readonly-empty"),
        ("views[].composer", "none"),
        ("views[].actorLevel", "task"),
        ("views[].gatherView", "<view>"),
        ("views[].board", "none"),
        ("views[].emptyShortCircuit", "true"),
        ("views[].sectionFilter", "all"),
        ("views[].renderMode", "conversation"),
        ("views[].face", "view"),
        ("views[].faces", "view"),
        ("views[].codeSource", "none"),
        ("views[].faceAction", "none"),
        ("views[].selectorOrder", "100"),
        ("regions[].span", "1"),
        ("regions[].rowSpan", "1"),
        ("regions[].order", "<declaration>"),
        ("regions[].actions", ""),
        ("regions[].titleLoc", ""),
        ("regions[].emptyLoc", ""),
        ("regions[].reasonLoc", ""),
        ("views[].fields.*.visible", "true"),
        ("views[].regionRules.*.grouping", "none"),
        ("views[].regionRules.*.suppressHeader", "<roundVisible>"),
    };

    private static readonly JsonSerializerOptions Compact = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    private static readonly JsonSerializerOptions Indented = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };
    /// <summary>发射 UI 声明产物（缺项 ⇒ 不产出 + error）。</summary>
    public static UsharpUiDeclarationResult Emit(UsharpCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);

        var diagnostics = new List<UsharpDiagnostic>();
        var file = compilation.Documents.FirstOrDefault()?.FilePath ?? "(memory)";

        RequireTable(compilation, ViewTable, diagnostics, file);
        RequireTable(compilation, LocTable, diagnostics, file);
        RequireTable(compilation, RegionTable, diagnostics, file);
        RequireTable(compilation, LayoutTable, diagnostics, file);

        var regions = ReadRegions(compilation, diagnostics);
        var layouts = ReadLayouts(compilation, diagnostics);
        var locsArray = BuildLocs(compilation, diagnostics, out var locKinds);

        var viewRecords = compilation.Records
            .Where(r => r.RecordId.StartsWith(ViewRecordPrefix, StringComparison.Ordinal))
            .ToList();
        var viewNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in viewRecords)
            viewNames.Add(Str(record.Body, "view", record.RecordId[ViewRecordPrefix.Length..]));

        // 成员关系唯一 owner = 区域记录自身 view 列；指向未声明视图 ⇒ 结构性悬空（不产出）。
        foreach (var region in regions)
        {
            if (viewNames.Contains(region.View)) continue;
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"[Record] region_{region.Kind}: view='{region.View}' 未在任何 [Record] view_* 声明（成员关系悬空）",
                file, 1));
        }

        // L1 格位完备且唯一（构建期裁决；缺格位/越界/重叠 ⇒ 不产出）。
        ValidateLayoutPlacements(regions, layouts, viewNames, diagnostics, file);

        var views = new List<(JsonObject Doc, int Order, string View, List<(string Key, string Role)> Containers)>();
        foreach (var record in viewRecords)
        {
            foreach (var line in record.UnparsedLines)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 无法解析的字段行 '{line}'", record.SourceFile, record.LineNumber));
            }

            var built = BuildView(record, regions, locKinds, diagnostics);
            if (built is { } view) views.Add(view);
        }

        if (views.Count == 0)
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationNotProducible,
                "UI 声明不可产出：未找到任何 [Record] view_*（视图不可渲染）", file, 1));
        }

        var order = views
            .OrderBy(v => v.Order)
            .ThenBy(v => v.View, StringComparer.Ordinal)
            .ToList();

        var viewsArray = new JsonArray();
        foreach (var view in order) viewsArray.Add(view.Doc);

        // 容器序 = 视图**声明序**（产物契约；视图段按 selectorOrder 排序，两者序不同）。
        var containersArray = new JsonArray();
        foreach (var view in views)
        {
            foreach (var container in view.Containers)
            {
                containersArray.Add(new JsonObject
                {
                    ["view"] = view.View,
                    ["key"] = container.Key,
                    ["owner"] = view.View,
                    ["role"] = container.Role,
                });
            }
        }

        if (diagnostics.Any(d => d.Severity == UsharpSeverity.Error))
        {
            return new UsharpUiDeclarationResult(null, null, diagnostics);
        }

        var defaultsArray = new JsonArray();
        foreach (var (path, value) in Defaults)
        {
            defaultsArray.Add(new JsonObject { ["path"] = path, ["value"] = value });
        }

        var body = new JsonObject
        {
            ["schema"] = Schema,
            ["root"] = Root,
            ["views"] = viewsArray,
            ["layouts"] = BuildLayoutsArray(layouts),
            ["containers"] = containersArray,
            ["locs"] = locsArray,
            ["defaults"] = defaultsArray,
        };

        var compactJson = body.ToJsonString(Compact);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(compactJson))).ToLowerInvariant();

        // 文档序 = schema / fingerprint / root / views / containers / locs / defaults（产物契约）。
        var document = JsonNode.Parse(compactJson)!.AsObject();
        document.Insert(1, "fingerprint", hash);

        return new UsharpUiDeclarationResult(document.ToJsonString(Indented), hash, diagnostics);
    }
    /// <summary>兼容视图 schema（<c>ui-regions-v1</c>；运行期 ViewCompiler 与既有门禁的读取面）。</summary>
    public const string RegionsSchema = "ui-regions-v1";

    /// <summary>生成标记（判别「声明 JSON」与「产物 JSON」的结构事实；SS2 门禁读此串）。</summary>
    public const string GeneratedMarker = "GENERATED from Config/ui/ui-view.ushar";

    /// <summary>
    /// 发射 <c>ui-regions-v1</c> 兼容视图（由 <see cref="Emit"/> 产物**投影**派生，非第二真源）。
    /// <para>用途：运行期 <c>ViewCompiler</c> 与既有 9 个门禁的读取面；待消费侧迁到端口后即可删除。</para>
    /// </summary>
    public static UsharpUiRegionsResult EmitRegions(UsharpCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);

        var emitted = Emit(compilation);
        if (emitted.Json is null) return new UsharpUiRegionsResult(null, emitted.Diagnostics);

        // 区域段（兼容视图）：字段与主产物同源同形；成员关系唯一 owner = 区域记录 view 列。
        var regionFacts = new List<(string View, string Kind, JsonObject Doc, int Order, int Index)>();
        var index = 0;
        foreach (var record in compilation.Records)
        {
            if (!record.RecordId.StartsWith(RegionRecordPrefix, StringComparison.Ordinal)) continue;
            index++;
            var view = Str(record.Body, "view", string.Empty);
            var kind = Str(record.Body, "kind", record.RecordId[RegionRecordPrefix.Length..]);
            var doc = new JsonObject
            {
                ["kind"] = kind,
                ["key"] = Str(record.Body, "key", string.Empty),
                ["role"] = Str(record.Body, "role", "region"),
                ["view"] = view,
                ["producer"] = Str(record.Body, "producer", string.Empty),
                ["requires"] = ToArray(SplitList(Str(record.Body, "requiresSurface", string.Empty))),
                ["column"] = Int(record.Body, "column", 0),
                ["row"] = Int(record.Body, "row", 0),
                ["span"] = Int(record.Body, "span", 1),
                ["rowSpan"] = Int(record.Body, "rowSpan", 1),
                ["maxHeight"] = Str(record.Body, "maxHeight", string.Empty),
                ["overflow"] = Str(record.Body, "overflow", string.Empty),
                ["minWidth"] = Str(record.Body, "minWidth", string.Empty),
                ["readMode"] = Str(record.Body, "readMode", string.Empty),
                ["actions"] = Str(record.Body, "actions", string.Empty),
                ["loc"] = StrOrNull(record.Body, "loc") is { } loc ? JsonValue.Create(loc) : null,
                ["titleLoc"] = StrOrNull(record.Body, "titleLoc") is { } titleLoc ? JsonValue.Create(titleLoc) : null,
                ["emptyLoc"] = StrOrNull(record.Body, "emptyLoc") is { } emptyLoc ? JsonValue.Create(emptyLoc) : null,
                ["reasonLoc"] = StrOrNull(record.Body, "reasonLoc") is { } reasonLoc ? JsonValue.Create(reasonLoc) : null,
            };
            var order = Int(record.Body, "order", 0);
            regionFacts.Add((view, kind, doc, order <= 0 ? index : order, index));
        }

        var regions = new JsonArray();
        foreach (var fact in regionFacts) regions.Add(fact.Doc);

        // 视图按**声明序**（= 兼容视图既有顺序）；regionRules/fields/factPriority 保留声明原值。
        var views = new JsonArray();
        foreach (var record in compilation.Records)
        {
            if (!record.RecordId.StartsWith(ViewRecordPrefix, StringComparison.Ordinal)) continue;
            var body = record.Body;
            var view = Str(body, "view", record.RecordId[ViewRecordPrefix.Length..]);

            // 视图区域集 = 区域记录按 view 分组（owner = 区域表 view 列），序 = order/记录序。
            var kinds = new JsonArray();
            foreach (var fact in regionFacts
                         .Where(f => string.Equals(f.View, view, StringComparison.Ordinal))
                         .OrderBy(f => f.Order)
                         .ThenBy(f => f.Index))
            {
                kinds.Add(fact.Kind);
            }

            var migrations = new JsonArray();
            if (Value(body, "stateMigration") is UsharpList migrationList)
            {
                foreach (var item in migrationList.Items)
                {
                    if (item is not UsharpRecord migration) continue;
                    migrations.Add(new JsonObject
                    {
                        ["kind"] = Str(migration, "kind", string.Empty),
                        ["key"] = Str(migration, "key", string.Empty),
                    });
                }
            }

            var content = Rec(body, "content");
            var anchor = Rec(body, "anchor");
            var panel = Rec(body, "panel");

            var viewObject = new JsonObject
            {
                ["view"] = view,
                ["viewType"] = Str(body, "viewType", string.Empty),
                ["typeKey"] = Str(body, "typeKey", view),
                ["scopeKey"] = Str(body, "scopeKey", "task"),
                ["snapshot"] = Str(body, "snapshot", "task"),
                ["regions"] = kinds,
                ["lifecycle"] = Str(body, "lifecycle", "on-demand"),
                ["stateMigration"] = migrations,
            };

            if (Rec(body, "fields") is { } fields)
            {
                var fieldsObject = new JsonObject();
                foreach (var field in fields.Fields)
                {
                    var visible = field.Value is UsharpRecord fieldBody ? Bool(fieldBody, "visible", true) : true;
                    fieldsObject[field.Key] = new JsonObject { ["visible"] = visible };
                }

                if (fieldsObject.Count > 0) viewObject["fields"] = fieldsObject;
            }

            if (Rec(body, "regionRules") is { } rules)
            {
                var rulesObject = new JsonObject();
                foreach (var rule in rules.Fields)
                {
                    var ruleBody = rule.Value as UsharpRecord;
                    rulesObject[rule.Key] = new JsonObject
                    {
                        ["grouping"] = ruleBody is null ? "none" : Str(ruleBody, "grouping", "none"),
                        ["suppressHeader"] = ruleBody is not null && Bool(ruleBody, "suppressHeader", false),
                    };
                }

                if (rulesObject.Count > 0) viewObject["regionRules"] = rulesObject;
            }

            var factPriority = StrList(body, "factPriority");
            if (factPriority.Count > 0) viewObject["factPriority"] = ToArray(factPriority);

            viewObject["content"] = new JsonObject
            {
                ["domain"] = content is null ? string.Empty : Str(content, "domain", string.Empty),
                ["scope"] = content is null ? "task" : Str(content, "scope", "task"),
                ["fold"] = content is null ? string.Empty : Str(content, "fold", string.Empty),
            };
            viewObject["anchor"] = new JsonObject
            {
                ["chain"] = ToArray(anchor is null ? Array.Empty<string>() : StrList(anchor, "chain")),
                ["onUnknown"] = anchor is null ? "default" : Str(anchor, "onUnknown", "default"),
                ["container"] = anchor is null ? "none" : Str(anchor, "container", "none"),
            };
            viewObject["panel"] = new JsonObject
            {
                ["region"] = panel is null ? "Nodes" : Str(panel, "region", "Nodes"),
                ["domain"] = panel is null ? string.Empty : Str(panel, "domain", string.Empty),
                ["mode"] = panel is null ? "none" : Str(panel, "mode", "none"),
            };
            viewObject["sidebar"] = Str(body, "sidebar", "readonly-empty");
            viewObject["composer"] = Str(body, "composer", "none");
            viewObject["actorLevel"] = Str(body, "actorLevel", "task");
            viewObject["board"] = Str(body, "board", "none");
            viewObject["emptyShortCircuit"] = Bool(body, "emptyShortCircuit", true);
            viewObject["sectionFilter"] = Str(body, "sectionFilter", "all");
            viewObject["renderMode"] = Str(body, "renderMode", "conversation");
            viewObject["gatherView"] = Str(body, "gatherView", view);
            viewObject["selectorOrder"] = Int(body, "selectorOrder", 100);
            viewObject["titleLoc"] = Str(body, "titleLoc", $"text_view_{view}_title");
            viewObject["subtitleLoc"] = Str(body, "subtitleLoc", $"text_view_{view}_subtitle");
            viewObject["labelLoc"] = Str(body, "labelLoc", $"text_view_{view}_label");

            views.Add(viewObject);
        }

        var document = new JsonObject
        {
            ["$comment"] = GeneratedMarker
                + "（唯一真源 = Config/ui/ui-view.ushar；重生成 = Generate-UiDeclaration.ps1 -Apply）",
            ["schema"] = RegionsSchema,
            ["regions"] = regions,
            ["views"] = views,
        };

        return new UsharpUiRegionsResult(document.ToJsonString(Indented), emitted.Diagnostics);
    }

    /// <summary>网格记录（<c>[Record] layout_*</c> 单源）：列/行轨道 + 间距。</summary>
    private sealed record LayoutDecl(
        string View, string Columns, string Rows, string Gap, int ColumnCount, int RowCount,
        IReadOnlyList<string> Floors, string NarrowColumns, string NarrowBelow, string MinContentWidth);

    /// <summary>读网格记录（缺 view/columns/rows ⇒ 诊断；同视图重复 ⇒ 诊断）。</summary>
    private static List<LayoutDecl> ReadLayouts(UsharpCompilation compilation, List<UsharpDiagnostic> diagnostics)
    {
        var list = new List<LayoutDecl>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in compilation.Records)
        {
            if (!record.RecordId.StartsWith(LayoutRecordPrefix, StringComparison.Ordinal)) continue;
            ValidateFields(record, LayoutFields, diagnostics);

            foreach (var line in record.UnparsedLines)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 无法解析的字段行 '{line}'", record.SourceFile, record.LineNumber));
            }

            var view = Str(record.Body, "view", string.Empty);
            var columns = Str(record.Body, "columns", string.Empty);
            var rows = Str(record.Body, "rows", string.Empty);
            if (view.Length == 0 || columns.Length == 0 || rows.Length == 0)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 缺 view/columns/rows（网格三列必填）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            // 轨道数在此算一次并随产物落盘（运行期/门禁只读，禁各自再算一遍 ⇒ 单一实现）。
            var columnCount = SplitTracks(columns).Count;
            var rowCount = SplitTracks(rows).Count;
            if (columnCount == 0 || rowCount == 0)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: columns/rows 轨道串为空",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            // 轨道下限构建期判红（G1/R10/R11）：下限摘要随产物落盘，门禁只读 floors，禁二次解析列串（DUP-4）。
            var floors = ValidateLayoutTracks(columns, record.RecordId, record.SourceFile, diagnostics);

            // 窄档（R-2 防漂移）：同表同记录，轨道数必须与主档一致；下限同样按 G1 判红。
            var narrow = Str(record.Body, "narrowColumns", string.Empty);
            var narrowCount = 0;
            if (narrow.Length != 0)
            {
                narrowCount = SplitTracks(narrow).Count;
                if (narrowCount != columnCount)
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: narrowColumns 轨道数 {narrowCount} ≠ columns 轨道数 {columnCount}（同表同记录，禁两份漂移）",
                        record.SourceFile, record.LineNumber));
                }

                ValidateLayoutTracks(narrow, record.RecordId, record.SourceFile, diagnostics);
            }

            var minContentWidth = Str(record.Body, "minContentWidth", string.Empty);
            if (minContentWidth.Length != 0 && !IsExplicitLength(minContentWidth))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: minContentWidth='{minContentWidth}' 非法（须为显式长度 {string.Join("/", FloorUnits)}）",
                    record.SourceFile, record.LineNumber));
            }

            // 窄档时机 = 声明值（CSS 侧只允许常量投影；门禁判「CSS 字面量 == 本字段」）。
            var narrowBelow = Str(record.Body, "narrowBelow", string.Empty);
            if (narrowBelow.Length == 0 || !IsExplicitLength(narrowBelow))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: narrowBelow='{narrowBelow}' 非法（须为显式长度 {string.Join("/", FloorUnits)}）",
                    record.SourceFile, record.LineNumber));
            }

            if (!seen.Add(view))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 视图 '{view}' 网格重复声明（一视图恰一条）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            list.Add(new LayoutDecl(
                view, columns, rows, Str(record.Body, "gap", string.Empty), columnCount, rowCount,
                floors, narrow, narrowBelow, minContentWidth));
        }

        return list;
    }

    private static JsonArray BuildLayoutsArray(IReadOnlyList<LayoutDecl> layouts)
    {
        var array = new JsonArray();
        foreach (var layout in layouts)
        {
            array.Add(new JsonObject
            {
                ["view"] = layout.View,
                ["columns"] = layout.Columns,
                ["rows"] = layout.Rows,
                ["gap"] = layout.Gap,
                ["columnsCount"] = layout.ColumnCount,
                ["rowsCount"] = layout.RowCount,
                ["floors"] = ToArray(layout.Floors),
                ["narrowColumns"] = layout.NarrowColumns,
                ["narrowBelow"] = layout.NarrowBelow,
                ["minContentWidth"] = layout.MinContentWidth,
            });
        }

        return array;
    }

    /// <summary>轨道串 → 轨道集（括号深度感知：<c>clamp()</c>/<c>minmax()</c> 内的空格不是分隔符）。</summary>
    private static IReadOnlyList<string> SplitTracks(string tracks)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(tracks)) return result;
        var depth = 0;
        var start = -1;
        for (var i = 0; i < tracks.Length; i++)
        {
            var ch = tracks[i];
            if (ch == '(') depth++;
            else if (ch == ')') depth = Math.Max(0, depth - 1);
            else if (char.IsWhiteSpace(ch) && depth == 0)
            {
                if (start >= 0)
                {
                    result.Add(tracks.Substring(start, i - start));
                    start = -1;
                }

                continue;
            }

            if (start < 0 && !char.IsWhiteSpace(ch)) start = i;
        }

        if (start >= 0) result.Add(tracks[start..]);
        return result;
    }

    /// <summary>轨道下限受控单位（R11：下限必须是显式长度）。</summary>
    private static readonly string[] FloorUnits = { "px", "em", "rem", "%", "vh", "vw" };

    /// <summary>
    /// 列轨道下限（构建期硬闸，G1/R10/R11）：禁 <c>minmax(0,…)</c> 与裸 <c>fr</c>；
    /// <c>clamp()/minmax()</c> 首参必须是显式非零长度。
    /// <para>返回每轨下限摘要（随产物落 <c>layouts[].floors</c>），使门禁只读产物、不再二次解析列串。</para>
    /// </summary>
    private static IReadOnlyList<string> ValidateLayoutTracks(
        string columns, string recordId, string file, List<UsharpDiagnostic> diagnostics)
    {
        var floors = new List<string>();
        foreach (var track in SplitTracks(columns))
        {
            var token = track.Trim();
            string floor;
            if (token.StartsWith("minmax(", StringComparison.Ordinal) || token.StartsWith("clamp(", StringComparison.Ordinal))
            {
                floor = FirstArgument(token);
                if (!IsExplicitLength(floor))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {recordId}: 轨道下限非法 '{floor}'（{token}）：必须是显式非零长度（{string.Join("/", FloorUnits)}）",
                        file, 1));
                }
            }
            else if (IsBareFraction(token))
            {
                floor = "0";
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {recordId}: 裸 fr 轨道 '{token}' 无下限（须包在 minmax(显式非零长度, …) 内）", file, 1));
            }
            else
            {
                floor = token;
            }

            floors.Add(floor);
        }

        return floors;
    }

    /// <summary>裸 <c>fr</c> 轨道（未被 minmax 包住 ⇒ 下限为 0）。</summary>
    private static bool IsBareFraction(string token)
        => token.EndsWith("fr", StringComparison.Ordinal)
           && double.TryParse(token[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    /// <summary>显式非零长度（数值 + 受控单位）。</summary>
    private static bool IsExplicitLength(string token)
    {
        foreach (var unit in FloorUnits)
        {
            if (!token.EndsWith(unit, StringComparison.Ordinal)) continue;
            var number = token[..^unit.Length];
            return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0;
        }

        return false;
    }

    /// <summary>「受控词 <c>none</c> 或 显式非零长度」（三值化：禁空串/无单位数）。</summary>
    private static bool IsLengthOrNone(string token)
        => string.Equals(token, "none", StringComparison.OrdinalIgnoreCase) || IsExplicitLength(token);

    /// <summary>函数调用首参（括号深度感知；用于 clamp()/minmax() 的下限位）。</summary>
    private static string FirstArgument(string call)
    {
        var open = call.IndexOf('(');
        if (open < 0) return call;
        var depth = 0;
        for (var i = open; i < call.Length; i++)
        {
            var ch = call[i];
            if (ch == '(') depth++;
            else if (ch == ')') depth--;
            else if (ch == ',' && depth == 1) return call[(open + 1)..i].Trim();
        }

        return call[(open + 1)..].TrimEnd(')').Trim();
    }

    /// <summary>
    /// L1 格位完备且唯一：每视图恰一条网格；每区域格位不越界；同视图内矩形两两不相交
    /// （互斥出席的区域也必须显式错行 —— 判据载体 = 声明坐标，非运行期出席）。
    /// </summary>
    private static void ValidateLayoutPlacements(
        IReadOnlyList<RegionDecl> regions,
        IReadOnlyList<LayoutDecl> layouts,
        IReadOnlySet<string> viewNames,
        List<UsharpDiagnostic> diagnostics,
        string file)
    {
        var byView = new Dictionary<string, LayoutDecl>(StringComparer.Ordinal);
        foreach (var layout in layouts)
        {
            if (!viewNames.Contains(layout.View))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"网格 '{layout.View}' 未在任何 [Record] view_* 声明（悬空网格）", file, 1));
                continue;
            }

            byView[layout.View] = layout;
        }

        foreach (var group in regions.GroupBy(static r => r.View, StringComparer.Ordinal))
        {
            if (!byView.TryGetValue(group.Key, out var layout))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"视图 '{group.Key}' 缺 [Record] layout_*（网格列/行无声明来源）", file, 1));
                continue;
            }

            var columnCount = layout.ColumnCount;
            var rowCount = layout.RowCount;
            var occupied = new List<(RegionDecl Region, int RowEnd, int ColEnd)>();
            foreach (var region in group)
            {
                var rowEnd = region.Row + region.RowSpan - 1;
                var colEnd = region.Column + region.Span - 1;
                if (rowEnd > rowCount)
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"region_{region.Kind}: row+rowSpan-1={rowEnd} 越界（rows 轨道数 {rowCount}）", file, 1));
                }

                if (colEnd > columnCount)
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"region_{region.Kind}: column+span-1={colEnd} 越界（columns 轨道数 {columnCount}）", file, 1));
                }

                foreach (var other in occupied)
                {
                    if (region.Row > other.RowEnd || rowEnd < other.Region.Row) continue;
                    if (region.Column > other.ColEnd || colEnd < other.Region.Column) continue;
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"视图 '{group.Key}' 格位重叠：region_{other.Region.Kind} 与 region_{region.Kind}"
                        + "（同视图内格位必须两两不相交；浏览器自动放置会接管重叠项）", file, 1));
                }

                occupied.Add((region, rowEnd, colEnd));
            }
        }
    }

    private static JsonArray ToArray(IReadOnlyList<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values) array.Add(value);
        return array;
    }

    private static void RequireTable(
        UsharpCompilation compilation, string tableId, List<UsharpDiagnostic> diagnostics, string file)
    {
        if (compilation.Tables.Any(t => string.Equals(t.TableId, tableId, StringComparison.Ordinal))) return;
        diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationNotProducible,
            $"UI 声明不可产出：未找到 [Table] {tableId}（[Record] table= 的唯一合法目标）", file, 1));
    }

    /// <summary>记录字段白名单校验（未登记的键 ⇒ 诊断；禁静默接收 ⇒ 假声明）。</summary>
    private static void ValidateFields(
        UsharpRecordDecl record, IReadOnlySet<string> allowed, List<UsharpDiagnostic> diagnostics)
    {
        foreach (var field in record.Body.Fields)
        {
            if (allowed.Contains(field.Key)) continue;
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"[Record] {record.RecordId}: 未知字段 '{field.Key}'（[Table] 白名单未登记；禁静默接收）",
                record.SourceFile, record.LineNumber));
        }
    }

    /// <summary>逗号/分号/竖线分隔的受控词串 → 词表（空串 ⇒ 空表）。</summary>
    private static IReadOnlyList<string> SplitList(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        return text.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>
    /// 区域定义（<c>[Record] region_*</c> 单源）：成员关系唯一 owner = <c>view</c> 列。
    /// <para>出现条件 = <c>requiresSurface</c> 非空则需与承载面相交 ∧ <c>suppressedBy</c> 不相交；空 = 恒出现/不被压制。</para>
    /// </summary>
    private sealed record RegionDecl(
        string View, string Kind, string Key, string Role, string? Loc,
        string? TitleLoc, string? EmptyLoc, string? ReasonLoc,
        IReadOnlyList<string> RequiresSurface,
        string Producer, int Column, int Row, int Span, int RowSpan, string MaxHeight, string Overflow,
        string MinWidth, string ReadMode,
        string Actions, int Order, int DeclIndex);

    private static List<RegionDecl> ReadRegions(
        UsharpCompilation compilation, List<UsharpDiagnostic> diagnostics)
    {
        var list = new List<RegionDecl>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var record in compilation.Records)
        {
            if (!record.RecordId.StartsWith(RegionRecordPrefix, StringComparison.Ordinal)) continue;
            index++;
            ValidateFields(record, RegionFields, diagnostics);

            foreach (var line in record.UnparsedLines)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 无法解析的字段行 '{line}'", record.SourceFile, record.LineNumber));
            }

            var kind = Str(record.Body, "kind", record.RecordId[RegionRecordPrefix.Length..]);
            var key = Str(record.Body, "key", string.Empty);
            var view = Str(record.Body, "view", string.Empty);
            var producer = Str(record.Body, "producer", string.Empty);
            var role = Str(record.Body, "role", "region");
            var actions = Str(record.Body, "actions", string.Empty);
            var overflow = Str(record.Body, "overflow", string.Empty);
            var maxHeight = Str(record.Body, "maxHeight", string.Empty);
            var minWidth = Str(record.Body, "minWidth", string.Empty);
            var readMode = Str(record.Body, "readMode", string.Empty);

            if (kind.Length == 0 || key.Length == 0 || view.Length == 0 || producer.Length == 0)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 区域声明缺 kind/key/view/producer（四列必填）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            if (!seen.Add(view + "|" + key))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 容器键重复 '{view}:{key}'（同一视图内唯一）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            if (!RegionRoles.Contains(role))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: role='{role}' 非法（须 ∈ {string.Join("/", RegionRoles)}）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            if (!ActionScopes.Contains(actions))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: actions='{actions}' 非法（须 ∈ {{Control,Preview,Explorer,\"\"}}）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            if (!OverflowModes.Contains(overflow))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: overflow='{overflow}' 非法（须 ∈ {{auto,hidden,\"\"}}）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            // 尺寸/形态三值化（G3）：必须是「受控词 或 显式长度」，禁空串/无单位数（运行期不再兜底）。
            if (!IsLengthOrNone(maxHeight))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: maxHeight='{maxHeight}' 非法（须为 none 或显式长度 {string.Join("/", FloorUnits)}）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            if (!IsLengthOrNone(minWidth))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: minWidth='{minWidth}' 非法（须为 none 或显式长度 {string.Join("/", FloorUnits)}）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            if (!ReadModes.Contains(readMode))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: readMode='{readMode}' 非法（须 ∈ {string.Join("/", ReadModes)}）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            // 落位列必填（U-C 产物闭合判据载体：空值会让装配层回落到手写 CSS）。
            if (!record.Body.TryGet("column", out var columnValue)
                || columnValue is not UsharpScalar { Kind: UsharpScalarKind.Int } columnScalar
                || !int.TryParse(columnScalar.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var column)
                || column < 1)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: column 缺失或非正整数（落位必须显式声明）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            var span = Int(record.Body, "span", 1);
            if (span < 1)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: span 必须 ≥ 1（实测 {span}）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            // 行位置必填（L3 零自动放置的载体：缺行 ⇒ 浏览器自行放置 ⇒ 上下错位复发）。
            if (!record.Body.TryGet("row", out var rowValue)
                || rowValue is not UsharpScalar { Kind: UsharpScalarKind.Int } rowScalar
                || !int.TryParse(rowScalar.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var row)
                || row < 1)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: row 缺失或非正整数（格位必须显式声明）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            var rowSpan = Int(record.Body, "rowSpan", 1);
            if (rowSpan < 1)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: rowSpan 必须 ≥ 1（实测 {rowSpan}）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            var order = Int(record.Body, "order", 0);
            list.Add(new RegionDecl(
                view,
                kind,
                key,
                role,
                StrOrNull(record.Body, "loc"),
                StrOrNull(record.Body, "titleLoc"),
                StrOrNull(record.Body, "emptyLoc"),
                StrOrNull(record.Body, "reasonLoc"),
                SplitList(Str(record.Body, "requiresSurface", string.Empty)),
                producer,
                column,
                row,
                span,
                rowSpan,
                maxHeight,
                overflow,
                minWidth,
                readMode,
                actions,
                order <= 0 ? index : order,
                index));
        }

        if (list.Count == 0)
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationNotProducible,
                $"UI 声明不可产出：未找到任何 [Record] {RegionRecordPrefix}*（区域声明单源不可为空）",
                compilation.Documents.FirstOrDefault()?.FilePath ?? "(memory)", 1));
        }

        return list;
    }
    /// <summary>单视图装配（字段序 = 产物契约序；区域集 = 本视图 region 记录；缺 content.domain ⇒ 不产出）。</summary>
    private static (JsonObject Doc, int Order, string View, List<(string Key, string Role)> Containers)? BuildView(
        UsharpRecordDecl record,
        IReadOnlyList<RegionDecl> regions,
        IReadOnlyDictionary<string, string> locKinds,
        List<UsharpDiagnostic> diagnostics)
    {
        var body = record.Body;
        var suffix = record.RecordId[ViewRecordPrefix.Length..];
        var view = Str(body, "view", suffix);
        if (view.Length == 0)
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"[Record] {record.RecordId}: 缺 view", record.SourceFile, record.LineNumber));
            return null;
        }

        ValidateFields(record, ViewFields, diagnostics);

        // E3：唯一键名 = stateMigration；复数键一律拒绝（禁双写迁移表）。
        if (body.TryGet("stateMigrations", out _))
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"视图 '{view}' 使用复数键 stateMigrations（唯一键名 = stateMigration）",
                record.SourceFile, record.LineNumber));
            return null;
        }

        // 成员关系唯一 owner = 区域记录 view 列 ⇒ 本视图区域集 = 过滤 + 声明序（order，缺省 = 记录序）。
        var viewRegions = regions
            .Where(r => string.Equals(r.View, view, StringComparison.Ordinal))
            .OrderBy(r => r.Order)
            .ThenBy(r => r.DeclIndex)
            .ToList();
        if (viewRegions.Count == 0)
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"视图 '{view}' 区域集为空（无任何 [Record] region_* 的 view='{view}'）",
                record.SourceFile, record.LineNumber));
            return null;
        }

        var regionDocs = new JsonArray();
        var containers = new List<(string Key, string Role)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var slot in ShellSlots)
        {
            if (seen.Add(slot)) containers.Add((slot, "region"));
        }

        foreach (var definition in viewRegions)
        {
            RequireRegionLoc("titleLoc", definition.TitleLoc, locKinds, record, diagnostics);
            RequireRegionLoc("emptyLoc", definition.EmptyLoc, locKinds, record, diagnostics);
            RequireRegionLoc("reasonLoc", definition.ReasonLoc, locKinds, record, diagnostics);

            regionDocs.Add(new JsonObject
            {
                ["kind"] = definition.Kind,
                ["key"] = definition.Key,
                ["role"] = definition.Role,
                ["view"] = definition.View,
                ["producer"] = definition.Producer,
                ["requires"] = ToArray(definition.RequiresSurface),
                ["column"] = definition.Column,
                ["row"] = definition.Row,
                ["span"] = definition.Span,
                ["rowSpan"] = definition.RowSpan,
                ["maxHeight"] = definition.MaxHeight,
                ["overflow"] = definition.Overflow,
                // 格位三值化（与 EmitRegions 同形）：产物缺列 ⇒ 运行期 RegionLayoutAttributes 命中空串即 throw（旧产物）。
                ["minWidth"] = definition.MinWidth,
                ["readMode"] = definition.ReadMode,
                ["actions"] = definition.Actions,
                ["loc"] = definition.Loc is null ? null : JsonValue.Create(definition.Loc),
                ["titleLoc"] = definition.TitleLoc is null ? null : JsonValue.Create(definition.TitleLoc),
                ["emptyLoc"] = definition.EmptyLoc is null ? null : JsonValue.Create(definition.EmptyLoc),
                ["reasonLoc"] = definition.ReasonLoc is null ? null : JsonValue.Create(definition.ReasonLoc),
            });
            if (seen.Add(definition.Key)) containers.Add((definition.Key, definition.Role));
        }

        var migrationDocs = new JsonArray();
        if (Value(body, "stateMigration") is UsharpList migrations)
        {
            foreach (var item in migrations.Items)
            {
                if (item is not UsharpRecord migration) continue;
                var migrationKind = Str(migration, "kind", string.Empty);
                var migrationKey = Str(migration, "key", string.Empty);
                if (migrationKind.Length == 0 || migrationKey.Length == 0)
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"视图 '{view}' stateMigration 缺 kind/key", record.SourceFile, record.LineNumber));
                    continue;
                }

                if (!seen.Contains(migrationKey))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"视图 '{view}' 状态迁移指向不存在容器：{migrationKey}",
                        record.SourceFile, record.LineNumber));
                    continue;
                }

                migrationDocs.Add(new JsonObject { ["kind"] = migrationKind, ["key"] = migrationKey });
            }
        }
        var content = Rec(body, "content");
        var domain = content is null ? string.Empty : Str(content, "domain", string.Empty);
        if (domain.Length == 0)
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"视图 '{view}' 缺 content.domain（禁空内容身份）", record.SourceFile, record.LineNumber));
            return null;
        }

        var contentScope = content is null ? "task" : Str(content, "scope", "task");
        var contentFold = content is null ? string.Empty : Str(content, "fold", string.Empty);

        var anchor = Rec(body, "anchor");
        var anchorChain = anchor is null ? new List<string>() : StrList(anchor, "chain").ToList();
        if (anchorChain.Count == 0) anchorChain.AddRange(new[] { "incoming", "sticky", "declared-default" });
        var anchorOnUnknown = anchor is null ? "default" : Str(anchor, "onUnknown", "default");
        var anchorContainer = anchor is null ? "none" : Str(anchor, "container", "none");

        var panel = Rec(body, "panel");
        var panelRegion = panel is null ? "Nodes" : Str(panel, "region", "Nodes");
        var panelDomain = panel is null ? string.Empty : Str(panel, "domain", string.Empty);
        var panelMode = panel is null ? "none" : Str(panel, "mode", "none");

        var fieldsRecord = Rec(body, "fields");
        var fieldsObject = new JsonObject();
        var roundVisible = true;
        if (fieldsRecord is not null)
        {
            foreach (var field in fieldsRecord.Fields)
            {
                var visible = true;
                if (field.Value is UsharpRecord fieldBody) visible = Bool(fieldBody, "visible", true);
                fieldsObject[field.Key] = new JsonObject { ["visible"] = visible };
            }
        }

        if (fieldsObject.TryGetPropertyValue("round", out var roundNode)
            && roundNode is JsonObject roundObject
            && roundObject.TryGetPropertyValue("visible", out var visibleNode))
        {
            roundVisible = visibleNode!.GetValue<bool>();
        }

        var rulesRecord = Rec(body, "regionRules");
        var rulesObject = new JsonObject();
        if (rulesRecord is not null)
        {
            foreach (var rule in rulesRecord.Fields)
            {
                var grouping = "none";
                var suppress = !roundVisible;
                var allow = new List<string>();
                if (rule.Value is UsharpRecord ruleBody)
                {
                    if (string.Equals(Str(ruleBody, "grouping", "none"), "by-round", StringComparison.Ordinal))
                        grouping = "by-round";
                    if (ruleBody.TryGet("suppressHeader", out _)) suppress = !Bool(ruleBody, "suppressHeader", true);
                    allow = StrList(ruleBody, "fields").ToList();
                }

                var allowArray = new JsonArray();
                foreach (var item in allow) allowArray.Add(item);
                rulesObject[rule.Key] = new JsonObject
                {
                    ["grouping"] = grouping,
                    ["suppressHeader"] = suppress,
                    ["fields"] = allowArray,
                };
            }
        }

        var chainArray = new JsonArray();
        foreach (var item in anchorChain) chainArray.Add(item);

        var factArray = new JsonArray();
        foreach (var item in StrList(body, "factPriority")) factArray.Add(item);

        var selectorOrder = Int(body, "selectorOrder", 100);
        var lifecycle = string.Equals(Str(body, "lifecycle", "on-demand"), "persistent", StringComparison.Ordinal)
            ? "persistent"
            : "on-demand";

        var document = new JsonObject
        {
            ["view"] = view,
            ["viewType"] = Str(body, "viewType", string.Empty),
            ["typeKey"] = Str(body, "typeKey", view),
            ["scopeKey"] = Str(body, "scopeKey", "task"),
            ["snapshot"] = Str(body, "snapshot", "task"),
            ["lifecycle"] = lifecycle,
            ["regions"] = regionDocs,
            ["stateMigration"] = migrationDocs,
            ["content"] = new JsonObject
            {
                ["domain"] = domain,
                ["scope"] = contentScope,
                ["fold"] = contentFold,
            },
            ["anchor"] = new JsonObject
            {
                ["chain"] = chainArray,
                ["onUnknown"] = anchorOnUnknown,
                ["container"] = anchorContainer,
            },
            ["panel"] = new JsonObject
            {
                ["region"] = panelRegion,
                ["domain"] = panelDomain,
                ["mode"] = panelMode,
            },
            ["regionRules"] = rulesObject,
            ["fields"] = fieldsObject,
            ["factPriority"] = factArray,
            ["sidebar"] = Str(body, "sidebar", "readonly-empty"),
            ["composer"] = Str(body, "composer", "none"),
            ["actorLevel"] = Str(body, "actorLevel", "task"),
            ["titleLoc"] = Str(body, "titleLoc", $"text_view_{view}_title"),
            ["subtitleLoc"] = Str(body, "subtitleLoc", $"text_view_{view}_subtitle"),
            ["gatherView"] = Str(body, "gatherView", view),
            ["board"] = Str(body, "board", "none"),
            ["emptyShortCircuit"] = Bool(body, "emptyShortCircuit", true),
            ["sectionFilter"] = Str(body, "sectionFilter", "all"),
            ["renderMode"] = Str(body, "renderMode", "conversation"),
            ["face"] = Str(body, "face", "view"),
            ["faces"] = StrList(body, "faces").Count == 0 ? ToArray(new[] { "view" }) : ToArray(StrList(body, "faces")),
            ["codeSource"] = Str(body, "codeSource", "none"),
            ["faceAction"] = Str(body, "faceAction", "none"),
            ["selectorOrder"] = selectorOrder,
            ["labelLoc"] = Str(body, "labelLoc", $"text_view_{view}_label"),
            ["roundVisible"] = roundVisible,
        };

        return (document, selectorOrder, view, containers);
    }
    /// <summary>区域 loc 列交叉校验：引用的 key 必须已声明且 kind ∈ {text,reason}（禁悬空文案）。</summary>
    private static void RequireRegionLoc(
        string column, string? loc, IReadOnlyDictionary<string, string> locKinds,
        UsharpRecordDecl record, List<UsharpDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(loc)) return;
        if (!locKinds.TryGetValue(loc!, out var kind))
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"[Record] {record.RecordId}: {column}='{loc}' 未在 [Record] loc_* 声明（禁悬空文案）",
                record.SourceFile, record.LineNumber));
            return;
        }

        if (!RegionTextKinds.Contains(kind))
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"[Record] {record.RecordId}: {column}='{loc}' 的 kind='{kind}'（区域文案只允许 text/reason）",
                record.SourceFile, record.LineNumber));
        }
    }

    /// <summary>loc 段（声明序 = <c>[Record] loc_*</c> 序）；键集必须与 <c>[Space] UiLoc</c> 相等。</summary>
    private static JsonArray BuildLocs(
        UsharpCompilation compilation, List<UsharpDiagnostic> diagnostics,
        out IReadOnlyDictionary<string, string> locKinds)
    {
        var array = new JsonArray();
        var recordLocs = new List<string>();
        var kinds = new Dictionary<string, string>(StringComparer.Ordinal);
        var keysByKind = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        locKinds = kinds;

        foreach (var record in compilation.Records)
        {
            if (!record.RecordId.StartsWith(LocRecordPrefix, StringComparison.Ordinal)) continue;
            var loc = record.RecordId[LocRecordPrefix.Length..];
            recordLocs.Add(loc);

            foreach (var line in record.UnparsedLines)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 无法解析的字段行 '{line}'", record.SourceFile, record.LineNumber));
            }

            ValidateFields(record, LocFields, diagnostics);

            var kind = Str(record.Body, "kind", "text");
            if (!LocKinds.Contains(kind))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: kind='{kind}' 非法（须 ∈ {{{string.Join(",", LocKinds)}}}）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            if (!kinds.TryAdd(loc, kind))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: loc 坐标重复 '{loc}'",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            JsonObject? matrix = null;
            if (Rec(record.Body, "matrix") is { } matrixBody)
            {
                matrix = new JsonObject();
                foreach (var pair in matrixBody.Fields)
                {
                    if (pair.Value is UsharpScalar scalar && scalar.Kind == UsharpScalarKind.String)
                        matrix[pair.Key] = scalar.Text;
                }
            }

            var value = StrOrNull(record.Body, "value");
            var onMiss = StrOrNull(record.Body, "onMiss");
            var key = StrOrNull(record.Body, "key");

            if (string.Equals(kind, "class", StringComparison.Ordinal))
            {
                if (matrix is null || matrix.Count == 0)
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: kind=class 必须声明 matrix（受控词 → 类名）",
                        record.SourceFile, record.LineNumber));
                    continue;
                }

                if (string.Equals(onMiss, "fail", StringComparison.Ordinal))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: kind=class 的 onMiss 是类名回退值，不能为 'fail'",
                        record.SourceFile, record.LineNumber));
                    continue;
                }

                onMiss ??= "unknown";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: kind={kind} 缺 value（禁空文案）",
                        record.SourceFile, record.LineNumber));
                    continue;
                }

                onMiss ??= "fail";
                if (onMiss is not ("fail" or "unknown"))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: onMiss='{onMiss}' 非法（非 class 只允许 fail/unknown）",
                        record.SourceFile, record.LineNumber));
                    continue;
                }
            }

            // 承载键（原因码 / 标签键 / 别名源码）：声明面对消费者必须显式，禁由 loc 名反解。
            if (KeyedLocKinds.Contains(kind))
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: kind={kind} 缺 key（承载键必须显式声明）",
                        record.SourceFile, record.LineNumber));
                    continue;
                }

                if (!keysByKind.TryGetValue(kind, out var seenKeys))
                {
                    seenKeys = new HashSet<string>(StringComparer.Ordinal);
                    keysByKind[kind] = seenKeys;
                }

                if (!seenKeys.Add(key!))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: kind={kind} 的 key 重复 '{key}'",
                        record.SourceFile, record.LineNumber));
                    continue;
                }
            }

            array.Add(new JsonObject
            {
                ["loc"] = loc,
                ["kind"] = kind,
                ["key"] = key is null ? null : JsonValue.Create(key),
                ["value"] = value is null ? null : JsonValue.Create(value),
                ["onMiss"] = onMiss,
                ["matrix"] = matrix,
            });
        }

        var file = compilation.Documents.FirstOrDefault()?.FilePath ?? "(memory)";
        if (!compilation.Spaces.TryGet(LocSpace, out var space))
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationNotProducible,
                $"UI 声明不可产出：未找到 [Space] {LocSpace}（loc 坐标集单源）", file, 1));
            return array;
        }

        var declared = space.Axes.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        var records = recordLocs.ToHashSet(StringComparer.Ordinal);
        foreach (var loc in recordLocs)
        {
            if (!declared.Contains(loc))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {LocRecordPrefix}{loc}: 坐标不在 [Space] {LocSpace} 声明内", file, 1));
            }
        }

        foreach (var axis in declared)
        {
            if (!records.Contains(axis))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Space] {LocSpace} 坐标 '{axis}' 缺属性声明（[Record] {LocRecordPrefix}{axis}）", file, 1));
            }
        }

        // 键闭包（结构事实）：reason/label 的 value 必须是已声明 loc；reason-alias 的 value 必须是已声明 reason 键。
        keysByKind.TryGetValue("reason", out var reasonKeys);
        foreach (var entry in array)
        {
            if (entry is not JsonObject item) continue;
            var kind = item["kind"]?.GetValue<string>() ?? string.Empty;
            var value = item["value"]?.GetValue<string>() ?? string.Empty;
            var loc = item["loc"]?.GetValue<string>() ?? string.Empty;
            if (kind is "reason" or "label")
            {
                if (!kinds.TryGetValue(value, out var targetKind))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {LocRecordPrefix}{loc}: kind={kind} 的 value='{value}' 未在 [Record] loc_* 声明（禁悬空文案）", file, 1));
                    continue;
                }

                if (KeyedLocKinds.Contains(targetKind))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {LocRecordPrefix}{loc}: kind={kind} 的 value='{value}' 指向承载键记录（须指向文案 loc）", file, 1));
                }
            }
            else if (kind is "reason-alias")
            {
                if (reasonKeys is null || !reasonKeys.Contains(value))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {LocRecordPrefix}{loc}: kind=reason-alias 的目标码 '{value}' 未声明为 kind=reason", file, 1));
                }
            }
        }

        return array;
    }

    private static UsharpValue? Value(UsharpRecord record, string name)
        => record.TryGet(name, out var value) ? value : null;

    private static string Str(UsharpRecord record, string name, string fallback)
        => record.TryGet(name, out var value) && value is UsharpScalar { Kind: not UsharpScalarKind.Null } scalar
            ? scalar.Text
            : fallback;

    private static string? StrOrNull(UsharpRecord record, string name)
        => record.TryGet(name, out var value) && value is UsharpScalar { Kind: not UsharpScalarKind.Null } scalar
            ? scalar.Text
            : null;

    private static bool Bool(UsharpRecord record, string name, bool fallback)
        => record.TryGet(name, out var value) && value is UsharpScalar { Kind: UsharpScalarKind.Bool } scalar
            ? string.Equals(scalar.Text, "true", StringComparison.OrdinalIgnoreCase)
            : fallback;

    private static int Int(UsharpRecord record, string name, int fallback)
        => record.TryGet(name, out var value)
           && value is UsharpScalar { Kind: UsharpScalarKind.Int } scalar
           && int.TryParse(scalar.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : fallback;

    private static IReadOnlyList<string> StrList(UsharpRecord record, string name)
    {
        var list = new List<string>();
        if (record.TryGet(name, out var value) && value is UsharpList items)
        {
            foreach (var item in items.Items)
            {
                if (item is UsharpScalar { Kind: UsharpScalarKind.String } scalar && scalar.Text.Length > 0)
                    list.Add(scalar.Text);
            }
        }

        return list;
    }

    private static UsharpRecord? Rec(UsharpRecord record, string name)
        => record.TryGet(name, out var value) && value is UsharpRecord nested ? nested : null;
}
