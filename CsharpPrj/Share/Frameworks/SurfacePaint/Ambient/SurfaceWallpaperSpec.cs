#nullable enable

namespace Share.SurfacePaint.Ambient;

/// <summary>壁纸铺放方式（令牌 <c>page_wallpaper_fit</c> 的受控词）。</summary>
public enum SurfaceWallpaperFit
{
    /// <summary>等比覆盖（默认）：按世界坐标切片，多窗口取同一张图的不同区域。</summary>
    Cover,

    /// <summary>等比完整显示，空白处填图片平均色。</summary>
    Contain,

    /// <summary>拉伸到宿主整窗（不保持比例）。</summary>
    Stretch,

    /// <summary>原始尺寸居中（超出部分裁掉）。</summary>
    Center,

    /// <summary>平铺（按宿主 DPI 缩放后重复）。</summary>
    Tile,
}

/// <summary>
/// 壁纸目录项（**只描述文件身份**）：fit/dim/blur/parallax 属于渲染令牌，不在这里。
/// <para><see cref="Version"/> = 修改时间 + 文件长度：文件被替换即换版本，解码缓存与场景缓存键随之失效。</para>
/// </summary>
/// <param name="Id">壁纸 id（文件名去扩展名，运行时引用键）。</param>
/// <param name="FilePath">绝对路径（只由目录扫描产生，运行时不接受外部拼接）。</param>
/// <param name="ThemeHint">主题提示（light/dark/any；供 <c>auto</c> 选图）。</param>
/// <param name="Version">内容版本（改写文件即变化）。</param>
public sealed record SurfaceWallpaperSpec(string Id, string FilePath, string ThemeHint, string Version)
{
    /// <summary>缓存键片段（id + 版本）。</summary>
    public string Identity => Id + "@" + Version;
}