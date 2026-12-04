#nullable enable

using System;

namespace Modules.Frameworks.WorkIdentity;

/// <summary>
/// 工作作用域（身份命名空间 + 标识）。例：<c>("render.window", "win-22")</c>。
/// <para>为什么需要命名空间：同一标识在不同事实族里语义不同；裸标识会让「窗口 22」与
/// 「工程 22」落进同一合并命名空间（跨域互判重复）。</para>
/// </summary>
public readonly record struct WorkScope
{
    /// <summary>构造作用域；命名空间/标识为空 ⇒ 抛（键是合并/代次账的唯一主键）。</summary>
    /// <param name="scopeNamespace">作用域命名空间（受控词，由域适配器给出）。</param>
    /// <param name="id">作用域内标识。</param>
    public WorkScope(string scopeNamespace, string id)
    {
        if (string.IsNullOrWhiteSpace(scopeNamespace))
        {
            throw new ArgumentException("作用域命名空间不能为空", nameof(scopeNamespace));
        }

        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("作用域标识不能为空", nameof(id));
        }

        Namespace = scopeNamespace;
        Id = id;
    }

    /// <summary>作用域命名空间。</summary>
    public string Namespace { get; }

    /// <summary>作用域内标识。</summary>
    public string Id { get; }

    /// <inheritdoc />
    public override string ToString() => Namespace + ":" + Id;
}

/// <summary>
/// 工作用途（做什么）。例：<c>"frame.compose"</c>。
/// <para>用途与阶段分开：同一用途在不同阶段（帧合成 → 上屏合成）是两个命名空间，
/// 不得共用一个键。</para>
/// </summary>
public readonly record struct WorkPurpose
{
    /// <summary>构造用途；空文本 ⇒ 抛。</summary>
    /// <param name="text">用途受控词。</param>
    public WorkPurpose(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("工作用途不能为空", nameof(text));
        }

        Text = text;
    }

    /// <summary>用途受控词。</summary>
    public string Text { get; }

    /// <inheritdoc />
    public override string ToString() => Text;
}

/// <summary>
/// 工作键（**车道合并/代次账的唯一主键**）：作用域 + 用途 + 阶段。
/// <para>不可表达：键不提供「只给裸标识」的构造重载；迁移期唯一例外是
/// <see cref="Legacy"/>（显式标记旧字符串键语义，一版后删除）。</para>
/// </summary>
public readonly record struct WorkKey
{
    /// <summary>构造工作键；阶段为空 ⇒ 抛。</summary>
    /// <param name="scope">作用域。</param>
    /// <param name="purpose">用途。</param>
    /// <param name="stage">阶段受控词。</param>
    public WorkKey(WorkScope scope, WorkPurpose purpose, string stage)
    {
        if (string.IsNullOrWhiteSpace(stage))
        {
            throw new ArgumentException("工作阶段不能为空", nameof(stage));
        }

        Scope = scope;
        Purpose = purpose;
        Stage = stage;
    }

    /// <summary>作用域。</summary>
    public WorkScope Scope { get; }

    /// <summary>用途。</summary>
    public WorkPurpose Purpose { get; }

    /// <summary>阶段受控词。</summary>
    public string Stage { get; }

    /// <summary>是否为完整构造的工作键（default 结构与缺字段键为 false）。</summary>
    public bool IsValid
        => !string.IsNullOrWhiteSpace(Scope.Namespace)
           && !string.IsNullOrWhiteSpace(Scope.Id)
           && !string.IsNullOrWhiteSpace(Purpose.Text)
           && !string.IsNullOrWhiteSpace(Stage);

    /// <summary>是否为旧字符串迁移键；受类型键约束的车道必须拒绝它。</summary>
    public bool IsLegacy
        => string.Equals(Scope.Namespace, LegacyNamespace, StringComparison.Ordinal)
           && string.Equals(Purpose.Text, LegacyPurpose, StringComparison.Ordinal)
           && string.Equals(Stage, LegacyStage, StringComparison.Ordinal);

    /// <summary>是否为可用于领域分域的类型化键：完整且非 Legacy。</summary>
    public bool IsTyped => IsValid && !IsLegacy;

    internal const string LegacyNamespace = "legacy";
    internal const string LegacyPurpose = "legacy";
    internal const string LegacyStage = "legacy";

    /// <summary>
    /// 旧字符串键的显式迁移通道（一版后删除）：语义 = 单一命名空间内的裸键。
    /// <para>只允许存量调用点使用；新代码必须给出 Scope/Purpose/Stage。</para>
    /// </summary>
    /// <param name="coalesceKey">旧合并键原文。</param>
    public static WorkKey Legacy(string coalesceKey)
    {
        if (string.IsNullOrWhiteSpace(coalesceKey))
        {
            throw new ArgumentException("旧合并键不能为空", nameof(coalesceKey));
        }

        return new WorkKey(new WorkScope(LegacyNamespace, coalesceKey), new WorkPurpose(LegacyPurpose), LegacyStage);
    }

    /// <inheritdoc />
    public override string ToString() => Scope + "|" + Purpose.Text + "|" + Stage;
}

/// <summary>准入结果（受控三态：放行 / 同代重复 / 代次回退）。</summary>
public enum WorkAdmission
{
    /// <summary>放行（首个键或更新代次）。</summary>
    Admitted,

    /// <summary>同键同代次重复（合法去重）。</summary>
    Duplicate,

    /// <summary>同键旧代次（只进不退）。</summary>
    Regression,
}
