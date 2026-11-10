#nullable enable

using System;
using System.Runtime.CompilerServices;

namespace Modules.Leveling;

/// <summary>
/// 当前执行上下文的级别（环境值）。**唯一**运行期级别来源：调用边界的组合根负责
/// <see cref="Enter"/>，业务代码只读 <see cref="TryGet"/>。
/// <para>无环境值 = 未定级 ⇒ 守卫一律拒绝（<c>G-008</c>）；禁止默认 <see cref="Level.Other"/>。</para>
/// <para>使用 <see cref="AsyncLocal{T}"/>，异步流内保持；<see cref="Dispose"/> 恢复进入前值，支持嵌套。</para>
/// </summary>
public sealed class LevelScope : IDisposable
{
    private static readonly AsyncLocal<StrongBox<Level>?> Ambient = new();

    private readonly StrongBox<Level>? _previous;
    private readonly bool _disposed;

    private LevelScope(Level level, StrongBox<Level>? previous)
    {
        Level = level;
        _previous = previous;
        _disposed = false;
    }

    /// <summary>进入的级别。</summary>
    public Level Level { get; }

    /// <summary>当前环境级别；未进入任何作用域时为 <c>null</c>。</summary>
    public static Level? Current => Ambient.Value?.Value;

    /// <summary>进入级别作用域（<c>using</c> 释放即恢复）。</summary>
    public static LevelScope Enter(Level level)
    {
        var scope = new LevelScope(level, Ambient.Value);
        Ambient.Value = new StrongBox<Level>(level);
        return scope;
    }

    /// <summary>读取当前环境级别。</summary>
    public static bool TryGet(out Level level)
    {
        var box = Ambient.Value;
        if (box is null)
        {
            level = default;
            return false;
        }

        level = box.Value;
        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            // 允许重复 Dispose（using + 显式调用），但不改写环境。
            return;
        }

        Ambient.Value = _previous;
    }
}
