// Tailor - the game's skeleton files (.sklb): SE's header ("blks"), the animation layers ("hpla"), then a Havok tagfile
// with the bones. 0.1.18: a hairstyle's own skeleton (the j_ex_hNNNN bones its physics swings) is written here - a new
// one, or the hair's existing one with bones added. Header layout as in ironworks (ackwell) and Penumbra's SklbFile.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Tailor.Core;

public sealed class SklbLayer
{
    public uint Id;
    public List<short> Bones = new();
}

public sealed class SklbFile
{
    public const uint V1100 = 0x31313030, V1110 = 0x31313130, V1200 = 0x31323030, V1300 = 0x31333030, V1301 = 0x31333031;
    public uint Version;
    public byte[] RawHeader = Array.Empty<byte>();   // magic to the layers, as in the file
    public List<SklbLayer> Layers = new();
    public byte[] Havok = Array.Empty<byte>();
    int _layerOff, _havokOff;
    byte[] _layerRaw = Array.Empty<byte>();          // the layer section as read (written back when the layers didn't change)
    string _layersAsRead = "";

    public bool NewHeader => Version is V1300 or V1301;
    /// <summary>The bone (in this skeleton) that joins it onto the body's skeleton: -1 for the body's own.</summary>
    public short ConnectBone
    {
        get => NewHeader && RawHeader.Length >= 0x12 ? BitConverter.ToInt16(RawHeader, 0x10) : (short)-1;
        set { if (NewHeader && RawHeader.Length >= 0x12) BitConverter.TryWriteBytes(RawHeader.AsSpan(0x10), value); }
    }
    /// <summary>The character the skeleton is for (1801 for Viera F...).</summary>
    public uint CharacterId
    {
        get => RawHeader.Length >= (NewHeader ? 0x18 : 0x10) ? BitConverter.ToUInt32(RawHeader, NewHeader ? 0x14 : 0x0C) : 0;
        set { if (RawHeader.Length >= (NewHeader ? 0x18 : 0x10)) BitConverter.TryWriteBytes(RawHeader.AsSpan(NewHeader ? 0x14 : 0x0C), value); }
    }

    public static bool IsSklb(ReadOnlySpan<byte> d) => d.Length >= 16 && d[0] == (byte)'b' && d[1] == (byte)'l' && d[2] == (byte)'k' && d[3] == (byte)'s';

    public static SklbFile Read(byte[] d)
    {
        if (!IsSklb(d)) throw new InvalidDataException("Not a skeleton file (.sklb).");
        var f = new SklbFile { Version = BitConverter.ToUInt32(d, 4) };
        if (f.NewHeader)
        {
            f._layerOff = (int)BitConverter.ToUInt32(d, 8);
            f._havokOff = (int)BitConverter.ToUInt32(d, 12);
        }
        else if (f.Version is V1100 or V1110 or V1200)
        {
            f._layerOff = BitConverter.ToUInt16(d, 8);
            f._havokOff = BitConverter.ToUInt16(d, 10);
        }
        else throw new InvalidDataException($"Unknown skeleton file version 0x{f.Version:X8}.");
        if (f._layerOff < 12 || f._layerOff > f._havokOff || f._havokOff > d.Length) throw new InvalidDataException("Bad offsets in the skeleton file.");
        f.RawHeader = d.AsSpan(0, f._layerOff).ToArray();
        f._layerRaw = d.AsSpan(f._layerOff, f._havokOff - f._layerOff).ToArray();
        f.Havok = d.AsSpan(f._havokOff).ToArray();
        f.ReadLayers();
        f._layersAsRead = f.LayerKey();
        return f;
    }

