#nullable enable

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Modules.Common.Utilities;
using Plate.HtmlViewer;
using Share.SurfacePaint.FramePlan;
using UiBackend.Html;

namespace FrontEndDriven.HtmlViewerBridge.Surface;

/// <remarks>
/// 平台面（B1）：本件随推送/重采样泵迁出 <c>Rendering\Html\Surface</c>，平台类型与调度只允许出现在宿主侧；
/// 投影面（CSS/AST/端口声明）仍留在 Rendering，二者同属一个 partial 类。
/// </remarks>
public static partial class SurfaceThemeRuntime
{
    /// <summary>逐实例的重采样定时器（Dispose 时停表 + 解绑，防已关闭 viewer 回写）。</summary>
    private static readonly ConcurrentDictionary<Guid, System.Windows.Forms.Timer> _resampleTimers = new();

    /// <summary>
    /// 把主题 CSS 推给所有已渲染页面：与锚点同一条送达通道（<see cref="HtmlViewerLiveRegistry"/> + <c>ExecuteScriptAsync</c>），
    /// 只替换页面内唯一主题 style 节点，不整页重载。
    /// </summary>
    /// <param name="resample">
    /// true = 允许「签名未变也执行一次」：只用于内容写入后的重采样（DOM 增长不改 CSS 签名，
    /// 否则回读永远停在装配前那一次 0）。脚本内按文本相等短路，不重复写 style。
    /// </param>
    private static void PushThemeToRenderedPages(bool resample = false)
    {
        var payload = _lastThemeCss;
        if (payload.Length == 0) return;

        // 同一份载荷的签名与注入脚本只算一次（原实现逐 viewer 重算哈希、重建 JS 串）。
        var signature = ThemeSignature(payload);
        var frame = _currentThemeFrame;
        var js = BuildThemePushScript(payload);
        var viewers = 0;
        foreach (var viewer in HtmlViewerLiveRegistry.Snapshot())
        {
            try
            {
                if (viewer.IsDisposed || !viewer.IsHandleCreated) continue;
                if (viewer.InvokeRequired)
                {
                    // 「已调度」≠「已推送」（E5）：异步分支的执行体在 UI 线程上还要过一次签名门闩，
                    // 此处计入 viewers 会把「零推送」记成「已推送」。调度事实由日志侧承载，事实账只记真实推送。
                    viewer.BeginInvoke(new Action(() => PushThemeOneOnUi(viewer, signature, payload.Length, js, resample, frame, payload: payload)));
                    continue;
                }

                if (PushThemeOneOnUi(viewer, signature, payload.Length, js, resample, frame, payload: payload))
                    viewers++;
            }
            catch (Exception ex)
            {
                Observer.OnEvent(new SurfaceThemeFailedEvent(
                    SurfaceThemeFailureStage.Push,
                    ViewerLabel(viewer),
                    ex.GetType().Name + ":" + ex.Message));
            }
        }

        // 主题事实：viewers=0（内容未变/无存活页）⇒ bytes 必须为 0，禁把「绑定载荷」当「推送量」。
        FrontEndDriven.Kernel.UiKernelEntry.RecordThemePush(payload.Length, viewers);
    }

    /// <summary>令牌变量块在存活页中的独立节点 id（P1 只替换它，不动整份主题节点）。</summary>
    private const string LiveTokensStyleId = "sl-surface-theme-tokens";

    /// <summary>逐 viewer 上次推送的令牌块签名（同值不碰 DOM）。</summary>
    private static readonly ConcurrentDictionary<Guid, string> _pushedTokens = new();

    /// <summary>
    /// P1 推送：只把令牌变量块写进独立样式节点（页面上其他样式节点与 DOM 结构均不动）。
    /// <para>返回值不回读整页判据：变量块没有材质类，回读口径由整份主题推送负责。</para>
    /// </summary>
    private static void PushTokensToRenderedPages()
    {
        var payload = _lastTokenCss;
        if (payload.Length == 0) return;

        var signature = ThemeSignature(payload);
        var js = BuildTokensPushScript(payload);
        foreach (var viewer in HtmlViewerLiveRegistry.Snapshot())
        {
            try
            {
                if (viewer.IsDisposed || !viewer.IsHandleCreated) continue;
                if (viewer.InvokeRequired)
                {
                    viewer.BeginInvoke(new Action(() => PushTokensOneOnUi(viewer, signature, js)));
                    continue;
                }

                PushTokensOneOnUi(viewer, signature, js);
            }
            catch (Exception ex)
            {
                Observer.OnEvent(new SurfaceThemeFailedEvent(
                    SurfaceThemeFailureStage.Push,
                    ViewerLabel(viewer),
                    ex.GetType().Name + ":" + ex.Message));
            }
        }
    }

