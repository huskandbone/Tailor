// Tailor - physics files (.phyb), read and written whole. 0.1.18: a hairstyle's physics file is written for the hair
// bones Tailor adds (a new one, or the hair's own with the new locks added). Layout as in Penumbra.GameData (PhybFile,
// PhybStructs); everything Tailor doesn't build itself is carried over byte for byte.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Tailor.Core;

public sealed class PhybNodeDoc
{
    public string Bone = "";
    public byte[]? RawName;                                 // the name's 32 bytes as read (tools leave junk after the end)
    public float Radius, Attract, Wind, Gravity, ConeMax;
    public Vector3 ConeAxis = Vector3.UnitX, PlaneNormal;
    public uint CollisionFlag, ContinuousFlag;
}

public sealed class PhybChainDoc
{
    public float Dampening, MaxSpeed = 4f, Friction, CollisionDampening, Repulsion = 1f;
    public Vector3 LastBoneOffset;
    public uint Type;                                       // 0 spheres, 1 capsules
    public List<PhybColl> Collisions = new();
    public List<PhybNodeDoc> Nodes = new();
}

/// <summary>A collision shape a simulator or chain uses, by name: type 0 both sides, 1 outside, 2 inside.</summary>
public sealed class PhybColl
{
    public string Name = "";
    public uint Type = 1;
    public byte[]? RawName;
    public PhybColl() { }
    public PhybColl(string name, uint type) { Name = name; Type = type; }
}

public sealed class PhybSimDoc
{
    public Vector3 Gravity = new(0, -9.8f, 0), Wind;
    public short ConstraintLoop = 2, CollisionLoop = 1;
    public byte Flags = 0x13, Group;
    public ushort Pad = 0xCCCC;
    public List<PhybColl> Collisions = new();
    public List<PhybColl> CollisionConnectors = new();
    public List<PhybChainDoc> Chains = new();
    public List<byte[]> Connectors = new(), Attracts = new(), Pins = new(), Springs = new(), PostAlignments = new();

    /// <summary>An attract (52 bytes): pulls a chain's node towards a spot on a bone.</summary>
    public static byte[] Attract(string bone, Vector3 offset, short chain, short node, float stiffness)
    {
        var b = new byte[52];
        PhybDoc.Name(b, 0, bone);
        PhybDoc.V3(b, 32, offset);
        BitConverter.TryWriteBytes(b.AsSpan(44), chain);
        BitConverter.TryWriteBytes(b.AsSpan(46), node);
        BitConverter.TryWriteBytes(b.AsSpan(48), stiffness);
        return b;
    }

    /// <summary>A spring (16 bytes) between two chains' nodes.</summary>
    public static byte[] Spring(short chain1, short chain2, short node1, short node2, float stretch, float compress)
    {
        var b = new byte[16];
        BitConverter.TryWriteBytes(b.AsSpan(0), chain1);
        BitConverter.TryWriteBytes(b.AsSpan(2), chain2);
        BitConverter.TryWriteBytes(b.AsSpan(4), node1);
        BitConverter.TryWriteBytes(b.AsSpan(6), node2);
        BitConverter.TryWriteBytes(b.AsSpan(8), stretch);
        BitConverter.TryWriteBytes(b.AsSpan(12), compress);
        return b;
    }
}

public sealed class PhybDoc
{
    public const int CapsuleSize = 124, EllipsoidSize = 116, NormalPlaneSize = 92, ThreePointSize = 168, SphereSize = 80;
    const int SimHeader = 72, ChainHeader = 48, CollData = 36, NodeSize = 84;
    const int ConnectorSize = 32, AttractSize = 52, PinSize = 48, SpringSize = 16, PostSize = 36;
    const uint ExtPost = 0x4B434150u, ExtPre = 0x42485045u;   // "PACK", "EPHB"

    public uint Version = 0x01000001, DataType;
    public List<byte[]> Capsules = new(), Ellipsoids = new(), NormalPlanes = new(), ThreePointPlanes = new(), Spheres = new();
    public List<PhybSimDoc> Sims = new();
    public byte[]? Extended;                                // the 7.x extended block's table, if any

