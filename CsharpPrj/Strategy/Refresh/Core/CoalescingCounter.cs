#nullable enable

using System.Threading;

namespace Strategy.Refresh.Core;

/// <summary>
/// 合并计数账（唯一实现）：只记「被合并掉的命令数」，不持队列、不做裁决。
/// <para>语义单源：同键新代覆盖旧代 ⇒ 旧代被合并，计 1；入队前判过期与出队时判过期写入同一本账。</para>
/// <para>线程安全（<see cref="Interlocked"/>）；本类型可被任何「同键覆盖式」队列消费，避免各写一份计数器。</para>
/// </summary>
public sealed class CoalescingCounter
{
    private long _coalesced;

    /// <summary>累计被合并掉的条目数。</summary>
    public long Coalesced => Interlocked.Read(ref _coalesced);

    /// <summary>记一次（或多次）合并；返回累计值。</summary>
    public long NoteCoalesced(int count = 1)
        => count <= 0 ? Coalesced : Interlocked.Add(ref _coalesced, count);

    /// <summary>换代/复位时清零。</summary>
    public void Reset() => Interlocked.Exchange(ref _coalesced, 0);
}
