using System.Threading;
using System.Threading.Tasks;

namespace Operation.WorkFlowMethod.Nodes.Contracts
{
    /// <summary>节点上下文读取失败码（区分缺失、作用域不匹配与空载荷，避免统一当成“缺失”）。</summary>
    public static class NodeContextFailureCodes
    {
        public const string NodeNotFound = "node-not-found";
        public const string WorkflowMismatch = "workflow-mismatch";
        public const string NodeEmpty = "node-empty";
    }

    /// <summary>
    /// 节点上下文读取结果：标准输出端口优先；无端口信封但节点存在的原始载荷可受控回退为单一 payload 端口，
    /// 同时保留来源/归属信息供消费方标注与诊断。
    /// </summary>
    public sealed class NodeContextReadResult
    {
        public NodeOutput? Output { get; init; }

        public string? FailureCode { get; init; }

        public string? Detail { get; init; }

        public bool IsRawFallback { get; init; }

        public string? OwnerWorkflowId { get; init; }

        public bool Found => Output is not null;

        public static NodeContextReadResult FromOutput(NodeOutput output, bool rawFallback = false, string? ownerWorkflowId = null)
            => new()
            {
                Output = output,
                IsRawFallback = rawFallback,
                OwnerWorkflowId = ownerWorkflowId,
            };

        public static NodeContextReadResult Failed(string code, string detail, string? ownerWorkflowId = null)
            => new()
            {
                FailureCode = code,
                Detail = detail,
                OwnerWorkflowId = ownerWorkflowId,
            };
    }

    /// <summary>
    /// 任务上下文消费桥的节点读取端口：读一个节点供任务引用注入。
    /// <para>与 <see cref="INodeOutputStore.TryGetNodeOutputAsync"/> 的区别：后者保持“仅标准 Outputs.Ports”语义不变，
    /// 本端口面向上下文装配，允许对存在的原始节点载荷做显式回退并报告失败原因。</para>
    /// </summary>
    public interface INodeContextReader
    {
        Task<NodeContextReadResult> TryGetNodeContextAsync(string workflowId, string nodeKey, CancellationToken ct = default);
    }
}