    // ------------------------------------------------------------------ small helpers
    internal static string Str(byte[] d, int p)
    {
        int n = Array.IndexOf(d, (byte)0, p, 32);
        return Encoding.ASCII.GetString(d, p, (n < 0 ? p + 32 : n) - p);
    }
    internal static void Name(byte[] b, int p, string s, byte[]? raw = null)
    {
        if (raw != null && raw.Length == 32 && Str(raw, 0) == s) { raw.CopyTo(b, p); return; }
        var a = Encoding.ASCII.GetBytes(s);
        if (a.Length > 31) throw new InvalidDataException($"The name \"{s}\" is too long for a physics file (31 letters at most).");
        a.CopyTo(b, p);
    }
    internal static void V3(byte[] b, int p, Vector3 v)
    {
        BitConverter.TryWriteBytes(b.AsSpan(p), v.X);
        BitConverter.TryWriteBytes(b.AsSpan(p + 4), v.Y);
        BitConverter.TryWriteBytes(b.AsSpan(p + 8), v.Z);
    }
    static Vector3 RV3(byte[] d, int p) => new(BitConverter.ToSingle(d, p), BitConverter.ToSingle(d, p + 4), BitConverter.ToSingle(d, p + 8));
    static void Need(byte[] d, long p, long n) { if (p < 0 || n < 0 || p + n > d.Length) throw new InvalidDataException("The physics file ends early."); }

    /// <summary>The names of every collision shape in the file.</summary>
    public IEnumerable<string> ShapeNames() =>
        Capsules.Concat(Ellipsoids).Concat(NormalPlanes).Concat(ThreePointPlanes).Concat(Spheres).Select(b => Str(b, 0));

    public static byte[] Capsule(string name, string startBone, string endBone, Vector3 startOffset, Vector3 endOffset, float radius)
    {
        var b = new byte[CapsuleSize];
        Name(b, 0, name); Name(b, 32, startBone); Name(b, 64, endBone);
        V3(b, 96, startOffset); V3(b, 108, endOffset);
        BitConverter.TryWriteBytes(b.AsSpan(120), radius);
        return b;
    }

    public static byte[] Sphere(string name, string bone, Vector3 offset, float radius)
    {
        var b = new byte[SphereSize];
        Name(b, 0, name); Name(b, 32, bone);
        V3(b, 64, offset);
        BitConverter.TryWriteBytes(b.AsSpan(76), radius);
        return b;
    }

    /// <summary>The bones a shape hangs on (capsules: both ends).</summary>
    public IEnumerable<string> ShapeBones()
    {
        foreach (var c in Capsules) { yield return Str(c, 32); yield return Str(c, 64); }
        foreach (var e in Ellipsoids) yield return Str(e, 32);
        foreach (var n in NormalPlanes) yield return Str(n, 32);
        foreach (var t in ThreePointPlanes) yield return Str(t, 32);
        foreach (var s in Spheres) yield return Str(s, 32);
    }

