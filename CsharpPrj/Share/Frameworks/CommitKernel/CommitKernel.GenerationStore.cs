using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Share.CommitKernel;

/// <summary>
/// 文件代际存储：单 JSON 文件 + 原子替换（写临时文件后 Move 覆盖）。
/// <para>用途：<see cref="GenerationAllocator"/> 的持久后端，保证重启后不回退（K6）。
/// 纪律：只进不退；回退写入抛（禁静默覆盖）。并发由进程内锁保证（单写 host 前提，与 K1 一致）。</para>
/// </summary>
public sealed class FileGenerationStore : IGenerationStore
{
    private readonly string _path;
    private readonly object _gate = new();
    private Dictionary<string, long>? _cache;

    /// <param name="path">代际文件路径（目录不存在会自动创建）。</param>
    public FileGenerationStore(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("代际文件路径不可为空。", nameof(path));
        _path = Path.GetFullPath(path);
    }

    /// <inheritdoc />
    public long Read(string logicalKey)
    {
        if (string.IsNullOrWhiteSpace(logicalKey)) return 0;
        lock (_gate)
        {
            EnsureLoaded();
            return _cache!.TryGetValue(logicalKey, out var value) ? value : 0;
        }
    }

    /// <inheritdoc />
    public void Write(string logicalKey, long generation)
    {
        if (string.IsNullOrWhiteSpace(logicalKey))
            throw new ArgumentException("logicalKey 不可为空。", nameof(logicalKey));
        if (generation < 0)
            throw new ArgumentOutOfRangeException(nameof(generation), generation, "代际不可为负。");

        lock (_gate)
        {
            EnsureLoaded();
            if (_cache!.TryGetValue(logicalKey, out var current) && generation < current)
            {
                throw new InvalidOperationException(
                    $"代际回退：{logicalKey} 已分配 {current}，拒绝写回 {generation}。");
            }

            _cache[logicalKey] = generation;
            Persist();
        }
    }

    private void EnsureLoaded()
    {
        if (_cache is not null) return;

        if (!File.Exists(_path))
        {
            _cache = new Dictionary<string, long>(StringComparer.Ordinal);
            return;
        }

        try
        {
            var json = File.ReadAllText(_path);
            _cache = JsonSerializer.Deserialize<Dictionary<string, long>>(json)
                     ?? new Dictionary<string, long>(StringComparer.Ordinal);
        }
        catch (JsonException ex)
        {
            // 存储损坏必须显式失败（回退到 0 会让代际回退、旧代覆盖新代）。
            throw new InvalidOperationException($"代际文件损坏：{_path}（{ex.Message}）", ex);
        }
    }

    private void Persist()
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_cache));
        File.Move(temp, _path, overwrite: true);
    }
}
