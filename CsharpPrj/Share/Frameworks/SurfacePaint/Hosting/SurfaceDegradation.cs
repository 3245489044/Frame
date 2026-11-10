#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using SurfacePaint.Contracts;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 降级发生的阶段（属于「码」的一个维度，存储期不拼进文本）。
/// </summary>
public enum SurfaceDegradationStage
{
    /// <summary>未标注。</summary>
    Unknown = 0,

    /// <summary>声明/采集期。</summary>
    Declare,

    /// <summary>计划/解析/事实装配期。</summary>
    Plan,

    /// <summary>组合器自身（后端选择、页场、前置闸）。</summary>
    Compose,

    /// <summary>引擎后端产面。</summary>
    Engine,

    /// <summary>CPU 后端产面。</summary>
    Cpu,

    /// <summary>分层累加器（裁片/叠入/建场）。</summary>
    Layer,

    /// <summary>帧发布/投递。</summary>
    Publish,

    /// <summary>端口/跨层调用。</summary>
    Transport,
}

/// <summary>
/// 降级的影响范围（属于「码」的一个维度）：卡 / 面 / 层 / 帧 / 窗。
/// </summary>
public enum SurfaceDegradationScope
{
    /// <summary>未标注。</summary>
    Unknown = 0,

    /// <summary>单张卡。</summary>
    Card,

    /// <summary>单个卡面。</summary>
    Face,

    /// <summary>单个分层。</summary>
    Layer,

    /// <summary>整帧。</summary>
    Frame,

    /// <summary>整窗。</summary>
    Window,
}

/// <summary>
/// 降级的码：受控词（<see cref="SurfaceReason"/>）+ 阶段 + 范围。
/// <para>三段都是类型字段；文本码只在 <see cref="Text"/> 按 <see cref="SurfaceReasonCode.Of"/> 取。</para>
/// </summary>
/// <param name="Kind">受控词（唯一词表 <see cref="SurfaceReason"/>）。</param>
/// <param name="Stage">发生阶段。</param>
/// <param name="Scope">影响范围。</param>
public readonly record struct SurfaceDegradationCode(
    SurfaceReason Kind,
    SurfaceDegradationStage Stage,
    SurfaceDegradationScope Scope)
{
    /// <summary>稳定文本码（唯一映射点；不含分隔符）。</summary>
    public string Text => SurfaceReasonCode.Of(Kind);
}

