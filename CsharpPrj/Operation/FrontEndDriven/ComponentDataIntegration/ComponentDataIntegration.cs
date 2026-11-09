
#nullable enable
using System;
using ECS.Core;
using FrameworkAbstractions.ECS;
using Modules.ComponentData.Enhanced;

namespace FrontEndDriven.ComponentDataIntegration;

/// <summary>
/// IComponentEventSource 薄适配：组件读取与事件转发统一委托既有
/// <see cref="EntityManagerEventSource"/>（ConcurrentDictionary 缓存），不再维护第二套反射/缓存实现。
/// 保留本公开类型的既有签名，避免调用方与 PublicApi 基线漂移。
/// </summary>
public sealed class EntityManagerEventSourceAdapter : IComponentEventSource
{
    private readonly EntityManagerEventSource _inner;

    public EntityManagerEventSourceAdapter(EntityManager entityManager)
    {
        if (entityManager is null) throw new ArgumentNullException(nameof(entityManager));
        _inner = new EntityManagerEventSource(entityManager);
    }

    public event Action<Entity, Type>? ComponentAdded
    {
        add => _inner.ComponentAdded += value!;
        remove => _inner.ComponentAdded -= value!;
    }

    public event Action<Entity, Type>? ComponentRemoved
    {
        add => _inner.ComponentRemoved += value!;
        remove => _inner.ComponentRemoved -= value!;
    }

    public event Action<Entity, Type, object?, object>? ComponentUpdated
    {
        add => _inner.ComponentUpdated += value!;
        remove => _inner.ComponentUpdated -= value!;
    }

    public T GetComponent<T>(Entity entity) where T : struct
        => _inner.GetComponent<T>(entity);

    public bool IsEntityValid(Entity entity)
        => _inner.IsEntityValid(entity);
}
