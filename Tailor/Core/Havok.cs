// Tailor - Havok binary tagfiles (the data inside the game's .sklb skeletons and .pap animations), read and written
// without Havok's tools. 0.1.18: a new hair skeleton is written with the type table of a skeleton file the game already loads, so it
// describes itself exactly the way a working file does. A port of the FFXIV Animations add-on's reader and writer
// (ffxiv_anim_v1_3_0.py), which reproduced its files byte for byte. Format notes: physis (Inseok Lee), HavokLib (Lukas Cone).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Tailor.Core;

public sealed class HkMember
{
    public string Name = "";
    public int Type;                 // low 4 bits: kind; 0x10 array; 0x20 tuple
    public int Tuple;                // tuple length
    public string? Class;            // struct / object members: the type's name
    public int Base => Type & 0xF;
    public bool IsArray => (Type & HkTag.Array) != 0;
    public bool IsTuple => (Type & HkTag.TupleFlag) != 0;
}

public sealed class HkType
{
    public string Name = "";
    public int Version;
    public HkType? Parent;
    public List<HkMember> Own = new();
    List<HkMember>? _all;
    /// <summary>Every member, the parent's first.</summary>
    public List<HkMember> Members => _all ??= (Parent?.Members ?? new List<HkMember>()).Concat(Own).ToList();
    public override string ToString() => Name;
}

/// <summary>One object (or struct value). Values by member name: byte, long (ints), float, string, float[] (vectors),
/// HkObj (objects, structs), and arrays of those (byte[], long[], float[], float[][], string[], HkObj?[]).</summary>
public sealed class HkObj
{
    public HkType Type;
    public readonly Dictionary<string, object?> V = new(StringComparer.Ordinal);
    public HkObj(HkType t) { Type = t; }
    public object? this[string k] { get => V.TryGetValue(k, out var x) ? x : null; set => V[k] = value; }
    public bool Has(string k) => V.ContainsKey(k);
    public override string ToString() => "<" + Type.Name + ">";
}

public static class HkTag
{
    public const int Byte = 1, Int = 2, Real = 3, Vec4 = 4, Vec8 = 5, Vec12 = 6, Vec16 = 7, Object = 8, Struct = 9, String = 10;
    public const int Array = 0x10, TupleFlag = 0x20;
    public static readonly byte[] Magic = { 0x1E, 0x0D, 0xB0, 0xCA, 0xCE, 0xFA, 0x11, 0xD0 };
    public static int VecN(int kind) => kind switch { Vec4 => 4, Vec8 => 8, Vec12 => 12, Vec16 => 16, _ => 0 };
}

/// <summary>A Havok binary tagfile: its header, type table and objects.</summary>
public sealed class HkTagFile
{
    public int Version;
    public string? Sdk;
    public byte[] Extra = Array.Empty<byte>();       // version 5: a few bytes between the SDK string and the first type
    public readonly List<HkType> Types = new() { new HkType { Name = "object" } };
    /// <summary>The objects as numbered in the file (index 1 = the root); [0] is null.</summary>
    public readonly List<HkObj?> Objects = new() { null };
    public HkObj? Root => Objects.Count > 1 ? Objects[1] : null;
    /// <summary>The width marker written before each int array (by type and member; 4 everywhere seen).</summary>
    public readonly Dictionary<string, int> IntWidths = new(StringComparer.Ordinal);
    public bool TypesFirst = true;                   // every type defined before the first object (as Havok writes them)

    public HkType? Find(string name) => Types.FirstOrDefault(t => t.Name == name);
    public HkType Type(string name) => Find(name) ?? throw new InvalidDataException($"The skeleton file has no {name} type.");

    public static bool IsTagFile(ReadOnlySpan<byte> d) => d.Length >= 8 && d[..8].SequenceEqual(HkTag.Magic);

