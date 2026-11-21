using Modules.Node.Carriers;
using Modules.Node.Diagnostics;
using Modules.Node.Identity;
using Modules.Node.Placement;

namespace Modules.Node.Materialization;

public enum MaterializeStatus
{
    Written,
    Unchanged,
    Conflict,
    Unbound,
    Rejected,
}

/// <summary>
/// 物化请求（写门入参）。
/// <para>
/// <paramref name="Json"/> 与 <paramref name="Payload"/> **二选一**：同时给出 ⇒ 拒写（禁双源）；
/// <paramref name="Payload"/> 非空时以结构化载荷为准（新域：<c>rnd.*</c>/<c>prg.*</c>），
/// 文本不参与编码（禁把结构化文本塞进 JSON 解析）。
/// </para>
/// </summary>
public sealed record NodeMaterializeRequest(
    string Key,
    string Json,
    string? Domain = null,
    IReadOnlyList<string>? PlacementIds = null,
    string? WriterId = null,
    CarrierWriteMeta? Meta = null,
    object? Payload = null);

public sealed record NodePlacementResult(
    string PlacementId,
    string PlacementKey,
    CarrierWriteStatus? Status,
    string? Reason);

/// <summary>
/// 读-改-写结果：<see cref="Ok"/> 时 <see cref="Json"/> 为变换后的载荷；
/// 否则 <see cref="Reason"/> 进入位置结果、<see cref="DiagnosticCode"/> 进入诊断（缺省 <c>write.mutation-rejected</c>）。
/// </summary>
public sealed record NodePlacementMutation(
    bool Ok,
    string? Json = null,
    string? Reason = null,
    string? DiagnosticCode = null)
{
    public static NodePlacementMutation Accept(string json) => new(true, json);

    public static NodePlacementMutation Reject(string? reason, string? diagnosticCode = null)
        => new(false, null, reason, diagnosticCode);
}

public sealed record NodeMaterializationResult(
    MaterializeStatus Status,
    string Key,
    IReadOnlyList<NodePlacementResult> Placements,
    IReadOnlyList<NodeDiagnostic> Diagnostics)
{
    public bool AnyWritten => Placements.Any(p => p.Status == CarrierWriteStatus.Written);
}

/// <summary>
/// <b>唯一写入口</b>（框架内所有落库经此；旁路调用点 = 0，治 P16）：
/// 身份键 → 位置集合 → 形态编码 → 单写门 → 载体 upsert（幂等 / 冲突可见化）。
/// 不做：决定"写哪些位置"之外的语义（位置由声明/反解给定）；不直连库（只经 <see cref="INodeCarrier"/>）。
/// </summary>
public sealed class NodeMaterializer
{
    private readonly IdentitySpec _identity;
    private readonly PlacementRegistry _placements;
    private readonly ICarrierRegistry _carriers;
    private readonly NodeWriteGate _writeGate;
    private readonly NodeFormCodec _codec;
    private readonly SpecDefaults _defaults;
    private readonly INodeDiagnosticsSink _diagnostics;
    private readonly INodeRunScopeSource _runScope;
    private readonly bool _requireRunScope;
    private readonly string? _domain;

    public NodeMaterializer(
        IdentitySpec identity,
        PlacementRegistry placements,
        ICarrierRegistry carriers,
        NodeWriteGate writeGate,
        NodeFormCodec? codec = null,
        SpecDefaults? defaults = null,
        INodeDiagnosticsSink? diagnostics = null,
        INodeRunScopeSource? runScopeSource = null,
        bool requireRunScope = false,
        string? domain = null)
    {
        _identity = identity;
        _placements = placements;
        _carriers = carriers;
        _writeGate = writeGate;
        _codec = codec ?? new NodeFormCodec();
        _defaults = defaults ?? new SpecDefaults();
        _diagnostics = diagnostics ?? NullDiagnosticsSink.Instance;
        _runScope = runScopeSource ?? NullNodeRunScopeSource.Instance;
        _requireRunScope = requireRunScope;
        _domain = domain;
    }

    public NodeFormCodec Codec => _codec;

