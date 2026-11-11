using System;
using System.Collections.Generic;

namespace MathematicalAlgorithms.Spatial;

/// <summary>一个期望驻留的分块候选（键不透明，调度器不解释其空间含义）。</summary>
public readonly record struct ResidencyCandidate(long Key, float Distance);

/// <summary>
/// 驻留预算与滞后参数。
/// <para><b>不自带默认值</b>：每轮进入上限的唯一来源是 <see cref="FrameBudget.ResidentEntersPerRound"/>，
/// 驻留上限与滞后距离由调用方按运行期口径给出（见 <c>ChunkMeshStreamer.Update</c>）。
/// 历史上这里另有一套 <c>Default</c>（256 / 4 / 192），与生产值不同源且零引用，已删除。</para>
/// <para><b>数值与状态分开</b>：<see cref="MaxEnterPerRound"/> 是数量（≤ 0 = 不限），
/// <see cref="FreezeEnter"/> 是状态（冻结进入）；两者语义相反、互不替代，禁止用「把数量改成 0」表达冻结。</para>
/// </summary>
public readonly record struct ResidencyOptions(
    int MaxResident,
    int MaxEnterPerRound,
    float KeepDistance)
{
    /// <summary>
    /// 冻结驻留进入（独立布尔状态）。为真时本轮的 <c>Enter</c> 恒为空，所有未驻留的期望项进 <c>Deferred</c>。
    /// <para><b>不要与 <see cref="MaxEnterPerRound"/> 的 0 混用</b>：0 表示「不限」（进入全部期望项），
    /// 与冻结的行为正好相反。<see cref="FrameBudget.ResidentEntersPerRound"/> 的 ≤ 0 归一化保持不变。</para>
    /// </summary>
    public bool FreezeEnter { get; init; }

    /// <summary>
    /// 容量淘汰只清「仅环」项：期望集内、但不在可见集里的 halo 块。
    /// <para>为真时非期望项（靠距离滞回保留）与可见集内的块都不清；halo 块不够时宁可保留超过
    /// <see cref="MaxResident"/>，也不越过这两条边界（软裁剪，不是硬配额）。</para>
    /// <para>为假时按历史顺序「非期望 → 仅环 → 可见集内」淘汰。默认假，不改变既有行为。</para>
    /// </summary>
    public bool TrimHaloOnly { get; init; }
}

/// <summary>
/// 一轮驻留决策：进入 / 保留 / 离开 / 因预算延后。全部为确定性排序（距离升序、键升序）。
/// <para><b>「可见集」的唯一来源</b>：<see cref="ResidencyScheduler.Plan"/> 的 <c>desired</c> 入参，
/// 即 halo 扩张之前的键集合（生产为 <c>ChunkVisibility.Plan</c> 的 <c>VisibleChunks</c>）。
/// 扩张后 <see cref="Desired"/> 的成员数大于可见集，两者不可混用。</para>
/// </summary>
public sealed class ResidencyPlan
{
    public IReadOnlyList<ResidencyCandidate> Enter { get; }
    public IReadOnlyList<ResidencyCandidate> Keep { get; }
    public IReadOnlyList<long> Leave { get; }
    public IReadOnlyList<ResidencyCandidate> Deferred { get; }
    public IReadOnlyList<ResidencyCandidate> Desired { get; }
    public int ResidentBefore { get; }
    public int ResidentAfter => Keep.Count + Enter.Count;

    /// <summary>
    /// 本帧可见集（<c>desired</c> 入参的键，halo 扩张之前）。
    /// 只在发生容量回收时采集，否则为 null（不额外分配、也不允许消费方另算一份）。
    /// </summary>
    public IReadOnlySet<long>? Visible { get; }

    /// <summary>
    /// 本轮容量回收中「本会被清、因可见集保护而留下」的块数。**在保护动作之前按淘汰顺序统计**，
    /// 因此它是规则被真正走到的证据；保护之后「可见块被清掉」的计数在结构上恒 0，
    /// 因此不再设该计数器，改由 <c>ChunkResidency.Apply</c> 的 <c>Debug.Assert</c> 作不变量。
    /// <para>容量回收按「非期望 → 仅 halo → 可见集内」排序，只有配额小到连非可见项都不够清时
    /// （<c>MaxResident &lt; 可见集规模</c>）本值才可能 &gt; 0。</para>
    /// </summary>
    public int ProtectedVisible { get; }

