using System.Runtime.CompilerServices;
using System.Text;

namespace MathematicalAlgorithms.Spatial;

/// <summary>
/// 内联定长段数组（<see cref="HeightSpanSet"/> 的存储）。单独声明是为了让集合本身保持
/// 「纯值类型 + 零堆分配」：候选查询在流式热路径上每列都会构造一次，不能引入数组。
/// </summary>
[InlineArray(HeightSpanSet.Capacity)]
internal struct HeightSpanBuffer
{
    private HeightSpan _element0;
}

/// <summary>
/// 列内垂直区间集：一个水平 footprint 内「可能产生可见内容」的若干互不相接的垂直区间（cm）。
/// <para><b>为什么需要它</b>：单个 <see cref="HeightSpan"/> 只能表达一个闭区间，于是「地表壳」
/// 与「洞穴/矿脉深部」被迫用 <c>Min/Max</c> 取包络，中间数百米实心岩层被整列并入候选域
/// （每列 484 段，是候选域放大的唯一乘法点）。内容本来是分层的，包络把层次抹平了。</para>
/// <para><b>语义</b>：保守上界。集合必须覆盖真实内容所在的 Y，可以多包含，绝不漏。
/// 段按 Y 升序、互不重叠、互不相接（相接的区间在 <see cref="Add"/> 时合并）。空集合 = 没有内容。</para>
/// <para><b>容量溢出</b>：段数超过 <see cref="Capacity"/> 时合并「间隙最小的一对」——仍然只多不漏，
/// 只是精度下降。因此溢出不会造成漏洞，只会让候选域略微变宽。</para>
/// <para><b>不可变性</b>：结构可变（`Add`/`Union`），但按值传递；调用方需要「常量集合」时直接用返回值即可。</para>
/// </summary>
public struct HeightSpanSet
{
    /// <summary>单列最多保留的段数。典型内容：地表壳 1 段 + 洞穴壁 2 段 + 树冠 1 段；余量用于矿脉/多洞厅。</summary>
    public const int Capacity = 16;

    private HeightSpanBuffer _segments;
    private int _count;

    /// <summary>空集合（没有任何内容）。</summary>
    public static HeightSpanSet Empty => default;

    /// <summary>单段集合。</summary>
    public static HeightSpanSet Of(in HeightSpan span)
    {
        var set = default(HeightSpanSet);
        set.Add(span.MinY, span.MaxY);
        return set;
    }

    public static HeightSpanSet Of(int minY, int maxY)
    {
        var set = default(HeightSpanSet);
        set.Add(minY, maxY);
        return set;
    }

    /// <summary>段数（0 = 空集合）。</summary>
    public readonly int Count => _count;

    public readonly bool IsEmpty => _count == 0;

    /// <summary>第 <paramref name="index"/> 段（升序）。</summary>
    public readonly HeightSpan this[int index] => _segments[index];

    /// <summary>全部段的并集包络（空集合 ⇒ <see cref="HeightSpan.Empty"/>）。用于只接受单区间的旧接口。</summary>
    public readonly HeightSpan Envelope =>
        _count == 0 ? HeightSpan.Empty : new HeightSpan(_segments[0].MinY, _segments[_count - 1].MaxY);

    /// <summary>并入一个闭区间；自动与相接/重叠的段合并，溢出时合并最小间隙。</summary>
    public void Add(int minY, int maxY)
    {
        if (maxY < minY)
            return;

        int lo = minY;
        int hi = maxY;

        // 1) 吸收所有与 [lo,hi] 重叠或相接的段。
        int write = 0;
        for (int read = 0; read < _count; read++)
        {
            var seg = _segments[read];
            bool disconnected = seg.MaxY < lo - 1 || seg.MinY > hi + 1;
            if (disconnected)
            {
                _segments[write++] = seg;
                continue;
            }

            if (seg.MinY < lo) lo = seg.MinY;
            if (seg.MaxY > hi) hi = seg.MaxY;
        }

        _count = write;

        // 2) 容量已满 ⇒ 先把「间隙最小的一对」合并成一段（只多不漏），腾出一格再插入。
        if (_count >= Capacity)
            MergeNarrowestGap();

        // 3) 按序插入合并后的段。
        int insertAt = _count;
        for (int i = 0; i < _count; i++)
        {
            if (_segments[i].MinY > lo)
            {
                insertAt = i;
                break;
            }
        }

        for (int i = _count; i > insertAt; i--)
            _segments[i] = _segments[i - 1];
        _segments[insertAt] = new HeightSpan(lo, hi);
        _count++;
    }

