#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using ECS.Core;
using FrameworkAbstractions.ComponentRegistry;
using FrontEndDriven.Validation;
using Modules.Pipeline;

namespace FrontEndDriven.Pipeline;

/// <summary>
/// 渲染校验阶段（审计）：渲染区间结束后执行对齐 ValidationFramework 的实体校验（完整度/布局/样式/事件绑定）。
/// 全量请求校验全部实体；具名 scope 只校验带相同 ScopeComponent 的实体。
/// 报告摘要由 ValidationService 写结构化日志，完整报告发布到 <see cref="RenderContext.SharedData"/>。
/// 纯审计：非抛出、不阻断渲染，使验证引擎成为渲染管线真实消费方。
/// </summary>
public sealed class RenderValidationStage : PipelineStageBase<RenderContext>
{
    internal const string ReportKey = "RenderValidationStage.Report";

    private readonly EntityManager _entityManager;
    private readonly ValidationService _validationService;

    public RenderValidationStage(EntityManager entityManager, ValidationService? validationService = null)
        : base("RenderValidationStage", "EntityValidationEngine：按 RenderContext.Scope 选择实体集（全量/具名 scope 审计）")
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _validationService = validationService
            ?? AppServiceProvider.Resolve<ValidationService>()
            ?? new ValidationService();
    }

    public override bool CanExecute(RenderContext context)
        => context.PartRender;

    protected override Task ExecuteCoreAsync(RenderContext ctx, CancellationToken cancellationToken)
    {
        // 审计保持非抛出语义；现有同步校验引擎也不消费取消 token。
        var report = _validationService.ValidateScope(_entityManager, ctx.Scope);

        // 同一 RenderContext 可能复用：固定键保存最近一次审计报告，供后续 stage/结果组装/测试读取。
        // 报告本身不进入 RenderRunResult 公共契约；日志摘要已在 Service 内发布。
        ctx.SharedData[ReportKey] = report;
        return Task.CompletedTask;
    }
}
