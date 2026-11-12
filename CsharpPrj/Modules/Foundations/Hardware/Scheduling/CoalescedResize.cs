using System.Diagnostics;

namespace Modules.Hardware.Scheduling;

/// <summary>一次已合并的窗口尺寸请求（像素尺寸 + 宿主 DPI）。</summary>
public readonly record struct ResizeRequest(int Width, int Height, int Dpi);

/// <summary>
/// 窗口 Resize 合并器：连续 Resize 只保留最新尺寸，且两次应用之间至少间隔
/// <see cref="MinimumIntervalMs"/> 毫秒（末次一定可应用）。
/// <para>拖拽窗口期间 Resize 事件可达 60–200 次/s；逐个同步重建后缓冲会在 UI 线程上
/// 产生同样多的 GPU 同步点。合并是纯时序策略，不触碰交换链/控件——应用动作由宿主执行。</para>
/// <para>时间戳由调用方提供（<see cref="Stopwatch.GetTimestamp"/>），本类型不持有计时器，
/// 便于测试与“每拍一次机会”的调用节奏。</para>
/// </summary>
public sealed class CoalescedResize
{
    private readonly long _minimumIntervalTicks;
    private int _width;
    private int _height;
    private int _dpi;
    private bool _pending;
    private long _lastApplyTimestamp;

    /// <param name="minimumIntervalMs">两次应用之间的最小间隔（毫秒）；&lt;=0 表示不限制。</param>
    public CoalescedResize(int minimumIntervalMs = 50)
    {
        MinimumIntervalMs = minimumIntervalMs > 0 ? minimumIntervalMs : 0;
        _minimumIntervalTicks = MinimumIntervalMs * Stopwatch.Frequency / 1000;
    }

    public int MinimumIntervalMs { get; }

    public bool HasPending => _pending;

    /// <summary>最近一次登记的 DPI（未登记过为 0）；用于“设备就绪但尚无 Resize 应用”时的初始换算输入。</summary>
    public int Dpi => _dpi;

    /// <summary>最近一次登记的宽度（未登记为 0）；只读窥视，不消费 pending。</summary>
    public int Width => _width;

    /// <summary>最近一次登记的高度（未登记为 0）；只读窥视，不消费 pending。</summary>
    public int Height => _height;

    /// <summary>登记一次尺寸意图（总是覆盖为最新值；像素尺寸必须为正）。</summary>
    /// <returns>登记后是否存在待应用请求（恒为 true；保留返回值便于调用点链式表达）。</returns>
    public bool Request(int width, int height, int dpi)
    {
        if (width <= 0 || height <= 0) return _pending;

        _width = width;
        _height = height;
        if (dpi > 0) _dpi = dpi;
        _pending = true;
        return true;
    }

    /// <summary>
    /// 尝试取走待应用请求：有请求且已过最小间隔才返回 true（返回时清空 pending）。
    /// <para>只登记过一次时立即可应用（不人为延迟首帧尺寸）。</para>
    /// </summary>
    public bool TryTake(long nowTimestamp, out ResizeRequest request)
    {
        request = default;
        if (!_pending) return false;

        if (_lastApplyTimestamp != 0 && _minimumIntervalTicks > 0
            && nowTimestamp - _lastApplyTimestamp < _minimumIntervalTicks)
            return false;

        _pending = false;
        _lastApplyTimestamp = nowTimestamp;
        request = new ResizeRequest(_width, _height, _dpi);
        return true;
    }

    /// <summary>会话边界清空（不释放任何资源；下次请求重新从“无历史间隔”开始）。</summary>
    public void Reset()
    {
        _pending = false;
        _lastApplyTimestamp = 0;
        _width = 0;
        _height = 0;
        _dpi = 0;
    }
}