    // ------------------------------------------------------------------ reading
    sealed class Reader
    {
        readonly byte[] _d;
        public int Pos;
        public readonly List<string> Strings = new() { "string", "" };
        public Reader(byte[] d, int pos) { _d = d; Pos = pos; }
        public byte B()
        {
            if (Pos >= _d.Length) throw new InvalidDataException("The Havok data ends early.");
            return _d[Pos++];
        }
        public long I()
        {
            int b = B();
            long r = (b & 0x7F) >> 1;
            bool neg = (b & 1) != 0;
            int sh = 6;
            while ((b & 0x80) != 0)
            {
                b = B();
                r |= (long)(b & 0x7F) << sh;
                sh += 7;
                if (sh > 63) throw new InvalidDataException("Bad number in the Havok data.");
            }
            return neg ? -r : r;
        }
        public float F() { Need(4); float v = BitConverter.ToSingle(_d, Pos); Pos += 4; return v; }
        public void Need(int n) { if (n < 0 || Pos + n > _d.Length) throw new InvalidDataException("The Havok data ends early."); }
        public string S()
        {
            long n = I();
            if (n < 0)
            {
                if (-n >= Strings.Count) throw new InvalidDataException("Bad string reference in the Havok data.");
                return Strings[(int)-n];
            }
            Need((int)n);
            var s = Encoding.UTF8.GetString(_d, Pos, (int)n);
            Pos += (int)n;
            Strings.Add(s);
            return s;
        }
        public bool[] Bits(int n)
        {
            int nb = (n + 7) / 8;
            Need(nb);
            var r = new bool[n];
            for (int i = 0; i < n; i++) r[i] = ((_d[Pos + i / 8] >> (i % 8)) & 1) != 0;
            Pos += nb;
            return r;
        }
        public byte[] Raw(int n) { Need(n); var r = _d.AsSpan(Pos, n).ToArray(); Pos += n; return r; }
    }

    sealed class Ref { public long I; public Ref(long i) { I = i; } }

    public static HkTagFile Read(byte[] data)
    {
        if (!IsTagFile(data)) throw new InvalidDataException("Not a Havok tagfile.");
        var f = new HkTagFile();
        var r = new Reader(data, 8);
        var all = new List<HkObj>();
        bool seenObject = false;
        while (true)
        {
            long tag = r.I();
            if (tag == 1)
            {
                f.Version = (int)r.I();
                if (f.Version >= 4) f.Sdk = r.S();
                if (f.Version >= 5)
                {
                    int p = r.Pos, k = 0;
                    for (; k < 64; k++) if (LooksLikeType(data, p + k)) break;
                    if (k == 64) throw new InvalidDataException("Couldn't find the first type in the Havok data.");
                    f.Extra = data.AsSpan(p, k).ToArray();
                    r.Pos = p + k;
                }
            }
            else if (tag == 2)
            {
                if (seenObject) f.TypesFirst = false;
                f.Types.Add(ReadType(r, f));
            }
            else if (tag is 3 or 4)
            {
                seenObject = true;
                var t = TypeAt(f, r.I());
                var o = ReadBody(r, f, t, all);
                if (tag == 4) f.Objects.Add(o);
            }
            else if (tag == 5) throw new InvalidDataException("Back-references in Havok data aren't supported.");
            else if (tag == 6) f.Objects.Add(null);
            else if (tag == 7) break;
            else throw new InvalidDataException($"Bad tag {tag} in the Havok data at {r.Pos}.");
        }
        // object references are numbers until everything is read
        foreach (var o in all)
            foreach (var k in o.V.Keys.ToList())
            {
                if (o.V[k] is Ref rf) o.V[k] = Resolve(f, rf.I);
                else if (o.V[k] is Ref[] rs) o.V[k] = rs.Select(x => Resolve(f, x.I)).ToArray();
            }
        return f;
    }

    static HkObj? Resolve(HkTagFile f, long i) => i > 0 && i < f.Objects.Count ? f.Objects[(int)i] : null;

    static HkType TypeAt(HkTagFile f, long i)
    {
        if (i <= 0 || i >= f.Types.Count) throw new InvalidDataException("Bad type number in the Havok data.");
        return f.Types[(int)i];
    }

    static bool LooksLikeType(byte[] d, int p)
    {
        try
        {
            var r = new Reader(d, p);
            if (r.I() != 2) return false;
            long n = r.I();
            if (n <= 0 || n > 80 || r.Pos + n > d.Length) return false;
            for (int i = 0; i < n; i++)
            {
                char c = (char)d[r.Pos + i];
                bool ok = c == '_' || char.IsAsciiLetter(c) || (i > 0 && char.IsAsciiDigit(c));
                if (!ok) return false;
            }
            return true;
        }
        catch { return false; }
    }

