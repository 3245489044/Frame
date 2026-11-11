namespace MathematicalAlgorithms.Spatial;

/// <summary>
/// 每帧工作量预算<b>契约</b>（唯一来源）。
/// <para><b>五个名字各只有一处定义</b>（本类型的五个属性）、<b>一处语义说明</b>（属性上的注释）、
/// <b>一处消费接线</b>（注释里给出的唯一消费点）。消费方只读契约，不得再写数字或另做解释。</para>
/// <para><b>≤ 0 = 不限</b>：统一在本类型的 getter 里归一化，消费方拿到的一定是可直接比较的正数上限
/// （<see cref="int.MaxValue"/> / <see cref="double.PositiveInfinity"/>）。<c>default(FrameBudget)</c>
/// 因此等价于「全不限」，不会退化成「每帧 0 块」的静默停机。</para>
/// <para><b>链路宽度是守恒约束，不是背压</b>：驻留进入 ≤ 物化 ≤ 作业提交 ≤ 完成提交。
/// 上游每帧产生的量必须能被下游每帧消化，否则驻留表里「有块、无网格」的差值会单调增长；
/// <see cref="NetBacklogPerFrame"/> 给出这条链路的计数级净积压上界，必须为 0。</para>
/// <para><b>唯一的时间型哑口</b>是 <see cref="MeshBuildMilliseconds"/>：它按块截断（不能切分单块）、
/// 只延后不丢弃。计数级宽度相等不代表时间预算足够，两者不可互相替代。</para>
/// </summary>
public record struct FrameBudget
{
    private int _residentEntersPerRound;
    private int _sectionBuildsPerFrame;
    private int _meshSubmitsPerFrame;
    private int _meshCommitsPerFrame;
    private double _meshBuildMilliseconds;

    public FrameBudget(
        int residentEntersPerRound,
        int sectionBuildsPerFrame,
        int meshSubmitsPerFrame,
        int meshCommitsPerFrame,
        double meshBuildMilliseconds)
    {
        _residentEntersPerRound = residentEntersPerRound;
        _sectionBuildsPerFrame = sectionBuildsPerFrame;
        _meshSubmitsPerFrame = meshSubmitsPerFrame;
        _meshCommitsPerFrame = meshCommitsPerFrame;
        _meshBuildMilliseconds = meshBuildMilliseconds;
    }

    /// <summary>
    /// 驻留进入上限（块/轮）：<see cref="ResidencyScheduler.Plan"/> 的 <c>Enter</c> 条数;
    /// 超出项进 <c>Deferred</c>。只登记 CPU 驻留表，不建网格、不上传。
    /// <para>唯一消费点：<c>ChunkMeshStreamer.Update</c> 构造 <see cref="ResidencyOptions.MaxEnterPerRound"/> 处。</para>
    /// </summary>
    public int ResidentEntersPerRound
    {
        get => _residentEntersPerRound > 0 ? _residentEntersPerRound : int.MaxValue;
        init => _residentEntersPerRound = value;
    }

    /// <summary>
    /// 主线程物化上限（块/帧）：<c>ChunkCaches.GetOrBuild</c> 未命中时才计数；缓存命中不占这个额度。
    /// <para>唯一消费点：<c>ChunkMeshStreamer</c> 的物化守卫 <c>builds &gt;= ...</c>。</para>
    /// </summary>
    public int SectionBuildsPerFrame
    {
        get => _sectionBuildsPerFrame > 0 ? _sectionBuildsPerFrame : int.MaxValue;
        init => _sectionBuildsPerFrame = value;
    }

    /// <summary>
    /// 网格作业提交上限（块/帧）：把作业排进线程池（<c>Task.Run</c>），不是 GPU 上传。
    /// <para>唯一消费点：<c>ChunkMeshStreamer.Update</c> 的两个提交循环守卫（Keep / Enter，同一处局部量）。</para>
    /// </summary>
    public int MeshSubmitsPerFrame
    {
        get => _meshSubmitsPerFrame > 0 ? _meshSubmitsPerFrame : int.MaxValue;
        init => _meshSubmitsPerFrame = value;
    }

