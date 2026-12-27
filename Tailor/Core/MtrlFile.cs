// Tailor 0.2.4 - a material file (.mtrl), as far as merging pieces needs: its texture paths, read and changed (the string
// table is built again; everything else is kept as it was).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Tailor.Core;

public sealed class MtrlFile
{
    uint _version;
    byte[] _add = Array.Empty<byte>(), _dataset = Array.Empty<byte>(), _rest = Array.Empty<byte>();
    readonly List<(string path, ushort flags)> _tex = new();
    readonly List<(string name, ushort index)> _uv = new(), _cs = new();
    string _shader = "";

    public IReadOnlyList<string> Textures => _tex.Select(t => t.path).ToList();
    public string Shader => _shader;

    public static MtrlFile Read(byte[] b)
    {
        if (b.Length < 16) throw new InvalidDataException("material file too short");
        var m = new MtrlFile();
        var r = new BinaryReader(new MemoryStream(b));
        m._version = r.ReadUInt32();
        r.ReadUInt16();                                   // file size (low 16 bits; written again)
        ushort dataset = r.ReadUInt16(), strtab = r.ReadUInt16(), shpk = r.ReadUInt16();
        byte ntex = r.ReadByte(), nuv = r.ReadByte(), ncs = r.ReadByte(), add = r.ReadByte();
        var tex = new (ushort off, ushort flags)[ntex];
        for (int i = 0; i < ntex; i++) tex[i] = (r.ReadUInt16(), r.ReadUInt16());
        var uv = new (ushort off, ushort idx)[nuv];
        for (int i = 0; i < nuv; i++) uv[i] = (r.ReadUInt16(), r.ReadUInt16());
        var cs = new (ushort off, ushort idx)[ncs];
        for (int i = 0; i < ncs; i++) cs[i] = (r.ReadUInt16(), r.ReadUInt16());
        var tab = r.ReadBytes(strtab);
        if (tab.Length != strtab) throw new InvalidDataException("material string table runs past the file");
        string Str(int off)
        {
            if (off >= tab.Length) throw new InvalidDataException("a material name points past its string table");
            int e = Array.IndexOf(tab, (byte)0, off);
            return Encoding.UTF8.GetString(tab, off, (e < 0 ? tab.Length : e) - off);
        }
        foreach (var (off, flags) in tex) m._tex.Add((Str(off), flags));
        foreach (var (off, idx) in uv) m._uv.Add((Str(off), idx));
        foreach (var (off, idx) in cs) m._cs.Add((Str(off), idx));
        m._shader = Str(shpk);
        m._add = r.ReadBytes(add);
        m._dataset = r.ReadBytes(dataset);
        m._rest = r.ReadBytes((int)(b.Length - r.BaseStream.Position));
        return m;
    }

    /// <summary>0.3.0: the texture this material gives a sampler (by its number), told by what its name says when the file doesn't list it; "": none.</summary>
    public string TextureOf(uint sampler)
    {
        if (_rest.Length >= 12)
        {
            int at = 12 + 8 * BitConverter.ToUInt16(_rest, 2) + 8 * BitConverter.ToUInt16(_rest, 4), n = BitConverter.ToUInt16(_rest, 6);
            for (int i = 0; i < n && at + 12 * i + 12 <= _rest.Length; i++) if (BitConverter.ToUInt32(_rest, at + 12 * i) == sampler && _rest[at + 12 * i + 8] is var t && t < _tex.Count) return _tex[t].path;
        }
        var role = sampler switch { 0x0C5EC1F1 => TexRole.Bump, 0x8A4E82B6 => TexRole.Mask, 0x115306BE => TexRole.Colour, _ => TexRole.Other };
        return role == TexRole.Other ? "" : _tex.Select(t => t.path).FirstOrDefault(p => TexRoles.RoleOf(new[] { p }, p) == role) ?? "";
    }

    /// <summary>Changes texture paths (old -> new; the ones not listed stay).</summary>
    public void Retexture(IReadOnlyDictionary<string, string> map)
    {
        for (int i = 0; i < _tex.Count; i++)
            if (map.TryGetValue(_tex[i].path, out var to)) _tex[i] = (to, _tex[i].flags);
    }

    public byte[] Write()
    {
        var tab = new List<byte>();
        ushort Add(string s) { int o = tab.Count; tab.AddRange(Encoding.UTF8.GetBytes(s)); tab.Add(0); return (ushort)o; }
        var texOff = _tex.Select(t => Add(t.path)).ToList();
        var uvOff = _uv.Select(t => Add(t.name)).ToList();
        var csOff = _cs.Select(t => Add(t.name)).ToList();
        ushort shpk = Add(_shader);
        while (tab.Count % 4 != 0) tab.Add(0);
        if (tab.Count > ushort.MaxValue) throw new InvalidDataException("material names too long");
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(_version); w.Write((ushort)0); w.Write((ushort)_dataset.Length); w.Write((ushort)tab.Count); w.Write(shpk);
        w.Write((byte)_tex.Count); w.Write((byte)_uv.Count); w.Write((byte)_cs.Count); w.Write((byte)_add.Length);
        for (int i = 0; i < _tex.Count; i++) { w.Write(texOff[i]); w.Write(_tex[i].flags); }
        for (int i = 0; i < _uv.Count; i++) { w.Write(uvOff[i]); w.Write(_uv[i].index); }
        for (int i = 0; i < _cs.Count; i++) { w.Write(csOff[i]); w.Write(_cs[i].index); }
        w.Write(tab.ToArray()); w.Write(_add); w.Write(_dataset); w.Write(_rest);
        var bytes = ms.ToArray();
        BitConverter.TryWriteBytes(bytes.AsSpan(4), (ushort)(bytes.Length & 0xFFFF));
        return bytes;
    }
}