    static HkType ReadType(Reader r, HkTagFile f)
    {
        var t = new HkType { Name = r.S(), Version = (int)r.I() };
        long parent = r.I();
        if (parent > 0) t.Parent = TypeAt(f, parent);
        long n = r.I();
        for (long i = 0; i < n; i++)
        {
            var m = new HkMember { Name = r.S(), Type = (int)r.I() };
            if (m.IsTuple) m.Tuple = (int)r.I();
            if (m.Base is HkTag.Object or HkTag.Struct) m.Class = r.S();
            t.Own.Add(m);
        }
        return t;
    }

    static HkObj ReadBody(Reader r, HkTagFile f, HkType t, List<HkObj> all)
    {
        var o = new HkObj(t);
        all.Add(o);
        var mem = t.Members;
        var ex = r.Bits(mem.Count);
        for (int i = 0; i < mem.Count; i++) if (ex[i]) o.V[mem[i].Name] = ReadValue(r, f, t, mem[i], all);
        return o;
    }

    static object? ReadValue(Reader r, HkTagFile f, HkType owner, HkMember m, List<HkObj> all)
    {
        if (m.IsArray) return ReadArray(r, f, owner, m, (int)r.I(), all);
        if (m.IsTuple) return ReadArray(r, f, owner, m, m.Tuple, all);
        switch (m.Base)
        {
            case HkTag.Byte: return r.B();
            case HkTag.Int: return r.I();
            case HkTag.Real: return r.F();
            case HkTag.String: return r.S();
            case HkTag.Object: return new Ref(r.I());
            case HkTag.Vec4: case HkTag.Vec8: case HkTag.Vec12: case HkTag.Vec16:
            {
                int k = HkTag.VecN(m.Base);
                var v = new float[k];
                for (int i = 0; i < k; i++) v[i] = r.F();
                return v;
            }
            case HkTag.Struct: return ReadBody(r, f, f.Type(m.Class!), all);
        }
        throw new InvalidDataException($"Can't read Havok member type {m.Type}.");
    }

    static object ReadArray(Reader r, HkTagFile f, HkType owner, HkMember m, int n, List<HkObj> all)
    {
        if (n < 0 || n > 10_000_000) throw new InvalidDataException("Bad array size in the Havok data.");
        switch (m.Base)
        {
            case HkTag.String: { var a = new string[n]; for (int i = 0; i < n; i++) a[i] = r.S(); return a; }
            case HkTag.Object: { var a = new Ref[n]; for (int i = 0; i < n; i++) a[i] = new Ref(r.I()); return a; }
            case HkTag.Byte: return r.Raw(n);
            case HkTag.Int:
            {
                if (f.Version >= 3) f.IntWidths[owner.Name + "." + m.Name] = (int)r.I();
                var a = new long[n];
                for (int i = 0; i < n; i++) a[i] = r.I();
                return a;
            }
            case HkTag.Real: { var a = new float[n]; for (int i = 0; i < n; i++) a[i] = r.F(); return a; }
            case HkTag.Vec4: case HkTag.Vec8: case HkTag.Vec12: case HkTag.Vec16:
            {
                int k = HkTag.VecN(m.Base);
                var a = new float[n][];
                for (int i = 0; i < n; i++) { a[i] = new float[k]; for (int j = 0; j < k; j++) a[i][j] = r.F(); }
                return a;
            }
            case HkTag.Struct:
            {
                // an array of structs is stored column by column
                var t = f.Type(m.Class!);
                var mem = t.Members;
                var ex = r.Bits(mem.Count);
                var objs = new HkObj[n];
                for (int i = 0; i < n; i++) { objs[i] = new HkObj(t); all.Add(objs[i]); }
                for (int c = 0; c < mem.Count; c++)
                {
                    if (!ex[c]) continue;
                    var mm = mem[c];
                    if (mm.IsTuple)
                    {
                        var flat = (Array)ReadArray(r, f, t, new HkMember { Name = mm.Name, Type = mm.Base, Class = mm.Class }, n * mm.Tuple, all);
                        for (int i = 0; i < n; i++)
                        {
                            var part = Array.CreateInstance(flat.GetType().GetElementType()!, mm.Tuple);
                            Array.Copy(flat, i * mm.Tuple, part, 0, mm.Tuple);
                            objs[i].V[mm.Name] = part;
                        }
                    }
                    else if (mm.IsArray)
                        for (int i = 0; i < n; i++) objs[i].V[mm.Name] = ReadValue(r, f, t, mm, all);
                    else
                    {
                        var col = (Array)ReadArray(r, f, t, mm, n, all);
                        for (int i = 0; i < n; i++) objs[i].V[mm.Name] = col.GetValue(i);
                    }
                }
                return objs;
            }
        }
        throw new InvalidDataException($"Can't read a Havok array of type {m.Base}.");
    }

