namespace Share.SurfaceVolume.Optical;

/// <summary>
/// 光学场快照为空的受控原因（唯一出口；禁静默回退到另一套模型）。
/// <para>只描述「该快照为什么为空」，不描述「上一次提交为什么失败」——失败事实在
/// <see cref="SurfaceFieldCommit"/> 与 <see cref="ISurfaceOpticalFieldPort.LastCommit"/>。</para>
/// </summary>
public enum SurfaceFieldEmptyReason
{
    /// <summary>非空。</summary>
    None = 0,

    /// <summary>本帧没有卡。</summary>
    NoCards = 1,

    /// <summary>有卡但全部无介质贡献（零厚或零消光）。</summary>
    AllTransparent = 2,

    /// <summary>材质光学默认值缺失（不猜值）。</summary>
    MaterialOpticsMissing = 3,

    /// <summary>后端未装配/不可用。</summary>
    BackendUnavailable = 4,

    /// <summary>分辨率/格数超出声明上限。</summary>
    ResolutionOverflow = 5,

    /// <summary>整批校验失败（半批禁止写入）。</summary>
    CommitRejected = 6,

    /// <summary>回退到旧后端（显式标记，不伪装成新模型）。</summary>
    LegacyBackend = 7,
}