    void ReadLayers()
    {
        var d = _layerRaw;
        if (d.Length < 6 || d[0] != (byte)'h' || d[1] != (byte)'p' || d[2] != (byte)'l' || d[3] != (byte)'a') return;
        int n = BitConverter.ToUInt16(d, 4);
        for (int i = 0; i < n; i++)
        {
            if (6 + 2 * i + 2 > d.Length) throw new InvalidDataException("Bad animation layers in the skeleton file.");
            int o = BitConverter.ToUInt16(d, 6 + 2 * i);
            if (o + 6 > d.Length) throw new InvalidDataException("Bad animation layers in the skeleton file.");
            var l = new SklbLayer { Id = BitConverter.ToUInt32(d, o) };
            int c = BitConverter.ToUInt16(d, o + 4);
            if (o + 6 + 2 * c > d.Length) throw new InvalidDataException("Bad animation layers in the skeleton file.");
            for (int k = 0; k < c; k++) l.Bones.Add(BitConverter.ToInt16(d, o + 6 + 2 * k));
            Layers.Add(l);
        }
    }

    string LayerKey() => string.Join(";", Layers.Select(l => l.Id + ":" + string.Join(",", l.Bones)));

    byte[] LayerBytes()
    {
        if (LayerKey() == _layersAsRead && _layerRaw.Length > 0) return _layerRaw;
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(Encoding.ASCII.GetBytes("hpla"));
        w.Write((ushort)Layers.Count);
        int at = 6 + 2 * Layers.Count;
        foreach (var l in Layers) { w.Write((ushort)at); at += 6 + 2 * l.Bones.Count; }
        foreach (var l in Layers)
        {
            w.Write(l.Id);
            w.Write((ushort)l.Bones.Count);
            foreach (var b in l.Bones) w.Write(b);
        }
        while (ms.Length % 4 != 0) w.Write((byte)0);
        return ms.ToArray();
    }

    public byte[] Write()
    {
        var layers = LayerBytes();
        var head = (byte[])RawHeader.Clone();
        int layerOff = head.Length, havokOff = head.Length + layers.Length;
        if (NewHeader)
        {
            BitConverter.TryWriteBytes(head.AsSpan(8), (uint)layerOff);
            BitConverter.TryWriteBytes(head.AsSpan(12), (uint)havokOff);
        }
        else
        {
            if (havokOff > ushort.MaxValue) throw new InvalidDataException("The skeleton header is too big for this file version.");
            BitConverter.TryWriteBytes(head.AsSpan(8), (ushort)layerOff);
            BitConverter.TryWriteBytes(head.AsSpan(10), (ushort)havokOff);
        }
        var res = new byte[havokOff + Havok.Length];
        head.CopyTo(res, 0);
        layers.CopyTo(res, layerOff);
        Havok.CopyTo(res, havokOff);
        return res;
    }
}

/// <summary>One bone: its name, parent (index, -1 for a root) and rest pose relative to the parent.</summary>
public sealed class SkelBone
{
    public string Name = "";
    public int Parent = -1;
    public Vector3 T;
    public Quaternion R = Quaternion.Identity;
    public Vector3 S = Vector3.One;
    public Matrix4x4 Local => Matrix4x4.CreateScale(S) * Matrix4x4.CreateFromQuaternion(R) * Matrix4x4.CreateTranslation(T);
}

/// <summary>The bones of the skeleton in a Havok tagfile (an hkaAnimationContainer's first hkaSkeleton).</summary>
public static class HkSkeleton
{
    public static HkObj? Find(HkTagFile f) => (f.Variant("hkaAnimationContainer")?["skeletons"] as Array)?.Cast<HkObj?>().FirstOrDefault();

    public static List<SkelBone> Bones(HkTagFile f)
    {
        var sk = Find(f) ?? throw new InvalidDataException("No skeleton in this file.");
        return Bones(sk);
    }

