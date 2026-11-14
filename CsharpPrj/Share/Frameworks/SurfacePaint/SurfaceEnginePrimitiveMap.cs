#nullable enable

using MathematicalAlgorithms.Surface;
using UiBackend;

namespace Share.SurfacePaint;

/// <summary>声明来源：<see cref="SurfaceDeclarationSource.Assumed"/> = 声明侧缺该格，由本表代填；<see cref="SurfaceDeclarationSource.Declared"/> 只能读 appearance.ushar，禁复制。</summary>
internal enum SurfaceDeclarationSource
{
    Assumed = 0,
    Declared = 1,
}

/// <summary>图元在某载体上的处置（<see cref="SurfacePrimitiveDisposition.Unsupported"/> 为缺省：未登记的图元不得落笔）。</summary>
internal enum SurfacePrimitiveDisposition
{
    Unsupported = 0,
    Native,
    Approximate,
}

/// <summary>一条声明：处置 + 引擎着色器 Kind + 近似原因 + 来源标注。</summary>
/// <param name="Disposition">处置。</param>
/// <param name="DrawKind">引擎绘制项 Kind；Unsupported 为 null。</param>
/// <param name="Reason">近似原因（仅 Approximate）。</param>
/// <param name="Source">来源（推断/声明）。</param>
internal readonly record struct SurfacePrimitivePlacement(
    SurfacePrimitiveDisposition Disposition, ushort? DrawKind, string Reason, SurfaceDeclarationSource Source)
{
    /// <summary>缺省：不支持、不落笔（来源按推断，不冒充声明）。</summary>
    public static readonly SurfacePrimitivePlacement Unsupported =
        new(SurfacePrimitiveDisposition.Unsupported, null, "", SurfaceDeclarationSource.Assumed);
}

/// <summary>
/// **只补 engine 列**的临时声明表：appearance.ushar 的 caps 只有 html / winforms / text 三个载体
/// （<c>appearance.ushar:1157-1170</c>），engine 无记录 ⇒ 本表每格都是 <see cref="SurfaceDeclarationSource.Assumed"/>。
/// <para>不复制其他载体的声明格：GDI 侧仍按 winforms 的声明与自身 switch 执行；本表只回答「engine 缺的那一列」。</para>
/// <para>解除条件：声明侧补上 engine 载体记录后，本表缩到空或删除，两个分派处改为读声明。</para>
/// <para>未登记的图元/越界枚举值 ⇒ Unsupported：载体不得再用 default 分支把未知图元当填充画。</para>
/// </summary>
internal static class SurfaceEnginePrimitiveMap
{
    /// <summary>当前 <see cref="LayerPrimitive"/> 取值个数；新增图元未登记即自动落 Unsupported。</summary>
    private const int KindCount = 12;

    private static readonly SurfacePrimitivePlacement[] Engine = BuildEngine();

    /// <summary>取 engine 载体对该图元的唯一处置（未登记 ⇒ Unsupported）。</summary>
    /// <param name="primitive">图元类型。</param>
    public static SurfacePrimitivePlacement Resolve(LayerPrimitive primitive)
    {
        var index = (int)primitive;
        return (uint)index < (uint)KindCount ? Engine[index] : SurfacePrimitivePlacement.Unsupported;
    }

    // 每一格都是 engine 缺失列的代填（assumed）；Fill/Gradient/… 的 Kind 与着色器常量一一对应。
    // InnerShadow 只能落成 Edge 硬环（着色器 Kind 2 丢弃 blur），故标 Approximate，不假装等价。
    // Noise 的着色器分支（Kind 7）只服务页面场直构项；材质层无一致语义 ⇒ Unsupported（见实施文档）。
    private static SurfacePrimitivePlacement[] BuildEngine()
    {
        var table = new SurfacePrimitivePlacement[KindCount];
        table[(int)LayerPrimitive.Fill] = AssumedNative(SurfaceDrawKind.Fill);
        table[(int)LayerPrimitive.Gradient] = AssumedNative(SurfaceDrawKind.Gradient);
        table[(int)LayerPrimitive.Stroke] = AssumedNative(SurfaceDrawKind.Edge);
        table[(int)LayerPrimitive.Shadow] = AssumedNative(SurfaceDrawKind.Shadow);
        table[(int)LayerPrimitive.InnerShadow] = new(
            SurfacePrimitiveDisposition.Approximate, SurfaceDrawKind.Edge,
            "engine-edge-band-drops-blur-adds-edge-light", SurfaceDeclarationSource.Assumed);
        table[(int)LayerPrimitive.Backdrop] = AssumedNative(SurfaceDrawKind.Backdrop);
        table[(int)LayerPrimitive.Specular] = AssumedNative(SurfaceDrawKind.Spot);
        table[(int)LayerPrimitive.Texture] = AssumedNative(SurfaceDrawKind.Texture);
        table[(int)LayerPrimitive.Decal] = AssumedNative(SurfaceDrawKind.Texture);
        table[(int)LayerPrimitive.Unknown] = SurfacePrimitivePlacement.Unsupported;
        table[(int)LayerPrimitive.Mask] = SurfacePrimitivePlacement.Unsupported;
        table[(int)LayerPrimitive.Noise] = SurfacePrimitivePlacement.Unsupported;
        return table;
    }

    private static SurfacePrimitivePlacement AssumedNative(ushort drawKind) =>
        new(SurfacePrimitiveDisposition.Native, drawKind, "", SurfaceDeclarationSource.Assumed);
}