    /// <summary>UI 线程上的单 viewer 令牌块推送（签名门闩；脚本内文本相等再短路一次）。</summary>
    private static void PushTokensOneOnUi(HtmlViewer viewer, string signature, string js)
    {
        try
        {
            if (viewer.IsDisposed || !viewer.IsHandleCreated) return;
            if (_pushedTokens.TryGetValue(viewer.InstanceId, out var pushed)
                && string.Equals(pushed, signature, StringComparison.Ordinal))
            {
                return;
            }

            _pushedTokens[viewer.InstanceId] = signature;
            var task = ((IHtmlChannel)viewer).ExecuteScriptAsync(js);
            ObservePushTask(task, viewer, signature, tokens: true);
        }
        catch (Exception ex)
        {
            _pushedTokens.TryRemove(viewer.InstanceId, out _);
            Observer.OnEvent(new SurfaceThemeFailedEvent(
                SurfaceThemeFailureStage.Push,
                ViewerLabel(viewer),
                ex.GetType().Name + ":" + ex.Message));
        }
    }

    /// <summary>令牌块注入脚本（独立节点；只写文本，不做整页回读）。</summary>
    private static string BuildTokensPushScript(string payload)
    {
        return "(()=>{const id='" + LiveTokensStyleId + "';"
            + "let el=document.getElementById(id);"
            + "if(!el){el=document.createElement('style');el.id=id;"
            + "(document.head||document.documentElement).appendChild(el);}"
            + "const css=" + System.Text.Json.JsonSerializer.Serialize(payload) + ";"
            + "if(el.textContent!==css)el.textContent=css;"
            + "return 'ok';})()";
    }

    /// <summary>UI 线程上的单 viewer 推送：CSS 文本签名门闩 + 回读实际生效值（可观测，不只“代码里写了”）。</summary>
    /// <returns>true = 本次真的发起了推送（帧事实的 viewers 只数它）。</returns>
    private static bool PushThemeOneOnUi(
        HtmlViewer viewer, string signature, int payloadBytes, string js, bool resample = false,
        SurfaceFrameEnvelope? frame = null, SurfaceFramePrepareResult? prepared = null,
        string? payload = null)
    {
        try
        {
            if (viewer.IsDisposed || !viewer.IsHandleCreated) return false;
            if (payloadBytes == 0) return false;

            // 合并被后代覆盖的推送：入队时载荷可能已被更新的绑定取代（启动期 UI 忙，BeginInvoke 延迟执行）。
            // 执行时若当前载荷签名已变，本次旧载荷不落 DOM，改为补推当前载荷——
            // 旧载荷先落再被覆盖只会产生一次可见闪变（R4：53.668 的 11901B 被 56.298 的 12183B 覆盖）。
            if (!resample
                && !string.Equals(signature, ThemeSignature(_lastThemeCss), StringComparison.Ordinal))
            {
                _pushedTheme.TryRemove(viewer.InstanceId, out _);
                // 兜底（不假定「新载荷一定已入队」）：_lastThemeCss 有两个写入点，其中令牌单换档路径
                // （SurfaceThemeRuntime.cs:245）只推令牌节点、不推整份主题；若此处直接丢弃，页面可能停在更旧样式且无判据。
                // 因此丢弃旧载荷的同时补推当前载荷；若新载荷确实已在队列，稍后同签名会被 _pushedTheme 短路。
                var currentPayload = _lastThemeCss;
                if (currentPayload.Length > 0)
                {
                    var currentSignature = ThemeSignature(currentPayload);
                    if (!string.Equals(currentSignature, signature, StringComparison.Ordinal))
                    {
                        return PushThemeOneOnUi(
                            viewer, currentSignature, currentPayload.Length,
                            BuildThemePushScript(currentPayload), resample: false,
                            frame: _currentThemeFrame, payload: currentPayload);
                    }
                }

                return false;
            }

            if (!resample
                && _pushedTheme.TryGetValue(viewer.InstanceId, out var pushed)
                && string.Equals(pushed, signature, StringComparison.Ordinal))
            {
                return false; // 主题未变：不碰 DOM（内容写入后的重采样走 resample=true）
            }

            prepared ??= frame is null || resample
                ? null
                : _themeFrameCommits.GetOrAdd(viewer.InstanceId, _ => new SurfaceFrameCommitCoordinator())
                    .PrepareContent(frame);
            if (prepared is { Kind: SurfaceFrameCommitStage.Stale or SurfaceFrameCommitStage.Conflict })
                return false;
            var sequence = 0L;
            if (prepared is { Kind: SurfaceFrameCommitStage.Duplicate })
            {
                // 材质帧相同，但完整载荷还可能包含 tokens/parts 变化；是否完全重复由上面的 CSS 签名门判定。
                // 仅不推进材质帧水位，仍用该 viewer 的下一个主题序列保护完整 CSS 的旧脚本覆盖。
                var sequencer = _themeFrameCommits.GetOrAdd(
                    viewer.InstanceId, _ => new SurfaceFrameCommitCoordinator());
                sequence = sequencer.NextSequence();
                prepared = null;
                frame = null;
            }
            else if (prepared is { CanTransport: true })
            {
                sequence = prepared.TransactionId;
            }

            if (sequence > 0)
                js = BuildThemePushScript(payload ?? string.Empty, sequence);

            _pushedTheme[viewer.InstanceId] = signature;
            var task = PushThemeAsync(viewer, ViewerLabel(viewer), signature, payloadBytes, js, resample,
                frame, prepared);
            ObservePushTask(task, viewer, signature);
            return true;
        }
        catch (Exception ex)
        {
            _pushedTheme.TryRemove(viewer.InstanceId, out _);
            Observer.OnEvent(new SurfaceThemeFailedEvent(
                resample ? SurfaceThemeFailureStage.Resample : SurfaceThemeFailureStage.Push,
                resample ? null : ViewerLabel(viewer),
                ex.GetType().Name + ":" + ex.Message));
            return false;
        }
    }

