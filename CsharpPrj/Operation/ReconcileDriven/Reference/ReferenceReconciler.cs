using System;
using System.Collections.Generic;
using System.Linq;

namespace Operation.ReconcileDriven.Reference;

/// <summary>采集期发现的非法身份（原样保留，用于 RD4；解析前不得静默丢弃声明行）。</summary>
/// <param name="RawId">原始身份文本（如 <c>file:G:\x</c>）。</param>
/// <param name="Reason">结构理由（含哪个成分非法）。</param>
public sealed record IllegalReferenceIdentity(string RawId, string Reason);

/// <summary>
/// 引用对账器（**纯函数 / 零 IO**）：两份结构清单 → 四分类裁决 + 自动更新计划。
/// <para>判据载体必须是「声明清单 + 物理清单 + slug 命中数」三份结构事实，而不是「执行者看了磁盘觉得没问题」
/// （<c>SEP.JudgmentCarrierStructural</c>）。零 IO 也让 A1–A5 可用合成输入做负对照。</para>
/// </summary>
public sealed class ReferenceReconciler
{
    /// <summary>执行对账。</summary>
    /// <param name="declared">声明/快照条目（身份已校验）。</param>
    /// <param name="physical">物理清单（身份 → 位置；身份已校验）。</param>
    /// <param name="slugHits">slug → 物理命中数（唯一性判据 A1 的输入）。</param>
    /// <param name="illegal">采集期非法身份（RD4；可空）。</param>
    public ReferenceDriftVerdict Reconcile(
        IReadOnlyList<ReferenceSnapshot.Entry> declared,
        IReadOnlyDictionary<ReferenceId, ReferenceLocation> physical,
        IReadOnlyDictionary<string, int> slugHits,
        IReadOnlyList<IllegalReferenceIdentity>? illegal = null)
    {
        ArgumentNullException.ThrowIfNull(declared);
        ArgumentNullException.ThrowIfNull(physical);
        ArgumentNullException.ThrowIfNull(slugHits);

        var findings = new List<ReferenceDriftFinding>();
        var declaredIds = new HashSet<ReferenceId>(declared.Select(d => d.Id));

        foreach (var bad in illegal ?? Array.Empty<IllegalReferenceIdentity>())
        {
            findings.Add(new ReferenceDriftFinding(
                ReferenceDriftCodes.IllegalIdentity,
                ReferenceDisposition.NeedManual,
                null,
                ReferenceChangeKind.RemovedOrRenamed,
                bad.RawId,
                null,
                null,
                Array.Empty<string>(),
                bad.Reason));
        }

        foreach (var entry in declared)
        {
            if (physical.TryGetValue(entry.Id, out var location))
            {
                findings.Add(CompareResolved(entry, location));
                continue;
            }

            var hits = slugHits.TryGetValue(entry.Id.Slug, out var count) ? count : 0;
            if (hits > 1)
            {
                findings.Add(new ReferenceDriftFinding(
                    ReferenceDriftCodes.Ambiguous,
                    ReferenceDisposition.NeedManual,
                    entry.Id,
                    ReferenceChangeKind.Ambiguous,
                    entry.RelPath,
                    null,
                    null,
                    new[] { "A1" },
                    $"slug='{entry.Id.Slug}' 物理命中 {hits} 处（无法判定哪条是原本那条）"));
                continue;
            }

            if (hits == 1)
            {
                var candidate = physical.FirstOrDefault(kv =>
                    string.Equals(kv.Key.Slug, entry.Id.Slug, StringComparison.Ordinal));
                if (!candidate.Equals(default(KeyValuePair<ReferenceId, ReferenceLocation>)))
                {
                    findings.Add(new ReferenceDriftFinding(
                        string.Empty,
                        ReferenceDisposition.AutoUpdatable,
                        entry.Id,
                        ReferenceChangeKind.LocationChanged,
                        entry.RelPath,
                        candidate.Value.RelPath,
                        null,
                        Array.Empty<string>(),
                        $"唯一匹配 ⇒ 位置 {entry.RelPath} → {candidate.Value.RelPath}（旧位置已不存在）"));
                    continue;
                }
            }

            findings.Add(new ReferenceDriftFinding(
                ReferenceDriftCodes.Dangling,
                ReferenceDisposition.NeedManual,
                entry.Id,
                ReferenceChangeKind.RemovedOrRenamed,
                entry.RelPath,
                null,
                null,
                Array.Empty<string>(),
                $"声明有、物理无：{entry.RelPath}（slug 命中 {hits} 处）"));
        }

        foreach (var pair in physical)
        {
            if (declaredIds.Contains(pair.Key))
            {
                continue;
            }

            // 已作为「位置变候选」处理过的同 slug 条目不再重复记 RD2。
            if (declared.Any(d => string.Equals(d.Id.Slug, pair.Key.Slug, StringComparison.Ordinal)))
            {
                continue;
            }

            findings.Add(new ReferenceDriftFinding(
                ReferenceDriftCodes.Undeclared,
                ReferenceDisposition.AutoUpdatable,
                pair.Key,
                ReferenceChangeKind.NewlyDeclared,
                null,
                pair.Value.RelPath,
                ReferenceDriftCodes.Get(ReferenceDriftCodes.Undeclared).RequiresFlag,
                Array.Empty<string>(),
                $"物理有、身份集合无：{pair.Value.RelPath}（仅追加登记，不覆盖既有）"));
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var code in ReferenceDriftCodes.All.Keys)
        {
            counts[code] = 0;
        }

        foreach (var finding in findings.Where(f => f.HasCode))
        {
            counts[finding.Code] = counts.TryGetValue(finding.Code, out var n) ? n + 1 : 1;
        }

        var hasRed = findings.Any(f => f.HasCode && ReferenceDriftCodes.IsRed(f.Code, f.Id?.Kind));
        return new ReferenceDriftVerdict(findings, counts, hasRed);
    }

