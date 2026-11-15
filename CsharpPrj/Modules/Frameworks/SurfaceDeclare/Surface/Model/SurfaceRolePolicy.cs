#nullable enable

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 角色语义的**唯一判定点**（表驱动）：角色决定「是否产面」与「能不能承载装饰」。
/// <para>为什么需要：旧实现把「槽 + 父链深度」写成 Gather 里的 if-chain，且 nested/leaf 槽在档里没有映射，
/// 于是未声明容器回落到采集槽 ⇒ 每层容器各得一张完整卡（层叠的第一主因）。</para>
/// <para>本类只做纯映射：输入是结构事实（槽名、深度），输出是角色与能力判定；不读控件类型、不读材质。</para>
/// </summary>
public static class SurfaceRolePolicy
{
    /// <summary>结构宿主（SplitContainer/SplitterPanel）：不产面，边界交给平台/帧宿主。</summary>
    public const string Host = "host";

    /// <summary>内容卡：完整材质面（fill/edge/ring/shadow/chrome 由材质声明决定）。</summary>
    public const string Card = "card";

    /// <summary>区域容器：只保留单层区域底色，不承接环/投影/模糊。</summary>
    public const string Region = "region";

    /// <summary>嵌套容器：继承父面（不产面）。</summary>
    public const string Nested = "nested";

    /// <summary>叶子/行/属性面：继承父面（不产面）。</summary>
    public const string Leaf = "leaf";

    /// <summary>流式容器：继承父面（不产面）。</summary>
    public const string Stream = "stream";

    /// <summary>覆盖层：产面（覆盖语义由调用方声明）。</summary>
    public const string Overlay = "overlay";

    /// <summary>未声明角色（叶子/兜底）：产面，沿用材质声明。</summary>
    public const string Face = "face";

    /// <summary>
    /// 槽名 + 父链深度 → 角色（<see cref="SurfaceNodeMatrix"/> 的薄投影）。
    /// <para>为什么保留签名：调用点（合成期装饰）只需角色名；判定本身已收口到矩阵，
    /// 本类不再持有第二张槽→角色表（D1/D2 的中间态是「两处各判一次」）。</para>
    /// </summary>
    /// <param name="slot">采集期材质槽（结构事实）。</param>
    /// <param name="depth">父链深度（不含窗体；仅用于矩阵层级投影）。</param>
    public static string Of(string? slot, int depth)
        => SurfaceNodeMatrix.Resolve(slot, SurfaceNodeMatrix.TierOf(depth)).Role;

    /// <summary>
    /// 本角色是否产面（**面所有权判据**，投影自矩阵）。
    /// <para>host / nested / leaf / stream 恒不产面：它们只是结构或子区域，像素由父面或页场承接。</para>
    /// </summary>
    /// <param name="role">角色名（大小写不敏感）。</param>
    public static bool PaintsFace(string? role) => SurfaceNodeMatrix.PaintsFaceOfRole(role);

    /// <summary>
    /// 子面是否需要让出祖先进位（父面有边界 ⇒ 子面裁剪到父内容区）。
    /// <para>与 <see cref="PaintsFace"/> 同源：不产面的祖先没有可被覆盖的边界。</para>
    /// </summary>
    /// <param name="role">角色名。</param>
    public static bool ReservesContentInset(string? role) => PaintsFace(role);
}