    public static List<SkelBone> Bones(HkObj sk)
    {
        var bones = sk["bones"] as Array ?? Array.Empty<HkObj>();
        var par = sk["parentIndices"] as long[] ?? Array.Empty<long>();
        var pose = sk["referencePose"] as float[][] ?? Array.Empty<float[]>();
        var res = new List<SkelBone>();
        for (int i = 0; i < bones.Length; i++)
        {
            var b = new SkelBone { Name = (bones.GetValue(i) as HkObj)?["name"] as string ?? "", Parent = i < par.Length ? (int)par[i] : -1 };
            if (i < pose.Length && pose[i].Length >= 12)
            {
                var q = pose[i];
                b.T = new Vector3(q[0], q[1], q[2]);
                b.R = new Quaternion(q[4], q[5], q[6], q[7]);
                b.S = new Vector3(q[8], q[9], q[10]);
            }
            res.Add(b);
        }
        return res;
    }

    static float[] Pose(SkelBone b) => new[] { b.T.X, b.T.Y, b.T.Z, 1f, b.R.X, b.R.Y, b.R.Z, b.R.W, b.S.X, b.S.Y, b.S.Z, 0f };

    /// <summary>Sets a skeleton object's bones (names, parents, rest poses). Bones already there keep their own entries
    /// (lockTranslation...), new ones get a plain hkaBone.</summary>
    public static void SetBones(HkTagFile f, HkObj sk, IReadOnlyList<SkelBone> bones)
    {
        var old = sk["bones"] as Array;
        var boneType = f.Type("hkaBone");
        var arr = new HkObj[bones.Count];
        for (int i = 0; i < bones.Count; i++)
        {
            var o = old != null && i < old.Length && old.GetValue(i) is HkObj ob && ob["name"] as string == bones[i].Name ? ob : new HkObj(boneType);
            o["name"] = bones[i].Name;
            arr[i] = o;
        }
        sk["bones"] = arr;
        sk["parentIndices"] = bones.Select(b => (long)b.Parent).ToArray();
        sk["referencePose"] = bones.Select(Pose).ToArray();
    }

    /// <summary>The file with the skeleton's bones replaced (every other object kept, e.g. to add bones to the end).</summary>
    public static byte[] Rewrite(HkTagFile f, IReadOnlyList<SkelBone> bones)
    {
        var sk = Find(f) ?? throw new InvalidDataException("No skeleton in this file.");
        SetBones(f, sk, bones);
        return f.Write(f.Remembered());
    }

    /// <summary>A file holding just this skeleton (root -> animation container -> skeleton), declaring the template's types.</summary>
    public static byte[] Fresh(HkTagFile template, string name, IReadOnlyList<SkelBone> bones)
    {
        var sk = new HkObj(template.Type("hkaSkeleton")) { ["name"] = name };
        SetBones(template, sk, bones);
        var cont = new HkObj(template.Type("hkaAnimationContainer")) { ["skeletons"] = new[] { sk } };
        var nvType = template.Find("hkRootLevelContainerNamedVariant") ?? template.Type("hkRootLevelContainer::NamedVariant");
        var nv = new HkObj(nvType) { ["name"] = "hkaAnimationContainer", ["className"] = "hkaAnimationContainer", ["variant"] = cont };
        var root = new HkObj(template.Type("hkRootLevelContainer")) { ["namedVariants"] = new[] { nv } };
        return template.Write(new List<HkObj> { root, cont, sk });
    }

    /// <summary>Every bone's rest pose in the skeleton's own space (root first).</summary>
    public static Matrix4x4[] ModelSpace(IReadOnlyList<SkelBone> bones)
    {
        var res = new Matrix4x4[bones.Count];
        var done = new bool[bones.Count];
        Matrix4x4 Get(int i, int depth)
        {
            if (done[i]) return res[i];
            var m = bones[i].Local;
            int p = bones[i].Parent;
            if (p >= 0 && p < bones.Count && p != i && depth < 512) m *= Get(p, depth + 1);
            res[i] = m; done[i] = true;
            return m;
        }
        for (int i = 0; i < bones.Count; i++) Get(i, 0);
        return res;
    }
}
