using System.Collections.Generic;

namespace Operation.ReconcileDriven.Reference;

/// <summary>
/// 唯一解析入口：<c>Identity + Anchor → Location | Unresolved(code)</c>。
/// <para>实现属 IO 层（Agent / Host 适配），内核只持端口；运行期首读返回 <c>Unresolved</c> 时**不阻断**，
/// 由调用方以 <see cref="ReferenceResolution.ReasonCode"/> 做 Unknown 出口可见化（<c>AX.NoSilentOutlet</c>）。</para>
/// </summary>
public interface IReferenceResolver
{
    /// <summary>解析单条引用。</summary>
    ReferenceResolution Resolve(ReferenceId id);

    /// <summary>解析全部（顺序稳定，供诊断渲染）。</summary>
    IReadOnlyList<ReferenceResolution> ResolveAll(IEnumerable<ReferenceId> ids);
}
