#nullable enable

using Card.Contract.Plan;
using Card.Contract.Ports;
using Share.SurfaceVolume;

namespace FrontEndDriven.WinForms.Paint.Carrier.UiPorts;

/// <summary>
/// WinForms 载体事实（<see cref="IPresentEvidencePort"/> 的唯一实现）：只报「本机管线装配了什么」，
/// 不报「应该用哪档」（裁决在 Card）。
/// <para>为什么读 <see cref="SurfaceCompositionRoot.Ports"/> 而不是 <c>Mode</c>：端口是能力事实
/// （有没有合成器/求值输入源），<c>Mode</c> 是已经裁决过的策略；读策略会让 Card 的裁决变成自证。</para>
/// </summary>
internal sealed class WinFormsPresentEvidencePort : IPresentEvidencePort
{
    /// <summary>进程唯一实例（事实源无状态，无需每窗口新建）。</summary>
    internal static WinFormsPresentEvidencePort Instance { get; } = new();

    /// <summary>读取当前宿主事实（纯读，无副作用）。</summary>
    public HostEvidence Read()
    {
        var ports = SurfaceCompositionRoot.Ports;
        var compositor = ports.Compositor is not null;
        var frameSource = ports.FrameSource is not null;

        // 当前 WinForms 背板来自 WM_PRINT/ DrawToBitmap/合成图采样，是模拟/内容层背板；
        // 没有任何原生模糊（DWM backdrop）能力探测证据，不得恒报 native supported=true。
        // 能力与「当前帧采样是否成功」分开：此处只声明可提供模拟背板，不声称每帧有效。
        return new HostEvidence(
            Carrier: "winforms",
            DeclaresComposition: compositor && frameSource,
            BackdropSupported: false,
            BackdropEmulated: true,
            VolumeAvailable: compositor,
            EvalTierCapability: compositor && frameSource
                ? UiEvalTier.Composite
                : frameSource
                    ? UiEvalTier.BakedFaces
                    : UiEvalTier.PageField);
    }
}
