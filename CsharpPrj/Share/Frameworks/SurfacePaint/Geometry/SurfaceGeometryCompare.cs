#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using Share.SurfacePaint.Hosting;

namespace Share.SurfacePaint.Geometry;

/// <summary>
/// 「采集几何 vs 控件当前几何」的**唯一比较实现**（逐卡、同键集）。
/// <para>为什么不再用求和指纹：哈希求和既无法满足「两侧各自换算」的单位一致性，也把
/// 「采集集合 ≠ 发布集合」伪装成同一个布尔；逐卡比较只回答「这张卡位移了没有」，并可给出差集样本。</para>
/// <para>键集 = 调用方传入的合成序列（已按声明序过滤）；只比较快照里确有卡面的键，缺面卡不参与
/// （它本来就不会被合成落笔，不是几何错位）。</para>
/// <para>两侧同一口径：采集侧 = <see cref="SurfaceCardFace.Bounds"/>（窗体客户区 DIP），
/// 发布侧 = <c>CardPx / Scale</c>（像素 / 像素每 DIP），宽高下限 1 与采集侧一致。</para>
/// </summary>
public static class SurfaceGeometryCompare
{
    /// <summary>一张卡的几何差集（两侧均为窗体客户区 DIP）。</summary>
    /// <param name="Key">卡键。</param>
    /// <param name="CapturedDip">快照采集时的卡矩形（DIP）。</param>
    /// <param name="LiveDip">发布时刻控件当前矩形折算出的 DIP。</param>
    public readonly record struct CardMismatch(string Key, Rectangle CapturedDip, Rectangle LiveDip);

    /// <summary>一次比较的结论。</summary>
    /// <param name="Compared">实际参与比较的卡数（快照有面且进入合成序列）。</param>
    /// <param name="Mismatched">其中几何不一致的卡数（全量计数，不受 <paramref name="Samples"/> 上限影响）。</param>
    /// <param name="Samples">差集样本（最多 <c>maxSamples</c> 条；供日志给出键与矩形）。</param>
    public readonly record struct Result(int Compared, int Mismatched, IReadOnlyList<CardMismatch> Samples);

    /// <summary>
    /// 逐卡比较「快照采集几何」与「控件当前几何」。
    /// </summary>
    /// <param name="snapshot">本拍快照（提供采集侧 DIP 卡矩形）。</param>
    /// <param name="cards">本拍合成序列（提供发布侧像素矩形与像素/DIP 比）。</param>
    /// <param name="maxSamples">差集样本上限（只影响明细，不影响 <see cref="Result.Mismatched"/>）。</param>
    public static Result Compare(
        SurfaceFrameSnapshot snapshot, IReadOnlyList<SurfaceComposedCard> cards, int maxSamples = 4)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentOutOfRangeException.ThrowIfNegative(maxSamples);

        var compared = 0;
        var mismatched = 0;
        List<CardMismatch>? samples = null;
        for (var i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            if (!snapshot.Cards.TryGetValue(card.Key, out var captured)) continue;

            compared++;
            var live = LiveDipOf(card);
            if (live == captured.Bounds) continue;

            mismatched++;
            if (maxSamples == 0 || (samples is not null && samples.Count >= maxSamples)) continue;
            samples ??= new List<CardMismatch>(maxSamples);
            samples.Add(new CardMismatch(card.Key, captured.Bounds, live));
        }

        return new Result(compared, mismatched, (IReadOnlyList<CardMismatch>?)samples ?? Array.Empty<CardMismatch>());
    }

    /// <summary>
    /// 发布侧卡矩形 → 窗体客户区 DIP（与采集侧同一取整与下限）。
    /// </summary>
    /// <param name="card">合成输入（像素矩形 + 像素/DIP 比）。</param>
    public static Rectangle LiveDipOf(in SurfaceComposedCard card)
    {
        var ratio = card.Scale > 0f && float.IsFinite(card.Scale) ? card.Scale : 1f;
        return new Rectangle(
            (int)Math.Round(card.CardPx.X / ratio),
            (int)Math.Round(card.CardPx.Y / ratio),
            Math.Max(1, (int)Math.Round(card.CardPx.Width / ratio)),
            Math.Max(1, (int)Math.Round(card.CardPx.Height / ratio)));
    }
}