/// <summary>
/// 一次降级的结构化记录：<see cref="Code"/> + <see cref="Subject"/> + <see cref="Detail"/>。
/// <para>存储期只留字段，不拼字符串；文本只在日志边界经 <see cref="Render"/> 渲染一次。</para>
/// <para><see cref="Subject"/> 是不透明标识，允许含分隔符（卡 key 形如 <c>winforms:00000001:MainView</c>）；
/// 主体语法（本类允许什么、渲染时如何转义）**只由本类定义**，写入点一律原样传入，不做局部转义。</para>
/// <para><see cref="Detail"/> 是尾段叶子，可含分隔符，不参与切分。</para>
/// </summary>
public readonly record struct SurfaceDegradation
{
    /// <summary>主体转义符（仅 <see cref="Render"/> 使用；与主体自身出现的该字符一并转义）。</summary>
    private const char SubjectEscape = '\\';

    /// <summary>构造一条降级（主体是不透明标识，任何字符都合法）。</summary>
    /// <param name="code">结构化码。</param>
    /// <param name="subject">主体（卡 key / 层 key / 面 key / 窗口 id；可空）。</param>
    /// <param name="detail">细节（原始原因码/异常类型名；可空）。</param>
    public SurfaceDegradation(SurfaceDegradationCode code, string? subject, string? detail)
    {
        Code = code;
        Subject = subject ?? string.Empty;
        Detail = detail ?? string.Empty;
    }

    /// <summary>结构化码（受控词 + 阶段 + 范围）。</summary>
    public SurfaceDegradationCode Code { get; }

    /// <summary>受控词（<see cref="Code"/> 的快捷读取）。</summary>
    public SurfaceReason Kind => Code.Kind;

    /// <summary>主体（卡/层/面/窗口标识；原样存储，含分隔符也合法）。</summary>
    public string Subject { get; }

    /// <summary>细节（原始原因；尾段叶子，可含分隔符）。</summary>
    public string Detail { get; }

    /// <summary>按受控词 + 阶段 + 范围造一条降级。</summary>
    /// <param name="kind">受控词。</param>
    /// <param name="stage">发生阶段。</param>
    /// <param name="scope">影响范围。</param>
    /// <param name="subject">主体（可空）。</param>
    /// <param name="detail">细节（可空）。</param>
    public static SurfaceDegradation Create(
        SurfaceReason kind, SurfaceDegradationStage stage, SurfaceDegradationScope scope,
        string? subject = null, string? detail = null)
        => new(new SurfaceDegradationCode(kind, stage, scope), subject, detail);

    /// <summary>
    /// 「码 + 细节」两个既有字段 → 结构化（计划/解析问题的入参形态）。
    /// <para>码不入词表 ⇒ 码落 <see cref="SurfaceReason.Unspecified"/>，原文整段进细节，不丢信息。</para>
    /// </summary>
    /// <param name="code">受控码或旧码。</param>
    /// <param name="detail">已分离的细节。</param>
    /// <param name="stage">发生阶段。</param>
    /// <param name="scope">影响范围。</param>
    /// <param name="subject">主体（可空）。</param>
    public static SurfaceDegradation FromParts(
        string? code, string? detail, SurfaceDegradationStage stage, SurfaceDegradationScope scope,
        string? subject = null)
    {
        var trimmed = code?.Trim() ?? string.Empty;
        if (SurfaceReasonCode.TryParse(trimmed, out var kind))
        {
            return Create(kind, stage, scope, subject, detail);
        }

        // 未入词表：保留原文（码可能自带细节），整段进 Detail。
        var raw = string.IsNullOrEmpty(detail) ? trimmed : trimmed + SurfaceReasonCode.Separator + detail;
        return Create(SurfaceReason.Unspecified, stage, scope, subject, raw);
    }

    /// <summary>
    /// 旧文本「码[:细节]」→ 结构化（旧数据的唯一入口）。
    /// <para>只按**第一个**分隔符取码（码由 <see cref="SurfaceReasonCode"/> 保证不含分隔符），余下整段是细节。</para>
    /// </summary>
    /// <param name="text">旧文本（可空；空 ⇒ null）。</param>
    /// <param name="stage">发生阶段。</param>
    /// <param name="scope">影响范围。</param>
    /// <param name="subject">主体（可空）。</param>
    public static SurfaceDegradation? FromLegacy(
        string? text, SurfaceDegradationStage stage, SurfaceDegradationScope scope, string? subject = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var raw = text!.Trim();
        var cut = raw.IndexOf(SurfaceReasonCode.Separator);
        if (cut < 0)
        {
            return SurfaceReasonCode.TryParse(raw, out var bare)
                ? Create(bare, stage, scope, subject)
                : Create(SurfaceReason.Unspecified, stage, scope, subject, raw);
        }

        var head = raw[..cut];
        var tail = raw[(cut + 1)..];
        return SurfaceReasonCode.TryParse(head, out var kind)
            ? Create(kind, stage, scope, subject, tail)
            : Create(SurfaceReason.Unspecified, stage, scope, subject, raw);
    }

    /// <summary>
    /// 日志边界渲染（**唯一文本化/主体编码点**）：<c>码:主体:细节</c>，恒为三段（缺省主体写 <c>-</c>）。
    /// <para>码由 <see cref="SurfaceReasonCode"/> 保证不含分隔符；主体按 <see cref="SubjectEscape"/> 转义
    /// （<c>\</c> 与 <see cref="SurfaceReasonCode.Separator"/> 前加 <c>\</c>），因此含分隔符的卡 key 不会破坏段数；
    /// 细节是尾段叶子，原样输出。</para>
    /// <para>恢复方式：按 <see cref="SurfaceReasonCode.Separator"/> 以「最多三段」切分（含转义反斜杠需不计），
    /// 再对主体段去转义；消费方首选读结构字段，不解析本文本。</para>
    /// </summary>
    public string Render()
    {
        var subject = Subject.Length == 0 ? "-" : EscapeSubject(Subject);
        var separator = SurfaceReasonCode.Separator;
        return string.Concat(Code.Text, separator.ToString(), subject, separator.ToString(), Detail);
    }

    /// <summary>主体转义（只在本类渲染时用）：反斜杠与分隔符一律加前缀，保证主体段内不再出现裸分隔符。</summary>
    private static string EscapeSubject(string subject)
    {
        if (subject.IndexOf(SurfaceReasonCode.Separator) < 0 && subject.IndexOf(SubjectEscape) < 0)
        {
            return subject;
        }

        var builder = new StringBuilder(subject.Length + 8);
        foreach (var ch in subject)
        {
            if (ch == SubjectEscape || ch == SurfaceReasonCode.Separator) builder.Append(SubjectEscape);
            builder.Append(ch);
        }

        return builder.ToString();
    }
}

