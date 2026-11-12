using System;
using System.Threading;

namespace Modules.Threading
{
    /// <summary>
    /// 拍子转发器：把“平台什么时候想推进”变成一次 <see cref="Tick"/> 投递。
    /// <para>两条纪律：① 只在会推进时才向时钟取样（未运行不推进帧时，保持既有帧时口径）；
    /// ② 拍内重入直接丢弃（同一控件定时器与 Idle 补位不会叠成两帧）。</para>
    /// </summary>
    public sealed class FrameTickRelay : ITickSource
    {
        private readonly Func<bool> _canAdvance;
        private readonly Func<float> _clock;
        private int _raising;

        /// <param name="canAdvance">推进门（未运行/未就绪返回 false）；不得有副作用。</param>
        /// <param name="clock">拍内时钟取样；只在决定推进后调用一次。</param>
        public FrameTickRelay(Func<bool> canAdvance, Func<float> clock)
        {
            _canAdvance = canAdvance ?? throw new ArgumentNullException(nameof(canAdvance));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        }

        public event Action<float>? Tick;

        /// <summary>投递一拍；未推进（未运行/无订阅者/重入）返回 false。</summary>
        public bool Raise()
        {
            if (Interlocked.Exchange(ref _raising, 1) != 0) return false;
            try
            {
                if (!_canAdvance()) return false;

                var handler = Tick;
                if (handler is null) return false;

                handler(_clock());
                return true;
            }
            finally
            {
                Volatile.Write(ref _raising, 0);
            }
        }
    }
}
