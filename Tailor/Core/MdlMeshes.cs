// Tailor - meshes added to and taken out of a model's first level of detail (0.2.1; 0.4.0: several parts in one mesh, and taking meshes out).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Tailor.Core;

public sealed partial class MdlFile
{
    /// <summary>One part of a new mesh: the triangles of another model's mesh (LOD 0) that keep accepts (null: all), with these attributes.</summary>
    public sealed record MeshPart(MdlFile Src, int Mesh, Func<int, bool>? Keep, IReadOnlyList<string> Attributes)
    {
        /// <summary>Put somewhere else on the way in (a mirror when it turns inside out), directions and all; null: as it is.</summary>
        public System.Numerics.Matrix4x4? Place { get; init; }
    }

    /// <summary>0.2.1: adds a copy of part of another model's mesh (from its first level of detail) to this model's first
    /// level of detail: the triangles `keepTri` accepts (all when null) and the vertices they use, with the mesh's own
    /// vertex layout, material and bones, as one part carrying the attributes given. Returns the new mesh's number;
    /// -1 with the reason when it can't be done (nothing is changed then).</summary>
    public int AppendMesh(MdlFile src, int srcMesh, Func<int, bool>? keepTri, IEnumerable<string>? attributes, out string why, string? material = null) =>
        AppendMesh(new[] { new MeshPart(src, srcMesh, keepTri, attributes?.ToArray() ?? Array.Empty<string>()) }, out why, material);

    /// <summary>Whether two meshes keep their points the same way, so they can go in one mesh.</summary>
    public static bool SameLayout(MdlFile a, int ma, MdlFile b, int mb) =>
        a.Meshes[ma].StreamCount == b.Meshes[mb].StreamCount && a.Meshes[ma].Stride.AsSpan().SequenceEqual(b.Meshes[mb].Stride)
        && a._declRaw.AsSpan(ma * 136, 136).SequenceEqual(b._declRaw.AsSpan(mb * 136, 136));