    internal ResidencyPlan(
        IReadOnlyList<ResidencyCandidate> desired,
        IReadOnlyList<ResidencyCandidate> enter,
        IReadOnlyList<ResidencyCandidate> keep,
        IReadOnlyList<long> leave,
        IReadOnlyList<ResidencyCandidate> deferred,
        int residentBefore,
        IReadOnlySet<long>? visible,
        int protectedVisible)
    {
        Desired = desired;
        Enter = enter;
        Keep = keep;
        Leave = leave;
        Deferred = deferred;
        ResidentBefore = residentBefore;
        Visible = visible;
        ProtectedVisible = protectedVisible;
    }
}

/// <summary>
/// 驻留判决的可复用容器：字典/列表/集合跨帧清空复用（<c>Clear</c> 只置计数，容量不回收），
/// 稳态每轮不再分配这些容器。**生命周期**：<see cref="ResidencyScheduler.PlanWithScratch"/>
/// 返回的 <see cref="ResidencyPlan"/> 及其列表只在该 <c>scratch</c> 上有效，下一次 Plan 即被覆写。
/// </summary>
public sealed class ResidencyScratch
{
    internal readonly Dictionary<long, float> DesiredMap = new();
    internal readonly Dictionary<long, float> ResidentMap = new();
    internal readonly Dictionary<long, bool> KeepMap = new();
    internal readonly HashSet<long> VisibleKeys = new();
    internal readonly List<ResidencyCandidate> Seeds = new();
    internal readonly List<ResidencyCandidate> DesiredList = new();
    internal readonly List<ResidencyCandidate> Enter = new();
    internal readonly List<ResidencyCandidate> Keep = new();
    internal readonly List<long> Leave = new();
    internal readonly List<ResidencyCandidate> Deferred = new();
    internal readonly List<long> HaloSink = new();

    internal void Clear()
    {
        DesiredMap.Clear();
        ResidentMap.Clear();
        KeepMap.Clear();
        VisibleKeys.Clear();
        Seeds.Clear();
        DesiredList.Clear();
        Enter.Clear();
        Keep.Clear();
        Leave.Clear();
        Deferred.Clear();
        HaloSink.Clear();
    }
}

/// <summary>
/// 通用分块驻留调度器：只做集合/预算/滞后运算，不依赖体素、图形或任何引擎类型。
/// <para>光环（halo）由调用方通过委托给出相邻键；调度器不解释网格语义。</para>
/// <para>无注册层、无每类型接口：输入是键 + 距离，输出是键集合。</para>
/// </summary>
public static class ResidencyScheduler
{
    /// <summary>把 <paramref name="key"/> 的六邻域写进 <paramref name="sink"/>（不产生迭代器分配）。</summary>
    public static void WriteNeighborKeys(long key, List<long> sink)
    {
        var chunk = ChunkSpace.ChunkOfKey(key);
        sink.Add(ChunkSpace.ChunkKey(chunk.X + 1, chunk.Y, chunk.Z));
        sink.Add(ChunkSpace.ChunkKey(chunk.X - 1, chunk.Y, chunk.Z));
        sink.Add(ChunkSpace.ChunkKey(chunk.X, chunk.Y + 1, chunk.Z));
        sink.Add(ChunkSpace.ChunkKey(chunk.X, chunk.Y - 1, chunk.Z));
        sink.Add(ChunkSpace.ChunkKey(chunk.X, chunk.Y, chunk.Z + 1));
        sink.Add(ChunkSpace.ChunkKey(chunk.X, chunk.Y, chunk.Z - 1));
    }

    private static readonly Comparison<ResidencyCandidate> ByDistanceThenKey = Compare;

    private static readonly Comparison<ResidencyCandidate> EvictionOrder = (a, b) =>
    {
        int byDistance = b.Distance.CompareTo(a.Distance);
        return byDistance != 0 ? byDistance : a.Key.CompareTo(b.Key);
    };

    /// <summary>
    /// 退出滞回的量化余量（chunk 数）：进入用 <c>enterDistance</c>（可见性上限），退出用
    /// <c>enterDistance + ExitHysteresisChunks × chunkSize</c>。
    /// <para><b>为什么是 1 chunk</b>：驻留集合本身以 chunk 为量化单位，块心距离的最小可分辨变化就是一个
    /// chunk；同时 60fps 下 20 m/s 相机的单帧位移约 33 cm，与默认 chunk=32 cm 同量级——1 chunk 的余量
    /// 恰好覆盖单帧位移上界。余量小于 1 chunk 时，轴向相邻块心相距 1 chunk、对角 1.73 chunk，
    /// 边界块会随逐帧距离抖动反复进/出，重建网格比复用贵得多。</para>
    /// </summary>
    public const int ExitHysteresisChunks = 1;