    public void Union(in HeightSpan span) => Add(span.MinY, span.MaxY);

    public void Union(in HeightSpanSet other)
    {
        for (int i = 0; i < other._count; i++)
            Add(other._segments[i].MinY, other._segments[i].MaxY);
    }

    /// <summary>与 [minY,maxY] 是否相交（保守判定）。</summary>
    public readonly bool Intersects(int minY, int maxY)
    {
        for (int i = 0; i < _count; i++)
        {
            var seg = _segments[i];
            if (seg.MinY > maxY)
                return false;
            if (seg.MaxY >= minY)
                return true;
        }

        return false;
    }

    public readonly bool Contains(int y)
    {
        for (int i = 0; i < _count; i++)
        {
            var seg = _segments[i];
            if (y < seg.MinY)
                return false;
            if (y <= seg.MaxY)
                return true;
        }

        return false;
    }

    /// <summary>各段两端各外扩 <paramref name="amount"/>（cm）；用于覆盖采样步长/插值余量。</summary>
    public readonly HeightSpanSet Expand(int amount) =>
        amount <= 0 ? this : ExpandCore(amount);

    private readonly HeightSpanSet ExpandCore(int amount)
    {
        var set = default(HeightSpanSet);
        for (int i = 0; i < _count; i++)
            set.Add(_segments[i].MinY - amount, _segments[i].MaxY + amount);
        return set;
    }

    /// <summary>夹到 [minY,maxY]；夹空的段被丢弃（与 <see cref="HeightSpan.Clamp"/> 相反：集合里没有内容就真的没有）。</summary>
    public readonly HeightSpanSet Clamp(int minY, int maxY)
    {
        int lo = Math.Min(minY, maxY);
        int hi = Math.Max(minY, maxY);
        var set = default(HeightSpanSet);
        for (int i = 0; i < _count; i++)
        {
            var seg = _segments[i];
            int a = Math.Max(seg.MinY, lo);
            int b = Math.Min(seg.MaxY, hi);
            if (a <= b)
                set.Add(a, b);
        }

        return set;
    }

    /// <summary>
    /// 按 <paramref name="chunkSize"/> 折算成「竖直区块层数」——这就是候选域口径：
    /// 与 <c>ChunkVisibility</c> 里 <c>cy1-cy0+1</c> 的列级累加同式，只是按段求和而不是按单区间。
    /// </summary>
    public readonly long ChunkCount(int chunkSize)
    {
        long total = 0;
        for (int i = 0; i < _count; i++)
        {
            var seg = _segments[i];
            total += ChunkSpace.ChunkIndex(seg.MaxY, chunkSize)
                   - ChunkSpace.ChunkIndex(seg.MinY, chunkSize) + 1;
        }

        return total;
    }

    /// <summary>逐段判等（值语义；避免 record 结构体对内联数组做引用比较）。</summary>
    public readonly bool SequenceEqual(in HeightSpanSet other)
    {
        if (_count != other._count)
            return false;
        for (int i = 0; i < _count; i++)
            if (_segments[i] != other._segments[i])
                return false;
        return true;
    }

    public readonly override string ToString()
    {
        var text = new StringBuilder();
        text.Append('[');
        for (int i = 0; i < _count; i++)
        {
            if (i > 0) text.Append(',');
            text.Append(_segments[i].MinY).Append("..").Append(_segments[i].MaxY);
        }

        text.Append(']');
        return text.ToString();
    }

    /// <summary>把间隙最小的一对相邻段合并成一段（保证保守：只扩大覆盖范围）。</summary>
    private void MergeNarrowestGap()
    {
        int bestIndex = 1;
        int bestGap = _segments[1].MinY - _segments[0].MaxY;
        for (int i = 2; i < _count; i++)
        {
            int gap = _segments[i].MinY - _segments[i - 1].MaxY;
            if (gap < bestGap)
            {
                bestGap = gap;
                bestIndex = i;
            }
        }

        int mergedMax = _segments[bestIndex].MaxY;
        _segments[bestIndex - 1] = new HeightSpan(_segments[bestIndex - 1].MinY, mergedMax);

        for (int i = bestIndex; i < _count - 1; i++)
            _segments[i] = _segments[i + 1];
        _count--;
    }
}
