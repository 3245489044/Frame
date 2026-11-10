#nullable enable

namespace FrameworkAbstractions.Input;

/// <summary>
/// 指针输入的**测试注入面**（命令层 → 皮肤输入源的依赖倒置桥）。
/// <para>为什么需要：<c>BackEndDriven</c>（脚本命令层）不能引用 <c>FrontEndDriven</c>（皮肤输入源实现），
/// 而 UI 用例需要能驱动 hover；没有它，指针光只能靠人手移动鼠标，自动化永远覆盖不到
/// 「输入源 → 16ms 合并 → PublishPointer → Apply → 刷新 → 落笔」整条链。</para>
/// <para><b>约束</b>：实现必须把注入喂进与真实鼠标**同一条** <c>PreFilterMessage</c> 后续路径
/// （Sample → 按键分支 → NotifyChanged），不得在注入后改走另一条渲染/发布分支；
/// 注入期间 <see cref="IsSyntheticInput"/> 为 true，供其它消费方识别并避免把合成输入当成真实交互。</para>
/// </summary>
public interface ISurfacePointerInjector
{
    /// <summary>输入源是否已挂到窗口（未挂载 ⇒ 注入不可用，命令应判红而不是静默跳过）。</summary>
    bool IsAvailable { get; }

    /// <summary>当前是否处于合成输入窗口期（仅注入调用栈内为 true）。</summary>
    bool IsSyntheticInput { get; }

    /// <summary>指针变化通知被真正发出的累计次数（活动期闸门抑制时不增加；供用例判「注入是否走到发布」）。</summary>
    long NotifyCount { get; }

    /// <summary>
    /// 注入一次指针移动（窗口客户区**物理像素**坐标），并等待通知链落定。
    /// </summary>
    /// <param name="clientX">客户区物理像素 X（可为负/越界 ⇒ 自动判为窗口外/离开）。</param>
    /// <param name="clientY">客户区物理像素 Y。</param>
    /// <param name="settleMs">等待「发布 + 合帧」的上界（毫秒）；超时不算注入失败。</param>
    /// <param name="evidence">单行证据（inside/发布是否发生/快照代次/耗时）。</param>
    /// <returns>注入与通知是否完成（未挂载或窗口句柄缺失 ⇒ false）。</returns>
    bool TryMoveTo(int clientX, int clientY, int settleMs, out string evidence);
}
