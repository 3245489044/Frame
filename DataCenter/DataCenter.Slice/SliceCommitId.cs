using System.Globalization;
using System.IO;

namespace DataCenter.Slice;

/// <summary>
/// 提交号文法（唯一实现，适配层持有）：<c>c2-&lt;库名&gt;-&lt;持久化序号&gt;</c>。
/// <para>
/// 为什么换命名空间：历史 <c>c-&lt;库&gt;-&lt;进程内计数&gt;</c> 每次进程重启从 1 重发，
/// 而账本只增不删 ⇒ 与历史 <c>slice_commit.commit_id</c> 主键必然相撞（实测一次启动 268 次）。
/// 序号来自载体持久化分配器 <see cref="Share.DataSlice.ISliceStore.ReserveCommitOrdinal"/>，重启续号；
/// 命名空间与历史号段不相交，迁移期旧账无需改写。
/// </para>
/// </summary>
public static class SliceCommitId
{
    /// <summary>号段命名空间（v2）。</summary>
    public const string Namespace = "c2";

    /// <summary>按源库与持久化序号生成提交号。</summary>
    public static string For(string sourceKey, long ordinal)
    {
        if (ordinal <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ordinal), ordinal, "提交序号必须为正整数。");
        }

        var name = Path.GetFileNameWithoutExtension(sourceKey ?? string.Empty);
        if (string.IsNullOrWhiteSpace(name)) name = "db";
        return Namespace + "-" + name + "-" + ordinal.ToString(CultureInfo.InvariantCulture);
    }
}
