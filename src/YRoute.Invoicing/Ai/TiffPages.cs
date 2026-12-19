using System.Buffers.Binary;
using System.IO.Compression;
using BitMiracle.LibTiff.Classic;

namespace YRoute.Invoicing.Ai;

/// <summary>AI models do not read TIFF, the usual format of fax and archive scans. Each page becomes a grayscale PNG.</summary>
internal static class TiffPages
{
    private const int MaxSide = 2500, MaxPages = 50;
    private const long MaxPixels = 200_000_000;

    public static IReadOnlyList<byte[]> ToPng(ReadOnlyMemory<byte> content)
    {
        using var tiff = Tiff.ClientOpen("invoice", "r", new MemoryStream(content.ToArray()), new TiffStream())
            ?? throw new InvoiceFormatException("The TIFF file is damaged.");
        var pages = new List<byte[]>();
        do
        {
            var width = tiff.GetField(TiffTag.IMAGEWIDTH)?[0].ToInt() ?? 0;
            var height = tiff.GetField(TiffTag.IMAGELENGTH)?[0].ToInt() ?? 0;
            if (width <= 0 || height <= 0 || (long)width * height > MaxPixels) throw new InvoiceFormatException("The TIFF page has no usable size.");
            var pixels = new int[width * height];
            if (!tiff.ReadRGBAImageOriented(width, height, pixels, Orientation.TOPLEFT)) throw new InvoiceFormatException("The TIFF page cannot be read.");
            pages.Add(ToPng(pixels, width, height));
        } while (pages.Count < MaxPages && tiff.ReadDirectory());
        return pages;
    }

    private static byte[] ToPng(int[] pixels, int width, int height)
    {
        // Averaging blocks of whole pixels keeps the thin strokes of black and white scans.
        var step = (Math.Max(width, height) + MaxSide - 1) / MaxSide;
        int w = width / step, h = height / step;
        var rows = new byte[h * (w + 1)]; // each row starts with filter type 0
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var sum = 0;
                for (var dy = 0; dy < step; dy++)
                {
                    for (var dx = 0; dx < step; dx++)
                    {
                        var p = pixels[(y * step + dy) * width + x * step + dx];
                        sum += (299 * Tiff.GetR(p) + 587 * Tiff.GetG(p) + 114 * Tiff.GetB(p)) / 1000;
                    }
                }
                rows[y * (w + 1) + 1 + x] = (byte)(sum / (step * step));
            }
        }

        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, w);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), h);
        header[8] = 8; // bits; color type 0 is grayscale
        Chunk(png, "IHDR"u8, header);
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(rows);
        Chunk(png, "IDAT"u8, packed.ToArray());
        Chunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static void Chunk(MemoryStream png, ReadOnlySpan<byte> type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        byte[] body = [.. type, .. data];
        png.Write(body);
        var crc = 0xFFFFFFFFu;
        foreach (var b in body)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
        png.Write(number);
    }
}