    /// <summary>观察异步推送的所有结束路径；失败时清除该 viewer 的签名，允许下一帧重试。</summary>
    private static void ObservePushTask(Task task, HtmlViewer viewer, string signature, bool tokens = false)
    {
        _ = task.ContinueWith(
            completed =>
            {
                if (!completed.IsFaulted) return;
                var id = viewer.InstanceId;
                if (tokens) _pushedTokens.TryRemove(id, out _);
                else _pushedTheme.TryRemove(id, out _);
                Observer.OnEvent(new SurfaceThemeFailedEvent(
                    SurfaceThemeFailureStage.Push,
                    ViewerLabel(viewer),
                    completed.Exception?.GetBaseException().GetType().Name + ":"
                        + completed.Exception?.GetBaseException().Message));
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>主题注入脚本（同一份载荷 → 同一段脚本；逐 viewer 只重放，不重建）。</summary>
    private static string BuildThemePushScript(string payload, long sequence = 0)
    {
        return "(()=>{const id='" + LiveThemeStyleId + "';"
            + (sequence > 0
                ? "const seq=" + sequence.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ";if((window.__traeSurfaceThemeSeq||0)>seq)"
                    + "return JSON.stringify({stale:true,seq:seq});"
                    + "window.__traeSurfaceThemeSeq=seq;"
                : string.Empty)
            + "let el=document.getElementById(id);"
            + "if(!el){el=document.createElement('style');el.id=id;"
            + "(document.head||document.documentElement).appendChild(el);}"
            + "const css=" + System.Text.Json.JsonSerializer.Serialize(payload) + ";"
            // 文本相等即短路；**不等时会把同一份内容重写一次**（等价内容，但浏览器会重解析该样式表）。
            // 所以装后重采样只保证「内容不变时不重解析」，不是零成本只读。
            + "if(el.textContent!==css)el.textContent=css;"
            + "const cs=getComputedStyle(document.documentElement);"
            + "const m=document.querySelector('[class*=\"material-\"]');"
            // 适用性分流（判据分母）：本页是否经容器壳。
            //   普通文档（日志页/输出框）不经壳 ⇒ 无槽、无材质类，记为 null + applicable=false，**不进分母**。
            //   绝不能记成 0：0 等于「该落位却没落位」，与「本就不适用」必须一眼可分。
            //   运行时证据 = 壳宿主节点 .view-host（容器壳渲染器的唯一产物）。
            + "const applicable=!!document.querySelector('.view-host');"
            // 判据 = 「DOM 里能查到对应规则」而不是元素计数：先数载荷里落地的材质规则（materialRules），
            // 再数其中「确实命中了 DOM 元素」的条数（materialRuleHits）。
            //   materialRules=0            ⇒ 推下去时就是空的（投影侧无材质规则）
            //   materialRules>0 && hits=0  ⇒ 有数据但 DOM 没落位（渲染器未给元素挂类）
            //   hits>0                     ⇒ 真实消费（附首条命中选择器作证据）
            + "let materialRules=0,materialRuleHits=0,materialSample='';"
            + "try{const rules=(el.sheet&&el.sheet.cssRules)?el.sheet.cssRules:[];"
            + "for(let i=0;i<rules.length;i++){const sel=rules[i].selectorText||'';"
            + "if(sel.indexOf('.material-')<0)continue;let counted=false;"
            + "const parts=sel.split(',');"
            + "for(let k=0;k<parts.length;k++){const one=parts[k].trim();"
            + "if(one.indexOf('.material-')<0)continue;"
            + "if(!counted){materialRules++;counted=true;}"
            + "try{if(document.querySelector(one)){materialRuleHits++;"
            + "if(!materialSample)materialSample=one.slice(0,80);break;}}catch(e){}}}}"
            + "catch(e){materialSample='sheet-unreadable:'+e.name;}"
            + "return JSON.stringify({len:el.textContent.length,"
            + "tint:cs.getPropertyValue('--sl-tint').trim(),"
            + "angle:cs.getPropertyValue('--sl-angle').trim(),"
            + "irid:cs.getPropertyValue('--sl-irid-angle').trim(),"
            + "applicable:applicable,"
            + "applicableBasis:'dom-view-host',"
            + "materialRules:applicable?materialRules:null,"
            + "materialRuleHits:applicable?materialRuleHits:null,"
            + "materialSample:applicable?materialSample:'n/a',"
            + "materials:document.querySelectorAll('[class*=\"material-\"]').length,"
            // 口径声明：materials 数的是「DOM 中带 material-* 类的元素个数」，
            // 不是声明面材质定义数（那是 glass_injected.declaredMaterials）。二者数量级不同，禁止互相校验。
            // 第二条身份通道（属性通道）：DOM 中带 data-surface 语义槽的元素数。
            + "materialSurfaces:document.querySelectorAll('[data-surface]').length,"
            + "materialsScope:'dom-material-rule-hits',"
            + "materialBg:m?getComputedStyle(m).backgroundImage.slice(0,120):''});})()";
    }

    private static async Task PushThemeAsync(
        HtmlViewer viewer, string label, string signature, int bytes, string js, bool resample = false,
        SurfaceFrameEnvelope? frame = null, SurfaceFramePrepareResult? prepared = null)
    {
        try
        {
            var page = await ((IHtmlChannel)viewer).ExecuteScriptAsync(js).ConfigureAwait(false);
            if (string.IsNullOrEmpty(page) || page == "null")
            {
                throw new InvalidOperationException("empty-execute-result");
            }

            var staleInDom = page.Contains("\"stale\":true", StringComparison.OrdinalIgnoreCase);
            if (frame is not null && prepared is { CanTransport: true })
            {
                _themeFrameCommits.GetOrAdd(viewer.InstanceId, _ => new SurfaceFrameCommitCoordinator())
                    .Commit(prepared, staleInDom
                        ? SurfaceFrameTransportResult.Stale()
                        : SurfaceFrameTransportResult.Success());
                if (staleInDom) _pushedTheme.TryRemove(viewer.InstanceId, out _);
            }

            if (staleInDom) return;

            // 同值重推（整页重写后）不再落事件：日志页自身重写 → 推送事件 → 再重写会形成自激刷新。
            // 但「材质判据值发生变化」必须落事件——首帧推送常发生在页面装配前（恒 0），
            // 装配完成后的重推若被同签名吞掉，就永远只有那条 0 的读数。
            var materials = MaterialElementsOf(page);
            // 缺键 = 未知：不得用 true 兜底（那会把「没读到」伪装成「经容器壳」）。
            var applicable = ReadBool(page, "\"applicable\":");
            // 判据三元组（推送与重采样同口径）：不适用页由宿主映射为 "n/a"（不是 0，也不是空串）；
            // 适用但缺字段 ⇒ null（未知，不进命中率分母）；适用性未知 ⇒ 三字段全 null。
            var applicableKnown = applicable == true;
            var readback = new SurfaceThemeReadback(
                applicable,
                applicableKnown ? ReadIntOrNull(page, "\"materialRules\":") : null,
                applicableKnown ? ReadIntOrNull(page, "\"materialRuleHits\":") : null,
                applicableKnown ? ReadString(page, "\"materialSample\":\"") : string.Empty);

            // 同签名跨 viewer 去重：签名相同且回读指纹一致 ⇒ 已记过（四行同签名只落一条）；
            // 任一 viewer 回读不同仍各落一条，保证「跨页读数分歧」可见。整页重写后的同值重推也因此不落事件（防自激刷新）。
            var fingerprint = $"{applicable}|{readback.MaterialRules}|{readback.MaterialRuleHits}|{readback.MaterialSample}|{materials}";
            var changedSinceLogged = !_loggedThemeBySignature.TryGetValue(signature, out var loggedFingerprint)
                || !string.Equals(loggedFingerprint, fingerprint, StringComparison.Ordinal);
            if (changedSinceLogged)
            {
                if (_loggedThemeBySignature.Count > 256) _loggedThemeBySignature.Clear();
                _loggedThemeBySignature[signature] = fingerprint;
                Observer.OnEvent(new SurfaceThemePushedEvent(label, signature, bytes, readback));
            }

            // 装后重采样：无论判据是否变化都落一条（专用事件；借用推送失败会把良性采样错过算成推送失败）。
            if (resample)
            {
                Observer.OnEvent(new SurfaceThemeResampledEvent(readback));
            }

            // 只有「适用且仍为 0」才值得补采样：可能是采样早于装配（区域补丁不走 SetHtmlAsync、
            // 不触发 ContentWritten，首拍之后没有第二次读数）。不适用页不再排表。
            if (applicable == true && materials <= 0) ScheduleResampleOnce(viewer);
            else _resampleArmed.TryRemove(viewer.InstanceId, out _);
        }
        catch (Exception ex)
        {
            if (frame is not null && prepared is { CanTransport: true })
            {
                _themeFrameCommits.GetOrAdd(viewer.InstanceId, _ => new SurfaceFrameCommitCoordinator())
                    .Commit(prepared, SurfaceFrameTransportResult.Failure(ex.GetType().Name));
            }

            _pushedTheme.TryRemove(viewer.InstanceId, out _);
            // 采样错过走专用阶段：不混入推送失败，否则失败统计会把良性错过计成推送失败。
            Observer.OnEvent(new SurfaceThemeFailedEvent(
                resample ? SurfaceThemeFailureStage.Resample : SurfaceThemeFailureStage.Push,
                resample ? null : label,
                ex.GetType().Name + ":" + ex.Message));
            // 切档瞬间推送常命中页面导航（empty-execute-result）——自驱动有界重推，
            // 不再等页面 30s 兜底轮询才生效。
            RetryVisualPush();
        }
    }

    /// <summary>
    /// 首拍判据为 0 时补一次「装后读数」：区域补丁不触发 <see cref="HtmlViewerLiveRegistry.ContentWritten"/>，
    /// 页面长出来之后没有第二次采样机会。
    /// <para>生命周期：定时器逐实例登记；viewer <c>Disposed</c> 时停表 + 解绑 + 落失败事件（错过不静默）。</para>
    /// </summary>
    private static void ScheduleResampleOnce(HtmlViewer viewer)
    {
        var id = viewer.InstanceId;
        if (!_resampleArmed.TryAdd(id, 0)) return;
        try
        {
            if (viewer.IsDisposed || !viewer.IsHandleCreated)
            {
                AbortResample(viewer, "viewer-not-alive");
                return;
            }

            // 实例关闭即撤表：不留「已关闭的 viewer 到点回写」窗口。
            viewer.Disposed += (_, _) => AbortResample(viewer, "viewer-disposed");

            // Timer 必须建在有消息泵的线程上：统一封送到 UI 线程再建表（本方法可能在 await 之后）。
            viewer.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (viewer.IsDisposed) { AbortResample(viewer, "viewer-disposed-before-arm"); return; }

                    var timer = new System.Windows.Forms.Timer { Interval = ResampleDelayMs };
                    timer.Tick += (_, _) =>
                    {
                        timer.Stop();
                        timer.Dispose();
                        _resampleTimers.TryRemove(id, out _);
                        if (viewer.IsDisposed)
                        {
                            AbortResample(viewer, "viewer-disposed-before-sample");
                            return;
                        }

                        PushThemeToRenderedPages(resample: true);
                        _resampleDone[id] = 0;
                    };

                    // 登记失败（已被撤表/替换）⇒ 立即释放，不启动。
                    if (!_resampleArmed.ContainsKey(id)) { timer.Dispose(); return; }
                    _resampleTimers[id] = timer;
                    timer.Start();
                }
                catch (Exception ex)
                {
                    AbortResample(viewer, "timer-failed:" + ex.GetType().Name + ":" + ex.Message);
                }
            }));
        }
        catch (Exception ex)
        {
            AbortResample(viewer, "begininvoke-failed:" + ex.GetType().Name + ":" + ex.Message);
        }
    }

    /// <summary>
    /// viewer 永久退场的唯一清理点：所有 InstanceId 键表与定时器都删除。
    /// 与整页 ContentWritten 不同，这里不重推、不创建任何新状态。
    /// </summary>
    internal static void ForgetViewer(Guid instanceId)
    {
        _pushedTheme.TryRemove(instanceId, out _);
        _pushedTokens.TryRemove(instanceId, out _);
        _pushedAnchor.TryRemove(instanceId, out _);
        _loggedAnchor.TryRemove(instanceId, out _);
        _pointerLocalScript.TryRemove(instanceId, out _);
        _unboundLogged.TryRemove(instanceId, out _);
        _resampleArmed.TryRemove(instanceId, out _);
        _resampleDone.TryRemove(instanceId, out _);
        _themeFrameCommits.TryRemove(instanceId, out _);
        if (_resampleTimers.TryRemove(instanceId, out var timer))
        {
            timer.Stop();
            timer.Dispose();
        }

        if (_viewportRetryViewerId == instanceId) FinishViewportRetry();
    }

    /// <summary>撤销该实例的重采样：停表、解绑、落失败事件。
    /// <para>已完成过采样的实例关闭时只清理、不再报错（避免把正常关闭当成错过）。</para></summary>
    private static void AbortResample(HtmlViewer viewer, string reason)
    {
        var id = viewer.InstanceId;
        var wasArmed = _resampleArmed.TryRemove(id, out _);
        var hadTimer = _resampleTimers.TryRemove(id, out var timer);
        timer?.Stop();
        timer?.Dispose();

        var sampled = _resampleDone.TryRemove(id, out _);
        if (!wasArmed && !hadTimer) return; // 已撤过表：不重复报
        if (sampled) return;                // 本实例已采到：关闭不算错过

        Observer.OnEvent(new SurfaceThemeFailedEvent(SurfaceThemeFailureStage.Resample, null, reason));
    }

    /// <summary>
    /// 从回读 JSON 取材质判据值：优先 <c>materialRuleHits</c>（DOM 中命中的材质规则数 = 判据主口径），
    /// 旧回读无该字段时回退 <c>materials</c>（元素计数）；<c>applicable=false</c> ⇒ <see cref="MaterialNotApplicable"/>；
    /// <c>applicable</c> 缺键（未知）⇒ -1（不得当成命中）；都取不到 ⇒ -1。
    /// <para>只认字符串键，不会误取 <c>declaredMaterials</c>。</para>
    /// </summary>
    private static int MaterialElementsOf(string readback)
    {
        // 不经容器壳的文档不参与判据分母；回读缺 applicable 键 = 未知，同样不参与。
        var applicable = ReadBool(readback, "\"applicable\":");
        if (applicable == false) return MaterialNotApplicable;
        if (applicable is null) return MaterialUnknown;
        var hits = ReadInt(readback, "\"materialRuleHits\":");
        return hits < 0 ? ReadInt(readback, "\"materials\":") : hits;
    }

    private static bool? ReadBool(string readback, string marker)
    {
        var at = readback.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) return null;
        var span = readback.AsSpan(at + marker.Length);
        return span.StartsWith("true", StringComparison.Ordinal) ? true
            : span.StartsWith("false", StringComparison.Ordinal) ? false
            : null;
    }

    /// <summary>取整数字段；缺失/非数字（含 JSON <c>null</c>）⇒ null。用于区分「不适用」与「0」。</summary>
    private static int? ReadIntOrNull(string readback, string marker)
    {
        var value = ReadInt(readback, marker);
        return value < 0 ? null : value;
    }

    /// <summary>取字符串字段（marker 到下一个引号）；缺失 ⇒ 空串。</summary>
    private static string ReadString(string readback, string marker)
    {
        var at = readback.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) return string.Empty;
        var start = at + marker.Length;
        var end = readback.IndexOf('"', start);
        return end > start ? readback.Substring(start, end - start) : string.Empty;
    }

    private static int ReadInt(string readback, string marker)
    {
        var at = readback.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) return -1;
        var start = at + marker.Length;
        var end = start;
        while (end < readback.Length && readback[end] >= '0' && readback[end] <= '9') end++;
        return end > start && int.TryParse(readback.AsSpan(start, end - start), out var value) ? value : -1;
    }

    /// <summary>主题文本签名（同值不重推）；只用于门闩与事件关联（哈希复用 <see cref="ShortHash"/>）。</summary>
    private static string ThemeSignature(string css) => ShortHash.Sha256Hex(css, 16, lowercase: true);

    /// <summary>
    /// 主题推送命中瞬态（页面导航中 <c>ExecuteScriptAsync</c> 返回空 / 抛）时起一次性有界重推。
    /// <para>
    /// 根因：页面兜底轮询周期是数十秒级；切档后的立即推送失败，就只能等下一轮兜底轮询才更新。
    /// 这里不依赖外部节拍，按短周期自驱重推，直到全部存活页都落地当前主题；耗尽则落耗尽事件（不静默）。
    /// </para>
    /// </summary>
    private static void RetryVisualPush()
    {
        if (!ThemePushPending()) return;
        if (Interlocked.CompareExchange(ref _pushRetryStarted, 1, 0) == 1) return;

        var viewer = (System.Windows.Forms.Control?)null;
        try
        {
            viewer = Host.ResolveViewer(Host.PrimaryViewerName);
        }
        catch (Exception)
        {
            viewer = null;
        }

        if (viewer is null || viewer.IsDisposed || !viewer.IsHandleCreated)
        {
            Interlocked.Exchange(ref _pushRetryStarted, 0);
            return;
        }

        try
        {
            viewer.BeginInvoke(new Action(ArmPushRetry));
        }
        catch (Exception)
        {
            Interlocked.Exchange(ref _pushRetryStarted, 0);
        }
    }

    /// <summary>在 UI 线程上建一次性补推定时器；全部落地或预算耗尽即自行停表。</summary>
    private static void ArmPushRetry()
    {
        var timer = new System.Windows.Forms.Timer { Interval = PushRetryIntervalMs };
        timer.Tick += (_, _) =>
        {
            if (!ThemePushPending())
            {
                timer.Stop();
                timer.Dispose();
                Observer.OnEvent(new SurfaceThemeRetryEvent(
                    SurfaceThemeRetryOutcome.Settled, Volatile.Read(ref _pushRetryAttempts), PushRetryIntervalMs));
                Interlocked.Exchange(ref _pushRetryStarted, 0);
                Interlocked.Exchange(ref _pushRetryAttempts, 0);
                return;
            }

            if (Interlocked.Increment(ref _pushRetryAttempts) > PushRetryLimit)
            {
                timer.Stop();
                timer.Dispose();
                Observer.OnEvent(new SurfaceThemeRetryEvent(
                    SurfaceThemeRetryOutcome.Exhausted, PushRetryLimit, PushRetryIntervalMs));
                Interlocked.Exchange(ref _pushRetryStarted, 0);
                Interlocked.Exchange(ref _pushRetryAttempts, 0);
                return;
            }

            PushThemeToRenderedPages();
        };
        timer.Start();
    }

    /// <summary>重推停止判据：是否仍有存活页未落地当前主题。</summary>
    private static bool ThemePushPending()
    {
        if (_lastThemeCss.Length == 0) return false;
        var signature = ThemeSignature(_lastThemeCss);
        foreach (var viewer in HtmlViewerLiveRegistry.Snapshot())
        {
            if (viewer.IsDisposed || !viewer.IsHandleCreated) continue;
            if (!_pushedTheme.TryGetValue(viewer.InstanceId, out var pushed)
                || !string.Equals(pushed, signature, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
