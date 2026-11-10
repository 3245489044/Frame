#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using MathematicalAlgorithms.Surface;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;

namespace Share.SurfacePaint.Engine;

/// <summary>宿主侧一帧请求（绘制项已由材质声明生成）。</summary>
public sealed record EngineSurfaceRequest(
    int Width, int Height, int Dpi,
    string LightToken, string Quality,
    SurfaceFrameLightData Light,
    IReadOnlyList<SurfaceDrawItem> Items,
    UiBackend.SurfaceTextureFrame? Backdrop = null);

/// <summary>整帧光照参数（与引擎契约同序）。</summary>
public readonly record struct SurfaceFrameLightData(
    float DirectionX, float DirectionY, float DirectionZ,
    float Intensity, float Ambient, float Warmth, int TintArgb,
    float SpotLocalX, float SpotLocalY, float SpotRadiusDips, float Shade)
{
    public static readonly SurfaceFrameLightData Default = new(
        0f, 0f, 1f, 0.85f, 0.18f, 0.12f, unchecked((int)0xFFDCEBFF), 0f, 0f, 64f, 1f);
}

/// <summary>引擎返回的一帧（像素已从共享内存取出）。</summary>
public sealed record EngineSurfaceFrame(
    int Width, int Height, int Stride, byte[] Rgba,
    string FrameToken, string LightToken,
    double GpuMs, double ReadbackMs, string Reason)
{
    public bool HasPixels => Rgba.Length > 0;
}

/// <summary>跨 ALC 端口桥：控制面 JSON + 数据面共享内存。</summary>
public static partial class EngineSurfaceBridge
{
    private static int _sequence;

    static EngineSurfaceBridge() => SurfaceFrameContract.Validate();

    /// <summary>渲染一帧；端口缺失/失败 ⇒ null（调用方必须可见降级）。</summary>
    public static EngineSurfaceFrame? TryRender(
        Func<string, string>? port, EngineSurfaceRequest request, out string reason)
    {
        reason = string.Empty;
        if (port is null)
        {
            reason = SurfaceReasonCode.Of(SurfaceReason.PortMissing);
            return null;
        }

        var items = request.Items ?? Array.Empty<SurfaceDrawItem>();
        if (items.Count > SurfaceFrameContract.MaxItems)
        {
            reason = SurfaceReasonCode.Of(SurfaceReason.ItemOverflow);
            return null;
        }

        var token = FrameTokenOf(request, items);
        try
        {
            using var itemsMapping = WriteItems(items, out var itemsShm);
            using var textureMapping = WriteTextureIfAny(request, out var textureShm, out var textureWidth, out var textureHeight);
            var json = BuildRequest(request, token, itemsShm, items.Count, textureShm, textureWidth, textureHeight);
            string? response;
            try
            {
                response = port(json);
            }
            catch (Exception ex)
            {
                // 端口调用本身抛出（跨 ALC 类型/序列化等）：与「响应不可解析」分开归因。
                reason = SurfaceReasonCode.Of(SurfaceReason.PortCallException) + ":" + ex.GetType().Name;
                return null;
            }

            if (string.IsNullOrWhiteSpace(response))
            {
                reason = SurfaceReasonCode.Of(SurfaceReason.PortEmpty);
                return null;
            }

            using var document = JsonDocument.Parse(response);
            var root = document.RootElement;
            var ok = !root.TryGetProperty("ok", out var okElement) || okElement.ValueKind != JsonValueKind.False;
            var degraded = GetString(root, "degraded");
            var responseReason = GetString(root, "reason");
            var pixelsShm = ReadPixelsShm(root);
            if (!ok || !string.IsNullOrEmpty(degraded) || string.IsNullOrEmpty(pixelsShm))
            {
                // degraded 是分类码（engine-error / device-lost …），reason 是明细（异常类型/消息）。
                // 两者都要保留：只留分类码会把真实异常吞掉，导致根因不可见。
                reason = string.IsNullOrEmpty(degraded)
                    ? (string.IsNullOrEmpty(responseReason)
                        ? SurfaceReasonCode.Of(SurfaceReason.NoPixels)
                        : responseReason)
                    : (string.IsNullOrEmpty(responseReason) || responseReason == degraded
                        ? degraded
                        : degraded + "|" + responseReason);
                return null;
            }

            var rgba = ReadPixels(pixelsShm);
            if (rgba is null || rgba.Length == 0)
            {
                reason = SurfaceReasonCode.Of(SurfaceReason.PixelsUnreadable);
                return null;
            }

            return new EngineSurfaceFrame(
                GetInt(root, "width", request.Width),
                GetInt(root, "height", request.Height),
                GetInt(root, "stride", request.Width * 4),
                rgba,
                GetString(root, "frameToken"),
                GetString(root, "lightToken"),
                GetFloat(root, "gpuMs"),
                GetFloat(root, "readbackMs"),
                string.Empty);
        }
        catch (Exception ex)
        {
            reason = SurfaceReasonCode.Of(SurfaceReason.ResponseParseError) + ":" + ex.GetType().Name;
            return null;
        }
    }

