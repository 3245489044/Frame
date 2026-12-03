#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using TConfig;

namespace FrontEndDriven.Lifecycle;

/// <summary>
/// 启动相位/页面的受控种类（<c>pageKind</c> 与 boot 相位 <c>kind</c> 的唯一词表）。
/// <para>分类只认声明面：框架不得按文件名/领域词识别「自检页」（否则换页名即绕过判据）。</para>
/// </summary>
public enum BootPageKind
{
    /// <summary>未声明（旧配置零回归；按内容相位处理）。</summary>
    Unspecified = 0,

    /// <summary>外壳相位（主布局/工具栏容器）。</summary>
    Shell = 1,

    /// <summary>内容页相位（<c>Content</c> 作用域的默认页）。</summary>
    Content = 2,

    /// <summary>自检/验收页：只能经显式入口加载，禁止进入 boot。</summary>
    SelfTest = 3,
}

/// <summary>
/// 启动路由请求（唯一入口：CLI 显式参数）。两者互斥；<see cref="SelfTestPage"/> 优先。
/// </summary>
/// <param name="ContentOverride">内容页覆盖（<c>--config</c>）；不得指向自检页。</param>
/// <param name="SelfTestPage">自检页（<c>--self-test</c>）；页面必须声明 <c>pageKind=selftest</c>。</param>
public readonly record struct BootRouteRequest(string? ContentOverride, string? SelfTestPage)
{
    /// <summary>无显式路由：完全按 boot 声明启动。</summary>
    public static BootRouteRequest None => default;

    /// <summary>是否带显式路由（任一参数非空）。</summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(ContentOverride) && string.IsNullOrWhiteSpace(SelfTestPage);
}

/// <summary>启动计划的一步（顺序即执行顺序；<see cref="Source"/> 说明该步由谁决定）。</summary>
/// <param name="Id">相位标识（缺省取文件名）。</param>
/// <param name="Load">配置文件名（相对配置根）。</param>
/// <param name="Scope">作用域名。</param>
/// <param name="Host">宿主名（空 = 按作用域默认）。</param>
/// <param name="Kind">声明种类。</param>
/// <param name="Source">来源：<c>boot</c> / <c>cli</c> / <c>self-test</c>。</param>
public sealed record BootRouteStep(string Id, string Load, string Scope, string Host, BootPageKind Kind, string Source);

/// <summary>一次启动的**唯一路由结论**：步骤序列 + 内容页身份 + 决定来源。</summary>
public sealed record BootRoutePlan(
    IReadOnlyList<BootRouteStep> Steps,
    string? ContentPage,
    string ContentSource,
    BootPageKind ContentKind)
{
    /// <summary>是否显式进入自检页（启动日志/验收读它，禁再从参数二次推断）。</summary>
    public bool IsSelfTest => ContentKind == BootPageKind.SelfTest;
}
/// <summary>
/// 启动路由唯一裁决点：把「boot 声明 + CLI 路由请求 + 页面种类声明」合成一份计划。
/// <para>为什么必须唯一：启动页选择权此前散在 boot 声明与 <c>--config</c> 两处，实际只有 boot 那条被消费，
/// CLI 参数成为静默空转。现在优先级只在本类声明一次（self-test &gt; cli &gt; boot），
/// 消费方（<see cref="ConfigurationLifecycleManager"/>）不再读 <c>boot</c> 自行判断。</para>
/// <para>判据载体 = 声明面（boot 相位 + 页面 <c>pageKind</c>），不含执行者叙述；冲突一律 fail-fast（禁静默择一）。</para>
/// </summary>
public static class BootRoutePlanner
{
    /// <summary>内容作用域名（与 boot 声明/容器 <c>stateScope</c> 同一契约串）。</summary>
    public const string ContentScope = "Content";

    /// <summary>受控种类词表（小写、无前缀）。</summary>
    public static BootPageKind ParseKind(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "shell" => BootPageKind.Shell,
        "content" => BootPageKind.Content,
        "selftest" => BootPageKind.SelfTest,
        null or "" => BootPageKind.Unspecified,
        _ => throw new InvalidOperationException($"route.kind-unknown: '{text}'（受控词 = shell|content|selftest）"),
    };

    /// <summary>种类 → 受控词（日志/快照唯一写法）。</summary>
    public static string CodeOf(BootPageKind kind) => kind switch
    {
        BootPageKind.Shell => "shell",
        BootPageKind.Content => "content",
        BootPageKind.SelfTest => "selftest",
        _ => "unspecified",
    };

