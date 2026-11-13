using ECS.Bridge;
using FrameworkAbstractions.ContainerAbstractions;
using FrontEndDriven.Container;
using FrontEndDriven.Eventing;
using FrontEndDriven.Gate;
using FrontEndDriven.State.Commands;
using FrontEndDriven.State.Projection;
using FrontEndDriven.WinForms.Adapter;
using FrameworkAbstractions.ComponentRegistry;
using TConfig;
using TConfig.ContextFrame.Abstractions;

namespace FrontEndDriven.State;

public static class StateServiceCollection
{
    private static volatile bool _registered;
    private static readonly object _lock = new();

    public const string ContainerRegistryKey = "FrontEndDriven.State.ContainerRegistry";
    public const string ContainerCommandExecutorKey = "FrontEndDriven.State.ContainerCommandExecutor";

    public static StateRegistration RegisterAll(
        IStorageRegistry registry,
        IStorageCell cell,
        EcsGate gate,
        ControlPool controlPool,
        TConfig.Abstractions.IUIDispatcher uiDispatcher,
        Func<string, Task<UIConfiguration?>> configLoader,
        Func<string, System.Windows.Forms.Control?>? rootHostResolver = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(cell);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(controlPool);
        ArgumentNullException.ThrowIfNull(uiDispatcher);
        ArgumentNullException.ThrowIfNull(configLoader);

        if (_registered)
            throw AlreadyRegistered();

        lock (_lock)
        {
            if (_registered)
                throw AlreadyRegistered();

            // 容器状态收敛（2026-08-05）：ContainerStateStore / HostBindingStore 类已删除——
            // 容器状态经 StateCenter（ScopeLifecycle/StateKey.Container）承载；scope↔hostKey 绑定
            // 由 ContainerRegistry 内部直接落 IStorageCell 双向映射（键空间兼容旧持久化数据）。

            // 容器聚拢点：唯一事实源（S2 三源合一）。scope↔hostKey 绑定内联（原 HostBindingStore 内部化）。
            // S4：ToHandle 经 externalHostResolver（root 直绑）→ ControlPool → visibleTreeResolver（可见树兜底）三段寻址，
            // 消除「宿主名映射在 ControlPool 被覆盖 → 未找到宿主」的假 FAIL，与 validate（可见树口径）不再分裂。
            var ordinaryControlFinder =
                AppServiceProvider.Resolve<FrameworkAbstractions.WinFormsAbstractions.IControlFinder>();
            Func<string, System.Windows.Forms.Control?> visibleTreeResolver = hostKey =>
                ordinaryControlFinder?.FindByName<System.Windows.Forms.Control>(hostKey);
            var containerRegistry = new ContainerRegistry(cell, controlPool, rootHostResolver, visibleTreeResolver);
            registry.Register(ContainerRegistryKey, containerRegistry);
            AppServiceProvider.Register(containerRegistry);

            // 宿主聚拢服务（HostMountService）：解析/挂载/计数/状态唯一语义据点。
            // EcsGate 的 S3 物理挂载与渲染管线计数全部收敛到此，消除「解析↔挂载↔断言」宿主实例分裂。
            var hostMount = new Container.HostMountService(containerRegistry, controlPool);
            AppServiceProvider.Register(hostMount);

            // 端口化（S3）：容器访问端口 + 唯一断言权威，供 BackEndDriven 验证/断言链复用。
            // 收敛：端口委托 HostMountService，宿主解析唯一经 Mount 服务（与物理挂载同源）。
            var accessPort = new ContainerAccessPortAdapter(hostMount);
            AppServiceProvider.Register<IContainerAccessPort>(accessPort);
            var assertionService = new ContainerAssertionService(
                accessPort,
                name => ordinaryControlFinder?.FindByName<System.Windows.Forms.Control>(name));
            AppServiceProvider.Register(assertionService);

            // 外观判据读面（依赖倒置）：命令层（BackEndDriven）不得引用 FrontEndDriven，
            // 故 skin-binding / skin-pixels 断言经本接口读取绑定快照与像素探针（实现唯一）。
            AppServiceProvider.Register<FrameworkAbstractions.Skinning.ISkinInspector>(
                new FrontEndDriven.WinForms.Paint.Carrier.Diagnostics.SkinInspector(ordinaryControlFinder));

            // 指针注入面（依赖倒置）：命令层（BackEndDriven）不得引用 FrontEndDriven，故 pointer-move
            // 经接口注入真实输入源；实现唯一 = WinFormsPointerSource（与 IMessageFilter 同一条 ApplyPointer 后续路径）。
            AppServiceProvider.Register<FrameworkAbstractions.Input.ISurfacePointerInjector>(
                FrontEndDriven.WinForms.Paint.Ports.WinFormsPointerSource.Instance);

            // 调用面命名空间探针：让「加载期脚本校验」与「运行期寻址」共用同一判据载体
            // （控件 / 容器宿主 / 作用域），消除「静态校验绿、运行期 HostNotResolved」的错位。
            InvocationNameSpaceProbes.Register(hostMount, ordinaryControlFinder);

            var platform = AppServiceProvider.Resolve<EventPlatform>()
                ?? throw new InvalidOperationException("EventPlatform 未注册到 AppServiceProvider");

            // 2026-08-05 StateCenter 收敛：先创建 StateCenter（幂等单例，消除每窗体重复注册 U15）——
            // projector 构造需要 IStateCenter（订阅驱动）。
            var stateCenter = StateCenterFactory.GetOrCreate(
                cell, gate, uiDispatcher, configLoader, hostMount, platform);

            var executor = new ContainerCommandExecutor();
            registry.Register(ContainerCommandExecutorKey, executor);
            AppServiceProvider.Register(executor);

            // Phase B·P1 根因：注册唯一「加载即渲染」服务（load/load-config-show 委托），脚本 load 渲染进主内容区 scope。
            // F3：渲染目标按配置角色路由（Content 进主内容区；Shell 幂等跳过/拒绝），消灭硬编码 Content。
            var renderRouter = new FrontEndDriven.LoadRender.RenderTargetRouter(hostMount);
            AppServiceProvider.Register<FrontEndDriven.LoadRender.IRenderTargetRouter>(renderRouter);
            var configLoadRender = new FrontEndDriven.LoadRender.ConfigLoadRenderService(
                configLoader, executor, hostMount, renderRouter);
            AppServiceProvider.Register<FrameworkAbstractions.WinFormsAbstractions.IConfigLoadRenderService>(configLoadRender);

            AppServiceProvider.Register(stateCenter);
            AppServiceProvider.Register<Share.StateManagement.IStateCenter>(stateCenter);

            _registered = true;

            return new StateRegistration(containerRegistry, executor);
        }
    }

    /// <summary>
    /// A7：RegisterAll 是进程级单次装配，不是「带参幂等」。旧实现二次调用直接返回首次注册结果，
    /// 传入的 gate/controlPool/registry 被静默丢弃（且不同 registry 会在 Resolve 处 NRE）——
    /// 多窗口/多 composition 场景会静默串台。显式失败，让调用方复用首次返回的 StateRegistration。
    /// </summary>
    private static InvalidOperationException AlreadyRegistered()
        => new(
            "StateServiceCollection.RegisterAll 为进程级单次装配：全局 ECS 状态服务只允许一套 gate/controlPool/registry。" +
            "二次调用会被拒绝（返回首次结果会静默丢弃本次实参并造成跨 composition 串台）。" +
            "请复用首次调用返回的 StateRegistration（参见 MainFormGateFactory 的进程级 gate 缓存）。");
}

public sealed record StateRegistration(
    ContainerRegistry ContainerRegistry,
    ContainerCommandExecutor ContainerCommandExecutor);
