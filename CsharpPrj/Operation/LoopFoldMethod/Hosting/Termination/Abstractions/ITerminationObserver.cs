using Modules.Threading;

namespace Operation.LoopFoldMethod.Termination;

/// <summary>
/// 终止观测端口（可选）：强制退出事件，供日志、遥测、死信落库。
/// 实现须非阻塞；事件不改变裁决结果（观测面与裁决面分离）。
/// </summary>
public interface ITerminationObserver
{
    /// <summary>强制退出已触发（结构化证据）。</summary>
    void OnTerminated(TerminationRequest request);
}