    /// <summary>
    /// 计算启动计划（纯函数：只读入参，不做 IO；页面种类由调用方预取后经 <paramref name="pageKindOf"/> 提供）。
    /// <para>优先级只在此处声明一次：显式自检入口 &gt; 内容页覆盖 &gt; boot 声明的内容相位。</para>
    /// </summary>
    /// <param name="boot">boot 声明（null/空 ⇒ 计划无内容步骤，由调用方决定是否合法）。</param>
    /// <param name="request">显式路由请求。</param>
    /// <param name="pageKindOf">按配置文件名取页面声明的种类（未声明 ⇒ null）。</param>
    /// <exception cref="InvalidOperationException">声明冲突 / boot 含自检页 / 自检入口指向非自检页。</exception>
    public static BootRoutePlan Plan(
        IReadOnlyList<BootPhase>? boot,
        BootRouteRequest request,
        Func<string, string?>? pageKindOf)
    {
        var shellSteps = new List<BootRouteStep>();
        BootRouteStep? bootContent = null;

        foreach (var phase in boot ?? Array.Empty<BootPhase>())
        {
            var load = NormalizeLoad(phase.Load, $"boot.phase-load-missing(id={phase.Id})");
            var scope = (phase.Scope ?? string.Empty).Trim();
            if (scope.Length == 0)
                throw new InvalidOperationException($"boot.phase-scope-missing: id={phase.Id}, load={load}");

            var kind = ResolveKind(phase.Kind, pageKindOf?.Invoke(load), $"boot phase={phase.Id}");
            if (kind == BootPageKind.SelfTest)
                throw new InvalidOperationException(
                    $"boot.self-test-forbidden: phase={phase.Id}, load={load}（自检页只能经 --self-test 显式加载）");

            var step = new BootRouteStep(
                IdOf(phase.Id, load),
                load,
                scope,
                (phase.Host ?? string.Empty).Trim(),
                kind,
                "boot");

            if (!string.Equals(scope, ContentScope, StringComparison.OrdinalIgnoreCase))
            {
                shellSteps.Add(step);
                continue;
            }

            if (bootContent is not null)
                throw new InvalidOperationException(
                    $"boot.multiple-content-pages: {bootContent.Load} / {load}（内容页必须单一来源）");
            bootContent = step;
        }

        var (content, contentSource) = ResolveContent(request, bootContent, pageKindOf);
        if (content is not null) shellSteps.Add(content);

        return new BootRoutePlan(
            shellSteps,
            content?.Load,
            contentSource,
            content?.Kind ?? BootPageKind.Unspecified);
    }

    /// <summary>内容页来源裁决（唯一优先级声明点）。</summary>
    private static (BootRouteStep? Step, string Source) ResolveContent(
        BootRouteRequest request,
        BootRouteStep? bootContent,
        Func<string, string?>? pageKindOf)
    {
        if (!string.IsNullOrWhiteSpace(request.SelfTestPage))
        {
            var load = NormalizeLoad(request.SelfTestPage, "route.self-test-page-missing");
            var kind = ResolveKind(null, pageKindOf?.Invoke(load), $"self-test page={load}");
            if (kind != BootPageKind.SelfTest)
                throw new InvalidOperationException(
                    $"route.self-test-kind: page={load} declared={CodeOf(kind)}（自检入口只接受 pageKind=selftest 的页面）");
            return (new BootRouteStep(IdOf(null, load), load, ContentScope, string.Empty, kind, "self-test"), "self-test");
        }

        if (!string.IsNullOrWhiteSpace(request.ContentOverride))
        {
            var load = NormalizeLoad(request.ContentOverride, "route.content-page-missing");
            var kind = ResolveKind(null, pageKindOf?.Invoke(load), $"content override={load}");
            if (kind == BootPageKind.SelfTest)
                throw new InvalidOperationException(
                    $"route.self-test-requires-flag: page={load}（自检页必须经 --self-test 加载）");
            return (new BootRouteStep(IdOf(null, load), load, ContentScope, string.Empty, kind, "cli"), "cli");
        }

        return bootContent is null ? (null, "none") : (bootContent, "boot");
    }

    /// <summary>相位种类：相位声明与页面声明都给出时必须一致（冲突 fail-fast，不静默择一）。</summary>
    private static BootPageKind ResolveKind(string? phaseKind, string? pageKind, string context)
    {
        var fromPhase = ParseKind(phaseKind);
        var fromPage = ParseKind(pageKind);
        if (fromPhase != BootPageKind.Unspecified && fromPage != BootPageKind.Unspecified && fromPhase != fromPage)
            throw new InvalidOperationException(
                $"route.kind-conflict: {context} phase={CodeOf(fromPhase)} page={CodeOf(fromPage)}");
        return fromPhase != BootPageKind.Unspecified ? fromPhase : fromPage;
    }

    /// <summary>配置文件名归一：空 ⇒ 抛；无扩展名 ⇒ 补 <c>.json</c>（声明面只认文件名，不认调用方拼写）。</summary>
    private static string NormalizeLoad(string? load, string missingCode)
    {
        var value = (load ?? string.Empty).Trim();
        if (value.Length == 0) throw new InvalidOperationException(missingCode);
        if (Path.GetExtension(value).Length == 0) value += ".json";
        return value;
    }

    /// <summary>相位标识：显式 id 优先，缺省取文件名（去扩展名）。</summary>
    private static string IdOf(string? id, string load)
    {
        var explicitId = (id ?? string.Empty).Trim();
        if (explicitId.Length > 0) return explicitId;
        var name = Path.GetFileNameWithoutExtension(load);
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException($"route.phase-id-missing: load={load}");
        return name;
    }
}