    // ------------------------------------------------------------------ writing
    sealed class Writer
    {
        public readonly MemoryStream O = new();
        readonly Dictionary<string, int> _sidx = new(StringComparer.Ordinal) { [""] = 1 };
        int _next = 2;
        public void Byte(int b) => O.WriteByte((byte)b);
        public void I(long v)
        {
            bool neg = v < 0;
            ulong m = (ulong)(neg ? -v : v);
            int b = (int)((m & 0x3F) << 1) | (neg ? 1 : 0);
            m >>= 6;
            if (m != 0) b |= 0x80;
            O.WriteByte((byte)b);
            while (m != 0)
            {
                b = (int)(m & 0x7F);
                m >>= 7;
                if (m != 0) b |= 0x80;
                O.WriteByte((byte)b);
            }
        }
        public void F(float v) { Span<byte> b = stackalloc byte[4]; BitConverter.TryWriteBytes(b, v); O.Write(b); }
        public void S(string? s)
        {
            s ??= "";
            if (_sidx.TryGetValue(s, out int i)) { I(-i); return; }
            var bs = Encoding.UTF8.GetBytes(s);
            I(bs.Length);
            O.Write(bs);
            _sidx[s] = _next++;
        }
        public void Bits(IReadOnlyList<bool> f)
        {
            int nb = (f.Count + 7) / 8;
            var bs = new byte[nb];
            for (int i = 0; i < f.Count; i++) if (f[i]) bs[i / 8] |= (byte)(1 << (i % 8));
            O.Write(bs);
        }
    }

