#region USINGS
using System;
using System.Collections.Generic;
using Share.StateManagement;
using WorkFlowMethod.Skeletons.NodeProcess.Models;
#endregion

namespace WorkFlowMethod.Execution.Session
{
    /// <summary>一次失败尝试（保留历史，避免「成功覆盖失败」后无法追溯）。</summary>
    public sealed class NodeAttemptFailure
    {
        public NodeAttemptFailure(int attempt, string? message, string? errorType, Exception? exception)
        {
            Attempt = attempt;
            Message = message;
            ErrorType = errorType;
            Exception = exception;
            TimestampUtc = DateTime.UtcNow;
        }

        public int Attempt { get; }
        public string? Message { get; }
        public string? ErrorType { get; }
        public Exception? Exception { get; }
        public DateTime TimestampUtc { get; }
    }

    /// <summary>
    /// 节点级执行状态（Pending→Running→Completed/Failed/Skipped）。
    /// 状态追踪逻辑泛化为 <see cref="TaskExecutionState{TKey,TStatus}"/>（Share.StateManagement，TH-12 单一实现），
    /// 本类型注入节点状态枚举 <see cref="NodeStatus"/> 并保留既有 API（Status/NodeKey/ErrorMessage/StartedAt/CompletedAt/ExecutionCount）。
    /// 失败尝试被保留在 <see cref="Failures"/>，重跑成功不会抹掉此前的失败事实；
    /// <see cref="MaxAttempts"/> 限制「Failed→Running」的无限重来。
    /// </summary>
    public class NodeExecutionState : TaskExecutionState<string, NodeStatus>
    {
        private readonly List<NodeAttemptFailure> _failures = new();
        private readonly object _sync = new();

        /// <summary>节点标识（兼容既有读取；底层即 <see cref="TaskExecutionState{TKey,TStatus}.Key"/>）。</summary>
        public string NodeKey => Key;

        /// <summary>
        /// 允许的最大失败重试次数（Failed→Running）。默认 100，用于兜底无界重试，不限制正常循环里节点被多次执行。
        /// </summary>
        public int MaxAttempts { get; }

        /// <summary>最近一次失败的异常类型全名。</summary>
        public string? ErrorType { get; private set; }

        /// <summary>最近一次失败的原始异常。</summary>
        public Exception? LastException { get; private set; }

        /// <summary>全部失败尝试（按发生顺序）。</summary>
        public IReadOnlyList<NodeAttemptFailure> Failures
        {
            get { lock (_sync) { return _failures.ToArray(); } }
        }

        public int FailureCount
        {
            get { lock (_sync) { return _failures.Count; } }
        }

        public NodeExecutionState(string nodeKey, int maxAttempts = 100)
            : base(nodeKey)
        {
            MaxAttempts = maxAttempts > 0 ? maxAttempts : 1;
        }

        /// <summary>开始执行：仅 Pending → Running，或未超过失败上限的 Failed → Running。</summary>
        public bool TryStart()
            => TryTransitionTo(NodeStatus.Running,
                s => s == NodeStatus.Pending || (s == NodeStatus.Failed && FailureCount < MaxAttempts),
                markStarted: true);

        /// <summary>开始执行（兼容既有调用；失败时不转移，可用 <see cref="TryStart"/> 判成败）。</summary>
        public void Start() => TryStart();

        /// <summary>标记完成：仅 Running → Completed。</summary>
        public void Complete()
            => TryTransitionTo(NodeStatus.Completed,
                s => s == NodeStatus.Running,
                markCompleted: true);

        /// <summary>标记失败：仅 Running → Failed。失败尝试被保留。</summary>
        public void Fail(string errorMessage, Exception? exception = null)
        {
            var message = errorMessage ?? "未知错误";
            var errorType = exception?.GetType().FullName;

            lock (_sync)
            {
                // 在锁内记录失败事实，Attempt 序号 = 当前执行计数（含本次）。
                _failures.Add(new NodeAttemptFailure(ExecutionCount + 1, message, errorType, exception));
                ErrorType = errorType;
                LastException = exception;
            }

            TryTransitionTo(NodeStatus.Failed,
                s => s == NodeStatus.Running,
                markCompleted: true,
                error: message);
        }

        /// <summary>跳过：仅 Pending → Skipped。</summary>
        public void Skip(string? reason = null)
            => TryTransitionTo(NodeStatus.Skipped,
                s => s == NodeStatus.Pending,
                markCompleted: true,
                error: reason);

        /// <summary>
        /// 构造期还原状态（热重载用）：直接落目标状态，不经过转移函数，因此 Completed/Failed 不会被复位成 Pending。
        /// </summary>
        public static NodeExecutionState Restore(
            string nodeKey,
            NodeStatus status,
            string? errorMessage = null,
            int executionCount = 0,
            IEnumerable<NodeAttemptFailure>? failures = null,
            int maxAttempts = 100)
        {
            var state = new NodeExecutionState(nodeKey, maxAttempts)
            {
                Status = status,
                ErrorMessage = errorMessage,
                ExecutionCount = executionCount
            };

            if (failures != null)
            {
                lock (state._sync)
                {
                    state._failures.AddRange(failures);
                    if (state._failures.Count > 0)
                    {
                        var last = state._failures[^1];
                        state.ErrorType = last.ErrorType;
                        state.LastException = last.Exception;
                    }
                }
            }

            return state;
        }

        public override string ToString()
        {
            return $"NodeState [Key={Key}, Status={Status}, Count={ExecutionCount}, Failures={FailureCount}]";
        }
    }
}
