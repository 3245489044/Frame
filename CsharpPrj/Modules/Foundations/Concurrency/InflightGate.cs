using System;
using System.Collections.Concurrent;

namespace Modules.Concurrency;

/// <summary>
/// 在途闸（通用重试策略）：把「未就绪 ⇒ 下一拍重提交」收敛成「未就绪 ⇒ 宽限期内不再提交」。
/// <para>语义：调用方在**占额度/跨边界之前**问 <see cref="Blocks"/>；收到未就绪时 <see cref="Mark"/> 记时刻；
/// 拿到同键成功帧时 <see cref="Clear"/>。超过宽限才允许同键再提交一次（跨拍重试的唯一放行口）。</para>
/// <para>线程安全；实例态（禁进程静态全局），按宿主/预算域各持一份。</para>
/// </summary>
public sealed class InflightGate
{
    private readonly ConcurrentDictionary<string, long> _pending = new(StringComparer.Ordinal);
    private readonly int _graceMs;

    /// <summary>构造。</summary>
    /// <param name="graceMs">宽限（毫秒）：未就绪后多久才允许同键再提交一次。</param>
    public InflightGate(int graceMs = 500)
    {
        _graceMs = Math.Max(0, graceMs);
    }

    /// <summary>宽限（毫秒）。</summary>
    public int GraceMs => _graceMs;

    /// <summary>当前在途键数（诊断）。</summary>
    public int Count => _pending.Count;

    /// <summary>仍在宽限期内（真正阻塞重提交）的键数；过期项不计，用于判断在途闸是否已收敛。</summary>
    public int ActiveCount
    {
        get
        {
            var now = Environment.TickCount64;
            var active = 0;
            foreach (var pair in _pending)
            {
                if (now - pair.Value < _graceMs) active++;
            }
            return active;
        }
    }

    /// <summary>该键是否仍在宽限期内（true ⇒ 调用方不得重提交，只能回缓存/载体回退）。</summary>
    /// <param name="key">请求键（缓存键级，含域与 token）。</param>
    public bool Blocks(string key)
        => _pending.TryGetValue(key, out var since) && Environment.TickCount64 - since < _graceMs;

    /// <summary>记一次在途（收到未就绪/积压时调用；重复调用以最后一次提交为起点）。</summary>
    /// <param name="key">请求键。</param>
    public void Mark(string key) => _pending[key] = Environment.TickCount64;

    /// <summary>清除在途（拿到该键的成功帧时调用）。</summary>
    /// <param name="key">请求键。</param>
    public void Clear(string key) => _pending.TryRemove(key, out _);

    /// <summary>清空（测试/排障）。</summary>
    public void ClearAll() => _pending.Clear();
}
