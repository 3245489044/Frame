#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ContractFramework.Diagnostics;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;

namespace Share.SurfacePaint;

/// <summary>
/// 一帧的降级清单（结构化载体，报告与帧快照共用）：按结构字段去重，并按码/受控词预聚合。
/// <para>消费方读 <see cref="Count"/> / <see cref="CountByCode"/> / <see cref="CountOf"/>；**不得**解析渲染文本。</para>
/// <para>两种判定**方法名不同**（禁止用同名重载，调用点必须一眼看出松紧）：
/// <see cref="ContainsCode"/> = 精确码（旧文本码未入词表时按原文整段精确判），
/// <see cref="ContainsKind"/> = 受控词粗判（同类降级任意一条即命中）。</para>
/// </summary>
public sealed class SurfaceDegradationSet : IReadOnlyList<SurfaceDegradation>
{
    /// <summary>空清单。</summary>
    public static readonly SurfaceDegradationSet Empty = new(Array.Empty<SurfaceDegradation>());

    private readonly SurfaceDegradation[] _items;
    private readonly Dictionary<SurfaceDegradationCode, int> _countByCode = new();
    private readonly Dictionary<SurfaceReason, int> _countByKind = new();
    private readonly string[] _subjects;

    private SurfaceDegradationSet(SurfaceDegradation[] items)
    {
        _items = items;
        var subjects = new List<string>();
        var seenSubjects = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            _countByCode[item.Code] = _countByCode.GetValueOrDefault(item.Code) + 1;
            _countByKind[item.Kind] = _countByKind.GetValueOrDefault(item.Kind) + 1;
            // 主体是不透明标识（卡 key 形如 winforms:00000001:MainView），只在日志边界按原样输出，此处不再切分。
            if (item.Subject.Length > 0 && seenSubjects.Add(item.Subject)) subjects.Add(item.Subject);
        }