    // ------------------------------------------------------------------ reading
    public static PhybDoc Read(byte[] d)
    {
        var f = new PhybDoc();
        Need(d, 0, 4);
        f.Version = BitConverter.ToUInt32(d, 0);
        if (f.Version == 0) return f;                           // an empty physics file
        Need(d, 0, 16);
        f.DataType = BitConverter.ToUInt32(d, 4);
        uint collOff = BitConverter.ToUInt32(d, 8), simOff = BitConverter.ToUInt32(d, 12);
        Need(d, collOff, (long)simOff - collOff);
        if (simOff > collOff)
        {
            Need(d, collOff, 8);
            int p = (int)collOff + 8;
            var counts = d.AsSpan((int)collOff, 5).ToArray();
            List<byte[]> Take(int n, int size)
            {
                var l = new List<byte[]>();
                for (int i = 0; i < n; i++) { Need(d, p, size); l.Add(d.AsSpan(p, size).ToArray()); p += size; }
                return l;
            }
            f.Capsules = Take(counts[0], CapsuleSize);
            f.Ellipsoids = Take(counts[1], EllipsoidSize);
            f.NormalPlanes = Take(counts[2], NormalPlaneSize);
            f.ThreePointPlanes = Take(counts[3], ThreePointSize);
            f.Spheres = Take(counts[4], SphereSize);
        }
        // the extended block at the end (7.x): "EPHB" ... "PACK" postamble
        long extStart = d.Length;
        if (d.Length >= simOff + 0x18 && BitConverter.ToUInt32(d, d.Length - 0x18) == ExtPost)
        {
            long total = (long)BitConverter.ToUInt64(d, d.Length - 0x08);
            long start = d.Length - total;
            // the size counts the zeros that line the block up on 8 bytes
            long pre = start;
            while (pre >= simOff && pre + 16 <= d.Length && pre < start + 8 && BitConverter.ToUInt32(d, (int)pre) != ExtPre) pre++;
            if (start >= simOff && pre + 16 <= d.Length && BitConverter.ToUInt32(d, (int)pre) == ExtPre)
            {
                long len = (long)BitConverter.ToUInt64(d, (int)pre + 8);
                Need(d, pre + 16, len);
                f.Extended = d.AsSpan((int)pre + 16, (int)len).ToArray();
                extStart = start;
            }
        }
        if (extStart - simOff < 4) return f;
        int sec = (int)simOff + 4;
        Need(d, simOff, 4);
        int nSim = (int)BitConverter.ToUInt32(d, (int)simOff);
        if (nSim > 255) throw new InvalidDataException($"{nSim} simulators - not a physics file?");
        int At(uint o) => o == 0xCCCCCCCCu ? sec : (int)(sec + o);
        var chainHeads = new List<(PhybChainDoc c, int collAt, int nodeAt, int nColl, int nNode)>();
        for (int s = 0; s < nSim; s++)
        {
            int hp = sec + s * SimHeader;
            Need(d, hp, SimHeader);
            var cnt = d.AsSpan(hp, 8).ToArray();
            var sim = new PhybSimDoc
            {
                Gravity = RV3(d, hp + 8), Wind = RV3(d, hp + 20),
                ConstraintLoop = BitConverter.ToInt16(d, hp + 32), CollisionLoop = BitConverter.ToInt16(d, hp + 34),
                Flags = d[hp + 36], Group = d[hp + 37], Pad = BitConverter.ToUInt16(d, hp + 38),
            };
            var offs = new uint[8];
            for (int i = 0; i < 8; i++) offs[i] = BitConverter.ToUInt32(d, hp + 40 + 4 * i);
            List<PhybColl> Colls(uint off, int n)
            {
                var l = new List<PhybColl>();
                int p = At(off);
                for (int i = 0; i < n; i++, p += CollData) { Need(d, p, CollData); l.Add(ReadColl(d, p)); }
                return l;
            }
            List<byte[]> Raw(uint off, int n, int size)
            {
                var l = new List<byte[]>();
                int p = At(off);
                for (int i = 0; i < n; i++, p += size) { Need(d, p, size); l.Add(d.AsSpan(p, size).ToArray()); }
                return l;
            }
            sim.Collisions = Colls(offs[0], cnt[0]);
            sim.CollisionConnectors = Colls(offs[1], cnt[1]);
            int cp = At(offs[2]);
            for (int c = 0; c < cnt[2]; c++, cp += ChainHeader)
            {
                Need(d, cp, ChainHeader);
                var ch = new PhybChainDoc
                {
                    Dampening = BitConverter.ToSingle(d, cp + 4), MaxSpeed = BitConverter.ToSingle(d, cp + 8),
                    Friction = BitConverter.ToSingle(d, cp + 12), CollisionDampening = BitConverter.ToSingle(d, cp + 16),
                    Repulsion = BitConverter.ToSingle(d, cp + 20), LastBoneOffset = RV3(d, cp + 24), Type = BitConverter.ToUInt32(d, cp + 36),
                };
                chainHeads.Add((ch, At(BitConverter.ToUInt32(d, cp + 40)), At(BitConverter.ToUInt32(d, cp + 44)), BitConverter.ToUInt16(d, cp), BitConverter.ToUInt16(d, cp + 2)));
                sim.Chains.Add(ch);
            }
            sim.Connectors = Raw(offs[3], cnt[3], ConnectorSize);
            sim.Attracts = Raw(offs[4], cnt[4], AttractSize);
            sim.Pins = Raw(offs[5], cnt[5], PinSize);
            sim.Springs = Raw(offs[6], cnt[6], SpringSize);
            sim.PostAlignments = Raw(offs[7], cnt[7], PostSize);
            f.Sims.Add(sim);
        }
        foreach (var (ch, collAt, nodeAt, nColl, nNode) in chainHeads)
        {
            int p = collAt;
            for (int i = 0; i < nColl; i++, p += CollData) { Need(d, p, CollData); ch.Collisions.Add(ReadColl(d, p)); }
            p = nodeAt;
            for (int i = 0; i < nNode; i++, p += NodeSize)
            {
                Need(d, p, NodeSize);
                ch.Nodes.Add(new PhybNodeDoc
                {
                    Bone = Str(d, p), RawName = d.AsSpan(p, 32).ToArray(), Radius = BitConverter.ToSingle(d, p + 32), Attract = BitConverter.ToSingle(d, p + 36),
                    Wind = BitConverter.ToSingle(d, p + 40), Gravity = BitConverter.ToSingle(d, p + 44), ConeMax = BitConverter.ToSingle(d, p + 48),
                    ConeAxis = RV3(d, p + 52), PlaneNormal = RV3(d, p + 64),
                    CollisionFlag = BitConverter.ToUInt32(d, p + 76), ContinuousFlag = BitConverter.ToUInt32(d, p + 80),
                });
            }
        }
        return f;
    }

