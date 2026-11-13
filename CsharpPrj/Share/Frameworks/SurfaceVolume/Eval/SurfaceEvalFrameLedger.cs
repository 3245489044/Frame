#nullable enable

namespace Share.SurfaceVolume.Eval;

/// <summary>
/// 整窗求值账本：**结构性消除**的可复算凭证（不是调参结果）。
/// <para>引擎提交恒 1 次（不再 ⌈N/32⌉ 次批量往返）；回读恒 P·4 字节（不再逐卡 ΣAᵢ，重叠不重复读）；
/// 模糊恒 B 带（不再 N 次逐卡模糊，省 N−B 次）。</para>
/// <para>求值面是已烘整窗图 ⇒ D≤1 为零写；`KeptComposedTiles` 即「保留已烘图」的 tile 数，不再有拷页场成本。</para>
/// </summary>
/// <param name="TileCount">本帧规划的 tile 数（= 可满足数）。</param>
/// <param name="KeptComposedTiles">D≤1 保留已烘像素的 tile 数（D=0 + D=1）。</param>
/// <param name="NoCandidateTiles">D=0 子集（无体积项）。</param>
/// <param name="BakedFaceTiles">D=1 子集（无共程，已烘卡面即结果）。</param>
/// <param name="DowngradedTiles">因档位上限而精确降档的 tile 数（超限 D≥2→D=1）。</param>
/// <param name="ComposedTiles">D≥2 真求值并覆写的 tile 数。</param>
/// <param name="SkippedTiles">端口判定「无有效体积项」而保留已烘图的 D≥2 tile 数（不计入 <paramref name="KeptComposedTiles"/>）。</param>
/// <param name="ProtectedTiles">因继承面保护而放弃覆写、保留已烘图的 D≥2 tile 数（与「本来不需覆写」分开记）。</param>
/// <param name="ProtectedPixels">上述被保护 tile 的像素数（已知局部不精确的面积，不是成本）。</param>
/// <param name="EvaluatedPixels">真求值像素数（成本分母 O·D 的 O）。</param>
/// <param name="CompositorCalls">求值端口调用次数（= <paramref name="ComposedTiles"/> + <paramref name="SkippedTiles"/>）。</param>
/// <param name="ReadbackBytes">整窗回读字节（恒 P·4）。</param>
/// <param name="BlurBands">实际使用的模糊带数。</param>
/// <param name="EngineSubmissions">跨引擎边界的帧提交次数（恒 1）。</param>
/// <param name="MaxTier">本帧生效的档位上限（运行时分支的实际档，不是调参）。</param>
/// <param name="Seam">量化缝报告（&gt;2 级上报，&gt;4 级判红；见 <see cref="SurfaceEvalSeamReport"/>）。</param>
public readonly record struct SurfaceEvalFrameLedger(
    int TileCount,
    int KeptComposedTiles,
    int NoCandidateTiles,
    int BakedFaceTiles,
    int DowngradedTiles,
    int ComposedTiles,
    int SkippedTiles,
    int ProtectedTiles,
    long ProtectedPixels,
    long EvaluatedPixels,
    int CompositorCalls,
    long ReadbackBytes,
    int BlurBands,
    int EngineSubmissions,
    SurfaceEvalDepthTier MaxTier,
    SurfaceEvalSeamReport Seam)
{
    /// <summary>每帧跨边界提交的声明值（单次整窗帧，禁按卡分批）。</summary>
    public const int EngineSubmissionsPerFrame = 1;
}
