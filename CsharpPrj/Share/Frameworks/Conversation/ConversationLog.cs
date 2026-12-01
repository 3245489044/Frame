using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Plate.JsonMethod.Serialization;

namespace Share.Conversation;

/// <summary>
/// 会话轮次游标（N-04：轮次口径唯一载体）——当前轮 / 最近用户轮 / 下一轮。
/// </summary>
/// <param name="Current">最近一条非系统消息的轮次（空会话 = 0）。</param>
/// <param name="LastUser">最近一条用户消息的轮次（无用户消息 ⇒ null）。</param>
/// <param name="Next">下一用户消息应使用的轮次（累计高水位）。</param>
public readonly record struct RoundCursor(int? Current, int? LastUser, int Next);

/// <summary>
/// 会话对话日志 —— 纯逻辑模型，零 Agent 依赖。消息列表只增不丢（AX-CORE.InformationMonotonicity）；
/// 会话累计轮次 <see cref="NextRound"/> 单调递增（= 用户消息计数，区别于循环轮次 AgentTaskItem.Round）。
/// <see cref="Stage"/> 是会话工作流步骤标识（声明式，不限定层数/子智能体），仅透传步骤名，不感知具体集合。
/// 序列化结果存 <c>Data.__conversation</c> 归档（随 AgentTaskItem.PayloadJson 全量持久化，重启不丢）。
/// </summary>
public sealed class ConversationLog
{
    // 平台选项单源（经 JsonSerializerFactory）；显式关闭 camelCase 以保持既有归档形态（PascalCase）不变。
    private static readonly JsonSerializerOptions JsonOpts = JsonSerializerFactory.Create(
        JsonContext.Compact,
        static options => options.PropertyNamingPolicy = null);

    private readonly List<ConversationMessage> _messages = new();

    /// <summary>全量消息（只增；窗口渲染取最近 window 条，全量仍可查询）。</summary>
    public IReadOnlyList<ConversationMessage> Messages => _messages;

    /// <summary>会话累计轮次（下一用户消息应使用的 Round；单调递增，从 0 起）。</summary>
    public int NextRound { get; private set; }

    /// <summary>当前所在用户轮次（最近一条 user 消息的 Round；无 user 消息为 null）。</summary>
    public int? LastUserRound => ComputeLastUserRound();

    /// <summary>轮次游标（N-04：三套口径的唯一读取点）。</summary>
    public RoundCursor Cursor => new(ComputeCurrentRound(), ComputeLastUserRound(), NextRound);

    /// <summary>追加一条用户消息（Round = NextRound+1，推进累计轮次）。</summary>
    public void AppendUser(string text) => Append(ConversationRole.User, null, null, text);

    /// <summary>追加一条 assistant 终答（Round 与最近 user 对齐；无 user 时回退 NextRound）。</summary>
    public void AppendAssistant(string text) => Append(ConversationRole.Assistant, null, null, text);

    /// <summary>追加一条工作流中层子智能体产出（气泡按 Stage/SubAgent 可折叠；Round 与最近 user 对齐）。</summary>
    public void AppendSubAgent(string? stage, string? subAgent, string text)
        => Append(ConversationRole.Tool, stage, subAgent, text);

    /// <summary>显式轮号追加用户消息（运行路径单源：轮号 = ctx.Round）。</summary>
    public void AppendUserAt(int round, string text) => AppendAt(ConversationRole.User, round, null, null, text);

    /// <summary>显式轮号追加子智能体产出（续跑轮/子 agent 与轮单元同号）。</summary>
    public void AppendSubAgentAt(int round, string? stage, string? subAgent, string text)
        => AppendAt(ConversationRole.Tool, round, stage, subAgent, text);

    /// <summary>追加一条系统消息（Round = 0，会话级）。</summary>
    public void AppendSystem(string text) => Append(ConversationRole.System, null, null, text);

    /// <summary>
    /// 单一追加入口（SingleImplementation）：统一 Round 推导（System=0 / User=NextRound+1 / 其余与最近 user 对齐）与
    /// 角色/阶段装载，四个 <see cref="AppendUser"/> 便捷过载均委托于此，消除逻辑分裂。
    /// </summary>
    public void Append(ConversationRole role, string? stage, string? subAgent, string text)
    {
        var round = role switch
        {
            ConversationRole.System => 0,
            ConversationRole.User => NextRound + 1,
            _ => AlignRound(),
        };
        AppendAt(role, round, stage, subAgent, text);
    }