/// <summary>
/// 一帧的降级清单（结构化载体）：按结构字段去重，并按码预聚合计数。
/// <para>消费方读 <see cref="Count"/> / <see cref="CountByCode"/> / <see cref="CountOf"/>，**不得**解析 <see cref="SurfaceDegradation.Render"/> 文本。</para>
/// <para>去重键是 <see cref="SurfaceDegradation"/> 的值（受控词/阶段/范围/主体/细节），不是渲染后的整串。</para>
/// </summary>
public sealed class SurfaceDegradationSet : IReadOnlyList<SurfaceDegradation>
{
    /// <summary>空清单。</summary>
    public static readonly SurfaceDegradationSet Empty = new(Array.Empty<SurfaceDegradation>());

    private readonly SurfaceDegradation[] _items;
    private readonly Dictionary<SurfaceDegradationCode, int> _countByCode = new();
    private readonly Dictionary<SurfaceReason, int> _countByKind = new();

    private SurfaceDegradationSet(SurfaceDegradation[] items)
    {
        _items = items;
        foreach (var item in items)
        {
            _countByCode[item.Code] = _countByCode.GetValueOrDefault(item.Code) + 1;
            _countByKind[item.Kind] = _countByKind.GetValueOrDefault(item.Kind) + 1;
        }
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

    /// <summary>去重后的条目数（**不是**按码聚合的基数；按码基数见 <see cref="CountByCode"/>）。</summary>
    public int Count => _items.Length;

    /// <summary>按下标取降级条目。</summary>
    /// <param name="index">下标。</param>
    public SurfaceDegradation this[int index] => _items[index];

    /// <summary>按结构化码聚合的计数（消费方用这个，不解析文本）。</summary>
    public IReadOnlyDictionary<SurfaceDegradationCode, int> CountByCode => _countByCode;

    /// <summary>按受控词聚合的计数。</summary>
    public IReadOnlyDictionary<SurfaceReason, int> CountByKind => _countByKind;

    /// <summary>某一受控词的出现次数（未出现 ⇒ 0）。</summary>
    /// <param name="kind">受控词。</param>
    public int CountOf(SurfaceReason kind) => _countByKind.GetValueOrDefault(kind);

    /// <summary>某一受控词是否出现。</summary>
    /// <param name="kind">受控词。</param>
    public bool Contains(SurfaceReason kind) => _countByKind.ContainsKey(kind);

    /// <inheritdoc />
    public IEnumerator<SurfaceDegradation> GetEnumerator()
        => ((IEnumerable<SurfaceDegradation>)_items).GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
}
