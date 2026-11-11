#region USINGS
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Modules.Node.Ports;
using Modules.Pipeline;
using Share.StateManagement;
using SkeletonFlow;
using CommandFramework.Parameters.Abstractions;
using CommandFramework.Parameters;
using WorkflowExecution.Pipeline;
using WorkFlowMethod.Diagnostics;
using WorkFlowMethod.Execution.Session;
using GraphFramework.Snapshots;
using WorkFlowMethod.Skeletons.NodeProcess.Models;
#endregion

using SMExecutionStatus = Share.StateManagement.ExecutionStatus;
using WfPipelineContext = WorkflowExecution.Pipeline.PipelineContext;

namespace WorkFlowMethod.Skeletons.NodeProcess.Execution
{
    public class NodeExecutionStage : PipelineStageBase<WfPipelineContext>
    {
        private readonly IExecutionStateStore<SMExecutionStatus> _stateStore;
        private readonly Share.StateManagement.INodeExecutionCoordinator _coordinator;
        private readonly IParameterResolver _parameterResolver;
        private readonly ConcurrentDictionary<string, PortKeySpace<object?>> _portSpaces =
            new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, ExecutionSession> _sessions =
            new(StringComparer.Ordinal);
        private readonly SemaphoreSlim _executionSemaphore;
        private static readonly TimeSpan StateRetentionPeriod = TimeSpan.FromMinutes(5);
        private bool _disposed;

        public NodeExecutionStage(
            IExecutionStateStore<SMExecutionStatus>? stateStore = null,
            Share.StateManagement.INodeExecutionCoordinator? coordinator = null,
            IParameterResolver? parameterResolver = null,
            int maxConcurrency = 10)
            : base("NodeExecution", "节点执行状态管理 - 基于 StateManagement 框架")
        {
            MaxConcurrency = maxConcurrency > 0 ? maxConcurrency : 1;
            _stateStore = stateStore ?? new ExecutionStateStore<SMExecutionStatus>();
            _coordinator = coordinator ?? new NodeExecutionCoordinator(MaxConcurrency, _stateStore);
            _parameterResolver = parameterResolver ?? new CommandFramework.Parameters.ParameterResolver();
            // 并发上限的数值只在这里定义一次，并同时用于协调器与本阶段闸门。
            // 两者不会嵌套：协调器闸门只作用于 ExecuteNodeAsync / ExecuteNodeWithParamsAsync，
            // 而本阶段走的是 ExecuteNodeWithParametersAsync（自带闸门、不经过协调器闸门），
            // 因此有效并发 = MaxConcurrency，而不是 10×10。
            _executionSemaphore = new SemaphoreSlim(MaxConcurrency, MaxConcurrency);
        }

        /// <summary>节点执行并发上限（单一数值来源）。</summary>
        public int MaxConcurrency { get; }

