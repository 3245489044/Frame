#nullable enable

using System.Collections.Generic;
using Share.Conversation.Rendering.Surface;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 皮肤/表面子系统对「控件描述符」的唯一读取契约。
/// <para>由载体实现；框架侧只依赖本接口，使「载体 → 框架契约」方向单向成立。
/// 新增需要读取的描述符字段时，先扩本接口，而不是反向引用载体的具体 DTO。</para>
/// </summary>
public interface ISurfaceDescriptor
{
    string Id { get; }

    string Name { get; }

    string Type { get; }

    string? BackColor { get; }

    IReadOnlyDictionary<string, ResolvedMaterial>? SkinRefs { get; }

    IReadOnlyList<SurfaceIssue>? Issues { get; }
}