    /// <summary>0.4.0: several parts as one new mesh, a sub-part each (so each keeps its own attributes), at the end of level 0.</summary>
    public int AppendMesh(IReadOnlyList<MeshPart> parts, out string why, string? material = null)
    {
        why = "";
        if (parts.Count == 0) { why = "there is nothing to add"; return -1; }
        if (!CanRebuildData(out why)) return -1;
        if (Decls.Count != Meshes.Count) { why = "an unusual vertex layout list"; return -1; }
        foreach (var p in parts)
        {
            if (Version != p.Src.Version) { why = "the two models are different file versions"; return -1; }
            if (p.Src.Decls.Count != p.Src.Meshes.Count) { why = "an unusual vertex layout list"; return -1; }
            if (p.Mesh < 0 || p.Mesh >= p.Src.Meshes.Count || p.Src.LodOf(p.Mesh) != 0) { why = "the part to add isn't in the other model's first level of detail"; return -1; }
            if (!SameLayout(parts[0].Src, parts[0].Mesh, p.Src, p.Mesh)) { why = "the parts keep their points in different ways"; return -1; }
        }
        var sm0 = parts[0].Src.Meshes[parts[0].Mesh];
        // each part's points and triangles, the points numbered on through the whole mesh
        var orders = new List<List<int>>(); var nidx = new List<ushort>(); var ranges = new List<(int from, int count)>(); int points = 0;
        foreach (var p in parts)
        {
            var sidx = p.Src.ReadIndices(p.Mesh); var map = new Dictionary<int, int>(); var order = new List<int>(); int from = nidx.Count;
            for (int k = 0; k + 2 < sidx.Length; k += 3)
            {
                if (p.Keep != null && !p.Keep(k / 3)) continue;
                if (sidx[k] == sidx[k + 1] || sidx[k + 1] == sidx[k + 2] || sidx[k] == sidx[k + 2]) continue;
                for (int j = 0; j < 3; j++)
                {
                    int v = sidx[k + j];
                    if (!map.TryGetValue(v, out int nv)) { nv = points + order.Count; map[v] = nv; order.Add(v); }
                    if (nv > ushort.MaxValue) { why = "too many points for one part"; return -1; }
                    nidx.Add((ushort)nv);
                }
            }
            if (nidx.Count == from) { why = "there is nothing to add"; return -1; }
            orders.Add(order); ranges.Add((from, nidx.Count - from)); points += order.Count;
        }
        // put somewhere else, its places need whole numbers: half ones are a millimetre apart a metre up
        var place = sm0.Elements.Find(e => e.Usage == (byte)VUsage.Position); bool widen = place is { Type: 14 } && parts.Any(p => p.Place != null);
        if (points > ushort.MaxValue) { why = "too many points for one part"; return -1; }
        var sm = parts[0].Src.Meshes[parts[0].Mesh];
        if (AttributeNames.Count + parts.SelectMany(p => p.Attributes).Distinct().Count(a => !AttributeNames.Contains(a)) > 32) { why = "this model already has 32 attributes"; return -1; }

        // only the bones the copied vertices really use come along (their slot numbers are rewritten below)
        var bie = sm.Elements.Find(e => e.Usage == (byte)VUsage.BlendIndices);
        var bwe = sm.Elements.Find(e => e.Usage == (byte)VUsage.BlendWeights);
        bool bytes = bie != null && bwe != null && bie.Type is 5 or 8 or 16 or 17 && bwe!.Type is 5 or 8 or 16 or 17;
        int inf = bytes ? Math.Min(TypeSize(bie!.Type), TypeSize(bwe!.Type)) : 0;
        if (parts.Count > 1 && !bytes) { why = "an unusual way of keeping weights"; return -1; }
        var used = new List<string>(); var slotOf = new Dictionary<string, int>(); var slotMaps = new List<Dictionary<int, int>?>(); var partBones = new List<List<int>>();
        for (int i = 0; i < parts.Count; i++)
        {
            var src = parts[i].Src; var me = src.Meshes[parts[i].Mesh]; int srcBase = (int)(src.VertexOffset[0] - src._headerEnd);
            var stable = me.BoneTableIndex < src.BoneTables.Count ? src.BoneTables[me.BoneTableIndex] : new List<ushort>();
            if (Version == V5 && stable.Count > 64) { why = "too many bones for this file version"; return -1; }
            Dictionary<int, int>? slotMap = null; var slots = new List<int>(); var seen = new HashSet<int>();
            if (bytes)
                foreach (int v in orders[i])
                {
                    int ib = srcBase + (int)me.VertexBufferOffset[bie!.Stream] + v * me.Stride[bie.Stream] + bie.Offset;
                    int wb = srcBase + (int)me.VertexBufferOffset[bwe!.Stream] + v * me.Stride[bwe.Stream] + bwe.Offset;
                    for (int q = 0; q < inf; q++) { int slot = src.Data[ib + q]; if (src.Data[wb + q] != 0 && slot < stable.Count && seen.Add(slot)) slots.Add(slot); }
                }
            if (slots.Count == 0) { if (parts.Count > 1) { why = "a part without weights"; return -1; } slots = Enumerable.Range(0, stable.Count).ToList(); } else slotMap = new();
            var mine = new List<int>();
            foreach (int slot in slots)
            {
                string bone = src.BoneNames[stable[slot]]; if (slotMap == null || !slotOf.TryGetValue(bone, out int ns)) { ns = used.Count; used.Add(bone); slotOf[bone] = ns; }
                if (slotMap != null) slotMap[slot] = ns; if (!mine.Contains(ns)) mine.Add(ns);
            }
            slotMaps.Add(slotMap); partBones.Add(mine);
        }
        if (parts.Count > 1 && used.Count > 64) { why = "too many bones for one part"; return -1; }

        // from here on the model changes
        var ntable = used.Select(b => (ushort)AddBone(b)).ToList();
        var first = parts[0].Src;
        string mat = material ?? (sm.MaterialIndex < first.MaterialNames.Count ? first.MaterialNames[sm.MaterialIndex] : "");
        int matIndex = AddMaterial(mat);
        var masks = parts.Select(p => { uint mask = 0; foreach (var a in p.Attributes) mask |= 1u << AddAttribute(a); return mask; }).ToList();

        var nm = new MdlMesh
        {
            VertexCount = (ushort)points, Pad = sm.Pad, IndexCount = (uint)nidx.Count, MaterialIndex = (ushort)matIndex,
            SubMeshIndex = (ushort)Submeshes.Count, SubMeshCount = (ushort)parts.Count, BoneTableIndex = (ushort)BoneTables.Count,
            Stride = (byte[])sm.Stride.Clone(), StreamCount = sm.StreamCount, Elements = sm.Elements.Select(e => e.Clone()).ToList(),
        };
        if (widen)
        {
            nm.Stride[place!.Stream] += 4;
            foreach (var e in nm.Elements) if (e.Stream == place.Stream && e.Offset > place.Offset) e.Offset += 4;
            nm.Elements.First(e => e.Usage == (byte)VUsage.Position).Type = 2;
        }
        var streams = new byte[3][];
        for (int st = 0; st < 3; st++)
        {
            int stride = sm.Stride[st];
            if (stride == 0) continue;
            var buf = new byte[points * stride]; int at0 = 0;
            for (int n = 0; n < parts.Count; n++)
            {
                var src = parts[n].Src; int srcBase = (int)(src.VertexOffset[0] - src._headerEnd) + (int)src.Meshes[parts[n].Mesh].VertexBufferOffset[st];
                foreach (int v in orders[n])
                {
                    Buffer.BlockCopy(src.Data, srcBase + v * stride, buf, at0, stride);
                    if (slotMaps[n] is { } sl && bie!.Stream == st)
                        for (int q = 0; q < inf; q++) buf[at0 + bie.Offset + q] = (byte)(sl.TryGetValue(buf[at0 + bie.Offset + q], out int ns) ? ns : 0);
                    at0 += stride;
                }
            }
            if (widen && place!.Stream == st)
            {
                var wide = new byte[points * (stride + 4)];
                for (int v = 0; v < points; v++)
                {
                    int a = v * stride, b = v * (stride + 4); Buffer.BlockCopy(buf, a, wide, b, place.Offset);
                    for (int q = 0; q < 3; q++) BitConverter.TryWriteBytes(wide.AsSpan(b + place.Offset + 4 * q), (float)BitConverter.ToHalf(buf, a + place.Offset + 2 * q));
                    Buffer.BlockCopy(buf, a + place.Offset + 8, wide, b + place.Offset + 12, stride - place.Offset - 8);
                }
                buf = wide;
            }
            streams[st] = buf;
        }

        // the data laid out again: the new vertices after level 0's own, the new triangles after its own
        var data = new MemoryStream();
        uint headerEnd = (uint)_headerEnd;
        var vOff = new uint[3]; var iOff = new uint[3]; var vSize = new uint[3]; var iSize = new uint[3];
        for (int l = 0; l < LodCount; l++)
        {
            vOff[l] = headerEnd + (uint)data.Length;
            data.Write(Data, (int)(VertexOffset[l] - _headerEnd), (int)VertexBufferSize[l]);
            uint vb = VertexBufferSize[l];
            if (l == 0)
            {
                for (int st = 0; st < 3; st++)
                {
                    if (streams[st] == null) continue;
                    nm.VertexBufferOffset[st] = vb;
                    data.Write(streams[st]);
                    vb += (uint)streams[st].Length;
                }
                while (vb % 8 != 0) { data.WriteByte(0); vb++; }
            }
            vSize[l] = vb;
            iOff[l] = headerEnd + (uint)data.Length;
            data.Write(Data, (int)(IndexOffset[l] - _headerEnd), (int)IndexBufferSize[l]);
            uint ib = IndexBufferSize[l];
            if (l == 0)
            {
                while (ib % 16 != 0) { data.WriteByte(0); ib++; }
                nm.StartIndex = ib / 2;
                foreach (var x in nidx) { data.WriteByte((byte)(x & 0xFF)); data.WriteByte((byte)(x >> 8)); }
                ib += (uint)nidx.Count * 2;
                while (ib % 16 != 0) { data.WriteByte(0); ib++; }
            }
            iSize[l] = ib;
        }
        uint end = headerEnd + (uint)data.Length;
        for (int l = 0; l < 3; l++)
        {
            if (l < LodCount)
            {
                if (Lods[l].EdgeGeometryDataOffset == IndexOffset[l]) Lods[l].EdgeGeometryDataOffset = iOff[l];
                Lods[l].VertexBufferSize = vSize[l];
                Lods[l].IndexBufferSize = iSize[l];
                if (Lods[l].VertexDataOffset != 0) Lods[l].VertexDataOffset = vOff[l];
                if (Lods[l].IndexDataOffset != 0) Lods[l].IndexDataOffset = iOff[l];
                VertexOffset[l] = vOff[l]; IndexOffset[l] = iOff[l]; VertexBufferSize[l] = vSize[l]; IndexBufferSize[l] = iSize[l];
            }
            else
            {
                if (VertexOffset[l] != 0) VertexOffset[l] = end;
                if (IndexOffset[l] != 0) IndexOffset[l] = end;
            }
        }
        Data = data.ToArray();

        // the lists: the new mesh goes at the end of level 0's meshes, everything listed after it moves up one
        int at = Lods[0].MeshIndex + Lods[0].MeshCount;
        for (int l = 0; l < 3; l++)
            foreach (int fo in new[] { 0, 12, 16, 20, 24 })
            {
                if (l == 0 && fo == 0) continue;
                ushort v = BitConverter.ToUInt16(Lods[l].Raw, fo);
                if (v >= at) BitConverter.TryWriteBytes(Lods[l].Raw.AsSpan(fo), (ushort)(v + 1));
            }
        BitConverter.TryWriteBytes(Lods[0].Raw.AsSpan(2), (ushort)(Lods[0].MeshCount + 1));
        Meshes.Insert(at, nm);
        Decls.Insert(at, nm.Elements.Select(e => e.Clone()).ToList());
        var nd = new byte[_declRaw.Length + 136];
        Buffer.BlockCopy(_declRaw, 0, nd, 0, at * 136);
        Buffer.BlockCopy(first._declRaw, parts[0].Mesh * 136, nd, at * 136, 136);
        Buffer.BlockCopy(_declRaw, at * 136, nd, (at + 1) * 136, _declRaw.Length - at * 136);
        _declRaw = nd;
        _declCount++;
        // the part, with the bones it uses on the model's list
        for (int n = 0; n < parts.Count; n++)
        {
            int mapCount = (_submeshBoneMap.Length - 4) / 2; var bones = partBones[n];
            var nmap = new byte[_submeshBoneMap.Length + bones.Count * 2];
            Buffer.BlockCopy(_submeshBoneMap, 0, nmap, 0, _submeshBoneMap.Length);
            for (int i = 0; i < bones.Count; i++) BitConverter.TryWriteBytes(nmap.AsSpan(_submeshBoneMap.Length + 2 * i), ntable[bones[i]]);
            BitConverter.TryWriteBytes(nmap.AsSpan(0), (uint)(nmap.Length - 4));
            _submeshBoneMap = nmap;
            Submeshes.Add(new MdlSubmesh { IndexOffset = nm.StartIndex + (uint)ranges[n].from, IndexCount = (uint)ranges[n].count, AttributeMask = masks[n], BoneStart = (ushort)mapCount, BoneCount = (ushort)bones.Count });
        }
        BoneTables.Add(ntable);
        RecountTables();
        SetMH16(4, (ushort)Meshes.Count);
        SetMH16(8, (ushort)Submeshes.Count);
        SetMH16(14, (ushort)BoneTables.Count);
        Dirty = true;
        int v0 = 0;
        for (int n = 0; n < parts.Count; v0 += orders[n].Count, n++) if (parts[n].Place is { } x) Put(at, v0, orders[n].Count, ranges[n], x);
        return at;
    }

