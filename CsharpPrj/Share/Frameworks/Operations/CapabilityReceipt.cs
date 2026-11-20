namespace Share.Frameworks.Operations;

/// <summary>
/// 能力证据三级：声明（配置/清单里写了）→ 可执行（本宿主真能执行）→ 已执行（本次确有回执）。
/// <para>只有 <see cref="Executed"/> 才能写「已执行」；只有 <see cref="Executable"/> 才能接执行。</para>
/// </summary>
public enum CapabilityLevel
{
    Declared = 0,
    Executable = 1,
    Executed = 2,
}

/// <summary>
/// Provider 的能力声明：回答「本宿主实际能执行什么」——不是「配置里写了什么」。
/// <para><see cref="Executable"/> 与 <see cref="DeclaredOnly"/> 必须互斥；同一名称同时出现属声明面矛盾（构造即抛）。</para>
/// </summary>
public sealed record CapabilityDeclaration
{
    public CapabilityDeclaration(IReadOnlyList<string> executable, IReadOnlyList<string> declaredOnly)
    {
        Executable = executable ?? Array.Empty<string>();
        DeclaredOnly = declaredOnly ?? Array.Empty<string>();

        var overlap = Executable.Intersect(DeclaredOnly, StringComparer.Ordinal).ToArray();
        if (overlap.Length > 0)
        {
            throw new ArgumentException(
                $"能力声明矛盾：同一名称同时出现在 Executable 与 DeclaredOnly（{string.Join(",", overlap)}）。",
                nameof(declaredOnly));
        }
    }

    public IReadOnlyList<string> Executable { get; }

    public IReadOnlyList<string> DeclaredOnly { get; }

    public static CapabilityDeclaration Empty { get; } = new(Array.Empty<string>(), Array.Empty<string>());

    public bool CanExecute(string name)
        => !string.IsNullOrWhiteSpace(name) && Executable.Contains(name, StringComparer.Ordinal);

    /// <summary>
    /// 本次调用的能力证据。等级不得超过本宿主可证明的等级：
    /// 不可执行 ⇒ 最多 Declared；Executed 只能由执行回执显式推进。
    /// </summary>
    public CapabilityReceipt ReceiptFor(string name, CapabilityLevel level = CapabilityLevel.Executable)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("能力名不能为空。", nameof(name));
        var achieved = CanExecute(name) ? CapabilityLevel.Executable : CapabilityLevel.Declared;
        var effective = level > achieved ? achieved : level;
        return new CapabilityReceipt(name, effective);
    }

    /// <summary>
    /// 「已执行」回执的唯一构造入口：只有 <see cref="Executable"/> 才允许推进到 <see cref="Executed"/>。
    /// <para>为什么不能走 <see cref="ReceiptFor"/>：后者按「可执行」封顶，Executed 只能由真实执行产物显式推进
    /// （声明表 ≠ 执行回执，P5）。</para>
    /// </summary>
    public CapabilityReceipt ExecutedReceipt(string name)
    {
        if (!CanExecute(name))
            throw new InvalidOperationException($"能力 {name} 未声明为可执行，禁止写 Executed 回执（声明不得冒充执行）。");
        return new CapabilityReceipt(name, CapabilityLevel.Executed);
    }
}

/// <summary>单个能力的证据快照。</summary>
public sealed record CapabilityReceipt(string Name, CapabilityLevel Level)
{
    public bool IsExecutable => Level >= CapabilityLevel.Executable;
    public bool IsExecuted => Level >= CapabilityLevel.Executed;
}

