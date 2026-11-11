#nullable enable

using System;
using System.Windows.Forms;

namespace FrontEndDriven.Abstractions
{
    /// <summary>
    /// SplitContainer 专属适配端口（明确依赖 WinForms 语义，不是 UI 无关契约）。
    /// 从 <see cref="IControlAdapter"/> 拆出：拆分距离 / 面板解析 / 方向 / 拖拽订阅只对
    /// <c>System.Windows.Forms.SplitContainer</c> 有意义（<see cref="Orientation"/>、<c>SplitterPanel</c>），
    /// 保留在「UI 无关」端口内会使其无法被非 WinForms 后端实现。
    /// </summary>
    public interface ISplitterAdapter : IControlAdapter
    {
        int GetSplitterDistance(object splitContainer);

        void SetSplitterDistance(object splitContainer, int distance);

        Orientation GetOrientation(object splitContainer);

        object? GetSplitterPanel(object splitContainer, string panelSide);

        Action SubscribeSplitterMoved(object splitContainer, EventHandler handler);
    }
}
