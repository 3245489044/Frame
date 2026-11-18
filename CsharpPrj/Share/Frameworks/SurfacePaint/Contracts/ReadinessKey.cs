#nullable enable

using System;

namespace SurfacePaint.Contracts;

/// <summary>
/// 幂等键（U-2）：除「被解析对象的指纹」外，必须携带「决定这次解析是否成立的前置事实代次」。
/// <para>失败态不得写入幂等键（<c>catalog-not-ready</c> ⇒ 延迟重试）；代次必须单调且低频（清册/DPI/主题变化才递增）。</para>
/// </summary>
/// <param name="PayloadFingerprint">载荷指纹（材质/内容指纹）。</param>
/// <param name="PrerequisiteRevision">前置事实代次（清册/DPI/主题的单调版本）。</param>
/// <param name="PrerequisiteKind">前置事实类别（catalog / declaration / dpi / theme）。</param>
public readonly record struct ReadinessKey(
    string PayloadFingerprint,
    long PrerequisiteRevision,
    string PrerequisiteKind)
{
    /// <summary>是否具备重新解析所需的前置事实（代次 > 0 或显式声明为稳定域）。</summary>
    public bool IsReady => PrerequisiteRevision > 0 || string.Equals(PrerequisiteKind, "stable", StringComparison.Ordinal);

    /// <summary>单行证据（日志/断言用）。</summary>
    public override string ToString()
        => $"{PayloadFingerprint}|{PrerequisiteKind}:{PrerequisiteRevision}";
}
