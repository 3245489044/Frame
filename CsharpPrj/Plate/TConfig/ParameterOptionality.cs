#nullable enable

using System;
using System.Reflection;

namespace TConfig;

/// <summary>
/// 参数可选性判据（单源）：形参可缺省 ⇔ 有 CLR 默认值 ∨ 可空（含可空引用类型）∨ Nullable&lt;T&gt;。
/// <para>可空引用类型必须算可缺省：调用方未给该键的语义是「无过滤/无覆盖」，不是「参数缺失」。
/// 旧判据只看 <see cref="ParameterInfo.HasDefaultValue"/>，把 <c>string? filter</c> 误判为必填并按缺键抛异常。</para>
/// </summary>
public static class ParameterOptionality
{
    /// <summary>缺键时能否取到合法值（声明默认值或 null）；载体 = 反射元数据，不读调用方叙述。</summary>
    public static bool IsOmittable(ParameterInfo parameter)
    {
        if (parameter is null)
        {
            return false;
        }

        if (parameter.HasDefaultValue || parameter.IsOptional)
        {
            return true;
        }

        var type = parameter.ParameterType;
        if (type.IsValueType)
        {
            return Nullable.GetUnderlyingType(type) is not null;
        }

        try
        {
            // NullabilityInfoContext 非线程安全：按调用新建（本判据只在注册/参数契约构造期执行）。
            return new NullabilityInfoContext().Create(parameter).ReadState == NullabilityState.Nullable;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            // 元数据不可读（动态方法/泛型未闭合）⇒ 保守判必填：宁可报缺参，也不静默放行 null。
            return false;
        }
    }
}