    /// <summary>
    /// 运行域校验（有供体且域命中才生效）：比对身份键 Context 段与当前 run ——
    /// ① 容器须与供体按该容器返回的运行域一致（供体实现护栏，防跨 run 串味）；
    /// ② 轮次**只拒超前**（round &gt; 当前轮）：旧轮积分合法（运行态面跨轮只增不丢，结算按条目自身轮次物化），
    ///    若逐字比对轮次，跨轮待落库项将永久被拒 ⇒ 静默丢数据。
    /// 无运行域 ⇒ 仅在 <c>requireRunScope</c> 开启时拒写（默认不拒，行为与既有一致）。
    /// </summary>
    private NodeRunScopeViolation? RunScopeViolation(
        NodeMaterializeRequest request, IReadOnlyDictionary<string, string> values, string suggestIdentity)
    {
        // 域来源：框架自身域（按声明装配）优先，退回写请求显式域；两者皆无 ⇒ 不由运行域裁决。
        var domain = _domain ?? request.Domain;
        if (string.IsNullOrWhiteSpace(domain))
        {
            return null;
        }

        values.TryGetValue("container", out var container);
        var scope = string.IsNullOrWhiteSpace(container) ? null : _runScope.Current(domain!, container!);
        if (scope is null)
        {
            return _requireRunScope
                ? new NodeRunScopeViolation(
                    "materialize.run-scope-missing",
                    $"域 '{domain}' 要求运行域但容器 '{container ?? "<无 container 段>"}' 无当前 run（未 BeginRun）；"
                    + $"suggest={suggestIdentity}")
                : null;
        }

        if (!string.Equals(scope.DomainKey, domain, StringComparison.Ordinal))
        {
            return null; // 供体给出的域与请求域不符：非本域运行态，交回既有流程裁决
        }

        if (!string.Equals(scope.Container, container, StringComparison.Ordinal))
        {
            // 供体实现护栏：本域供体须按「取值的容器」返回该容器的运行域（返回他容器 ⇒ 装配缺陷，不静默）。
            return new NodeRunScopeViolation(
                "materialize.run-scope-container-mismatch",
                $"身份键容器 '{container}' 与当前运行域 '{scope.Container}' 不一致（跨 run 串味）");
        }

        if (values.TryGetValue("round", out var roundText) &&
            int.TryParse(roundText, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var round) &&
            round > scope.Round)
        {
            // 只拒「不可能的将来轮次」（身份漂移/伪造）；**旧轮积压合法**：
            // 运行态面跨轮只增不丢（BeginRound 保留未落库条目，结算按条目自身轮次物化），
            // 故 round < scope.Round 必须放行，否则跨轮待落库项永久被拒 ⇒ 静默丢数据。
            return new NodeRunScopeViolation(
                "materialize.run-scope-round-ahead",
                $"身份键轮次 '{round}' 超前于当前运行域轮次 '{scope.Round}'");
        }

        return null;
    }

    /// <summary>运行域违规（代码 + 可见化原因；<c>null</c> = 通过）。</summary>
    private readonly record struct NodeRunScopeViolation(string Code, string Message);

    /// <summary>键形态判定结果（是否位置键 + 建议身份键 + 命中模板）。</summary>
    private readonly record struct KeyShapeVerdict(bool IsPositionKey, string? SuggestIdentity, string? Template);

