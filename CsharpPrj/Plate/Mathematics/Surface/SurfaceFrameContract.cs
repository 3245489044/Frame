#nullable enable

using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MathematicalAlgorithms.Surface;

/// <summary>
/// UI 帧契约（Engine 与 Frame 唯一事实源）：magic/version/头布局/上限/共享内存命名。
/// <para>两侧启动自检：<see cref="Validate"/> 失败即 fail-fast（禁静默使用旧帧）。</para>
/// </summary>
public static class SurfaceFrameContract
{
    /// <summary>绘制项汇聚面 magic（'WFSD'）。</summary>
    public const uint DrawMagic = 0x44534657;

    /// <summary>帧输出面 magic（'WFSF'）。</summary>
    public const uint FrameMagic = 0x46534657;

    /// <summary>契约版本（v2：请求新增 backdrop 段；不匹配 ⇒ contract-version-mismatch）。</summary>
    public const int Version = 2;

    /// <summary>绘制头部字节数。</summary>
    public const int HeaderSize = 64;

    /// <summary>单帧绘制项上限。</summary>
    public const int MaxItems = 8192;

    /// <summary>单批最多卡片数（更长的帧由调用方拆批，保证每帧 1–3 次跨边界调用）。</summary>
    public const int MaxBatchCards = 32;

    /// <summary>单边像素上限。</summary>
    public const int MaxDimension = 8192;

    /// <summary>绘制项字节数（布局断言的唯一数值）。</summary>
    public const int ItemSize = 56;

    /// <summary>绘制项共享内存前缀。</summary>
    public const string DrawShmPrefix = "Local\\WF_SurfaceDraw_";

    /// <summary>帧输出共享内存前缀。</summary>
    public const string FrameShmPrefix = "Local\\WF_SurfaceFrame_";

    /// <summary>贴图共享内存前缀（预留）。</summary>
    public const string TextureShmPrefix = "Local\\WF_SurfaceTexture_";

    /// <summary>启动自检：布局/常量一致才允许运行。</summary>
    public static void Validate()
    {
        var actual = Marshal.SizeOf<SurfaceDrawItem>();
        if (actual != ItemSize)
        {
            throw new InvalidOperationException(
                $"SurfaceDrawItem 布局漂移：期望 {ItemSize} 字节，实际 {actual} 字节");
        }

        if (Marshal.SizeOf<SurfaceDrawHeader>() != HeaderSize)
        {
            throw new InvalidOperationException(
                $"SurfaceDrawHeader 布局漂移：期望 {HeaderSize} 字节，实际 {Marshal.SizeOf<SurfaceDrawHeader>()} 字节");
        }

        if (Marshal.SizeOf<SurfaceFrameHeader>() != HeaderSize)
        {
            throw new InvalidOperationException(
                $"SurfaceFrameHeader 布局漂移：期望 {HeaderSize} 字节，实际 {Marshal.SizeOf<SurfaceFrameHeader>()} 字节");
        }
    }

    /// <summary>内容指纹（SHA256，十六进制小写）。</summary>
    public static string Fingerprint(ReadOnlySpan<byte> payload)
        => Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

    /// <summary>文本指纹（UTF8）。</summary>
    public static string Fingerprint(string text)
        => Fingerprint(Encoding.UTF8.GetBytes(text ?? string.Empty));

    /// <summary>帧 token 文件名安全化（共享内存名只含字母数字与下划线）。</summary>
    public static string SafeToken(string token)
    {
        var builder = new StringBuilder(token.Length);
        foreach (var ch in token)
        {
            builder.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        }

        return builder.Length == 0 ? "empty" : builder.ToString();
    }

    /// <summary>
    /// 缺值判据单点：文本字段（空串）与段引用（<see cref="SurfaceFrameBand.None"/>）共用同一口径，
    /// 禁各写一套 emptiness 判断。
    /// </summary>
    internal static bool IsBlank(string? text) => string.IsNullOrEmpty(text);

    /// <summary>单边像素是否在契约上限内（尺寸判据的唯一比较点）。</summary>
    public static bool IsValidDimension(int value) => value > 0 && value <= MaxDimension;

    /// <summary>
    /// 视口是否合法（宽高两边的唯一判据）：解析器、设备宿主、预建段都调这里，
    /// 不再各写一遍 <c>w &lt;= 0 || w &gt; MaxDimension || h …</c>（旧实现有 4 份，改上限要改 4 处）。
    /// </summary>
    public static bool IsValidViewport(int width, int height)
        => IsValidDimension(width) && IsValidDimension(height);

