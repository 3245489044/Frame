using CommandFramework.Abstractions;
using CommandFramework.Execution;
using CommandFramework.Models;
using CommandFramework.Parsing;
using Modules.Foundations.CommandKernel;

namespace CommandFramework.Registration;

// 注：本类亦为内核薄适配——工厂（name → ICommand 实例）的注册与按名解析统一经
// Modules.Foundations.CommandKernel.CommandRegistryKernel；CommandFramework 不再保留任何并行的注册/解析实现。
public class CommandRegistry
{
    private readonly IEqualityComparer<string> _comparer;
    private CommandRegistryKernel<string, Func<IServiceProvider?, ICommand>> _kernel;

    public CommandRegistry()
        : this(StringComparer.OrdinalIgnoreCase) { }

    public CommandRegistry(IEqualityComparer<string>? comparer)
    {
        _comparer = comparer ?? StringComparer.OrdinalIgnoreCase;
        _kernel = CreateKernel();
    }

    private CommandRegistryKernel<string, Func<IServiceProvider?, ICommand>> CreateKernel()
        => new(_comparer);

    public void Register<T>() where T : ICommand, new()
    {
        var name = typeof(T).FullName ?? typeof(T).Name;
        Register(name, _ => new T());
    }

    public void Register<T>(string name) where T : ICommand, new()
    {
        Register(name, _ => new T());
    }