    /// <summary>
    /// 退出阈值 = 进入阈值 + 滞回余量（纯函数）。进入阈值由可见性上限给出，因此进入/退出天然是两档阈值。
    /// <para>≤ 0 的进入阈值表示「不限」，此时保持不限，不额外制造滞回。</para>
    /// </summary>
    public static float ExitDistanceThreshold(float enterDistance, int chunkSize)
        => enterDistance <= 0f || chunkSize <= 0 ? enterDistance : enterDistance + ExitHysteresisChunks * chunkSize;

    /// <summary>
    /// 一轮驻留判决。<paramref name="desired"/> 必须是本帧<b>可见集</b>（生产为 planner 的
    /// <c>VisibleChunks</c>）；halo 由本方法扩张，扩张后与可见集不同。
    /// <para>容量回收顺序：非期望 → 仅 halo → 可见集内；<b>可见集内的块不被容量清掉</b>。
    /// 唯一例外是 <c>MaxResident &lt; |可见集|</c> 的配置违约：此时保护优先，驻留数可超过
    /// <c>MaxResident</c>（宁可超配额，也不让画面缺块）。</para>
    /// </summary>
    public static ResidencyPlan Plan(
        IReadOnlyList<ResidencyCandidate> desired,
        IReadOnlyList<ResidencyCandidate> resident,
        in ResidencyOptions options,
        Func<long, IEnumerable<long>>? halo = null)
        => PlanCore(desired, resident, options, halo, null, new ResidencyScratch());

    /// <summary>六邻域写入器：替代 <c>Func&lt;long, IEnumerable&lt;long&gt;&gt;</c>，避免每个 seed 一个迭代器。</summary>
    public delegate void NeighborWriter(long key, List<long> neighbors);

    /// <summary>
    /// 复用容器版：<paramref name="scratch"/> 跨帧持有全部字典/列表，稳态容器分配为 0。
    /// <para><b>返回值生命周期</b>：<see cref="ResidencyPlan"/> 的列表由 scratch 持有，
    /// 下一次对同一 scratch 调用即被覆写——调用方必须在同一拍内消费完。</para>
    /// </summary>
    public static ResidencyPlan PlanWithScratch(
        IReadOnlyList<ResidencyCandidate> desired,
        IReadOnlyList<ResidencyCandidate> resident,
        in ResidencyOptions options,
        NeighborWriter halo,
        ResidencyScratch scratch)
        => PlanCore(desired, resident, options, null, halo, scratch);