    /// <summary>
    /// 帧 token（同视口/同绘制项/同光/同背景 ⇒ 同帧）。
    /// <para>绘制项的**全部像素字段**都进键：玻璃档位（模糊/折射/色散/菲涅耳）就落在 Param0..3，
    /// 不进键会在切档后复用旧档位像素（同一材质/光/尺寸 ⇒ 假命中）。</para>
    /// </summary>
    public static string FrameTokenOf(EngineSurfaceRequest request, IReadOnlyList<SurfaceDrawItem> items)
    {
        var builder = new StringBuilder(96 + items.Count * 16);
        builder.Append(request.Width).Append('x').Append(request.Height)
            .Append('@').Append(request.Dpi)
            .Append('|').Append(request.LightToken)
            .Append('|').Append(request.Quality)
            .Append('|').Append(request.Backdrop?.Kind ?? UiBackend.SurfaceTextureKind.None)
            .Append('@').Append(request.Backdrop?.Version ?? 0L)
            .Append('@').Append(request.Backdrop?.Transport ?? string.Empty)
            .Append('@').Append((request.Backdrop?.Coverage.Width ?? 0f).ToString("F1", CultureInfo.InvariantCulture))
            .Append('x').Append((request.Backdrop?.Coverage.Height ?? 0f).ToString("F1", CultureInfo.InvariantCulture))
            // 卡片相对原点必须进键：同尺寸不同位置的卡片若共用键，会复用别的卡的玻璃采样像素。
            .Append('@').Append((request.Backdrop?.OriginX ?? 0f).ToString("F1", CultureInfo.InvariantCulture))
            .Append('@').Append((request.Backdrop?.OriginY ?? 0f).ToString("F1", CultureInfo.InvariantCulture));
        foreach (var item in items)
        {
            builder.Append('|').Append(item.X.ToString("F1", CultureInfo.InvariantCulture))
                .Append(',').Append(item.Y.ToString("F1", CultureInfo.InvariantCulture))
                .Append(',').Append(item.Width.ToString("F1", CultureInfo.InvariantCulture))
                .Append(',').Append(item.Height.ToString("F1", CultureInfo.InvariantCulture))
                .Append(',').Append(item.Radius.ToString("F2", CultureInfo.InvariantCulture))
                .Append(',').Append(item.Argb).Append(',').Append(item.Kind)
                .Append(',').Append(item.Flags)
                .Append(',').Append(item.Opacity.ToString("F2", CultureInfo.InvariantCulture))
                .Append(',').Append(item.Z.ToString("F2", CultureInfo.InvariantCulture))
                .Append(',').Append(item.TextureId)
                .Append(',').Append(item.Param0.ToString("F3", CultureInfo.InvariantCulture))
                .Append(',').Append(item.Param1.ToString("F3", CultureInfo.InvariantCulture))
                .Append(',').Append(item.Param2.ToString("F3", CultureInfo.InvariantCulture))
                .Append(',').Append(item.Param3.ToString("F3", CultureInfo.InvariantCulture));
        }

        return SurfaceFrameContract.Fingerprint(builder.ToString());
    }

