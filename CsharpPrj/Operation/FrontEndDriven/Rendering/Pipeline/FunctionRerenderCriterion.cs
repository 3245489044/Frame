#nullable enable

using System;
using Share.EventBindingOrchestrator.Execution;

namespace FrontEndDriven.Initial.RenderPipeline;

/// <summary>重渲染裁决的归因码（日志字段唯一词表；不是描述、不参与判定）。</summary>
public static class RerenderReasonCodes
{
    public const string ReRenderScope = "affinity-re-render-scope";
    public const string SelfRendered = "affinity-self-rendered";
    public const string DeclaredNone = "affinity-none";
}

/// <summary>函数执行后的重渲染裁决结果（是否重放作用域快照 + 归因码）。</summary>
public readonly record struct RerenderDecision(bool ShouldRerender, string ReasonCode);

/// <summary>
/// 「函数执行后是否需要重渲染」的唯一判据（<c>«logic:LO.Resolve@inst table»</c>）。
/// <para>输入只有<b>声明</b>（<see cref="RenderingAffinity"/>，由执行门面随 FunctionExecuted 事件携带），
/// 与 scope 是否为空无关：非空 scope 不再构成隐式重渲染理由。未登记的函数由门面兜底 <c>None</c> ⇒ 不重渲染。</para>
/// <para>完备性：三值逐条可判；未知枚举值 <b>Halt</b>（抛错，不静默归入 None）。</para>
/// <para>登记面唯一：函数名 → 亲和度的<b>唯一</b>登记处仍是
/// <see cref="FunctionCallFacade"/> 的显式映射表（本类不另建第二张表）。</para>
/// </summary>
public static class FunctionRerenderCriterion
{
    /// <summary>按声明裁决：仅 <see cref="RenderingAffinity.ReRenderScope"/> 放行。</summary>
    public static RerenderDecision Evaluate(RenderingAffinity affinity) => affinity switch
    {
        RenderingAffinity.ReRenderScope => new RerenderDecision(true, RerenderReasonCodes.ReRenderScope),

        // 函数内部已完成完整渲染（LoadAndRender 类）：桥再重放即同 scope 双渲染。
        RenderingAffinity.SelfRendered => new RerenderDecision(false, RerenderReasonCodes.SelfRendered),

        // 契约默认值：函数执行不触发 UI 渲染（输出写回走 output= 的直接投影，不依赖整窗重放）。
        RenderingAffinity.None => new RerenderDecision(false, RerenderReasonCodes.DeclaredNone),

        _ => throw new ArgumentOutOfRangeException(
            nameof(affinity), affinity,
            "未登记的渲染亲和度（新增枚举值须在 FunctionRerenderCriterion 显式登记，禁静默归入 None）")
    };
}
