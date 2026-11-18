using System;

namespace Share.SurfaceVolume.Assembly;

/// <summary>
/// 三态声明值：<see cref="Undeclared"/>（未知）/ 已声明值。
/// <para>「未知」与「显式 0」是两个事实（对齐 AX.NoSilentOutlet 的 VisibleValue 三态）；
/// 缺省不得由调用方补 0，读取方必须走 <see cref="TryGet"/> 或显式分支。</para>
/// </summary>
/// <typeparam name="T">值类型载荷。</typeparam>
public readonly record struct Declared<T> where T : struct
{
    private readonly T _value;

    private Declared(T value, bool declared)
    {
        _value = value;
        IsDeclared = declared;
    }

    /// <summary>是否声明过（<c>default</c> = 未声明）。</summary>
    public bool IsDeclared { get; }

    /// <summary>未声明。</summary>
    public static Declared<T> Undeclared => default;

    /// <summary>显式声明（值可为 <c>default</c>，与未声明不同）。</summary>
    /// <param name="value">声明值。</param>
    public static Declared<T> Of(T value) => new(value, true);

    /// <summary>取值；未声明 ⇒ false（<paramref name="value"/> 为 <c>default</c>，不得当读数使用）。</summary>
    /// <param name="value">声明值。</param>
    public bool TryGet(out T value)
    {
        value = _value;
        return IsDeclared;
    }
}
