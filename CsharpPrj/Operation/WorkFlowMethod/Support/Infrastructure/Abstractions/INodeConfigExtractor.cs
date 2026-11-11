namespace WorkFlowMethod.Infrastructure.Abstractions
{
    /// <summary>
    /// 从工作流对象提取其节点 id 集合。
    /// 原寄居在外部程序集拥有的命名空间 <c>WorkflowExecution.Abstractions</c>，且被 Support 反向引用；
    /// 现归位到本模块 Infrastructure 域（与唯一使用者 <c>GenericWorkflowStorageManager</c> 同命名空间）。
    /// </summary>
    public interface INodeConfigExtractor<TWorkflow>
    {
        IEnumerable<string> GetNodeIds(TWorkflow workflow);
    }
}