    /// <summary>
    /// 网格完成提交上限（块/帧）：<c>GenerationJobScheduler.Pump</c> 每帧真正上传到 GPU 的块数
    /// （每块 2–4 次 <c>CreateBuffer</c>，全在主线程）。
    /// <para>唯一消费点：<c>ChunkMeshStreamer.Update</c> 的 <c>_jobs.Pump(...)</c> 入参。</para>
    /// </summary>
    public int MeshCommitsPerFrame
    {
        get => _meshCommitsPerFrame > 0 ? _meshCommitsPerFrame : int.MaxValue;
        init => _meshCommitsPerFrame = value;
    }

    /// <summary>
    /// 物化毫秒预算（ms/帧，按块截断）：<c>WorkBudget.Begin</c> 的唯一时间输入；
    /// 用尽后剩余区块留到后续帧，驻留状态不丢。
    /// <para>唯一消费点：<c>ChunkMeshStreamer.Update</c> 的 <c>WorkBudget.Begin(...)</c>。</para>
    /// </summary>
    public double MeshBuildMilliseconds
    {
        get => _meshBuildMilliseconds > 0d ? _meshBuildMilliseconds : double.PositiveInfinity;
        init => _meshBuildMilliseconds = value;
    }

    /// <summary>
    /// 预算宽度造成的<b>计数级净积压上界</b>（块/帧）。
    /// <para><b>口径（唯一，门禁与生产共用）</b>：上游 − 下游最窄产能，即
    /// <c>ResidentEntersPerRound − min(SectionBuildsPerFrame, MeshSubmitsPerFrame, MeshCommitsPerFrame)</c>，
    /// 按「一块占一帧」计；结果为负时取 0。0 = 宽度不制造积压；&gt; 0 = 每帧至少净增这么多「已进入但未消化」的块。</para>
    /// <para><b>不含冻结拍</b>：冻结由 <c>ResidencyOptions.FreezeEnter</c> 独立表达，不改变任何预算宽度，
    /// 因此不进本式。冻结拍实际进入为 0，只会让实际积压更小，所以本值仍是上界（包含含有冻结拍的序列）。</para>
    /// <para><b>不含毫秒预算</b>：<see cref="MeshBuildMilliseconds"/> 造成的按块延后是显式的时间哑口，不计入本值。</para>
    /// </summary>
    public int NetBacklogPerFrame
    {
        get
        {
            long narrowest = System.Math.Min(
                SectionBuildsPerFrame,
                System.Math.Min(MeshSubmitsPerFrame, MeshCommitsPerFrame));
            long backlog = ResidentEntersPerRound - narrowest;
            return backlog > 0 ? (int)System.Math.Min(backlog, int.MaxValue) : 0;
        }
    }

    /// <summary>
    /// 唯一字面量来源。<para>只有三个数需要人给：驻留进入 8、作业提交 8、物化毫秒 2.0。
    /// 物化数与完成提交数**不独立取值**，分别跟随上游（物化 = 进入、完成提交 = 物化），
    /// 因此「下游不窄于上游」是结构性的，不再依赖三个历史常量碰巧相等。</para>
    /// <para>行为变化（有意，非搬运）：完成提交 2 → 8、物化 4 → 8。历史值 2 是链路最窄点
    /// （<c>enter 8 / build 4 / commit 2</c>），每帧净积压 ≥6 块且完成队列不受驻留 cap 约束；
    /// 这里把下游宽度抬到与上游一致，消除的是空洞的直接成因，不是新增限流。</para>
    /// </summary>
    public static FrameBudget Default
    {
        get
        {
            const int entersPerRound = 8;
            const int submitsPerFrame = 8;
            const double buildMilliseconds = 2.0;
            const int buildsPerFrame = entersPerRound;

            return new FrameBudget(
                residentEntersPerRound: entersPerRound,
                sectionBuildsPerFrame: buildsPerFrame,
                meshSubmitsPerFrame: submitsPerFrame,
                meshCommitsPerFrame: buildsPerFrame,
                meshBuildMilliseconds: buildMilliseconds);
        }
    }
}
