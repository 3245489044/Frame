namespace ContractFramework.Codes;

/// <summary>
/// 受控码计数器（唯一实现）：把「某个受控码命中了几次」收进一个线程安全账本。
/// <para>为什么必须单源：字符缺口、降级、拒绝原因各自维护 <c>Dictionary&lt;string,int&gt;</c> 时，
/// 码拼写与计数口径会分叉（同一事实两个键），且未登记码可静默计入。
/// 本类型在 <see cref="Add"/> 入口用 <see cref="CodeSet"/> 校验，未登记 ⇒ 抛。</para>
/// <para>与 <see cref="Diagnostics.DiagnosticBag"/> 的分工：Bag 保存「每一条明细」（可重复、可导出），
/// 本类型保存「每码计数」（有界、只增/可清零）。两者不互相替代。</para>
/// </summary>
public sealed class CodeCounter
{
    private readonly CodeSet? _codes;
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

    /// <param name="codes">受控码集（提供后 <see cref="Add"/> 对未登记码抛）。</param>
    public CodeCounter(CodeSet? codes = null) => _codes = codes;

    /// <summary>累计计数快照（只读副本；读不阻塞写入）。</summary>
    public IReadOnlyDictionary<string, int> Snapshot()
    {
        lock (_gate) return new Dictionary<string, int>(_counts, StringComparer.Ordinal);
    }

    /// <summary>单码计数（未出现 ⇒ 0）。</summary>
    /// <param name="code">受控码。</param>
    public int Count(string code)
    {
        var normalized = Normalize(code);
        lock (_gate) return _counts.GetValueOrDefault(normalized);
    }

    /// <summary>全部码的合计次数（诊断口径）。</summary>
    public long Total
    {
        get
        {
            lock (_gate)
            {
                long total = 0;
                foreach (var count in _counts.Values) total += count;
                return total;
            }
        }
    }

    /// <summary>记一次命中（<paramref name="delta"/> 必须为正；负增量由 <see cref="Reset"/> 承担）。</summary>
    /// <param name="code">受控码。</param>
    /// <param name="delta">增量（&gt;0）。</param>
    public void Add(string code, int delta = 1)
    {
        if (delta <= 0) throw new ArgumentOutOfRangeException(nameof(delta), delta, "计数增量必须为正；清零请用 Reset。");
        var normalized = Normalize(code);
        lock (_gate) _counts[normalized] = _counts.GetValueOrDefault(normalized) + delta;
    }

    /// <summary>清零（装配边界调用；不改变码表）。</summary>
    public void Reset()
    {
        lock (_gate) _counts.Clear();
    }

    private string Normalize(string? code)
        => _codes is null
            ? (string.IsNullOrEmpty(code) ? throw new ArgumentException("码不得为空。", nameof(code)) : code)
            : _codes.Require(code);
}