    /// <summary>Moves points of a mesh whole: their places, and every direction with them. A mirror also turns the triangles round, and the
    /// mark for mirrored texture directions (the 4th value).</summary>
    void Put(int mesh, int first, int count, (int from, int count) tris, System.Numerics.Matrix4x4 x)
    {
        bool mirror = x.GetDeterminant() < 0;
        if (!System.Numerics.Matrix4x4.Invert(x, out var inv)) return; var flat = System.Numerics.Matrix4x4.Transpose(inv);
        System.Numerics.Vector3 V(System.Numerics.Vector4 q) => new(q.X, q.Y, q.Z);
        foreach (var e in Meshes[mesh].Elements)
            for (int v = first; v < first + count; v++)
            {
                if (e.Usage == (byte)VUsage.Position) { var q = ReadVec(mesh, e, v); WriteVec(mesh, e, v, new(System.Numerics.Vector3.Transform(V(q), x), q.W)); continue; }
                if (e.Usage is not ((byte)VUsage.Normal or (byte)VUsage.Binormal or (byte)VUsage.Flow)) continue;
                var d4 = ReadVec(mesh, e, v); bool bytes = e.Type == 8; var d = bytes ? V(d4) * 2 - System.Numerics.Vector3.One : V(d4); if (d.LengthSquared() < 1e-8f) continue;
                d = System.Numerics.Vector3.TransformNormal(d, e.Usage == (byte)VUsage.Normal ? flat : x); d = System.Numerics.Vector3.Normalize(d);
                float w = mirror && e.Usage != (byte)VUsage.Normal ? bytes ? 1 - d4.W : -d4.W : d4.W;
                WriteVec(mesh, e, v, new(bytes ? (d + System.Numerics.Vector3.One) / 2 : d, w));
            }
        if (!mirror) return;
        var idx = ReadIndices(mesh); for (int k = tris.from; k + 2 < tris.from + tris.count; k += 3) (idx[k + 1], idx[k + 2]) = (idx[k + 2], idx[k + 1]);
        WriteIndices(mesh, idx);
    }

