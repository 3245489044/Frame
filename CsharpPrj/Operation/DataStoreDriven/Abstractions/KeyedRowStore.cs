using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Plate.DslMethod.Usharp;

namespace Operation.DataStoreDriven.Abstractions;

/// <summary>
/// 有界前缀行读结果：<see cref="Rows"/> 已按键前缀收窄；<see cref="Truncated"/> = 底层单页已取满
/// （读到的只是子集，调用方**不得**据此声称全集）。
/// </summary>
public readonly record struct KeyedRowRead(IReadOnlyList<NodeRecord> Rows, bool Truncated);

/// <summary>
/// 键族行存储（F1 收敛实现）：把「同一判别值 + 键前缀」的行级机械动作收敛为唯一实现。
/// <para>
/// 纯存储形：不认识任何领域词，判别值/键文法/载荷编解码全部由调用方给出。覆盖语义 =
/// <see cref="INodeStore.PutAsync"/> 的 NodeKey 幂等 upsert（禁第二套索引）。
/// </para>
/// <para>
/// 页满纪律：<see cref="ListByPrefixAsync"/> 只回报 <see cref="KeyedRowRead.Truncated"/>，
/// 「页满 ⇒ 显式失败」的具体异常由调用方按领域口径抛出（本类不定义领域异常）。
/// </para>
/// </summary>
public sealed class KeyedRowStore
{
    private readonly INodeStore _store;

    /// <param name="store">节点库物理端口。</param>
    /// <param name="discriminator">行判别值（如 <see cref="NodeTypes.Resource"/>）。</param>
    /// <param name="pageLimit">单次读取上限（达上限只置 Truncated，不静默截断）。</param>
    public KeyedRowStore(INodeStore store, string discriminator, int pageLimit = 1000)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        Discriminator = string.IsNullOrWhiteSpace(discriminator)
            ? throw new ArgumentException("判别值不可为空。", nameof(discriminator))
            : discriminator;
        PageLimit = pageLimit < 1 ? 1 : pageLimit;
    }

    /// <summary>本行族共用的判别值（写入恒用它，读面只按它取页）。</summary>
    public string Discriminator { get; }

    /// <summary>单次读取上限。</summary>
    public int PageLimit { get; }

    /// <summary>
    /// 键归属判定（边界安全）：<c>key == prefix</c>，或键在 prefix 之后紧跟分隔符。
    /// <para>
    /// prefix 以 <c>'.'</c> 结尾 ⇒ 视为已含分隔符（<c>work-item.</c> 命中 <c>work-item.x</c>）；
    /// 否则要求下一字符是 <c>'.'</c>（<c>probe</c> 不得命中 <c>probe2</c>）。空 prefix ⇒ 真。
    /// </para>
    /// </summary>
    public static bool IsKeyUnderPrefix(string key, string prefix)
    {
        if (string.IsNullOrEmpty(prefix)) return true;
        if (key is null || !key.StartsWith(prefix, StringComparison.Ordinal)) return false;
        if (key.Length == prefix.Length) return true;
        return prefix[^1] == '.' || key[prefix.Length] == '.';
    }

    /// <summary>按键取单行；不存在 ⇒ null。</summary>
    public Task<NodeRecord?> GetAsync(string fullKey, CancellationToken ct = default)
        => _store.GetAsync(fullKey, ct);

    /// <summary>
    /// 按前缀有界读（单页）：先按判别值取一页，再按键前缀（边界安全）收窄。
    /// 页满 ⇒ <see cref="KeyedRowRead.Truncated"/> 为真，调用方须显式失败或分页，禁当全集。
    /// </summary>
    public async Task<KeyedRowRead> ListByPrefixAsync(string prefix, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(prefix);

        var rows = await _store
            .ListAsync(Discriminator, threadId: null, afterId: null, limit: PageLimit, ct)
            .ConfigureAwait(false);

        var matched = rows
            .Where(row => row is not null
                          && !string.IsNullOrEmpty(row.NodeKey)
                          && IsKeyUnderPrefix(row.NodeKey, prefix))
            .ToArray();

        return new KeyedRowRead(matched, rows.Count >= PageLimit);
    }

    /// <summary>
    /// 键级幂等写：判别值恒为构造期值；CreatedAt/UpdatedAt 按 <paramref name="preserveCreatedAt"/> 决定。
    /// <paramref name="timestamp"/> 给出时与调用方返回值共用同一时间串（禁两处各取一次 Now）。
    /// </summary>
    public async Task<long> PutAsync(
        string fullKey,
        string? status,
        UsharpValue? payload,
        string? threadId = null,
        bool preserveCreatedAt = false,
        string? timestamp = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(fullKey))
        {
            throw new ArgumentException("键不可为空（键即地址）。", nameof(fullKey));
        }

        var now = timestamp ?? DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        if (!preserveCreatedAt)
        {
            return await _store.PutAsync(
                new NodeRecord
                {
                    NodeKey = fullKey,
                    NodeType = Discriminator,
                    ThreadId = threadId,
                    Status = status,
                    Payload = payload,
                    CreatedAt = now,
                    UpdatedAt = now,
                },
                ct).ConfigureAwait(false);
        }

        var existing = await _store.GetAsync(fullKey, ct).ConfigureAwait(false);
        return await _store.PutAsync(
            new NodeRecord
            {
                NodeKey = fullKey,
                NodeType = Discriminator,
                ThreadId = threadId,
                Status = status,
                Payload = payload,
                CreatedAt = existing?.CreatedAt ?? now,
                UpdatedAt = now,
            },
            ct).ConfigureAwait(false);
    }

    /// <summary>按键删除；不存在 ⇒ false。</summary>
    public Task<bool> DeleteAsync(string fullKey, CancellationToken ct = default)
        => _store.DeleteAsync(fullKey, ct);
}
