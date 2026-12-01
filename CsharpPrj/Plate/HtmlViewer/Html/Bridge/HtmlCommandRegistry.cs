#nullable enable

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Modules.Foundations.CommandKernel;
using UiBackend.Abstractions;

namespace UiBackend.Html;

/// <summary>
/// 命令分发表（通用，零领域）——把 <c>cmd → handler</c> 注册为保序表，消除领域库里的
/// <c>if (cmd == …)</c> 长链；<see cref="Commands"/> 即注册序（装配对账 / 白名单单一来源）。
/// handler 形如 <c>(context, payload) → RenderOutput</c>；未命中由 <see cref="HtmlMessageBridge{TContext}"/> 走默认命令。
/// <para>机制委托 L1 内核 <see cref="CommandRegistryKernel{TKey,THandler}"/>：注册期同键重复 = 编程错误（FailFast 抛），
/// 与 Share 命令框架共用同一内核，二者皆消费方。</para>
/// </summary>
/// <typeparam name="TContext">handler 上下文类型（由消费方注入，零领域约束）。</typeparam>
public sealed class HtmlCommandRegistry<TContext>
{
    private readonly CommandRegistryKernel<string, Func<TContext, HtmlBridgePayload, Task<RenderOutput>>> _kernel;

    /// <param name="comparer">查表比较器（默认忽略大小写）。</param>
    /// <param name="allowedSeparator">允许命令串连接符（默认 <c>" | "</c>）。</param>
    public HtmlCommandRegistry(IEqualityComparer<string>? comparer = null, string allowedSeparator = " | ")
    {
        _kernel = new CommandRegistryKernel<string, Func<TContext, HtmlBridgePayload, Task<RenderOutput>>>(
            comparer ?? StringComparer.OrdinalIgnoreCase, allowedSeparator);
    }

    /// <summary>注册命令 handler（注册序即 <see cref="Commands"/> 序；同键重复注册 = 编程错误，FailFast 抛）。</summary>
    public void Register(string cmd, Func<TContext, HtmlBridgePayload, Task<RenderOutput>> handler)
        => _kernel.Register(
            new CommandRegistration<string, Func<TContext, HtmlBridgePayload, Task<RenderOutput>>>(cmd, handler));

    /// <summary>解析命令（忽略大小写）；命中 → handler。</summary>
    public bool TryResolve(string cmd, out Func<TContext, HtmlBridgePayload, Task<RenderOutput>> handler)
        => _kernel.TryResolve(cmd, out handler);

    /// <summary>已注册命令清单（注册序；装配对账 / 诊断用）。</summary>
    public IReadOnlyList<string> Commands => _kernel.Keys;

    /// <summary>允许命令串（诊断文案单一来源；由注册表派生）。</summary>
    public string Allowed => _kernel.Allowlist;
}
