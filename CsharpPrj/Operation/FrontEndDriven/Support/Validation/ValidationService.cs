#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using ECS.Core;
using FrontEndDriven.ControlRender.Layout;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.ECS.Components;
using FrontEndDriven.Pipeline;
using FrontEndDriven.Validation.Diagnostics;
using FrontEndDriven.Validation.Validators;

namespace FrontEndDriven.Validation;

/// <summary>
/// 渲染校验服务：持有对齐 ValidationFramework 的 <see cref="EntityValidationEngine"/> + 默认实体校验器，
/// 提供「校验并组装 RenderAuditReport」的审计入口，供渲染管线 RenderValidationStage 消费
/// （audit-only，非抛出，不阻断渲染）。使此前未接线的验证子系统成为渲染管线的真实消费方。
/// </summary>
public sealed class ValidationService
{
    public EntityValidationEngine Engine { get; }

    public ValidationService(IEnumerable<IEntityValidator>? validators = null)
    {
        Engine = new EntityValidationEngine("FrontEndDriven.RenderValidation");
        Engine.RegisterValidators(validators ?? DefaultValidators());
    }

    /// <summary>默认实体校验器集（完整度 / 布局 / 样式 / 事件绑定 / 尺寸能力）。</summary>
    public static IEnumerable<IEntityValidator> DefaultValidators()
    {
        yield return new ComponentCompletenessValidator();
        yield return new LayoutValidator();
        yield return new ControlSizeCapabilityValidator();
        yield return new StyleValidator();
        yield return new EventBindingValidator();
    }

    /// <summary>
    /// 按渲染 scope 校验实体并发布审计摘要。
    /// 全量 scope（空串）等价于 <see cref="ValidateAll"/>；具名 scope 只校验
    /// <see cref="ScopeComponent"/> 精确匹配的实体。无 scope 组件的实体不会被猜测归属。
    /// </summary>
    public RenderAuditReport ValidateScope(EntityManager entityManager, string scope)
    {
        ArgumentNullException.ThrowIfNull(entityManager);
        return ValidateCore(
            entityManager, scope, entities: null, filterByScope: !RenderScope.IsAll(scope));
    }

    /// <summary>
    /// 在给定候选实体集合内按 scope 筛选并校验。具名 scope 仅保留 <see cref="ScopeComponent"/>
    /// 精确匹配的实体；全量 scope 使用整个候选集合。重复实体只校验一次。
    /// </summary>
    public RenderAuditReport ValidateScope(
        EntityManager entityManager,
        IEnumerable<Entity> entities,
        string scope)
    {
        ArgumentNullException.ThrowIfNull(entityManager);
        ArgumentNullException.ThrowIfNull(entities);

        var isAll = RenderScope.IsAll(scope);

        // 现有引擎的实体集重载是 ValidateEntity；逐实体执行可复用其目标过滤，无需改变公共引擎 API。
        // 每个实体独立汇总，TotalChecked 用实际完成校验的实体数，而不是全世界实体数。
        return ValidateCore(entityManager, scope, entities, filterByScope: !isAll);
    }

    /// <summary>校验渲染世界全部实体（保留原 Validate 公共 API 的全量语义），组装审计报告并日志。</summary>
    public RenderAuditReport ValidateAll(EntityManager entityManager, string scope)
    {
        ArgumentNullException.ThrowIfNull(entityManager);
        return ValidateCore(entityManager, scope, entities: null, filterByScope: false);
    }

    /// <summary>兼容入口：显式表示全量审计；新局部渲染调用方应使用 <see cref="ValidateScope"/>。</summary>
    public RenderAuditReport Validate(EntityManager entityManager, string scope)
        => ValidateAll(entityManager, scope);

    private RenderAuditReport ValidateCore(
        EntityManager entityManager,
        string scope,
        IEnumerable<Entity>? entities,
        bool filterByScope)
    {
        var scopeLabel = RenderScope.Label(scope);
        var scoped = filterByScope;

        // E-14①：筛选、计数与校验器异常都必须隔离为日志（audit-only，不得打断渲染阶段）。
        // A3：崩溃 ≠ 通过——空结果不得再携带 ValidationIsValid=true，须显式标记 ValidatorCrashed。
        var result = new ValidationResult();
        Exception? validatorCrash = null;
        List<Entity>? selected = null;
        var selectedCount = 0;
        try
        {
            // 全量且未给候选集时不复制 ECS 实体列表，继续走引擎的一次 ValidateAll。
            if (filterByScope)
            {
                selected = (entities ?? entityManager.GetAllEntities())
                    .Distinct()
                    .Where(entity => LayoutQuery.IsInScope(entityManager, entity, scope))
                    .ToList();
                selectedCount = selected.Count;
            }
            else if (entities != null)
            {
                selected = entities.Distinct().ToList();
                selectedCount = selected.Count;
            }
            else
            {
                selectedCount = entityManager.GetEntityCount();
            }

            if (selected == null)
            {
                result = Engine.ValidateAll(entityManager);
            }
            else
            {
                foreach (var entity in selected)
                {
                    var single = Engine.ValidateEntity(entity, entityManager);
                    Merge(result, single);
                }
            }
        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("RenderValidationStage_validator_exception",
                new { scope = scopeLabel, error = ex.Message, type = ex.GetType().Name });
            validatorCrash = ex;
        }

        var report = new RenderAuditReport
        {
            Timestamp = DateTime.UtcNow,
            // 不改 RenderAuditReport 公共契约：覆盖范围由 PipelineName + TotalEntities 表达，
            // 结构化日志另带 scope/coverage 字段。
            PipelineName = scoped
                ? "RenderValidationScope:" + scopeLabel
                : "RenderValidationAll",
            // 实际覆盖 = 已完成校验的实体数；崩溃时不把选中但未跑完的实体算作已覆盖。
            TotalEntities = result.TotalChecked
        };
        ValidationAuditCollector.Collect(report, result);

        if (validatorCrash != null)
        {
            report.ValidatorCrashed = true;
            report.ValidationIsValid = false;
            report.ValidationErrorDetails.Add(
                $"validator_exception: {validatorCrash.GetType().Name}: {validatorCrash.Message}");
        }

        // 报告不直接丢弃：摘要写入既有日志字段（不扩展消息模板），完整报告由 stage 放入 SharedData。
        var coverageSummary = $"{(scoped ? "scope-entities" : "all-entities")}, " +
                              $"selected={selectedCount}, completed={report.TotalEntities}, " +
                              $"crashed={report.ValidatorCrashed}; " + result.GetSummary();
        FrontEndDrivenLog.Log("RenderValidationStage_summary", new
        {
            scope = scopeLabel,
            summary = coverageSummary,
            issues = result.TotalIssues
        });

        if (result.TotalIssues > 0)
        {
            FrontEndDrivenLog.Log("RenderValidationStage_details",
                new { scope = scopeLabel, detail = result.GetDetailText() });
        }

        return report;
    }

    private static void Merge(ValidationResult target, ValidationResult source)
    {
        target.TotalChecked += source.TotalChecked;
        target.Errors.AddRange(source.Errors);
        target.Warnings.AddRange(source.Warnings);
    }
}
