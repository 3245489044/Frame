using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
        "view", "key", "kind", "role", "surface", "producer", "column", "span",
        "maxHeight", "overflow", "minWidth", "readMode", "titleLoc", "emptyLoc", "reasonLoc", "actions", "loc", "order",
    };

    /// <summary>列槽表 id（<c>[Table] UiViewFaceLayout</c>；版面语义唯一载体 = 面 → 每列槽序列）。</summary>
    public const string FaceLayoutTable = "UiViewFaceLayout";

    /// <summary>列槽记录前缀（记录 id = <c>faceLayout_&lt;viewKey&gt;_&lt;face&gt;</c>）。</summary>
    public const string FaceLayoutRecordPrefix = "faceLayout_";

    /// <summary>列槽记录字段白名单（未登记 ⇒ 诊断；禁静默接收）。</summary>
    private static readonly HashSet<string> FaceLayoutFields = new(StringComparer.Ordinal)
    {
        "view", "face", "columns", "stack", "order",
    };

    /// <summary>视图网格表 id（<c>[Table] UiViewLayout</c>；列/行轨道唯一来源）。</summary>
    public const string LayoutTable = "UiViewLayout";

    /// <summary>网格记录前缀（记录 id = <c>layout_&lt;viewKey&gt;</c>）。</summary>
    public const string LayoutRecordPrefix = "layout_";

    /// <summary>网格记录字段白名单（未登记 ⇒ 诊断；禁静默接收）。<c>rows</c> 不落声明（行数由列槽深派生）。</summary>
    private static readonly HashSet<string> LayoutFields = new(StringComparer.Ordinal)
    {
        "view", "columns", "gap", "narrowColumns", "narrowBelow", "minContentWidth",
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
        RequireTable(compilation, FaceLayoutTable, diagnostics, file);

        var regions = ReadRegions(compilation, diagnostics);
        var faceLayouts = ReadFaceLayouts(compilation, diagnostics);
        var layouts = ReadLayouts(compilation, diagnostics);
        // 行轨道数 = 各 face 列槽深的最大值（Y-5：行数派生，不由声明手写）。
        var depthByView = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var faceLayout in faceLayouts)
        {
            var depth = faceLayout.Columns.Count == 0
                ? 0
                : faceLayout.Columns.Max(static slots => slots.Count);
            depthByView[faceLayout.View] = depthByView.TryGetValue(faceLayout.View, out var existing)
                ? Math.Max(existing, depth)
                : depth;
        }

        layouts = layouts
            .Select(layout => depthByView.TryGetValue(layout.View, out var depth) && depth > 0
                ? layout with
                {
                    Rows = "repeat(" + depth.ToString(CultureInfo.InvariantCulture) + ", minmax(0, 1fr))",
                    RowCount = depth,
                }
                : layout)
            .ToList();
        var locsArray = BuildLocs(compilation, diagnostics, out var locKinds);

        var viewRecords = compilation.Records
            .Where(r => r.RecordId.StartsWith(ViewRecordPrefix, StringComparison.Ordinal))
            .ToList();
        var viewNames = new HashSet<string>(StringComparer.Ordinal);
        var facesByView = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var record in viewRecords)
        {
            var viewName = Str(record.Body, "view", record.RecordId[ViewRecordPrefix.Length..]);
            viewNames.Add(viewName);
            facesByView[viewName] = StrList(record.Body, "faces");
        }

        // 成员关系唯一 owner = 区域记录自身 view 列；指向未声明视图 ⇒ 结构性悬空（不产出）。
        foreach (var region in regions)
        {
            if (viewNames.Contains(region.View)) continue;
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"[Record] region_{region.Kind}: view='{region.View}' 未在任何 [Record] view_* 声明（成员关系悬空）",
                file, 1));
        }

        // L1 格位完备且唯一（构建期裁决；缺格位/越界/重叠 ⇒ 不产出）。
        ValidateLayoutPlacements(regions, layouts, faceLayouts, facesByView, viewNames, diagnostics, file);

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

        var body = new JsonObject
        {
            ["schema"] = Schema,
            ["root"] = Root,
            ["views"] = viewsArray,
            ["regions"] = BuildRegionArray(regions),
            ["layouts"] = BuildLayoutsArray(layouts),
            ["faceLayouts"] = BuildFaceLayoutsArray(faceLayouts),
            ["containers"] = containersArray,
            ["locs"] = locsArray,
        };

        // 文档序 = schema / fingerprint / root / views / regions / containers / locs / defaults（产物契约）。
        var (json, hash) = UsharpRecordJson.SealFingerprint(
            body, UsharpRecordJson.CompactRelaxed, UsharpRecordJson.IndentedRelaxed);
        return new UsharpUiDeclarationResult(json, hash, diagnostics);
    }

    /// <summary>网格记录（<c>[Record] layout_*</c> 单源）：列轨道 + 间距；<c>Rows</c>/<c>RowCount</c> 由列槽深派生。</summary>
    private sealed record LayoutDecl(
        string View, string Columns, string Rows, string Gap, int ColumnCount, int RowCount,
        IReadOnlyList<string> Floors, IReadOnlyList<string> NarrowFloors,
        string NarrowColumns, string NarrowBelow, string MinContentWidth);

    /// <summary>列槽记录（<c>[Record] faceLayout_*</c> 单源）：面 → 每列槽序列（槽 = 区域 key）+ 堆叠声明。</summary>
    private sealed record FaceLayoutDecl(
        string View, string Face, IReadOnlyList<IReadOnlyList<string>> Columns, IReadOnlyList<bool> Stack, int Order);

    /// <summary>读列槽记录（缺 view/face/columns ⇒ 诊断；同 (view,face) 重复 ⇒ 诊断）。</summary>
    private static List<FaceLayoutDecl> ReadFaceLayouts(
        UsharpCompilation compilation, List<UsharpDiagnostic> diagnostics)
    {
        var list = new List<FaceLayoutDecl>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var record in compilation.Records)
        {
            if (!record.RecordId.StartsWith(FaceLayoutRecordPrefix, StringComparison.Ordinal)) continue;
            index++;
            ValidateFields(record, FaceLayoutFields, diagnostics);

            foreach (var line in record.UnparsedLines)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 无法解析的字段行 '{line}'", record.SourceFile, record.LineNumber));
            }

            var view = Str(record.Body, "view", string.Empty);
            var face = Str(record.Body, "face", string.Empty);
            var columnTexts = StrList(record.Body, "columns");
            if (view.Length == 0 || face.Length == 0 || columnTexts.Count == 0)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 缺 view/face/columns（列槽三列必填）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            var stackTexts = StrList(record.Body, "stack");
            if (stackTexts.Count != 0 && stackTexts.Count != columnTexts.Count)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: stack 条数 {stackTexts.Count} ≠ columns 条数 {columnTexts.Count}",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            var columns = new List<IReadOnlyList<string>>(columnTexts.Count);
            foreach (var text in columnTexts) columns.Add(SplitList(text));
            var stack = new List<bool>(columnTexts.Count);
            for (var i = 0; i < columnTexts.Count; i++)
            {
                var token = i < stackTexts.Count ? stackTexts[i].Trim() : "false";
                if (!bool.TryParse(token, out var flag))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: stack[{i}]='{token}' 非法（须为 true/false）",
                        record.SourceFile, record.LineNumber));
                    flag = false;
                }

                stack.Add(flag);
            }

            if (!seen.Add(view + "|" + face))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: (view,face)='{view}.{face}' 列槽重复声明（独特裁决不可判）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            var order = Int(record.Body, "order", 0);
            list.Add(new FaceLayoutDecl(view, face, columns, stack, order <= 0 ? index : order));
        }

        return list;
    }

    private static JsonArray BuildFaceLayoutsArray(IReadOnlyList<FaceLayoutDecl> faceLayouts)
    {
        var array = new JsonArray();
        foreach (var faceLayout in faceLayouts.OrderBy(static f => f.Order))
        {
            var columns = new JsonArray();
            foreach (var slots in faceLayout.Columns)
            {
                var slotArray = new JsonArray();
                foreach (var slot in slots) slotArray.Add(slot);
                columns.Add(slotArray);
            }

            var stack = new JsonArray();
            foreach (var flag in faceLayout.Stack) stack.Add(flag);

            array.Add(new JsonObject
            {
                ["view"] = faceLayout.View,
                ["face"] = faceLayout.Face,
                ["columns"] = columns,
                ["stack"] = stack,
                ["order"] = faceLayout.Order,
            });
        }

        return array;
    }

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
            if (view.Length == 0 || columns.Length == 0)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 缺 view/columns（网格列轨道必填；rows 由列槽深派生）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            // 轨道数在此算一次并随产物落盘（运行期/门禁只读，禁各自再算一遍 ⇒ 单一实现）。
            // 行轨道数不在此算：由列槽深派生（见 Emit 的 depthByView）。
            var columnCount = SplitTracks(columns).Count;
            if (columnCount == 0)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: columns 轨道串为空",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            // 轨道下限构建期判红（G1/R10/R11）：下限摘要随产物落盘，门禁只读 floors，禁二次解析列串（DUP-4）。
            var floors = ValidateLayoutTracks(columns, record.RecordId, record.SourceFile, diagnostics);

            // 窄档（R-2 防漂移）：同表同记录，轨道数必须与主档一致；下限同样按 G1 判红。
            var narrow = Str(record.Body, "narrowColumns", string.Empty);
            var narrowCount = 0;
            IReadOnlyList<string> narrowFloors = Array.Empty<string>();
            if (narrow.Length != 0)
            {
                narrowCount = SplitTracks(narrow).Count;
                if (narrowCount != columnCount)
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {record.RecordId}: narrowColumns 轨道数 {narrowCount} ≠ columns 轨道数 {columnCount}（同表同记录，禁两份漂移）",
                        record.SourceFile, record.LineNumber));
                }

                narrowFloors = ValidateLayoutTracks(narrow, record.RecordId, record.SourceFile, diagnostics);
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

            // 宽度闭合（启动/构建期 fail-closed）：minContentWidth 必须托住列轨道最小宽和；
            // 窄档阈值必须托住窄档轨道最小宽和且不早于主档最小宽（否则中间宽度用普通档必溢出）。
            var gap = Str(record.Body, "gap", string.Empty);
            ValidateLayoutWidthClosure(
                record.RecordId, record.SourceFile, record.LineNumber,
                floors, narrow, narrowFloors, gap, narrowBelow, minContentWidth, diagnostics);

            if (!seen.Add(view))
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {record.RecordId}: 视图 '{view}' 网格重复声明（一视图恰一条）",
                    record.SourceFile, record.LineNumber));
                continue;
            }

            list.Add(new LayoutDecl(
                view, columns, string.Empty, gap, columnCount, 0,
                floors, narrowFloors, narrow, narrowBelow, minContentWidth));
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
                ["narrowFloors"] = ToArray(layout.NarrowFloors),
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

    /// <summary>
    /// 网格宽度闭合校验（构建期 fail-closed）：主档/窄档最小轨道和必须被各自最小宽与阈值托住。
    /// <para>只在px口径可精确求和时校验；非 px 轨道/阈值交由声明词表与运行期门禁处理。</para>
    /// </summary>
    private static void ValidateLayoutWidthClosure(
        string recordId, string file, int line,
        IReadOnlyList<string> floors, string narrowColumns, IReadOnlyList<string> narrowFloors,
        string gap, string narrowBelow, string minContentWidth, List<UsharpDiagnostic> diagnostics)
    {
        if (!string.IsNullOrWhiteSpace(gap) && PxOf(gap) is null) return;
        var gapPx = string.IsNullOrWhiteSpace(gap) ? 0d : PxOf(gap)!.Value;
        var gaps = Math.Max(0, floors.Count - 1) * gapPx;
        var floorSum = SumPx(floors);
        var minPx = PxOf(minContentWidth);
        if (minPx is { } min && floorSum is { } sum)
        {
            var required = sum + gaps;
            if (min + 0.001d < required)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {recordId}: minContentWidth='{minContentWidth}' 小于列轨道最小宽和 {required.ToString("0.#", CultureInfo.InvariantCulture)}px（floors={string.Join("+", floors)} + gap×{floors.Count - 1}）",
                    file, line));
            }
        }

        if (narrowColumns.Length == 0) return;
        var narrowBelowPx = PxOf(narrowBelow);
        if (narrowBelowPx is { } below)
        {
            var narrowSum = SumPx(narrowFloors);
            if (narrowSum is { } nsum)
            {
                var required = nsum + gaps;
                if (below + 0.001d < required)
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"[Record] {recordId}: narrowBelow='{narrowBelow}' 小于窄档列轨道最小宽和 {required.ToString("0.#", CultureInfo.InvariantCulture)}px",
                        file, line));
                }
            }

            if (minPx is { } declaredMin && below + 0.001d < declaredMin)
            {
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"[Record] {recordId}: narrowBelow='{narrowBelow}' 小于 minContentWidth='{minContentWidth}'（窄档切换前普通档必然溢出）",
                    file, line));
            }
        }
    }

    private static double? SumPx(IReadOnlyList<string> floors)
    {
        var total = 0d;
        foreach (var floor in floors)
        {
            if (PxOf(floor) is not { } px) return null;
            total += px;
        }

        return total;
    }

    private static double? PxOf(string token)
    {
        var text = (token ?? string.Empty).Trim();
        if (!text.EndsWith("px", StringComparison.Ordinal)) return null;
        return double.TryParse(text[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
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
    /// L4/L5 列槽裁决（构建期）：每视图恰一条网格；每个 (view,face) 恰一条列槽；
    /// 列槽 token 必属本视图区域键；列号与区域声明列一致；<c>stack=false</c> 的列槽数 ≤1；
    /// 每个区域至少出现在一个面的列槽中（否则声明了却永不落位）。行号不参与（由求值器派生）。
    /// </summary>
    private static void ValidateLayoutPlacements(
        IReadOnlyList<RegionDecl> regions,
        IReadOnlyList<LayoutDecl> layouts,
        IReadOnlyList<FaceLayoutDecl> faceLayouts,
        IReadOnlyDictionary<string, IReadOnlyList<string>> facesByView,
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
                    $"视图 '{group.Key}' 缺 [Record] layout_*（网格列轨道无声明来源）", file, 1));
                continue;
            }

            var columnCount = layout.ColumnCount;
            var regionByKey = new Dictionary<string, RegionDecl>(StringComparer.Ordinal);
            foreach (var region in group)
            {
                if (regionByKey.TryAdd(region.Key, region)) continue;
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"视图 '{group.Key}' 区域键重复：{region.Key}", file, 1));
            }

            var declaredFaces = facesByView.TryGetValue(group.Key, out var faces) ? faces : Array.Empty<string>();
            var placedFaces = new HashSet<string>(StringComparer.Ordinal);
            var placedRegions = new HashSet<string>(StringComparer.Ordinal);

            foreach (var faceLayout in faceLayouts.Where(f => string.Equals(f.View, group.Key, StringComparison.Ordinal)))
            {
                if (!declaredFaces.Contains(faceLayout.Face))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"列槽 '{group.Key}.{faceLayout.Face}' 的 face 不在视图 faces 词表内（{string.Join("/", declaredFaces)}）", file, 1));
                }

                if (!placedFaces.Add(faceLayout.Face))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"视图 '{group.Key}' face='{faceLayout.Face}' 列槽重复（同面多份 ⇒ 裁决不可判）", file, 1));
                }

                if (faceLayout.Columns.Count != columnCount)
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"列槽 '{group.Key}.{faceLayout.Face}' 列数 {faceLayout.Columns.Count} ≠ columnsCount {columnCount}", file, 1));
                }

                for (var c = 0; c < faceLayout.Columns.Count; c++)
                {
                    var slots = faceLayout.Columns[c];
                    var stack = c < faceLayout.Stack.Count && faceLayout.Stack[c];
                    if (slots.Count == 0)
                    {
                        diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                            $"列槽 '{group.Key}.{faceLayout.Face}' 第 {c + 1} 列为空（列存在但无槽 ⇒ 版面不可判）", file, 1));
                    }

                    if (slots.Count > 1 && !stack)
                    {
                        diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                            $"列槽 '{group.Key}.{faceLayout.Face}' 第 {c + 1} 列有 {slots.Count} 块但 stack=false"
                            + "（隐式堆叠不可判；一列一块，多块须显式 stack=true）", file, 1));
                    }

                    foreach (var slot in slots)
                    {
                        if (!regionByKey.TryGetValue(slot, out var region))
                        {
                            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                                $"列槽 '{group.Key}.{faceLayout.Face}' 第 {c + 1} 列槽 '{slot}' 不是本视图区域键（悬空槽）", file, 1));
                            continue;
                        }

                        if (region.Column != c + 1)
                        {
                            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                                $"区域 '{slot}' 声明 column={region.Column} 与列槽位置 {c + 1} 不一致（列号双真值）", file, 1));
                        }

                        placedRegions.Add(slot);
                    }
                }
            }

            foreach (var face in declaredFaces)
            {
                if (!placedFaces.Contains(face))
                {
                    diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                        $"视图 '{group.Key}' face='{face}' 缺 [Record] faceLayout_*（该面无列槽来源）", file, 1));
                }
            }

            foreach (var region in group)
            {
                if (placedRegions.Contains(region.Key)) continue;
                diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                    $"区域 '{region.Key}' 未出现在任何列槽（声明了却永不落位）", file, 1));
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
    /// <para>出现性 = <c>surface</c> 标签 ∩ 承载面矩阵（<c>[Record] surface_*</c>）；空 = 恒出现。</para>
    /// <para>落位只保留列（行号由列槽序派生，声明里不再有 row/rowSpan）。</para>
    /// </summary>
    private sealed record RegionDecl(
        string View, string Kind, string Key, string Role, string? Loc,
        string? TitleLoc, string? EmptyLoc, string? ReasonLoc,
        string Surface,
        string Producer, int Column, int Span, string MaxHeight, string Overflow,
        string MinWidth, string ReadMode,
        string Actions, int Order, int DeclIndex);

    private static JsonArray BuildRegionArray(IReadOnlyList<RegionDecl> regions)
    {
        var array = new JsonArray();
        foreach (var definition in regions
                     .OrderBy(r => r.Order)
                     .ThenBy(r => r.DeclIndex))
        {
            array.Add(new JsonObject
            {
                ["kind"] = definition.Kind,
                ["key"] = definition.Key,
                ["role"] = definition.Role,
                ["view"] = definition.View,
                ["producer"] = definition.Producer,
                ["surface"] = definition.Surface,
                ["column"] = definition.Column,
                ["span"] = definition.Span,
                ["maxHeight"] = definition.MaxHeight,
                ["overflow"] = definition.Overflow,
                ["minWidth"] = definition.MinWidth,
                ["readMode"] = definition.ReadMode,
                ["actions"] = definition.Actions,
                ["loc"] = definition.Loc is null ? null : JsonValue.Create(definition.Loc),
                ["titleLoc"] = definition.TitleLoc is null ? null : JsonValue.Create(definition.TitleLoc),
                ["emptyLoc"] = definition.EmptyLoc is null ? null : JsonValue.Create(definition.EmptyLoc),
                ["reasonLoc"] = definition.ReasonLoc is null ? null : JsonValue.Create(definition.ReasonLoc),
            });
        }
        return array;
    }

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

            // 行位置不再声明（L5 行由序派生）：声明里出现 row/rowSpan ⇒ 白名单判红（未知字段）。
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
                Str(record.Body, "surface", string.Empty).Trim(),
                producer,
                column,
                span,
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

        var viewFaces = StrList(body, "faces");
        if (viewFaces.Count == 0)
        {
            diagnostics.Add(UsharpDiagnostic.Error(UsharpCodes.UiDeclarationShapeInvalid,
                $"视图 '{view}' 未声明 faces（缺省呈现面不可判：禁发射期兜底）",
                record.SourceFile, record.LineNumber));
            return null;
        }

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
            ["regionKinds"] = ToArray(viewRegions.Select(r => r.Kind).ToList()),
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
            ["face"] = Str(body, "face", string.Empty),
            ["faces"] = ToArray(viewFaces),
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
