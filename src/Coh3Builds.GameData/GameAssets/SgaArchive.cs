using System.IO.Compression;
using System.Text;

namespace Coh3Builds.GameData.GameAssets;

/// <summary>
/// Read-only reader for the game's .sga archives (Essence engine, e.g. anvil/archives/UI.sga
/// in the local CoH3 install). Only the table of contents and single-file extraction — never
/// writes anything. The header/TOC layout is ported from AOEMods.Essence's ArchiveReader
/// (MIT, github.com/aoemods/AOEMods.Essence); the NuGet package itself is not referenced
/// because 0.6.0 drags in ImageSharp 1.x and fails to decode CoH3's newer textures.
/// </summary>
public sealed class SgaArchive : IDisposable
{
    private readonly FileStream _stream;
    private readonly BinaryReader _reader;
    private readonly ulong _dataOffset;
    private readonly Dictionary<string, FileEntry> _files = new(StringComparer.OrdinalIgnoreCase);

    private enum StorageType : byte { Store, StreamCompress, BufferCompress, StreamCompressBrotli, BufferCompressBrotli }

    private sealed record FileEntry(ulong DataOffset, uint CompressedLength, uint UncompressedLength, StorageType Storage);

    private sealed record FolderEntry(uint NameOffset, uint FolderStart, uint FolderEnd, uint FileStart, uint FileEnd);

    public SgaArchive(string path)
    {
        _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        _reader = new BinaryReader(_stream, Encoding.UTF8, leaveOpen: true);

        // Header: magic(8) version(2) product(2) niceName(64 UTF-16 chars), then offsets.
        _stream.Position = 8 + 2 + 2 + 128;
        var blobOffset = _reader.ReadUInt64();
        _reader.ReadUInt32();            // header blob length
        _dataOffset = _reader.ReadUInt64();
        _reader.ReadUInt64();            // data blob length

        _stream.Position = (long)blobOffset;
        var tocOffset = _reader.ReadUInt32();
        var tocCount = _reader.ReadUInt32();
        var folderOffset = _reader.ReadUInt32();
        var folderCount = _reader.ReadUInt32();
        var fileOffset = _reader.ReadUInt32();
        var fileCount = _reader.ReadUInt32();
        var stringOffset = _reader.ReadUInt32();

        var tocRoots = new List<uint>();
        _stream.Position = (long)(blobOffset + tocOffset);
        for (var i = 0; i < tocCount; i++)
        {
            _stream.Position += 64 + 64 + 4 * 4; // alias, name, folder/file start-end
            tocRoots.Add(_reader.ReadUInt32()); // root folder index
        }

        var folders = new FolderEntry[folderCount];
        _stream.Position = (long)(blobOffset + folderOffset);
        for (var i = 0; i < folderCount; i++)
            folders[i] = new FolderEntry(_reader.ReadUInt32(), _reader.ReadUInt32(), _reader.ReadUInt32(), _reader.ReadUInt32(), _reader.ReadUInt32());

        var files = new (uint NameOffset, FileEntry Entry)[fileCount];
        _stream.Position = (long)(blobOffset + fileOffset);
        for (var i = 0; i < fileCount; i++)
        {
            var nameOffset = _reader.ReadUInt32();
            _reader.ReadUInt32();        // hash offset
            var dataOffset = _reader.ReadUInt64();
            var compressed = _reader.ReadUInt32();
            var uncompressed = _reader.ReadUInt32();
            _reader.ReadByte();          // verification type
            var storage = (StorageType)_reader.ReadByte();
            _reader.ReadUInt32();        // crc
            files[i] = (nameOffset, new FileEntry(dataOffset, compressed, uncompressed, storage));
        }

        string NameAt(uint offset)
        {
            _stream.Position = (long)(blobOffset + stringOffset + offset);
            var bytes = new List<byte>();
            for (int b; (b = _stream.ReadByte()) > 0;)
                bytes.Add((byte)b);
            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        // Folder names are full paths ("ui\icons\races"); the TOC root's own name is empty.
        void Walk(FolderEntry folder, string path)
        {
            for (var i = folder.FolderStart; i < folder.FolderEnd; i++)
            {
                var child = folders[i];
                var name = NameAt(child.NameOffset).Replace('\\', '/');
                Walk(child, name.Length > 0 ? name : path);
            }
            for (var i = folder.FileStart; i < folder.FileEnd; i++)
            {
                var name = NameAt(files[i].NameOffset);
                _files[path.Length > 0 ? $"{path}/{name}" : name] = files[i].Entry;
            }
        }

        foreach (var root in tocRoots)
            Walk(folders[root], "");
    }

    public IEnumerable<string> Paths => _files.Keys;

    public bool Contains(string path) => _files.ContainsKey(path);

    /// <summary>The file's bytes, decompressed. Null when the path is not in the archive.</summary>
    public byte[]? Read(string path)
    {
        if (!_files.TryGetValue(path, out var entry))
            return null;

        _stream.Position = (long)(_dataOffset + entry.DataOffset);
        var raw = _reader.ReadBytes((int)entry.CompressedLength);
        switch (entry.Storage)
        {
            case StorageType.Store:
                return raw;
            case StorageType.StreamCompress or StorageType.BufferCompress:
            {
                using var zlib = new ZLibStream(new MemoryStream(raw), CompressionMode.Decompress);
                return ReadAll(zlib, entry.UncompressedLength);
            }
            case StorageType.StreamCompressBrotli or StorageType.BufferCompressBrotli:
            {
                using var brotli = new BrotliStream(new MemoryStream(raw), CompressionMode.Decompress);
                return ReadAll(brotli, entry.UncompressedLength);
            }
            default:
                throw new InvalidDataException($"Unknown SGA storage type {entry.Storage} for '{path}'.");
        }
    }

    private static byte[] ReadAll(Stream stream, uint expectedLength)
    {
        var output = new MemoryStream((int)expectedLength);
        stream.CopyTo(output);
        return output.ToArray();
    }

    public void Dispose()
    {
        _reader.Dispose();
        _stream.Dispose();
    }
}
