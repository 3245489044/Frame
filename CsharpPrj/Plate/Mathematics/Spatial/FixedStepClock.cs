using System;

namespace MathematicalAlgorithms.Spatial;

/// <summary>
/// 固定步长时钟：把可变帧时折算成「本拍要走几步固定步」。
/// <para><b>本类的唯一契约：防爆步与丢时间分开</b></para>
/// <list type="bullet">
///   <item><b>防爆步</b>：单步恒为 <see cref="FixedDelta"/>（位移不随帧时放大）；单拍最多消化
///   <see cref="MaxCatchUpSeconds"/> 的积压，所以一次长卡顿不会让单拍步数无界膨胀（不产生死亡螺旋）。</item>
///   <item><b>不丢时间</b>：超过单拍预算的原始帧时不会消失，留在积压里<b>跨拍结转</b>；
///   只有积压将超过 <see cref="MaxAccumulatedSeconds"/> 时才显式丢弃，并计入 <see cref="DroppedSeconds"/>。</item>
/// </list>
/// <para>帧级钳制（<see cref="ClampFrameDelta"/>）只服务相机积分/统计/状态写入，
/// <b>不得</b>把钳制后的值再喂给 <see cref="Advance"/>：那会让「被帧级钳掉的时间」永久丢失，
/// 低帧率下仿真只剩 1%–3% 的推进率。</para>
/// </summary>
public sealed class FixedStepClock
{
    /// <summary>帧级时长上限（秒）：首帧/卡顿尖峰不进入相机积分、统计与状态写入。</summary>
    public const float MaxFrameDeltaSeconds = 0.1f;

    /// <summary>
    /// 把原始帧时钳到 [0, <see cref="MaxFrameDeltaSeconds"/>]。
    /// <para>帧级钳制的唯一口径；引擎入口（Standalone / Host）都调这里，不要各写一份 Math.Min。
    /// 它只管相机积分/统计/状态写入，<b>不</b>决定仿真推进量——仿真把原始帧时交给
    /// <see cref="Advance"/> 做跨拍结转。</para>
    /// </summary>
    public static float ClampFrameDelta(float deltaTime) =>
        deltaTime <= 0f ? 0f : Math.Min(deltaTime, MaxFrameDeltaSeconds);

    /// <summary>
    /// 单拍最多消化的积压（秒）：追赶的硬上限。
    /// <para>取值依据：一次 3.64 s 的卡顿必须能在单拍内追平（否则仍是慢动作），
    /// 而单拍 300 步（5 s ÷ 1/60）的 CPU 代价远小于卡顿本身，且下一拍不再叠加。</para>
    /// </summary>
    public const float MaxCatchUpSeconds = 5f;

    /// <summary>
    /// 积压上限（秒）：超过即从最旧的时间开始显式丢弃并计入 <see cref="DroppedSeconds"/>。
    /// <para>取值依据：9.54 s 级卡顿要能完整结转（下限 &gt; 9.54），同时给「长时间停机/断点」一个有限上界，
    /// 避免积压无界增长后永远追不上。</para>
    /// </summary>
    public const float MaxAccumulatedSeconds = 30f;

    /// <summary>
    /// 步边界容差（单位：步）。只用于判断「累加时间是否已到达整数步」，
    /// 吸收 float32 帧时长在长时间累加后的系统性偏差（例如 144 FPS 的 <c>1/144f</c>
    /// 每帧比真值偏大 ~5e-11 s，432 帧后在 3.0 s 边界差 ~2e-8 s ≈ 1.3e-6 步）。
    /// <para>取值依据：float32 在 16 ms 量级的分辨率约 1.9e-9 s，数千帧累加偏差 &lt; 1e-6 s（&lt; 6e-5 步）；
    /// 而任何合法帧率留下的帧余量都不小于 1/360 s ≈ 0.167 步，比该容差大约 1600 倍。
    /// 因此它只会把「因输入舍入差一丝」的整倍数时间点补回整步，不会把真正未到边界的帧误判成整步。</para>
    /// </summary>
    private const double StepBoundaryTolerance = 1e-4;

    private readonly float _fixedDelta;
    private readonly double _fixedDeltaExact;
    private readonly int _maxSubSteps;
    private readonly int _maxCatchUpSteps;
    private readonly float _maxFrameDelta;
    private double _accumulator;