    /// <summary>0.4.0: takes whole meshes out of the first level of detail, with their sub-parts and bone lists. The others keep their points,
    /// triangles and order. Nothing is changed (and why says it) when the file is laid out in a way this doesn't know.</summary>
    public bool TakeOut(IReadOnlyCollection<int> meshes, out string why)
    {
        why = ""; if (meshes.Count == 0) return true;
        if (!CanRebuildData(out why)) return false;
        if (Decls.Count != Meshes.Count) { why = "an unusual vertex layout list"; return false; }
        if (meshes.Any(m => LodOf(m) != 0)) { why = "only parts of the first level of detail can go"; return false; }
        var gone = meshes.ToHashSet(); var lod = LodMeshes(0).ToList(); var newStart = new Dictionary<uint, uint>();
        if (TerrainShadowMeshCount != 0) { why = "terrain shadow meshes"; return false; }
        int vBase = (int)(VertexOffset[0] - _headerEnd), iBase = (int)(IndexOffset[0] - _headerEnd);
        var vs = new MemoryStream(); var ix = new MemoryStream(); var offs = new Dictionary<int, uint[]>();
        foreach (int mi in lod)
        {
            if (gone.Contains(mi)) continue;
            var me = Meshes[mi]; var to = (uint[])me.VertexBufferOffset.Clone();
            for (int s = 0; s < 3; s++) if (me.Stride[s] != 0) { to[s] = (uint)vs.Length; vs.Write(Data, vBase + (int)me.VertexBufferOffset[s], me.Stride[s] * me.VertexCount); }
            offs[mi] = to; while (ix.Length % 16 != 0) ix.WriteByte(0);
            newStart[me.StartIndex] = (uint)ix.Length / 2; ix.Write(Data, iBase + (int)me.StartIndex * 2, (int)me.IndexCount * 2);
        }
        while (vs.Length % 8 != 0) vs.WriteByte(0); while (ix.Length % 16 != 0) ix.WriteByte(0);
        // the shape keys of level 0 name a mesh by where its triangles start
        var shapeMoves = new List<(int at, uint to)>();
        foreach (var sh in Shapes) for (int k = sh.MeshStart[0]; k < sh.MeshStart[0] + sh.MeshCount[0] && k < ShapeMeshes.Count; k++)
            { if (!newStart.TryGetValue(ShapeMeshes[k].MeshIndexOffset, out uint to)) { why = "a shape key is on it"; return false; } shapeMoves.Add((k, to)); }

        foreach (var (k, to) in shapeMoves) ShapeMeshes[k].MeshIndexOffset = to;
        foreach (int mi in lod)
        {
            if (gone.Contains(mi)) continue;
            var me = Meshes[mi]; uint to = newStart[me.StartIndex];
            for (int s = me.SubMeshIndex; s < me.SubMeshIndex + me.SubMeshCount && s < Submeshes.Count; s++) Submeshes[s].IndexOffset = Submeshes[s].IndexOffset - me.StartIndex + to;
            me.StartIndex = to; me.VertexBufferOffset = offs[mi];
        }
        var data = new MemoryStream(); uint end = (uint)_headerEnd; var wasI = (uint[])IndexOffset.Clone();
        for (int l = 0; l < 3; l++)
        {
            if (l >= LodCount) { if (VertexOffset[l] != 0) VertexOffset[l] = end + (uint)data.Length; if (IndexOffset[l] != 0) IndexOffset[l] = end + (uint)data.Length; continue; }
            var v = l == 0 ? vs.ToArray() : Data.AsSpan((int)(VertexOffset[l] - _headerEnd), (int)VertexBufferSize[l]).ToArray();
            var i = l == 0 ? ix.ToArray() : Data.AsSpan((int)(IndexOffset[l] - _headerEnd), (int)IndexBufferSize[l]).ToArray();
            VertexOffset[l] = end + (uint)data.Length; data.Write(v); IndexOffset[l] = end + (uint)data.Length; data.Write(i);
            VertexBufferSize[l] = (uint)v.Length; IndexBufferSize[l] = (uint)i.Length;
            if (Lods[l].EdgeGeometryDataOffset == wasI[l]) Lods[l].EdgeGeometryDataOffset = IndexOffset[l];
            Lods[l].VertexBufferSize = (uint)v.Length; Lods[l].IndexBufferSize = (uint)i.Length;
            if (Lods[l].VertexDataOffset != 0) Lods[l].VertexDataOffset = VertexOffset[l];
            if (Lods[l].IndexDataOffset != 0) Lods[l].IndexDataOffset = IndexOffset[l];
        }
        Data = data.ToArray();
        // the lists: sub-parts, bone lists, layouts and the meshes themselves, everything after them moved up
        var subs = gone.SelectMany(mi => Enumerable.Range(Meshes[mi].SubMeshIndex, Meshes[mi].SubMeshCount)).Where(s => s < Submeshes.Count).ToHashSet();
        foreach (var me in Meshes) me.SubMeshIndex = (ushort)(me.SubMeshIndex - subs.Count(s => s < me.SubMeshIndex));
        var keptSubs = Submeshes.Where((_, s) => !subs.Contains(s)).ToList(); Submeshes.Clear(); Submeshes.AddRange(keptSubs);
        var kept = Meshes.Where((_, i) => !gone.Contains(i)).ToList();
        var tables = gone.Select(mi => (int)Meshes[mi].BoneTableIndex).Where(t => t < BoneTables.Count && kept.All(me => me.BoneTableIndex != t)).Distinct().OrderByDescending(t => t).ToList();
        foreach (int t in tables) { BoneTables.RemoveAt(t); foreach (var me in kept) if (me.BoneTableIndex > t) me.BoneTableIndex--; }
        foreach (var l in Lods) foreach (int fo in new[] { 0, 12, 16, 20, 24 }) { ushort v = BitConverter.ToUInt16(l.Raw, fo); BitConverter.TryWriteBytes(l.Raw.AsSpan(fo), (ushort)(v - gone.Count(g => g < v))); }
        BitConverter.TryWriteBytes(Lods[0].Raw.AsSpan(2), (ushort)(Lods[0].MeshCount - gone.Count));
        _declRaw = Enumerable.Range(0, Meshes.Count).Where(i => !gone.Contains(i)).SelectMany(i => _declRaw.Skip(i * 136).Take(136)).ToArray(); _declCount -= (ushort)gone.Count;
        var decls = Decls.Where((_, i) => !gone.Contains(i)).ToList(); Decls.Clear(); Decls.AddRange(decls); Meshes.Clear(); Meshes.AddRange(kept);
        // the bone lists of parts at the end go too, so saving again and again doesn't let the file grow
        int most = Submeshes.Count == 0 ? 0 : Submeshes.Max(s => s.BoneStart + s.BoneCount); if (4 + most * 2 < _submeshBoneMap.Length) { Array.Resize(ref _submeshBoneMap, 4 + most * 2); BitConverter.TryWriteBytes(_submeshBoneMap.AsSpan(0), (uint)(most * 2)); }
        RecountTables(); SetMH16(4, (ushort)Meshes.Count); SetMH16(8, (ushort)Submeshes.Count); SetMH16(14, (ushort)BoneTables.Count); Dirty = true;
        return true;
    }