    /// <summary>
    /// 读输出段头并校验：magic / 版本 / 长度 三项任一不符即「无该帧」，返回 false（缺值唯一表示）。
    /// <para><paramref name="capacity"/> ≥ 0 时另判段容量（池化段有上界，外部段传 -1 不判）。</para>
    /// </summary>
    public static bool TryReadFrameHeader(in SurfaceFrameHeader header, int capacity, out int length)
    {
        length = header.Length;
        if (header.Magic != FrameMagic || header.Version != Version || header.Length <= 0) return false;
        return capacity < 0 || header.Length <= capacity;
    }
}

/// <summary>
/// 引擎帧状态的**对外词表单源**（S3）：原因词、瞬态判据、Refresh 产物词都在这里。
/// <para>新增一个状态时只改「引擎枚举 + 本表」两处；旧实现是枚举 → Vocab → ToArtifact → 瞬态集合 → Host 字段共 4–5 处，
/// 任一处漏改就静默降级。</para>
/// <para>本类型只放字符串与布尔判据，不引用 <c>Strategy.Refresh</c>（Frame 层不得反向依赖上层）。</para>
/// </summary>
public static class SurfaceFrameStatusVocabulary
{
    /// <summary>未就绪（回读未完成/上一拍未出帧）：节奏问题，下一拍再来。</summary>
    public const string NotReady = "frame-not-ready";

    /// <summary>回读队列满：节奏问题，但不是「还没画完」。</summary>
    public const string Backlogged = "readback-backlogged";

    /// <summary>
    /// 显存准入拒绝：staging 预算硬上限不满足，本拍未提交。
    /// <para>与 <see cref="Backlogged"/> 分开：满态是队列深度问题（降频可解），本态是工作集超出预算（需收缩资源）。
    /// 两者都必须进瞬态集合，否则会把「下一拍自然重试」误判成真实故障。</para>
    /// </summary>
    public const string MemoryPressure = "readback-memory-pressure";

    /// <summary>
    /// 新通道首拍：本拍已提交，但没有「上一拍」可读（首帧尚未完成）。
    /// <para>与 <see cref="NotReady"/> 的区别是交付账本语义：首拍不构成「同 token 仍在渲染」，
    /// 不得据此把该键放进在途宽限（否则下一拍不提交，首帧被 500ms 宽限拖住）。</para>
    /// </summary>
    public const string Warming = "frame-warming";

    /// <summary>
    /// 新通道预热**停滞**：本泳道至今没有任何已交付帧，且已超过预热上限。
    /// <para>失败只在上限被跨过的那一拍记一条（带 warmStallMs）；此后每拍只累加停滞拍数，
    /// 仍返回本词（瞬态）——不能每拍回一次 <see cref="Failed"/>，否则一次 resize 会打穿失败率判据。</para>
    /// </summary>
    public const string WarmingStalled = "frame-warming-stalled";

    /// <summary>本拍被外部取消：未完成，不是失败。</summary>
    public const string Canceled = "canceled";

    /// <summary>批量响应少卡（配对侧原因码；生产方为批量桥）。</summary>
    public const string BatchCardMissing = "batch-card-missing";

    /// <summary>设备丢失：瞬时但致命到设备，恢复完成前每帧都是它。</summary>
    public const string DeviceLost = "device-lost";

    /// <summary>确定性故障：引擎路径停用，交给 CPU。</summary>
    public const string CpuFallback = "cpu-fallback";

    /// <summary>其余失败的统一兜底词（不是静默兜底：故障码本身由 <c>SurfaceFault</c> 携带）。</summary>
    public const string Failed = "engine-error";

    /// <summary>Refresh 产物侧的原因词（与原因词一一对应，避免两处各拼一次前缀）。</summary>
    public const string ArtifactNotReady = "surface-frame:not-ready";

    /// <inheritdoc cref="ArtifactNotReady"/>
    public const string ArtifactDeferred = "surface-frame:deferred";

    /// <inheritdoc cref="ArtifactNotReady"/>
    public const string ArtifactCpuFallback = "surface-frame:cpu-fallback";

    /// <inheritdoc cref="ArtifactNotReady"/>
    public const string ArtifactDeviceLost = "surface-frame:device-lost";

    /// <inheritdoc cref="ArtifactNotReady"/>
    public const string ArtifactFailed = "surface-frame:failed";

