namespace Operation.DataStoreDriven.Abstractions;

// 图写观察端口用**委托**而非新接口类型：消费面（Agent）不依赖本程序集的新类型，
// 避免「新类型未被烘焙引用面看见」造成的 CS0246。契约 = 四参签名（table/key/op/causeJson）。
// 纪律：① 判据载体 = 结构事实（逻辑表 / 行键 / 受控操作词），不含执行者叙述；
// ② 实现方不得阻塞或回滚图写（观测失败只可见化）；③ 上报与 SQL 侧同一账本同一序号源，
// 否则「先写行后写边」这类跨账顺序判据不可判定。

/// <summary>图侧逻辑表名（切面账本表键的单源；禁在调用点手写第二份字面量）。</summary>
public static class GraphSliceTables
{
    /// <summary>端点集合（<c>ur_endpoints</c> 的逻辑别名）。</summary>
    public const string Endpoints = "graph_endpoints";

    /// <summary>引用边集合（<c>ur_references</c> 的逻辑别名）。</summary>
    public const string Edges = "graph_references";

    /// <summary>受控操作词（与观察委托的 op 参数逐字一致）。</summary>
    public const string OpInsert = "insert";

    public const string OpUpdate = "update";

    public const string OpDelete = "delete";

    public const string OpBulk = "bulk";
}