    private static string BuildRequest(
        EngineSurfaceRequest request, string token, string itemsShm, int itemCount,
        string textureShm, int textureWidth, int textureHeight)
    {
        var light = request.Light;
        var builder = new StringBuilder(512);
        builder.Append("{\"v\":2");
        builder.Append(",\"width\":").Append(request.Width);
        builder.Append(",\"height\":").Append(request.Height);
        builder.Append(",\"dpi\":").Append(request.Dpi);
        builder.Append(",\"frameToken\":\"").Append(Escape(token)).Append('"');
        builder.Append(",\"lightToken\":\"").Append(Escape(request.LightToken)).Append('"');
        builder.Append(",\"quality\":\"").Append(Escape(request.Quality)).Append('"');
        builder.Append(",\"itemsShm\":\"").Append(Escape(itemsShm)).Append('"');
        builder.Append(",\"itemCount\":").Append(itemCount);

        AppendBackdropField(builder, request, textureShm, textureWidth, textureHeight);
        AppendLightField(builder, light);
        builder.Append('}');
        return builder.ToString();
    }

    /// <summary>背景段（单卡与批量共用同一序列化，禁两处漂移）。</summary>
    private static void AppendBackdropField(
        StringBuilder builder, EngineSurfaceRequest request,
        string textureShm, int textureWidth, int textureHeight)
    {
        if (request.Backdrop is { Available: true } backdrop && !string.IsNullOrEmpty(textureShm))
        {
            builder.Append(",\"backdrop\":{\"transport\":\"shm\",\"shm\":\"").Append(Escape(textureShm)).Append('"');
            // 背景覆盖区是 DIP；外部 shm 未给像素尺寸时按 DPI 换算，禁把 DIP 当 px 直接读长度。
            var backdropScale = backdrop.Dpi > 0 ? backdrop.Dpi / 96f : 1f;
            builder.Append(",\"width\":").Append(textureWidth > 0
                ? textureWidth
                : (int)Math.Max(1f, backdrop.Coverage.Width * backdropScale));
            builder.Append(",\"height\":").Append(textureHeight > 0
                ? textureHeight
                : (int)Math.Max(1f, backdrop.Coverage.Height * backdropScale));
            builder.Append(",\"dpi\":").Append(backdrop.Dpi);
            builder.Append(",\"version\":").Append(backdrop.Version);
            builder.Append(",\"originX\":").Append(backdrop.OriginX.ToString("F2", CultureInfo.InvariantCulture));
            builder.Append(",\"originY\":").Append(backdrop.OriginY.ToString("F2", CultureInfo.InvariantCulture));
            builder.Append('}');
        }
        else
        {
            builder.Append(",\"backdrop\":{\"available\":false,\"reason\":\"backdrop-unavailable\"}");
        }
    }

    /// <summary>整帧光段（单卡与批量共用同一序列化）。</summary>
    private static void AppendLightField(StringBuilder builder, SurfaceFrameLightData light)
    {
        builder.Append(",\"light\":{\"dirX\":").Append(light.DirectionX.ToString("F4", CultureInfo.InvariantCulture));
        builder.Append(",\"dirY\":").Append(light.DirectionY.ToString("F4", CultureInfo.InvariantCulture));
        builder.Append(",\"dirZ\":").Append(light.DirectionZ.ToString("F4", CultureInfo.InvariantCulture));
        builder.Append(",\"intensity\":").Append(light.Intensity.ToString("F4", CultureInfo.InvariantCulture));
        builder.Append(",\"ambient\":").Append(light.Ambient.ToString("F4", CultureInfo.InvariantCulture));
        builder.Append(",\"warmth\":").Append(light.Warmth.ToString("F4", CultureInfo.InvariantCulture));
        builder.Append(",\"tint\":").Append(light.TintArgb);
        builder.Append(",\"spotX\":").Append(light.SpotLocalX.ToString("F2", CultureInfo.InvariantCulture));
        builder.Append(",\"spotY\":").Append(light.SpotLocalY.ToString("F2", CultureInfo.InvariantCulture));
        builder.Append(",\"spotRadius\":").Append(light.SpotRadiusDips.ToString("F2", CultureInfo.InvariantCulture));
        builder.Append(",\"shade\":").Append(light.Shade.ToString("F3", CultureInfo.InvariantCulture));
        builder.Append('}');
    }