    /// <param name="fixedDelta">固定步长（秒）。</param>
    /// <param name="maxSubSteps">常规单拍步数上限（物理配置的 <c>MaxSubSteps</c>）；追赶时可被突破。</param>
    /// <param name="maxFrameDelta">常规单拍预算（秒）。超过它的积压进入追赶路径；≤0 时取 <see cref="MaxFrameDeltaSeconds"/>。</param>
    public FixedStepClock(float fixedDelta, int maxSubSteps, float maxFrameDelta)
    {
        if (fixedDelta <= 0f)
            throw new ArgumentOutOfRangeException(nameof(fixedDelta), "固定步长必须为正");

        _fixedDelta = fixedDelta;
        _fixedDeltaExact = fixedDelta;
        _maxSubSteps = Math.Max(1, maxSubSteps);
        _maxFrameDelta = maxFrameDelta > 0f ? maxFrameDelta : MaxFrameDeltaSeconds;
        // 追赶上限至少要装得下「一次 MaxCatchUpSeconds 的积压」，且不得低于常规上限。
        _maxCatchUpSteps = Math.Max(_maxSubSteps, (int)Math.Ceiling(MaxCatchUpSeconds / _fixedDeltaExact));
    }

    public float FixedDelta => _fixedDelta;

    /// <summary>常规单拍步数上限（配置值）。追赶拍可以超过它，见 <see cref="MaxCatchUpSubSteps"/>。</summary>
    public int MaxSubSteps => _maxSubSteps;

    /// <summary>追赶拍的单拍步数硬上限。</summary>
    public int MaxCatchUpSubSteps => _maxCatchUpSteps;

    public float MaxFrameDelta => _maxFrameDelta;

    /// <summary>当前跨拍结转的积压（秒）。</summary>
    public float Accumulator => (float)_accumulator;

    /// <summary>上一拍实际执行的固定步数（0 ⇒ 本拍不动）。</summary>
    public int LastSteps { get; private set; }

    /// <summary>上一拍交给仿真的秒数（原始帧时减去被丢弃的部分；积压仍留在时钟内跨拍结转）。</summary>
    public double LastSimulationSeconds { get; private set; }

    /// <summary>上一拍因积压超过 <see cref="MaxAccumulatedSeconds"/> 被显式丢弃的秒数（0 ⇒ 只结转、未丢弃）。</summary>
    public double DroppedSeconds { get; private set; }

    /// <summary>
    /// 推进一步：返回本拍应执行的固定步数（0 ⇒ 本拍不动）。
    /// <para><paramref name="frameDeltaSeconds"/> 必须是<b>原始</b>帧时（未做帧级钳制）；钳制后的值只服务相机与统计。</para>
    /// </summary>
    /// <returns>本拍实际步数；卡顿追赶时可超过 <see cref="MaxSubSteps"/>，上限为 <see cref="MaxCatchUpSubSteps"/>。</returns>
    public int Advance(double frameDeltaSeconds)
    {
        LastSteps = 0;
        LastSimulationSeconds = 0d;
        DroppedSeconds = 0d;
        if (!(frameDeltaSeconds > 0d)) return 0; // 负数/NaN 一律不动

        // ① 入账：原始帧时全部进积压。积压有界：超过 MaxAccumulatedSeconds 的部分显式丢弃并记账。
        double available = MaxAccumulatedSeconds - _accumulator;
        if (available < 0d) available = 0d;
        double intake = frameDeltaSeconds;
        if (intake > available)
        {
            DroppedSeconds = intake - available;
            intake = available;
        }
        _accumulator += intake;
        LastSimulationSeconds = intake;

        // ② 出账：常规帧按 MaxFrameDelta 消化；有积压时按 MaxCatchUpSeconds 追赶（单拍 CPU 上限）。
        double budget = _accumulator > _maxFrameDelta ? MaxCatchUpSeconds : _maxFrameDelta;
        double payable = Math.Min(_accumulator, budget);

        int steps = (int)Math.Floor(payable / _fixedDeltaExact + StepBoundaryTolerance);
        if (steps > _maxCatchUpSteps) steps = _maxCatchUpSteps;

        _accumulator -= steps * _fixedDeltaExact;
        // 容差跨过边界：把数值上的负余量归零，避免下一帧被“欠账”拖住。
        if (_accumulator < 0d) _accumulator = 0d;
        if (_accumulator > MaxAccumulatedSeconds) _accumulator = MaxAccumulatedSeconds;

        LastSteps = steps;
        return steps;
    }

    /// <summary>清空积压与本拍观测值（恢复存档/重生时使用）。</summary>
    public void Reset()
    {
        _accumulator = 0d;
        LastSteps = 0;
        LastSimulationSeconds = 0d;
        DroppedSeconds = 0d;
    }
}
