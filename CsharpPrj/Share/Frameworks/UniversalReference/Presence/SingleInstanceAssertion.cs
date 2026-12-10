using System;

namespace UniversalWorkflowFramework.Presence;

/// <summary>单实例事实登记：同一事实的写/读/探针归属（判据载体 = 身份而非叙述）。</summary>
/// <param name="Fact">事实名（例如 task:ur_tasks）。</param>
/// <param name="WriteOwner">写归属。</param>
/// <param name="ReadOwner">读归属。</param>
/// <param name="ProbeOwner">探针归属。</param>
public sealed record SingleInstanceFact(string Fact, string WriteOwner, string ReadOwner, string ProbeOwner);

/// <summary>
/// 装配期单实例断言：同一事实的诸角色必须指向同一对象实例（<see cref="object.ReferenceEquals"/>）。
/// <para>失败在装配期显式抛出，不允许运行期以「目标不存在」表现（原因出口必须可归因）。</para>
/// </summary>
public static class SingleInstanceAssertion
{
    /// <summary>违规码（受控词）。</summary>
    public const string ViolationCode = "assembly.single-instance.violation";

    /// <summary>断言所有角色指向同一实例。</summary>
    /// <param name="fact">事实登记。</param>
    /// <param name="instances">(角色, 实例) 列表，至少两项。</param>
    public static void Verify(SingleInstanceFact fact, params (string Role, object Instance)[] instances)
    {
        ArgumentNullException.ThrowIfNull(fact);
        ArgumentNullException.ThrowIfNull(instances);
        if (instances.Length < 2)
        {
            throw new ArgumentException("单实例断言至少需要两个实例", nameof(instances));
        }

        var anchor = instances[0];
        ArgumentNullException.ThrowIfNull(anchor.Instance);
        for (var index = 1; index < instances.Length; index++)
        {
            if (ReferenceEquals(instances[index].Instance, anchor.Instance)) continue;
            throw new InvalidOperationException(
                $"{ViolationCode}: fact={fact.Fact} write={fact.WriteOwner} read={fact.ReadOwner} probe={fact.ProbeOwner} " +
                $"role={instances[index].Role} instance differs (hash {instances[index].Instance.GetHashCode()} != {anchor.Instance.GetHashCode()})");
        }
    }
}
