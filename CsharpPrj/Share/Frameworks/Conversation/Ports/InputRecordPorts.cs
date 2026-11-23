using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Share.Conversation.Aggregates;
using Share.Conversation.Commands;

namespace Share.Conversation.Ports;

/// <summary>
/// 输入记录端口（唯一读写面）：提交 = append-only 落库；读取 = 最新/轨迹。
/// <para>纪律：调用方不得自行拼记录键或直写节点/任务载荷（写点单源 = <see cref="CommitAsync"/> 实现）。</para>
/// </summary>
public interface IInputRecordPort
{
    /// <summary>提交一条输入记录（返回已落库记录；空文本亦合法，但不得为 null）。</summary>
    /// <exception cref="ArgumentException">作用域为空 / 种类或来源越界 / 文本为 null。</exception>
    Task<InputRecord> CommitAsync(CommitInputCommand command, CancellationToken ct = default);

    /// <summary>读取该作用域的最新输入记录（无记录 ⇒ null，不伪造）。</summary>
    Task<InputRecord?> ReadLatestAsync(InputScope scope, CancellationToken ct = default);

    /// <summary>读取轨迹（新→旧，有界）；实现不得无界枚举。</summary>
    Task<IReadOnlyList<InputRecord>> ReadTrailAsync(InputScope scope, int take, CancellationToken ct = default);
}

/// <summary>
/// 输入记录投影（纯函数，运行面唯一取文本点）：
/// 运行实体从不直接消费 UI 文本；只从记录列表里解析「当前指令」与「轨迹」。
/// </summary>
public static class InputProjection
{
    /// <summary>记录是否属于该作用域。</summary>
    public static bool InScope(InputRecord record, InputScope scope)
        => record is not null && record.Key.Scope.Equals(scope);

    /// <summary>当前指令（同作用域内 Seq 最大者；空集 ⇒ null）。</summary>
    public static InputRecord? ResolveCurrent(IEnumerable<InputRecord?>? records, InputScope scope)
        => (records ?? Array.Empty<InputRecord?>())
            .Where(r => r is not null && InScope(r!, scope))
            .Select(r => r!)
            .OrderByDescending(r => r.Key.Seq)
            .FirstOrDefault();

    /// <summary>轨迹（新→旧，有界；take ≤ 0 ⇒ 空集）。</summary>
    public static IReadOnlyList<InputRecord> ResolveTrail(
        IEnumerable<InputRecord?>? records, InputScope scope, int take)
    {
        if (take <= 0) return Array.Empty<InputRecord>();
        return (records ?? Array.Empty<InputRecord?>())
            .Where(r => r is not null && InScope(r!, scope))
            .Select(r => r!)
            .OrderByDescending(r => r.Key.Seq)
            .Take(take)
            .ToList();
    }

    /// <summary>当前指令文本（无记录 ⇒ null；空文本 ⇒ 空串，二者可区分）。</summary>
    public static string? ResolveText(IEnumerable<InputRecord?>? records, InputScope scope)
        => ResolveCurrent(records, scope)?.Text;
}
