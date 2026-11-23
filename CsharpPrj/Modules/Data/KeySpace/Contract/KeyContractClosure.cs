using System;
using System.Collections.Generic;
using System.Linq;
using Modules.Declaration;
using Modules.KeySpace.Diagnostics;

namespace Modules.KeySpace.Contract;

/// <summary>
/// 键契约闭合（KCC）：R1–R6 的唯一判据实现（装配期与门禁期共用同一份集合运算）。
/// <para>判据载体 = 集合运算（声明 / 实现 / 渲染 / 判据 / 消费），不读执行者叙述。</para>
/// <para>面或补充证据缺失 ⇒ 该条判据进 Undecidable（⊥），既不算 pass 也不算违规。</para>
/// <para>边界：PS 门禁 <c>Check-DeclarationClosure.ps1</c> 的 DC1/DC2 与运行期 <c>PortPresenceRule</c>
/// 仍是各自相位的独立判据（相位不同，不是重复实现）；静态集合运算本类为准。</para>
/// </summary>
public static class KeyContractClosure
{
    public static KeyContractVerification Verify(KeyContractCatalog catalog, KeyContractEvidence evidence)
        => Verify(catalog, evidence, KeyContractChecks.All);

    /// <summary>按需启用判据子集（未启用的判据既不产违规，也不产不可判定）。</summary>
    public static KeyContractVerification Verify(
        KeyContractCatalog catalog,
        KeyContractEvidence evidence,
        KeyContractChecks checks)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(evidence);

        var violations = new List<KeyContractViolation>();
        var undecidable = new List<KeyContractUndecidable>();

        var declared = evidence.Face(ClosureFace.Declared);
        if (declared is null)
        {
            if (checks != KeyContractChecks.None)
            {
                undecidable.Add(new KeyContractUndecidable(
                    KeyReasonCodes.FaceUndecidable,
                    null,
                    "未提供 Declared 面：键契约不可判定"));
            }

            return Build(violations, undecidable);
        }

        if (checks.HasFlag(KeyContractChecks.R1)) VerifyOwners(catalog, declared, violations);
        if (checks.HasFlag(KeyContractChecks.R2))
            VerifyRendered(declared, evidence.Face(ClosureFace.Rendered), violations, undecidable);
        if (checks.HasFlag(KeyContractChecks.R3))
            VerifyImplemented(declared, evidence.Face(ClosureFace.Implemented), violations, undecidable);
        if (checks.HasFlag(KeyContractChecks.R4))
            VerifyDuplicateImplementation(evidence.Signatures, violations, undecidable);
        if (checks.HasFlag(KeyContractChecks.R5))
            VerifyCriteria(declared, evidence.Face(ClosureFace.Verified), evidence.JudgedCriteria, violations, undecidable);
        if (checks.HasFlag(KeyContractChecks.R6))
            VerifyConsumers(evidence.Face(ClosureFace.Implemented), evidence.Consumers, violations, undecidable);

