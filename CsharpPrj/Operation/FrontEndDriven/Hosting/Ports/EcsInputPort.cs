#nullable enable

using System;
using ECS.Core;
using ECS.Bridge;
using ECS.Components;
using TConfig;
using FrontEndDriven.ECS.Components;
using System.Collections.Generic;
using System.Linq;
using CSG.Unified;
using FrontEndDriven.Abstractions;
using FrontEndDriven.ControlLookup;
using FrontEndDriven.Protocol;
using FrontEndDriven.WinForms.Adapter;
using FrontEndDriven.WinForms.Applier;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.ECS;
using FrontEndDriven.ECS.Creation;
using FrontEndDriven.ControlRender.Layout;
using FrontEndDriven.Shared;
using FrontEndDriven.Shared.Utils;
using TConfig.ECS.Components;
using System.Windows.Forms;
using FrameworkAbstractions.ComponentRegistry;
using FrontEndDriven.ControlInteraction.Interaction;
using Share.EventBindingOrchestrator.Binding;

namespace Ports;

public sealed class EcsInputPort
{
    private readonly EntityManager _entityManager;
    private readonly ControlPool _controlPool;
    private readonly ConfigDrivenControlFactory _configDrivenFactory;

    public event Action? DataChanged;

    public EcsInputPort(
        EntityManager entityManager,
        ControlPool controlPool,
        ConfigDrivenControlFactory configDrivenFactory)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _controlPool = controlPool ?? throw new ArgumentNullException(nameof(controlPool));
        _configDrivenFactory = configDrivenFactory ?? throw new ArgumentNullException(nameof(configDrivenFactory));
    }

    public Entity LoadConfig(UIConfiguration config, string scope = "MainLayout")
    {
        if (config == null)
            throw new ArgumentNullException(nameof(config));

        // FrontEndDriven 亦解析 events.bindings.workflows：把配置树中声明的显式工作流定义
        // 注册进事件执行服务（WorkflowMethodExecutionService → FunctionHub），使事件绑定可将
        // click 指向工作流名执行多节点编排（而非裸函数自动包装），参数经事件命名参数传递。
        RegisterDeclaredWorkflows(config, scope);

        var rootEntity = _configDrivenFactory.Convert(config, scope);

        FrontEndDrivenLog.Log("EcsInputPort_LoadConfig_complete",
            new { rootEntityId = rootEntity.Id.ToString(), scope });

        return rootEntity;
    }

    /// <summary>
    /// FrontEndDriven 配置侧交互注册（A0/A1）：UIConfiguration → 交互图（host/page 两域）→
    /// ① 注册 page 域实体（无物理控件，供 EcsEventBus 按域限定键命中）；
    /// ② 合并两域 bindings.workflows 并一次性注册（同名冲突 fail-fast，禁静默覆盖）。
    /// </summary>
    private void RegisterDeclaredWorkflows(UIConfiguration config, string scope)
    {
        if (config?.Views is not { Count: > 0 })
            return;

        var nodes = InteractionGraphProjector.Project(config);
        if (nodes.Count == 0) return;

        var registeredEntities = new InteractionEntityRegistrar(_entityManager).Register(nodes, scope);

        var collected = InteractionGraphProjector.CollectWorkflows(nodes, out var conflicts);
        if (conflicts.Count > 0)
        {
            throw new InvalidOperationException(
                $"交互工作流声明冲突（禁止静默覆盖）：{string.Join("; ", conflicts)}");
        }

        if (collected.Count == 0)
            return;

        var exec = FrameworkAbstractions.ComponentRegistry.AppServiceProvider
            .Resolve<TConfig.IEventExecutionService>();
        if (exec != null)
        {
            exec.RegisterWorkflows(collected);
            FrontEndDrivenLog.Log("EcsInputPort_RegisterWorkflows",
                new
                {
                    workflowCount = collected.Count,
                    pageEntities = registeredEntities,
                    names = string.Join(",", collected.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                });
        }
    }

    public void ApplyDataChange<T>(Entity entity, T newValue, Func<T?, T>? updateAction = null)
        where T : struct, IComponent
    {
        if (!entity.IsValid)
            throw new ArgumentException("Entity 无效", nameof(entity));

        FrontEndDrivenLog.Log("EcsInputPort_ApplyDataChange_start",
            new { entityId = entity.Id.ToString(), componentType = typeof(T).Name });

        try
        {
            if (updateAction != null)
            {
                var oldValue = _entityManager.HasComponent<T>(entity)
                    ? _entityManager.GetComponent<T>(entity)
                    : default(T?);
                var updated = updateAction(oldValue);
                _entityManager.AddOrSetComponent(entity, updated);
            }
            else
            {
                _entityManager.AddOrSetComponent(entity, newValue);
            }
        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("EcsInputPort_ApplyDataChange_failed",
                new { entityId = entity.Id.ToString(), componentType = typeof(T).Name, error = ex.Message });
            throw;
        }

        DataChanged?.Invoke();
    }


}
