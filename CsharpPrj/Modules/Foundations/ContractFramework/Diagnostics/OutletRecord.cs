using System.Text;
using ContractFramework.Codes;

namespace ContractFramework.Diagnostics;

/// <summary>
/// 「降级 / 问题」记录壳（唯一形状）：码 + 阶段 + 范围 + 主体 + 细节 + 动作。
/// <para>六个维度都是文本：码/阶段/范围的**词表**属各域（进基座即 J3 违规），本壳只定形状与文本文法。</para>
/// <para>主体是不透明标识（可含分隔符），只在 <see cref="Render"/> 转义；细节是尾段叶子，不参与切分。</para>
/// </summary>
public readonly record struct OutletRecord
{
    /// <summary>文本字段分隔符（码 / 主体 / 细节三段；域内解析同一文法时取本常量，勿再手写 <c>':'</c>）。</summary>
    public const char Separator = ':';

    /// <summary>主体转义符（与主体自身出现的该字符一并转义）。</summary>
    private const char Escape = '\\';

    /// <summary>未标注。</summary>
    public static readonly OutletRecord None = default;

    /// <summary>造一条记录（各维空串 = 未标注）。</summary>
    /// <param name="code">受控码。</param>
    /// <param name="stage">发生阶段（词表属域）。</param>
    /// <param name="scope">影响范围（词表属域）。</param>
    /// <param name="subject">主体（不透明标识）。</param>
    /// <param name="detail">细节（尾段叶子）。</param>
    /// <param name="action">动作（词表属域；唯一动作域见 SurfacePaint.Contracts 的 OutletAction）。</param>
    public OutletRecord(
        string code, string? stage = null, string? scope = null,
        string? subject = null, string? detail = null, string? action = null)
    {
        Code = code ?? string.Empty;
        Stage = stage ?? string.Empty;
        Scope = scope ?? string.Empty;
        Subject = subject ?? string.Empty;
        Detail = detail ?? string.Empty;
        Action = action ?? string.Empty;
    }

    /// <summary>受控码。</summary>
    public string Code { get; }

    /// <summary>发生阶段。</summary>
    public string Stage { get; }

    /// <summary>影响范围。</summary>
    public string Scope { get; }

    /// <summary>主体（原样存储，含分隔符也合法）。</summary>
    public string Subject { get; }

    /// <summary>细节（尾段叶子，可含分隔符）。</summary>
    public string Detail { get; }

    /// <summary>动作（空 = 未标注）。</summary>
    public string Action { get; }

    /// <summary>码为空即未标注条目（登记时丢弃）。</summary>
    public bool IsNone => Code.Length == 0;

    /// <summary>
    /// 唯一文本化点：<c>码:主体:细节</c>，恒三段（缺省主体写 <c>-</c>）。
    /// <para>主体唯一转义点：<see cref="Separator"/> 与 <see cref="Escape"/> 前加 <see cref="Escape"/>，故含分隔符的卡 key 不破坏段数。</para>
    /// <para>恢复方式：按未转义分隔符「最多三段」切分，再对主体段去转义；消费方首选读结构字段，不解析本文本。</para>
    /// </summary>
    public string Render()
    {
        var subject = Subject.Length == 0 ? "-" : EscapeSubject(Subject);
        return Code + Separator + subject + Separator + Detail;
    }

    /// <inheritdoc />
    public override string ToString() => Render();

    private static string EscapeSubject(string subject)
    {
        if (subject.IndexOf(Separator) < 0 && subject.IndexOf(Escape) < 0) return subject;

        var builder = new StringBuilder(subject.Length + 8);
        foreach (var ch in subject)
        {
            if (ch == Escape || ch == Separator) builder.Append(Escape);
            builder.Append(ch);
        }

        return builder.ToString();
    }
}

/// <summary>
/// 记录壳的容器：**只能 <see cref="Add(OutletRecord)"/>**，只做「条目快照」。
/// <para>纪律：查询/筛选/分组/计数/去重一律留给各观测口径自己写——壳一旦长出这些接口，就会成为第二个判据，
/// 各处开始依赖壳的语义而不是各自的口径（本批明确不统一口径）。</para>
/// <para>码校验可选：提供 <see cref="CodeSet"/> 时对未知码抛（fail-fast，禁静默放行）。</para>
/// </summary>
public sealed class OutletLedger
{
    private readonly CodeSet? _codes;
    private readonly List<OutletRecord> _records = new();

    /// <param name="codes">受控码集；提供后 <see cref="Add(OutletRecord)"/> 对未知码抛。</param>
    public OutletLedger(CodeSet? codes = null) => _codes = codes;

    /// <summary>已登记条目数（未标注条目不计）。</summary>
    public int Count => _records.Count;

    /// <summary>条目快照（追加序；调用方拿到的数组不可回写容器）。</summary>
    public IReadOnlyList<OutletRecord> Records => _records.ToArray();

    /// <summary>登记一条记录（未标注码丢弃；有 <see cref="CodeSet"/> 时校验）。</summary>
    /// <param name="record">记录。</param>
    public void Add(OutletRecord record)
    {
        if (record.IsNone) return;

        _codes?.Require(record.Code);
        _records.Add(record);
    }

    /// <summary>登记一条记录（各维空串 = 未标注）。</summary>
    /// <param name="code">受控码。</param>
    /// <param name="stage">发生阶段。</param>
    /// <param name="scope">影响范围。</param>
    /// <param name="subject">主体。</param>
    /// <param name="detail">细节。</param>
    /// <param name="action">动作。</param>
    public void Add(
        string code, string? stage = null, string? scope = null,
        string? subject = null, string? detail = null, string? action = null)
        => Add(new OutletRecord(code, stage, scope, subject, detail, action));
}
