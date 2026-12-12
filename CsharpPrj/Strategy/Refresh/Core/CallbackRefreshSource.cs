using System;

using Strategy.Refresh.Model;

namespace Strategy.Refresh.Core
{
    /// <summary>
    /// 通用回调变化源（L1）：把宿主侧的「某个事实变了」直接映射为刷新标脏，避免每个域再写一份
    /// <see cref="Ports.IRefreshSource"/> 适配器（订阅样板 / 幂等 Start / Stop 三重重复）。
    /// <para>纪律：<see cref="Raise"/> 只上报变化范围（null/空白 = 全量），节拍 / 去重 / 单飞 / 重试仍由调度器承担。</para>
    /// </summary>
    public sealed class CallbackRefreshSource : Ports.IRefreshSource
    {
        private bool _started;

        /// <param name="name">源名（诊断 / 去重登记用；进程内唯一）。</param>
        /// <param name="priority">优先级（缺省 High）。</param>
        public CallbackRefreshSource(string name, RefreshPriority priority = RefreshPriority.High)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("源名不得为空。", nameof(name));

            Name = name;
            Priority = priority;
        }

        /// <inheritdoc />
        public string Name { get; }

        /// <inheritdoc />
        public RefreshPriority Priority { get; }

        /// <inheritdoc />
        public event Action<string?>? Changed;

        /// <inheritdoc />
        public void Start() => _started = true;

        /// <inheritdoc />
        public void Stop() => _started = false;

        /// <summary>
        /// 上报一次变化（未启动 ⇒ 丢弃：登记前的事实由调用方在注册后补一次全量）。
        /// </summary>
        /// <param name="scopeKey">变更范围键；null/空白 = 显式全量。</param>
        public void Raise(string? scopeKey = null)
        {
            if (!_started) return;
            Changed?.Invoke(scopeKey);
        }
    }
}
