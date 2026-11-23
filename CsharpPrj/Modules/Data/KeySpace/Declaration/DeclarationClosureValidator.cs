using System;
using System.Collections.Generic;
using System.Linq;
using Modules.KeySpace.Contract;
using Modules.KeySpace.Diagnostics;

namespace Modules.Declaration;

/// <summary>
/// 声明→绑定闭合判据（唯一实现，R1/R2/R3）。
/// <para>R1-a 函数必须已注册；R1-c 声明端口必须 ⊆ 实现产出键；R2 注册未声明 = 孤儿实现。</para>
/// </summary>
public static class DeclarationClosureValidator
{
    /// <summary>R1：声明 → 实现（无悬空）。判据委托 <see cref="KeyContractClosure"/>（R1/R3 子集）。</summary>
    public static IReadOnlyList<DeclarationViolation> Verify(
        DeclarationCatalog catalog, ImplementationCatalog impl)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(impl);

        var definitions = new List<KeyDefinition>();
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(KeySpaceId space, string? key, string declarationId)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            var identity = space + "/" + key.Trim();
            if (!seen.Add(identity)) return;
            owners[identity] = declarationId;
            definitions.Add(new KeyDefinition(space, key, declarationId));
        }

        foreach (var node in catalog.Nodes)
        {
            Add(KeySpaceId.FunctionName, node.Function, node.NodeKey);
            foreach (var port in node.Outports) Add(KeySpaceId.PortName, port, node.NodeKey);
        }

        foreach (var step in catalog.Steps) Add(KeySpaceId.FunctionName, step.Function, step.StepKey);

        var contractCatalog = KeyContractCatalog.From(catalog.SourceFingerprint, definitions);

        var declaredFunction = new List<string>();
        var declaredPort = new List<string>();
        foreach (var definition in definitions)
        {
            if (definition.Space == KeySpaceId.FunctionName) declaredFunction.Add(definition.Key);
            else if (definition.Space == KeySpaceId.PortName) declaredPort.Add(definition.Key);
        }

        var implementedPort = new List<string>();
        foreach (var function in impl.RegisteredFunctions)
        {
            foreach (var signature in impl.Index.Signatures(function))
            {
                implementedPort.AddRange(signature.Produced);
            }
        }

        var declaredFace = new KeyFaceSnapshot(ClosureFace.Declared,
            new Dictionary<KeySpaceId, IReadOnlyCollection<string>>
            {
                [KeySpaceId.FunctionName] = declaredFunction,
                [KeySpaceId.PortName] = declaredPort,
            });

        var implementedFace = new KeyFaceSnapshot(ClosureFace.Implemented,
            new Dictionary<KeySpaceId, IReadOnlyCollection<string>>
            {
                [KeySpaceId.FunctionName] = impl.RegisteredFunctions,
                [KeySpaceId.PortName] = implementedPort,
            });

        var evidence = new KeyContractEvidence(
            new[] { declaredFace, implementedFace },
            signatures: impl.Index);

        var verification = KeyContractClosure.Verify(
            contractCatalog, evidence, KeyContractChecks.R1 | KeyContractChecks.R3);

        var violations = new List<DeclarationViolation>();
        foreach (var violation in verification.Violations)
        {
            var space = violation.Space ?? KeySpaceId.FunctionName;
            var identity = space + "/" + violation.Key;
            var declarationId = owners.TryGetValue(identity, out var owner) ? owner : violation.Key;
            var code = space == KeySpaceId.FunctionName
                ? KeyReasonCodes.DeclUnbound
                : KeyReasonCodes.DeclUnboundPort;
            violations.Add(new DeclarationViolation(code, violation.Detail, declarationId, violation.Key));
        }

        return violations;
    }

    /// <summary>R2：实现 → 声明（无孤儿）。豁免集由调用方声明（内置函数/工具面），禁调用点自评。</summary>
    public static IReadOnlyList<DeclarationViolation> VerifyOrphans(
        DeclarationCatalog catalog,
        ImplementationCatalog impl,
        IReadOnlyCollection<string>? exemptions = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(impl);

        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in catalog.Nodes) declared.Add(node.Function);
        foreach (var step in catalog.Steps) declared.Add(step.Function);

        var exempt = new HashSet<string>(StringComparer.Ordinal);
        if (exemptions != null)
        {
            foreach (var name in exemptions)
            {
                if (!string.IsNullOrWhiteSpace(name)) exempt.Add(name.Trim());
            }
        }

        return impl.RegisteredFunctions
            .Where(name => !declared.Contains(name) && !exempt.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => new DeclarationViolation(
                KeyReasonCodes.DeclOrphanImpl,
                $"impl={name}",
                name,
                name))
            .ToArray();
    }

    /// <summary>R3：指纹对齐（声明源指纹 = 清单指纹）。</summary>
    public static DeclarationViolation? VerifyFingerprint(string sourceFingerprint, BindingManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (string.IsNullOrWhiteSpace(sourceFingerprint) || !manifest.IsFrozen) return null;
        if (string.Equals(sourceFingerprint, manifest.Fingerprint, StringComparison.Ordinal)) return null;

        return new DeclarationViolation(
            KeyReasonCodes.DeclFingerprintMismatch,
            $"expected={manifest.Fingerprint}, actual={sourceFingerprint}",
            manifest.Fingerprint,
            null);
    }

    /// <summary>
    /// 声明绑定姿态裁决（**只看违规**）：Report ⇒ 返回清单不抛；Throw ⇒ 有违规即抛（fail-fast）。
    /// <para>与 <see cref="KeyContractClosure.Enforce"/> 的失败面不同（后者把 ⊥ 不可判定也算失败）：
    /// 本方法入参是已裁决的违规清单（不含 ⊥ 通道），故不判不可判定。两者不得同名同义，
    /// 免得「严/宽」两套口径共用一个名字（同名不同边界 = 判据漂移源）。</para>
    /// </summary>
    public static IReadOnlyList<DeclarationViolation> EnforceViolations(
        IReadOnlyList<DeclarationViolation> violations, ClosureStrictness strictness, string scope)
    {
        ArgumentNullException.ThrowIfNull(violations);
        if (strictness == ClosureStrictness.Throw && violations.Count > 0)
        {
            throw new InvalidOperationException(
                $"声明未闭合（{scope}）：{string.Join(" | ", violations.Select(v => $"{v.Code}:{v.Detail}"))}");
        }

        return violations;
    }
}
