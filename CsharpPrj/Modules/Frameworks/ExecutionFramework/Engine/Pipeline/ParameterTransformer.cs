using System.Reflection;
using Modules.Transformers;
using TConfig;

namespace ExecutionFramework.Engine;


public class ParameterTransformer : ITransformer<object?, object[]>
{
    private readonly int _count;
    private readonly string[] _paramNames;
    private readonly Func<int, object> _getDefault;
    private readonly Func<int, object?, object> _convert;
    private readonly bool[] _omittable;
    private readonly string _name;

    private ParameterTransformer(string name, int count,
        string[] paramNames,
        Func<int, object> getDefault,
        Func<int, object?, object> convert,
        bool[] omittable)
    {
        _name = name;
        _count = count;
        _paramNames = paramNames;
        _getDefault = getDefault;
        _convert = convert;
        _omittable = omittable;
    }

    public string Name => _name;

    public static ParameterTransformer ForMethod(MethodInfo method, ITypeConverter? typeConverter = null)
    {
        var methodParams = method.GetParameters();
        var names = methodParams.Select((p, idx) => p.Name ?? $"param{idx}").ToArray();
        return new ParameterTransformer(
            $"ArgsBuilder({method.Name})", methodParams.Length, names,
            i => ParameterHelper.GetParamDefault(methodParams[i]),
            (i, v) => ParameterHelper.ConvertParameter(methodParams[i], v, typeConverter),
            // 可选性判据单源（含可空引用类型）：与契约投影 ParameterDescriptor 同源，禁各判一套。
            methodParams.Select(ParameterOptionality.IsOmittable).ToArray());
    }

    public static ParameterTransformer ForConfig(ITrConfig config, ITypeConverter? typeConverter = null)
    {
        var methodParams = config.Parameters;
        var names = methodParams.Select((p, idx) => p.Name ?? $"param{idx}").ToArray();
        return new ParameterTransformer(
            $"ArgsBuilder({config.Name})", methodParams.Count, names,
            i => ParameterHelper.GetParamDefault(methodParams[i]),
            (i, v) => ParameterHelper.ConvertParameter(methodParams[i], v, typeConverter),
            methodParams.Select(p => p.IsOptional).ToArray());
    }

    public object[] Transform(object? parameters)
    {
        if (_count == 0)
            return Array.Empty<object>();

        var args = new object[_count];

        switch (parameters)
        {
            case null:
                FillNull(args);
                break;

            case object[] arr:
                FillFromIndexed(arr, args);
                break;

            case List<object> list:
                FillFromIndexed(list, args);
                break;

            case Dictionary<string, object> dict:
                FillFromDict(dict, args);
                break;

            default:
                FillDefault(parameters, args);
                break;
        }

        return args;
    }


    private void FillNull(object[] args)
    {
        for (int i = 0; i < _count; i++)
            args[i] = _getDefault(i);
    }

    private void FillFromIndexed(System.Collections.IList source, object[] args)
    {
        for (int i = 0; i < _count; i++)
        {
            var rawValue = i < source.Count && source[i] != null ? source[i] : _getDefault(i);
            args[i] = _convert(i, rawValue);
        }
    }

    private void FillFromDict(Dictionary<string, object> dict, object[] args)
    {
        for (int i = 0; i < _count; i++)
        {
            if (dict.TryGetValue(_paramNames[i], out var value) && value != null)
            {
                args[i] = _convert(i, value);
            }
            else if (_omittable[i])
            {
                // 键缺失/为 null 且形参可缺省（默认值或可空）→ 回填默认值（可空引用 ⇒ null）；
                // 仅当形参不可缺省时才抛异常，避免误伤可选参数调用方（如工作流缺 threadId → null 列全部）。
                args[i] = _getDefault(i);
            }
            else
            {
                throw new KeyNotFoundException(
                    $"参数 '{_paramNames[i]}' 在 Dictionary 中未找到。可用键: {string.Join(", ", dict.Keys)}");
            }
        }
    }

    private void FillDefault(object? parameters, object[] args)
    {
        if (_count >= 1)
            args[0] = _convert(0, parameters);
        for (int i = 1; i < _count; i++)
            args[i] = _getDefault(i);
    }
}
