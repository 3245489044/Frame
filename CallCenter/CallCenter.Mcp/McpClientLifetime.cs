using System;
using System.Threading;
using System.Threading.Tasks;

namespace CallCenter.Mcp;

/// <summary>
/// MCP 客户端生命周期载体（DUP-12 单实现）—— 「懒连接 + 单门闩 + 尽力释放」的唯一形态。
/// <para>
/// 纪律：① 连接并发只由本类门闩串行化（调用方禁再自建信号量判活，RED-13/DUP-16）；
/// ② 释放语义单点：标记 disposed → 摘下实例 → 尽力释放（不抛）→ 释放门闩；
/// ③ 释放后 <see cref="EnsureAsync"/> fail-fast（<see cref="ObjectDisposedException"/>），不静默重连。
/// </para>
/// </summary>
/// <typeparam name="T">被持有客户端（须可异步释放）。</typeparam>
public sealed class McpClientLifetime<T> : IAsyncDisposable
    where T : class, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    private T? _value;
    private bool _disposed;

    /// <summary>是否已建立会话（未释放且实例在手）。</summary>
    public bool IsConnected => !_disposed && _value is not null;

    /// <summary>当前实例（未连接 = null）。</summary>
    public T? Value => _value;

    /// <summary>取当前实例；未连接 → 抛（禁返回 null 让调用方各处判空）。</summary>
    /// <param name="what">缺失描述（拼进异常消息，便于定位）。</param>
    public T Require(string what)
        => _value ?? throw new InvalidOperationException($"{what} 未连接。请先调用 ConnectAsync()。");

    /// <summary>懒连接（幂等；并发只创建一个实例）。</summary>
    /// <param name="create">实例工厂（只在门闩内调用一次）。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task<T> EnsureAsync(Func<CancellationToken, Task<T>> create, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(create);
        if (IsConnected)
            return _value!;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsConnected)
                return _value!;

            if (_disposed)
                throw new ObjectDisposedException(typeof(T).Name);

            var created = await create(ct).ConfigureAwait(false);
            _value = created;
            return created;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        var value = _value;
        _value = null;
        if (value is not null)
        {
            try
            {
                await value.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // 释放尽力而为，不抛（进程/会话收尾不得掩盖业务异常）。
            }
        }

        _gate.Dispose();
    }
}
