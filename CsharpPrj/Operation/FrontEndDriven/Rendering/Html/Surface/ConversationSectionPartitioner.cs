#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Share.Conversation;
using Share.Conversation.Presentation;
using Share.Conversation.Rendering;

namespace FrontEndDriven.HtmlViewerBridge.Surface;

/// <summary>段种类（段键的唯一来源；新增面 = 加一种 + 一处投影）。</summary>
internal enum ConversationSectionKind
{
    Degraded,
    Empty,
    Head,
    Operation,
    Round,
}

/// <summary>一个渲染段（段键 + 段内项 + 轮次信息）。</summary>
internal sealed record ConversationSection(
    string Key,
    ConversationSectionKind Kind,
    IReadOnlyList<ConversationRenderItem> Items,
    string? Reason = null,
    int Round = 0,
    bool LatestRound = false);

/// <summary>
/// 段划分（**唯一实现**）：面序 + 通道分流 + 头提示前置 + 轮分组 + 降级/空态。
/// <para>段键规则冻结在此：<c>degraded:&lt;reason&gt; / empty / head / op /&lt;SegmentKey 或 r{round}&gt;</c>。</para>
/// <para>旧字符串投影器与新表面管线共用本划分，保证切换时段键逐字相等。</para>
/// </summary>
internal static class ConversationSectionPartitioner
{
    /// <summary>按声明面序划分段（顺序 = 最终片段顺序）。</summary>
    public static IReadOnlyList<ConversationSection> Partition(
        IReadOnlyList<ConversationRenderItem> items,
        ConversationProjectionContext projection,
        IReadOnlyList<string> degradations,
        HtmlStreamRendererOptions options,
        PresentationRegions regions)
    {
        var sections = new List<ConversationSection>(8);
        foreach (var reason in degradations)
        {
            sections.Add(new ConversationSection(
                "degraded:" + reason, ConversationSectionKind.Degraded, Array.Empty<ConversationRenderItem>(), reason));
        }

        if (items is null || items.Count == 0)
        {
            sections.Add(new ConversationSection("empty", ConversationSectionKind.Empty, Array.Empty<ConversationRenderItem>()));
            return sections;
        }

        IReadOnlyList<ConversationRenderItem> dialogue = items;
        IReadOnlyList<ConversationRenderItem> operations = Array.Empty<ConversationRenderItem>();
        if (options.SplitOperationChannel)
        {
            var operationSplit = items.Where(projection.IsOperation).ToList();
            if (operationSplit.Count > 0)
            {
                operations = operationSplit;
                dialogue = items.Where(item => !projection.IsOperation(item)).ToList();
            }
        }

        var order = options.SurfaceOrder ?? RenderSurfaceCatalog.OrderOf(regions);
        // 头提示层是否要抽出：显式面序（宿主 SurfaceOrder 或声明 surfaces）已声明 HeadPrompt 时，
        // 不得再被 HeadBandOrdering 单独否决为静默空集（E-03）。
        var headOrdered = options.HeadBandOrdering
            || (order.Contains(RenderSurface.HeadPrompt)
                && (options.SurfaceOrder is not null || regions.Surfaces.Count > 0));

        IReadOnlyList<ConversationRenderItem> head = Array.Empty<ConversationRenderItem>();
        if (headOrdered)
        {
            head = dialogue.Where(projection.IsPrompt).ToList();
            if (head.Count > 0)
            {
                dialogue = dialogue.Where(item => !projection.IsPrompt(item)).ToList();
            }
        }

        // 段键优先 SegmentKey（轮单元稳定键）；缺省回退 r{Round}（旧行为不变）。
        var rounds = dialogue
            .GroupBy(item => string.IsNullOrWhiteSpace(item.SegmentKey) ? "r" + item.Round : item.SegmentKey!)
            .Select(group => new
            {
                Key = group.Key,
                Round = group.Min(item => item.Round),
                Items = group.ToList(),
            })
            .OrderBy(group => group.Round)
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .ToList();
        var latestRound = rounds.Count > 0 ? rounds[^1].Round : 0;

        foreach (var renderSurface in order)
        {
            switch (renderSurface)
            {
                case RenderSurface.HeadPrompt:
                    if (head.Count > 0)
                    {
                        sections.Add(new ConversationSection("head", ConversationSectionKind.Head, head));
                    }

                    break;

                case RenderSurface.Operation:
                    if (operations.Count > 0)
                    {
                        sections.Add(new ConversationSection("op", ConversationSectionKind.Operation, operations));
                    }

                    break;

                case RenderSurface.Dialogue:
                    foreach (var round in rounds)
                    {
                        // 段键 = 分组键本身（SegmentKey 稳定键；无 SegmentKey 时回退为 r{Round}），
                        // 不再丢弃它改写成 r{Round}：否则同轮号不同分组会产出重复段键（E-10）。
                        sections.Add(new ConversationSection(
                            round.Key,
                            ConversationSectionKind.Round,
                            round.Items,
                            Round: round.Round,
                            LatestRound: round.Round == latestRound));
                    }

                    break;
            }
        }

        return sections;
    }
}
