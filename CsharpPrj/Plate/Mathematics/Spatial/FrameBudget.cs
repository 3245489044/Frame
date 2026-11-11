namespace MathematicalAlgorithms.Spatial;

/// <summary>
/// 每帧工作量预算（纯值对象）：把散落在消费侧代码里的常量收敛成一个可传入的参数。
/// <para>≤ 0 的项按「不限」解释（与 <see cref="ResidencyOptions"/> 的 0 语义一致），
/// 因此默认值与历史常量逐项相等，不改变既有行为。</para>
/// <para>字段只描述「这一帧允许做多少」，不关心具体做什么；具体含义由消费方解释。</para>
/// </summary>
public readonly record struct FrameBudget(
    int SectionBuilds,
    int MeshSubmits,
    int MeshCommits,
    double MeshBuildMs,
    int ResidentEnters)
{
    /// <summary>历史默认：每帧 4 次物化、8 次网格提交、2 次完成提交、2.0 ms 物化预算、每轮 8 个驻留进入。</summary>
    public static FrameBudget Default => new(4, 8, 2, 2.0, 8);

    public int SectionBuildsPerFrame => SectionBuilds > 0 ? SectionBuilds : int.MaxValue;
    public int MeshSubmitsPerFrame => MeshSubmits > 0 ? MeshSubmits : int.MaxValue;
    public int MeshCommitsPerFrame => MeshCommits > 0 ? MeshCommits : int.MaxValue;
    public double MeshBuildMilliseconds => MeshBuildMs > 0d ? MeshBuildMs : double.PositiveInfinity;
    public int ResidentEntersPerRound => ResidentEnters;
}