    /// <summary>
    /// 身份键 / 位置键形态判定（G2：把「调用方自觉」升级为框架可判）。
    /// <para>
    /// 判据载体 = 声明面位置模板（结构事实），禁在本类硬编码任何键前缀：
    /// 同域任一位置模板能反解输入键、其反解覆盖身份全部上下文占位符、且至少一个占位符取值与身份反解不同
    /// ⇒ 输入键是<b>位置键</b>（如 <c>smsg.c1</c> 被身份模板 <c>{container}</c> 整体吞成容器名）。
    /// </para>
    /// <para>
    /// 该判定必须先于运行域校验：否则同一个错误会以 <c>materialize.run-scope-missing</c> 呈现，
    /// 错误码指向真因之外（2026-10-28 误归因 ≈ 3 小时）。
    /// </para>
    /// </summary>
    private KeyShapeVerdict InspectKeyShape(NodeMaterializeRequest request, IReadOnlyDictionary<string, string> values)
    {
        if (_identity.ContextKeys.Count == 0)
        {
            return new KeyShapeVerdict(false, null, null);
        }

        var domain = _domain ?? request.Domain;
        var candidates = string.IsNullOrWhiteSpace(domain)
            ? _placements.All
            : _placements.ByDomain(domain!);

        foreach (var spec in candidates)
        {
            if (spec.State == PlacementState.Retired)
            {
                continue;
            }

            // 与身份模板同形的位置键 = 身份键本身（不是「冒充」）。
            if (!KeyTemplateEvaluator.TemplatesDistinguishable(spec.KeyTemplate, _identity.Template))
            {
                continue;
            }

            if (!KeyTemplateEvaluator.TryParseValues(spec.KeyTemplate, request.Key, out var positionValues))
            {
                continue;
            }

            if (_identity.ContextKeys.Any(key => !positionValues.ContainsKey(key)))
            {
                continue;
            }

            var differs = false;
            foreach (var key in _identity.ContextKeys)
            {
                if (positionValues.TryGetValue(key, out var fromPosition) &&
                    values.TryGetValue(key, out var fromIdentity) &&
                    !string.Equals(fromPosition, fromIdentity, StringComparison.Ordinal))
                {
                    differs = true;
                    break;
                }
            }

            if (!differs)
            {
                continue;
            }

            var suggest = KeyTemplateEvaluator.TryEvaluate(_identity.Template, positionValues, out var rebuilt, out _)
                ? rebuilt
                : null;
            return new KeyShapeVerdict(true, suggest, spec.KeyTemplate);
        }

        return new KeyShapeVerdict(false, null, null);
    }

    /// <summary>
    /// 建议身份键（G2-4 归因单源）：输入键可由某位置模板反解时，用该反解值回代身份模板；
    /// 否则退回「按身份模板反解得到的值」（= 输入键本身，说明问题不在形态而在运行域）。
    /// </summary>
    private string SuggestIdentityKey(NodeMaterializeRequest request, IReadOnlyDictionary<string, string> values)
    {
        var verdict = InspectKeyShape(request, values);
        if (verdict.SuggestIdentity is { Length: > 0 })
        {
            return verdict.SuggestIdentity;
        }

        return KeyTemplateEvaluator.TryEvaluate(_identity.Template, values, out var rebuilt, out _)
            ? rebuilt
            : request.Key;
    }

    public Task<NodeMaterializationResult> MaterializeAsync(
        NodeMaterializeRequest request,
        CancellationToken cancellationToken = default)
        => MaterializeCoreAsync(request, null, cancellationToken, delete: false);

    /// <summary>
    /// 读-改-写单一入口：与 <see cref="MaterializeAsync"/> 共用同一写门、键形门、运行域门、缺省合并与载体异常隔离，
    /// 差异仅在载荷来源——在门内读取当前记录后交由 <paramref name="mutate"/> 产出新载荷。
    /// <paramref name="mutate"/> 收到 <c>null</c> 表示记录不存在（由调用方决定是否拒绝）。
    /// </summary>
    public Task<NodeMaterializationResult> MutateAsync(
        NodeMaterializeRequest request,
        Func<PlacementSpec, string?, NodePlacementMutation> mutate,
        CancellationToken cancellationToken = default)
    {
        if (mutate is null) throw new ArgumentNullException(nameof(mutate));

        return MaterializeCoreAsync(request, mutate, cancellationToken, delete: false);
    }

    /// <summary>
    /// 删除单一入口：与 <see cref="MaterializeAsync"/> 共用同一写门、键形门、运行域门与载体异常隔离，
    /// 差异仅在写动作——门内 <see cref="INodeCarrier.DeleteAsync"/> 而非形态编码 + upsert。
    /// 键缺失 ⇒ 该位置 <see cref="CarrierWriteStatus.Rejected"/> + 可见化诊断（不阻断其它位置）。
    /// </summary>
    public Task<NodeMaterializationResult> DeleteAsync(
        NodeMaterializeRequest request,
        CancellationToken cancellationToken = default)
        => MaterializeCoreAsync(request, null, cancellationToken, delete: true);

