namespace Operation.DataStoreDriven.Abstractions;

/// <summary>
/// 容器成员归属项（member → containers 反向读口的元素）：容器键 + 归属边创建序号。
/// <para><c>CreatedSeq</c> = 归属边盖章序号（0 = 未盖章）；「最近归属」= <c>argmax(CreatedSeq)</c>，
/// **禁用键名序冒充时序**（否则 primary 选择会随键名漂移，属错误判据）。</para>
/// </summary>
/// <param name="ContainerId">容器键（history 侧 = historyId）。</param>
/// <param name="CreatedSeq">归属边创建序号（图内单调，0 = 未盖章）。</param>
public readonly record struct ContainerMembership(string ContainerId, long CreatedSeq);
