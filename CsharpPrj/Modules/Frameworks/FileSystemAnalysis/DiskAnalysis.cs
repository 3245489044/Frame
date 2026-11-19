using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Modules.Frameworks.FileSystemAnalysis;

/// <summary>
/// 文件系统占用分析（只读内核）：驱动器概览 + 通用文件夹分层扫描。
/// <para>设计约束：只读取文件系统元数据（DriveInfo / FileInfo / DirectoryInfo），
/// 不执行任何删除、移动、重命名或写入操作；“分析”结果与“处置”动作严格分离。</para>
/// <para>通用性：不区分桌面 / 文档 / 下载等“特殊目录”，一切位置都是普通文件夹；
/// 扫描根目录完全由调用方手动指定。</para>
/// <para>层级语义：level = 展示层级。第 1 层列出根目录的直接子项；第 N 层列出第 N-1 层
/// 各子文件夹的直接子项。位于展示层上的文件夹被整体视为一个条目（聚合其内部全部内容的大小）。</para>
/// <para>输出为纯字符串（HTML / Markdown），上屏由宿主负责，故本类对 UI / Agent 零依赖。</para>
/// </summary>
public static class DiskAnalysis
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>目录遍历的绝对深度安全上限，防止异常深的目录树导致长时间挂起。</summary>
    private const int DepthCap = 64;

    /// <summary>驱动器概览：盘符 / 类型 / 容量 / 可用 / 已用 / 使用率（Markdown 表格，供 markdownviewer）。</summary>
    public static string DriveOverview()
    {
        var sb = new StringBuilder();
        sb.AppendLine("## 磁盘概览");
        sb.AppendLine();
        sb.AppendLine("| 盘符 | 类型 | 总容量 | 可用 | 已用 | 使用率 |");
        sb.AppendLine("| :--- | :--- | ---: | ---: | ---: | ---: |");

        var ready = 0;
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady)
                {
                    sb.AppendLine($"| {Md(drive.Name)} | 未就绪 | - | - | - | - |");
                    continue;
                }

                ready++;
                var total = (double)drive.TotalSize;
                var free = (double)drive.AvailableFreeSpace;
                var used = total - free;
                var pct = total <= 0 ? 0 : used / total * 100;
                sb.AppendLine(
                    $"| {Md(drive.Name)} | {Md(drive.DriveType.ToString())} | {Size(total)} | {Size(free)} | {Size(used)} | {pct:F1}% |");
            }
            catch (Exception ex)
            {
                sb.AppendLine($"| {Md(drive.Name)} | 读取失败 | - | - | - | {Md(ex.Message)} |");
            }
        }

        sb.AppendLine();
        sb.AppendLine("> 提示：切到「文件夹扫描」页，手动输入任意文件夹路径，按层级展开分析占用。");
        return sb.ToString();
    }

    /// <summary>
    /// 通用文件夹扫描（核心命令）。手动指定任意文件夹 rootPath，按 level 逐层展开：
    /// 列出“展示层容器”的直接子项，其中每个子文件夹整体聚合为一条记录（含其全部嵌套内容的大小）。
    /// </summary>
    /// <param name="path">要扫描的文件夹路径（支持环境变量如 %USERPROFILE%；留空=用户目录）。</param>
    /// <param name="level">展示层级：1=根目录的直接子项；2=再下一层；依此类推。</param>
    /// <param name="topN">最多返回多少条（按大小降序）。</param>
    /// <param name="minSizeMB">最小大小阈值（MB）。</param>
    /// <param name="pattern">文件名通配符，逗号/分号分隔，支持 * 与 ?；留空=不过滤。</param>
    public static string ScanFolder(string? path, int level, int topN, double minSizeMB, string? pattern)
    {
        var root = ResolvePath(path);
        if (root == null || !Directory.Exists(root))
            return EmptyPage("扫描路径不存在", $"路径：{Md(root ?? "(空)")}。请输入一个有效的文件夹路径。");

        if (level < 1) level = 1;
        if (level > DepthCap) level = DepthCap;
        if (topN <= 0) topN = 100;
        if (minSizeMB < 0) minSizeMB = 0;

        var threshold = minSizeMB * 1024d * 1024d;
        var matcher = BuildMatcher(pattern);
        var sw = System.Diagnostics.Stopwatch.StartNew();

        // 展示层容器：位于深度 (level-1) 的文件夹。level=1 时即根目录本身。
        var containers = GetContainers(root, level - 1);
        var hits = new List<Entry>();
        var skipped = 0;

        foreach (var container in containers)
        {
            string[] files;
            string[] subs;
            try { files = Directory.GetFiles(container); }
            catch { skipped++; files = Array.Empty<string>(); }
            try { subs = Directory.GetDirectories(container); }
            catch { skipped++; subs = Array.Empty<string>(); }

            foreach (var f in files)
            {
                try
                {
                    var fi = new FileInfo(f);
                    if (fi.Length < threshold) continue;
                    if (matcher != null && !matcher.IsMatch(fi.Name)) continue;
                    hits.Add(new Entry(f, Relative(root, f), fi.Length, false, 1, fi.LastWriteTime));
                }
                catch { skipped++; }
            }

            foreach (var d in subs)
            {
                try
                {
                    var di = new DirectoryInfo(d);
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }

                    // 关键语义：子文件夹整体视为一个条目，聚合其内部（含嵌套）全部文件大小。
                    var agg = AggregateFolder(d);
                    skipped += agg.Skipped;
                    if (agg.Bytes < threshold) continue;
                    if (matcher != null && !matcher.IsMatch(di.Name)) continue;
                    hits.Add(new Entry(d, Relative(root, d), agg.Bytes, true, agg.Files, di.LastWriteTime));
                }
                catch { skipped++; }
            }
        }

        sw.Stop();
        hits.Sort((a, b) => b.Size.CompareTo(a.Size));
        var top = hits.Take(Math.Clamp(topN, 1, 1000)).ToList();
        var totalBytes = hits.Sum(h => h.Size);
        var maxBytes = top.Count == 0 ? 1 : Math.Max(1, top[0].Size);

        var sb = new StringBuilder();
        var meta = $"根目录：{root} ｜ 展示层级：{level} ｜ 容器 {containers.Count} ｜ 命中 {hits.Count} ｜ 跳过 {skipped} ｜ 耗时 {sw.ElapsedMilliseconds} ms";
        sb.Append(PageHead("文件夹扫描结果", meta));
        sb.AppendLine($"<div class='summary'>合计 <b>{Size(totalBytes)}</b>；下表为前 {top.Count} 条（文件夹已按整体聚合，不逐文件展开）。</div>");

        if (top.Count == 0)
        {
            sb.AppendLine("<div class='empty'>没有符合条件的条目。可调低阈值、增大层级或更换文件夹后重试。</div>");
        }
        else
        {
            sb.AppendLine("<table><thead><tr>" +
                          "<th>#</th><th>类型</th><th>大小</th><th>条目</th><th>内含文件</th><th>修改时间</th><th>占比</th>" +
                          "</tr></thead><tbody>");
            for (var i = 0; i < top.Count; i++)
            {
                var h = top[i];
                var type = h.IsFolder ? "<span class='tag dir'>文件夹</span>" : "<span class='tag file'>文件</span>";
                var inner = h.IsFolder ? h.FileCount.ToString(Inv) : "-";
                var pct = h.Size * 100d / maxBytes;
                sb.AppendLine(
                    $"<tr><td class='num'>{i + 1}</td><td>{type}</td><td class='num size'>{Size(h.Size)}</td>" +
                    $"<td class='path' title='{Attr(h.FullPath)}'>{Html(h.RelPath)}</td>" +
                    $"<td class='num muted'>{inner}</td>" +
                    $"<td class='num muted'>{h.Modified:yyyy-MM-dd HH:mm}</td>" +
                    $"<td class='barcell'><div class='bar' style='width:{pct:F1}%'></div></td></tr>");
            }
            sb.AppendLine("</tbody></table>");
        }
        sb.Append(PageFoot);
        return sb.ToString();
    }

    /// <summary>
    /// 树形懒加载 provider：列出指定文件夹的一层直接子节点，以结构化树 patch 协议返回（供 treeview 展开时加载）。
    /// <para>子文件夹标记 lazy=true（可继续展开、聚合内部大小作副标题），普通文件作为叶子节点；
    /// 跳过重解析点防环。输出 = TConfig.TreeProtocol 前缀 + JSON（mode=patch, parentId=nodeId, nodes=[...]），
    /// 由值契约层 WriteStructuredTree 局部替换占位节点，保留整树展开态。</para>
    /// </summary>
    /// <param name="nodeId">已展开节点的 id（= 文件夹绝对路径）；支持环境变量，留空=用户目录。</param>
    /// <param name="includeFiles">是否列出普通文件（false=仅文件夹）。</param>
    /// <param name="minSizeMB">文件最小大小阈值（MB），仅过滤文件，不影响文件夹。</param>
    /// <param name="topN">最多返回子节点数（0=不限）。</param>
    /// <param name="mode">写回模式：full=把结果作为整树根（首次载入）；patch=替换 nodeId 节点的子节点（展开时，默认）。</param>
    public static string TreeChildren(string? nodeId, bool includeFiles, double minSizeMB, int topN, string? mode)
    {
        var writeMode = string.Equals(mode, "full", StringComparison.OrdinalIgnoreCase) ? "full" : "patch";
        var dir = ResolvePath(nodeId);
        if (dir == null || !Directory.Exists(dir))
            return EmptyTree(nodeId, writeMode);

        if (minSizeMB < 0) minSizeMB = 0;
        var threshold = minSizeMB * 1024d * 1024d;

        var nodes = new List<TreeNodeWire>();
        string[] subs;
        try { subs = Directory.GetDirectories(dir); }
        catch { subs = Array.Empty<string>(); }

        foreach (var sub in subs)
        {
            try
            {
                var di = new DirectoryInfo(sub);
                if ((di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var agg = AggregateFolder(sub);
                nodes.Add(new TreeNodeWire
                {
                    Id = sub,
                    Text = $"{di.Name}  ({Size(agg.Bytes)}, {agg.Files} 文件)",
                    Lazy = true,
                    HasChildren = true
                });
            }
            catch { /* 无权访问：跳过 */ }
        }

        if (includeFiles)
        {
            string[] files;
            try { files = Directory.GetFiles(dir); }
            catch { files = Array.Empty<string>(); }
            foreach (var f in files)
            {
                try
                {
                    var fi = new FileInfo(f);
                    if (fi.Length < threshold) continue;
                    nodes.Add(new TreeNodeWire
                    {
                        Id = f,
                        Text = $"{fi.Name}  ({Size(fi.Length)})",
                        Lazy = false,
                        HasChildren = false
                    });
                }
                catch { /* 跳过 */ }
            }
        }

        // 文件夹在前、文件在后，均按名称排序（Windows 资源管理器式观感）
        nodes.Sort((a, b) => string.Compare(a.Text, b.Text, StringComparison.OrdinalIgnoreCase));

        if (topN > 0 && nodes.Count > topN)
            nodes = nodes.GetRange(0, topN);

        return SerializeTree(nodeId, nodes, writeMode);
    }

    /// <summary>空结果（full=清空整树；patch=清掉占位与该节点的 + 号）。</summary>
    private static string EmptyTree(string? nodeId, string writeMode)
        => SerializeTree(nodeId, new List<TreeNodeWire>(), writeMode);

    /// <summary>序列化为 TreeData 与值契约共用的结构化树协议（字段一一对应）。</summary>
    private static string SerializeTree(string? parentId, List<TreeNodeWire> nodes, string writeMode)
    {
        var payload = new
        {
            mode = writeMode,
            parentId = writeMode == "patch" ? parentId : null,
            nodes = nodes
        };
        return TConfig.TreeProtocol.Prefix + System.Text.Json.JsonSerializer.Serialize(payload, WireOpts);
    }

    private static readonly System.Text.Json.JsonSerializerOptions WireOpts = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
    };

    /// <summary>与 TreeData.TreeNodeData 字段对齐的线协议 DTO。</summary>
    private sealed class TreeNodeWire
    {
        public string? Id { get; set; }
        public string? Text { get; set; }
        public bool Lazy { get; set; }
        public bool HasChildren { get; set; }
    }

    /// <summary>
    /// 取位于指定深度的文件夹列表（展示层容器）。depth=0 时返回根目录本身。
    /// 跳过重解析点（防环）与无权访问的目录。
    /// </summary>
    private static List<string> GetContainers(string root, int depth)
    {
        var current = new List<string> { root };
        for (var d = 0; d < depth && current.Count > 0; d++)
        {
            var next = new List<string>();
            foreach (var dir in current)
            {
                string[] subs;
                try { subs = Directory.GetDirectories(dir); }
                catch { continue; }
                foreach (var sub in subs)
                {
                    try
                    {
                        var di = new DirectoryInfo(sub);
                        if ((di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        next.Add(sub);
                    }
                    catch { /* ignore */ }
                }
            }
            current = next;
        }
        return current;
    }

    /// <summary>聚合一个文件夹的整体大小：递归累加其内部全部文件，含任意深度的嵌套文件夹。</summary>
    private static (long Bytes, long Files, int Skipped) AggregateFolder(string root)
    {
        long bytes = 0;
        long files = 0;
        var skipped = 0;
        var stack = new Stack<KeyValuePair<string, int>>();
        stack.Push(new KeyValuePair<string, int>(root, 0));

        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            var dir = cur.Key;
            var depth = cur.Value;
            if (depth > DepthCap) { skipped++; continue; }

            string[] fs;
            try { fs = Directory.GetFiles(dir); }
            catch { skipped++; continue; }

            foreach (var f in fs)
            {
                try { bytes += new FileInfo(f).Length; files++; }
                catch { skipped++; }
            }

            string[] ds;
            try { ds = Directory.GetDirectories(dir); }
            catch { skipped++; continue; }

            foreach (var d in ds)
            {
                try
                {
                    var di = new DirectoryInfo(d);
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
                    stack.Push(new KeyValuePair<string, int>(d, depth + 1));
                }
                catch { skipped++; }
            }
        }
        return (bytes, files, skipped);
    }

    /// <summary>解析路径：空值回退用户目录；展开环境变量；去掉包裹引号；统一分隔符。</summary>
    private static string? ResolvePath(string? raw)
    {
        var s = string.IsNullOrWhiteSpace(raw) ? "%USERPROFILE%" : raw!.Trim();
        if (s.Length >= 2 &&
            ((s[0] == '"' && s[^1] == '"') || (s[0] == '\'' && s[^1] == '\'')))
            s = s[1..^1].Trim();

        try { s = Environment.ExpandEnvironmentVariables(s); }
        catch { /* keep raw */ }

        if (s.Length == 0) return null;
        return s.Replace('/', '\\');
    }

    /// <summary>生成相对根目录的展示路径；不在根目录下时回退为完整路径。</summary>
    private static string Relative(string root, string full)
    {
        var r = root.TrimEnd('\\');
        if (full.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase))
            return full[(r.Length + 1)..];
        return full;
    }

    /// <summary>通配符匹配：仅支持 * 与 ?，避免把用户输入当正则执行。</summary>
    private static Regex? BuildMatcher(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return null;
        var parts = pattern!.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(p => p.Trim())
                            .Where(p => p.Length > 0)
                            .Select(p => "^" + Regex.Escape(p).Replace("\\*", ".*").Replace("\\?", ".") + "$");
        var expr = string.Join("|", parts);
        return expr.Length == 0 ? null : new Regex(expr, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string PageHead(string title, string meta) =>
        "<!DOCTYPE html><html><head><meta charset='utf-8'><style>" +
        "body{font-family:'Microsoft YaHei UI',Segoe UI,sans-serif;font-size:13px;color:#1F2937;background:#FFFFFF;margin:0;padding:12px 16px;}" +
        "h2{font-size:16px;margin:0 0 8px;color:#0F172A;}" +
        ".meta{color:#64748B;font-size:12px;margin-bottom:10px;word-break:break-all;}" +
        ".summary{background:#F1F5F9;border-left:3px solid #2563EB;padding:8px 12px;margin-bottom:10px;}" +
        "table{border-collapse:collapse;width:100%;}" +
        "th{background:#F8FAFC;text-align:left;color:#475569;font-weight:600;position:sticky;top:0;}" +
        "th,td{border-bottom:1px solid #E2E8F0;padding:6px 8px;}" +
        "tr:hover td{background:#F8FAFC;}" +
        ".num{white-space:nowrap;}.size{color:#B91C1C;font-weight:600;}" +
        ".path{word-break:break-all;max-width:520px;}.muted{color:#64748B;}" +
        ".barcell{width:140px;}.bar{height:10px;background:#2563EB;border-radius:2px;}" +
        ".tag{display:inline-block;padding:1px 6px;border-radius:3px;font-size:12px;}" +
        ".tag.dir{background:#DBEAFE;color:#1D4ED8;}.tag.file{background:#F1F5F9;color:#475569;}" +
        ".empty{color:#64748B;padding:24px;text-align:center;}" +
        "</style></head><body>" +
        $"<h2>{Html(title)}</h2><div class='meta'>{Html(meta)}</div>";

    private const string PageFoot = "</body></html>";

    private static string EmptyPage(string title, string message) =>
        PageHead(title, "-") + $"<div class='empty'>{Html(message)}</div>" + PageFoot;

    private static string Size(double bytes)
    {
        if (bytes >= 1024d * 1024d * 1024d) return (bytes / (1024d * 1024d * 1024d)).ToString("F2", Inv) + " GB";
        if (bytes >= 1024d * 1024d) return (bytes / (1024d * 1024d)).ToString("F2", Inv) + " MB";
        if (bytes >= 1024d) return (bytes / 1024d).ToString("F1", Inv) + " KB";
        return bytes.ToString("F0", Inv) + " B";
    }

    private static string Html(string? s) => WebUtility.HtmlEncode(s ?? "");
    private static string Attr(string? s) => WebUtility.HtmlEncode(s ?? "").Replace("'", "&#39;");
    private static string Md(string? s) => (s ?? "").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

    private sealed class Entry
    {
        public Entry(string fullPath, string relPath, long size, bool isFolder, long fileCount, DateTime modified)
        {
            FullPath = fullPath;
            RelPath = relPath;
            Size = size;
            IsFolder = isFolder;
            FileCount = fileCount;
            Modified = modified;
        }

        public string FullPath { get; }
        public string RelPath { get; }
        public long Size { get; }
        public bool IsFolder { get; }
        public long FileCount { get; }
        public DateTime Modified { get; }
    }
}