    // ------------------------------------------------------------------ writing
    public byte[] Write()
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        if (Version == 0) { w.Write(0u); w.Write(0x0Cu); w.Write(0x0Cu); return ms.ToArray(); }
        foreach (var l in new[] { Capsules, Ellipsoids, NormalPlanes, ThreePointPlanes, Spheres })
            if (l.Count > 255) throw new InvalidDataException("Too many collision shapes for a physics file.");
        if (Sims.Count > 255) throw new InvalidDataException("Too many simulators for a physics file.");
        w.Write(Version);
        w.Write(DataType);
        w.Write(16u);                      // the collision shapes start right after the header
        w.Write(0u);                       // the simulators' offset, filled in below
        int shapes = Capsules.Count + Ellipsoids.Count + NormalPlanes.Count + ThreePointPlanes.Count + Spheres.Count;
        if (shapes > 0)
        {
            w.Write((byte)Capsules.Count); w.Write((byte)Ellipsoids.Count); w.Write((byte)NormalPlanes.Count);
            w.Write((byte)ThreePointPlanes.Count); w.Write((byte)Spheres.Count);
            w.Write((byte)0xCC); w.Write((byte)0xCC); w.Write((byte)0xCC);
            foreach (var (l, size) in new[] { (Capsules, CapsuleSize), (Ellipsoids, EllipsoidSize), (NormalPlanes, NormalPlaneSize), (ThreePointPlanes, ThreePointSize), (Spheres, SphereSize) })
                foreach (var b in l) { if (b.Length != size) throw new InvalidDataException("A collision shape has the wrong size."); w.Write(b); }
        }
        uint simOff = (uint)ms.Position;
        w.Write((uint)Sims.Count);
        long sec = ms.Position;
        var offs = new uint[Sims.Count, 8];
        ms.Position = sec + Sims.Count * SimHeader;
        uint Here() => (uint)(ms.Position - sec);
        void Colls(int slot, Func<PhybSimDoc, List<PhybColl>> pick)
        {
            for (int s = 0; s < Sims.Count; s++)
            {
                var l = pick(Sims[s]);
                offs[s, slot] = l.Count > 0 ? Here() : 0u;
                foreach (var c in l) WriteColl(w, c);
            }
        }
        Colls(0, s => s.Collisions);
        Colls(1, s => s.CollisionConnectors);
        long chainsAt = ms.Position;
        var chains = new List<PhybChainDoc>();
        for (int s = 0; s < Sims.Count; s++)
        {
            offs[s, 2] = Sims[s].Chains.Count > 0 ? Here() : 0u;
            foreach (var ch in Sims[s].Chains)
            {
                if (ch.Nodes.Count > ushort.MaxValue || ch.Collisions.Count > ushort.MaxValue) throw new InvalidDataException("A chain is too long.");
                w.Write((ushort)ch.Collisions.Count); w.Write((ushort)ch.Nodes.Count);
                w.Write(ch.Dampening); w.Write(ch.MaxSpeed); w.Write(ch.Friction); w.Write(ch.CollisionDampening); w.Write(ch.Repulsion);
                w.Write(ch.LastBoneOffset.X); w.Write(ch.LastBoneOffset.Y); w.Write(ch.LastBoneOffset.Z);
                w.Write(ch.Type);
                w.Write(0u); w.Write(0u);  // collision and node offsets, filled in below
                chains.Add(ch);
            }
        }
        void Raws(int slot, Func<PhybSimDoc, List<byte[]>> pick, int size, uint empty = 0u)
        {
            for (int s = 0; s < Sims.Count; s++)
            {
                var l = pick(Sims[s]);
                offs[s, slot] = l.Count > 0 ? Here() : empty;
                foreach (var b in l) { if (b.Length != size) throw new InvalidDataException("A physics entry has the wrong size."); w.Write(b); }
            }
        }
        Raws(3, s => s.Connectors, ConnectorSize);
        Raws(4, s => s.Attracts, AttractSize);
        Raws(5, s => s.Pins, PinSize);
        Raws(6, s => s.Springs, SpringSize);
        Raws(7, s => s.PostAlignments, PostSize, 0xCCCCCCCCu);
        var chainOffs = new (uint coll, uint node)[chains.Count];
        for (int i = 0; i < chains.Count; i++)
        {
            chainOffs[i].coll = chains[i].Collisions.Count > 0 ? Here() : 0u;
            foreach (var c in chains[i].Collisions) WriteColl(w, c);
        }
        for (int i = 0; i < chains.Count; i++)
        {
            chainOffs[i].node = chains[i].Nodes.Count > 0 ? Here() : 0u;
            foreach (var n in chains[i].Nodes)
            {
                var b = new byte[NodeSize];
                Name(b, 0, n.Bone, n.RawName);
                BitConverter.TryWriteBytes(b.AsSpan(32), n.Radius);
                BitConverter.TryWriteBytes(b.AsSpan(36), n.Attract);
                BitConverter.TryWriteBytes(b.AsSpan(40), n.Wind);
                BitConverter.TryWriteBytes(b.AsSpan(44), n.Gravity);
                BitConverter.TryWriteBytes(b.AsSpan(48), n.ConeMax);
                V3(b, 52, n.ConeAxis);
                V3(b, 64, n.PlaneNormal);
                BitConverter.TryWriteBytes(b.AsSpan(76), n.CollisionFlag);
                BitConverter.TryWriteBytes(b.AsSpan(80), n.ContinuousFlag);
                w.Write(b);
            }
        }
        long end = ms.Position;
        // the headers
        ms.Position = sec;
        for (int s = 0; s < Sims.Count; s++)
        {
            var sim = Sims[s];
            foreach (var n in new[] { sim.Collisions.Count, sim.CollisionConnectors.Count, sim.Chains.Count, sim.Connectors.Count, sim.Attracts.Count, sim.Pins.Count, sim.Springs.Count, sim.PostAlignments.Count })
            {
                if (n > 255) throw new InvalidDataException("Too many entries in a simulator.");
                w.Write((byte)n);
            }
            w.Write(sim.Gravity.X); w.Write(sim.Gravity.Y); w.Write(sim.Gravity.Z);
            w.Write(sim.Wind.X); w.Write(sim.Wind.Y); w.Write(sim.Wind.Z);
            w.Write(sim.ConstraintLoop); w.Write(sim.CollisionLoop);
            w.Write(sim.Flags); w.Write(sim.Group); w.Write(sim.Pad);
            for (int i = 0; i < 8; i++) w.Write(offs[s, i]);
        }
        ms.Position = chainsAt;
        foreach (var (coll, node) in chainOffs)
        {
            ms.Position += 40;
            w.Write(coll);
            w.Write(node);
        }
        ms.Position = 12;
        w.Write(simOff);
        ms.Position = end;
        if (Extended != null)
        {
            int pad = (int)(ms.Position & 7);
            if (pad != 0) { pad = 8 - pad; for (int i = 0; i < pad; i++) w.Write((byte)0); }
            long pos = ms.Position;
            w.Write(ExtPre); w.Write((ushort)1); w.Write((ushort)0); w.Write((ulong)Extended.Length);
            w.Write(Extended);
            w.Write(ExtPost); w.Write((ushort)1); w.Write((ushort)1);
            w.Write(pos - ms.Position + 0x8);
            w.Write(ms.Position - pos + 0x8 + pad);
        }
        return ms.ToArray();
    }

    static void WriteColl(BinaryWriter w, PhybColl c)
    {
        var b = new byte[CollData];
        Name(b, 0, c.Name, c.RawName);
        BitConverter.TryWriteBytes(b.AsSpan(32), c.Type);
        w.Write(b);
    }

    static PhybColl ReadColl(byte[] d, int p) => new() { Name = Str(d, p), Type = BitConverter.ToUInt32(d, p + 32), RawName = d.AsSpan(p, 32).ToArray() };

    /// <summary>Every bone a running simulator moves (named nodes).</summary>
    public HashSet<string> Simulated() =>
        Sims.Where(s => (s.Flags & 1) != 0).SelectMany(s => s.Chains).SelectMany(c => c.Nodes).Where(n => n.Bone.Length > 0).Select(n => n.Bone).ToHashSet(StringComparer.Ordinal);
}
