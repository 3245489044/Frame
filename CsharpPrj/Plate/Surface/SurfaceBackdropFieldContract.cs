#nullable enable

using System;
using System.Drawing;

namespace UiBackend;

/// <summary>
/// 背景场的**只读契约**（中性层：本工程 net10.0、BCL-only，不含任何 GDI+ 类型）。
/// <para>
/// 定义面必须在中性侧：消费方既有 windows 载体（CPU 光栅/引擎桥），也有 BCL-only 的层；
/// 把契约放在 <c>net10.0-windows</c> 会让前者反向依赖后者（NU1201 的同一病根）。
/// 实现留在 windows 载体侧并引用本契约 —— 方向恒为「实现引用契约」。
/// </para>
/// <para>
/// 写入面（像素源是 <c>Bitmap</c>）不在本契约内：那属于载体私有能力，见各实现所在程序集的
/// <c>IBackdropFieldWriter</c>。读面与写面由同一实例实现，但依赖方向不同。
/// </para>
/// </summary>
public interface IBackdropField : IDisposable
{
    /// <summary>场覆盖的像素尺寸（原点恒为 0,0）。</summary>
    Size Size { get; }

    /// <summary>按矩形求值：返回只读视图，**不复制整窗缓冲**。</summary>
    /// <param name="rect">请求矩形（场像素坐标；实现会与场边界求交）。</param>
    /// <param name="view">只读视图（成功时非空；不持有像素所有权）。</param>
    /// <param name="reason">失败原因码。</param>
    bool TryEvaluate(Rectangle rect, out IBackdropView? view, out string reason);
}

/// <summary>
/// 场的一块**只读视图**（同一单位口径：<see cref="SourceBounds"/> 一律为场像素坐标）。
/// <para>不提供写入面：消费方只能按行读出 RGBA，不能回写场。</para>
/// <para>场释放后视图失效；层合成器保证视图不跨卡/不跨帧存活。</para>
/// </summary>
public interface IBackdropView
{
    /// <summary>视图在场像素坐标中的矩形（诊断/断言/裁片定位的唯一几何）。</summary>
    Rectangle SourceBounds { get; }

    /// <summary>视图宽（像素）。</summary>
    int Width { get; }

    /// <summary>视图高（像素）。</summary>
    int Height { get; }

    /// <summary>按视图尺寸换算的 RGBA 字节数（诊断/断言）。</summary>
    int ByteCount { get; }

    /// <summary>
    /// 把视图像素就地读成 RGBA（直通拷贝；目标长度须为 <see cref="ByteCount"/>）。
    /// <para>只读操作：不修改视图、不修改场。</para>
    /// </summary>
    /// <param name="destination">目标缓冲（调用方持有）。</param>
    void CopyToRgba(byte[] destination);
}
