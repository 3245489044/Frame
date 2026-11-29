using System;
using System.Collections.Generic;

namespace MathematicalAlgorithms.Transport;

/// <summary>
/// 稀疏活动格：只记录事件影响过的格，避免体积扫描。
/// <para>底层用 <c>bool[]</c> 做 O(1) 去重 + <c>int[]</c> 顺序表做稳定遍历；遍历顺序 = 加入顺序，保证确定性。</para>
/// </summary>
public sealed class ActiveSet3
{
    private readonly bool[] _member;
    private int[] _items;
    private int _count;

    public ActiveSet3(int capacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _member = new bool[capacity];
        _items = new int[Math.Max(16, capacity / 8)];
    }

    public int Count => _count;

    public int Capacity => _member.Length;

    /// <summary>加入一个格；已在集合内返回 false。</summary>
    public bool Add(int index)
    {
        if ((uint)index >= (uint)_member.Length) return false;
        if (_member[index]) return false;
        _member[index] = true;
        if (_count == _items.Length) Array.Resize(ref _items, _items.Length * 2);
        _items[_count++] = index;
        return true;
    }

    public bool Contains(int index) => (uint)index < (uint)_member.Length && _member[index];

    /// <summary>当前活动格（只读前缀）。</summary>
    public ReadOnlySpan<int> Items => _items.AsSpan(0, _count);

    public void Clear()
    {
        for (int i = 0; i < _count; i++) _member[_items[i]] = false;
        _count = 0;
    }

    /// <summary>把活动集扩展到 6 邻接（用于平流后新增的活跃格），返回新增个数。</summary>
    public int ExpandSixNeighbours(int nx, int ny, int nz)
    {
        int[] snapshot = _items[.._count];
        int added = 0;
        for (int i = 0; i < snapshot.Length; i++)
        {
            int idx = snapshot[i];
            int ix = idx % nx;
            int rest = (idx - ix) / nx;
            int iy = rest % ny;
            int iz = (rest - iy) / ny;
            int layer = nx * ny;

            if (ix > 0 && Add(idx - 1)) added++;
            if (ix + 1 < nx && Add(idx + 1)) added++;
            if (iy > 0 && Add(idx - nx)) added++;
            if (iy + 1 < ny && Add(idx + nx)) added++;
            if (iz > 0 && Add(idx - layer)) added++;
            if (iz + 1 < nz && Add(idx + layer)) added++;
        }

        return added;
    }
}
