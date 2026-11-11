
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using Share.EventBindingOrchestrator.Diagnostics;

namespace FrontEndDriven.Diagnostics
{
    public sealed class FrontEndDrivenEventBindingLogger : IEventBindingLogger
    {
        // S15：属性反射按 Type 缓存，绑定热路径不再每次 GetProperties。
        private static readonly ConcurrentDictionary<Type, PropertyInfo[]> PropertyCache = new();

        private static Dictionary<string, object?> FlattenData(object? data)
        {
            if (data == null) return new Dictionary<string, object?>();

            // 已是扁平字典的直接复制，绕过反射。
            if (data is IReadOnlyDictionary<string, object?> flat)
                return new Dictionary<string, object?>(flat);

            var result = new Dictionary<string, object?>();
            foreach (var prop in PropertyCache.GetOrAdd(
                         data.GetType(),
                         static t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)))
            {
                try
                {
                    result[prop.Name] = prop.GetValue(data);
                }
                catch (Exception ex)
                {
                    // E8 修复：空 catch 显式化——属性读取失败仅记日志并跳过（不阻断其余属性扁平化）
                    FrontEndDrivenLog.Log("FrontEndDrivenEventBindingLogger_FlattenData_skip",
                        new { property = prop.Name, error = ex.Message });
                }
            }
            return result;
        }

        public void Log(BindingLogLevel level, string eventName, string message, object? data = null)
        {
            var combinedData = new Dictionary<string, object?>
            {
                ["level"] = level.ToString(),
                ["message"] = message
            };
            foreach (var kvp in FlattenData(data))
                combinedData[kvp.Key] = kvp.Value;

            // S15·单通道：结构化文件日志是唯一输出；诊断快照仅在 scope 内记录，不再重复写 stderr。
            FrontEndDrivenLog.Log(eventName, combinedData);

            EventBindingDiagnosticContext.Record(eventName, combinedData, alreadyLogged: true);
        }

        public void LogError(string eventName, string message, Exception exception)
        {
            var fullMessage = $"{message}\n异常: {exception.GetType().Name}: {exception.Message}";

            var errorData = new
            {
                level = "Error",
                message = fullMessage,
                exceptionType = exception.GetType().Name,
                exceptionMessage = exception.Message,
                stackTrace = exception.StackTrace
            };

            FrontEndDrivenLog.Log(eventName, errorData);

            EventBindingDiagnosticContext.Record(eventName, errorData, alreadyLogged: true);
        }

        public static readonly IEventBindingLogger Default = new FrontEndDrivenEventBindingLogger();

        private FrontEndDrivenEventBindingLogger() { }
    }
}