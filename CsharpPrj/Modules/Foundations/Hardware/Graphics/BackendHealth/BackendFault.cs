#nullable enable

using System;

namespace Modules.Hardware.Graphics.BackendHealth;

/// <summary>
/// 失败类型（封闭枚举）。分类在**观察到失败的那段代码**赋值，不允许上层按异常消息/异常类型反推。
/// <para>2026-11-13 P2（A1）：自 Engine 的 Surface 诊断面上提，零逻辑改动
/// （成员、序号、线格式词全不变），仅类型身份与命名空间迁移；Engine 侧用别名保持调用点不变。</para>
/// </summary>
public enum BackendFaultKind
{
    None = 0,

    // ── 契约（确定性）───────────────────────────────────────────────
    /// <summary>结构体布局 / 版本 / 头字段漂移。</summary>
    ContractDrift,
    /// <summary>HLSL 编译失败（着色器源码与声明不一致）。</summary>
    ShaderCompile,
    /// <summary>着色器反射门禁（常量缓冲布局不匹配）。</summary>
    ShaderLayout,
    /// <summary>常量缓冲声明/尺寸契约错误。</summary>
    ConstantBufferContract,

    // ── 设备（瞬态 + 致命于设备）────────────────────────────────────
    DeviceRemoved,
    DeviceReset,
    DeviceHung,
    DriverInternal,

    // ── 资源/参数（确定性居多）─────────────────────────────────────
    Unsupported,
    InvalidArgument,
    /// <summary>资源创建失败（不含设备丢失的那一类：那种会被 HResult 提升为 DeviceRemoved 等）。</summary>
    ResourceCreate,
    /// <summary>目标尺寸非法（宽高 ≤0 或超上限）。</summary>
    TargetInvalid,

    // ── 输入/帧级 ─────────────────────────────────────────────────
    /// <summary>背景共享段不可用（IPC 未就绪）。</summary>
    BackdropUnavailable,
    /// <summary>背景尺寸非法。</summary>
    BackdropSizeInvalid,
    /// <summary>绘制项共享段打开失败（IPC 竞态/权限，无法区分 ⇒ Indeterminate）。</summary>
    IpcUnavailable,
    /// <summary>绘制项头不匹配（Magic/Version/ItemSize）。</summary>
    InputHeaderMismatch,

    // ── 回读/提交 ─────────────────────────────────────────────────
    /// <summary>回读 Map 返回不可用子资源：帧被丢弃，不是设备故障。</summary>
    ReadbackInvalid,
    /// <summary>回读槽位积压（GPU 追不上）。节奏问题，不是故障。</summary>
    Backlog,
    ProbeTimeout,
    ProbeBlank,
    ProbeSizeMismatch,

    // ── 发布/传输 ─────────────────────────────────────────────────
    PublishFailed,
    PortMissing,
    ParseError,

    /// <summary>未能归类（站点未提供具体种类）。</summary>
    Unknown,
}

/// <summary>失败发生在链路的哪一段。</summary>
public enum BackendFaultStage
{
    None = 0,
    /// <summary>请求解析 / 契约自检（进设备之前）。</summary>
    Preflight,
    Device,
    Shader,
    PostProcess,
    Target,
    Backdrop,
    Draw,
    Submit,
    Readback,
    Publish,
    Transport,
    Probe,
}

/// <summary>
/// 故障阶段的线格式词表（**唯一序列化点**）。
/// <para>逐成员显式登记：新增 <see cref="BackendFaultStage"/> 成员却忘了登记，类型初始化就会抛，
/// 不会把未定义词发上线让消费端静默落成 Unknown。</para>
/// </summary>
public static class BackendFaultStageWire
{
    static BackendFaultStageWire()
    {
        // 穷举校验：不是为了返回值，而是为了让「枚举多一个、词表少一个」在第一次用到时就炸。
        foreach (var stage in Enum.GetValues<BackendFaultStage>()) _ = Of(stage);
    }

    /// <summary>枚举 → 线上词。未登记即抛（不做任何兜底）。</summary>
    public static string Of(BackendFaultStage stage) => stage switch
    {
        BackendFaultStage.None => "None",
        BackendFaultStage.Preflight => "Preflight",
        BackendFaultStage.Device => "Device",
        BackendFaultStage.Shader => "Shader",
        BackendFaultStage.PostProcess => "PostProcess",
        BackendFaultStage.Target => "Target",
        BackendFaultStage.Backdrop => "Backdrop",
        BackendFaultStage.Draw => "Draw",
        BackendFaultStage.Submit => "Submit",
        BackendFaultStage.Readback => "Readback",
        BackendFaultStage.Publish => "Publish",
        BackendFaultStage.Transport => "Transport",
        BackendFaultStage.Probe => "Probe",
        _ => throw new ArgumentOutOfRangeException(nameof(stage), stage,
            "未登记的故障阶段：先在 BackendFaultStageWire 登记线格式词，再序列化"),
    };
}

/// <summary>失败的影响范围：整个设备 / 一帧 / 一张卡 / 契约。</summary>
public enum BackendFaultScope
{
    Device = 0,
    Frame,
    Card,
    Contract,
}

