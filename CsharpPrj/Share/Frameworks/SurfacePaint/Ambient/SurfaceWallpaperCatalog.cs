#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Share.SurfacePaint.Ambient;

/// <summary>
/// 壁纸目录（**唯一扫描点**）：<c>Config/ui/wallpapers/*.jpg|jpeg|png</c> → <see cref="SurfaceWallpaperSpec"/>。
/// <para>根目录由宿主组合根经 <see cref="SurfaceWallpaperRuntime.ConfigureDirectory"/> 注入；未注入 ⇒ 空目录，壁纸不可用（回落程序化渐变）。</para>
/// <para>只接受本地文件与扩展名白名单；id 由文件名派生，运行期只按 id 查表，不接受路径拼接（越界面=0）。</para>
/// </summary>
public static class SurfaceWallpaperCatalog
{
    private static readonly string[] AllowedExtensions = { ".jpg", ".jpeg", ".png" };
    private const long RescanIntervalMs = 2000;
    private static readonly object Gate = new();
    private static string _directory = string.Empty;
    private static IReadOnlyList<SurfaceWallpaperSpec> _specs = Array.Empty<SurfaceWallpaperSpec>();
    private static long _scannedAt = long.MinValue;
    private static int _scanFailureLogged;

    /// <summary>当前扫描根（空 ⇒ 未配置）。</summary>
    public static string Directory
    {
        get
        {
            lock (Gate)
            {
                return _directory;
            }
        }
    }

    /// <summary>注入扫描根（宿主组合根调用一次；幂等）。</summary>
    /// <param name="directory">壁纸目录绝对路径（空/空白 ⇒ 关闭壁纸目录）。</param>
    public static void Configure(string? directory)
    {
        lock (Gate)
        {
            var normalized = string.IsNullOrWhiteSpace(directory)
                ? string.Empty
                : Path.GetFullPath(directory!.Trim());
            if (string.Equals(normalized, _directory, StringComparison.OrdinalIgnoreCase)) return;
            _directory = normalized;
            _specs = Array.Empty<SurfaceWallpaperSpec>();
            _scannedAt = long.MinValue;
        }
    }

    /// <summary>目录项（按 id 序；扫描结果缓存 2s，避免逐帧文件系统调用）。</summary>
    public static IReadOnlyList<SurfaceWallpaperSpec> List()
    {
        lock (Gate)
        {
            var now = Environment.TickCount64;
            if (_scannedAt != long.MinValue && now - _scannedAt < RescanIntervalMs) return _specs;
            _specs = Scan(_directory);
            _scannedAt = now;
            return _specs;
        }
    }

    /// <summary>按 id 查（大小写不敏感；未命中 ⇒ null，不猜）。</summary>
    /// <param name="id">壁纸 id。</param>
    public static SurfaceWallpaperSpec? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var key = id.Trim();
        foreach (var spec in List())
        {
            if (string.Equals(spec.Id, key, StringComparison.OrdinalIgnoreCase)) return spec;
        }

        return null;
    }

    /// <summary>
    /// <c>auto</c> 映射：<c>ui_skin=dark</c> ⇒ 深色图（ThemeHint=dark），其余 ⇒ 浅色图；没有对应提示 ⇒ 首个条目。
    /// <para>空目录 ⇒ null（调用方回落程序化渐变）。</para>
    /// </summary>
    /// <param name="uiSkin">当前档的 <c>ui_skin</c>（light/dark/show…）。</param>
    public static SurfaceWallpaperSpec? Auto(string? uiSkin)
    {
        var wanted = string.Equals(uiSkin?.Trim(), "dark", StringComparison.OrdinalIgnoreCase) ? "dark" : "light";
        var specs = List();
        foreach (var spec in specs)
        {
            if (string.Equals(spec.ThemeHint, wanted, StringComparison.OrdinalIgnoreCase)) return spec;
        }

        return specs.Count > 0 ? specs[0] : null;
    }

    private static IReadOnlyList<SurfaceWallpaperSpec> Scan(string directory)
    {
        if (directory.Length == 0 || !System.IO.Directory.Exists(directory))
        {
            return Array.Empty<SurfaceWallpaperSpec>();
        }

        try
        {
            var specs = new List<SurfaceWallpaperSpec>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in System.IO.Directory.EnumerateFiles(directory))
            {
                var extension = Path.GetExtension(path);
                var allowed = false;
                foreach (var candidate in AllowedExtensions)
                {
                    if (!string.Equals(extension, candidate, StringComparison.OrdinalIgnoreCase)) continue;
                    allowed = true;
                    break;
                }

                if (!allowed) continue;
                var id = Path.GetFileNameWithoutExtension(path);
                if (id.Length == 0 || !seen.Add(id)) continue;

                var info = new FileInfo(path);
                var version = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{info.LastWriteTimeUtc.Ticks:X}-{info.Length:X}");
                specs.Add(new SurfaceWallpaperSpec(id, info.FullName, InferTheme(id), version));
            }

            specs.Sort(static (left, right) => string.Compare(left.Id, right.Id, StringComparison.OrdinalIgnoreCase));
            return specs;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (System.Threading.Interlocked.Exchange(ref _scanFailureLogged, 1) == 0)
            {
                SurfaceAmbientLog.RecordWallpaper("scan-failed", directory, ex.Message);
            }

            return Array.Empty<SurfaceWallpaperSpec>();
        }
    }

    /// <summary>主题提示只由文件名推断（night/dark ⇒ dark，dawn/light/day ⇒ light）；命名不含线索 ⇒ any。</summary>
    private static string InferTheme(string id)
    {
        if (id.Contains("night", StringComparison.OrdinalIgnoreCase)
            || id.Contains("dark", StringComparison.OrdinalIgnoreCase)) return "dark";
        if (id.Contains("dawn", StringComparison.OrdinalIgnoreCase)
            || id.Contains("light", StringComparison.OrdinalIgnoreCase)
            || id.Contains("day", StringComparison.OrdinalIgnoreCase)) return "light";
        return "any";
    }
}