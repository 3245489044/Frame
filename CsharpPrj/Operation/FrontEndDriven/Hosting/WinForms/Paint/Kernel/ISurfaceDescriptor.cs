#nullable enable

using System.Collections.Generic;
using Share.Conversation.Rendering.Surface;

namespace FrontEndDriven.WinForms.Paint.Kernel
{
    /// <summary>
    /// 皮肤/表面子系统对「控件描述符」的唯一读取契约。
    /// <para>由 <c>Hosting/WinForms/Applier</c> 的 <c>ControlDescriptor</c> 实现；Paint 只依赖本接口，
    /// 从而消除 <c>Applier ⇄ Paint</c> 的类型级双向依赖（Applier → Paint 单向：Applier 用 SkinDecorator/
    /// SurfaceStyleBridge，并实现本接口）。新增 Paint 需要读取的描述符字段时，先扩本接口而不是反向引用 Applier。</para>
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
}
