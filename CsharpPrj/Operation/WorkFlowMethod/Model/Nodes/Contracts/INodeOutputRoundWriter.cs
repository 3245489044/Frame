using System.Threading;
using System.Threading.Tasks;

namespace Operation.WorkFlowMethod.Nodes.Contracts
{
    /// <summary>
    /// 节点产出的**轮次写端口**（可选能力）：写端口时同时声明产出轮次（1 起）。
    /// <para>独立于 <see cref="INodeOutputStore"/>：未实现的存储保持旧行为（轮次 = 0 = 未归属），
    /// 禁为兼容而在基础接口上加默认空实现（那会把「未支持」伪装成「已写」）。</para>
    /// </summary>
    public interface INodeOutputRoundWriter
    {
        /// <summary>写入一个端口并记录产出轮次（<paramref name="round"/> ≤ 0 ⇒ 不覆盖既有轮次）。</summary>
        Task WriteOutputAsync(
            string workflowId, string nodeKey, string port, object? value,
            OutputVisibility visibility, int round, CancellationToken ct = default);
    }
}
