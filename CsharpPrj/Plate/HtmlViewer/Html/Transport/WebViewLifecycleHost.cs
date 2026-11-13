#nullable enable

using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Plate.HtmlViewer;

namespace UiBackend.Html;

/// <summary>
/// WebView2 生命周期宿主（L0 控件适配层）——把「一次性初始化 + 主题/背景锚定 + 默认占位 + 内容/字号重渲染」
/// 从控件方法体收敛为统一宿主。文档壳/主题/字号决策经 <see cref="IWebViewContentProvider"/> 留在控件；
/// CoreWebView2 访问经 <see cref="IWebViewHost"/> 收敛。
/// <para>前置：调用须在 UI 线程（WebView2 仅限 UI 线程）；本类不做线程封送。三个公共入口首行以
/// <see cref="AssertUiThread"/> 断言（结构判据；内部禁令 await 续体离开 UI 线程——续体回线程池会让后续
/// CoreWebView2 访问逃逸 UI 线程）。</para>
/// </summary>
public sealed class WebViewLifecycleHost
{
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly IWebViewCore _host;
    private readonly IWebViewContentProvider _content;
    private readonly Action _ensureBridgeInstalled;
    private readonly DiagnosticPort _diagnostics = new();
    private bool _ready;

    /// <summary>上次完成背景解析的主题文档（身份比较：主题实例未变 ⇒ CSS 内容未变）。</summary>
    private ThemeDocument? _themeMemo;

    /// <summary>上次完成背景解析的深浅色模式。</summary>
    private ThemeMode _modeMemo;

    /// <summary>是否已有可复用的背景解析结果（首次必解析）。</summary>
    private bool _backgroundResolved;

    /// <param name="host">控件宿主核心端口。</param>
    /// <param name="content">视图内容提供者。</param>
    /// <param name="ensureBridgeInstalled">就绪后绑定消息桥（幂等）——由消息传输组件提供；无桥查看器传空操作。</param>
    /// <param name="diagnostics">诊断出口（未接线为空操作）。</param>
    public WebViewLifecycleHost(
        IWebViewCore host,
        IWebViewContentProvider content,
        Action ensureBridgeInstalled,
        Action<string, string>? diagnostics = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _ensureBridgeInstalled = ensureBridgeInstalled ?? throw new ArgumentNullException(nameof(ensureBridgeInstalled));
        _diagnostics.Sink = diagnostics;
    }

    /// <summary>是否已完成一次性初始化。</summary>
    public bool IsReady => _ready;

    /// <summary>确保 WebView2 就绪（一次性初始化 + 主题锚定 + 默认占位）并绑定消息桥（首次 / 重建后重订阅）。</summary>
    public async Task EnsureReadyAsync(CancellationToken ct)
    {
        AssertUiThread();
        await _initLock.WaitAsync(ct);
        try
        {
            var firstRun = !_ready;
            if (firstRun)
            {
                await _host.EnsureCoreAsync();
                _ready = true;
            }

            // 主题锚定**每次**校验（换主题后 DefaultBackgroundColor / 配色必须同步，否则主窗口深色底与 `--bg`
            // 不同源、玻璃层没有可采样内容）；但「解析」只在主题实例或模式变化时做——同一份 CSS（内容未变）
            // 不再重复一遍全量变量解析（StripComments + 逐字符扫描 + StringBuilder），也不重复设原生属性。
            var mode = _content.Mode;
            var theme = _content.ResolveTheme();
            if (_host.Core?.Profile is not null)
                _host.Core.Profile.PreferredColorScheme = mode.Map();

            if (!_backgroundResolved || !ReferenceEquals(theme, _themeMemo) || _modeMemo != mode)
            {
                // 必须取**完整生效 CSS**而非主题 IR tokens：运行期模块（玻璃档等）会在主题之后追加 `--bg` 覆盖，
                // token 直读重载只用于无 CSS 场景，走这里会丢运行期覆盖。
                var bg = HtmlThemeBackground.Resolve(HtmlDocumentRenderer.EffectiveCss(theme), mode);
                // 玻璃档把 --bg 覆盖成 transparent（让 WinForms 背板透出），CSS 解析会得到 null；
                // 此时必须回落到主题 IR 的 bg/surface_plain，否则 WebView2 沿用默认白/宿主 #F0F0F0，
                // 透明 body 的空白区会露出浅色带（实测约 5.9 万 px #F0F0F0，占全图 63%）。
                if (!bg.HasValue) bg = HtmlThemeBackground.Resolve(theme, mode);

                _themeMemo = theme;
                _modeMemo = mode;
                _backgroundResolved = true;
                if (bg.HasValue) _host.DefaultBackgroundColor = bg.Value;
            }

            if (firstRun
                && _host.Core is not null
                && _content.LastBodyHtml is null
                && !string.IsNullOrWhiteSpace(_content.DefaultBodyHtml))
            {
                // 无内容时显示默认占位（仅在从未渲染时；RenderAsync 会先设 LastBodyHtml 再进来）。
                _host.NavigateToHtmlDocument(_content.RenderDocument(_content.DefaultBodyHtml));
            }
            // 消息桥订阅：首次就绪 + CoreWebView2 重建后重新绑定（幂等：同实例引用则跳过）。
            _ensureBridgeInstalled();
        }
        finally
        {
            _initLock.Release();
        }
    }

    /// <summary>渲染并显示 body（先记录最近内容，再确保就绪，最后以完整文档导航）。</summary>
    public async Task RenderAsync(string? bodyHtml, CancellationToken ct)
    {
        AssertUiThread();
        _content.LastBodyHtml = bodyHtml;
        await EnsureReadyAsync(ct);
        if (_host.Core is not null)
            _host.NavigateToHtmlDocument(_content.RenderDocument(bodyHtml));
    }

    /// <summary>仅更新字号并重渲染当前内容（若有）；无内容时仅记录字号，下次渲染生效。</summary>
    public async Task ApplyFontSizeAsync(double fontSizePx, CancellationToken ct)
    {
        AssertUiThread();
        if (fontSizePx > 0)
            _content.FontSizePx = fontSizePx;
        if (_content.LastBodyHtml is null)
            return;
        await EnsureReadyAsync(ct);
        if (_host.Core is not null)
            _host.NavigateToHtmlDocument(_content.RenderDocument(_content.LastBodyHtml));
    }

    /// <summary>入口线程亲和断言：跨线程调用即抛（禁在内部切线程；判据落在代码结构而非注释自述）。</summary>
    private void AssertUiThread([CallerMemberName] string member = "")
    {
        if (_host.InvokeRequired)
            throw new InvalidOperationException(
                $"WebViewLifecycleHost.{member} 必须在 UI 线程调用（WebView2 线程亲和；当前线程={Environment.CurrentManagedThreadId}）。");
    }
}
