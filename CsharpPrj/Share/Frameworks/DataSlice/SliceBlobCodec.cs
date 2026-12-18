using System;
using System.IO;
using System.IO.Compression;

namespace Share.DataSlice;

/// <summary>切片 Blob 编解码：默认 raw；gzip 仅压缩存储，内容哈希仍按原始 payload 计算。</summary>
public static class SliceBlobCodec
{
    public const string Raw = "raw";
    public const string Gzip = "gzip";
    public const string Brotli = "brotli";

    public static string Normalize(string? codec)
        => string.IsNullOrWhiteSpace(codec) ? Raw : codec.Trim().ToLowerInvariant();

    public static byte[] CompressGzip(ReadOnlySpan<byte> payload)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(payload);
        }
        return output.ToArray();
    }

    public static byte[] CompressBrotli(ReadOnlySpan<byte> payload)
    {
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            brotli.Write(payload);
        }
        return output.ToArray();
    }

    public static byte[] Decode(string? codec, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var normalized = Normalize(codec);
        return normalized switch
        {
            Raw or "" => data,
            Gzip => DecompressGzip(data),
            Brotli => DecompressBrotli(data),
            _ => throw new InvalidOperationException("slice-blob-codec-unknown:" + codec),
        };
    }

    private static byte[] DecompressBrotli(byte[] data)
    {
        using var input = new MemoryStream(data, writable: false);
        using var brotli = new BrotliStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        brotli.CopyTo(output);
        return output.ToArray();
    }

    private static byte[] DecompressGzip(byte[] data)
    {
        using var input = new MemoryStream(data, writable: false);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gzip.CopyTo(output);
        return output.ToArray();
    }
}
