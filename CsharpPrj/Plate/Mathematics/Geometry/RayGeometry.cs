using System;
using TConfig.GameMath;

namespace MathematicalAlgorithms.Geometry;

/// <summary>
/// 射线基础运算（与渲染/业务无关）：归一化、射线-球求交、射线最近点投影。
/// <para>约定：<paramref name="direction"/> 可为非单位向量，内部会归一化；
/// 屏幕拾取与拖拽平面投影共用同一实现，避免两处各写一套近似。</para>
/// </summary>
public static class RayGeometry
{
    /// <summary>归一化射线；零向量返回 false。</summary>
    public static bool TryNormalize(in Vec3 origin, in Vec3 direction, out Vec3 rayOrigin, out Vec3 rayDirection)
    {
        rayOrigin = origin;
        rayDirection = direction;
        float lengthSquared = Vec3.Dot(direction, direction);
        if (lengthSquared < 1e-12f) return false;

        rayDirection = direction / MathF.Sqrt(lengthSquared);
        return true;
    }

    /// <summary>射线-球求交；返回进入点距离（射线起点在球内时返回 0）。</summary>
    public static bool TryRaySphere(
        in Vec3 origin, in Vec3 direction, in Vec3 center, float radius, out float distance)
    {
        distance = 0f;
        if (!TryNormalize(origin, direction, out var rayOrigin, out var rayDirection)) return false;

        radius = MathF.Max(0f, radius);
        var toCenter = center - rayOrigin;
        float projection = Vec3.Dot(toCenter, rayDirection);
        if (projection < 0f) return false;

        float perpendicularSquared = Vec3.Dot(toCenter, toCenter) - projection * projection;
        if (perpendicularSquared > radius * radius) return false;

        distance = projection - MathF.Sqrt(MathF.Max(0f, radius * radius - perpendicularSquared));
        return true;
    }

    /// <summary>
    /// 射线上离锚点最近的点（等价于"光标射线投到过锚点、正对射线的平面"）。
    /// <para>拖拽幽灵线用它把端点钉在光标像素上，而不是固定距离外推。</para>
    /// </summary>
    public static bool TryClosestPointToRay(
        in Vec3 origin, in Vec3 direction, in Vec3 anchor, float minDepth, out Vec3 point)
    {
        point = default;
        if (!TryNormalize(origin, direction, out var rayOrigin, out var rayDirection)) return false;

        float depth = Vec3.Dot(anchor - rayOrigin, rayDirection);
        if (depth < minDepth) depth = minDepth;
        point = rayOrigin + rayDirection * depth;
        return true;
    }
}
