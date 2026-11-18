using System;

namespace Share.SurfaceVolume.Optical;

/// <summary>一次采样的结构标记（无单位）。</summary>
[Flags]
public enum SurfaceOpticalFlags
{
    /// <summary>无标记。</summary>
    None = 0,

    /// <summary>该样本是介质（厚度 &gt; 0 且消光 &gt; 0），可参与 Beer–Lambert 积分。</summary>
    IsMedium = 1 << 0,

    /// <summary>该样本来自稀疏覆盖（与基底合并）。</summary>
    HasOverride = 1 << 1,

    /// <summary>合成项：必须可见，不得清空 <see cref="SurfaceFieldEmptyReason"/>。</summary>
    IsSynthetic = 1 << 2,
}