    public void Register(ICommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command.Name))
            throw new ArgumentException("命令名称不能为空");
        Register(command.Name, _ => command);
    }

    public void Register(string name, Func<IServiceProvider?, ICommand> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _kernel.Register(new CommandRegistration<string, Func<IServiceProvider?, ICommand>>(name, factory));
    }

    public ICommand? Resolve(string name, IServiceProvider? serviceProvider = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        try
        {
            return _kernel.TryResolve(name, out var factory) ? factory(serviceProvider) : null;
        }
        catch (Exception ex)
        {
            CommandFramework.Diagnostics.CommandFrameworkDiagnosticContext.Record("command.resolve.failed", new { commandName = name, error = ex.Message });
            return null;
        }
    }

    public bool TryResolve(string name, out ICommand? command, IServiceProvider? serviceProvider = null)
    {
        command = null;
        if (!_kernel.TryResolve(name, out var factory))
            return false;
        try
        {
            command = factory(serviceProvider);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool IsRegistered(string name)
    {
        return !string.IsNullOrWhiteSpace(name) && _kernel.TryResolve(name, out _);
    }

    public bool Contains(string name) => IsRegistered(name);

    public string[] GetRegisteredCommands() => _kernel.Keys.ToArray();

    public IEnumerable<string> GetKeys() => _kernel.Keys;

    public int Count => _kernel.Diagnostics.RegisteredCount;

    public void Clear() => _kernel = CreateKernel();

    public void RegisterRange(IEnumerable<KeyValuePair<string, Func<IServiceProvider?, ICommand>>> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        foreach (var kvp in commands)
            Register(kvp.Key, kvp.Value);
    }
}

/// <summary>
/// 宿主命令注册表——机制委托 L1 内核 <see cref="CommandRegistryKernel{TKey,THandler}"/>。
/// <para>注册期同键重复 = 编程错误（FailFast 抛）；对外成员签名保持不变。</para>
/// </summary>
public class EngineCommandRegistry
{
    private readonly IEqualityComparer<string> _comparer;
    private CommandRegistryKernel<string, CommandEngine.CommandRegistration> _kernel;

    public EngineCommandRegistry(IEqualityComparer<string>? comparer = null)
    {
        _comparer = comparer ?? StringComparer.OrdinalIgnoreCase;
        _kernel = CreateKernel();
    }

    private CommandRegistryKernel<string, CommandEngine.CommandRegistration> CreateKernel()
        => new(_comparer);

    public void RegisterCommand(string name,
        Func<CommandExecutionContext, CancellationToken, Task> execute,
        Func<CommandExecutionContext, CancellationToken, Task>? undo = null,
        string? description = null)
    {
        ArgumentNullException.ThrowIfNull(execute);

        _kernel.Register(new CommandRegistration<string, CommandEngine.CommandRegistration>(
            name,
            new CommandEngine.CommandRegistration
            {
                Name = name,
                Description = description,
                Execute = execute,
                Undo = undo
            }));
    }

    public void RegisterCommand(ICommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        _kernel.Register(new CommandRegistration<string, CommandEngine.CommandRegistration>(
            command.Name,
            new CommandEngine.CommandRegistration
            {
                Name = command.Name,
                Description = command.Description,
                Execute = async (ctx, ct) => await command.ExecuteAsync(ct),
                Undo = command.CanUndo ? async (ctx, ct) => await command.UndoAsync(ct) : null
            }));
    }

    public bool TryGetCommand(string name, out CommandEngine.CommandRegistration? registration)
    {
        if (_kernel.TryResolve(name, out var found))
        {
            registration = found;
            return true;
        }

        registration = null;
        return false;
    }

    public bool IsCommandRegistered(string name)
    {
        return !string.IsNullOrWhiteSpace(name) && _kernel.TryResolve(name, out _);
    }

    public string[] GetRegisteredCommandNames() => _kernel.Keys.ToArray();

    public void RegisterRange(
        IEnumerable<KeyValuePair<string, CommandEngine.CommandRegistration>> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        foreach (var kvp in commands)
        {
            _kernel.Register(new CommandRegistration<string, CommandEngine.CommandRegistration>(
                kvp.Key, kvp.Value));
        }
    }

    // —— 兼容既有基类成员（CommandEngine 使用 TryGet / GetKeys / Clear）——

    public bool TryGet(string name, out CommandEngine.CommandRegistration? registration)
        => TryGetCommand(name, out registration);

    public IEnumerable<string> GetKeys() => _kernel.Keys;

    public int Count => _kernel.Diagnostics.RegisteredCount;

    public void Clear() => _kernel = CreateKernel();
}

/// <summary>
/// 处理器注册表——机制委托 L1 内核 <see cref="CommandRegistryKernel{TKey,THandler}"/>。
/// <para>注册期同键重复 = 编程错误（FailFast 抛）；对外成员签名保持不变。</para>
/// </summary>
public class HandlerRegistry
{
    private readonly CommandRegistryKernel<string, Func<ParsedCommand, Task<CommandExecutionResult<object?>>>> _kernel;

    public HandlerRegistry(IEqualityComparer<string>? comparer = null)
    {
        _kernel = new CommandRegistryKernel<string, Func<ParsedCommand, Task<CommandExecutionResult<object?>>>>(
            comparer ?? StringComparer.OrdinalIgnoreCase);
    }

    public void Register(string actionName, Func<ParsedCommand, Task<CommandExecutionResult<object?>>> handler)
        => _kernel.Register(
            new CommandRegistration<string, Func<ParsedCommand, Task<CommandExecutionResult<object?>>>>(
                actionName, handler));

    public bool TryGet(string actionName, out Func<ParsedCommand, Task<CommandExecutionResult<object?>>> handler)
    {
        if (_kernel.TryResolve(actionName, out var found))
        {
            handler = found;
            return true;
        }

        handler = null!;
        return false;
    }

    public bool Contains(string actionName)
    {
        return !string.IsNullOrEmpty(actionName) && _kernel.TryResolve(actionName, out _);
    }

    public string[] GetRegisteredNames()
    {
        return _kernel.Keys.ToArray();
    }

    public IEnumerable<string> GetKeys() => _kernel.Keys;

    public int Count => _kernel.Diagnostics.RegisteredCount;

    public void RegisterRange(
        IEnumerable<KeyValuePair<string, Func<ParsedCommand, Task<CommandExecutionResult<object?>>>>> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        foreach (var kvp in items)
            Register(kvp.Key, kvp.Value);
    }
}
