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

    /// <summary>移出一个格（保持加入顺序）；返回是否原本在集合内。非热路径。</summary>
    public bool Remove(int index)
    {
        if ((uint)index >= (uint)_member.Length) return false;
        if (!_member[index]) return false;

        _member[index] = false;
        for (int i = 0; i < _count; i++)
        {
            if (_items[i] != index) continue;

            for (int j = i + 1; j < _count; j++) _items[j - 1] = _items[j];
            _count--;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 原地按谓词压缩：<paramref name="keep"/> 返回 false 的格被移除，其余保持加入顺序。
    /// <para>供「Empty 剔除 / 休眠剔除」使用；返回移除个数。</para>
    /// </summary>
    public int Compact(Predicate<int> keep)
    {
        ArgumentNullException.ThrowIfNull(keep);

        int write = 0;
        for (int read = 0; read < _count; read++)
        {
            int index = _items[read];
            if (keep(index))
            {
                _items[write++] = index;
                continue;
            }

            _member[index] = false;
        }

        int removed = _count - write;
        _count = write;
        return removed;
    }

    /// <summary>
    /// 把满足谓词的格追加到 <paramref name="target"/>（本集合不变），供双缓冲活动集使用：
    /// <c>next.Clear(); current.CopyWhere(next, keep);</c>。返回实际新增个数（去重由目标集合保证）。
    /// </summary>
    public int CopyWhere(ActiveSet3 target, Predicate<int> keep)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(keep);

        int added = 0;
        for (int i = 0; i < _count; i++)
        {
            int index = _items[i];
            if (keep(index) && target.Add(index)) added++;
        }

        return added;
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