    /// <summary>
    /// 显式轮号追加入口（轮单元单源）：运行路径由 <c>ctx.Round</c> 传入，禁止在日志内自算轮号。
    /// <para>仍推进 <see cref="NextRound"/>（仅 legacy 读兼容）；轮号权威在轮生命周期写者。</para>
    /// </summary>
    public void AppendAt(ConversationRole role, int round, string? stage, string? subAgent, string text)
    {
        if (round < 0) round = 0;
        _messages.Add(new ConversationFrame(
                role,
                string.Empty,
                text ?? string.Empty,
                round,
                string.IsNullOrWhiteSpace(stage)
                    ? ConversationFacts.Empty
                    : ConversationFacts.FromPairs(("stage", stage)),
                Stage: stage,
                SubAgent: subAgent)
            .ToMessage());
        if (role == ConversationRole.User) NextRound = Math.Max(NextRound, round);
    }

    /// <summary>追加一条已成型消息（保留显式 Round/Payload/AtUtc；供外部对话映射回灌，如 Cline → ur_histories）。User 时推进累计轮次。</summary>
    public void AppendRaw(ConversationMessage message)
    {
        if (message.Role == ConversationRole.User)
            NextRound = Math.Max(NextRound, message.Round);
        _messages.Add(message);
    }

    /// <summary>
    /// 移除指定轮次（Round=n）的全部消息（会话级 System Round=0 不受影响）；用于幂等重归档同一轮。
    /// <para>删轮后重算 <see cref="NextRound"/>：否则「删轮 + 重归档同轮」会跳到下一轮号，幂等不成立。</para>
    /// </summary>
    public void DropRound(int round)
    {
        if (round <= 0) return;
        if (_messages.RemoveAll(m => m.Round == round) > 0) RebuildNextRound();
    }

    /// <summary>获取指定轮次（Round=n，会话级 0 除外）的全部消息；无该轮返回空列表。</summary>
    public IReadOnlyList<ConversationMessage> GetRound(int round)
        => _messages.Where(m => m.Round == round).ToList();

    /// <summary>按轮次分组（升序键）；系统消息（Round=0）默认归入键 0 组。</summary>
    /// <param name="includeSessionLevel">是否把会话级（Round=0）作为一组返回（N-09：默认 true 保持既有行为）。</param>
    public IReadOnlyList<KeyValuePair<int, IReadOnlyList<ConversationMessage>>> GroupByRound(bool includeSessionLevel = true)
        => _messages
            .Where(m => includeSessionLevel || m.Round > 0)
            .GroupBy(m => m.Round)
            .OrderBy(g => g.Key)
            .Select(g => new KeyValuePair<int, IReadOnlyList<ConversationMessage>>(g.Key, g.ToList()))
            .ToList();

    /// <summary>会话级消息（Round=0）显式出口（N-09：与轮组分离，禁以「轮数 = 组数」推算）。</summary>
    public IReadOnlyList<ConversationMessage> SessionLevelMessages()
        => _messages.Where(m => m.Round == 0).ToList();

    /// <summary>最近一个活跃轮次（最近一条非系统消息的 Round；空会话返回 null）。</summary>
    public int? CurrentRound => ComputeCurrentRound();

    private int? ComputeCurrentRound() => _messages.LastOrDefault(m => m.Role != ConversationRole.System)?.Round;

    private int? ComputeLastUserRound() => _messages.LastOrDefault(m => m.Role == ConversationRole.User)?.Round;

    /// <summary>上下文是否需要压缩（非系统消息条数 &gt; 阈值；吸收旧 ShouldCompressContext 语义）。</summary>
    public bool NeedsCompaction(int threshold = DefaultCompactionThreshold)
        => CountNonSystem() > threshold;

    /// <summary>
    /// 压缩窗口：前置一条 system 摘要，保留最近 <paramref name="keep"/> 条非系统消息；空历史仅摘要。
    /// 信息不丢失的近似：摘要 + 最近窗口（配合持久化全量归档，见 InformationMonotonicity）。
    /// </summary>
    public IReadOnlyList<ConversationMessage> Compress(int keep = DefaultCompressKeep)
        => Compress(keep, DefaultCompressSummary);

    /// <summary>
    /// 压缩窗口（N-04：摘要文案由调用方传入声明面文案；C# 仅保留单一缺省常量）。
    /// </summary>
    /// <param name="keep">保留的最近非系统消息条数。</param>
    /// <param name="summary">摘要文案（空白 ⇒ 缺省文案）。</param>
    public IReadOnlyList<ConversationMessage> Compress(int keep, string summary)
    {
        var text = string.IsNullOrWhiteSpace(summary) ? DefaultCompressSummary : summary;
        var result = new List<ConversationMessage>
        {
            new ConversationFrame(
                    ConversationRole.System,
                    string.Empty,
                    text,
                    0,
                    ConversationFacts.Empty)
                .ToMessage(),
        };
        result.AddRange(RecentNonSystem(keep));
        return result;
    }

