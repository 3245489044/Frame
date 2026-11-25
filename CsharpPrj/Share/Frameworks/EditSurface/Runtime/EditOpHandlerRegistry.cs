using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Share.EditSurface;

/// <summary>编辑操作结果：失败必须给原因（禁部分成功报成功）。</summary>
public sealed record EditOpResult(bool Ok, string? Reason)
{
    /// <summary>成功。</summary>
    public static EditOpResult Success { get; } = new(true, null);

    /// <summary>失败（原因必填）。</summary>
    public static EditOpResult Failure(string reason) => new(false, reason);
}

/// <summary>
/// 编辑操作处理者（域适配唯一入口）：Frame 不认识域字符串，域分派只在此层实现。
/// </summary>
public interface IEditOpHandler
{
    /// <summary>是否处理该操作（局部判定，禁读外部状态）。</summary>
    bool CanHandle(EditOp op);

    /// <summary>执行（失败必须返回原因）。</summary>
    Task<EditOpResult> ApplyAsync(EditOp op, CancellationToken ct = default);
}

/// <summary>
/// Handler 注册表（按 op 类型 / 域解析）：同一 op 命中多个 handler ⇒ 抛（判据二源）。
/// </summary>
public sealed class EditOpHandlerRegistry
{
    private readonly List<IEditOpHandler> _handlers = new();

    /// <summary>已注册 handler（注册序）。</summary>
    public IReadOnlyList<IEditOpHandler> Handlers => _handlers;

    /// <summary>注册 handler（null ⇒ 抛）。</summary>
    public void Register(IEditOpHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _handlers.Add(handler);
    }

    /// <summary>解析 handler（0 个 ⇒ false；多个 ⇒ 抛）。</summary>
    public bool TryResolve(EditOp op, out IEditOpHandler handler)
    {
        ArgumentNullException.ThrowIfNull(op);

        IEditOpHandler? found = null;
        foreach (var candidate in _handlers)
        {
            if (!candidate.CanHandle(op)) continue;
            if (found is not null)
                throw new InvalidOperationException(EditSurfaceCodes.FacetAmbiguous + ":handler-duplicate:" + op.GetType().Name);

            found = candidate;
        }

        handler = found!;
        return found is not null;
    }
}
