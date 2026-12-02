#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 验收落盘口（<c>SURFACE_ACCEPTANCE_DUMP</c>）：把「玻璃下方真实背景」按同一 gen 落盘，供度量工具直接消费。
/// <para>唯一写点 = 整窗合成（页场完成、玻璃卡面叠加之前取 t0；全部卡面落笔后取 full）。
/// 未设置目录变量时零行为、零 IO。</para>
/// <para>上限：<c>SURFACE_ACCEPTANCE_DUMP_MAX</c> 默认 <see cref="DefaultMax"/>，绝对上限
/// <see cref="MaxFramesCeiling"/>；<c>0</c> 表示取绝对上限，不再是无界落盘。</para>
/// <para>失败隔离：任何 IO/编码异常只累计 <see cref="Failures"/>，绝不穿透合成与上屏。</para>
/// </summary>
internal static class SurfaceAcceptanceDump
{
    private const string DirectoryVariable = "SURFACE_ACCEPTANCE_DUMP";
    private const string MaxVariable = "SURFACE_ACCEPTANCE_DUMP_MAX";
    private const int DefaultMax = 8;
    private const int MaxFramesCeiling = 512;

    private static readonly object Gate = new();
    private static bool _initialized;
    private static string? _root;
    private static int _max;
    private static int _reserved;
    private static long _failures;
    private static long _written;

    /// <summary>落盘失败次数（诊断：读侧可判「开关开了但一张没写成」）。</summary>
    internal static long Failures => Interlocked.Read(ref _failures);

    /// <summary>成功落盘的帧数。</summary>
    internal static long Written => Interlocked.Read(ref _written);

    /// <summary>预约一个落盘名额（未开启/用尽 ⇒ null）。名额在 <see cref="Commit"/> 或 <see cref="Abort"/> 时结算。</summary>
    internal static Capture? TryBegin()
    {
        EnsureInitialized();
        if (_root is null) return null;

        var reserved = Interlocked.Increment(ref _reserved);
        if (_max > 0 && reserved > _max)
        {
            Interlocked.Decrement(ref _reserved);
            return null;
        }

        return new Capture();
    }

    /// <summary>放弃名额（没有玻璃卡可配对 / 非整窗重绘）。</summary>
    internal static void Abort(Capture? capture)
    {
        if (capture is null || capture.Settled) return;
        capture.Settled = true;
        Interlocked.Decrement(ref _reserved);
    }