    private static MemoryMappedFile WriteItems(IReadOnlyList<SurfaceDrawItem> items, out string name)
    {
        name = SurfaceFrameContract.DrawShmPrefix + Environment.ProcessId + "_"
               + System.Threading.Interlocked.Increment(ref _sequence);
        var length = SurfaceFrameContract.HeaderSize + items.Count * SurfaceFrameContract.ItemSize;
        var mapping = MemoryMappedFile.CreateNew(name, length);
        using (var view = mapping.CreateViewAccessor(0, length, MemoryMappedFileAccess.Write))
        {
            var header = new SurfaceDrawHeader
            {
                Magic = SurfaceFrameContract.DrawMagic,
                Version = SurfaceFrameContract.Version,
                ItemSize = SurfaceFrameContract.ItemSize,
                Count = items.Count,
                Dpi = 96,
            };
            view.Write(0, ref header);
            if (items.Count > 0)
            {
                var array = new SurfaceDrawItem[items.Count];
                for (var i = 0; i < items.Count; i++) array[i] = items[i];
                view.WriteArray(SurfaceFrameContract.HeaderSize, array, 0, array.Length);
            }
        }

        // 命名段必须活到端口调用返回；using 在 TryRender 内释放。
        return mapping;
    }

    /// <summary>
    /// 已发布背景的命名段缓存上界：同一窗口同一时刻只需「当前 + 上一版本」两份。
    /// 命中即复用 name 并**跳过逐像素换色**；未命中才从 (w,h) 池取缓冲、新建命名段。
    /// </summary>
    private const int BackdropCacheCapacity = 2;

    /// <summary>命中后至少静置该时长才允许淘汰，避免引擎仍在读时映射被释放。</summary>
    private const long BackdropCacheEvictAgeMs = 2000;

    private sealed class BackdropSection
    {
        public string Name = string.Empty;
        public MemoryMappedFile? Mapping;
        public long LastUseMs;
    }

    private static readonly object _backdropCacheGate = new();
    private static readonly Dictionary<(long Version, int Width, int Height), BackdropSection> _backdropSections = new();
    private static readonly Dictionary<(int Width, int Height), byte[]> _backdropBuffers = new();

    // 低频汇总（修前/修后同一计数器对比）；每 ≥1s 落一条。
    private static long _publishedSections;
    private static long _reusedSections;
    private static long _copiedBytes;
    private static long _lastTextureLogMs;

