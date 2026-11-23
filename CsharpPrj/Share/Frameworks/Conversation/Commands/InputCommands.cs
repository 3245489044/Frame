using Share.Conversation.Aggregates;

namespace Share.Conversation.Commands;

/// <summary>
/// 提交输入记录（唯一写命令）：用户/宿主把一段唯一文本登记为可寻址记录，而不是把它作为临时参数直传运行面。
/// </summary>
/// <param name="Scope">作用域（层级定位；判据载体 = 结构字段，不含执行者叙述）。</param>
/// <param name="Kind">输入种类（<see cref="InputKinds"/>）。</param>
/// <param name="Origin">来源（<see cref="InputOrigins"/>）。</param>
/// <param name="Text">唯一文本（不可确定性重算，只存一次）。</param>
public sealed record CommitInputCommand(
    InputScope Scope,
    string Kind,
    string Origin,
    string Text);
