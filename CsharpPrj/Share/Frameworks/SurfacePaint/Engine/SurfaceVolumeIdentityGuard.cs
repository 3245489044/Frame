#nullable enable

using System;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using Share.SurfaceVolume;

namespace Share.SurfacePaint.Engine;

/// <summary>组合根身份校验的结论（四态，互不折叠）。</summary>
public enum SurfaceVolumeIdentityOutcome
{
    /// <summary>还验不了（端口未就绪/引擎未配置/响应不可读）：不是失败结论，下次装配重试。</summary>
    Unverified = 0,

    /// <summary>同一份程序集实例且档位一致：验过通过（不再复查）。</summary>
    Verified = 1,

    /// <summary>ALC 分裂：两侧 <c>Share.SurfaceVolume</c> 不是同一份实例（终局结论）。</summary>
    AlcSplit = 2,

    /// <summary>ALC 同名但组合根状态未共享（终局结论）。</summary>
    ConfigurationNotShared = 3,
}

/// <summary>
/// 组合根身份守卫（启动期一次；不进像素路径）。
/// <para>
/// 宿主与引擎插件同进程、不同 ALC，而 <see cref="SurfaceCompositionRoot"/> 是静态类：若
/// <c>Share.SurfaceVolume</c> 在两个 ALC 各加载一份，则 <c>GameEditor.Host</c> 的 <c>Configure</c>
/// 写的是插件那份，本侧读的是宿主这份 —— 表现为**永远 Legacy、无异常、无日志**。
/// 本类用引擎侧自报的 ALC 名与档位判定是否同一份实例，三种结果分开处理，不压成一个失败：
/// </para>
/// <list type="number">
/// <item><description>同一份且引擎已配置：通过（不再复查）。</description></item>
/// <item><description>不同程序集实例（ALC 分裂）：记录 <see cref="SurfaceVolumeIdentityOutcome.AlcSplit"/> 事实，
/// <b>不抛</b>（启动期「验不了/验不过」都不等于启动失败；档位保持调用方写入的默认 Legacy）。</description></item>
/// <item><description>同一份但引擎尚未配置：保持 <c>Legacy</c>（不写任何档位），下次装配重试。</description></item>
/// </list>
/// <para>
/// 注意判据不是 <see cref="Assembly.Location"/>：同路径的两份副本 Location/MVID 相同，唯一能区分的是
/// ALC 名与「引擎说配了、本侧读不到」。
/// </para>
/// <para>
/// 不抛的理由（事故约束）：本方法由 <c>SurfaceRefreshHost.Ensure</c> 在 UI 线程调用，抛出会被 WinForms
/// 的消息泵/空闲回调放大成未捕获异常，把「身份验不过」升级成「窗口起不来」。故失败只落终局结论
/// （<see cref="Outcome"/>/<see cref="Detail"/>，供启动报告读取），由调用方决定如何呈现。
/// </para>
/// </summary>
public static class SurfaceVolumeIdentityGuard
{
    /// <summary>探测请求（身份端口不读参数；走既有字符串 JSON 端口）。</summary>
    private const string ProbeRequestJson = "{}";

    private static int _verified;

    /// <summary>终局结论（0 = 未验证，可重试；其余见 <see cref="SurfaceVolumeIdentityOutcome"/>）。</summary>
    private static int _outcome;

    /// <summary>最近一次判定的可定位明细（原因码 + 两侧 ALC 与程序集）。</summary>
    private static string _detail = string.Empty;

    /// <summary>「还验不了」的重试下限（毫秒）：避免每个控件装配都在 UI 线程同步探测一次。</summary>
    private const int RetryIntervalMs = 1000;

    /// <summary>下次允许探测的时刻（<see cref="Environment.TickCount64"/>）。</summary>
    private static long _nextAttemptMs;

    /// <summary>当前结论（<see cref="SurfaceVolumeIdentityOutcome.Unverified"/> = 尚可重试）。</summary>
    public static SurfaceVolumeIdentityOutcome Outcome
        => (SurfaceVolumeIdentityOutcome)Volatile.Read(ref _outcome);

    /// <summary>最近一次判定的可定位明细（原因码 + 两侧 ALC/程序集；无则空串）。</summary>
    public static string Detail => Volatile.Read(ref _detail);

    /// <summary>
    /// 校验一次（幂等、<b>不抛</b>）。引擎端口未就绪/未注册/无身份块时保持未验证，下次调用重试。
    /// </summary>
    /// <param name="call">既有 JSON 端口（<c>Engine_SurfaceVolumeIdentity</c>）。</param>
    /// <returns>本次结论；<see cref="SurfaceVolumeIdentityOutcome.AlcSplit"/> /
    /// <see cref="SurfaceVolumeIdentityOutcome.ConfigurationNotShared"/> 为终局结论，后续调用直接返回同一结论。</returns>
    public static SurfaceVolumeIdentityOutcome VerifyOnce(Func<string, string> call)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (Volatile.Read(ref _verified) != 0) return SurfaceVolumeIdentityOutcome.Verified;

        var settled = (SurfaceVolumeIdentityOutcome)Volatile.Read(ref _outcome);
        if (settled != SurfaceVolumeIdentityOutcome.Unverified) return settled;

        // 限频：未定论时每秒最多探测一次（本方法在 UI 线程的装配路径上被逐控件调用）。
        var now = Environment.TickCount64;
        if (now < Volatile.Read(ref _nextAttemptMs)) return SurfaceVolumeIdentityOutcome.Unverified;
        Volatile.Write(ref _nextAttemptMs, now + RetryIntervalMs);