    /// <summary>
    /// 把背景载荷写入共享内存（RGBA 直通）；无位图/已有 shm 名 ⇒ 不新建。
    /// <para>
    /// 背景载荷有两种：<c>Bitmap</c>（旧裁片，整张拷）与 <see cref="SurfaceBackdropView"/>（只读视图，
    /// 按矩形就地读，**不再先物化一张裁片位图**）。两者写出的 shm 内容一致。
    /// </para>
    /// <para>
    /// 同一 <c>(version,w,h)</c> 只发布一次：后续卡片直接复用命名段，连像素换色都省掉。
    /// 帧 token / 原点 / UV 语义不变。
    /// </para>
    /// <para>返回值仅表示「一次性命名段」（调用方 using 释放）；缓存持有的映射返回 null。</para>
    /// </summary>
    private static MemoryMappedFile? WriteTextureIfAny(
        EngineSurfaceRequest request, out string name, out int width, out int height)
    {
        name = string.Empty;
        width = 0;
        height = 0;
        if (request.Backdrop is not { Available: true } backdrop) return null;
        if (backdrop.Content is string existing)
        {
            // 发布侧已给名（复用他人已发布的那一份）：不新建、不换色。
            name = existing;
            Interlocked.Increment(ref _reusedSections);
            LogTexturePublish(width, height);
            return null;
        }

        if (backdrop.Content is SurfaceBackdropView backdropView)
        {
            var viewWidth = backdropView.Width;
            var viewHeight = backdropView.Height;
            width = viewWidth;
            height = viewHeight;
            if (!IsTextureSizeValid(viewWidth, viewHeight)) return null;
            return PublishBackdrop(backdrop.Version, viewWidth, viewHeight,
                rgba => backdropView.CopyToRgba(rgba), out name);
        }

        if (backdrop.Content is System.Drawing.Bitmap bitmap)
        {
            var bitmapWidth = bitmap.Width;
            var bitmapHeight = bitmap.Height;
            width = bitmapWidth;
            height = bitmapHeight;
            if (!IsTextureSizeValid(bitmapWidth, bitmapHeight)) return null;
            return PublishBackdrop(backdrop.Version, bitmapWidth, bitmapHeight,
                rgba => ReadBitmapRgba(bitmap, bitmapWidth, bitmapHeight, rgba), out name);
        }

        return null;
    }

    /// <summary>
    /// 按 <c>(version,w,h)</c> 发布背景：命中 ⇒ 只回 name；未命中 ⇒ 池化缓冲 + 新建命名段 + 写一次。
    /// 缓存有上界（<see cref="BackdropCacheCapacity"/>）且只淘汰静置 ≥ <see cref="BackdropCacheEvictAgeMs"/> 的条目。
    /// </summary>
    private static MemoryMappedFile? PublishBackdrop(
        long version, int width, int height, Action<byte[]> fill, out string name)
    {
        name = string.Empty;
        var key = (Version: version, Width: width, Height: height);
        var length = checked(width * height * UiBackend.SurfacePixelFormat.BytesPerPixel);

        lock (_backdropCacheGate)
        {
            var now = Environment.TickCount64;
            if (_backdropSections.TryGetValue(key, out var cached) && cached.Mapping is not null)
            {
                cached.LastUseMs = now;
                name = cached.Name;
                Interlocked.Increment(ref _reusedSections);
                LogTexturePublish(width, height);
                return null;
            }

            var rgba = RentBackdropBuffer(width, height, length);
            try
            {
                fill(rgba);
            }
            catch
            {
                return null;
            }

            var section = new BackdropSection
            {
                Name = SurfaceFrameContract.TextureShmPrefix + Environment.ProcessId + "_"
                       + Interlocked.Increment(ref _sequence),
                LastUseMs = now,
            };

            try
            {
                section.Mapping = MemoryMappedFile.CreateNew(section.Name, length);
                using var view = section.Mapping.CreateViewAccessor(0, length, MemoryMappedFileAccess.Write);
                view.WriteArray(0, rgba, 0, length);
            }
            catch
            {
                section.Mapping?.Dispose();
                return null;
            }

            Interlocked.Increment(ref _publishedSections);
            Interlocked.Add(ref _copiedBytes, length);

            // 有上界：腾不出静置槽位 ⇒ 本次用一次性映射（调用方释放），不挤掉可能在读的旧段。
            if (_backdropSections.Count >= BackdropCacheCapacity && !TryEvictBackdrop(now))
            {
                name = section.Name;
                var oneShot = section.Mapping;
                section.Mapping = null;
                LogTexturePublish(width, height);
                return oneShot;
            }

            if (_backdropSections.Remove(key, out var stale)) stale.Mapping?.Dispose();
            _backdropSections[key] = section;
            name = section.Name;
            LogTexturePublish(width, height);
            return null;
        }
    }