/// <summary>重试语义（与 <see cref="BackendFault.FatalToDevice"/> 正交）。</summary>
public enum BackendRetryClass
{
    /// <summary>未分类（仅 <see cref="BackendFaultKind.None"/> 使用）。</summary>
    None = 0,

    /// <summary>确定性：同样输入必然同样失败，无外部事件时重试次数必须恒为 0。</summary>
    Deterministic,

    /// <summary>瞬态：重试有意义（设备丢失/IPC 竞态/积压）。</summary>
    Transient,

    /// <summary>不确定：现场信息不足以区分（按次数/退避处理，不得当成"可无限重试"）。</summary>
    Indeterminate,
}

/// <summary>
/// 一次失败的值形态：类型 + 阶段 + 范围 + 重试语义 + 是否致命于设备 + 站点标签 + 原始异常信息。
/// <para><see cref="Detail"/> 只放"在哪一步失败"（稳定标签）；异常原文独立放在
/// <see cref="Message"/>/<see cref="ExceptionType"/>/<see cref="HResult"/>，不再被站点标签覆盖。</para>
/// <para>不可变值；计数/首次时刻/设备代属观测数据，由 <see cref="BackendHealthSnapshot"/> 承载，不参与分类。</para>
/// </summary>
public readonly record struct BackendFault(
    BackendFaultKind Kind,
    BackendFaultStage Stage,
    BackendFaultScope Scope,
    BackendRetryClass RetryClass,
    bool FatalToDevice,
    string Detail,
    int HResult = 0,
    string ExceptionType = "",
    string Message = "")
{
    /// <summary>无故障。</summary>
    public static readonly BackendFault None = default;

    public bool IsNone => Kind == BackendFaultKind.None;

    /// <summary>稳定失败码（引擎侧命名空间 <c>engine.</c>；与 SurfacePaint.Contracts 的 reason code 映射见实施记录）。</summary>
    public string Code => BackendFaultCode.Of(Kind);

    /// <summary>故障身份（Kind+Stage+Scope）：同一次故障在连续重试中必须保持不变。</summary>
    public string Signature => Code + "/" + (int)Stage + "/" + Scope;

    /// <summary>设备级致命故障（只有它为 true 才允许"重建设备"）。</summary>
    public bool IsDeviceFatal => FatalToDevice;

    public BackendFault WithDetail(string detail) => this with { Detail = detail };
}

/// <summary>失败分类的唯一入口：站点给"做了什么"，HResult 只用来判定设备级/确定性（不看消息文本、不看异常类名）。</summary>
public static class BackendFaults
{
    private const uint DeviceRemoved = 0x887A0005;
    private const uint DeviceHung = 0x887A0006;
    private const uint DeviceReset = 0x887A0007;
    private const uint DriverInternal = 0x887A0020;
    private const uint Unsupported = 0x887A0004;
    private const uint InvalidArg = 0x80070057;
    private const uint NotImplemented = 0x80004001;
    private const uint OutOfMemory = 0x8007000E;

    // legacy D3D9 口径：旧封装/兼容层会把同一类「设备级丢失」以这些码冒出来。
    // 引擎线与 Surface 线必须同判；只在引擎线认它们，会让同一错误码在两条渲染线上得到相反处置。
    private const uint D3DErrDeviceLost = 0x88760868;
    private const uint D3DErrDeviceNotReset = 0x88760869;
    private const uint D3DErrDeviceRemoved = 0x88760870;
    private const uint D3DErrDriverInternalError = 0x88760874;

    /// <summary>
    /// 设备级 HRESULT 判定（**唯一实现**）：引擎线 <c>DeviceRecoveryPolicy.IsDeviceLevel</c> 直接委托本方法，
    /// 两条渲染线不再各持一张白名单。
    /// </summary>
    public static bool IsDeviceLevel(int hResult) => DeviceLevelKind(unchecked((uint)hResult)) is not null;

    /// <summary>设备级 HRESULT → 故障种类；不在设备级集合内返回 null（判定与分类同一张表）。</summary>
    private static BackendFaultKind? DeviceLevelKind(uint hr) => hr switch
    {
        DeviceRemoved or D3DErrDeviceRemoved => BackendFaultKind.DeviceRemoved,
        DeviceReset or D3DErrDeviceLost or D3DErrDeviceNotReset => BackendFaultKind.DeviceReset,
        DeviceHung => BackendFaultKind.DeviceHung,
        DriverInternal or D3DErrDriverInternalError => BackendFaultKind.DriverInternal,
        _ => null,
    };

    public static BackendFault Of(
        BackendFaultKind kind, BackendFaultStage stage, BackendFaultScope scope,
        BackendRetryClass retryClass, bool fatalToDevice, string detail)
        => new(kind, stage, scope, retryClass, fatalToDevice, detail ?? string.Empty);

