#nullable enable

using System;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>声明装载的**唯一信任分类**：接受 / 缺失 / 拒绝。宿主只按本分类决定动作，不再各自解释原因字符串。</summary>
public enum SurfaceDeclarationDisposition
{
    /// <summary>可用：自洽且新鲜。</summary>
    Accepted,

    /// <summary>缺失：路径未给或文件不存在（分发态未带声明）。</summary>
    Absent,

    /// <summary>拒绝：存在但不可信（坏 JSON / 手改 / 陈旧 / 不可读 / 锚点不符）。</summary>
    Rejected,
}

/// <summary>
/// 声明信任策略**单点**：原因码词表 + 分类 + 「是否致命」的唯一判据。
/// <para>三处宿主（FileDriven 启动、Agent 聚拢、SurfaceRuntime）只读 <see cref="Classify"/>，
/// 禁再各自用字面量判断某个原因码。</para>
/// </summary>
public static class SurfaceDeclarationPolicy
{
    /// <summary>未给装载路径。</summary>
    public const string CodePathMissing = "declaration-path-missing";

    /// <summary>声明文件不存在（缺失，非拒绝）。</summary>
    public const string CodeMissing = "declaration-missing";

    /// <summary>文件存在但不可读。</summary>
    public const string CodeUnreadable = "declaration-unreadable";

    /// <summary>严格 JSON 解析失败（坏 JSON / 注释 / 尾随逗号）。</summary>
    public const string CodeParseError = "declaration-parse-error";

    /// <summary>JSON 合法但根不是对象。</summary>
    public const string CodeRootNotObject = "declaration-root-not-object";

    /// <summary>根对象缺 <c>fingerprint</c>（与「坏 JSON」区分）。</summary>
    public const string CodeFingerprintMissing = "declaration-fingerprint-missing";

    /// <summary>自算指纹 ≠ 声明指纹（正文被手改而未重生成）。</summary>
    public const string CodeFingerprintInconsistent = "declaration-fingerprint-inconsistent";

    /// <summary>声明指纹 ≠ 调用方期望指纹（外部信任锚）。</summary>
    public const string CodeFingerprintMismatch = "declaration-fingerprint-mismatch";

    /// <summary>产物缺 provenance（无法判断新鲜度）。</summary>
    public const string CodeProvenanceMissing = "declaration-provenance-missing";

    /// <summary>provenance 结构非法（缺字段/路径越界/算法未知）。</summary>
    public const string CodeProvenanceInvalid = "declaration-provenance-invalid";

    /// <summary>无法定位源输入根（非 <c>Config/ui</c> 规范落点）。</summary>
    public const string CodeProvenanceSourceRootUnknown = "declaration-provenance-source-root-unknown";

    /// <summary>provenance 声明的源输入文件不存在。</summary>
    public const string CodeProvenanceSourceMissing = "declaration-provenance-source-missing";

    /// <summary>源输入内容已变（产物陈旧：改了源但没重生成）。</summary>
    public const string CodeProvenanceStale = "declaration-provenance-stale";

    /// <summary>逐文件摘要都一致，但聚合摘要对不上（清单被裁剪/重排）。</summary>
    public const string CodeProvenanceDigestMismatch = "declaration-provenance-digest-mismatch";

    /// <summary>取原因码本体（去掉 <c>:detail</c> 后缀）。</summary>
    /// <param name="reason">装载原因。</param>
    public static string CodeOf(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return string.Empty;
        var separator = reason.IndexOf(':', StringComparison.Ordinal);
        return separator < 0 ? reason : reason[..separator];
    }

    /// <summary>分类（**唯一入口**）：接受 / 缺失 / 拒绝。</summary>
    /// <param name="accepted">装载器是否放行。</param>
    /// <param name="reason">装载原因。</param>
    public static SurfaceDeclarationDisposition Classify(bool accepted, string? reason)
    {
        if (accepted) return SurfaceDeclarationDisposition.Accepted;

        var code = CodeOf(reason);
        return code is CodePathMissing or CodeMissing
            ? SurfaceDeclarationDisposition.Absent
            : SurfaceDeclarationDisposition.Rejected;
    }

    /// <summary>是否必须阻断（拒绝态）。缺失不阻断，但必须可见降级。</summary>
    /// <param name="disposition">分类。</param>
    public static bool IsFatal(SurfaceDeclarationDisposition disposition)
        => disposition == SurfaceDeclarationDisposition.Rejected;
}
