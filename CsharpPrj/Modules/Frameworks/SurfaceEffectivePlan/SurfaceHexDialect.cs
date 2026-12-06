namespace Modules.Frameworks.SurfaceEffectivePlan;

/// <summary>8 位十六进制颜色的排列方言；调用方必须显式选择，禁止全局猜测。</summary>
public enum SurfaceHexDialect
{
    /// <summary>未指定。只允许无歧义的 6 位 RGB；8 位输入必须拒绝。</summary>
    Unspecified = 0,

    /// <summary>CSS：#RRGGBBAA，alpha 在末尾。</summary>
    CssRgba = 1,

    /// <summary>Card 旧声明：#AARRGGBB，alpha 在开头。</summary>
    CardArgb = 2,
}
