namespace Share.SurfaceVolume.Model;

/// <summary>z 事件种类：进入体积（近端）/ 离开体积（近端 + 有效厚度）。</summary>
public enum SurfaceVolumeZEventKind
{
    /// <summary>进入：该体积从此深度起参与段。</summary>
    Enter = 0,

    /// <summary>离开：该体积到此深度止。</summary>
    Exit = 1,
}

/// <summary>
/// tile 级 z 事件表的一项（DIP）。tile 内区（成员集恒定）可一次算好切点，
/// 逐像素只做事件扫描；边缘 tile 无事件表，退回逐像素求。
/// </summary>
public readonly record struct SurfaceVolumeZEvent(float DepthDip, int VolumeIndex, SurfaceVolumeZEventKind Kind);
