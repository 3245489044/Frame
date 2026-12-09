using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace Usharp.Semantics;

/// <summary>
/// 编译宿主（**唯一编译入口**）：闭包 + 包集 → 不可变编译快照。
/// <para>
/// 缓存键 = 闭包指纹 ∧ 包集稳定身份；同一进程内同闭包、同包配置可复用编译结果。
/// 未实现 <see cref="IUsharpPackCacheIdentity"/> 的包使用实例弱身份，绝不仅按类型/Id 共享。
/// 缓存容量上限为 <see cref="Capacity"/>，按 FIFO 简单清理。
/// </para>
/// <para>线程安全：字典操作在锁内完成；Lazy 编译在锁外执行，保持单次求值且不阻塞其他键。</para>
/// </summary>
public sealed class UsharpCompilationHost
{
    /// <summary>进程级默认宿主（组合根/声明消费方共用）。</summary>
    public static UsharpCompilationHost Shared { get; } = new();

    /// <summary>编译快照缓存软/硬上限：超过后按加入顺序淘汰。</summary>
    public const int Capacity = 256;

    private readonly object _gate = new();
    private readonly Dictionary<string, Lazy<UsharpCompilation>> _cache = new(StringComparer.Ordinal);
    private readonly Queue<string> _insertionOrder = new();
    private int _misses;
    private int _hits;

    /// <summary>真实编译次数（缓存未命中数）。</summary>
    public int CompileMisses => Volatile.Read(ref _misses);

    /// <summary>缓存命中次数。</summary>
    public int CacheHits => Volatile.Read(ref _hits);

    /// <summary>取编译快照（未命中才编译）。</summary>
    /// <param name="closure">声明闭包。</param>
    /// <param name="packs">领域包集（null/空 ⇒ 默认包，零回归）。</param>
    /// <param name="implFactsPath">
    /// 实现面事实文件（<c>functions.facts.json</c>；null ⇒ 交叉判据跳过）。
    /// <b>内容指纹进缓存键</b>：事实文件变更必须让缓存失效，否则「改了事实仍报旧结论」= 假绿。
    /// </param>
    public UsharpCompilation Resolve(
        DeclarationClosure closure, IReadOnlyList<IUsharpDomainPack>? packs = null, string? implFactsPath = null)
    {
        ArgumentNullException.ThrowIfNull(closure);

        // Lazy 可能延迟到锁外/后续访问才执行；快照包序列，避免调用方复用并修改同一列表导致键与实际规则不一致。
        var packSnapshot = packs is { Count: > 0 } ? packs.ToArray() : null;
        var loadDiagnostics = closure.Spec.LoadDiagnostics ?? Array.Empty<UsharpDiagnostic>();
        var key = closure.Fingerprint + "|root:" + (closure.Root ?? string.Empty)
                  + "|layout:" + LayoutDiagnosticsKey(loadDiagnostics) + "|" + PackKey(packSnapshot)
                  + "|impl:" + ImplFactsKey(implFactsPath);
        Lazy<UsharpCompilation> lazy;
        bool hit;
        lock (_gate)
        {
            hit = _cache.TryGetValue(key, out var existing);
            if (hit && existing is not null)
            {
                lazy = existing;
            }
            else
            {
                Interlocked.Increment(ref _misses);
                lazy = new Lazy<UsharpCompilation>(
                    () => UsharpCompilation.CompileSourcesRaw(closure.Sources, packSnapshot, loadDiagnostics, implFactsPath),
                    LazyThreadSafetyMode.ExecutionAndPublication);
                _cache[key] = lazy;
                _insertionOrder.Enqueue(key);

                while (_cache.Count > Capacity && _insertionOrder.Count > 0)
                {
                    var expired = _insertionOrder.Dequeue();
                    _cache.Remove(expired);
                }
            }
        }

        if (hit && lazy.IsValueCreated) Interlocked.Increment(ref _hits);
        return lazy.Value;
    }

    /// <summary>清空缓存（测试 / 长驻进程显式失效）。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _cache.Clear();
            _insertionOrder.Clear();
        }

        Volatile.Write(ref _misses, 0);
        Volatile.Write(ref _hits, 0);
    }

    /// <summary>
    /// 实现面事实文件的缓存键成分：不存在 ⇒ <c>none</c>（无事实）；存在 ⇒ 路径 + 内容指纹。
    /// 建立在键里而非在编译体里静默读盘 —— 事实变更必须导致重新编译，缓存不得掩盖事实更新。
    /// </summary>
    private static string ImplFactsKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path)) return "none";

        try
        {
            return path + "#" + StaticImplFacts.Load(path, out _).Fingerprint;
        }
        catch (System.Exception)
        {
            // 读盘失败不吞：键退化为「路径 + 不可读」标记，编译体随后会把同一个错误报成药到病除前的 error。
            return path + "#unreadable";
        }
    }

    private static string LayoutDiagnosticsKey(IReadOnlyList<UsharpDiagnostic> diagnostics)
    {
        if (diagnostics.Count == 0) return "ok";
        var builder = new StringBuilder();
        foreach (var diagnostic in diagnostics)
        {
            AppendKeyPart(builder, diagnostic.Code);
            AppendKeyPart(builder, diagnostic.Message);
            AppendKeyPart(builder, diagnostic.SourceFile);
            builder.Append(diagnostic.LineNumber).Append(';');
        }
        return builder.ToString();
    }

    private static string PackKey(IReadOnlyList<IUsharpDomainPack>? packs)
    {
        if (packs is not { Count: > 0 }) return "default";

        var builder = new StringBuilder();
        foreach (var pack in packs)
        {
            if (pack is null)
            {
                builder.Append("null|");
                continue;
            }

            // 类型 + 长度前缀避免配置字符串中的分隔符造成键歧义。
            builder.Append(pack.GetType().FullName).Append(':');
            AppendKeyPart(builder, PackIdentity.ForCache(pack));
            builder.Append(';');
        }
        return builder.ToString();
    }

    private static void AppendKeyPart(StringBuilder builder, string? key)
    {
        var value = key ?? string.Empty;
        builder.Append(value.Length).Append(':').Append(value);
    }

}
