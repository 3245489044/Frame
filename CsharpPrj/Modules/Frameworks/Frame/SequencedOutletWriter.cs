#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Frameworks.Frame;

/// <summary>
/// 一次出口裁决：<see cref="Verdict"/> 区分提交/去重/失败，<see cref="Failure"/> 以文字前缀区分读失败与写失败。
/// <para>不压平成 bool：提交/去重/失败三者对调用方的处置不同（去重可继续，失败须先修复存储）。</para>
/// </summary>
/// <param name="Verdict">裁决结果。</param>
/// <param name="Sequence">已提交时为落定序号；去重时为上次成功序号；失败时为 0（未分配）。</param>
/// <param name="Failure">原因文本，以 <c>read-failure:</c> / <c>write-failure:</c> 前缀区分失败来源。</param>
public readonly record struct OutletEmission(OutletVerdict Verdict, long Sequence, string? Failure);

/// <summary>
/// 定序出口单写者：读高水位 → 分配序号 → 追加，全程串行，并带按键指纹去重。
/// <para>序号真值只在 <see cref="IAppendPort{TKey,TEntry}"/> 背后；本类不缓存「已提交条数/最大序号」，
/// 否则进程内缓存与存储各成一套真值，重启或换写者即错序（历史 bug 的根因）。</para>
/// </summary>
/// <typeparam name="TKey">分区键（同时作去重缓存的键）。</typeparam>
/// <typeparam name="TEntry">条目类型。</typeparam>
public sealed class SequencedOutletWriter<TKey, TEntry> : IDisposable where TKey : notnull
{
    private readonly IAppendPort<TKey, TEntry> _port;
    private readonly SemaphoreSlim _gate = new(1, 1);

    // 仅去重缓存（上次成功指纹 + 其回执序号）：丢失只会多写一次、不会错序，故不构成第二真值源；
    // 其中的序号只用于回执 Duplicate，禁止参与下一次序号分配。
    private readonly Dictionary<TKey, CommitStamp> _lastCommitted =
        new(EqualityComparer<TKey>.Default);

    /// <summary>构造：端口即序号真值来源，不可为空。</summary>
    /// <param name="port">只追加存储端口。</param>
    public SequencedOutletWriter(IAppendPort<TKey, TEntry> port)
    {
        _port = port ?? throw new ArgumentNullException(nameof(port));
    }

    /// <summary>追加一条并返回裁决；单写者语义要求所有出口都经此方法。</summary>
    /// <param name="key">分区键。</param>
    /// <param name="entry">条目。</param>
    /// <param name="fingerprint">幂等指纹（仅与同一键的上一次成功提交比较）。</param>
    /// <param name="cancellationToken">取消令牌（必传；取消原样传播，不转成 Failed）。</param>
    public async ValueTask<OutletEmission> EmitAsync(
        TKey key, TEntry entry, string fingerprint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);

        // 先取锁再读：读-分配-写必须是一个原子段，否则并发下两个写者会拿到同一高水位。
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            long highWater;
            try
            {
                highWater = await _port.ReadHighWaterAsync(key, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 读失败 ⇒ 禁止分配序号、禁止写入：序号未知时任何自算值都可能与存量撞车。
                return new OutletEmission(OutletVerdict.Failed, 0, Describe("read-failure", ex));
            }

            if (_lastCommitted.TryGetValue(key, out var last)
                && string.Equals(last.Fingerprint, fingerprint, StringComparison.Ordinal))
            {
                // 「与上一次成功提交相同」才判重；指纹缓存不是序号来源，故只回执上次序号。
                return new OutletEmission(OutletVerdict.Duplicate, last.Sequence, null);
            }

            var sequence = highWater + 1;
            try
            {
                await _port.AppendAsync(key, sequence, entry, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 写失败 ⇒ 不更新缓存（下次仍会重试），原因带 write-failure 前缀以便与读失败区分。
                return new OutletEmission(OutletVerdict.Failed, 0, Describe("write-failure", ex));
            }

            _lastCommitted[key] = new CommitStamp(fingerprint, sequence);
            return new OutletEmission(OutletVerdict.Committed, sequence, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>释放内部串行锁与去重缓存；释放后本实例不可复用。</summary>
    public void Dispose()
    {
        _lastCommitted.Clear();
        _gate.Dispose();
    }

    private static string Describe(string prefix, Exception ex) => prefix + ": " + ex.Message;

    /// <summary>上一次成功提交的指纹与其回执序号（仅去重，非序号真值）。</summary>
    private readonly record struct CommitStamp(string Fingerprint, long Sequence);
}
