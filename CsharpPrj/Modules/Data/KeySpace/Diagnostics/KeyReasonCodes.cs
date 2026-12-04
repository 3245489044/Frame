using System.Collections.Generic;
using System.Reflection;
using Modules.KeySpace.Abstractions;
using Modules.KeySpace.Model;

namespace Modules.KeySpace.Diagnostics;

/// <summary>
/// 诊断码受控词表（单源）。新增码必须先在此登记（门禁 KS6）。
/// </summary>
public static class KeyReasonCodes
{
    public const string Blank = "key.blank";
    public const string Unparsable = "key.unparsable";
    public const string FamilyUnresolved = "key.family-unresolved";
    public const string FamilyAmbiguous = "key.family-ambiguous";
    public const string NotDeclared = "key.not-declared";
    public const string SetSelfOnly = "key.set-self-only";
    public const string SetEmpty = "key.set-empty";
    public const string SetCap = "key.set-cap";
    public const string RequiredMissing = "port.required-missing";
    public const string DeclaredMissing = "port.declared-missing";
    public const string WriteConflict = "key.write-conflict";
    public const string ProvisionUnattached = "key.set-provision-unattached";
    public const string ProvisionFailed = "key.set-provision-failed";

    // ---- 表示面（构造/解析/归一）----
    public const string SurfaceMismatch = "key.surface-mismatch";
    public const string EmptyIdentity = "key.empty-identity";
    public const string LegacyForm = "key.legacy-form";

    // ---- 解析内核（KPK1：候选排序/歧义/轴约束/作用域）----
    public const string ParseTrailingDot = "key.parse-trailing-dot";
    public const string ParseUnmatched = "key.parse-unmatched";
    public const string ParseAmbiguous = "key.parse-ambiguous";
    public const string AxisInvalid = "key.axis-invalid";
    public const string AxisMissing = "key.axis-missing";
    public const string ScopeMismatch = "key.scope-mismatch";

    // ---- 固有函数层（KeyOps / 键一致性门）----
    public const string OpsHostMissing = "key.ops.host-missing";

    // ---- 键面投影（GP-1：唯一入口）----
    public const string ProjectionHostMissing = "key.projection-unattached";
    public const string AxisNotInFamily = "key.axis-not-in-family";
    public const string PrefixSourceInvalid = "key.prefix.source-invalid";
    public const string IdentityValueMismatch = "key.identity-value-mismatch";
    public const string IdentityAxisUnknown = "key.identity-axis-unknown";
    public const string FamilyMismatch = "key.family-mismatch";

    // ---- 声明→绑定闭合（R1/R2/R3，fail-fast 结构码）----
    public const string DeclStoreMissing = "decl.store-missing";
    public const string DeclFingerprintMismatch = "decl.fingerprint-mismatch";
    public const string DeclUnbound = "decl.unbound";
    public const string DeclUnboundPort = "decl.unbound-port";
    public const string DeclOrphanImpl = "decl.orphan-impl";

    // ---- 运行期执行契约（E1–E5）----
    public const string ExecStepMissing = "exec.step-missing";
    public const string ExecPortMissing = "exec.port-missing";
    public const string ExecUndeclaredInport = "exec.undeclared-inport";
    public const string ExecUndeclaredOutport = "exec.undeclared-outport";
    public const string ExecDriverConflict = "exec.driver-conflict";
    // ---- 运行期执行契约补齐（F1/D8：失败码全表单源）----
    public const string ExecBindFailed = "exec.bind-failed";
    public const string ExecFunctionMissing = "exec.function-missing";
    public const string ExecExecutionFailure = "exec.execution-failure";
    // 领域拒绝（单失败面）：函数以结构拒绝表达业务失败，不得再被投影成 exec.port-missing。
    public const string ExecDomainRejected = "exec.domain-rejected";
    public const string RoundCriterionUnmet = "round.criterion-unmet";
    public const string SeedCarrierMissing = "seed.carrier-missing";
    public const string SeedPortUncovered = "seed.port-uncovered";
    public const string GuardEmptyInput = "guard.empty-input";
    // 提示词前置失败（B2 一等化）：提示词端口缺失不再借 exec.port-missing 归因。
    public const string PromptMissing = "prompt.missing";

    // ---- 运行身份（R0）：身份缺失为一等失败码，不再以空作用域继续（ERR-01 / SR-04）----
    public const string IdentityMissing = "round.identity-missing";

    // ---- 种子单源（S1–S5）----
    public const string SeedEmptyInput = "seed.empty-input";
    public const string SeedSourceMissing = "seed.source-missing";
    public const string StateRootSplit = "state.root-split";

    // ---- 键契约闭合（KCC，R1–R6）----
    public const string FaceDeclaredMissing = "face.declared-missing";
    public const string FaceRenderedUnresolved = "face.rendered-unresolved";
    public const string FaceImplementedMissing = "face.implemented-missing";
    public const string FaceVerifiedMissing = "face.verified-missing";
    public const string FaceUnused = "face.unused";
    // 不可判定通道（⊥）：缺面/缺证据，既不算 pass 也不算违规（禁静默省略）。
    public const string FaceUndecidable = "face.undecidable";
    public const string DeclDuplicateImpl = "decl.duplicate-impl";

    /// <summary>注册集合（由 <c>const string</c> 字段反射生成：新增码只需加常量，禁双清单）。</summary>
    private static readonly HashSet<string> Registered = BuildRegistered();

    public static bool IsRegistered(string code) => Registered.Contains(code);

    private static HashSet<string> BuildRegistered()
    {
        var registered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in typeof(KeyReasonCodes).GetFields(
                     BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy))
        {
            if (field.IsLiteral && field.FieldType == typeof(string) &&
                field.GetRawConstantValue() is string code && !string.IsNullOrWhiteSpace(code))
            {
                registered.Add(code);
            }
        }

        return registered;
    }
}

/// <summary>空诊断汇：保留结构、不产生 IO（用于无观察者的构造场景）。</summary>
public sealed class NullKeyDiagnosticsSink : IKeyDiagnosticsSink
{
    public static readonly NullKeyDiagnosticsSink Instance = new();

    public void Report(KeyDiagnostic diagnostic)
    {
        // 显式空实现：诊断汇的 Null 形态不是「静默吞并」，而是「无观察者」。
    }
}
