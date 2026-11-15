namespace Share.SurfaceVolume.Model;

/// <summary>
/// 一帧里一条「卡面 → UI 板」写入项（单位 DIP；不含任何载体类型）。
/// <para><see cref="VoxelNode"/> 是声明面给出的节点名（<c>material_&lt;id&gt;_voxel_node</c>）；
/// 名 → ID 的解析只在实现侧（能引用声明/内核的组合根）发生。</para>
/// </summary>
/// <param name="CardKey">卡键（归因用，非寻址）。</param>
/// <param name="VoxelNode">板介质节点名（空 ⇒ 该卡不写板，实现返回 false）。</param>
/// <param name="MinXDip">屏幕矩形左界（DIP，视口坐标）。</param>
/// <param name="MinYDip">屏幕矩形上界（DIP）。</param>
/// <param name="MaxXDip">屏幕矩形右界（DIP）。</param>
/// <param name="MaxYDip">屏幕矩形下界（DIP）。</param>
/// <param name="NearDepthDip">沿视线近端深度（DIP；板内层序依据）。</param>
/// <param name="ThicknessDip">
/// 板 z 区间长度（DIP）。<b>不是材质厚度真值</b>：板只承载介质身份与层序，
/// 材质厚度/边缘的真值由唯一解析厚度场提供（实现侧会把它夹到 ≥1 DIP 以保证板上区间非退化）。
/// </param>
/// <param name="FaceId">本帧卡的稠密面号（同代唯一；层序并列时的末位裁决）。</param>
/// <param name="Ior">
/// 声明面给出的折射率（<c>glass_ior</c>；未声明 = <c>null</c>，与「声明为 1.0」是两个事实）。
/// <b>不是板写参数</b>：板只承载介质身份与层序；该字段供求值侧构造板卡片时原样搬运，
/// 禁在行内写 <c>1f</c> 占位（占位会让「未声明」在链路上静默变成空气）。
/// </param>
public readonly record struct SurfaceFieldCard(
    string CardKey,
    string VoxelNode,
    float MinXDip,
    float MinYDip,
    float MaxXDip,
    float MaxYDip,
    float NearDepthDip,
    float ThicknessDip,
    int FaceId,
    float? Ior);

/// <summary>
/// 一次写板的统计（板侧事实；失败时为 <see cref="None"/>，禁把失败伪装成 0 格成功）。
/// </summary>
/// <param name="Cells">本次实际写入的板格数（<c>UiBoardGlass.WriteCard</c> 返回值之和）。</param>
/// <param name="BoardVersion">写后板版本（<c>VirtualMatrix.Version</c>；同一次写入内的代次）。</param>
public readonly record struct SurfaceFieldWriteStats(int Cells, long BoardVersion)
{
    /// <summary>未写 / 失败（0 格且版本未知）。</summary>
    public static readonly SurfaceFieldWriteStats None = new(0, 0);
}

/// <summary>
/// 板写统计的**只读旁路端口**（可选实现）。
/// <para>为什么不是改 <see cref="ISurfaceFieldPort"/> 的签名：那是公共契约的破坏性变更；
/// 统计是诊断事实，用可选接口暴露，调用方按能力探测（<c>port is ISurfaceFieldStatsSource</c>）。</para>
/// <para>实现纪律：每次 <see cref="ISurfaceFieldPort.TryWriteFrame"/> 调用都要刷新本值
/// （成功 = 实际格数 + 写后版本；失败 = <see cref="SurfaceFieldWriteStats.None"/>）。</para>
/// </summary>
public interface ISurfaceFieldStatsSource
{
    /// <summary>最近一次 <c>TryWriteFrame</c> 的统计。</summary>
    SurfaceFieldWriteStats LastWrite { get; }
}

/// <summary>
/// UI 板字段写入口（Frame 侧唯一形态；实现由同时引用内核与声明的组合根注入）。
/// <para><b>每帧恰一次</b>：整帧的卡片一次性交入，实现不得逐卡回写（逐控件写板 = 旁路）。
/// <para><b>失败语义</b>：返回 <c>false</c> = 本帧板值不可用（端口未装配 / 节点名未声明 / 写入异常）。
/// 实现必须在写第一格之前完成全部解析，避免半批写入伪装成整批成功。</para>
/// </summary>
public interface ISurfaceFieldPort
{
    /// <summary>把本帧卡片写入板；返回是否整帧写入成功。</summary>
    /// <param name="cards">本帧卡片（按视口坐标，任意顺序；实现按 <see cref="SurfaceFieldCard.NearDepthDip"/> 定层序）。</param>
    bool TryWriteFrame(ReadOnlySpan<SurfaceFieldCard> cards);
}