        return Build(violations, undecidable);
    }

    /// <summary>R4 窄入口：同名多签名（注册面冻结时调用；不依赖 <see cref="KeyContractCatalog"/>）。</summary>
    public static IReadOnlyList<KeyContractViolation> VerifyDuplicates(ImplementationKeyIndex signatures)
    {
        ArgumentNullException.ThrowIfNull(signatures);

        var violations = new List<KeyContractViolation>();
        var undecidable = new List<KeyContractUndecidable>();
        VerifyDuplicateImplementation(signatures, violations, undecidable);
        return Build(violations, undecidable).Violations;
    }

    public static KeyContractVerification Verify(
        KeyContractCatalog catalog,
        KeyContractEvidence evidence,
        ClosureStrictness strictness,
        string scope)
        => Enforce(Verify(catalog, evidence), strictness, scope);

    /// <summary>姿态裁决：Throw ⇒ 违规或不可判定即抛（fail-fast）；Report ⇒ 原样返回清单。</summary>
    public static KeyContractVerification Enforce(
        KeyContractVerification verification,
        ClosureStrictness strictness,
        string scope)
    {
        ArgumentNullException.ThrowIfNull(verification);
        if (strictness != ClosureStrictness.Throw) return verification;
        if (verification.Violations.Count == 0 && verification.Undecidable.Count == 0) return verification;

        var parts = new List<string>();
        foreach (var violation in verification.Violations)
        {
            parts.Add($"{violation.Code}:{violation.Space}/{violation.Key}");
        }

        foreach (var item in verification.Undecidable)
        {
            parts.Add($"{item.Code}:{item.Detail}");
        }

        throw new InvalidOperationException($"键契约未闭合（{scope}）：{string.Join(" | ", parts)}");
    }

    private static void VerifyOwners(
        KeyContractCatalog catalog,
        KeyFaceSnapshot declared,
        List<KeyContractViolation> violations)
    {
        foreach (var definition in catalog.Definitions)
        {
            if (string.IsNullOrWhiteSpace(definition.Owner))
            {
                violations.Add(new KeyContractViolation(
                    KeyReasonCodes.FaceDeclaredMissing,
                    definition.Space,
                    definition.Key,
                    "Declared 键缺 Owner"));
            }
        }

        foreach (var space in declared.Spaces)
        {
            foreach (var key in declared.KeysOf(space))
            {
                if (catalog.Contains(space, key)) continue;

                violations.Add(new KeyContractViolation(
                    KeyReasonCodes.FaceDeclaredMissing,
                    space,
                    key,
                    "Declared 面出现未声明键（无 Owner 可判）"));
            }
        }
    }

    private static void VerifyRendered(
        KeyFaceSnapshot declared,
        KeyFaceSnapshot? rendered,
        List<KeyContractViolation> violations,
        List<KeyContractUndecidable> undecidable)
    {
        if (rendered is null)
        {
            undecidable.Add(new KeyContractUndecidable(
                KeyReasonCodes.FaceUndecidable, null, "未提供 Rendered 面：R2 不可判定"));
            return;
        }

        foreach (var space in rendered.Spaces)
        {
            var declaredKeys = ToSet(declared.KeysOf(space));
            foreach (var key in rendered.KeysOf(space))
            {
                if (declaredKeys.Contains(key)) continue;

                violations.Add(new KeyContractViolation(
                    KeyReasonCodes.FaceRenderedUnresolved,
                    space,
                    key,
                    "Rendered 键不在 Declared 面"));
            }
        }
    }

    private static void VerifyImplemented(
        KeyFaceSnapshot declared,
        KeyFaceSnapshot? implemented,
        List<KeyContractViolation> violations,
        List<KeyContractUndecidable> undecidable)
    {
        if (implemented is null)
        {
            undecidable.Add(new KeyContractUndecidable(
                KeyReasonCodes.FaceUndecidable, null, "未提供 Implemented 面：R3 不可判定"));
            return;
        }

        foreach (var space in declared.Spaces)
        {
            var implementedKeys = ToSet(implemented.KeysOf(space));
            foreach (var key in declared.KeysOf(space))
            {
                if (implementedKeys.Contains(key)) continue;

                violations.Add(new KeyContractViolation(
                    KeyReasonCodes.FaceImplementedMissing,
                    space,
                    key,
                    "Declared 键无实现"));
            }
        }
    }

    private static void VerifyDuplicateImplementation(
        ImplementationKeyIndex? signatures,
        List<KeyContractViolation> violations,
        List<KeyContractUndecidable> undecidable)
    {
        if (signatures is null)
        {
            undecidable.Add(new KeyContractUndecidable(
                KeyReasonCodes.FaceUndecidable, null, "未提供实现签名索引：R4 不可判定"));
            return;
        }

        foreach (var function in signatures.Functions.OrderBy(name => name, StringComparer.Ordinal))
        {
            if (!signatures.HasConflict(function, out var distinct)) continue;

            var scopes = string.Join(",", signatures.Signatures(function)
                .Select(signature => signature.Scope)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(scope => scope, StringComparer.Ordinal));

            violations.Add(new KeyContractViolation(
                KeyReasonCodes.DeclDuplicateImpl,
                KeySpaceId.FunctionName,
                function,
                $"同名多签名 count={distinct.Count} scopes=[{scopes}]"));
        }
    }

    private static void VerifyCriteria(
        KeyFaceSnapshot declared,
        KeyFaceSnapshot? verified,
        IReadOnlyCollection<string>? judged,
        List<KeyContractViolation> violations,
        List<KeyContractUndecidable> undecidable)
    {
        if (verified is null)
        {
            undecidable.Add(new KeyContractUndecidable(
                KeyReasonCodes.FaceUndecidable, null, "未提供 Verified 面：R5 不可判定"));
            return;
        }

        if (judged is null)
        {
            undecidable.Add(new KeyContractUndecidable(
                KeyReasonCodes.FaceUndecidable, null, "未提供 Judged 判据集：R5 不可判定"));
            return;
        }

        foreach (var space in declared.Spaces)
        {
            if (declared.KeysOf(space).Count == 0) continue;
            if (verified.KeysOf(space).Count > 0) continue;

            violations.Add(new KeyContractViolation(
                KeyReasonCodes.FaceVerifiedMissing,
                space,
                space.ToString(),
                "非空空间无 Verified 判据覆盖"));
        }

        var verifiedAll = new HashSet<string>(StringComparer.Ordinal);
        foreach (var space in verified.Spaces)
        {
            foreach (var key in verified.KeysOf(space)) verifiedAll.Add(key);
        }

        foreach (var criterion in judged.OrderBy(name => name, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(criterion)) continue;
            if (verifiedAll.Contains(criterion)) continue;

            violations.Add(new KeyContractViolation(
                KeyReasonCodes.FaceVerifiedMissing,
                null,
                criterion,
                "判据未在 Verified 面登记"));
        }
    }

    private static void VerifyConsumers(
        KeyFaceSnapshot? implemented,
        IReadOnlyDictionary<KeySpaceId, IReadOnlyCollection<string>>? consumers,
        List<KeyContractViolation> violations,
        List<KeyContractUndecidable> undecidable)
    {
        if (implemented is null)
        {
            undecidable.Add(new KeyContractUndecidable(
                KeyReasonCodes.FaceUndecidable, null, "未提供 Implemented 面：R6 不可判定"));
            return;
        }

        if (consumers is null)
        {
            undecidable.Add(new KeyContractUndecidable(
                KeyReasonCodes.FaceUndecidable, null, "未提供 Consumers 证据：R6 不可判定"));
            return;
        }

        foreach (var space in implemented.Spaces)
        {
            var consumed = consumers.TryGetValue(space, out var found)
                ? ToSet(found)
                : new HashSet<string>(StringComparer.Ordinal);

            foreach (var key in implemented.KeysOf(space))
            {
                if (consumed.Contains(key)) continue;

                violations.Add(new KeyContractViolation(
                    KeyReasonCodes.FaceUnused,
                    space,
                    key,
                    "Implemented 键无逻辑/状态消费点"));
            }
        }
    }

    private static KeyContractVerification Build(
        List<KeyContractViolation> violations,
        List<KeyContractUndecidable> undecidable)
    {
        var orderedViolations = violations
            .OrderBy(violation => violation.Code, StringComparer.Ordinal)
            .ThenBy(violation => violation.Space.HasValue ? (int)violation.Space.Value : -1)
            .ThenBy(violation => violation.Key, StringComparer.Ordinal)
            .ToArray();

        var orderedUndecidable = undecidable
            .OrderBy(item => item.Code, StringComparer.Ordinal)
            .ThenBy(item => item.Space.HasValue ? (int)item.Space.Value : -1)
            .ThenBy(item => item.Detail, StringComparer.Ordinal)
            .ToArray();

        return new KeyContractVerification(orderedViolations, orderedUndecidable);
    }

    private static HashSet<string> ToSet(IReadOnlyCollection<string> keys)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (!string.IsNullOrWhiteSpace(key)) set.Add(key.Trim());
        }

        return set;
    }
}
