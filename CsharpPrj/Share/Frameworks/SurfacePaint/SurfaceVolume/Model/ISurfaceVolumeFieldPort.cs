namespace Share.SurfaceVolume.Model;

/// <summary>
/// 厚度场与内距的注入端口（Frame 侧唯一形态）。
/// <para><b>公式真源不在本层</b>：解析厚度场 <c>t(u)=2√(r²−(r−u)²)</c> 与圆角矩形内距的唯一实现在
/// <c>GameEditor.VirtualMatrix.Penetration.PenetrationKernel.RoundedEdgeThickness</c> 及
/// <c>Contracts.PenetrationVolume.ThicknessAtDip/InsideDistanceDip</c>。Frame 不得反向引用内核，
/// 也<b>不得复制第二份公式</b>（两份实现即双真值）；由同时引用内核的装配方（Host）实现本端口并注入。</para>
/// </summary>
public interface ISurfaceVolumeFieldPort
{
    /// <summary>体积在屏幕点 (x,y) 处沿视线的板厚（DIP；≤0 = 该点不在介质内）。</summary>
    float ThicknessAtDip(in SurfaceVolume volume, float xDip, float yDip);

    /// <summary>到圆角矩形边界的内距（DIP；&lt;0 = 在体外）。</summary>
    float InsideDistanceDip(in SurfaceVolume volume, float xDip, float yDip);
}
