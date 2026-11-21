using Operation.DataStoreDriven.Abstractions;

namespace Operation.DataStoreDriven.Graph;

/// <summary>
/// 引用边载荷：<see cref="IResourceReferenceStore"/> 契约携带 RefType + Strength + CreatedSeq。
/// <para><c>CreatedSeq</c> = 图内单调创建序号（0 = 未盖章），与持久层 <c>EdgeDoc.CreatedSeq</c> 同源；
/// 反向读口的时序序**只许**用它判定，禁用键名序冒充时序（«axioms:SEP.JudgmentCarrierStructural»）。</para>
/// </summary>
public sealed record ReferenceEdgeData(string RefType, double Strength, long CreatedSeq = 0);
