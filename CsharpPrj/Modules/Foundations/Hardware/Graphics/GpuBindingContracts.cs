using System;

namespace Modules.Hardware.Graphics;

/// <summary>
/// 一次 GPU 资源绑定的结果三态。
/// <para>除 <see cref="Bound"/> 之外都是失败：失败必须带「哪一处入口」与「为什么」，
/// 不允许用"方法没有返回值"把未实现的绑定伪装成成功（<c>axioms:AX.NoSilentOutlet</c>）。</para>
/// </summary>
public enum GpuBindingStatus
{
    /// <summary>资源已交给后端并完成绑定。</summary>
    Bound,

    /// <summary>资源不是本后端认识的具体类型（跨后端对象、第三方实现、null）。</summary>
    UnsupportedResource,

    /// <summary>资源是本后端类型，但后端侧资源缺失（例如纹理尚未创建 SRV、原生句柄为空）。</summary>
    BackendResourceMissing,
}

/// <summary>
/// 绑定结果：<see cref="GpuBindingStatus.Bound"/> 之外一律携带 <see cref="Entry"/> 与 <see cref="Detail"/>。
/// <para>该结构的构造入口只有 <see cref="Bound"/> / <see cref="Rejected"/> 两个静态工厂，
/// 因此"失败但没有原因"在类型层面写不出来。</para>
/// </summary>
public readonly record struct GpuBindingResult(GpuBindingStatus Status, string Entry, string Detail)
{
    /// <summary>是否真的绑上了。</summary>
    public bool IsBound => Status == GpuBindingStatus.Bound;

    /// <summary>成功：只记入口，不记原因。</summary>
    public static GpuBindingResult Bound(string entry) => new(GpuBindingStatus.Bound, entry, string.Empty);

    /// <summary>失败：入口 + 原因都必填（空白即视为契约违规，由调用方负责给全）。</summary>
    public static GpuBindingResult Rejected(GpuBindingStatus status, string entry, string detail)
    {
        if (status == GpuBindingStatus.Bound)
            throw new ArgumentOutOfRangeException(nameof(status), status, "Bound 是成功态，不是拒绝态");
        return new GpuBindingResult(status, entry, detail);
    }

    public override string ToString() =>
        IsBound ? $"bound entry={Entry}" : $"rejected status={Status} entry={Entry} detail={Detail}";
}

/// <summary>
/// 绑定失败账：<see cref="IGpuBindingPort"/> 的实现必须把每一次非 Bound 结果记进来。
/// <para>账本只有 <see cref="Record"/> 一个写入点；<see cref="Describe"/> 是给日志/诊断行用的可判据文本
/// （计数 + 最近一次原因），因此"绑不上但一个字都没有"在结构上不再可能。</para>
/// <para>线程契约：绑定由录制线程串行调用，账本不加锁。</para>
/// </summary>
public sealed class GpuBindingLedger
{
    private long _bound;
    private long _unsupported;
    private long _missing;
    private GpuBindingResult? _lastFault;

    /// <summary>成功绑定次数。</summary>
    public long Bound => _bound;

    /// <summary>资源类型不被后端支持次数。</summary>
    public long Unsupported => _unsupported;

    /// <summary>后端资源缺失次数。</summary>
    public long Missing => _missing;

    /// <summary>失败总数（= Unsupported + Missing）。</summary>
    public long Rejected => _unsupported + _missing;

    /// <summary>是否发生过任何绑定拒绝。</summary>
    public bool HasFault => _lastFault.HasValue;

    /// <summary>最近一次拒绝结果；从未拒绝为 null。</summary>
    public GpuBindingResult? LastFault => _lastFault;

    /// <summary>记账（唯一写入口）。</summary>
    public void Record(in GpuBindingResult result)
    {
        switch (result.Status)
        {
            case GpuBindingStatus.Bound:
                _bound++;
                return;
            case GpuBindingStatus.UnsupportedResource:
                _unsupported++;
                break;
            default:
                _missing++;
                break;
        }

        _lastFault = result;
    }

    /// <summary>可判据单行：计数 + 最近一次原因（无失败时为 <c>ok</c>）。</summary>
    public string Describe()
    {
        if (_lastFault is not { } fault)
            return $"ok bound={_bound} rejected=0";

        return $"bound={_bound} rejected={Rejected} unsupported={_unsupported} missing={_missing} "
               + $"lastStatus={fault.Status} lastEntry={fault.Entry} lastDetail={fault.Detail}";
    }
}

/// <summary>
/// GPU 资源绑定端口（载体中立）：<b>绑定是必须回答结果的契约</b>。
/// <para>实现方（任一渲染后端）对每次绑定必须返回 <see cref="GpuBindingResult"/>，并把非 Bound 结果记入
/// <see cref="Ledger"/>；"空方法体 + 不记录"的静默出口不满足本契约
/// （<c>axioms:AX.NoSilentOutlet</c>：未实现/降级必须显式表达）。</para>
/// <para>资源以 <see cref="object"/> 承载：本工程（Frame）不引用任何引擎/后端类型，
/// 具体类型判定在实现方完成，判定失败即 <see cref="GpuBindingStatus.UnsupportedResource"/>。</para>
/// </summary>
public interface IGpuBindingPort
{
    /// <summary>绑定结果账本（失败必然可见的唯一载体）。</summary>
    GpuBindingLedger Ledger { get; }

    /// <summary>绑定着色器（含输入布局）。</summary>
    GpuBindingResult BindShader(object shader);

    /// <summary>绑定顶点缓冲到指定输入槽（0 = 几何，1 = 实例）。</summary>
    GpuBindingResult BindVertexBuffer(object buffer, int inputSlot);

    /// <summary>绑定索引缓冲。</summary>
    GpuBindingResult BindIndexBuffer(object buffer);

    /// <summary>绑定像素着色器纹理到指定槽。</summary>
    GpuBindingResult BindTexture(int slot, object texture);

    /// <summary>绑定计算着色器。</summary>
    GpuBindingResult BindComputeShader(object shader);

    /// <summary>绑定计算阶段的无序访问视图到指定槽。</summary>
    GpuBindingResult BindUnorderedAccessView(int slot, object view);

    /// <summary>绑定计算阶段的结构化缓冲到指定槽。</summary>
    GpuBindingResult BindStructuredBuffer(int slot, object buffer);

    /// <summary>把 CPU 行数据写入纹理（逐行 pitch 由调用方给出）。</summary>
    GpuBindingResult WriteTexture(object texture, IntPtr data, int rowPitch);
}
