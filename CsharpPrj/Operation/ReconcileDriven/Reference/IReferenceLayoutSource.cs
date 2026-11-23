namespace Operation.ReconcileDriven.Reference;

/// <summary>
/// 布局来源端口：由 Agent 侧适配既有声明面（<c>reference-layout.json</c> / Usharp DeclarationLayout）。
/// <para>内核不内建布局，也不做 IO；缺失/非法由实现返回 <see cref="ReferenceLayout.Empty"/> 并可见化。</para>
/// </summary>
public interface IReferenceLayoutSource
{
    /// <summary>当前生效布局（不可变快照）。</summary>
    ReferenceLayout Current { get; }
}
