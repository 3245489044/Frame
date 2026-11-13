namespace Modules.Hardware.Graphics;

/// <summary>
/// 本帧网格绘制的<b>指标</b>载体（不是正确性判据）：计数可跨帧相加（<c>operator +</c>），
/// 比值只在读取时由计数重算，因此聚合后仍然成立。
/// <para><b>为什么是指标</b>：共享页的合并条件只依赖「页内索引首尾相接」，而页内分配是首次适配 + 空洞复用。
/// 同一渲染单元的两块先后编辑、几何尺寸变化后，切片可能落到不连续区间，从而产出多次不透明绘制。
/// 这是批处理质量下降（可观测、可聚合），不是「代码写错了」——把它写成 <c>Debug.Assert</c> 会把
/// 性能期望当成正确性判据，正常建造/破坏就能让它停机。</para>
/// <para><b>判据口径（可复算）</b>：<see cref="DrawsPerGroup"/> = 不透明绘制次数 / 去重渲染单元数，
/// 1.0 = 每个单元恰好一次绘制（理想），&gt;1 = 页内切片被空洞打断（退化）；
/// <see cref="DrawsPerChunk"/> = 网格绘制次数 / 绘制块数（含液体逐块提交，液体不跨块合并，故恒 ≥ 1）；
/// <see cref="GroupsPerChunk"/> = 渲染单元数 / 绘制块数（分组档位的结构性比值，目标 ≤ 1/8 由档位给出）。</para>
/// <para>与逐 pass 账本的对账恒等式在 <see cref="DrawReconciliation"/>；本类型只给值的形状，不做采集。</para>
/// </summary>
public readonly record struct MeshDrawStats(
    int DrawnChunks,
    int Groups,
    int OpaqueDrawCalls,
    int WaterDrawCalls)
{
    /// <summary>本帧网格 <c>DrawIndexed</c> 次数（不透明 + 液体）。</summary>
    public int MeshDrawCalls => OpaqueDrawCalls + WaterDrawCalls;

    /// <summary>每个渲染单元平均几次不透明绘制；1.0 = 每组恰好一次（理想批处理）。</summary>
    public double DrawsPerGroup => Groups > 0 ? (double)OpaqueDrawCalls / Groups : 0d;

    /// <summary>每个绘制块平均几次网格绘制（不透明 + 液体）。</summary>
    public double DrawsPerChunk => DrawnChunks > 0 ? (double)MeshDrawCalls / DrawnChunks : 0d;

    /// <summary>每个绘制块折叠成几个渲染单元（结构性比值）。</summary>
    public double GroupsPerChunk => DrawnChunks > 0 ? (double)Groups / DrawnChunks : 0d;

    /// <summary>
    /// 跨帧聚合：计数相加，比值由聚合后的计数重算。
    /// <para>不得对已算好的比值取平均（每帧块数不同，均值不可复算）；本类型只保证计数可加。</para>
    /// </summary>
    public static MeshDrawStats operator +(MeshDrawStats a, MeshDrawStats b) => new(
        a.DrawnChunks + b.DrawnChunks,
        a.Groups + b.Groups,
        a.OpaqueDrawCalls + b.OpaqueDrawCalls,
        a.WaterDrawCalls + b.WaterDrawCalls);
}
