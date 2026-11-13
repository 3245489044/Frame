using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Plate.JsonMethod.Declaration
{
    /// <summary>
    /// 一次声明装载的结局：值 + 实际来源路径 + 探测过的全部候选路径（失败归因的唯一凭据）。
    /// </summary>
    public sealed class DeclarationLoad<T> where T : class
    {
        internal DeclarationLoad(T value, string path, IReadOnlyList<string> searchedCandidates)
        {
            Value = value;
            Path = path;
            SearchedCandidates = searchedCandidates;
        }

        /// <summary>装载成功的值。</summary>
        public T Value { get; }

        /// <summary>实际命中的绝对路径。</summary>
        public string Path { get; }

        /// <summary>按优先级探测过的绝对路径（未命中的也在此列出）。</summary>
        public IReadOnlyList<string> SearchedCandidates { get; }
    }

    /// <summary>
    /// 声明定位失败（唯一异常类型）：候选清单是失败归因的唯一凭据。
    /// <para>继承 <see cref="FileNotFoundException"/> 只为保持既有 catch 语义（缺文件）；文案由
    /// <see cref="Create"/> 单点生成，调用方不得自拼「候选：…」。</para>
    /// <para><b>边界（不得合并）</b>：本类型只表示「按给定候选找不到声明」——这是可回退的事实；
    /// 候选命中但内容非法（JSON 坏、字段缺失、引用越域）仍抛 <see cref="InvalidOperationException"/>，
    /// 那是「找到了但坏了」，调用方必须拒绝启动。两类事实处置相反，合成一个异常会把
    /// 「回退默认配置」和「拒绝启动」混成同一条 catch 分支，故禁止后人以「异常类型唯一」为名合并。</para>
    /// </summary>
    public sealed class DeclarationNotFoundException : FileNotFoundException
    {
        private DeclarationNotFoundException(
            string logicalKey, string message, IReadOnlyList<string> candidates, string? path)
            : base(message, path)
        {
            LogicalKey = logicalKey;
            Candidates = candidates;
        }

        /// <summary>逻辑声明键（如生成物文件名）。</summary>
        public string LogicalKey { get; }

        /// <summary>按优先级探测过的绝对路径（全未命中时为全部候选）。</summary>
        public IReadOnlyList<string> Candidates { get; }

        /// <summary>点名失败的唯一文案实现：可选前因 + 键 + 全部候选。</summary>
        public static DeclarationNotFoundException Create(
            string logicalKey, IReadOnlyList<string> candidates, string? detail = null)
        {
            var builder = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(detail))
                builder.Append(detail);
            builder.Append("未找到声明 '").Append(logicalKey).Append("'。");
            builder.Append(candidates.Count == 0
                ? "候选：<无候选：未给显式路径/搜索根>"
                : "候选：" + string.Join("；", candidates));

            return new DeclarationNotFoundException(
                logicalKey, builder.ToString(), candidates, candidates.Count > 0 ? candidates[0] : null);
        }
    }

    /// <summary>
    /// 载体中立的声明装载内核：把「按显式优先级依次探测搜索根 → 命中即装载」收敛为唯一实现。
    /// <para>搜索根与顺序 = 调用方的显式参数；本类型只负责候选拼接与存在性探测，
    /// 装载语义（解析/校验/失败文案）由调用方注入的 <c>load</c> 决定，其异常原样上抛。</para>
    /// <para><b>缓存键 = logicalKey + 候选序列</b>：不同 <c>searchRoots</c>（或不同顺序）各自解析、
    /// 各自记权威，先调用者不再永久决定后调用者的来源。</para>
    /// </summary>
    public sealed class DeclarationFileSource<T> where T : class
    {
        /// <summary>进程级单例：同一进程内所有声明消费方共用同一缓存。</summary>
        public static DeclarationFileSource<T> Shared { get; } = new DeclarationFileSource<T>();

        private readonly ConcurrentDictionary<string, DeclarationLoad<T>> _loads = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, object> _gates = new(StringComparer.Ordinal);

        /// <summary>已成功装载的「键 × 候选序列」槽数（诊断口径；同一槽恒为 1）。</summary>
        public int LoadedCount => _loads.Count;

        /// <summary>取指定解析面已缓存的实际来源路径；该面尚未装载返回 null。</summary>
        public string? LoadedPath(
            string logicalKey,
            string? explicitPath,
            IReadOnlyList<string> searchRoots,
            string relativePath)
        {
            var key = CacheKey(logicalKey, BuildCandidates(explicitPath, searchRoots, relativePath));
            return _loads.TryGetValue(key, out var load) ? load.Path : null;
        }

        /// <summary>
        /// 按显式顺序解析并装载：
        /// <list type="number">
        ///   <item><paramref name="explicitPath"/> 非空时作为唯一候选（不再探测搜索根）；</item>
        ///   <item>否则按 <paramref name="searchRoots"/> 给定顺序，逐根拼接 <paramref name="relativePath"/>。</item>
        /// </list>
        /// 未命中返回 null，并通过 <paramref name="searchedCandidates"/> 交出全部候选（供调用方 fail-fast 文案）；
        /// 命中但装载抛异常 ⇒ 原样上抛且不写缓存（下次调用可重新解析）。
        /// </summary>
        public DeclarationLoad<T>? TryLoad(
            string logicalKey,
            string? explicitPath,
            IReadOnlyList<string> searchRoots,
            string relativePath,
            Func<string, T> load,
            out IReadOnlyList<string> searchedCandidates)
        {
            Validate(logicalKey, searchRoots, relativePath, load);

            // 候选序列即解析面身份：先构造，再以「键 + 候选序列」分槽（不同 roots 互不覆盖）。
            var candidates = BuildCandidates(explicitPath, searchRoots, relativePath);
            searchedCandidates = candidates;

            var key = CacheKey(logicalKey, candidates);
            var gate = _gates.GetOrAdd(key, static _ => new object());
            lock (gate)
            {
                if (_loads.TryGetValue(key, out var cached))
                    return cached;

                var path = Locate(candidates);
                if (path is null)
                    return null;

                var resolved = new DeclarationLoad<T>(load(path), path, candidates);
                _loads[key] = resolved;
                return resolved;
            }
        }

        /// <summary>
        /// 定位并装载；候选全未命中 ⇒ 抛 <see cref="DeclarationNotFoundException"/>（含全部候选）。
        /// <para>这是「点名失败」的唯一实现：调用方不得再自拼候选文案。</para>
        /// </summary>
        public DeclarationLoad<T> Load(
            string logicalKey,
            string? explicitPath,
            IReadOnlyList<string> searchRoots,
            string relativePath,
            Func<string, T> load,
            string? detail = null)
        {
            var result = TryLoad(logicalKey, explicitPath, searchRoots, relativePath, load, out var candidates);
            return result ?? throw DeclarationNotFoundException.Create(logicalKey, candidates, detail);
        }

        /// <summary>
        /// 校验一个显式文件存在（同样走本类型的唯一存在性探测）；缺失 ⇒ 抛
        /// <see cref="DeclarationNotFoundException"/>。返回绝对路径。
        /// </summary>
        public string RequireExisting(string logicalKey, string explicitPath, string? detail = null)
        {
            if (string.IsNullOrWhiteSpace(explicitPath))
                throw new ArgumentException("声明显式路径不得为空。", nameof(explicitPath));

            var candidates = BuildCandidates(explicitPath, Array.Empty<string>(), string.Empty);
            return Locate(candidates)
                ?? throw DeclarationNotFoundException.Create(logicalKey, candidates, detail);
        }

        private static void Validate(
            string logicalKey, IReadOnlyList<string> searchRoots, string relativePath, Func<string, T> load)
        {
            if (string.IsNullOrWhiteSpace(logicalKey))
                throw new ArgumentException("逻辑声明键不得为空。", nameof(logicalKey));
            if (searchRoots is null)
                throw new ArgumentNullException(nameof(searchRoots));
            if (string.IsNullOrWhiteSpace(relativePath))
                throw new ArgumentException("声明相对路径不得为空。", nameof(relativePath));
            if (load is null)
                throw new ArgumentNullException(nameof(load));
        }

        /// <summary>缓存键 = 逻辑键 + 候选序列（保序；候选为空时只余逻辑键）。</summary>
        private static string CacheKey(string logicalKey, IReadOnlyList<string> candidates)
        {
            if (candidates.Count == 0)
                return logicalKey;

            var builder = new StringBuilder(logicalKey);
            foreach (var candidate in candidates)
                builder.Append('\n').Append(candidate);
            return builder.ToString();
        }

        /// <summary>候选构造的唯一实现：显式路径优先，否则搜索根 × 相对路径（去重、绝对化、保序）。</summary>
        private static IReadOnlyList<string> BuildCandidates(
            string? explicitPath,
            IReadOnlyList<string> searchRoots,
            string relativePath)
        {
            var candidates = new List<string>();

            if (!string.IsNullOrWhiteSpace(explicitPath))
            {
                AddCandidate(candidates, explicitPath);
                return candidates;
            }

            foreach (var root in searchRoots)
            {
                if (string.IsNullOrWhiteSpace(root))
                    continue;
                AddCandidate(candidates, Path.Combine(root, relativePath));
            }

            return candidates;
        }

        /// <summary>存在性探测的唯一实现：按给定顺序返回首个存在的绝对路径；全未命中返回 null。</summary>
        private static string? Locate(IReadOnlyList<string> candidates)
        {
            foreach (var candidate in candidates)
            {
                if (File.Exists(candidate))
                    return candidate;
            }
            return null;
        }

        private static void AddCandidate(List<string> candidates, string path)
        {
            string full;
            try
            {
                full = Path.GetFullPath(path);
            }
            catch (Exception)
            {
                // 非法路径不进入候选集；其不可达由「未命中 + 候选明细缺失」显式体现，不当作命中。
                return;
            }

            foreach (var existing in candidates)
            {
                if (string.Equals(existing, full, StringComparison.OrdinalIgnoreCase))
                    return;
            }
            candidates.Add(full);
        }
    }
}
