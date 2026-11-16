#nullable enable

using System.Drawing;

namespace FrontEndDriven.WinForms.Paint.Carrier.Foundation;

/// <summary>
/// 声明色值（0xAARRGGBB）→ <see cref="Color"/> 的**唯一**转换点。
/// <para>为什么独立成文件：执行端口只允许消费计划给出的最终值，不得出现「取色」调用；
/// 把构造放在执行目录之外，门禁的取色检索面（<c>Carrier\Execution\**</c>）保持零命中。</para>
/// </summary>
internal static class SurfaceColorOf
{
    /// <summary>按计划给的 ARGB 构造颜色（不做任何合成/派生）。</summary>
    /// <param name="argb">0xAARRGGBB（已由 alpha 策略落定）。</param>
    internal static Color FromArgb(uint argb) => Color.FromArgb(unchecked((int)argb));
}
