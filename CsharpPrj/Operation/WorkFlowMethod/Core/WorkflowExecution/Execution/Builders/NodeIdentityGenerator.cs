#region USINGS
using System;
using WorkFlowMethod.Skeletons.NodeProcess.Models;
using WorkFlowMethod.Skeletons.NodeProcess.KeyMapping;
using WorkFlowMethod.Orchestration.IdManagement;
#endregion

namespace WorkFlowMethod.Orchestration.Content
{
    public interface INodeIdentityGenerator
    {
        string GenerateNodeId(NodeConfig node);
        string GenerateNodeCallkey(NodeConfig node);
    }

    public class DefaultNodeIdentityGenerator : INodeIdentityGenerator
    {
        public string GenerateNodeId(NodeConfig node) => IdServices.Generator.GenerateId();
        public string GenerateNodeCallkey(NodeConfig node)
        {
            // 与解析侧共用同一格式定义：已有 Callkey 原样返回，否则按规范格式生成（可被解析）。
            var existing = node?.basicConfig?.Callkey;
            if (!string.IsNullOrWhiteSpace(existing)) return existing;

            return NodeCallkeyFormat.Build(
                node?.Symbol ?? IdServices.Generator.GenerateId(),
                chainIndex: 0,
                nodeIndex: 0);
        }
    }
}