        protected override async Task ExecuteCoreAsync(
            WfPipelineContext context,
            CancellationToken cancellationToken)
        {
            var wfContext = context;
            var session = wfContext.GetSession<ExecutionSession>();
            if (session == null)
            {
                // 执行阶段要求「必须有 session」：缺失属装配错误，必须显式失败而不是静默跳过。
                const string error = "NodeExecutionStage 需要 WorkFlowMethod.Execution.Session.ExecutionSession，当前上下文未提供";
                StageAccounting.Fail(context, StageAccounting.NodeExecutionStageName, error);
                throw new InvalidOperationException(error);
            }

            try
            {
                var executionId = session.SessionId;
                _sessions[executionId] = session;
                if (!StartExecution(executionId))
                {
                    // 已启动/已终止的重复启动不是致命错误，但必须可观测。
                    WorkFlowMethodLog.Warn("NodeExecutionStage",
                        $"执行状态未从 Pending 进入 Running（可能已启动或已终止）：ExecutionId={executionId}, " +
                        $"State={GetExecutionStatus(executionId)}");
                }
                wfContext.SetData("ExecutionStage", this);

                var snapshot = wfContext.GetGraphSnapshot<GraphSnapshot<string, NodeConfig, object>>();
                if (snapshot != null && snapshot.NodeKeys.Count > 0)
                {
                    foreach (var nodeKey in snapshot.NodeKeys)
                    {
                        // 预先登记全部节点状态：会话终态判定（全部终态→Completed）需要完整的节点集合。
                        session.GetOrCreateNodeState(nodeKey);
                        TryRegisterNodeExecution(executionId, nodeKey, out _);
                    }

                    if (string.IsNullOrEmpty(wfContext.CurrentNodeKey))
                    {
                        wfContext.CurrentNodeKey = snapshot.NodeKeys[0];
                    }

                    WorkFlowMethodLog.Info("NodeExecutionStage",
                        $"执行状态管理已初始化: ExecutionId={executionId}, " +
                        $"Nodes={snapshot.NodeKeys.Count}, " +
                        $"EntryNode={wfContext.CurrentNodeKey}");
                }
                else
                {
                    // 空快照是显式失败条件：没有任何节点可执行，不能以「成功」结束。
                    var error = $"GraphSnapshot<string, NodeConfig, object> 为空，没有可执行节点: ExecutionId={executionId}";
                    StageAccounting.Fail(context, StageAccounting.NodeExecutionStageName, error);
                    throw new InvalidOperationException(error);
                }

                StageAccounting.Success(context, StageAccounting.NodeExecutionStageName);
                await Task.CompletedTask;
            }
            catch (Exception ex)
            {
                StageAccounting.Fail(context, StageAccounting.NodeExecutionStageName, ex.Message);
                throw;
            }
        }

        #region 执行状态管理 API

        public bool StartExecution(string executionId)
        {
            var state = _stateStore.GetOrCreate(executionId);
            return state.TryStart();
        }

        public bool PauseExecution(string executionId)
        {
            var state = _stateStore.Get(executionId);
            return state?.TryPause() ?? false;
        }

        public bool ResumeExecution(string executionId)
        {
            var state = _stateStore.Get(executionId);
            return state?.TryResume() ?? false;
        }

        public bool TerminateExecution(string executionId)
        {
            var state = _stateStore.Get(executionId);
            if (state == null) return false;

            if (state.TryTerminate())
            {
                _coordinator.CancelAll(executionId);
                CleanupExecutionResources(executionId);
                ScheduleStateRemoval(executionId);
                return true;
            }
            return false;
        }

        #endregion

        #region 节点执行协调

        public bool TryRegisterNodeExecution(string executionId, string nodeKey, out bool isDuplicate)
        {
            return _coordinator.TryRegisterNode(executionId, nodeKey, out isDuplicate);
        }

        public async Task<bool> ExecuteNodeAsync(
            string executionId,
            string nodeKey,
            Func<Task> executeFunc,
            CancellationToken cancellationToken = default)
        {
            return await _coordinator.ExecuteNodeAsync(executionId, nodeKey, executeFunc, cancellationToken);
        }

