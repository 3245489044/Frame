

using System;
using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;

namespace FrameworkAbstractions.ComponentRegistry
{
    public static class AppServiceProvider
    {
        private static IServiceProvider? _serviceProvider;
        private static readonly ConcurrentDictionary<Type, object> _fallbackRegistrations = new();

        private static readonly object _lock = new();

        public static IServiceProvider Current
        {
            get => _serviceProvider ?? throw new InvalidOperationException(
                "AppServiceProvider 尚未初始化。请在应用启动时调用 AppServiceProvider.Initialize(serviceProvider)。");
            private set => _serviceProvider = value;
        }

        public static void Initialize(IServiceProvider serviceProvider)
        {
            _serviceProvider = PortGuard.Required(serviceProvider, nameof(serviceProvider));
        }

        public static TService? Resolve<TService>()
        {
            if (_serviceProvider != null)
            {
                var service = _serviceProvider.GetService<TService>();
                if (service != null)
                    return service;
            }

            if (_fallbackRegistrations.TryGetValue(typeof(TService), out var instance))
            {
                return (TService)instance;
            }

            return default;
        }

        public static object? Resolve(Type serviceType)
        {
            serviceType = PortGuard.Required(serviceType, nameof(serviceType));

            if (_serviceProvider != null)
            {
                var service = _serviceProvider.GetService(serviceType);
                if (service != null)
                    return service;
            }

            if (_fallbackRegistrations.TryGetValue(serviceType, out var instance))
            {
                return instance;
            }

            return null;
        }

        public static TService ResolveRequired<TService>() where TService : class
        {
            var instance = Resolve<TService>();
            if (instance == null)
                throw new InvalidOperationException(
                    $"服务 {typeof(TService).Name} 未注册。请确保已在 DI 容器中注册。");
            return instance;
        }

        public static void Register<TService>(TService instance)
        {
            if (instance == null)
                throw new ArgumentNullException(nameof(instance));

            _fallbackRegistrations[typeof(TService)] = instance;
        }

        public static void Register(Type serviceType, object instance)
        {
            serviceType = PortGuard.Required(serviceType, nameof(serviceType));
            instance = PortGuard.Required(instance, nameof(instance));

            _fallbackRegistrations[serviceType] = instance;
        }

        /// <summary>
        /// 摘除回退注册（生命周期对偶：谁 <see cref="Register{TService}(TService)"/> 谁摘除）。
        /// <para>① 未注册时幂等、不抛（返回 false）。</para>
        /// <para>② <b>摘注册 ≠ 回收实例</b>：已 <see cref="Resolve{TService}"/> 出去的引用不会失效，
        /// 调用方仍可能持有已释放实例 ⇒ 消费方必须自查（例如 <c>IThreadingRuntime.IsDisposed</c>）。</para>
        /// <para>③ 只作用于回退注册表：服务若来自 <see cref="Initialize"/> 注入的 <see cref="IServiceProvider"/>，
        /// 容器不可变、无法在此摘除（返回 false，Resolve 仍可解析到）。</para>
        /// <para>④ 摘除后整体验证状态作废：<see cref="ValidateAll"/> 按当前注册表重算，不复用摘除前的绿结论。</para>
        /// </summary>
        public static bool Unregister<TService>() where TService : class => Unregister(typeof(TService));

        /// <inheritdoc cref="Unregister{TService}"/>
        public static bool Unregister(Type serviceType)
        {
            serviceType = PortGuard.Required(serviceType, nameof(serviceType));
            return _fallbackRegistrations.TryRemove(serviceType, out _);
        }

        public static bool IsRegistered<TService>() where TService : class
        {
            if (_serviceProvider?.GetService<TService>() != null)
                return true;

            return _fallbackRegistrations.ContainsKey(typeof(TService));
        }

        public static bool IsRegistered(Type serviceType)
        {
            if (_serviceProvider?.GetService(serviceType) != null)
                return true;

            return _fallbackRegistrations.ContainsKey(serviceType);
        }

        public static HealthCheckReport ValidateAll()
        {
            var report = new HealthCheckReport();

            if (_serviceProvider != null)
            {
                foreach (var kvp in _fallbackRegistrations)
                {
                    var reg = new ComponentRegistration
                    {
                        ServiceType = kvp.Key,
                        ServiceName = kvp.Key.Name,
                        Instance = kvp.Value,
                        Criticality = CriticalityLevel.Medium,
                        RegisteredAt = DateTime.UtcNow
                    };
                    report.Registered.Add(reg);
                }
            }
            else
            {
                foreach (var kvp in _fallbackRegistrations)
                {
                    var reg = new ComponentRegistration
                    {
                        ServiceType = kvp.Key,
                        ServiceName = kvp.Key.Name,
                        Instance = kvp.Value,
                        Criticality = CriticalityLevel.Medium,
                        RegisteredAt = DateTime.UtcNow
                    };
                    report.Registered.Add(reg);
                }
            }

            report.AllCriticalRegistered = report.MissingCritical.Count == 0;
            return report;
        }

        public static void Clear()
        {
            _fallbackRegistrations.Clear();
            _serviceProvider = null;
        }
    }
}
