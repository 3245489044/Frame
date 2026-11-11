using System;
using System.Collections.Generic;

namespace MathematicalAlgorithms.Spatial;

/// <summary>一个期望驻留的分块候选（键不透明，调度器不解释其空间含义）。</summary>
public readonly record struct ResidencyCandidate(long Key, float Distance);

/// <summary>驻留预算与滞后参数。</summary>
public readonly record struct ResidencyOptions(
    int MaxResident,
    int MaxEnterPerRound,
    float KeepDistance)
{
    /// <summary>默认：最多 256 个驻留、每轮最多进入 4 个、超出期望集但距离 ≤192 的已有项保留。</summary>
    public static ResidencyOptions Default => new(256, 4, 192f);
}

/// <summary>
/// 一轮驻留决策：进入 / 保留 / 离开 / 因预算延后。全部为确定性排序（距离升序、键升序）。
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

    internal ResidencyPlan(
        IReadOnlyList<ResidencyCandidate> desired,
        IReadOnlyList<ResidencyCandidate> enter,
        IReadOnlyList<ResidencyCandidate> keep,
        IReadOnlyList<long> leave,
        IReadOnlyList<ResidencyCandidate> deferred,
        int residentBefore)
    {
        Desired = desired;
        Enter = enter;
        Keep = keep;
        Leave = leave;
        Deferred = deferred;
        ResidentBefore = residentBefore;
    }
}

/// <summary>
/// 通用分块驻留调度器：只做集合/预算/滞后运算，不依赖体素、图形或任何引擎类型。
/// <para>光环（halo）由调用方通过 <c>halo</c> 委托给出相邻键；调度器不解释网格语义。</para>
/// <para>无注册层、无每类型接口：输入是键 + 距离，输出是键集合。</para>
/// </summary>
public static class ResidencyScheduler
{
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

    public static ResidencyPlan Plan(
        IReadOnlyList<ResidencyCandidate> desired,
        IReadOnlyList<ResidencyCandidate> resident,
        in ResidencyOptions options,
        Func<long, IEnumerable<long>>? halo = null)
    {
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(resident);

        int maxResident = options.MaxResident > 0 ? options.MaxResident : int.MaxValue;
        int maxEnter = options.MaxEnterPerRound > 0 ? options.MaxEnterPerRound : int.MaxValue;
        float keepDistance = options.KeepDistance > 0f ? options.KeepDistance : float.PositiveInfinity;

        // 期望集去重（同键保留更近距离），并按可能的 halo 扩张一层。
        var desiredMap = new Dictionary<long, float>(desired.Count * 2);
        foreach (var candidate in desired)
            Merge(desiredMap, candidate.Key, candidate.Distance);

        if (halo != null)
        {
            var seeds = new List<ResidencyCandidate>(desiredMap.Count);
            foreach (var pair in desiredMap)
                seeds.Add(new ResidencyCandidate(pair.Key, pair.Value));

            foreach (var seed in seeds)
            {
                foreach (long neighbor in halo(seed.Key))
                    Merge(desiredMap, neighbor, seed.Distance + 1f);
            }
        }

        var desiredList = new List<ResidencyCandidate>(desiredMap.Count);
        foreach (var pair in desiredMap)
            desiredList.Add(new ResidencyCandidate(pair.Key, pair.Value));
        desiredList.Sort(Compare);

        var residentMap = new Dictionary<long, float>(resident.Count);
        foreach (var candidate in resident)
            Merge(residentMap, candidate.Key, candidate.Distance);

        // 1) 进入：期望集中尚未驻留，只受每轮预算约束。
        // 容量不在这里拦：拦了就等于「驻留集满以后永不换血」——容量回收分支（步骤 3）永远够不着，
        // 而距离阈值通常远大于实际候选域（退出阈 = 可见上限 + 1 chunk），于是新块进不来、旧块不出去。
        var enter = new List<ResidencyCandidate>();
        var deferred = new List<ResidencyCandidate>();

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
        var keep = new List<ResidencyCandidate>();
        var leave = new List<long>();
        var keepMap = new Dictionary<long, bool>(residentMap.Count);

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

        // 3) 容量回收：超过总容量时先淘汰非期望项，再从最远项开始。
        keep.Sort((a, b) =>
        {
            bool ad = keepMap[a.Key], bd = keepMap[b.Key];
            if (ad != bd) return ad ? 1 : -1;       // 非期望项先被淘汰
            int byDistance = b.Distance.CompareTo(a.Distance); // 远的在前
            return byDistance != 0 ? byDistance : a.Key.CompareTo(b.Key);
        });

        while (keep.Count + enter.Count > maxResident && keep.Count > 0)
        {
            var victim = keep[0];
            keep.RemoveAt(0);
            leave.Add(victim.Key);
        }

        keep.Sort(Compare);
        leave.Sort(static (a, b) => a.CompareTo(b));

        return new ResidencyPlan(desiredList, enter, keep, leave, deferred, residentMap.Count);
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
