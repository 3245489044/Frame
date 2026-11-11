
using ParameterBinding = TConfig.ParameterBinding;
using WorkFlowMethod.Parameters.Abstractions;
using ITypeConversionService = ParameterResolver.Abstractions.ITypeConversionService;

namespace WorkFlowMethod.Parameters;

/// <summary>
/// 参数类型转换的唯一实现。
/// 失败语义统一为「显式失败」：<see cref="TryConvertTo(object, Type, out object?, out string?)"/> 返回 false + 错误信息，
/// <see cref="ConvertTo(object, Type)"/> / <see cref="Convert"/> 在失败时抛 <see cref="InvalidCastException"/>，
/// 不再静默返回原值（原值会让下游 <c>value is T</c> 判空，把类型错误藏在运行期）。
/// </summary>
public class ParameterTypeConverter : IParameterTypeConverter
{
    private readonly ITypeConversionService? _typeConversionService;

    public static readonly ParameterTypeConverter Default = new();

    public ParameterTypeConverter(ITypeConversionService? typeConversionService = null)
    {
        _typeConversionService = typeConversionService;
    }

    public object Convert(ParameterBinding binding, object? resolvedValue)
    {
        if (binding == null || resolvedValue == null)
            return resolvedValue!;

        var typeName = binding.Type;
        if (string.IsNullOrEmpty(typeName))
            return resolvedValue;

        return ConvertTo(resolvedValue, typeName);
    }

    public object ConvertTo(object value, string targetTypeName)
    {
        if (value == null || string.IsNullOrEmpty(targetTypeName))
            return value!;

        var targetType = ParameterResolver.Converter.TypeResolver.Resolve(targetTypeName)
            ?? throw new InvalidCastException(
                $"无法解析目标类型 '{targetTypeName}'（参数值 '{value}'，源类型 {value.GetType().FullName}）");

        return ConvertTo(value, targetType);
    }

    public object ConvertTo(object value, Type targetType)
    {
        if (value == null)
            return null!;

        if (TryConvertTo(value, targetType, out var converted, out var error) && converted != null)
            return converted;

        throw new InvalidCastException(
            $"无法将参数值 '{value}'（{value.GetType().FullName}）转换为 {targetType.FullName}：{error}");
    }

    /// <summary>唯一的类型转换内核入口；失败不抛，交由调用方决定。</summary>
    public bool TryConvertTo(object? value, Type targetType, out object? converted, out string? error)
    {
        converted = null;
        error = null;

        if (value == null)
        {
            converted = null;
            return !targetType.IsValueType || Nullable.GetUnderlyingType(targetType) != null;
        }

        if (_typeConversionService != null)
        {
            var result = _typeConversionService.Convert(value, targetType);
            converted = result.Value;
            error = result.IsSuccess ? null : result.Error;
            return result.IsSuccess;
        }

        var (kernelValue, kernelError) = ParameterResolver.Converter.TypeConverter.Convert(value, targetType);
        converted = kernelValue;
        error = kernelError;
        return kernelError == null;
    }

    public bool TryConvertTo(object? value, string targetTypeName, out object? converted, out string? error)
    {
        var targetType = ParameterResolver.Converter.TypeResolver.Resolve(targetTypeName);
        if (targetType == null)
        {
            converted = null;
            error = $"无法解析目标类型 '{targetTypeName}'";
            return false;
        }

        return TryConvertTo(value, targetType, out converted, out error);
    }

    public string GetFallbackValue(ParameterBinding binding, object? resolvedValue)
    {
        return resolvedValue?.ToString() ?? binding?.Source ?? string.Empty;
    }
}