    /// <summary>
    /// 站点分类：<paramref name="declaredKind"/> 是"这一步在做的事"（不是异常类型）；
    /// 设备级 HResult 会**覆盖**声明种类（设备丢失优先于任何站点语义）。
    /// <para><paramref name="detail"/> 是站点标签，异常原文（HResult/类型/消息）另存三字段，二者不再互相覆盖。</para>
    /// </summary>
    public static BackendFault FromException(
        Exception exception,
        BackendFaultKind declaredKind,
        BackendFaultStage stage,
        BackendFaultScope scope,
        BackendRetryClass declaredRetryClass,
        string? detail = null)
    {
        var hr = unchecked((uint)exception.HResult);
        var site = detail ?? string.Empty;
        var exceptionType = exception.GetType().Name;
        var message = Flatten(exception.Message);

        BackendFault Build(BackendFaultKind kind, BackendFaultStage at, BackendFaultScope target, BackendRetryClass retry, bool fatal)
            => new(kind, at, target, retry, fatal, site, exception.HResult, exceptionType, message);

        // 设备级优先于站点语义：DXGI 四码与 legacy D3D9 四码同一张表（DeviceLevelKind）。
        if (DeviceLevelKind(hr) is { } deviceKind)
            return Build(deviceKind, BackendFaultStage.Device, BackendFaultScope.Device,
                BackendRetryClass.Transient, true);

        // 设备级之外：只有"明确表示输入非法/不支持"的返回码才是确定性。
        var retryClass = declaredRetryClass;
        var kind = declaredKind;
        switch (hr)
        {
            case Unsupported:
                kind = BackendFaultKind.Unsupported;
                retryClass = BackendRetryClass.Deterministic;
                break;
            case InvalidArg:
                kind = BackendFaultKind.InvalidArgument;
                retryClass = BackendRetryClass.Deterministic;
                break;
            case NotImplemented:
                kind = BackendFaultKind.Unsupported;
                retryClass = BackendRetryClass.Deterministic;
                break;
            case OutOfMemory:
                retryClass = BackendRetryClass.Indeterminate;
                break;
        }

        return Build(kind, stage, scope, retryClass, false);
    }

    /// <summary>确定性契约故障（站点已判定，不经异常）。</summary>
    public static BackendFault Deterministic(BackendFaultKind kind, BackendFaultStage stage, BackendFaultScope scope, string detail)
        => new(kind, stage, scope, BackendRetryClass.Deterministic, false, detail);

    /// <summary>瞬态故障（站点已判定，不经异常）。</summary>
    public static BackendFault Transient(BackendFaultKind kind, BackendFaultStage stage, BackendFaultScope scope, string detail)
        => new(kind, stage, scope, BackendRetryClass.Transient, false, detail);

    /// <summary>不确定故障（现场信息不足；按退避处理，超过尝试上限转降级）。</summary>
    public static BackendFault Indeterminate(BackendFaultKind kind, BackendFaultStage stage, BackendFaultScope scope, string detail)
        => new(kind, stage, scope, BackendRetryClass.Indeterminate, false, detail);

    internal static string Flatten(string? text)
        => (text ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
}

/// <summary>失败种类 → 稳定码（唯一映射点；引擎命名空间 <c>engine.</c>）。</summary>
public static class BackendFaultCode
{
    public static string Of(BackendFaultKind kind) => kind switch
    {
        BackendFaultKind.None => string.Empty,
        BackendFaultKind.ContractDrift => "engine.contract.drift",
        BackendFaultKind.ShaderCompile => "engine.shader.compile",
        BackendFaultKind.ShaderLayout => "engine.shader.layout",
        BackendFaultKind.ConstantBufferContract => "engine.shader.constant-buffer",
        BackendFaultKind.DeviceRemoved => "engine.device.removed",
        BackendFaultKind.DeviceReset => "engine.device.reset",
        BackendFaultKind.DeviceHung => "engine.device.hung",
        BackendFaultKind.DriverInternal => "engine.device.driver-internal",
        BackendFaultKind.Unsupported => "engine.device.unsupported",
        BackendFaultKind.InvalidArgument => "engine.argument.invalid",
        BackendFaultKind.ResourceCreate => "engine.resource.create",
        BackendFaultKind.TargetInvalid => "engine.target.invalid",
        BackendFaultKind.BackdropUnavailable => "engine.backdrop.unavailable",
        BackendFaultKind.BackdropSizeInvalid => "engine.backdrop.size-invalid",
        BackendFaultKind.IpcUnavailable => "engine.ipc.unavailable",
        BackendFaultKind.InputHeaderMismatch => "engine.input.header-mismatch",
        BackendFaultKind.ReadbackInvalid => "engine.readback.invalid",
        BackendFaultKind.Backlog => "engine.readback.backlog",
        BackendFaultKind.ProbeTimeout => "engine.probe.timeout",
        BackendFaultKind.ProbeBlank => "engine.probe.blank",
        BackendFaultKind.ProbeSizeMismatch => "engine.probe.size-mismatch",
        BackendFaultKind.PublishFailed => "engine.publish.failed",
        BackendFaultKind.PortMissing => "engine.port.missing",
        BackendFaultKind.ParseError => "engine.request.parse-error",
        _ => "engine.unknown",
    };
}
