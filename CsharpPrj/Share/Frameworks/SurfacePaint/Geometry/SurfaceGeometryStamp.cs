#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using Share.SurfacePaint.Hosting;

namespace Share.SurfacePaint.Geometry;

/// <summary>
/// 一帧卡片几何的**单一指纹**（键 + 矩形；顺序无关）。
/// <para>为什么需要它：快照只有内容代次，几何位移不会让代次失效；切片按像素矩形裁剪，
/// 于是「同代但已位移」的像素永远合法。本指纹把「采集时的几何」与「发布时的几何」变成可比事实。</para>
/// <para>两侧必须由同一像素矩形推出：采集侧取 <see cref="SurfaceCardGeometry.BoundsDip"/>（已按同一
/// <c>px × 96/dpi</c> 换算），发布侧取 <see cref="SurfaceComposedCard.CardPx"/> 按 <c>CardPx ÷ Scale</c> 还原。
/// 输入相同 ⇒ 输出逐位相同；未位移时不产生误差。</para>
/// </summary>
public static class SurfaceGeometryStamp
{
    /// <summary>采集侧指纹（DIP 几何）。</summary>
    public static long OfCards(IReadOnlyList<SurfaceCardGeometry>? cards)
    {
        if (cards is null || cards.Count == 0) return 0;

        long sum = 0;
        for (var i = 0; i < cards.Count; i++)
            sum = unchecked(sum + Cell(cards[i].Key, cards[i].BoundsDip));

        return sum;
    }

    /// <summary>发布侧指纹（像素几何 → 与采集侧同一 DIP 口径）。</summary>
    public static long OfComposed(IReadOnlyList<SurfaceComposedCard>? cards)
    {
        if (cards is null || cards.Count == 0) return 0;

        long sum = 0;
        for (var i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            var scale = card.Scale > 0f ? 96f / card.Scale : 1f;
            var dip = new Rectangle(
                (int)Math.Round(card.CardPx.X * scale),
                (int)Math.Round(card.CardPx.Y * scale),
                (int)Math.Round(card.CardPx.Width * scale),
                (int)Math.Round(card.CardPx.Height * scale));
            sum = unchecked(sum + Cell(card.Key, dip));
        }

        return sum;
    }

    /// <summary>单卡指纹（FNV-1a：键 + 矩形）。</summary>
    private static long Cell(string key, Rectangle rect)
    {
        unchecked
        {
            var h = 14695981039346656037UL;
            for (var i = 0; i < key.Length; i++)
                h = (h ^ key[i]) * 1099511628211UL;

            h = (h ^ (uint)rect.X) * 1099511628211UL;
            h = (h ^ (uint)rect.Y) * 1099511628211UL;
            h = (h ^ (uint)rect.Width) * 1099511628211UL;
            h = (h ^ (uint)rect.Height) * 1099511628211UL;
            return (long)h;
        }
    }
}
