namespace Modules.Observe.Metrics;

/// <summary>
/// 精确样本窗口：固定容量、不扩容，窗口结束时排序取精确分位。
/// <para>与 <see cref="MetricHistogram"/> 的分工：直方图 O(1) 落桶、分位是桶上界近似；
/// 本类型保留原样本换精确分位，代价是读取时排序。样本单位由调用方定义（只存 <see cref="long"/>），
/// 本类型不做单位换算。</para>
/// </summary>
public sealed class MetricSampleWindow
{
    private readonly long[] _samples;
    private readonly long[] _sortBuffer;
    private int _count;
    private long _max;
    private long _dropped;

    public MetricSampleWindow(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _samples = new long[capacity];
        _sortBuffer = new long[capacity];
    }

    /// <summary>窗口内已有样本数（满后不再增长）。</summary>
    public int Count => _count;

    /// <summary>样本最大值；无样本为 0。</summary>
    public long Max => _count == 0 ? 0 : _max;

    /// <summary>窗口满后累计丢弃的样本数（容量恒为构造值；非 0 表示分位只覆盖前 Capacity 个样本）。</summary>
    public long Dropped => _dropped;

    /// <summary>记录一个样本；窗口满后丢弃多余样本（不扩容、不分配、不回绕覆盖），并累计丢弃数。</summary>
    public void Record(long value)
    {
        if (_count >= _samples.Length)
        {
            _dropped++;
            return;
        }

        _samples[_count++] = value;
        if (value > _max) _max = value;
    }

    /// <summary>
    /// 中位值：排序后取下标 <c>Count/2</c>（与逐步骤/分段窗口既有口径一致）。无样本为 0。
    /// </summary>
    public long Median
    {
        get
        {
            if (_count == 0) return 0;
            return Sorted()[_count / 2];
        }
    }

    /// <summary>
    /// 第 <paramref name="percentile"/> 分位（0..1）：排序后取下标 <c>ceil(p·Count)-1</c>（夹到 [0, Count-1]）。
    /// 无样本为 0。
    /// </summary>
    public long Percentile(double percentile)
    {
        if (_count == 0) return 0;

        var sorted = Sorted();
        int index = (int)Math.Ceiling(percentile * _count) - 1;
        if (index < 0) index = 0;
        if (index >= _count) index = _count - 1;
        return sorted[index];
    }

    /// <summary>清空窗口（不释放缓冲区）。</summary>
    public void Reset()
    {
        _count = 0;
        _max = 0;
        _dropped = 0;
    }

    private long[] Sorted()
    {
        Array.Copy(_samples, _sortBuffer, _count);
        Array.Sort(_sortBuffer, 0, _count);
        return _sortBuffer;
    }
}
