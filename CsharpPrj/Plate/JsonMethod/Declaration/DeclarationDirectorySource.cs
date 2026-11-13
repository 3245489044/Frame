using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace Plate.JsonMethod.Declaration
{
    /// <summary>
    /// 一份已读取的声明文件：原文 + 绝对路径 + 读取失败原因（失败不抛，交由消费者按域语义处置）。
    /// </summary>
    public sealed class DeclarationDocument
    {
        internal DeclarationDocument(string path, string text, string? readError)
        {
            Path = path;
            Text = text;
            ReadError = readError;
        }

        /// <summary>绝对路径（声明键的排障载体）。</summary>
        public string Path { get; }

        /// <summary>文件原文；读取失败时为空串。</summary>
        public string Text { get; }

        /// <summary>读取失败原因；读取成功为 null。</summary>
        public string? ReadError { get; }

        public bool Loaded => ReadError is null;
    }

    /// <summary>
    /// 一个目录一次装载的结局：文件集合（保序，顺序与 <see cref="System.IO.Directory.GetFiles(string,string,SearchOption)"/> 一致）。
    /// </summary>
    public sealed class DeclarationDirectory
    {
        internal DeclarationDirectory(string directory, IReadOnlyList<DeclarationDocument> files)
        {
            Directory = directory;
            Files = files;

            long totalBytes = 0;
            int readErrors = 0;
            foreach (var file in files)
            {
                totalBytes += Encoding.UTF8.GetByteCount(file.Text);
                if (!file.Loaded)
                    readErrors++;
            }

            TotalBytes = totalBytes;
            ReadErrorCount = readErrors;
        }

        /// <summary>被装载的绝对目录。</summary>
        public string Directory { get; }

        /// <summary>命中的声明文件（按枚举顺序，未排序）。</summary>
        public IReadOnlyList<DeclarationDocument> Files { get; }

        /// <summary>原文总字节数（UTF-8；与声明面磁盘字节同口径，可直接对账）。</summary>
        public long TotalBytes { get; }

        /// <summary>读取失败的文件数。</summary>
        public int ReadErrorCount { get; }
    }

    /// <summary>
    /// 目录级声明装载内核（唯一 IO 点 + 进程级缓存）：沿用 <see cref="DeclarationFileSource{T}.Shared"/> 手法，
    /// 把「枚举目录 → 逐文件读取原文」收成一份缓存，消费者各自只做反序列化/校验。
    /// <para><b>单位不同，不是第二套实现</b>：<see cref="DeclarationFileSource{T}"/> 解决「单个逻辑声明按候选优先级定位」，
    /// 本类型解决「一个声明目录的全量枚举」；两者共用同一缓存范式（Shared 单例 + 键槽 + 单次 IO）。
    /// 目录级事实只有本类型一个写者，故不存在第十三条「同一事实两个写者」。</para>
    /// <para><b>原文只有一份槽</b>：<c>_files</c>（键 = 绝对路径）是文件原文的唯一写入面；目录槽
    /// <c>_directories</c> 只引用同一批 <see cref="DeclarationDocument"/> 实例，不另存副本。
    /// 因此同一文件不会因「目录扫到」与「单文件读取」而各存一份原文。</para>
    /// <para><b>失败语义</b>：目录不存在 ⇒ 返回空目录（沿用既有「声明面缺失 = 空定义集」）；单文件读取失败 ⇒
    /// 记入 <see cref="DeclarationDocument.ReadError"/>，不中断整次装载（沿用既有逐文件容错）。</para>
    /// </summary>
    public sealed class DeclarationDirectorySource
    {
        /// <summary>进程级单例：同一进程内所有目录声明消费方共用同一缓存。</summary>
        public static DeclarationDirectorySource Shared { get; } = new();

        private readonly ConcurrentDictionary<string, DeclarationDirectory> _directories = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, DeclarationDocument> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, object> _gates = new(StringComparer.Ordinal);

        private int _scanCount;
        private int _cacheHitCount;

        /// <summary>实际发生过 IO 的装载次数（目录扫描或单文件读取；诊断口径）。</summary>
        public int ScanCount => Volatile.Read(ref _scanCount);

        /// <summary>复用已有缓存、未发生 IO 的装载次数（诊断口径）。</summary>
        public int CacheHitCount => Volatile.Read(ref _cacheHitCount);

        /// <summary>已缓存的目录槽数。</summary>
        public int LoadedDirectoryCount => _directories.Count;

        /// <summary>
        /// 按目录装载全部声明文件；同「目录 × 模式 × 递归」的第二次调用直接命中缓存。
        /// <paramref name="fromCache"/> 标记本次是否复用缓存（可观测事实：扫描次数与装载次数可分离）。
        /// </summary>
        public DeclarationDirectory LoadAll(
            string directory,
            out bool fromCache,
            string searchPattern = "*.json",
            bool recursive = true)
        {
            if (string.IsNullOrWhiteSpace(directory))
                throw new ArgumentException("声明目录不得为空。", nameof(directory));
            if (string.IsNullOrWhiteSpace(searchPattern))
                throw new ArgumentException("声明文件模式不得为空。", nameof(searchPattern));

            var full = Path.GetFullPath(directory);
            var key = CacheKey(full, searchPattern, recursive);
            var gate = _gates.GetOrAdd(key, static _ => new object());
            lock (gate)
            {
                if (_directories.TryGetValue(key, out var cached))
                {
                    Interlocked.Increment(ref _cacheHitCount);
                    fromCache = true;
                    return cached;
                }

                Interlocked.Increment(ref _scanCount);
                var loaded = Scan(full, searchPattern, recursive);
                _directories[key] = loaded;
                fromCache = false;
                return loaded;
            }
        }

        /// <summary>
        /// 读取单个声明文件（显式路径入口）；不存在返回 null，读取失败仍返回带 <see cref="DeclarationDocument.ReadError"/> 的文档。
        /// </summary>
        public DeclarationDocument? LoadFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("声明文件路径不得为空。", nameof(filePath));

            var full = Path.GetFullPath(filePath);
            if (!File.Exists(full))
                return null;

            var loaded = GetOrRead(full, out var fromCache);
            if (fromCache)
            {
                Interlocked.Increment(ref _cacheHitCount);
                return loaded;
            }

            Interlocked.Increment(ref _scanCount);
            return loaded;
        }

        /// <summary>清空全部缓存（重载声明面前调用；下一次装载重新发出 IO）。</summary>
        public void Invalidate()
        {
            _directories.Clear();
            _files.Clear();
        }

        private DeclarationDirectory Scan(string directory, string searchPattern, bool recursive)
        {
            if (!System.IO.Directory.Exists(directory))
                return new DeclarationDirectory(directory, Array.Empty<DeclarationDocument>());

            var files = System.IO.Directory.GetFiles(
                directory,
                searchPattern,
                recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);

            var documents = new List<DeclarationDocument>(files.Length);
            foreach (var file in files)
                documents.Add(GetOrRead(file, out _));

            return new DeclarationDirectory(directory, documents);
        }

        /// <summary>原文槽的唯一读写点：命中即复用，未命中读一次并写槽（目录装载与单文件装载共用）。</summary>
        private DeclarationDocument GetOrRead(string fullPath, out bool fromCache)
        {
            var key = "file\n" + fullPath;
            var gate = _gates.GetOrAdd(key, static _ => new object());
            lock (gate)
            {
                if (_files.TryGetValue(key, out var cached))
                {
                    fromCache = true;
                    return cached;
                }

                var loaded = Read(fullPath);
                _files[key] = loaded;
                fromCache = false;
                return loaded;
            }
        }

        private static DeclarationDocument Read(string path)
        {
            try
            {
                return new DeclarationDocument(path, File.ReadAllText(path), null);
            }
            catch (Exception ex)
            {
                // 逐文件容错：单文件坏掉不阻断整目录装载（消费者按既有口径记错误或跳过）。
                return new DeclarationDocument(path, string.Empty, ex.Message);
            }
        }

        private static string CacheKey(string directory, string searchPattern, bool recursive)
            => "dir\n" + directory + "\n" + searchPattern + "\n" + (recursive ? "all" : "top");
    }
}