        public async Task<Share.StateManagement.NodeExecutionResult> ExecuteNodeWithParametersAsync(
            string executionId,
            string nodeKey,
            Share.StateManagement.INodeExecutor executor,
            IDictionary<string, object> parameters,
            CancellationToken cancellationToken = default)
        {
            if (!_coordinator.TryRegisterNode(executionId, nodeKey, out _))
                return new Share.StateManagement.NodeExecutionResult
                {
                    Success = false,
                    Error = new InvalidOperationException($"节点重复注册（executionId={executionId}, nodeKey={nodeKey}）")
                };

            try
            {
                await _executionSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new Share.StateManagement.NodeExecutionResult { Success = false, Error = new OperationCanceledException("等待信号量时被取消") };
            }

            try
            {
                var state = _stateStore.Get(executionId);
                if (state != null && state.CurrentState == SMExecutionStatus.Terminated)
                    return new Share.StateManagement.NodeExecutionResult
                    {
                        Success = false,
                        Error = new OperationCanceledException($"执行已终止（executionId={executionId}），节点 {nodeKey} 未执行")
                    };

                var mergedParameters = _parameterResolver.MergeParameters(executionId, parameters);
                var result = await executor.ExecuteAsync(nodeKey, mergedParameters, cancellationToken).ConfigureAwait(false);

                if (result.Success)
                {
                    _parameterResolver.StoreNodeResult(executionId, nodeKey, result);
                    _coordinator.MarkNodeCompleted(executionId, nodeKey);
                }
                else
                {
                    _coordinator.MarkNodeFailed(executionId, nodeKey, result.Error ?? new Exception("节点执行失败"));
                }

                return result;
            }
            catch (Exception ex)
            {
                _coordinator.MarkNodeFailed(executionId, nodeKey, ex);
                return new Share.StateManagement.NodeExecutionResult { Success = false, Error = ex };
            }
            finally
            {
                _executionSemaphore.Release();
            }
        }

        public async Task WaitForNodeCompletionAsync(
            string executionId,
            string nodeKey,
            CancellationToken cancellationToken = default)
        {
            await _coordinator.WaitForNodeCompletionAsync(executionId, nodeKey, cancellationToken);
        }

        public void MarkNodeCompleted(string executionId, string nodeKey)
        {
            _coordinator.MarkNodeCompleted(executionId, nodeKey);

            var state = _stateStore.Get(executionId);
            if (state != null && state.IsActive)
            {
                var activeIds = _coordinator.GetActiveExecutionIds();
                if (!activeIds.Contains(executionId))
                {
                    state.TryComplete();
                    ScheduleStateRemoval(executionId);
                }
            }
        }

        public void MarkNodeFailed(string executionId, string nodeKey, Exception error)
        {
            _coordinator.MarkNodeFailed(executionId, nodeKey, error);

            var state = _stateStore.Get(executionId);
            if (state != null && state.IsActive)
            {
                state.TryFault();
                ScheduleStateRemoval(executionId);
            }
        }

        #endregion

        #region 参数管理（委托给 IParameterResolver）

        /// <summary>
        /// 判断某参数键在指定 executionId 分区下是否已存在。
        /// 用于「裸端口先到者胜」语义（E1）：写入裸端口前先探测，避免后续节点覆盖先行节点产出，
        /// 与 ReadView/ResolveInputs 的裸端口合并规则保持一致。
        /// </summary>
        public bool ContainsExecutionParameter(string executionId, string key)
            => _parameterResolver.GetParameters(executionId).ContainsKey(key);

        public void SetExecutionParameter(string executionId, string key, object value)
        {
            _parameterResolver.SetParameter(executionId, key, value);
        }

        public object GetExecutionParameter(string executionId, string key)
        {
            return _parameterResolver.GetParameter(executionId, key);
        }

        public IDictionary<string, object> GetExecutionParameters(string executionId)
        {
            return _parameterResolver.GetParameters(executionId);
        }

        /// <summary>
        /// A5：执行会话持有的端口键空间（每个 workflow 一个实例；读写共用同一规则实现）。
        /// 不再每节点每轮 <c>new PortKeySpace</c>/<c>new KeyBinder</c>。
        /// </summary>
        public PortKeySpace<object?> GetOrCreatePortSpace(string executionId)
            => _portSpaces.GetOrAdd(executionId, static _ => new PortKeySpace<object?>());

        public object GetNodeResult(string executionId, string nodeKey)
        {
            return _parameterResolver.GetNodeResult(executionId, nodeKey);
        }

        #endregion

        #region 状态查询

        public SMExecutionStatus GetExecutionStatus(string executionId)
        {
            var state = _stateStore.Get(executionId);
            return state?.CurrentState ?? SMExecutionStatus.NotStarted;
        }