    /// <summary>The file with these objects (numbered 1..N in this order; the first is the root), declaring every type of
    /// this file. Objects referenced but not listed are written as null.</summary>
    public byte[] Write(IList<HkObj> objects)
    {
        var w = new Writer();
        w.O.Write(HkTag.Magic);
        w.I(1);
        w.I(Version);
        if (Version >= 4) w.S(Sdk);
        if (Version >= 5) w.O.Write(Extra);
        var tidx = new Dictionary<HkType, int>();
        for (int i = 1; i < Types.Count; i++) tidx[Types[i]] = i;
        for (int i = 1; i < Types.Count; i++)
        {
            var t = Types[i];
            w.I(2);
            w.S(t.Name);
            w.I(t.Version);
            w.I(t.Parent != null && tidx.TryGetValue(t.Parent, out int pi) ? pi : 0);
            w.I(t.Own.Count);
            foreach (var m in t.Own)
            {
                w.S(m.Name);
                w.I(m.Type);
                if (m.IsTuple) w.I(m.Tuple);
                if (m.Base is HkTag.Object or HkTag.Struct) w.S(m.Class);
            }
        }
        var refs = new Dictionary<HkObj, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < objects.Count; i++) refs[objects[i]] = i + 1;
        foreach (var o in objects)
        {
            if (!tidx.TryGetValue(o.Type, out int ti)) throw new InvalidDataException($"{o.Type.Name} isn't one of this file's types.");
            w.I(4);
            w.I(ti);
            WriteBody(w, o, refs);
        }
        w.I(7);
        return w.O.ToArray();
    }

    void WriteBody(Writer w, HkObj o, Dictionary<HkObj, int> refs)
    {
        var mem = o.Type.Members;
        w.Bits(mem.Select(m => o.V.ContainsKey(m.Name)).ToList());
        foreach (var m in mem) if (o.V.TryGetValue(m.Name, out var v)) WriteValue(w, o.Type, m, v, refs);
    }

    void WriteValue(Writer w, HkType owner, HkMember m, object? v, Dictionary<HkObj, int> refs)
    {
        if (m.IsArray)
        {
            var a = (Array?)v ?? Array.Empty<object>();
            w.I(a.Length);
            WriteArray(w, owner, m, a, refs);
            return;
        }
        if (m.IsTuple) { WriteArray(w, owner, m, (Array)v!, refs); return; }
        switch (m.Base)
        {
            case HkTag.Byte: w.Byte(Convert.ToInt32(v) & 0xFF); return;
            case HkTag.Int: w.I(Convert.ToInt64(v)); return;
            case HkTag.Real: w.F(Convert.ToSingle(v)); return;
            case HkTag.String: w.S((string?)v); return;
            case HkTag.Object: w.I(v is HkObj ro && refs.TryGetValue(ro, out int ri) ? ri : 0); return;
            case HkTag.Vec4: case HkTag.Vec8: case HkTag.Vec12: case HkTag.Vec16:
            {
                var f = (float[])v!;
                if (f.Length != HkTag.VecN(m.Base)) throw new InvalidDataException($"{owner.Name}.{m.Name}: wrong vector size.");
                foreach (var x in f) w.F(x);
                return;
            }
            case HkTag.Struct: WriteBody(w, (HkObj)v!, refs); return;
        }
        throw new InvalidDataException($"Can't write Havok member type {m.Type}.");
    }

    void WriteArray(Writer w, HkType owner, HkMember m, Array a, Dictionary<HkObj, int> refs)
    {
        switch (m.Base)
        {
            case HkTag.String: foreach (var s in a) w.S((string?)s); return;
            case HkTag.Object: foreach (var o in a) w.I(o is HkObj ro && refs.TryGetValue(ro, out int ri) ? ri : 0); return;
            case HkTag.Byte: foreach (var b in a) w.Byte(Convert.ToInt32(b) & 0xFF); return;
            case HkTag.Int:
                if (Version >= 3) w.I(IntWidths.TryGetValue(owner.Name + "." + m.Name, out int wd) ? wd : 4);
                foreach (var x in a) w.I(Convert.ToInt64(x));
                return;
            case HkTag.Real: foreach (var x in a) w.F(Convert.ToSingle(x)); return;
            case HkTag.Vec4: case HkTag.Vec8: case HkTag.Vec12: case HkTag.Vec16:
                foreach (var x in a)
                {
                    var f = (float[])x!;
                    if (f.Length != HkTag.VecN(m.Base)) throw new InvalidDataException($"{owner.Name}.{m.Name}: wrong vector size.");
                    foreach (var y in f) w.F(y);
                }
                return;
            case HkTag.Struct:
            {
                var t = Type(m.Class!);
                var mem = t.Members;
                var objs = a.Cast<HkObj>().ToList();
                if (objs.Count == 0) { w.Bits(new bool[mem.Count]); return; }
                var present = mem.Select(mm => objs.All(o => o.V.ContainsKey(mm.Name))).ToList();
                w.Bits(present);
                for (int c = 0; c < mem.Count; c++)
                {
                    if (!present[c]) continue;
                    var mm = mem[c];
                    if (mm.IsArray) foreach (var o in objs) WriteValue(w, t, mm, o.V[mm.Name], refs);
                    else if (mm.IsTuple)
                    {
                        var flat = new List<object?>();
                        foreach (var o in objs) foreach (var x in (Array)o.V[mm.Name]!) flat.Add(x);
                        WriteArray(w, t, new HkMember { Name = mm.Name, Type = mm.Base, Class = mm.Class }, flat.ToArray(), refs);
                    }
                    else WriteArray(w, t, mm, objs.Select(o => o.V[mm.Name]).ToArray(), refs);
                }
                return;
            }
        }
        throw new InvalidDataException($"Can't write a Havok array of type {m.Base}.");
    }

    /// <summary>Every object reachable from the root, in the order the file numbers them (for writing back what was read).</summary>
    public List<HkObj> Remembered() => Objects.Skip(1).Where(o => o != null).Select(o => o!).ToList();

    /// <summary>The first named variant of this class under the root (hkaAnimationContainer...).</summary>
    public HkObj? Variant(string className)
    {
        if (Root?["namedVariants"] is not Array nv) return null;
        foreach (var x in nv)
            if (x is HkObj o && o["className"] as string == className) return o["variant"] as HkObj;
        return null;
    }
}
