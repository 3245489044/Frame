#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Modules.Leveling.Registry;

/// <summary>
/// 登记/声明闭合求差：<c>必需集 − 实际集 = 缺口</c>，且**范围的成立要被证明**。
/// <para>
/// 三段事实，缺一段就会把"缺失"读成"不需要"：
/// <list type="number">
/// <item><b>声明</b>：<see cref="RegistrySpec"/> 声明有哪些载体、每个载体的范围根在哪（<see cref="CoverageScope"/>）。</item>
/// <item><b>登记</b>：<see cref="RegistryCarrierInput"/> 给出必需集与实际集，并报告实际枚举到的范围（<see cref="CoverageEvidence"/>）。</item>
/// <item><b>校验</b>：本类求差，同时校验范围自身（存在、在锚点内、非空、按声明枚举、见证未缺失）。</item>
/// </list>
/// </para>
/// <para>
/// 本类只产出 <see cref="RegistryClosureReport"/>，**不改变任何消费者的行为**：接入 = 组装 spec + 提供 input；
/// 不接入 = 不构建 spec = 原行为不变。缺键/未登记只会出现在报告里，由调用方决定是否阻断。
/// </para>
/// <para>
/// 挡不住什么（明示，勿当万能）：动态生成的实例、跨进程/跨机器的事实、脚本层里自行拼接的键、
/// 以及被人为关闭/不调用的门禁本身。没有 <see cref="CoverageScope.WitnessKeys"/> 的范围，
/// 只能证明"范围内没缺"，不能证明"范围没被改小"。
/// </para>
/// </summary>
public static class RegistryClosure
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static readonly IReadOnlyDictionary<RegistryExternalFormat, IExternalKeyReader> DefaultReaders =
        new Dictionary<RegistryExternalFormat, IExternalKeyReader>
        {
            [RegistryExternalFormat.Psd1Array] = new Psd1ArrayKeyReader(),
            [RegistryExternalFormat.JsonKeySet] = new JsonKeySetReader(),
        };

    /// <summary>
    /// 求差并校验范围。
    /// </summary>
    /// <param name="spec">登记闭合声明。</param>
    /// <param name="inputs">各载体的必需集与实际集证据；声明了但未提供的载体记为 <c>R-004</c>。</param>
    /// <param name="readers">外部登记表续读器（缺省 = psd1 数组 + JSON 键集合）。</param>
    /// <returns>闭合报告；<see cref="RegistryClosureReport.IsClosed"/> 只代表"在已声明范围内无缺口"。</returns>
    public static RegistryClosureReport Evaluate(
        RegistrySpec spec,
        IEnumerable<RegistryCarrierInput> inputs,
        IReadOnlyDictionary<RegistryExternalFormat, IExternalKeyReader>? readers = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(inputs);

        var specViolations = RegistrySpecValidator.Validate(spec);
        if (specViolations.Count > 0)
        {
            // 声明非法时不进入求差：否则声明错误会被重复成大批缺口，掩盖真因。
            return new RegistryClosureReport(
                spec.Schema ?? string.Empty,
                Array.Empty<RegistryCarrierReport>(),
                specViolations,
                Array.Empty<WaiverUsage>());
        }

        var rootFull = Path.GetFullPath(spec.Root);
        var violations = new List<LevelingViolation>();
        var carrierReports = new List<RegistryCarrierReport>();

        var waiverStates = spec.Carriers
            .SelectMany(c => c.EffectiveWaivers)
            .Select(w => new WaiverState(w))
            .ToList();

        var declared = new Dictionary<string, RegistryCarrier>(StringComparer.Ordinal);
        foreach (var carrier in spec.Carriers)
        {
            declared[carrier.Id] = carrier;
        }

        var inputsByCarrier = new Dictionary<string, RegistryCarrierInput>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            if (input is null)
            {
                violations.Add(CarrierSetIssue(spec, "(null)", "实测输入为 null"));
                continue;
            }

            if (string.IsNullOrWhiteSpace(input.CarrierId))
            {
                violations.Add(CarrierSetIssue(spec, "(blank)", "实测输入缺 CarrierId"));
                continue;
            }

            if (!inputsByCarrier.TryAdd(input.CarrierId, input))
            {
                violations.Add(CarrierSetIssue(spec, input.CarrierId, $"载体 '{input.CarrierId}' 的实测面重复提供：一次求差只能有一个实际集"));
            }
        }

        foreach (var id in inputsByCarrier.Keys)
        {
            if (!declared.ContainsKey(id))
            {
                violations.Add(CarrierSetIssue(spec, id, $"实测面提供了未声明的载体 '{id}'：登记必须先声明载体与范围"));
            }
        }

        var externalRequirements = ReadExternalRegistries(spec, rootFull, readers ?? DefaultReaders, violations);

        foreach (var carrier in spec.Carriers)
        {
            var local = new List<LevelingViolation>();
            if (!inputsByCarrier.TryGetValue(carrier.Id, out var input) || input.Actual is null)
            {
                local.Add(CarrierSetIssue(spec, carrier.Id, $"载体 '{carrier.Id}' 未提供实测面：声明了载体却没有实际集，不能视为通过"));
                violations.AddRange(local);
                carrierReports.Add(new RegistryCarrierReport(carrier.Id, 0, 0, 0, 0, local));
                continue;
            }

            var evidence = input.Actual;
            var entries = evidence.Entries ?? Array.Empty<RegistryEntry>();
            var requiredByKey = MergeRequirements(carrier, input, externalRequirements, local);

            ValidateScope(carrier, spec, rootFull, evidence, entries, requiredByKey.Count, local);

            var actualKeys = CollectActual(carrier, entries, local);
            var gapCount = EvaluateGaps(carrier, requiredByKey, actualKeys, waiverStates, local);
            var orphanCount = EvaluateOrphans(carrier, requiredByKey, entries, local);

            violations.AddRange(local);
            carrierReports.Add(new RegistryCarrierReport(
                carrier.Id,
                requiredByKey.Count,
                actualKeys.Count,
                gapCount,
                orphanCount,
                local));
        }

        var usage = waiverStates.Select(ToUsage).ToArray();
        return new RegistryClosureReport(spec.Schema, carrierReports, violations, usage);
    }

    private static Dictionary<string, List<RegistryRequirement>> ReadExternalRegistries(
        RegistrySpec spec,
        string rootFull,
        IReadOnlyDictionary<RegistryExternalFormat, IExternalKeyReader> readers,
        List<LevelingViolation> violations)
    {
        var result = new Dictionary<string, List<RegistryRequirement>>(StringComparer.Ordinal);
        foreach (var external in spec.ExternalRegistries)
        {
            var reader = readers.TryGetValue(external.Format, out var found)
                ? found
                : throw new InvalidOperationException($"外部登记表 '{external.Id}' 的格式 {external.Format} 没有续读器");

            var path = Path.IsPathRooted(external.File)
                ? Path.GetFullPath(external.File)
                : Path.GetFullPath(Path.Combine(rootFull, external.File));

            try
            {
                var keys = reader.ReadKeys(path, external.Key, external.Origin ?? external.Id);
                if (!result.TryGetValue(external.CarrierId, out var list))
                {
                    list = new List<RegistryRequirement>();
                    result[external.CarrierId] = list;
                }

                foreach (var key in keys)
                {
                    list.Add(new RegistryRequirement(key, path, 0, $"external:{external.Id}"));
                }
            }
            catch (Exception ex) when (ex is IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or FormatException
                or ArgumentException)
            {
                violations.Add(new LevelingViolation(
                    LevelingCodes.RegistryExternalUnreadable,
                    LevelingViolationKind.RegistryExternalUnreadable,
                    LevelingSeverity.Error,
                    external.Id,
                    path,
                    0,
                    $"外部登记表不可续读：{ex.Message}",
                    null,
                    external.CarrierId));
            }
        }

        return result;
    }

    private static Dictionary<string, RegistryRequirement> MergeRequirements(
        RegistryCarrier carrier,
        RegistryCarrierInput input,
        IReadOnlyDictionary<string, List<RegistryRequirement>> externalRequirements,
        List<LevelingViolation> sink)
    {
        var merged = new Dictionary<string, RegistryRequirement>(carrier.Comparer);

        foreach (var requirement in input.Required ?? Array.Empty<RegistryRequirement>())
        {
            if (requirement is null || string.IsNullOrWhiteSpace(requirement.Key))
            {
                sink.Add(SpecIssue(carrier, "required", "必需项含空键"));
                continue;
            }

            if (!merged.TryAdd(requirement.Key, requirement))
            {
                sink.Add(SpecIssue(carrier, requirement.Key, $"必需集重复：'{requirement.Key}'（同一键被声明两次）"));
            }
        }

        if (externalRequirements.TryGetValue(carrier.Id, out var external))
        {
            foreach (var requirement in external)
            {
                if (!merged.TryAdd(requirement.Key, requirement))
                {
                    sink.Add(SpecIssue(carrier, requirement.Key, $"外部登记表与必需集重复：'{requirement.Key}'"));
                }
            }
        }

        return merged;
    }

    private static HashSet<string> CollectActual(
        RegistryCarrier carrier,
        IReadOnlyList<RegistryEntry> entries,
        List<LevelingViolation> sink)
    {
        var keys = new HashSet<string>(carrier.Comparer);
        var reported = new HashSet<string>(carrier.Comparer);

        foreach (var entry in entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Key))
            {
                sink.Add(SpecIssue(carrier, "actual", "实际集含空键"));
                continue;
            }

            if (keys.Add(entry.Key) || !reported.Add(entry.Key))
            {
                continue;
            }

            var first = entries.FirstOrDefault(e => e is not null && carrier.Comparer.Equals(e.Key, entry.Key));
            sink.Add(new LevelingViolation(
                LevelingCodes.RegistryDuplicate,
                LevelingViolationKind.RegistryDuplicate,
                LevelingSeverity.Error,
                entry.Key,
                first?.File ?? entry.File,
                first?.Line ?? entry.Line,
                $"同一键在实际集中出现多次：'{entry.Key}'（载体 {carrier.Id}）",
                null,
                carrier.Id));
        }

        return keys;
    }

    private static int EvaluateGaps(
        RegistryCarrier carrier,
        Dictionary<string, RegistryRequirement> requiredByKey,
        HashSet<string> actualKeys,
        List<WaiverState> waiverStates,
        List<LevelingViolation> sink)
    {
        if (carrier.Mode == RegistryClosureMode.Vocabulary)
        {
            return 0;
        }

        var gaps = 0;
        foreach (var pair in requiredByKey)
        {
            if (actualKeys.Contains(pair.Key))
            {
                continue;
            }

            var requirement = pair.Value;
            if (TryConsumeWaiver(waiverStates, carrier, pair.Key, out var state))
            {
                var waiver = state.Waiver;
                sink.Add(new LevelingViolation(
                    LevelingCodes.WaiverApplied,
                    LevelingViolationKind.WaiverApplied,
                    LevelingSeverity.Warning,
                    waiver.CarrierId,
                    requirement.File,
                    requirement.Line,
                    $"缺口被豁免：'{pair.Key}' 未登记（载体 {carrier.Id}；模式 '{waiver.KeyPattern}'）；理由：{waiver.Reason}；用量 {state.Used}/{DescribeMax(waiver.MaxUses)}，剩余 {DescribeRemaining(state)}",
                    null,
                    carrier.Id));
                continue;
            }

            gaps++;
            var basis = string.IsNullOrWhiteSpace(requirement.Reason) ? string.Empty : $"；依据 {requirement.Reason}";
            sink.Add(new LevelingViolation(
                LevelingCodes.RegistryGap,
                LevelingViolationKind.RegistryGap,
                LevelingSeverity.Error,
                pair.Key,
                requirement.File,
                requirement.Line,
                $"必需项未登记：'{pair.Key}'（载体 {carrier.Id}；范围 {carrier.Scope.Id}@{carrier.Scope.Root}{basis}）",
                null,
                carrier.Id));
        }

        return gaps;
    }

    private static int EvaluateOrphans(
        RegistryCarrier carrier,
        Dictionary<string, RegistryRequirement> requiredByKey,
        IReadOnlyList<RegistryEntry> entries,
        List<LevelingViolation> sink)
    {
        if (carrier.Mode == RegistryClosureMode.RequiredOnly)
        {
            return 0;
        }

        var severity = carrier.Mode == RegistryClosureMode.Audit
            ? LevelingSeverity.Warning
            : LevelingSeverity.Error;

        var orphans = 0;
        foreach (var entry in entries
                     .Where(e => e is not null && !string.IsNullOrWhiteSpace(e.Key))
                     .GroupBy(e => e.Key, carrier.Comparer)
                     .Select(g => g.First()))
        {
            if (requiredByKey.ContainsKey(entry.Key))
            {
                continue;
            }

            orphans++;
            sink.Add(new LevelingViolation(
                LevelingCodes.RegistryOrphan,
                LevelingViolationKind.RegistryOrphan,
                severity,
                entry.Key,
                entry.File,
                entry.Line,
                $"实际存在但声明未要求：'{entry.Key}'（载体 {carrier.Id}；模式 {carrier.Mode}）",
                null,
                carrier.Id));
        }

        return orphans;
    }

    private static void ValidateScope(
        RegistryCarrier carrier,
        RegistrySpec spec,
        string rootFull,
        CoverageEvidence evidence,
        IReadOnlyList<RegistryEntry> entries,
        int requiredCount,
        List<LevelingViolation> sink)
    {
        var scope = carrier.Scope;
        var origin = scope.Origin ?? spec.Origin ?? carrier.Origin;

        void Invalid(string detail) => sink.Add(new LevelingViolation(
            LevelingCodes.RegistryScopeInvalid,
            LevelingViolationKind.RegistryScopeInvalid,
            LevelingSeverity.Error,
            scope.Id,
            origin,
            0,
            detail,
            null,
            carrier.Id));

        void Unwitnessed() => sink.Add(new LevelingViolation(
            LevelingCodes.RegistryScopeUnwitnessed,
            LevelingViolationKind.RegistryScopeUnwitnessed,
            LevelingSeverity.Warning,
            scope.Id,
            origin,
            0,
            $"范围 '{scope.Id}' 无见证（ExpectedMinimum/WitnessKeys 皆空）：实例移出范围后不可见（可被移动绕过）",
            null,
            carrier.Id));

        if (!evidence.ScopeHonored)
        {
            Invalid($"载体 '{carrier.Id}' 声明未按范围 '{scope.Id}' 枚举（ScopeHonored=false）：实际集不能作为范围依据");
        }

        if (!string.IsNullOrWhiteSpace(evidence.ObservedScope))
        {
            var declaredRoot = LevelPath.Normalize(scope.Root);
            var observedRoot = LevelPath.Normalize(evidence.ObservedScope!);
            if (!string.Equals(declaredRoot, observedRoot, PathComparison))
            {
                Invalid($"载体实际枚举范围与声明不一致：声明 '{scope.Root}'，实测 '{evidence.ObservedScope}'（换一个扫描根即可绕过覆盖范围）");
            }
        }

        var keys = new HashSet<string>(carrier.Comparer);
        foreach (var entry in entries)
        {
            if (entry is not null && !string.IsNullOrWhiteSpace(entry.Key))
            {
                keys.Add(entry.Key);
            }
        }

        var witnessKeys = scope.EffectiveWitnessKeys;
        if (witnessKeys.Count > 0)
        {
            var missing = witnessKeys.Where(w => !keys.Contains(w)).ToArray();
            if (missing.Length > 0)
            {
                Invalid($"范围见证缺失：{string.Join(", ", missing)}（见证键已不在范围内 ⇒ 实例被移出范围）");
            }
        }

        if (entries.Count == 0 && requiredCount > 0)
        {
            Invalid($"范围 '{scope.Id}' 产出 0 实例而必需集非空（{requiredCount} 项）：空范围不得冒充通过");
        }

        if (scope.Kind == ScopeKind.Logical)
        {
            if (!scope.HasWitness)
            {
                Unwitnessed();
            }

            return;
        }

        var canonical = LevelPath.Canonical(scope.Root, rootFull);
        var full = Path.GetFullPath(canonical, rootFull);
        var relative = Path.GetRelativePath(rootFull, full);
        var outside = relative == ".."
            || relative.StartsWith("../", StringComparison.Ordinal)
            || relative.StartsWith("..\\", StringComparison.Ordinal)
            || Path.IsPathRooted(relative);

        if (outside)
        {
            Invalid($"范围根逃出声明锚点：'{scope.Root}' → '{full}'（锚点 {spec.Root}）；移动扫描根即可绕过");
            return;
        }

        var exists = scope.Kind == ScopeKind.Directory ? Directory.Exists(full) : File.Exists(full);
        if (!exists)
        {
            Invalid($"范围根不存在：'{scope.Root}'（载体 {carrier.Id}；判据无标的 ⇒ 拒绝假绿）");
            return;
        }

        if (scope.ExpectedMinimum is int minimum && entries.Count < minimum)
        {
            Invalid($"范围见证不足：期望至少 {minimum} 个实例，实际 {entries.Count}（实例被移出或范围被缩小）");
        }

        if (!scope.HasWitness)
        {
            Unwitnessed();
        }
    }

    private static bool TryConsumeWaiver(
        List<WaiverState> states,
        RegistryCarrier carrier,
        string key,
        out WaiverState state)
    {
        foreach (var candidate in states)
        {
            if (!string.Equals(candidate.Waiver.CarrierId, carrier.Id, StringComparison.Ordinal))
            {
                continue;
            }

            if (candidate.Remaining <= 0)
            {
                continue;
            }

            if (!RegistryKeyPattern.Matches(candidate.Waiver.KeyPattern, key, carrier.Comparison))
            {
                continue;
            }

            candidate.Used++;
            state = candidate;
            return true;
        }

        state = null!;
        return false;
    }

    private static WaiverUsage ToUsage(WaiverState state)
        => new(
            state.Waiver.CarrierId,
            state.Waiver.CarrierId,
            state.Waiver.KeyPattern,
            state.Used,
            state.Waiver.MaxUses,
            state.Remaining,
            state.Exhausted);

    private static string DescribeMax(int maxUses)
        => maxUses == RegistryWaiver.Unlimited ? "不限" : maxUses.ToString();

    private static string DescribeRemaining(WaiverState state)
        => state.Remaining == int.MaxValue ? "不限" : state.Remaining.ToString();

    private static LevelingViolation CarrierSetIssue(RegistrySpec spec, string carrierId, string detail)
        => new(
            LevelingCodes.RegistryScopeInvalid,
            LevelingViolationKind.RegistryScopeInvalid,
            LevelingSeverity.Error,
            carrierId,
            spec.Origin,
            0,
            detail,
            null,
            string.IsNullOrWhiteSpace(carrierId) ? null : carrierId);

    private static LevelingViolation SpecIssue(RegistryCarrier carrier, string ruleId, string detail)
        => new(
            LevelingCodes.RegistrySpecInvalid,
            LevelingViolationKind.RegistrySpecInvalid,
            LevelingSeverity.Error,
            ruleId,
            carrier.Origin,
            0,
            detail,
            null,
            carrier.Id);

    private sealed class WaiverState
    {
        public WaiverState(RegistryWaiver waiver) => Waiver = waiver;

        public RegistryWaiver Waiver { get; }

        public int Used { get; set; }

        public int Remaining => Waiver.MaxUses == RegistryWaiver.Unlimited
            ? int.MaxValue
            : Math.Max(0, Waiver.MaxUses - Used);

        public bool Exhausted => Waiver.MaxUses != RegistryWaiver.Unlimited && Used >= Waiver.MaxUses;
    }
}

/// <summary>载体键模式匹配：<c>*</c> 任意长度、<c>?</c> 单字符；无通配符 = 精确键（不是前缀）。</summary>
internal static class RegistryKeyPattern
{
    public static bool Matches(string pattern, string key, RegistryKeyComparison comparison)
    {
        if (pattern == "*")
        {
            return true;
        }

        int p = 0, k = 0, star = -1, mark = 0;
        while (k < key.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || CharEquals(pattern[p], key[k], comparison)))
            {
                p++;
                k++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = k;
            }
            else if (star >= 0)
            {
                p = star + 1;
                k = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }

    private static bool CharEquals(char left, char right, RegistryKeyComparison comparison)
        => comparison == RegistryKeyComparison.OrdinalIgnoreCase
            ? char.ToUpperInvariant(left) == char.ToUpperInvariant(right)
            : left == right;
}
