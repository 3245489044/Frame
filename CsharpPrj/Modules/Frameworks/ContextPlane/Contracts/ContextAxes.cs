namespace Modules.Frameworks.ContextPlane;

/// <summary>上下文阶段轴（封闭枚举：输入事实 / 进行中工作集 / 本轮结果 / 审计留痕）。</summary>
public enum ContextStage
{
    Input,
    Working,
    Result,
    Audit,
}

/// <summary>粒度轴（与既有 Session/Task 作用域对齐，并补齐 Round/Global）。</summary>
public enum ContextScope
{
    Node,
    Round,
    Task,
    History,
    Global,
}

/// <summary>存活期轴（决定清理与压缩策略；Turn/Round 边界必须清理或归档）。</summary>
public enum ContextLifetime
{
    Turn,
    Round,
    Task,
    Session,
    Permanent,
}

/// <summary>可信度轴（Synthetic 必须带来源；External 默认不可进提示词）。</summary>
public enum ContextTrust
{
    Canonical,
    Derived,
    Synthetic,
    External,
}

/// <summary>可写性轴（AppendOnly 只增；DerivedCache 可重算；Mutable 需单写者）。</summary>
public enum ContextMutability
{
    AppendOnly,
    DerivedCache,
    Mutable,
}

/// <summary>载体轴（同一分区可有多个载体，但 Prompt 载体受准入闸限制）。</summary>
public enum ContextCarrier
{
    Prompt,
    Db,
    Artifact,
    Ref,
}

/// <summary>数据分类词表（封闭；未声明字段一律 <see cref="ToolRaw"/>）。</summary>
public static class DataClasses
{
    public const string ToolRaw = "ToolRaw";
    public const string Working = "Working";
    public const string Decision = "Decision";
    public const string Canonical = "Canonical";
    public const string Audit = "Audit";

    /// <summary>唯一词表（顺序 = 声明序；禁各处另写一份）。</summary>
    public static readonly string[] All = { ToolRaw, Working, Decision, Canonical, Audit };

    public static bool IsKnown(string value)
        => Array.IndexOf(All, value) >= 0;
}

/// <summary>六轴组合（每个分区登记一条；轴值封闭，禁止自由文本）。</summary>
public sealed record ContextAxisSet(
    ContextStage Stage,
    ContextScope Scope,
    ContextLifetime Lifetime,
    ContextTrust Trust,
    ContextMutability Mutability,
    ContextCarrier Carrier)
{
    /// <summary>轴校验：值必须落在封闭枚举内（编译期已保证，运行期防跨程序集传值）。</summary>
    public void Validate()
    {
        if (!Enum.IsDefined(Stage)) throw new ArgumentException("context-axis-unknown:stage");
        if (!Enum.IsDefined(Scope)) throw new ArgumentException("context-axis-unknown:scope");
        if (!Enum.IsDefined(Lifetime)) throw new ArgumentException("context-axis-unknown:lifetime");
        if (!Enum.IsDefined(Trust)) throw new ArgumentException("context-axis-unknown:trust");
        if (!Enum.IsDefined(Mutability)) throw new ArgumentException("context-axis-unknown:mutability");
        if (!Enum.IsDefined(Carrier)) throw new ArgumentException("context-axis-unknown:carrier");
    }
}