    /// <summary>淘汰最久未用且静置够久的条目；没有可淘汰的 ⇒ false。</summary>
    private static bool TryEvictBackdrop(long now)
    {
        (long Version, int Width, int Height) oldestKey = default;
        var oldestUse = long.MaxValue;
        foreach (var pair in _backdropSections)
        {
            if (pair.Value.LastUseMs < oldestUse)
            {
                oldestUse = pair.Value.LastUseMs;
                oldestKey = pair.Key;
            }
        }

        if (oldestUse == long.MaxValue || now - oldestUse < BackdropCacheEvictAgeMs) return false;
        if (!_backdropSections.Remove(oldestKey, out var oldest)) return false;
        oldest.Mapping?.Dispose();
        return true;
    }

    /// <summary>按 (w,h) 池化像素缓冲（上界 4 组；超界整池丢弃，避免随窗口尺寸增长）。</summary>
    private static byte[] RentBackdropBuffer(int width, int height, int length)
    {
        var key = (Width: width, Height: height);
        if (_backdropBuffers.TryGetValue(key, out var buffer) && buffer.Length == length) return buffer;

        if (_backdropBuffers.Count >= 4) _backdropBuffers.Clear();
        buffer = new byte[length];
        _backdropBuffers[key] = buffer;
        return buffer;
    }

    /// <summary>命名段创建/复用/搬运字节低频汇总（≥1s 一条，绝不逐卡刷屏）。</summary>
    private static void LogTexturePublish(int width, int height)
    {
        var now = Environment.TickCount64;
        var last = System.Threading.Volatile.Read(ref _lastTextureLogMs);
        if (now - last < 1000) return;
        if (Interlocked.CompareExchange(ref _lastTextureLogMs, now, last) != last) return;

        SurfaceCompatLog.Log("engine.texture.publish", new
        {
            created = Interlocked.Exchange(ref _publishedSections, 0),
            reused = Interlocked.Exchange(ref _reusedSections, 0),
            copiedBytes = Interlocked.Exchange(ref _copiedBytes, 0),
            width,
            height,
            cached = _backdropSections.Count,
        });
    }

    private static bool IsTextureSizeValid(int width, int height)
        => width > 0 && height > 0
           && width <= SurfaceFrameContract.MaxDimension && height <= SurfaceFrameContract.MaxDimension;

    /// <summary>把位图整张读成 RGBA（BGRA → RGBA，直通），写入调用方提供的池化缓冲。</summary>
    private static void ReadBitmapRgba(System.Drawing.Bitmap bitmap, int width, int height, byte[] rgba)
    {
        var data = bitmap.LockBits(
            new System.Drawing.Rectangle(0, 0, width, height),
            System.Drawing.Imaging.ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[width * 4];
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                var target = y * row.Length;
                for (var x = 0; x < row.Length; x += 4)
                {
                    rgba[target + x] = row[x + 2];
                    rgba[target + x + 1] = row[x + 1];
                    rgba[target + x + 2] = row[x];
                    rgba[target + x + 3] = row[x + 3];
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static byte[]? ReadPixels(string name)
    {
        using var mapping = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
        using var view = mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        view.Read(0, out SurfaceFrameHeader header);
        if (header.Magic != SurfaceFrameContract.FrameMagic
            || header.Version != SurfaceFrameContract.Version
            || header.Length <= 0)
        {
            return null;
        }

        var pixels = new byte[header.Length];
        view.ReadArray(SurfaceFrameContract.HeaderSize, pixels, 0, pixels.Length);
        return pixels;
    }

    private static string ReadPixelsShm(JsonElement root)
    {
        if (!root.TryGetProperty("pixels", out var pixels) || pixels.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        return GetString(pixels, "shm");
    }

    private static string GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty : string.Empty;

    private static int GetInt(JsonElement element, string name, int fallback)
        => element.TryGetProperty(name, out var value) && value.TryGetInt32(out var parsed) ? parsed : fallback;

    private static float GetFloat(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.TryGetSingle(out var parsed) ? parsed : 0f;

    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var builder = new StringBuilder(value.Length + 8);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\': builder.Append("\\\\"); break;
                case '"': builder.Append("\\\""); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                default:
                    if (ch < 0x20)
                    {
                        builder.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(ch);
                    }

                    break;
            }
        }

        return builder.ToString();
    }
}