    /// <summary>0.4.0: takes names out of the material and attribute lists that no part uses any more (only those drop says yes to).</summary>
    public void DropUnused(Func<string, bool> drop)
    {
        for (int i = MaterialNames.Count - 1; i >= 0 && MaterialNames.Count > 1; i--)
        {
            if (Meshes.Any(me => me.MaterialIndex == i) || !drop(MaterialNames[i])) continue;
            foreach (var me in Meshes) if (me.MaterialIndex > i) me.MaterialIndex--;
            MaterialNames.RemoveAt(i); _materialOffsets = _materialOffsets.Where((_, b) => b / 4 != i).ToArray(); _hdrMaterialCount = (ushort)MaterialNames.Count; SetMH16(10, _hdrMaterialCount); Dirty = true;
        }
        if (TerrainShadowSubmeshCount != 0) return;
        for (int i = AttributeNames.Count - 1; i >= 0; i--)
        {
            if (i >= 32 || Submeshes.Any(s => (s.AttributeMask & (1u << i)) != 0) || !drop(AttributeNames[i])) continue;
            uint low = (1u << i) - 1; foreach (var s in Submeshes) s.AttributeMask = (s.AttributeMask & low) | ((s.AttributeMask >> 1) & ~low);
            AttributeNames.RemoveAt(i); _attrOffsets = _attrOffsets.Where((_, b) => b / 4 != i).ToArray(); SetMH16(6, (ushort)AttributeNames.Count); Dirty = true;
        }
    }
}
