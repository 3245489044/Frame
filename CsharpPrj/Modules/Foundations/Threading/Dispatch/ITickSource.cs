namespace Modules.Threading
{
    /// <summary>
    /// 拍子来源端口：只负责“什么时候该推进一拍”，不负责“一拍里做什么”，也不判断生命周期。
    /// <para>实现方（WinForms 定时器 / Idle 补位 / 手动推进）只投递一拍；
    /// 是否真正推进由订阅端（帧循环/宿主）裁决，拍内内容由帧步进链唯一所有。</para>
    /// <para>本接口刻意只暴露事件：拍源不拥有“推进”的决策权，避免出现第二个推进所有者。</para>
    /// </summary>
    public interface ITickSource
    {
        /// <summary>一拍到达。参数是订阅端可用的 dt 秒；拍源不解释其来源（钳制/仿真口径由订阅端唯一决定）。</summary>
        event Action<float>? Tick;
    }
}