    private static ResidencyPlan PlanCore(
        IReadOnlyList<ResidencyCandidate> desired,
        IReadOnlyList<ResidencyCandidate> resident,
        in ResidencyOptions options,
        Func<long, IEnumerable<long>>? halo,
        NeighborWriter? haloWriter,
        ResidencyScratch scratch)
    {
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(resident);
        ArgumentNullException.ThrowIfNull(scratch);

        int maxResident = options.MaxResident > 0 ? options.MaxResident : int.MaxValue;
        // 冻结是状态，不是数量：0 仍是「不限」，冻结由 FreezeEnter 表达（两者行为相反）。
        int maxEnter = options.FreezeEnter
            ? 0
            : (options.MaxEnterPerRound > 0 ? options.MaxEnterPerRound : int.MaxValue);
        float keepDistance = options.KeepDistance > 0f ? options.KeepDistance : float.PositiveInfinity;
        // in 参数不能被 lambda 捕获：裁剪模式先落到局部量。
        bool trimHaloOnly = options.TrimHaloOnly;

        scratch.Clear();
        var desiredMap = scratch.DesiredMap;
        var desiredList = scratch.DesiredList;
        var residentMap = scratch.ResidentMap;
        var enter = scratch.Enter;
        var deferred = scratch.Deferred;
        var keep = scratch.Keep;
        var leave = scratch.Leave;
        var keepMap = scratch.KeepMap;

        // 期望集去重（同键保留更近距离），并按可能的 halo 扩张一层。
        foreach (var candidate in desired)
            Merge(desiredMap, candidate.Key, candidate.Distance);

        if (halo != null)
        {
            var seeds = scratch.Seeds;
            foreach (var pair in desiredMap)
                seeds.Add(new ResidencyCandidate(pair.Key, pair.Value));

            foreach (var seed in seeds)
            {
                foreach (long neighbor in halo(seed.Key))
                    Merge(desiredMap, neighbor, seed.Distance + 1f);
            }
        }
        else if (haloWriter != null)
        {
            var seeds = scratch.Seeds;
            foreach (var pair in desiredMap)
                seeds.Add(new ResidencyCandidate(pair.Key, pair.Value));

            var sink = scratch.HaloSink;
            foreach (var seed in seeds)
            {
                sink.Clear();
                haloWriter(seed.Key, sink);
                for (int i = 0; i < sink.Count; i++)
                    Merge(desiredMap, sink[i], seed.Distance + 1f);
            }
        }

        foreach (var pair in desiredMap)
            desiredList.Add(new ResidencyCandidate(pair.Key, pair.Value));
        desiredList.Sort(ByDistanceThenKey);

        foreach (var candidate in resident)
            Merge(residentMap, candidate.Key, candidate.Distance);

        // 1) 进入：期望集中尚未驻留，只受每轮预算约束。
        // 容量不在这里拦：拦了就等于「驻留集满以后永不换血」——容量回收分支（步骤 3）永远够不着，
        // 而距离阈值通常远大于实际候选域（退出阈 = 可见上限 + 1 chunk），于是新块进不来、旧块不出去。
        foreach (var candidate in desiredList)
        {
            if (residentMap.ContainsKey(candidate.Key))
                continue;

            if (enter.Count >= maxEnter)
            {
                deferred.Add(candidate);
                continue;
            }

            enter.Add(candidate);
        }

        // 2) 保留：期望集内，或已有项仍落在滞后距离内。
        foreach (var pair in residentMap)
        {
            bool inDesired = desiredMap.ContainsKey(pair.Key);
            if (inDesired || pair.Value <= keepDistance)
            {
                keep.Add(new ResidencyCandidate(pair.Key, pair.Value));
                keepMap[pair.Key] = inDesired;
            }
            else
            {
                leave.Add(pair.Key);
            }
        }

        // 3) 容量回收：非期望项 → 仅 halo 的期望项 → 可见集内的块（严格保护，不清）。
        // 可见集唯一来源是入参 desired（halo 扩张之前）；这里不重算可见性，也不接受第二份集合。
        IReadOnlySet<long>? visible = null;
        int protectedVisible = 0;
        if (keep.Count + enter.Count > maxResident)
        {
            var visibleKeys = scratch.VisibleKeys;
            foreach (var candidate in desired)
                visibleKeys.Add(candidate.Key);
            visible = visibleKeys;

            keep.Sort((a, b) =>
            {
                bool ad = keepMap[a.Key], bd = keepMap[b.Key];
                bool av = visibleKeys.Contains(a.Key), bv = visibleKeys.Contains(b.Key);
                if (trimHaloOnly)
                {
                    // 仅环裁剪：只把「期望集内、但不在可见集」的 halo 项排到最前；其余一律不可清。
                    bool ah = ad && !av, bh = bd && !bv;
                    if (ah != bh) return ah ? -1 : 1;
                    int byDist = b.Distance.CompareTo(a.Distance); // 远的在前
                    return byDist != 0 ? byDist : a.Key.CompareTo(b.Key);
                }
                if (ad != bd) return ad ? 1 : -1;                  // 非期望项先被淘汰
                if (av != bv) return av ? 1 : -1;                  // 可见集内的块最后
                int byDistance = b.Distance.CompareTo(a.Distance); // 远的在前
                return byDistance != 0 ? byDistance : a.Key.CompareTo(b.Key);
            });

            // 计数必须在保护动作之前：按「若不保护会清谁」统计可见集成员。
            // 保护之后的结果恒为 0，所以这里统计的是「本会被清」而不是「已被清」。
            int wouldEvict = Math.Min(keep.Count, keep.Count + enter.Count - maxResident);
            for (int i = 0; i < wouldEvict; i++)
                if (visibleKeys.Contains(keep[i].Key)) protectedVisible++;

            int evicted = 0;
            while (evicted < wouldEvict)
            {
                // 可见集内的块不得被容量清掉：画面直接消费可见集且只遍历已有网格（V-1）。
                if (visibleKeys.Contains(keep[0].Key)) break;
                // 仅环裁剪：非 halo 项（非期望项 / 可见项）一律不参与淘汰；halo 不够时宁可超配额。
                if (trimHaloOnly && !(keepMap[keep[0].Key] && !visibleKeys.Contains(keep[0].Key)))
                    break;
                var victim = keep[0];
                keep.RemoveAt(0);
                leave.Add(victim.Key);
                evicted++;
            }
        }

        keep.Sort(ByDistanceThenKey);
        leave.Sort(static (a, b) => a.CompareTo(b));

        return new ResidencyPlan(desiredList, enter, keep, leave, deferred, residentMap.Count, visible, protectedVisible);
    }

    private static void Merge(Dictionary<long, float> map, long key, float distance)
    {
        if (map.TryGetValue(key, out float existing))
        {
            if (distance < existing) map[key] = distance;
        }
        else
        {
            map[key] = distance;
        }
    }

    private static int Compare(ResidencyCandidate a, ResidencyCandidate b)
    {
        int byDistance = a.Distance.CompareTo(b.Distance);
        return byDistance != 0 ? byDistance : a.Key.CompareTo(b.Key);
    }
}
