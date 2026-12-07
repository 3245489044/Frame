#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Windows.Forms;
using Card.Contract.Plan;
using Card.Contract.Ports;
using Card.Visual;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.WinForms.Paint.Carrier.Execution;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.UiPorts;

namespace FrontEndDriven.WinForms.Paint.Carrier.Planning;

/// <summary>
/// 窗口级计划宿主（**唯一装配点**）：Card 声明 → <see cref="UiCompositionRoot"/> → 计划 / 执行指令。
/// <para>为什么需要：宿主此前没有任何「计划」入口，通道/像素归属/透明度只能各判一次；本类保证
/// 每进程只裁决一次（缓存键 = 声明指纹 + 宿主事实 + 覆盖集），像素路径只读结果。</para>
/// <para>失败姿态：声明产物缺失/不可用 ⇒ 返回 null 并记账 <c>UiCardPlan_unavailable</c>（禁伪造计划）。</para>
/// </summary>
internal static class CardUiPlanHost
{
    private const string ArtifactName = "ui-surface.generated.json";

    private static readonly object Gate = new();
    private static readonly ConcurrentDictionary<string, WeakReference<Control>> Controls = new(StringComparer.Ordinal);

    private static UiCompositionRoot? _root;
    private static WinFormsUiExecutionPort? _port;
    private static string? _artifactPath;
    private static string? _resolvedArtifactPath;
    private static string? _unavailableReason;
    private static DateTime _artifactStamp;
    private static long _artifactLength = -1;
    private static DateTime _artifactStatAtUtc = DateTime.MinValue;
    private static readonly TimeSpan ArtifactStatTtl = TimeSpan.FromMilliseconds(500);
    private static HostEvidence _host = HostEvidence.Conservative;
    private static string _preferenceFingerprint = string.Empty;
    private static bool _reported;

    /// <summary>本进程唯一的 UI 计划（未装载声明 ⇒ null）。</summary>
    internal static UiPlan? TryPlan() => TryRoot()?.Plan;

    /// <summary>
    /// 本进程唯一的呈现计划（计划 + 表面的同一读点；未装载声明 ⇒ null）。
    /// <para>宿主诊断/门禁只读本值，禁再分别拼 <see cref="UiPlan"/> 与 <see cref="SurfacePlan"/>。</para>
    /// </summary>
    internal static UiPresentationPlan? TryPresentation() => TryRoot()?.Presentation;

    /// <summary>
    /// 声明页底色（0xAARRGGBB；null = 未声明或计划不可用）。
    /// <para>宿主只读计划：禁自行解析 CSS/声明文本（同一事实两处解析 = 两处可分歧）。</para>
    /// </summary>
    internal static uint? PageColorArgb() => TryRoot()?.Surface.PageColorArgb;

    /// <summary>
    /// 本进程唯一的逐槽写出口决策源（Card 计划；未装载声明 ⇒ null，禁伪造）。
    /// <para>Frame 侧只读本值：禁在宿主再判「透不透 / 用哪个出口」。</para>
    /// </summary>
    internal static IUiSurfaceDecisionSource? DecisionSource() => TryRoot()?.Surface;

    /// <summary>按槽取写出口决策（未登记/未装载 ⇒ null，调用方显式处置）。</summary>
    /// <param name="slot">材质槽。</param>
    internal static UiSurfaceDecision? SurfaceDecisionFor(string? slot)
        => string.IsNullOrEmpty(slot) ? null : DecisionSource()?.DecisionFor(slot!);

    /// <summary>
    /// 执行「不落笔」指令（surface=none）：计划可用时经 <see cref="IUiExecutionPort.Apply"/> 执行。
    /// </summary>
    /// <param name="control">目标控件。</param>
    /// <param name="slot">声明槽名。</param>
    internal static bool TryExecuteNone(Control control, string? slot)
    {
        var root = TryRoot();
        if (root is null || control.IsDisposed) return false;

        var key = SurfaceAmbient.IdOf(control);
        Controls[key] = new WeakReference<Control>(control);
        var plan = root.Execute(key, new[] { new UiControlTarget(key, slot ?? string.Empty) });

        var port = _port ??= new WinFormsUiExecutionPort(ResolveControl);
        return port.TryApplyNone(plan, key, out _);
    }

    private static Control? ResolveControl(string key)
        => Controls.TryGetValue(key, out var reference) && reference.TryGetTarget(out var control) && !control.IsDisposed
            ? control
            : null;

