using System;
using System.Collections.Generic;
using SMExecutionStatus = Share.StateManagement.ExecutionStatus;

namespace WorkFlowMethod.Skeletons.NodeProcess.Models
{

    /// <summary>
    /// 节点级执行状态（Pending→Running→Completed/Failed/Skipped）。
    /// 声明面持有：由本层定义，实现层（WorkFlowMethod.Execution.Session）引用，避免 D → I 反向依赖。
    /// </summary>
    public enum NodeStatus
    {
        Pending,
        Running,
        Completed,
        Failed,
        Skipped
    }

    /// <summary>
    /// 节点失败事实：携带节点 Key、异常类型与原始异常，避免「知道失败了但不知道是谁/为什么」。
    /// </summary>
    public class NodeFailure
    {
        public string NodeKey { get; set; }
        public string ErrorType { get; set; }
        public string Message { get; set; }
        public Exception Exception { get; set; }
    }

    /// <summary>
    /// 执行统计。节点状态与失败事实分开表达：
    /// 「未完成」由 <see cref="NodeStatuses"/> 表达（Pending/Running/...），不再被压平成 Failed；
    /// <see cref="LastFailure"/> 携带失败节点的真实原因（旧 <c>LastError</c> 实际填的是节点 Key）。
    /// </summary>
    public class WorkflowExecutionStats
    {
        public string ExecutionId { get; set; }
        public SMExecutionStatus Status { get; set; }
        public string CurrentNode { get; set; }
        public IReadOnlyDictionary<string, NodeStatus> NodeStatuses { get; set; }
        public IReadOnlyList<string> CompletedNodes { get; set; }
        public IReadOnlyList<NodeFailure> Failures { get; set; }
        public NodeFailure LastFailure { get; set; }
        public DateTime StartTime { get; set; }
        public DateTime? EndTime { get; set; }
        public TimeSpan Duration { get; set; }
    }
}
