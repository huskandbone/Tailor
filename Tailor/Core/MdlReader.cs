// Tailor 0.4.2 - many models one after another, without the game feeling it. A look through thousands of mods used to read every model whole, twice over
// in memory: 50 GB of it, and the game waits each time that's cleaned up. Here it's one file at a time into the same room: first its names and parts,
// then only what's asked for.
using System;
using System.IO;
using System.Security.Cryptography;

namespace Tailor.Core;

public sealed class MdlReader : IDisposable
{
    byte[] _head = new byte[1 << 16], _data = Array.Empty<byte>(); FileStream? _f; int _end; long _length;
    public MdlFile Model { get; private set; } = null!;
    public long Length => _length;

    /// <summary>Opens a file and reads its names and parts. It's good until the next one is opened.</summary>
    public MdlFile Open(string file)
    {
        Close(); var f = _f = new FileStream(file, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.ReadWrite | FileShare.Delete, BufferSize = 0 }); _length = f.Length;
        if (_length < 0x44) throw new MdlException("file too short"); f.ReadExactly(_head, 0, 0x44); long end = MdlFile.HeadLength(_head); if (end > _length) throw new MdlException("the file ends in its header");
        if (_length > int.MaxValue) throw new MdlException("the file is too big"); if (_head.Length < end) Array.Resize(ref _head, (int)Math.Max(end, 2L * _head.Length)); f.ReadExactly(_head, 0x44, (int)end - 0x44); _end = (int)end;
        Model = MdlFile.ReadHead(_head, _length); int n = (int)(_length - end); if (_data.Length < n) _data = GC.AllocateUninitializedArray<byte>(Math.Max(n, (int)Math.Min(2L * _data.Length, 64 << 20))); Model.Borrow(_data, n); return Model;
    }

    /// <summary>Reads one mesh's corners and where its points are.</summary>
    public void Points(int mesh)
    {
        foreach (var (at, length) in Model.Where(mesh, VUsage.Position)) { if (at < 0 || at + length > _length - _end) throw new MdlException("points outside the file"); _f!.Position = _end + at; _f.ReadExactly(_data, (int)at, (int)length); }
    }

    /// <summary>Reads all the rest, and says what the whole file is (as BackupStore.Sha).</summary>
    public string All()
    {
        _f!.Position = _end; int n = (int)(_length - _end); _f.ReadExactly(_data, 0, n); using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA1); h.AppendData(_head, 0, _end); h.AppendData(_data, 0, n); Span<byte> sha = stackalloc byte[20]; h.GetHashAndReset(sha); return Convert.ToHexString(sha);
    }

    void Close() { _f?.Dispose(); _f = null; }
    public void Dispose() => Close();
}