        string response;
        try
        {
            response = call(ProbeRequestJson);
        }
        catch (Exception ex)
        {
            // 端口尚未可用（引擎未装载/函数未注册）：不是身份结论，保持未验证。
            Volatile.Write(ref _detail,
                "surface-volume:probe-unavailable（引擎身份端口尚不可用）: "
                + ex.GetType().Name + ":" + ex.Message);
            return SurfaceVolumeIdentityOutcome.Unverified;
        }

        if (!TryReadSnapshot(response, out var host))
        {
            Volatile.Write(ref _detail, "surface-volume:identity-unreadable（引擎身份响应不可解析或无身份块）");
            return SurfaceVolumeIdentityOutcome.Unverified;
        }

        var localAssembly = typeof(SurfaceCompositionRoot).Assembly;
        var localAlc = LoadContextName(localAssembly);
        var localMode = SurfaceCompositionRoot.Mode;

        if (!string.Equals(host.Alc, localAlc, StringComparison.Ordinal))
        {
            return Fail(
                SurfaceVolumeIdentityOutcome.AlcSplit,
                "surface-volume:alc-split（组合根双副本：Configure 写不到本侧读的那份）"
                + " hostAlc=" + host.Alc
                + " hostAssembly=" + host.Assembly + "@" + host.Location + "#" + host.Mvid
                + " localAlc=" + localAlc
                + " localAssembly=" + localAssembly.GetName().Name + "@" + localAssembly.Location
                + "#" + localAssembly.ManifestModule.ModuleVersionId.ToString("N"));
        }

        if (!host.Configured)
        {
            // ③ 同一份但还没配置：默认全关，行为保持 Legacy（不在此写档位，留给唯一写入点）。
            Volatile.Write(ref _detail,
                "surface-volume:engine-not-configured（同一份程序集，引擎尚未配置；保持 Legacy）"
                + " alc=" + localAlc);
            return SurfaceVolumeIdentityOutcome.Unverified;
        }

        var shared = SurfaceCompositionRoot.IsConfigured
            && (localMode.ProduceVolumes ? 1 : 0) == host.Produce
            && (localMode.WriteSideband ? 1 : 0) == host.Sideband
            && (localMode.ComposedPresent ? 1 : 0) == host.Composed
            && (int)localMode.ScreenEvalTier == host.Tier;

        if (!shared)
        {
            return Fail(
                SurfaceVolumeIdentityOutcome.ConfigurationNotShared,
                "surface-volume:configuration-not-shared（ALC 同名但状态未共享）"
                + " host={produce=" + host.Produce + ",sideband=" + host.Sideband
                + ",composed=" + host.Composed + ",tier=" + host.Tier + "}"
                + " local={configured=" + SurfaceCompositionRoot.IsConfigured
                + ",produce=" + localMode.ProduceVolumes + ",sideband=" + localMode.WriteSideband
                + ",composed=" + localMode.ComposedPresent + ",tier=" + (int)localMode.ScreenEvalTier + "}"
                + " alc=" + localAlc);
        }

        Volatile.Write(ref _detail, "surface-volume:verified（同一份程序集且档位一致） alc=" + localAlc);
        Volatile.Write(ref _outcome, (int)SurfaceVolumeIdentityOutcome.Verified);
        Volatile.Write(ref _verified, 1);
        return SurfaceVolumeIdentityOutcome.Verified;
    }

    /// <summary>写终局结论并返回（只写一次；后续调用读到同一结论）。</summary>
    private static SurfaceVolumeIdentityOutcome Fail(SurfaceVolumeIdentityOutcome outcome, string detail)
    {
        Volatile.Write(ref _detail, detail);
        Volatile.Write(ref _outcome, (int)outcome);
        return (SurfaceVolumeIdentityOutcome)Volatile.Read(ref _outcome);
    }

    /// <summary>ALC 名（默认 ALC 无名字 ⇒ <c>(default)</c>）：同一份程序集实例的 ALC 名必然相同。</summary>
    private static string LoadContextName(Assembly assembly)
        => AssemblyLoadContext.GetLoadContext(assembly)?.Name ?? "(default)";

    private static bool TryReadSnapshot(string? response, out HostSnapshot snapshot)
    {
        snapshot = default;
        if (string.IsNullOrEmpty(response)) return false;

        try
        {
            using var document = JsonDocument.Parse(response);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False) return false;
            if (!root.TryGetProperty("surfaceVolume", out var block) || block.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            snapshot = new HostSnapshot(
                Configured: ReadBool(block, "configured"),
                Produce: ReadInt(block, "produce"),
                Sideband: ReadInt(block, "sideband"),
                Composed: ReadInt(block, "composed"),
                Tier: ReadInt(block, "tier"),
                Alc: ReadString(block, "alc"),
                Assembly: ReadString(block, "assembly"),
                Location: ReadString(block, "location"),
                Mvid: ReadString(block, "mvid"));
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool ReadBool(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static int ReadInt(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.TryGetInt32(out var parsed) ? parsed : -1;

    private static string ReadString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) ? value.GetString() ?? string.Empty : string.Empty;

    /// <summary>引擎侧自报的身份快照（只读）。</summary>
    private readonly record struct HostSnapshot(
        bool Configured,
        int Produce,
        int Sideband,
        int Composed,
        int Tier,
        string Alc,
        string Assembly,
        string Location,
        string Mvid);
}
