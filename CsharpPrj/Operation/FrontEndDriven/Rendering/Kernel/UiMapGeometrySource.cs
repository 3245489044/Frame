#nullable enable

using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace FrontEndDriven.Kernel;

/// <summary>
/// 目标几何来源（Map 实现）：由**投影阶段**按控件引用填充目标矩形，Kernel 不自算布局。
/// <para>键 = <see cref="Control"/> 引用（<see cref="ReferenceEqualityComparer"/>），与 <see cref="UiNode.Source"/> 同一对象；
/// 不用名称键 ⇒ 重名控件不会错位。</para>
/// <para>接线点唯一 = LayoutProjector 投影完成处（M3 只需一次 <c>SetTargets</c>）；不新增反向映射。</para>
/// </summary>
internal sealed class MapGeometrySource : IUiGeometrySource
{
    private static readonly IReadOnlyDictionary<Control, UiRect> Empty =
        new Dictionary<Control, UiRect>(ReferenceEqualityComparer.Instance);

    private IReadOnlyDictionary<Control, UiRect> _targets = Empty;

    internal int Count => _targets.Count;

    internal void SetTargets(IReadOnlyDictionary<Control, UiRect> targets)
        => _targets = targets ?? Empty;

    internal void Clear() => _targets = Empty;

    public bool TryGetTarget(UiNode node, out UiRect bounds)
    {
        if (node.Source is Control control && _targets.TryGetValue(control, out bounds))
            return true;

        bounds = default;
        return false;
    }
}

