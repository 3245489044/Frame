#nullable enable

namespace Share.SurfaceVolume.Eval;

/// <summary>
/// 整屏落笔面（载体实现）：求值面 = **已烘整窗图**，编排层只下发「保留」或「覆写哪个 tile」。
/// <para>D≤1 是零写：不得重画页场、不得重画卡面——那两个动作会把已烘像素抹掉。</para>
/// </summary>
public interface ISurfaceEvalSurface
{
    /// <summary>D≤1：保留该 tile 的已烘像素（no-op；调用只为账本与诊断）。</summary>
    /// <param name="tileIndex">tile 下标（行主序）。</param>
    void KeepComposed(int tileIndex);

    /// <summary>D≥2：用已合成结果覆写该 tile（唯一改像素的出口）。</summary>
    /// <para>结果是 <see cref="SurfaceEvalPixelFormat.SrgbRgba8"/> 的**预乘**像素、α = 1 − T：
    /// 载体须按 <c>SourceOver</c> 合成（α=0 处保留已烘像素），禁先把结果当作不透明块铺满矩形。</para>
    /// <param name="tileIndex">tile 下标（行主序）。</param>
    /// <param name="pixelBounds">覆写矩形（设备像素）。</param>
    /// <param name="result">已合成结果（尺寸须与矩形一致）。</param>
    void BlitComposed(int tileIndex, SurfaceEvalPixelRect pixelBounds, in SurfaceEvalTileResult result);

    /// <summary>
    /// 量化缝测量：把该 tile 指定边的结果像素与相邻**已烘**像素逐通道比对，返回 0..255 的最大级差。
    /// <para>编码口径归载体（与出屏同一编码）；无该方向相邻 tile 或结果格式不支持 ⇒ -1（不伪造 0）。</para>
    /// </summary>
    /// <param name="tileIndex">求值 tile 下标（行主序）。</param>
    /// <param name="result">该 tile 的已合成结果（读取其边缘像素）。</param>
    /// <param name="direction">须测量的边（相对本 tile）。</param>
    int MeasureBoundaryDelta(int tileIndex, in SurfaceEvalTileResult result, SurfaceEvalSeamDirection direction);
}
