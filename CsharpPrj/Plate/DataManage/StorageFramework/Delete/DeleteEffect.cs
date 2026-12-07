namespace UniversalWorkflowFramework.StorageFramework.Delete;

/// <summary>
/// 删除原语的唯一效果形态（bool 无法区分「未命中」与「已生效」）。
/// <para><see cref="Found"/>=false ⇒ 0 行删除，禁用成功文案。</para>
/// </summary>
public readonly record struct DeleteEffect(bool Found, int Affected, long RevisionAfter)
{
    /// <summary>未命中（0 行删除）。</summary>
    public static DeleteEffect NotFound => new(false, 0, 0);

    /// <summary>已生效（影响行数必须 &gt;0）。</summary>
    public static DeleteEffect Applied(long revision, int affected = 1)
    {
        if (affected <= 0) throw new System.ArgumentOutOfRangeException(nameof(affected), affected, "Applied 必须带 Affected>0。");
        return new DeleteEffect(true, affected, revision);
    }
}
