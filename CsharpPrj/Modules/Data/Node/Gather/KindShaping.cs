using System.Text.Json.Nodes;
using Modules.Node.Diagnostics;

namespace Modules.Node.Gather;

/// <summary>
/// 单 kind 的**塑形**声明（<c>node-gather.json</c> 的 <c>kind-shaping</c> 条目）。
/// <para>
/// 全部为**数据**（框架零领域词表）：族名 / 标题取值字段 / 摘要取值字段集 / 徽标 / 时间取值字段 /
/// 是否塑形。<c>Shaped=false</c> 表达「纯账目类不登面板」，替代散落于 UI 的启发式。
/// </para>
/// </summary>
/// <param name="Kind">节点类别（载荷判别字段值）。</param>
/// <param name="Family">所属家族名（聚拢轴）。</param>
/// <param name="TitleKey">标题取值字段（可空 = 无标题行）。</param>
/// <param name="SummaryKeys">摘要取值字段集（按序拼接）。</param>
/// <param name="Badge">徽标文本（可空）。</param>
/// <param name="TimeKey">时间取值字段（可空）。</param>
/// <param name="Shaped">是否塑形（<c>false</c> = 该 kind 的行不呈现）。</param>
/// <param name="PortKeys">端口取值字段集（声明 <c>ports=</c>；空 = 该 kind 不呈现端口）。</param>
/// <param name="Role">呈现角色（声明 <c>role=</c>；受控词见 FrameRoleIds；空 = plain）。
/// 角色是**呈现身份唯一来源**：分组/气泡/操作面板/终答均由此派生，禁在 C# 按 kind 写第二张表。</param>
/// <param name="Presentation">呈现类（声明 <c>presentation=</c>；如 <c>bubble</c>/<c>orchestration</c>/<c>answer</c>）。
/// 帧级字段注入的选择依据（选择表达式 <c>presentation hasany (…)</c>），替代按 kind 集合的多处判定。</param>
/// <param name="EditorFields">可编辑字段白名单（声明 <c>fields=</c>；空/未声明 = 只读，fail-closed）。</param>
/// <param name="WriteSpec">写规格（声明 <c>write=</c>；非空 = 该 kind 可写，空 = 只读）。</param>
/// <param name="WriteReason">不可写原因（声明 <c>reason=</c>；可见化出口）。</param>
public sealed record KindShaping(
    string Kind,
    string Family,
    string? TitleKey,
    IReadOnlyList<string> SummaryKeys,
    string? Badge,
    string? TimeKey,
    bool Shaped,
    IReadOnlyList<string>? PortKeys = null,
    string? Role = null,
    string? Presentation = null,
    IReadOnlyList<string>? EditorFields = null,
    string? WriteSpec = null,
    string? WriteReason = null)
{
    /// <summary>端口取值字段集（非空视图；未声明 ⇒ 空）。</summary>
    public IReadOnlyList<string> EffectivePortKeys => PortKeys ?? System.Array.Empty<string>();

    /// <summary>可编辑字段白名单（非空视图；未声明 ⇒ 空 = 只读）。</summary>
    public IReadOnlyList<string> EffectiveEditorFields => EditorFields ?? System.Array.Empty<string>();

    /// <summary>是否可写（声明 <c>write=</c> 非空）。</summary>
    public bool Editable => !string.IsNullOrWhiteSpace(WriteSpec);
}
