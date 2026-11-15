#nullable enable

using System.Threading;
using System.Threading.Tasks;

namespace Modules.Frameworks.Frame;

/// <summary>
/// 只追加存储端口：序号真值由实现方持有（禁调用方自算）。
/// <para>拆成端口而非内置计数器，是因为序号真值必须与写入落点是同一份存储，否则换代即错序。</para>
/// </summary>
/// <typeparam name="TKey">分区键（分区单位由实现方解释，内核不解释其语义）。</typeparam>
/// <typeparam name="TEntry">条目类型（内核只搬运，不解释内容）。</typeparam>
public interface IAppendPort<TKey, TEntry> where TKey : notnull
{
    /// <summary>读取该键当前已落定的最大序号；无记录返回 0。</summary>
    /// <remarks>读失败必须抛异常（禁返回 -1 / 0 冒充「空」），否则上层会把「未知」当成「还没有」并分配出撞车序号。</remarks>
    ValueTask<long> ReadHighWaterAsync(TKey key, CancellationToken cancellationToken);

    /// <summary>以给定序号追加一条；同一序号重复追加必须抛异常。</summary>
    /// <remarks>幂等由上层按指纹判断，存储只保证「同序号不可覆写」，避免两侧各判一套。</remarks>
    ValueTask AppendAsync(TKey key, long sequence, TEntry entry, CancellationToken cancellationToken);
}
