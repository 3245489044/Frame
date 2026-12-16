using System;
using System.Collections.Generic;

namespace Modules.Frameworks.ToolCommand;

/// <summary>
/// 命令处理器注册表：命令名唯一注册（大小写不敏感），空命令/重复注册在构造期即失败。
/// 只承担登记与查找，不解释结果类型（结果/退出码由宿主定义）。
/// </summary>
public sealed class CommandRegistry<THandler> where THandler : class
{
    private readonly Dictionary<string, THandler> _handlers;

    public CommandRegistry(IEnumerable<THandler> handlers, Func<THandler, string> commandSelector)
    {
        _handlers = new Dictionary<string, THandler>(StringComparer.OrdinalIgnoreCase);
        foreach (var handler in handlers)
        {
            var command = commandSelector(handler);
            if (string.IsNullOrWhiteSpace(command))
                throw new InvalidOperationException("命令处理器 Command 不能为空。");
            if (!_handlers.TryAdd(command, handler))
                throw new InvalidOperationException($"命令处理器重复注册：{command}");
        }
    }

    public IReadOnlyCollection<THandler> Handlers => _handlers.Values;

    public IReadOnlyCollection<string> Commands => _handlers.Keys;

    public bool TryGet(string? command, out THandler? handler)
    {
        handler = null;
        if (string.IsNullOrWhiteSpace(command))
            return false;
        if (_handlers.TryGetValue(command.Trim(), out var found))
        {
            handler = found;
            return true;
        }
        return false;
    }
}
