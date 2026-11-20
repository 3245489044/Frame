namespace Share.Frameworks.Operations;

/// <summary>能力要求档：Required = 缺失即拒绝执行；Optional = 缺失只记录。</summary>
public enum CapabilityRequirement
{
    Required = 0,
    Optional = 1,
}

/// <summary>一次提交所需的能力面（调用前声明；缺项不得写「可用」）。</summary>
public sealed record OperationCapability(string Name, CapabilityRequirement Requirement = CapabilityRequirement.Required);
