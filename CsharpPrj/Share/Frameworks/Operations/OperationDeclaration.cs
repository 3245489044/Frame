namespace Share.Frameworks.Operations;

/// <summary>
/// 声明面装载结果：profile 集 + 两个档位。
/// <para><b>翻档只改声明</b>：<see cref="Mode"/> / <see cref="StallMode"/> 由
/// <c>Config/execution/operation-profiles.json</c> 给出，代码不提供第二处开关。</para>
/// </summary>
public sealed record OperationDeclaration(
    OperationProfileSet Profiles,
    OperationsMode Mode,
    OperationsStallMode StallMode)
{
    /// <summary>转成宿主装配选项（账本目录/批次仍由调用方给出）。</summary>
    public OperationsOptions ToOptions(string? ledgerDirectory = null, string? batch = null)
        => new(Mode, StallMode, ledgerDirectory, batch);
}
