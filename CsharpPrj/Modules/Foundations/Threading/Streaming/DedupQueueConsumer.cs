using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Modules.Threading.Streaming
{
    /// <summary>
    /// 通用有界队列消费者（领域无关）：订阅方 Enqueue → 有界队列 → 有界并发消费者
    /// 按 key 幂等去重逐项处理（at-least-once）。已处理集合由调用方在处理器 finally 中
    /// <see cref="MarkProcessed"/> 登记；本类仅在消费循环/单次处理做 <see cref="IsProcessed"/> 去重。
    /// Agent.Core 的 ReactiveTrigger 消费骨架即委托本内核（对齐单源实现原则）。
    /// </summary>
    public sealed class DedupQueueConsumer<TItem> : IAsyncDisposable
    {
        private readonly Channel<TItem> _channel;
        private readonly SemaphoreSlim _gate;
        private readonly Func<TItem, string> _keySelector;
        private readonly Func<TItem, CancellationToken, Task> _processor;
        private readonly HashSet<string> _processed = new(StringComparer.Ordinal);
        // E-13：已处理集合有界（FIFO 淘汰）。长跑不再内存单调增长；被淘汰键的旧输入已由游标兜底。
        private readonly Queue<string> _processedOrder = new();
        private readonly int _processedCapacity;
        private readonly object _lock = new();
        private CancellationTokenSource? _cts;
        private Task? _consumer;
        private bool _started;

        /// <param name="queueCapacity">有界队列容量（背压水位）。</param>
        /// <param name="maxConcurrency">并发处理上限。</param>
        /// <param name="keySelector">幂等去重键（如 InputKey/Id）。</param>
        /// <param name="processor">单条处理委托（含失败保留/重放语义由调用方实现）。</param>
        /// <param name="processedCapacity">已处理键集合上限（默认 65536；超限 FIFO 淘汰最旧键）。</param>
        public DedupQueueConsumer(
            int queueCapacity,
            int maxConcurrency,
            Func<TItem, string> keySelector,
            Func<TItem, CancellationToken, Task> processor,
            int processedCapacity = 65536)
        {
            _keySelector = keySelector ?? throw new ArgumentNullException(nameof(keySelector));
            _processor = processor ?? throw new ArgumentNullException(nameof(processor));
            _processedCapacity = Math.Max(1, processedCapacity);
            _gate = new SemaphoreSlim(Math.Max(1, maxConcurrency));
            _channel = Channel.CreateBounded<TItem>(new BoundedChannelOptions(Math.Max(1, queueCapacity))
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false,
            });
        }

        /// <summary>是否已处理（幂等去重判定，线程安全）。</summary>
        public bool IsProcessed(TItem item)
        {
            lock (_lock) return _processed.Contains(_keySelector(item));
        }

        /// <summary>调用方在处理器 finally 中登记已处理（含失败路径，保证至少尝试一次语义）。</summary>
        public void MarkProcessed(TItem item) => AddProcessed(_keySelector(item));

        /// <summary>按原始键登记已处理（启动回填：把持久化去重集注入内存，避免重启重放）。</summary>
        public void MarkProcessedKey(string? key) => AddProcessed(key);

        /// <summary>登记已处理键（线程安全 + 有界 FIFO 淘汰）。</summary>
        private void AddProcessed(string? key)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            var normalized = key!.Trim();
            lock (_lock)
            {
                if (!_processed.Add(normalized)) return;
                _processedOrder.Enqueue(normalized);
                while (_processedOrder.Count > _processedCapacity && _processedOrder.TryDequeue(out var oldest))
                    _processed.Remove(oldest);
            }
        }

        /// <summary>已处理键快照（供持久化；返回副本，调用方可安全跨线程持有）。</summary>
        public IReadOnlyCollection<string> SnapshotProcessedKeys()
        {
            lock (_lock) return new List<string>(_processed);
        }

        /// <summary>已处理键数量（诊断/判据：重启回填后应 > 0）。</summary>
        public int ProcessedCount
        {
            get { lock (_lock) return _processed.Count; }
        }

        /// <summary>非阻塞入队（背压经有界通道体现；写满时阻塞生产方）。</summary>
        public void Enqueue(TItem item)
        {
            if (item is null) return;
            _channel.Writer.TryWrite(item);
        }

        /// <summary>启动后台消费循环。</summary>
        public void Start(CancellationToken ct = default)
        {
            if (_started) return;
            _started = true;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _consumer = Task.Run(() => ConsumeLoopAsync(_cts.Token));
        }

        /// <summary>停止并等待消费循环退出。</summary>
        public async Task StopAsync()
        {
            if (!_started) return;
            _started = false;
            var cts = _cts;
            _cts = null;
            _channel.Writer.TryComplete();
            if (cts is not null)
            {
                cts.Cancel();
                try { if (_consumer is not null) await _consumer.ConfigureAwait(false); } catch { }
                cts.Dispose();
            }
        }

        /// <summary>单次处理（经并发门 + 幂等去重），供回填/手动驱动与消费循环共用。返回是否实际处理。</summary>
        public async Task<bool> TryProcessAsync(TItem item, CancellationToken ct)
        {
            if (IsProcessed(item)) return false;
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try { await _processor(item, ct).ConfigureAwait(false); return true; }
            finally { _gate.Release(); }
        }

        private async Task ConsumeLoopAsync(CancellationToken ct)
        {
            try
            {
                while (await _channel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    while (_channel.Reader.TryRead(out var item))
                    {
                        await TryProcessAsync(item, ct).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch { /* 单轮失败不中断消费 */ }
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync().ConfigureAwait(false);
            _gate.Dispose();
        }
    }
}
