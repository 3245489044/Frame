using System;
using System.Collections.Generic;
using System.IO.MemoryMappedFiles;

namespace Modules.Hardware.Ipc;

/// <summary>
/// 命名共享段读取端缓存：按段名复用已打开的映射与视图，避免「每卡一次 OpenExisting + CreateViewAccessor」。
/// <para>生命周期：段名由写端按进程内单调序列生成（池化名刻意复用），因此同名的段内容只会在写端下一次写入时变化，
/// 缓存映射不会读到「另一个新段」的旧内容。</para>
/// <para>容量有界（LRU）：超出即关闭最久未用的映射；<see cref="Dispose"/> 关闭全部。</para>
/// <para>线程安全：内部加锁；返回的视图在缓存被淘汰/<see cref="Dispose"/> 后失效，调用方不得跨调用持有。</para>
/// </summary>
public sealed class SharedSectionReader : IDisposable
{
    private readonly int _capacity;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _lru = new();
    private readonly object _gate = new();
    private bool _disposed;

    private sealed class Entry
    {
        public MemoryMappedFile Mapping = null!;
        public MemoryMappedViewAccessor View = null!;
        public LinkedListNode<string> Node = null!;
    }

    /// <summary>构造读取缓存。</summary>
    /// <param name="capacity">同时保持打开的段数上界（默认 32：一帧一个 items 段 + 一个背景段 + 余量）。</param>
    public SharedSectionReader(int capacity = 32)
    {
        _capacity = Math.Max(1, capacity);
    }

    /// <summary>取段名对应的只读视图（首次调用打开映射，其后复用）。返回 false 表示段不存在/不可读。</summary>
    public bool TryGetView(string name, out MemoryMappedViewAccessor view)
    {
        view = null!;
        if (string.IsNullOrEmpty(name)) return false;
        lock (_gate)
        {
            if (_disposed) return false;
            if (_entries.TryGetValue(name, out var hit))
            {
                _lru.Remove(hit.Node);
                _lru.AddFirst(hit.Node);
                view = hit.View;
                return true;
            }

            MemoryMappedFile? mapping = null;
            MemoryMappedViewAccessor? accessor = null;
            try
            {
                mapping = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
                accessor = mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            }
            catch
            {
                accessor?.Dispose();
                mapping?.Dispose();
                return false;
            }

            while (_entries.Count >= _capacity) EvictOldestLocked();
            var node = _lru.AddFirst(name);
            _entries[name] = new Entry { Mapping = mapping, View = accessor, Node = node };
            view = accessor;
            return true;
        }
    }

    /// <summary>丢弃一个名字的缓存（写端已重建同名段时用；池化名不需要）。</summary>
    public void Forget(string name)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(name, out var entry)) return;
            _lru.Remove(entry.Node);
            _entries.Remove(name);
            entry.View.Dispose();
            entry.Mapping.Dispose();
        }
    }

    private void EvictOldestLocked()
    {
        var node = _lru.Last;
        if (node is null) return;
        _lru.RemoveLast();
        if (!_entries.Remove(node.Value, out var entry)) return;
        entry.View.Dispose();
        entry.Mapping.Dispose();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var entry in _entries.Values)
            {
                entry.View.Dispose();
                entry.Mapping.Dispose();
            }
            _entries.Clear();
            _lru.Clear();
        }
    }
}
