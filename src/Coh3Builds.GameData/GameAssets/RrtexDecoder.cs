using System.IO.Compression;
using System.Text;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;

namespace Coh3Builds.GameData.GameAssets;

/// <summary>
/// Decodes a CoH3 .rrtex texture (Relic "chunky" file) into RGBA pixels. Layout, as found in
/// UI.sga's unit icons (TMAN version 6) and in cohstats/coh3-image-extractor (MIT):
/// TMAN = 7 ints (version, width, height, depth, ?, compression, mip count) + 1 byte, then
/// per mip: an int, the chunk count, and (uncompressed, compressed) size pairs; TDAT = an int
/// followed by those zlib chunks back to back. The chunks concatenate to a 16-byte mip header
/// (mip, width, height, byte size) and the block-compressed pixels of mip 0.
/// </summary>
public static class RrtexDecoder
{
    public sealed record Image(int Width, int Height, byte[] Rgba);

    public static Image Decode(byte[] rrtex)
    {
        var tman = DataChunk(rrtex, "DATATMAN");
        var tdat = DataChunk(rrtex, "DATATDAT");

        var width = BitConverter.ToInt32(tman, 4);
        var height = BitConverter.ToInt32(tman, 8);
        var compression = BitConverter.ToInt32(tman, 20);
        var format = compression switch
        {
            28 => CompressionFormat.Bc7,
            22 => CompressionFormat.Bc3,
            18 or 19 => CompressionFormat.Bc1WithAlpha,
            _ => throw new InvalidDataException($"Unsupported rrtex compression {compression}."),
        };

        // After the 7 header ints and 1 byte: int (always 1 so far), chunk count, size pairs.
        var pos = 7 * 4 + 1 + 4;
        var chunkCount = BitConverter.ToInt32(tman, pos);
        pos += 4;
        var pixels = new MemoryStream();
        var dataPos = 4;
        for (var i = 0; i < chunkCount; i++)
        {
            var compressed = BitConverter.ToInt32(tman, pos + 4);
            pos += 8;
            using var zlib = new ZLibStream(new MemoryStream(tdat, dataPos, compressed), CompressionMode.Decompress);
            zlib.CopyTo(pixels);
            dataPos += compressed;
        }

        var data = pixels.ToArray();
        var mipBytes = BitConverter.ToInt32(data, 12);
        var blocks = data.AsSpan(16, Math.Min(mipBytes, data.Length - 16)).ToArray();
        var colors = new BcDecoder().DecodeRaw(blocks, width, height, format);

        var rgba = new byte[width * height * 4];
        for (var i = 0; i < colors.Length; i++)
        {
            rgba[i * 4] = colors[i].r;
            rgba[i * 4 + 1] = colors[i].g;
            rgba[i * 4 + 2] = colors[i].b;
            rgba[i * 4 + 3] = colors[i].a;
        }
        return new Image(width, height, rgba);
    }

    // A chunky data chunk: "DATA" + 4-char id, then version, size and name length (ints), name, payload.
    private static byte[] DataChunk(byte[] file, string id)
    {
        var start = file.AsSpan().IndexOf(Encoding.ASCII.GetBytes(id));
        if (start < 0)
            throw new InvalidDataException($"rrtex has no {id} chunk.");
        var size = BitConverter.ToInt32(file, start + 12);
        var nameLength = BitConverter.ToInt32(file, start + 16);
        return file.AsSpan(start + 20 + nameLength, size).ToArray();
    }
}