    /// <summary>由裁决生成自动更新计划（只收 C1/C2/C3；人工项不进入计划）。</summary>
    public ReferenceUpdatePlan Plan(ReferenceDriftVerdict verdict)
    {
        ArgumentNullException.ThrowIfNull(verdict);

        var steps = verdict.Findings
            .Where(f => f.Disposition == ReferenceDisposition.AutoUpdatable
                        && f.Change is not null
                        && f.Id is not null)
            .Select(f => new ReferenceUpdateStep(
                f.Id!.Value,
                f.Change!.Value,
                f.Before,
                f.After,
                f.RequiresFlag,
                f.Detail))
            .ToArray();

        return steps.Length == 0 ? ReferenceUpdatePlan.Empty : new ReferenceUpdatePlan(steps);
    }

    private static ReferenceDriftFinding CompareResolved(
        ReferenceSnapshot.Entry entry,
        ReferenceLocation location)
    {
        if (!string.Equals(entry.RelPath, location.RelPath, StringComparison.Ordinal))
        {
            return new ReferenceDriftFinding(
                string.Empty,
                ReferenceDisposition.AutoUpdatable,
                entry.Id,
                ReferenceChangeKind.LocationChanged,
                entry.RelPath,
                location.RelPath,
                null,
                Array.Empty<string>(),
                $"身份可解析 ∧ 位置漂移：{entry.RelPath} → {location.RelPath}");
        }

        if (string.IsNullOrWhiteSpace(entry.Digest))
        {
            return new ReferenceDriftFinding(
                string.Empty,
                ReferenceDisposition.Valid,
                entry.Id,
                null,
                null,
                null,
                null,
                Array.Empty<string>(),
                "身份可解析（未记录摘要，不判内容漂移）");
        }

        if (string.IsNullOrWhiteSpace(location.ContentHash))
        {
            return new ReferenceDriftFinding(
                ReferenceDriftCodes.ContentDrift,
                ReferenceDisposition.NeedManual,
                entry.Id,
                ReferenceChangeKind.ContentChanged,
                entry.Digest,
                null,
                null,
                new[] { "A3" },
                "实测摘要未采集（不可判定；不得当作无漂移）");
        }

        if (!string.Equals(entry.Digest, location.ContentHash, StringComparison.OrdinalIgnoreCase))
        {
            return new ReferenceDriftFinding(
                ReferenceDriftCodes.ContentDrift,
                ReferenceDisposition.AutoUpdatable,
                entry.Id,
                ReferenceChangeKind.ContentChanged,
                entry.Digest,
                location.ContentHash,
                null,
                Array.Empty<string>(),
                $"摘要不符：记录 {ShortHash(entry.Digest)} ≠ 实测 {ShortHash(location.ContentHash)}");
        }

        return new ReferenceDriftFinding(
            string.Empty,
            ReferenceDisposition.Valid,
            entry.Id,
            null,
            null,
            null,
            null,
            Array.Empty<string>(),
            "身份可解析且摘要一致");
    }

    private static string ShortHash(string value)
        => value.Length <= 12 ? value : value[..12];
}
