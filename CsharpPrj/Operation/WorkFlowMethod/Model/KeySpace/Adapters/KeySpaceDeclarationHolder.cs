using System;
using System.Threading;
using Modules.KeySpace.Abstractions;
using Modules.KeySpace.Rules;

namespace WorkFlowMethod.KeySpace.Adapters;

/// <summary>
/// 键空间声明的模块内单一持有者（仓内唯一写入口：<c>NodePortContractRegistry.Configure</c>）。
/// <para>
/// 存在理由：<see cref="NodePortContractRegistry"/> 位于 Core 且依赖节点模型与结果键归一化，
/// 让 Model 直接引用它会形成 Model → Core 回边。这里把「声明」这一唯一所需数据下沉到 Model，
/// Model 只依赖框架契约 <see cref="IKeySpaceDeclaration"/>，从此不再反向引用 Core。
/// </para>
/// </summary>
public static class KeySpaceDeclarationHolder
{
    // 可变状态下沉到实例持有者：静态侧只保留只读入口，避免「静态可变字段」这一族（CM-GLOBAL-STATE）。
    private static readonly State Holder = new();

    /// <summary>当前组合根注入的声明（未注入时为带诊断的空声明）。</summary>
    public static IKeySpaceDeclaration Current => Volatile.Read(ref Holder.Current);

    /// <summary>仅由 <c>NodePortContractRegistry.Configure</c> 调用，保证与注册表实例同步。</summary>
    public static void Set(IKeySpaceDeclaration declaration)
        => Holder.Set(declaration);

    private sealed class State
    {
        internal IKeySpaceDeclaration Current = KeySpaceDeclaration.Empty("workflow");

        internal void Set(IKeySpaceDeclaration declaration)
            => Volatile.Write(ref Current, declaration ?? throw new ArgumentNullException(nameof(declaration)));
    }
}
