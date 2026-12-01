namespace Modules.Wiring.Model;

/// <summary>
/// 盒：实现体 + 端口集合，**不含连接知识**（连接只由 <see cref="WireSpec"/> 建立）。
/// <para><see cref="Terminal"/>=true 的盒的 out 端口免 D6（孤儿出）判据。</para>
/// <para><see cref="Kind"/> / <see cref="Op"/> / <see cref="Inputs"/> 是公式声明面的加性扩展（§11.5）：
/// 旧声明不填即保持原有语义（三者皆 null）。</para>
/// </summary>
/// <param name="Id">盒 Id（目录内唯一）。</param>
/// <param name="Impl">实现体标识。</param>
/// <param name="Ports">端口集合。</param>
/// <param name="Terminal">终结盒（out 端口免 D6）。</param>
/// <param name="Kind">声明类别；公式盒为 <c>formula</c>，其余（null）沿用实现体语义。</param>
/// <param name="Op">算子名（§11.4 闭合表）；仅 <c>Kind=formula</c> 时允许。</param>
/// <param name="Inputs">输入名 → 绑定（常量 / 公式 id / 端口坐标），由计划期解释，不在加载期求值。</param>
public sealed record BoxSpec(
    string Id,
    string Impl,
    IReadOnlyList<PortSpec> Ports,
    bool Terminal = false,
    string? Kind = null,
    string? Op = null,
    IReadOnlyDictionary<string, string>? Inputs = null);
