#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;

namespace Share.SurfacePaint.Geometry;

/// <summary>
/// 指针的**命中相位**（hover/press）判定：按控件矩形判"在不在上面"，与光斑按面矩形判"改不改像素"是两件事。
/// <para>为什么必须唯一：宿主踢帧、合成判据、状态墨着色三处都要回答"当前悬停哪张卡"，
/// 各写一份就会出现"判据说变了、像素没变"的分叉。坐标空间统一为窗体客户区 DIP。</para>
/// </summary>
public static class SurfacePointerHitState
{
    /// <summary>一张卡的命中区域（键 + 窗体客户区 DIP 矩形）。</summary>
    /// <param name="Key">卡键。</param>
    /// <param name="Bounds">命中矩形（控件矩形，不是含 pad 的面矩形）。</param>
    public readonly record struct HitArea(string Key, RectangleF Bounds);

    /// <summary>
    /// 指针所在卡键（null = 不在任何卡上）。
    /// <para>取"最后一张包含该点的卡"：调用方按叠放顺序给数组（底→顶）；同序时后者胜。</para>
    /// </summary>
    /// <param name="areas">命中区域（底→顶）。</param>
    /// <param name="pointer">指针（窗体客户区 DIP）。</param>
    public static string? HoverKeyOf(IReadOnlyList<HitArea> areas, SurfacePointerState pointer)
    {
        if (!pointer.Inside || areas.Count == 0) return null;

        string? key = null;
        for (var i = 0; i < areas.Count; i++)
        {
            var area = areas[i];
            if (pointer.X < area.Bounds.Left || pointer.X >= area.Bounds.Right) continue;
            if (pointer.Y < area.Bounds.Top || pointer.Y >= area.Bounds.Bottom) continue;
            key = area.Key;
        }

        return key;
    }

    /// <summary>采集输入的命中区域（声明序；输入期没有 OrderedKeys，以卡片表顺序为底→顶的近似）。</summary>
    public static HitArea[] AreasOf(IReadOnlyList<SurfaceCardGeometry>? cards)
    {
        if (cards is null || cards.Count == 0) return Array.Empty<HitArea>();
        var areas = new HitArea[cards.Count];
        for (var i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            areas[i] = new HitArea(card.Key, card.BoundsDip);
        }

        return areas;
    }

    /// <summary>已发布几何的命中区域（按 <see cref="Hosting.SurfaceFrameSnapshot.OrderedKeys"/> 底→顶排序）。</summary>
    public static HitArea[] AreasOf(SurfaceFrameSnapshot? snapshot)
    {
        if (snapshot is null || snapshot.Cards.Count == 0) return Array.Empty<HitArea>();

        var order = snapshot.OrderedKeys;
        var areas = new List<HitArea>(snapshot.Cards.Count);
        for (var i = 0; i < order.Count; i++)
        {
            if (!snapshot.Cards.TryGetValue(order[i], out var face)) continue;
            areas.Add(new HitArea(order[i], face.Bounds));
        }

        return areas.ToArray();
    }
}