        subjects.Sort(StringComparer.Ordinal);
        _subjects = subjects.ToArray();
    }

    /// <summary>由任意序列构造（按结构字段去重；<see cref="SurfaceReason.None"/> 丢弃）。</summary>
    /// <param name="source">降级序列（可空）。</param>
    public static SurfaceDegradationSet From(IEnumerable<SurfaceDegradation>? source)
    {
        if (source is null) return Empty;

        var seen = new HashSet<SurfaceDegradation>();
        var items = new List<SurfaceDegradation>();
        foreach (var item in source)
        {
            if (item.Kind == SurfaceReason.None) continue;
            if (seen.Add(item)) items.Add(item);
        }

        return items.Count == 0 ? Empty : new SurfaceDegradationSet(items.ToArray());
    }

    /// <summary>
    /// 旧文本明细 → 结构化集合（旧数据的唯一入口）。
    /// <para>码未入词表 ⇒ 受控词落到 <see cref="SurfaceReason.Unspecified"/>，原文整段进 <see cref="SurfaceDegradation.Detail"/>：
    /// 因此这类条目只能按 <see cref="ContainsCode"/> 精确判，按 <see cref="ContainsKind"/> 判会把所有旧码混成一个 <c>unspecified</c>。</para>
    /// </summary>
    /// <param name="lines">旧文本明细（可空）。</param>
    /// <param name="stage">发生阶段。</param>
    /// <param name="scope">影响范围。</param>
    /// <param name="subject">主体（卡 key / 宿主 id；可空）。</param>
    public static SurfaceDegradationSet FromLegacyLines(
        IEnumerable<string>? lines, SurfaceDegradationStage stage, SurfaceDegradationScope scope,
        string? subject = null)
    {
        if (lines is null) return Empty;

        var items = new List<SurfaceDegradation>();
        foreach (var line in lines)
        {
            if (SurfaceDegradation.FromLegacy(line, stage, scope, subject) is { } item) items.Add(item);
        }

        return From(items);
    }

    /// <summary>去重后的条目数（**不是**按码聚合的基数；按码基数见 <see cref="CountByCode"/>）。</summary>
    public int Count => _items.Length;

    /// <summary>按下标取降级条目。</summary>
    /// <param name="index">下标。</param>
    public SurfaceDegradation this[int index] => _items[index];

    /// <summary>按结构化码聚合的计数（消费方用这个，不解析文本）。</summary>
    public IReadOnlyDictionary<SurfaceDegradationCode, int> CountByCode => _countByCode;

    /// <summary>按受控词聚合的计数。</summary>
    public IReadOnlyDictionary<SurfaceReason, int> CountByKind => _countByKind;

    /// <summary>去重后的主体清单（序数排序；不含空主体）。</summary>
    public IReadOnlyList<string> Subjects => _subjects;

    /// <summary>某一受控词的出现次数（未出现 ⇒ 0）。</summary>
    /// <param name="kind">受控词。</param>
    public int CountOf(SurfaceReason kind) => _countByKind.GetValueOrDefault(kind);

    /// <summary>
    /// 按**受控词**粗判（同类降级任意一条即命中）。
    /// <para>只适合「这一类降级有没有发生」；定位具体原因请用 <see cref="ContainsCode"/>。</para>
    /// </summary>
    /// <param name="kind">受控词。</param>
    public bool ContainsKind(SurfaceReason kind) => _countByKind.ContainsKey(kind);

    /// <summary>
    /// 按**码文本**精确判（序数全等，不做包含匹配）。
    /// <para>受控码与 <see cref="SurfaceReasonCode.Of"/> 的拼写全等即命中；未入词表的旧码（<see cref="SurfaceReason.Unspecified"/>）
    /// 以 <see cref="SurfaceDegradation.FromLegacy"/> 原样落在 <see cref="SurfaceDegradation.Detail"/> 的整段原文全等即命中。</para>
    /// <para>典型调用点：宿主缺面重绘判 <c>ContainsCode("snapshot-face-missing")</c>——该码不在受控词内，
    /// 若误用 <see cref="ContainsKind"/>（只能判到 <c>unspecified</c>）会静默不重绘。</para>
    /// </summary>
    /// <param name="code">码文本（不含分隔符之后的细节）。</param>
    public bool ContainsCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;
        var trimmed = code.Trim();
        foreach (var item in _items)
        {
            if (string.Equals(item.Code.Text, trimmed, StringComparison.Ordinal)) return true;
            if (item.Kind == SurfaceReason.Unspecified
                && string.Equals(item.Detail, trimmed, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>合并两段清单（去重后并集）。</summary>
    /// <param name="other">另一段（可空）。</param>
    public SurfaceDegradationSet Merge(SurfaceDegradationSet? other)
    {
        if (other is null || other.Count == 0) return this;
        if (Count == 0) return other;
        return From(_items.Concat(other._items));
    }

    /// <summary>受控词计数投影（<c>kind=count</c>，按词名牌序；空 ⇒ 空串）。日志字段 <c>degradationKinds</c> 的唯一来源。</summary>
    public string RenderKinds()
        => _countByKind.Count == 0
            ? string.Empty
            : string.Join(",", _countByKind
                .OrderBy(pair => pair.Key.ToString(), StringComparer.Ordinal)
                .Select(pair => pair.Key + "=" + pair.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>主体投影（逗号分隔，序数排序；空 ⇒ 空串）。日志字段 <c>degradationSubjects</c> 的唯一来源。</summary>
    public string RenderSubjects()
        => _subjects.Length == 0 ? string.Empty : string.Join(",", _subjects);

    /// <summary>
    /// 主体集合摘要（<c>subjects=N,hash=xxxxxxxxxxxxxxxx</c>）：高频日志行的压缩形态。
    /// <para>主体集合几乎不变（29/30/31 抖动），逐项内联占单行约 79% 字节且没有判定力；
    /// 摘要保留「变没变 + 有几项」，明细仍由 <see cref="RenderSubjects"/> 供报告与证据使用。
    /// 摘要算法与 IdentityFramework 的 FNV-1a 64 同式（16 位小写十六进制），跨进程稳定可对拍。</para>
    /// </summary>
    internal string RenderSubjectsDigest()
        => _subjects.Length == 0
            ? string.Empty
            // 前缀 subjects= 是口径声明：同一行的 degradations 是条目数，本字段是去重主体数，
            // 两个数字不得再以同名（count=）并列，否则必被读成「计数不一致」。
            : "subjects=" + _subjects.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)
              + ",hash=" + Fnv1a64Hex(string.Join(",", _subjects));

    /// <summary>FNV-1a 64（UTF-8）：仅用于日志摘要，输出稳定且不引入跨工程依赖。</summary>
    private static string Fnv1a64Hex(string canonical)
    {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var bytes = Encoding.UTF8.GetBytes(canonical);
        var hash = offsetBasis;
        for (var i = 0; i < bytes.Length; i++)
        {
            hash ^= bytes[i];
            hash *= prime;
        }

        return hash.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>旧明细形态投影（<c>;</c> 分隔；空 ⇒ 空串）。报告单行证据用，**不得**作为结构化日志载荷。</summary>
    public string RenderItems()
    {
        if (_items.Length == 0) return string.Empty;
        var builder = new StringBuilder(_items.Length * 24);
        for (var i = 0; i < _items.Length; i++)
        {
            if (i > 0) builder.Append(';');
            builder.Append(LegacyTextOf(_items[i]));
        }

        return builder.ToString();
    }

    /// <summary>结构化单行（<c>kinds=…;subjects=…;items=…</c>）：日志/证据的唯一文本化入口。</summary>
    public string Render()
        => "kinds=" + Value(RenderKinds())
           + ";subjects=" + Value(RenderSubjects())
           + ";items=" + Value(RenderItems());

    /// <inheritdoc />
    public override string ToString() => Render();

    /// <summary>
    /// 【待删】旧字符串明细投影：与结构体化之前的 <c>IReadOnlyList&lt;string&gt;</c> 形态逐项一致，仅供尚未改完的消费者过渡。
    /// <para>删除条件：全部消费者（含 <c>SkinPaintEngine.Paint/PaintDynamic</c>、<c>SkinDiagnostics.LastSkipped</c>）改为读结构字段，
    /// 且 <c>SurfacePaintReport.DetailLines</c> 无调用点后，本方法与 <c>SurfacePaintReport.DetailLines</c> 一并删除。</para>
    /// <para>禁止把它当作结构化日志载荷（那是 kind/subject 丢失的旧形态）。</para>
    /// </summary>
    public IReadOnlyList<string> ToLegacyLines()
    {
        if (_items.Length == 0) return Array.Empty<string>();
        var lines = new string[_items.Length];
        for (var i = 0; i < _items.Length; i++) lines[i] = LegacyTextOf(_items[i]);
        return lines;
    }

    /// <summary>旧文本复现：受控码 ⇒ <c>码[:细节]</c>；未入词表的旧码 ⇒ 原样原文（主体不参与，旧形态本来就没有主体段）。</summary>
    private static string LegacyTextOf(in SurfaceDegradation item)
    {
        if (item.Kind == SurfaceReason.Unspecified) return item.Detail;
        return item.Detail.Length == 0
            ? item.Code.Text
            : item.Code.Text + OutletRecord.Separator + item.Detail;
    }

    private static string Value(string text) => text.Length == 0 ? "-" : text;

    /// <inheritdoc />
    public IEnumerator<SurfaceDegradation> GetEnumerator()
        => ((IEnumerable<SurfaceDegradation>)_items).GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
}
