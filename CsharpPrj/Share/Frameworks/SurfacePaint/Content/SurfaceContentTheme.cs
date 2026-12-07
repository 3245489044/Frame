namespace Share.SurfacePaint.Content;

/// <summary>内容页对真实背板的可读程度；未知透明背板不得伪装成已知实色。</summary>
public enum SurfaceBackdropReadability
{
    KnownSolid,
    UnknownTransparent,
    ExplicitScrim,
}

/// <summary>与窗口页底同代的内容主题输入；不包含业务 HTML 颜色。</summary>
public readonly record struct SurfaceContentTheme(
    uint? PageArgb,
    bool BodyTransparent,
    SurfaceBackdropReadability Backdrop,
    string TokenBackground)
{
    public static SurfaceContentTheme FromPage(PageColorSnapshot page)
        => FromPage(page.Argb, page.BodyTransparent);

    public static SurfaceContentTheme FromPage(uint? pageArgb, bool bodyTransparent)
        => bodyTransparent
            ? new SurfaceContentTheme(pageArgb, true, SurfaceBackdropReadability.UnknownTransparent, "transparent")
            : new SurfaceContentTheme(pageArgb, false, SurfaceBackdropReadability.KnownSolid,
                pageArgb is { } argb ? Share.SurfacePaint.SurfaceColor.ToCssHexCompact(unchecked((int)argb)) : "transparent");

    public bool HasKnownSolidBackdrop => Backdrop == SurfaceBackdropReadability.KnownSolid;
}
