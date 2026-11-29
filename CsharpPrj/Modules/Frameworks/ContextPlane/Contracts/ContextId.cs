namespace Modules.Frameworks.ContextPlane;

/// <summary>
/// 上下文化分区键：<c>(Scope, Stage, Class)</c>。
/// <para>不变量：同一 <see cref="ContextId"/> 恰一个 owner（<see cref="ContextPartitioner.Register"/> 唯一入口）。</para>
/// </summary>
public readonly record struct ContextId
{
    public ContextId(ContextScope scope, ContextStage stage, string klass)
    {
        if (string.IsNullOrWhiteSpace(klass)) throw new ArgumentException("context-class-empty", nameof(klass));
        if (!DataClasses.IsKnown(klass)) throw new ArgumentException("context-class-unknown:" + klass, nameof(klass));
        Scope = scope;
        Stage = stage;
        Class = klass;
    }

    public ContextScope Scope { get; }

    public ContextStage Stage { get; }

    public string Class { get; }

    public override string ToString() => $"{Scope}/{Stage}/{Class}";
}

/// <summary>分区登记项（owner = 组件名；结构事实，非执行者叙述）。</summary>
public sealed record ContextPartitionEntry(ContextId Id, string Owner);