    private async Task<NodeMaterializationResult> MaterializeCoreAsync(
        NodeMaterializeRequest request,
        Func<PlacementSpec, string?, NodePlacementMutation>? mutate,
        CancellationToken cancellationToken,
        bool delete)
    {
        var collected = new List<NodeDiagnostic>();
        var results = new List<NodePlacementResult>();

        if (string.IsNullOrWhiteSpace(request.Key))
        {
            return Reject(request.Key, "materialize.empty-key", "身份键为空", collected, results);
        }

        // 载荷二选一（结构事实判据，不读执行者叙述）：JSON 文本与结构化载荷同时给出 ⇒ 双源，拒写。
        if (request.Payload is not null && !string.IsNullOrEmpty(request.Json))
        {
            return Reject(
                request.Key,
                "write.payload-json-exclusive",
                "结构化载荷与 JSON 文本同时给出（二选一）",
                collected,
                results);
        }

        // 读-改-写以文本为工作面：结构化载荷不支持 mutation（否则 mutation 产物与载荷互斥）。
        if (request.Payload is not null && mutate is not null)
        {
            return Reject(
                request.Key,
                "write.payload-mutate-exclusive",
                "结构化载荷不支持读-改-写（MutateAsync 以文本为工作面）",
                collected,
                results);
        }

        if (!KeyTemplateEvaluator.TryParseValues(_identity.Template, request.Key, out var values))
        {
            return Reject(
                request.Key,
                "materialize.key-unparsable",
                $"身份键不符合身份规范 '{_identity.Template}'",
                collected,
                results);
        }

        // 键形态门（G2-1，先于运行域校验）：位置键冒充身份键 ⇒ 专用拒绝码，
        // 禁以 run-scope-missing 呈现（错误码须指向真因）。
        var shape = InspectKeyShape(request, values);
        if (shape.IsPositionKey)
        {
            return Reject(
                request.Key,
                "materialize.key-is-position-key",
                $"输入键 '{request.Key}' 是位置键形态（命中位置模板 '{shape.Template}'），"
                + $"身份模板为 '{_identity.Template}'；"
                + (shape.SuggestIdentity is { Length: > 0 }
                    ? $"应传入身份键 suggest={shape.SuggestIdentity}"
                    : "应传入身份键"),
                collected,
                results);
        }

        // 运行域校验（可选）：身份键 Context 段须与框架侧「当前 run」一致 ——
        // 把「身份靠调用方自觉」升级为「框架可校验」；不一致即 Rejected（不写入任何位置）。
        if (RunScopeViolation(request, values, SuggestIdentityKey(request, values)) is { } violation)
        {
            return Reject(request.Key, violation.Code, violation.Message, collected, results);
        }

        var candidates = ResolvePlacements(request, collected);
        if (candidates.Count == 0)
        {
            // 派生码短路（E2）：已有 placement.unknown（带 id）时不再追加 placement.none ——
            // none 恒由 unknown 派生，两码并报会让「缺哪个 id」被第二个码冲淡。
            if (collected.Any(static d => d.Code == "placement.unknown"))
            {
                Report(collected);
                return new NodeMaterializationResult(MaterializeStatus.Rejected, request.Key, results, collected);
            }

            return Reject(
                request.Key,
                "placement.none",
                "无可用位置声明（域内无 Active 位置 / 未指定位置）",
                collected,
                results);
        }

        // 缺省补齐只作用于"规范化载荷"：raw 位置按 N11 原样整存调用方原文，故惰性计算（缺省为空 ⇒ 原样）
        var mergedPayload = (string?)null;

        string PayloadSourceFor(PlacementSpec spec, string sourceJson)
        {
            if (spec.Form != PlacementForm.Raw)
            {
                // 纯写路径的源载荷恒定，可整批复用；读-改-写逐位置源不同，必须各自合并。
                return mutate is null
                    ? mergedPayload ??= _defaults.Merge(sourceJson)
                    : _defaults.Merge(sourceJson);
            }

            if (_defaults.FieldCount > 0)
            {
                collected.Add(new NodeDiagnostic(
                    "form.raw-verbatim",
                    NodeDiagnosticSeverity.Info,
                    "形态 raw：按外部原文整存，缺省声明不注入（缺省仅作用于规范化载荷）",
                    spec.PlacementId));
            }

            return sourceJson;
        }

        foreach (var spec in candidates)
        {
            if (spec.State == PlacementState.Retired)
            {
                collected.Add(new NodeDiagnostic(
                    "placement.retired",
                    NodeDiagnosticSeverity.Info,
                    "位置已退役：不再命中（跳过）",
                    spec.PlacementId));
                continue;
            }

            if (!_carriers.TryGet(spec.CarrierId, out var carrier))
            {
                collected.Add(new NodeDiagnostic(
                    "carrier.unbound",
                    NodeDiagnosticSeverity.Warning,
                    $"载体 '{spec.CarrierId}' 未注册：该位置记为 Unbound（不阻断其它位置）",
                    spec.PlacementId));
                results.Add(new NodePlacementResult(spec.PlacementId, string.Empty, null, "carrier-unbound"));
                continue;
            }

            if (!spec.IsWritable)
            {
                collected.Add(new NodeDiagnostic(
                    "placement.legacy-read-only",
                    NodeDiagnosticSeverity.Error,
                    "位置为 Legacy：拒写可读",
                    spec.PlacementId));
                results.Add(new NodePlacementResult(spec.PlacementId, string.Empty, CarrierWriteStatus.Rejected, "legacy-read-only"));
                continue;
            }

            if (request.WriterId is not null &&
                !string.Equals(request.WriterId, spec.WriterId, StringComparison.Ordinal))
            {
                collected.Add(new NodeDiagnostic(
                    "write.writer-mismatch",
                    NodeDiagnosticSeverity.Error,
                    $"写入者与位置声明不一致（声明 writer='{spec.WriterId}'）",
                    spec.PlacementId));
                results.Add(new NodePlacementResult(spec.PlacementId, string.Empty, CarrierWriteStatus.Rejected, "writer-mismatch"));
                continue;
            }

            var placementKey = KeyTemplateEvaluator.Evaluate(spec.KeyTemplate, values);
            if (!delete && !_codec.IsLossless(spec.Form))
            {
                collected.Add(new NodeDiagnostic(
                    "form.lossy",
                    NodeDiagnosticSeverity.Info,
                    $"形态 '{spec.Form}' 有损（摘要不可还原原文，读侧须以原文位置为准）",
                    spec.PlacementId));
            }

            var target = $"{spec.CarrierId}|{placementKey}";

            CarrierWriteResult write;
            try
            {
                write = await _writeGate
                    .RunAsync(
                        target,
                        async () =>
                        {
                            if (delete)
                            {
                                // 删除与 Upsert 同一写门：载体异常由下方统一隔离开关捕获，不半静默穿透。
                                var deleted = await carrier
                                    .DeleteAsync(placementKey, cancellationToken)
                                    .ConfigureAwait(false);
                                if (deleted)
                                {
                                    return CarrierWriteResult.Written();
                                }

                                collected.Add(new NodeDiagnostic(
                                    "delete.key-missing",
                                    NodeDiagnosticSeverity.Warning,
                                    "删除目标不存在：键缺失（该位置无记录，未变更）",
                                    spec.PlacementId));
                                return CarrierWriteResult.Rejected("delete-key-missing");
                            }

                            var sourceJson = request.Json;
                            if (mutate is not null)
                            {
                                // 门内读取 ⇒ 与其它写路径的 Upsert 互斥，读-改-写不丢更新。
                                var record = await carrier
                                    .ReadAsync(placementKey, cancellationToken)
                                    .ConfigureAwait(false);
                                var mutation = mutate(spec, record?.Json);
                                if (!mutation.Ok)
                                {
                                    collected.Add(new NodeDiagnostic(
                                        mutation.DiagnosticCode ?? "write.mutation-rejected",
                                        NodeDiagnosticSeverity.Error,
                                        mutation.Reason ?? "mutation-rejected",
                                        spec.PlacementId));
                                    return CarrierWriteResult.Rejected(mutation.Reason ?? "mutation-rejected");
                                }

                                sourceJson = mutation.Json!;
                            }

                            // 结构化载荷：形态须无损（摘要形态无法承载记录 ⇒ 拒写该位置，不写半个载荷）。
                            if (request.Payload is not null && !_codec.IsLossless(spec.Form))
                            {
                                collected.Add(new NodeDiagnostic(
                                    "write.payload-lossy-form",
                                    NodeDiagnosticSeverity.Error,
                                    $"位置形态 '{spec.Form}' 有损，无法承载结构化载荷（该位置未写入）",
                                    spec.PlacementId));
                                return CarrierWriteResult.Rejected("payload-lossy-form");
                            }

                            var payloadText = request.Payload is null
                                ? _codec.Encode(spec.Form, PayloadSourceFor(spec, sourceJson))
                                : string.Empty;
                            return await carrier
                                .UpsertAsync(placementKey, payloadText, cancellationToken, request.Meta, request.Payload)
                                .ConfigureAwait(false);
                        },
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (NodeWriteConflictException ex)
            {
                collected.Add(new NodeDiagnostic(
                    "write.gate-conflict",
                    NodeDiagnosticSeverity.Error,
                    ex.Message,
                    spec.PlacementId));
                results.Add(new NodePlacementResult(spec.PlacementId, placementKey, CarrierWriteStatus.Rejected, "gate-conflict"));
                continue;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 载体异常不得半静默穿透：该位置明确失败 + 可见化，其余位置继续（不丢归因）。
                collected.Add(new NodeDiagnostic(
                    "write.carrier-failed",
                    NodeDiagnosticSeverity.Error,
                    $"载体 '{spec.CarrierId}' 写入异常：{ex.Message}（该位置未完成）",
                    spec.PlacementId));
                results.Add(new NodePlacementResult(
                    spec.PlacementId, placementKey, CarrierWriteStatus.Rejected, "carrier-failed"));
                continue;
            }

            if (write.Status == CarrierWriteStatus.Conflict)
            {
                collected.Add(new NodeDiagnostic(
                    "write.conflict",
                    NodeDiagnosticSeverity.Error,
                    $"同位置异载荷：{write.Reason}（版本化/可见化冲突，不静默覆盖）",
                    placementKey));
            }

            results.Add(new NodePlacementResult(spec.PlacementId, placementKey, write.Status, write.Reason));
        }

        Report(collected);

        return new NodeMaterializationResult(Aggregate(results), request.Key, results, collected);
    }

    private IReadOnlyList<PlacementSpec> ResolvePlacements(NodeMaterializeRequest request, List<NodeDiagnostic> collected)
    {
        if (request.PlacementIds is { Count: > 0 })
        {
            var selected = new List<PlacementSpec>();
            foreach (var id in request.PlacementIds)
            {
                if (_placements.TryGet(id, out var spec))
                {
                    selected.Add(spec);
                }
                else
                {
                    collected.Add(new NodeDiagnostic(
                        "placement.unknown",
                        NodeDiagnosticSeverity.Error,
                        $"位置未声明: id='{id}'（该域位置注册表无此 id；请核对声明面 placements 与调用点常量）",
                        id));
                }
            }

            return selected;
        }

        var domain = request.Domain ?? string.Empty;
        return domain.Length == 0
            ? Array.Empty<PlacementSpec>()
            : _placements.ByDomain(domain).ToArray();
    }

    /// <summary>位置结果 → 整体状态（写侧单一归并口径，供所有写路径复用）。</summary>
    public static MaterializeStatus Aggregate(IReadOnlyList<NodePlacementResult> results)
    {
        if (results.Any(r => r.Status == CarrierWriteStatus.Conflict))
        {
            return MaterializeStatus.Conflict;
        }

        if (results.Any(r => r.Status == CarrierWriteStatus.Rejected))
        {
            return MaterializeStatus.Rejected;
        }

        if (results.Any(r => r.Status is null))
        {
            return MaterializeStatus.Unbound;
        }

        return results.Any(r => r.Status == CarrierWriteStatus.Written)
            ? MaterializeStatus.Written
            : MaterializeStatus.Unchanged;
    }

    private NodeMaterializationResult Reject(
        string key,
        string code,
        string message,
        List<NodeDiagnostic> collected,
        List<NodePlacementResult> results)
    {
        collected.Add(new NodeDiagnostic(code, NodeDiagnosticSeverity.Error, message, key));
        Report(collected);
        return new NodeMaterializationResult(MaterializeStatus.Rejected, key, results, collected);
    }

    private void Report(List<NodeDiagnostic> collected)
    {
        foreach (var diagnostic in collected)
        {
            _diagnostics.Report(diagnostic);
        }
    }
}
