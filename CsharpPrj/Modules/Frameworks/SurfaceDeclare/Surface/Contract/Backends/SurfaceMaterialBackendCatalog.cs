#nullable enable

using System;
using System.Collections.Generic;

namespace Share.Conversation.Rendering.Surface.Contract.Backends;

/// <summary>
/// 载体后端目录（**唯一构造点**）：按 <c>(carrier, channel)</c> 取后端，宿主不再各自 new。
/// <para>未声明的组合 ⇒ <c>null</c>（显式缺失，不伪造一个"通用后端"）。</para>
/// </summary>
public sealed class SurfaceMaterialBackendCatalog
{
    /// <summary>空目录（未装配）。</summary>
    public static readonly SurfaceMaterialBackendCatalog Empty = new(SurfaceMaterialTable.Empty);

    private readonly Dictionary<string, ISurfaceMaterialBackend> _byKey;

    /// <summary>按材质表构建全部后端（每类恰一个实例）。</summary>
    /// <param name="table">材质表（声明派生的唯一能力格）。</param>
    public SurfaceMaterialBackendCatalog(SurfaceMaterialTable table)
    {
        var effective = table ?? SurfaceMaterialTable.Empty;
        var backends = new ISurfaceMaterialBackend[]
        {
            new WinFormsOwnerDrawBackend(effective),
            new WinFormsPropertyBackend(effective),
            new HtmlCssBackend(effective),
            new EngineFrameBackend(effective),
        };

        _byKey = new Dictionary<string, ISurfaceMaterialBackend>(StringComparer.OrdinalIgnoreCase);
        foreach (var backend in backends) _byKey[KeyOf(backend.Carrier, ChannelOf(backend))] = backend;
        All = backends;
    }

    /// <summary>全部后端（诊断/对拍用）。</summary>
    public IReadOnlyList<ISurfaceMaterialBackend> All { get; }

    /// <summary>按载体 + 通道取后端（未声明 ⇒ null）。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="channel">通道 id（draw / property / css）。</param>
    public ISurfaceMaterialBackend? For(string? carrier, string? channel)
        => _byKey.TryGetValue(KeyOf(carrier ?? string.Empty, channel ?? "draw"), out var backend) ? backend : null;

    private static string KeyOf(string carrier, string channel) => carrier + "|" + channel;

    private static string ChannelOf(ISurfaceMaterialBackend backend) => backend switch
    {
        WinFormsPropertyBackend => "property",
        HtmlCssBackend => "css",
        _ => "draw",
    };
}