    private static UiCompositionRoot? TryRoot()
    {
        try
        {
            if (!TryReadArtifactStat(out var path, out var stamp, out var length))
            {
                Report(_resolvedArtifactPath is null ? "card-declaration-not-found" : "card-declaration-stat-failed");
                return null;
            }

            // 宿主事实进缓存键：端口装配前后能力不同（未注入合成器 ⇒ 只能 Legacy），必须重裁一次。
            var host = WinFormsPresentEvidencePort.Instance.Read();
            // 用户覆盖也进缓存键：计划由「声明 + 宿主事实 + 覆盖」共同决定，覆盖变了计划必须重裁。
            var overrides = WinFormsUserPreferencePort.Instance.ReadAll();
            var preferenceFingerprint = FingerprintOf(overrides);
            lock (Gate)
            {
                if (_root is not null && string.Equals(_artifactPath, path, StringComparison.OrdinalIgnoreCase)
                    && _artifactStamp == stamp && _artifactLength == length && _host == host
                    && string.Equals(_preferenceFingerprint, preferenceFingerprint, StringComparison.Ordinal))
                {
                    return _root;
                }

                try
                {
                    var asset = UiVisualAssetLoader.LoadFile(path);
                    if (!asset.IsUsable || asset.Declaration is null)
                    {
                        _root = null;
                        Report("card-declaration-unusable:" + string.Join(",", asset.Issues));
                        return null;
                    }

                    // 只把声明 overrides 段登记过的键交给 Card：未登记键由宿主丢弃，值域仍由 Card 判。
                    _root = UiCompositionRoot.CreateFromOverrides(
                        asset.Declaration, host, AllowedOverrides(asset.Declaration, overrides));
                    _artifactPath = path;
                    _artifactStamp = stamp;
                    _artifactLength = length;
                    _host = host;
                    _preferenceFingerprint = preferenceFingerprint;
                    _unavailableReason = null;
                    _reported = false;
                    return _root;
                }
                catch (Exception error)
                {
                    _root = null;
                    Report("card-declaration-load-failed:" + error.GetType().Name);
                    return null;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or NotSupportedException)
        {
            // 目录扫描/文件 stat 属外部 I/O：瞬时占用、权限或路径错误不得沿绘制/裁决路径抛出。
            Report("card-declaration-io-failed:" + error.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// 产物路径只解析一次；帧级 stat 限频，避免每个槽/每次决策都向上遍历 12 层目录并重复 new FileInfo。
    /// 产物被删除后保留缓存路径继续尝试 stat；不存在时每 TTL 才重新搜索，支持构建后补出现。
    /// </summary>
    private static bool TryReadArtifactStat(out string path, out DateTime stamp, out long length)
    {
        path = _resolvedArtifactPath ??= FindArtifact();
        stamp = default;
        length = -1;
        if (path is null) return false;

        var now = DateTime.UtcNow;
        if (now - _artifactStatAtUtc < ArtifactStatTtl && _artifactLength >= 0)
        {
            stamp = _artifactStamp;
            length = _artifactLength;
            return true;
        }

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                _artifactStatAtUtc = DateTime.MinValue;
                _resolvedArtifactPath = null;
                return false;
            }

            info.Refresh();
            stamp = info.LastWriteTimeUtc;
            length = info.Length;
            _artifactStamp = stamp;
            _artifactLength = length;
            _artifactStatAtUtc = now;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _artifactStatAtUtc = DateTime.MinValue;
            throw;
        }
    }

    /// <summary>按确定性顺序找唯一产物（只在首次或产物消失后调用；同一次失败只记一条）。</summary>
    private static string? FindArtifact()
        => FindFrom(AppContext.BaseDirectory) ?? FindFrom(Directory.GetCurrentDirectory());

    private static string? FindFrom(string? start)
    {
        if (string.IsNullOrWhiteSpace(start)) return null;
        var directory = new DirectoryInfo(start);
        for (var depth = 0; directory is not null && depth < 12; depth++)
        {
            foreach (var candidate in Candidates(directory.FullName))
            {
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }

            directory = directory.Parent;
        }

        return null;
    }

    private static IEnumerable<string> Candidates(string directory)
    {
        yield return Path.Combine(directory, "config", ArtifactName);
        yield return Path.Combine(directory, "Projects", "Card", "BuildOutput", "Declaration", "Debug", "config", ArtifactName);
        yield return Path.Combine(directory, "Projects", "Card", "BuildOutput", "Declaration", "Release", "config", ArtifactName);
    }

    /// <summary>
    /// 按声明 overrides 段过滤用户覆盖：只放行「已登记键 + 落在声明值域内」的项。
    /// <para>为什么在宿主做这一步：端口只负责读原值，越过声明边界会让 Card 的 fail-fast 变成
    /// 「整个计划不可用」；过滤后越域项等价于未设置，计划回落到声明默认值。</para>
    /// </summary>
    private static IReadOnlyDictionary<string, string> AllowedOverrides(
        UiVisualDeclaration declaration,
        IReadOnlyDictionary<string, string> raw)
    {
        if (raw.Count == 0) return raw;

        var allowed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rule in declaration.Overrides)
        {
            if (!raw.TryGetValue(rule.Key, out var value)) continue;

            foreach (var candidate in rule.AllowedValues)
            {
                if (!string.Equals(candidate, value, StringComparison.OrdinalIgnoreCase)) continue;
                allowed[rule.Key] = value;
                break;
            }
        }

        return allowed;
    }

    /// <summary>覆盖快照指纹（键序稳定；空集 ⇒ 空串）。</summary>
    private static string FingerprintOf(IReadOnlyDictionary<string, string> overrides)
    {
        if (overrides.Count == 0) return string.Empty;

        var keys = new List<string>(overrides.Keys);
        keys.Sort(StringComparer.Ordinal);
        var parts = new List<string>(keys.Count);
        foreach (var key in keys)
        {
            parts.Add(key + "=" + overrides[key]);
        }

        return string.Join(";", parts);
    }

    private static void Report(string reason)
    {
        if (_reported && string.Equals(_unavailableReason, reason, StringComparison.Ordinal)) return;
        _reported = true;
        _unavailableReason = reason;
        FrontEndDrivenLog.Log("UiCardPlan_unavailable", new { reason, artifact = _artifactPath });
    }
}