    /// <summary>
    /// 写成一组同代产物。调用方必须保证 <paramref name="t0"/> / <paramref name="full"/> 来自同一次整窗合成。
    /// </summary>
    internal static void Commit(
        Capture capture, SurfaceFrameSnapshot snapshot, IReadOnlyList<SurfaceComposedCard> cards,
        Bitmap? t0, Bitmap full)
    {
        if (capture.Settled) return;
        capture.Settled = true;

        // 没写成任何像素（开关在本次调用期间被清掉 / 无玻璃卡）⇒ 退还名额，避免空帧吃满预算。
        if (_root is null || t0 is null)
        {
            Interlocked.Decrement(ref _reserved);
            return;
        }

        var glassSlots = new List<SurfaceAcceptanceSlot>();
        foreach (var slot in snapshot.AcceptanceSlots)
        {
            // 「玻璃帧」按需求轴 × 交付轴筛选：声明要背板且真的产出了面。
            // 不按 IsGlass 筛：那会把「声称玻璃但本拍不取背板」（如内容为空/槽被禁用）的预热面算进统计。
            if (slot.Backdrop && slot.Delivered) glassSlots.Add(slot);
        }

        if (glassSlots.Count == 0)
        {
            Interlocked.Decrement(ref _reserved);
            return;
        }

        // 卡级声明覆盖：逐槽期望卡集合（声明侧），与已交付数量分开落盘。
        // 只到槽级的清单无法发现「同槽声明 10 张、只交付 1 张」的 fail-open（R12 E8）。
        var declaredBySlot = new Dictionary<string, List<SurfaceAcceptanceSlot>>(StringComparer.Ordinal);
        foreach (var slot in snapshot.AcceptanceSlots)
        {
            if (!slot.Backdrop) continue;
            if (!declaredBySlot.TryGetValue(slot.Slot, out var bucket))
            {
                bucket = new List<SurfaceAcceptanceSlot>();
                declaredBySlot[slot.Slot] = bucket;
            }

            bucket.Add(slot);
        }

        var declaredSlots = new List<object>(declaredBySlot.Count);
        foreach (var slotName in declaredBySlot.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            var bucket = declaredBySlot[slotName];
            var deliveredCount = 0;
            List<string>? missingCards = null;
            foreach (var card in bucket)
            {
                if (card.Delivered) deliveredCount++;
                else (missingCards ??= new List<string>()).Add(card.Key);
            }

            declaredSlots.Add(new
            {
                slot = slotName,
                declared = bucket.Count,
                delivered = deliveredCount,
                missing = missingCards?.Count ?? 0,
                missingCards = missingCards ?? new List<string>(),
            });
        }

        try
        {
            var directory = Path.Combine(_root, "frame-" + snapshot.Generation.ToString(CultureInfo.InvariantCulture));
            Directory.CreateDirectory(directory);

            var t0Path = Path.Combine(directory, "t0.png");
            var fullPath = Path.Combine(directory, "full.png");
            t0.Save(t0Path, ImageFormat.Png);
            full.Save(fullPath, ImageFormat.Png);

            // 度量工具的 -Source dir 直接找 glass.png / background.png：同代文件别名，不另存像素。
            File.Copy(t0Path, Path.Combine(directory, "background.png"), overwrite: true);
            File.Copy(fullPath, Path.Combine(directory, "glass.png"), overwrite: true);

            var faceFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var slot in glassSlots)
            {
                if (!snapshot.Cards.TryGetValue(slot.Key, out var face)
                    || face.Face is not { Width: > 0, Height: > 0 } bitmap)
                {
                    continue;
                }

                var name = "face-" + Sanitize(slot.Slot);
                if (!usedNames.Add(name))
                {
                    var index = 2;
                    while (!usedNames.Add(name + "-" + index.ToString(CultureInfo.InvariantCulture))) index++;
                    name += "-" + index.ToString(CultureInfo.InvariantCulture);
                }

                var file = name + ".png";
                bitmap.Save(Path.Combine(directory, file), ImageFormat.Png);
                faceFiles[slot.Key] = file;
            }

            var rects = new Dictionary<string, Rectangle>(StringComparer.Ordinal);
            for (var i = 0; i < cards.Count; i++) rects[cards[i].Key] = cards[i].CardPx;

            var slots = new List<object>(glassSlots.Count);
            foreach (var slot in glassSlots)
            {
                var rect = rects.TryGetValue(slot.Key, out var value) ? value : Rectangle.Empty;
                slots.Add(new
                {
                    id = slot.Slot,
                    key = slot.Key,
                    rect = new[] { rect.X, rect.Y, rect.Width, rect.Height },
                    tier = slot.Tier,
                    channel = slot.Channel,
                    backdrop = slot.Backdrop,
                    optics = slot.Optics,
                    // 生效数值（不是声明值）：按登记表序的「令牌 → 值」映射，新增光学项自动出现。
                    opticsValues = ToValuesObject(slot.Values),
                    opticsReason = slot.OpticsReason,
                    backdropContent = slot.BackdropContent,
                    // 背板身份（引擎实际收到的 UV 输入）：来源/代次/纹理尺寸/卡片相对原点（像素）。
                    backdropSource = slot.BackdropSource,
                    backdropGeneration = slot.BackdropGeneration,
                    backdropWidthPx = slot.BackdropWidthPx,
                    backdropHeightPx = slot.BackdropHeightPx,
                    backdropOriginXPx = slot.BackdropOriginXPx,
                    backdropOriginYPx = slot.BackdropOriginYPx,
                    fidelity = slot.Fidelity,
                    delivered = slot.Delivered,
                    absence = slot.Absence,
                    // 玻璃身份三态与兑现谓词（与卡面像素同源；glass 只是 identity 的布尔投影）。
                    identity = slot.Identity.ToString(),
                    glass = slot.Glass,
                    backdropAvailable = slot.BackdropAvailable,
                    realized = slot.Realized,
                    face = faceFiles.TryGetValue(slot.Key, out var file) ? file : null,
                });
            }

            var document = new
            {
                schema = "surface-acceptance-v1",
                gen = snapshot.Generation,
                frameTimeUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                clientWidth = snapshot.Viewport.Width,
                clientHeight = snapshot.Viewport.Height,
                dpi = snapshot.Viewport.Dpi,
                hostDpi = snapshot.Viewport.HostDpi,
                files = new { t0 = "t0.png", full = "full.png", background = "background.png", glass = "glass.png" },
                slots,
                // 逐槽卡级声明（declared/delivered/missing + 缺卡 key 列表）：判据层据此做集合覆盖。
                declaredSlots,
                sha256 = new { t0 = Sha256Of(t0Path), full = Sha256Of(fullPath) },
            };

            File.WriteAllText(
                Path.Combine(directory, "frame.json"),
                JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Interlocked.Increment(ref _written);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 验收是旁路：失败可见（计数），但绝不把异常带进合成/上屏；名额退还以便下一帧重试。
            Interlocked.Increment(ref _failures);
            Interlocked.Decrement(ref _reserved);
        }
    }

    private static Dictionary<string, float> ToValuesObject(IReadOnlyList<SurfaceGlassParameterValue> values)
    {
        var map = new Dictionary<string, float>(values?.Count ?? 0, StringComparer.Ordinal);
        if (values is null) return map;
        for (var i = 0; i < values.Count; i++) map[values[i].DeclarationToken] = values[i].Value;
        return map;
    }

    private static string Sha256Of(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string Sanitize(string value)
    {
        if (string.IsNullOrEmpty(value)) return "slot";
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            var bad = ch is ';' or ':' or '/' or '\\' or ',' or '|' or ' ';
            if (!bad)
            {
                foreach (var item in invalid)
                {
                    if (ch == item) { bad = true; break; }
                }
            }

            builder.Append(bad ? '_' : ch);
        }

        return builder.Length == 0 ? "slot" : builder.ToString();
    }

    private static void EnsureInitialized()
    {
        if (Volatile.Read(ref _initialized)) return;
        lock (Gate)
        {
            if (_initialized) return;
            var raw = Environment.GetEnvironmentVariable(DirectoryVariable);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                try
                {
                    var full = Path.GetFullPath(raw);
                    Directory.CreateDirectory(full);
                    _root = full;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _root = null;
                    Interlocked.Increment(ref _failures);
                }
            }

            _max = DefaultMax;
            var maxRaw = Environment.GetEnvironmentVariable(MaxVariable);
            if (!string.IsNullOrWhiteSpace(maxRaw)
                && int.TryParse(maxRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                // 0 = 取绝对上限：允许稳态长跑取样，但不允许无界落盘。
                _max = parsed <= 0 ? MaxFramesCeiling : Math.Min(parsed, MaxFramesCeiling);
            }

            Volatile.Write(ref _initialized, true);
        }
    }

    /// <summary>一次落盘名额（只允许结算一次）。</summary>
    internal sealed class Capture
    {
        internal bool Settled { get; set; }
    }
}