    /// <summary>缺省摘要文案（单点；调用方可经 <see cref="Compress(int, string)"/> 覆盖）。</summary>
    public const string DefaultCompressSummary = "[上下文摘要] 已压缩前文上下文，保留关键信息。";

    /// <summary>最近窗口 <paramref name="count"/> 条非系统消息（供 LLM 上下文投影；全量仍在 <see cref="Messages"/> 可查询）。</summary>
    public IReadOnlyList<ConversationMessage> Window(int count) => RecentNonSystem(count).ToList();

    /// <summary>默认压缩触发阈值（对齐旧 ShouldCompressContext 的 10）。</summary>
    public const int DefaultCompactionThreshold = 10;

    /// <summary>默认压缩保留条数（对齐旧 CompressHistory 的 5）。</summary>
    public const int DefaultCompressKeep = 5;

    private int CountNonSystem() => _messages.Count(m => m.Role != ConversationRole.System);

    /// <summary>最近 <paramref name="count"/> 条非 System 消息（窗口语义唯一实现：压缩 / 窗口 / 上下文渲染共用）。</summary>
    private IEnumerable<ConversationMessage> RecentNonSystem(int count)
        => WindowSlice.TakeLast(_messages.Where(m => m.Role != ConversationRole.System), count);

    /// <summary>渲染最近 <paramref name="window"/> 条（非 System）为 LLM 上下文；includeSystem 前置系统消息。</summary>
    public string ToPromptText(int window, bool includeSystem = true)
    {
        var sb = new StringBuilder();
        if (includeSystem)
            foreach (var m in _messages.Where(m => m.Role == ConversationRole.System))
                sb.AppendLine(m.Text);

        var recent = RecentNonSystem(window).ToList();

        foreach (var m in recent)
            sb.AppendLine($"{RoleLabel(m)}: {m.Text}");

        return sb.ToString().Trim();
    }

    /// <summary>序列化为 JSON（存 Data.__conversation 归档）。</summary>
    public string Serialize() => ConversationJson.Serialize(_messages, JsonOpts);

    /// <summary>从 JSON 反序列化；缺省/非法 → 空会话（原因经 <see cref="Deserialize(string?, out string?)"/> 可见化）。</summary>
    public static ConversationLog Deserialize(string? json) => Deserialize(json, out _);

    /// <summary>
    /// 从 JSON 反序列化（**失败可见**）：缺省 → 空会话 + <paramref name="error"/>=null；
    /// 非法 JSON → 空会话 + <paramref name="error"/>=原因（禁静默吞错，对齐 NoSilentOutlet 的 D 出口）。
    /// </summary>
    /// <param name="json">归档 JSON。</param>
    /// <param name="error">失败原因（成功为 null）。</param>
    public static ConversationLog Deserialize(string? json, out string? error)
    {
        var log = new ConversationLog();
        error = null;
        if (string.IsNullOrWhiteSpace(json)) return log;
        try
        {
            var list = ConversationJson.Deserialize<List<ConversationMessage>>(json, JsonOpts);
            if (list is not null)
                foreach (var m in list)
                    log._messages.Add(m);
        }
        catch (JsonException ex)
        {
            // 旧/非法数据 → 空会话（容错，不丢运行），但原因必须可观测。
            error = ex.Message;
        }
        log.RebuildNextRound();
        return log;
    }

    /// <summary>子智能体产出与 assistant 对齐最近用户轮次；无 user 时回退累计轮次（保底 ≥1）。</summary>
    private int AlignRound() => LastUserRound ?? Math.Max(NextRound, 1);

    /// <summary>反序列化后重建累计轮次（= 最大 user Round）。</summary>
    private void RebuildNextRound()
    {
        NextRound = _messages.Where(m => m.Role == ConversationRole.User).Select(m => m.Round).DefaultIfEmpty(0).Max();
    }

    /// <summary>角色标签（供窗口渲染）。角色名权威 = <see cref="ConversationMessageMappings.RoleName"/>；Stage 非空时附步骤名。</summary>
    private static string RoleLabel(ConversationMessage m)
    {
        var role = ConversationMessageMappings.RoleName(m.Role);
        return m.Role == ConversationRole.Tool && !string.IsNullOrWhiteSpace(m.Stage)
            ? $"{role}({m.Stage})"
            : role;
    }
}