    /// <summary>
    /// 本拍因交付账本处于冷却期而未提交：节奏问题，下一拍自然重试。
    /// <para>**不是降级**：冷却只抑制「对同一目标的重新提交」，不代表这一帧画坏了；
    /// 以前借用瞬态降级码，导致冷却拍被计成降级并触发 CPU 回退。</para>
    /// </summary>
    public const string Cooldown = "cooldown";

    /// <summary>瞬态失败经软限升级为降级时的原因前缀（形如 <c>degrade-escalation|frame-not-ready</c>，与分段语法同符）。</summary>
    public const string DegradeEscalation = "degrade-escalation";

    /// <summary>槽位被节流跳过（尺寸/成本 pacing）：本拍没画该槽，下一拍可再来，属瞬态。</summary>
    public const string SlotPaced = "slot-paced";

    /// <summary>瞬态原因集合（**唯一判据**）：只有这些码表示「下一拍再来」，其余按真实故障处置。</summary>
    public static bool IsTransient(string? reason)
        => reason is NotReady or Backlogged or MemoryPressure or Canceled or Warming or WarmingStalled or Cooldown or SlotPaced;
}

/// <summary>
/// 一帧的共享段引用：<see cref="None"/> 是唯一的「本帧无该段」表示（禁再用空串/0/布尔三态并存）。
/// </summary>
public readonly struct SurfaceFrameBand
{
    private readonly string? _name;

    private SurfaceFrameBand(string name) => _name = name;

    /// <summary>无该段。</summary>
    public static SurfaceFrameBand None => default;

    /// <summary>段名（无该段 ⇒ 空串）。</summary>
    public string Name => _name ?? string.Empty;

    /// <summary>是否有该段。</summary>
    public bool Present => !SurfaceFrameContract.IsBlank(_name);

    /// <summary>由段名构造；空名 ⇒ <see cref="None"/>。</summary>
    public static SurfaceFrameBand Of(string? name)
        => SurfaceFrameContract.IsBlank(name) ? default : new SurfaceFrameBand(name!);
}

/// <summary>
/// 背板命名段的身份（= 段缓存键，也是线格式里同一组事实的唯一命名）：版本 + 内容尺寸 + 裁片原点。
/// </summary>
public readonly record struct SurfaceBackdropKey(long Version, int WidthPx, int HeightPx, int CropXPx, int CropYPx);

/// <summary>
/// 帧信封（Frame→Engine 的**唯一**帧结构）：视口、令牌、条目区间与各段引用。
/// <para>缺值只有一种表示：字符串 = <see cref="string.Empty"/>，段 = <see cref="SurfaceFrameBand.None"/>，倍率 = 0。</para>
/// </summary>
public readonly record struct SurfaceFrameEnvelope(
    string FrameToken,
    string LightToken,
    string Quality,
    int Width,
    int Height,
    int Dpi,
    int ItemOffset,
    int ItemCount,
    SurfaceFrameBand Items,
    SurfaceFrameBand Output,
    float GlassBlurSigmaDip)
{
    /// <summary>
    /// 生产者身份（卡级、跨拍稳定；空 ⇒ 不携带）。引擎把它挂在回读帧上，
    /// 使读取方可以按 owner 认领「同一张卡上一拍的提交」，而不是要求内容 token 逐字符同期。
    /// </summary>
    public string Subject { get; init; } = string.Empty;

    /// <summary>视口是否合法（尺寸判据单点 = <see cref="SurfaceFrameContract.IsValidDimension"/>）。</summary>
    public bool HasViewport
        => SurfaceFrameContract.IsValidDimension(Width) && SurfaceFrameContract.IsValidDimension(Height);

    /// <summary>本帧是否带玻璃模糊声明（0 = 无玻璃）。</summary>
    public bool HasGlassBlur => GlassBlurSigmaDip > 0f;
}

/// <summary>绘制项共享内存头部（64 字节）。</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct SurfaceDrawHeader
{
    public uint Magic;
    public ushort Version;
    public ushort ItemSize;
    public int Count;
    public int Width;
    public int Height;
    public int Dpi;
    public int Reserved;
    public int Reserved1;
    public ulong TokenA;
    public ulong TokenB;
    public ulong Reserved2;
    public ulong Reserved3;
}

/// <summary>帧输出共享内存头部（64 字节；像素紧随其后）。</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct SurfaceFrameHeader
{
    public uint Magic;
    public ushort Version;
    public ushort Reserved;
    public int Width;
    public int Height;
    public int Stride;
    public int Length;
    public int Reserved2;
    public int Reserved3;
    public ulong TokenA;
    public ulong TokenB;
    public ulong Reserved4;
    public ulong Reserved5;
}
