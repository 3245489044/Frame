namespace UniversalWorkflowFramework.Relations;

/// <summary>
/// 实体写路径观测出口（唯一 sink 契约）：图/行写实现上报「表 + 键 + 操作 + 成因」。
/// <para>纪律：① 实现<b>不得</b>抛错影响被观测的写（失败只可见化）；② 上报必须在物理写之后
/// （供「先端点后边」顺序判据）；③ 同一写原语只上报一次（数量由写原语数决定，不由调用点决定）。</para>
/// </summary>
public interface IEntityObservationSink
{
    /// <summary>上报一次写。</summary>
    /// <param name="table">观测表/集合名（单源常量）。</param>
    /// <param name="key">实体/边键。</param>
    /// <param name="op">操作词（insert/update/delete/bulk）。</param>
    /// <param name="cause">成因（边类型 / 删除原因；null = 无）。</param>
    void OnWrite(string table, string key, string op, string? cause);
}