        public WorkflowExecutionStats? GetExecutionStats(string executionId)
        {
            var state = _stateStore.Get(executionId);
            if (state == null) return null;

            var statuses = new Dictionary<string, NodeStatus>(StringComparer.Ordinal);
            var completedNodes = new List<string>();
            var failures = new List<NodeFailure>();

            // 首选会话真源：区分 Pending/Running/Completed/Failed/Skipped，不再把「未完成」压平成失败。
            if (_sessions.TryGetValue(executionId, out var session))
            {
                foreach (var kv in session.GetAllNodeStates())
                {
                    statuses[kv.Key] = kv.Value.Status;
                    if (kv.Value.Status == NodeStatus.Completed)
                        completedNodes.Add(kv.Key);
                    else if (kv.Value.Status == NodeStatus.Failed)
                    {
                        failures.Add(new NodeFailure
                        {
                            NodeKey = kv.Key,
                            ErrorType = kv.Value.ErrorType ?? nameof(InvalidOperationException),
                            Message = kv.Value.ErrorMessage ?? "未知错误",
                            Exception = kv.Value.LastException
                        });
                    }
                }
            }
            else
            {
                // 无会话时退化为协调器事实：未完成一律记 Pending（不冒充 Failed）。
                foreach (var nodeKey in _parameterResolver.GetAllNodeResults(executionId).Keys)
                {
                    if (_coordinator.IsNodeCompleted(executionId, nodeKey))
                    {
                        statuses[nodeKey] = NodeStatus.Completed;
                        completedNodes.Add(nodeKey);
                    }
                    else
                    {
                        statuses[nodeKey] = NodeStatus.Pending;
                    }
                }
            }

            var startTime = state.StartTime;
            var endTime = state.IsFinished ? DateTime.UtcNow : (DateTime?)null;
            var duration = endTime.HasValue ? endTime.Value - startTime : DateTime.UtcNow - startTime;

            return new WorkflowExecutionStats
            {
                ExecutionId = executionId,
                Status = state.CurrentState,
                CurrentNode = _coordinator.GetCurrentNode(executionId),
                NodeStatuses = new System.Collections.ObjectModel.ReadOnlyDictionary<string, NodeStatus>(statuses),
                CompletedNodes = completedNodes,
                Failures = failures,
                LastFailure = failures.Count > 0 ? failures[^1] : null,
                StartTime = startTime,
                EndTime = endTime,
                Duration = duration
            };
        }

        public string GetCurrentNode(string executionId)
        {
            return _coordinator.GetCurrentNode(executionId);
        }

        public void SetCurrentNode(string executionId, string nodeKey)
        {
            _coordinator.SetCurrentNode(executionId, nodeKey);
        }

        public IEnumerable<string> GetActiveExecutions()
        {
            return _stateStore.GetActiveIds();
        }

        public IEnumerable<string> GetAllExecutions() => _stateStore.GetAllIds();

        public bool IsNodeCompleted(string executionId, string nodeKey)
        {
            return _coordinator.IsNodeCompleted(executionId, nodeKey);
        }

        #endregion

        #region 内部方法

        private void CleanupExecutionResources(string executionId)
        {
            _parameterResolver.Cleanup(executionId);
        }


        private void ScheduleStateRemoval(string executionId)
        {
            Task.Delay(StateRetentionPeriod).ContinueWith(t =>
            {
                try
                {
                    var state = _stateStore.Get(executionId);
                    if (state != null && state.IsFinished)
                    {
                        _stateStore.Remove(executionId);
                        CleanupExecutionResources(executionId);
                    }
                }
                catch (Exception ex)
                {
                    WorkFlowMethodLog.Log("NodeExecutionStage_ScheduleStateRemoval_failed",
                        new { executionId, error = ex.Message });
                }
            }, TaskScheduler.Default);
        }

        #endregion

        #region IDisposable

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            foreach (var id in _stateStore.GetAllIds())
            {
                _coordinator.CancelAll(id);
            }
            _executionSemaphore.Dispose();
        }

        #endregion
    }
}
