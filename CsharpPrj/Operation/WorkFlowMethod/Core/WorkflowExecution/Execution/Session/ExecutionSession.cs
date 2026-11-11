#region USINGS
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using GraphFramework.Models;
using GraphFramework.Snapshots;
using ExecutionFramework.Abstractions;
using TConfig;
using ExecutionFramework.Session;
using ShareExecutionSession = ExecutionFramework.Session.ExecutionSession;
using WorkFlowMethod.Skeletons.NodeProcess.Models;
#endregion

namespace WorkFlowMethod.Execution.Session
{
    public class ExecutionSession : IExecutionSession, IDisposable
    {
        private readonly ConcurrentDictionary<string, NodeExecutionState> _nodeStates = new();
        private bool _disposed;
        private readonly ShareExecutionSession _shareSession;

        public string SessionId { get; }

        public GraphSnapshot<string, NodeConfig, object> Snapshot { get; }

        /// <summary>
        /// B3：会话绑定的接线代际。改图/热重载产生新一代；旧代投递按
        /// <c>WIRE_STALE_GENERATION</c> 拒绝（Junction.strictGeneration）。
        /// </summary>
        public string WiringGeneration { get; set; } = Modules.Wiring.Compile.WiringFreezer.LiveGeneration;

        public DateTime CreatedAt { get; }

        public DataContext Data { get; }

        public ConcurrentDictionary<string, object> Properties { get; }

        public ShareExecutionSession ShareSession => _shareSession;

        public ExecutionSession(string sessionId, GraphSnapshot<string, NodeConfig, object> snapshot)
        {
            SessionId = sessionId ?? throw new ArgumentNullException(nameof(sessionId));
            Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
            CreatedAt = DateTime.UtcNow;
            Data = new DataContext(sessionId);
            Properties = new ConcurrentDictionary<string, object>();

            _shareSession = new ShareExecutionSession(sessionId);
        }

        public NodeExecutionState GetOrCreateNodeState(string nodeKey)
        {
            return _nodeStates.GetOrAdd(nodeKey, key => new NodeExecutionState(key));
        }

        public NodeExecutionState GetNodeState(string nodeKey)
        {
            _nodeStates.TryGetValue(nodeKey, out var state);
            return state;
        }

        public void SetNodeState(NodeExecutionState state)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            _nodeStates[state.NodeKey] = state;
        }

        /// <summary>
        /// 节点完成。会话状态由节点状态变化驱动（不再依赖外部记得调用 MarkRunning/MarkCompleted）：
        /// 首个节点推进时进入 Running；全部节点进入终态时进入 Completed。
        /// </summary>
        public void MarkNodeCompleted(string nodeKey)
        {
            var state = GetOrCreateNodeState(nodeKey);
            EnsureSessionRunning();

            if (state.Status != NodeStatus.Running && !state.TryStart())
            {
                // 超过失败重试上限：显式失败，不再静默吞掉完成事件。
                MarkNodeFailed(nodeKey, $"节点超过最大失败重试次数（{state.MaxAttempts}）");
                return;
            }

            state.Complete();
            CompleteSessionIfAllTerminal();
        }

        /// <summary>节点失败。会话立即进入 Failed（失败是粘性的，后续完成不能覆盖）。</summary>
        public void MarkNodeFailed(string nodeKey, string errorMessage, Exception? exception = null)
        {
            var state = GetOrCreateNodeState(nodeKey);
            EnsureSessionRunning();

            if (state.Status == NodeStatus.Pending)
                state.TryStart();

            state.Fail(errorMessage, exception);
            FailSession(errorMessage, exception);
        }

        public void MarkNodeSkipped(string nodeKey, string reason = null)
        {
            var state = GetOrCreateNodeState(nodeKey);
            EnsureSessionRunning();
            state.Skip(reason);
            CompleteSessionIfAllTerminal();
        }

        /// <summary>把会话从 Pending 推进到 Running（幂等；已进入终态则保持不变）。</summary>
        public void EnsureSessionRunning()
        {
            if (_shareSession.Status == ExecutionStatus.Pending)
                _shareSession.MarkRunning();
        }

        private void FailSession(string errorMessage, Exception? exception)
        {
            if (_shareSession.Status == ExecutionStatus.Running)
                _shareSession.MarkFailed(errorMessage, exception);
        }

        private void CompleteSessionIfAllTerminal()
        {
            if (TotalNodeCount == 0) return;
            if (_nodeStates.Values.Any(s => s.Status is NodeStatus.Pending or NodeStatus.Running)) return;

            if (_shareSession.Status == ExecutionStatus.Running)
                _shareSession.MarkCompleted();
        }

        /// <summary>按当前节点状态重算会话状态（热重载/恢复后调用）。</summary>
        public void ReconcileStatus()
        {
            EnsureSessionRunning();
            CompleteSessionIfAllTerminal();
        }

        public IReadOnlyDictionary<string, NodeExecutionState> GetAllNodeStates()
        {
            return new System.Collections.ObjectModel.ReadOnlyDictionary<string, NodeExecutionState>(
                new Dictionary<string, NodeExecutionState>(_nodeStates));
        }

        public int CompletedCount => _nodeStates.Values.Count(s => s.Status == NodeStatus.Completed);

        public int FailedCount => _nodeStates.Values.Count(s => s.Status == NodeStatus.Failed);

        public int TotalNodeCount => _nodeStates.Count;


        string IExecutionSession.WorkflowId => SessionId;

        DateTime IExecutionSession.StartTime => _shareSession.StartTime;

        DateTime? IExecutionSession.EndTime => _shareSession.EndTime;

        ExecutionStatus IExecutionSession.Status
            => ((IExecutionSession)_shareSession).Status;

        IDictionary<string, object> IExecutionSession.Metadata
            => Properties as IDictionary<string, object>
               ?? new ConcurrentDictionary<string, object>();

        void IExecutionSession.MarkRunning() => _shareSession.MarkRunning();

        void IExecutionSession.MarkCompleted() => _shareSession.MarkCompleted();

        void IExecutionSession.MarkFailed(string? errorMessage, Exception? exception)
            => _shareSession.MarkFailed(errorMessage, exception);

        void IExecutionSession.MarkCancelled() => _shareSession.MarkCancelled();

        void IExecutionSession.MarkPaused() => _shareSession.MarkPaused();

        void IExecutionSession.MarkResumed() => _shareSession.MarkResumed();

        string? IExecutionSession.GetErrorMessage() => _shareSession.GetErrorMessage();

        Exception? IExecutionSession.GetException() => _shareSession.GetException();

        TimeSpan IExecutionSession.GetExecutionTime() => _shareSession.GetExecutionTime();

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try { _nodeStates.Clear(); } catch { }
            try { Data.Clear(); } catch { }
            try { Properties.Clear(); } catch { }
        }

        public override string ToString()
        {
            return $"ExecutionSession [Id={SessionId}, Status={_shareSession.Status}, Nodes={TotalNodeCount}]";
        }
    }
}
