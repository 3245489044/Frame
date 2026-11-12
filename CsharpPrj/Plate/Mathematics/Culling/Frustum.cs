using MathematicalAlgorithms.Foundation;
using TConfig.GameMath;

namespace MathematicalAlgorithms.Culling;

/// <summary>
/// 视锥——6 个半空间平面的可见性判据（唯一实现）。
/// <para>由相机姿态（位置 + yaw/pitch + 垂直 FOV + 宽高比）构造平面，以「AABB 中心 + 半径投影」判定可见；
/// 自 Engine VoxelMath 提取，纯数学、无平台绑定。</para>
/// </summary>
public sealed class Frustum
{
    private readonly FrustumPlane _left, _right, _bottom, _top, _near, _far;
    private readonly Vec3 _eye;
    private readonly Vec3 _forward;

    private Frustum(
        in Vec3 eye, in Vec3 forward,
        FrustumPlane left, FrustumPlane right, FrustumPlane bottom,
        FrustumPlane top, FrustumPlane near, FrustumPlane far)
    {
        _eye = eye;
        _forward = forward;
        _left = left; _right = right; _bottom = bottom; _top = top; _near = near; _far = far;
    }

    public Vec3 Eye => _eye;
    public Vec3 Forward => _forward;

    // 同程序集列界判据（FrustumColumnRange）零拷贝读 6 个平面：矩阵/网格约定不进入本类型。

    internal FrustumPlane Left => _left;
    internal FrustumPlane Right => _right;
    internal FrustumPlane Bottom => _bottom;
    internal FrustumPlane Top => _top;
    internal FrustumPlane Near => _near;
    internal FrustumPlane Far => _far;

    /// <summary>从相机姿态构造视锥（near/far 为世界单位）。</summary>
    public static Frustum FromPose(
        in Vec3 eye, float yaw, float pitch,
        float verticalFov, float aspect, float near, float far)
    {
        if (verticalFov <= 0f) throw new ArgumentOutOfRangeException(nameof(verticalFov), "FOV 必须为正");
        if (aspect <= 0f) throw new ArgumentOutOfRangeException(nameof(aspect), "宽高比必须为正");

        var (forward, right, up) = CameraMath.BuildBasis(yaw, pitch);
        if (right == Vec3.Zero) right = new Vec3(0, 0, 1);
        up = Vec3.Cross(right, forward).Normalized();

        float tanV = (float)System.Math.Tan(verticalFov * 0.5f);
        float tanH = tanV * aspect;

        // 各平面法线朝向视锥内部（Plane 内部判据：dot(n, p) >= D）。
        // 注意：本引擎基为左手的 (R = F × Up, U = R × F)，左右/上下平面法线的叉乘顺序不对称。
        var left = FrustumPlane.Through(eye, Vec3.Cross(forward - right * tanH, up));
        var rightPlane = FrustumPlane.Through(eye, Vec3.Cross(up, forward + right * tanH));
        var bottom = FrustumPlane.Through(eye, Vec3.Cross(right, forward - up * tanV));
        var top = FrustumPlane.Through(eye, Vec3.Cross(forward + up * tanV, right));
        var nearPlane = FrustumPlane.Through(eye + forward * near, forward);
        var farPlane = FrustumPlane.Through(eye + forward * far, -forward);

        return new Frustum(eye, forward, left, rightPlane, bottom, top, nearPlane, farPlane);
    }

    /// <summary>相机在原点朝 +X / yaw=0 / pitch=0 时的默认视锥（无渲染目标纵横比信息时使用）。</summary>
    public static Frustum FromPose(in Vec3 eye, float yaw, float pitch, float verticalFov)
        => FromPose(eye, yaw, pitch, verticalFov, 16f / 9f, 0.1f, 512f);

    /// <summary>
    /// 本地帧视锥：世界眼点经 <paramref name="frame"/> 转本地后构造（原点为 0 时与旧重载逐值一致）。
    /// <para>返回的 6 个平面都在<b>本地帧</b>：查询点/包围盒也必须先经同一 <paramref name="frame"/> 转本地，
    /// 否则「本地眼点 + 世界包围盒」会得到错误剔除。</para>
    /// </summary>
    public static Frustum FromPose(
        in Vec3 worldEye, float yaw, float pitch,
        float verticalFov, float aspect, float near, float far, in WorldFrame frame)
        => FromPose(frame.ToLocal(worldEye), yaw, pitch, verticalFov, aspect, near, far);

    public bool Contains(in Vec3 point)
        => _left.Distance(point) >= 0 && _right.Distance(point) >= 0
        && _bottom.Distance(point) >= 0 && _top.Distance(point) >= 0
        && _near.Distance(point) >= 0 && _far.Distance(point) >= 0;

    /// <summary>AABB 与 6 个平面相交判定（中心 + 半径投影，保守且无假阴性）。</summary>
    public bool Intersects(in Aabb box) => Intersects(box, out _);

    /// <summary>
    /// 同 <see cref="Intersects(in Aabb)"/>，另回传判据实际使用的盒中心——调用方的距离排序必须与判据同源，
    /// 否则同一个盒子会算出两个中心。
    /// </summary>
    public bool Intersects(in Aabb box, out Vec3 center)
    {
        float cx = (box.MinX + box.MaxX) * 0.5f;
        float cy = (box.MinY + box.MaxY) * 0.5f;
        float cz = (box.MinZ + box.MaxZ) * 0.5f;
        // +0.5：整数包围盒覆盖的是体素中心，半边长需含半个体素。
        float ex = (box.MaxX - box.MinX) * 0.5f + 0.5f;
        float ey = (box.MaxY - box.MinY) * 0.5f + 0.5f;
        float ez = (box.MaxZ - box.MinZ) * 0.5f + 0.5f;

        center = new Vec3(cx, cy, cz);
        return _left.Outside(center, ex, ey, ez) is false
            && _right.Outside(center, ex, ey, ez) is false
            && _bottom.Outside(center, ex, ey, ez) is false
            && _top.Outside(center, ex, ey, ez) is false
            && _near.Outside(center, ex, ey, ez) is false
            && _far.Outside(center, ex, ey, ez) is false;
    }

    /// <summary>半空间：内部判据 <c>n·p ≥ D</c>（法线朝内），与 <see cref="Intersects"/> 的 6 个平面同源。</summary>
    public readonly record struct HalfSpace(Vec3 Normal, float D);

    /// <summary>
    /// 导出 6 个半空间（左/右/下/上/近/远），供列级解析求交复用，避免在别处重新实现平面构造。
    /// </summary>
    public void CopyHalfSpaces(System.Span<HalfSpace> destination)
    {
        if (destination.Length < 6)
            throw new System.ArgumentException("需要至少 6 个槽位", nameof(destination));

        destination[0] = new(_left.Normal, _left.D);
        destination[1] = new(_right.Normal, _right.D);
        destination[2] = new(_bottom.Normal, _bottom.D);
        destination[3] = new(_top.Normal, _top.D);
        destination[4] = new(_near.Normal, _near.D);
        destination[5] = new(_far.Normal, _far.D);
    }

    /// <summary>点到视锥中心的距离（供流式排序使用）。</summary>
    public float DistanceTo(in Vec3 point)
    {
        float dx = point.X - _eye.X, dy = point.Y - _eye.Y, dz = point.Z - _eye.Z;
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}
