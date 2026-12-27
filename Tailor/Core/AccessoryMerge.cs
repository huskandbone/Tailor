// Tailor 0.2.4 - pieces from other mods added to the piece you have open (piercings and earrings that can't be on together,
// one mod with all of them). Each added piece becomes a part of its own - movable, and able to follow your ears, face or
// body like any part - and brings its look along: its material is copied under the open piece's item with a name of its
// own, and the textures that came from its mod are copied too, under new names, so the piece looks right with its own mod
// off and can't clash with the open piece's textures. Game textures stay where the game has them.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Tailor.Core;

public static class AccessoryMerge
{
    /// <summary>A part of a model you can add: its mesh (LOD 0), material, triangles, and the attributes it carries.</summary>
    public sealed record Piece(int Mesh, string Material, int Triangles, IReadOnlyList<string> Attributes)
    {
        /// <summary>0.2.29, hair: a section of the mesh (its triangles, by number) and its name; null = the whole mesh.</summary>
        public int[]? Tris { get; init; }
        public string Name { get; init; } = "";
        /// <summary>0.2.65: its box (model space), for saying where it sits.</summary>
        public System.Numerics.Vector3 Lo { get; init; }
        public System.Numerics.Vector3 Hi { get; init; }
        public string Label => Name.Length > 0 ? $"{Name} ({Triangles:N0} triangles, {Short(Material)})"
                             : $"{Short(Material)} ({Triangles:N0} triangles){(Attributes.Count > 0 ? " - " + string.Join(", ", Attributes) : "")}";
    }

    static string Short(string material)
    {
        var f = material.Replace('\\', '/');
        int i = f.LastIndexOf('/');
        return i >= 0 ? f[(i + 1)..] : f;
    }

    public static List<Piece> Pieces(MdlFile m)
    {
        var res = new List<Piece>();
        foreach (int mi in m.LodMeshes(0))
        {
            var me = m.Meshes[mi];
            int tris = (int)(me.IndexCount / 3);
            if (tris == 0) continue;
            string mat = me.MaterialIndex < m.MaterialNames.Count ? m.MaterialNames[me.MaterialIndex] : "";
            // 0.2.65: its box, to say where it sits
            var lo = new System.Numerics.Vector3(float.MaxValue); var hi = new System.Numerics.Vector3(float.MinValue);
            var pe = m.Element(mi, VUsage.Position);
            if (pe != null)
                for (int v = 0; v < me.VertexCount; v++) { var q = m.ReadVec(mi, pe, v); var p3 = new System.Numerics.Vector3(q.X, q.Y, q.Z); lo = System.Numerics.Vector3.Min(lo, p3); hi = System.Numerics.Vector3.Max(hi, p3); }
            if (lo.X > hi.X) { lo = hi = System.Numerics.Vector3.Zero; }
            res.Add(new Piece(mi, mat, tris, Enumerable.Range(me.SubMeshIndex, me.SubMeshCount).Where(si => si < m.Submeshes.Count).SelectMany(si => m.AttributesOf(m.Submeshes[si].AttributeMask)).Distinct().ToList()) { Lo = lo, Hi = hi });
        }
        // 0.2.65: several parts: each says where it sits and how big it is ("left side, lower, hangs 4 cm")
        if (res.Count > 1)
        {
            var allLo = res.Select(r => r.Lo).Aggregate(System.Numerics.Vector3.Min); var allHi = res.Select(r => r.Hi).Aggregate(System.Numerics.Vector3.Max);
            for (int i = 0; i < res.Count; i++)
            {
                var r = res[i];
                string attrs = r.Attributes.Count > 0 ? " - " + string.Join(", ", r.Attributes) : "";
                res[i] = r with { Name = $"Part {i + 1}: " + ClothMashup.Where(r.Lo, r.Hi, allLo, allHi) + attrs };
            }
        }
        return res;
    }

    static readonly Regex ItemPath = new(@"^chara/(accessory|equipment)/([ae]\d{4})/", RegexOptions.IgnoreCase);
    static readonly Regex HairPath = new(@"^chara/human/(c\d{4})/obj/hair/(h\d{4})/", RegexOptions.IgnoreCase);
    static readonly Regex HairMaterial = new(@"^/mt_(c\d{4})(h\d{4})_", RegexOptions.IgnoreCase);

    /// <summary>Whether a piece (by its game path) can take pieces from other mods: accessories and gear, and (0.2.29,
    /// mashups) hair.</summary>
    public static bool CanTake(string gamePath) => ItemPath.IsMatch(gamePath.Replace('\\', '/')) || IsHair(gamePath);

    public static bool IsHair(string gamePath) => HairPath.IsMatch(gamePath.Replace('\\', '/'));

    /// <summary>Where an item's materials and textures go: gear and accessories under chara/(kind)/(item)/, hair under
    /// chara/human/(race)/obj/hair/(hNNNN)/ - the race and number its material names carry.</summary>
    static string MaterialDir(string kind, string item, string race, int variant) =>
        kind == "hair" ? $"chara/human/{race}/obj/hair/{item}/material/v{variant:D4}" : $"chara/{kind}/{item}/material/v{variant:D4}";
    static string TextureDir(string kind, string item, string race) =>
        kind == "hair" ? $"chara/human/{race}/obj/hair/{item}/texture" : $"chara/{kind}/{item}/texture";

    /// <summary>Where a model's material file is (gamePath: the model's own game path): a short name ("/mt_...mtrl") sits in
    /// the item's material folder of a variant (v0001...); a full path is where it says.</summary>
    public static string MaterialGamePath(string modelGamePath, string material, int variant)
    {
        var m = ItemPath.Match(modelGamePath.Replace('\\', '/'));
        if (!material.StartsWith("/")) return material.TrimStart('/');
        // hair: "/mt_c0201h0184_hir_a.mtrl" lives under the race and hairstyle its name says
        if (HairMaterial.Match(material) is { Success: true } hm) return $"{MaterialDir("hair", hm.Groups[2].Value.ToLowerInvariant(), hm.Groups[1].Value.ToLowerInvariant(), variant)}/{material.TrimStart('/')}";
        if (!m.Success) return "";
        return $"chara/{m.Groups[1].Value.ToLowerInvariant()}/{m.Groups[2].Value.ToLowerInvariant()}/material/v{variant:D4}/{material.TrimStart('/')}";
    }

    /// <summary>One piece to add: the model it's from, that model's game path, which part.</summary>
    public sealed record From(MdlFile Model, string GamePath, int Mesh, string Mod)
    {
        /// <summary>0.2.29: only these triangles of the mesh (a hair section); null = all of it.</summary>
        public int[]? Tris { get; init; }
        /// <summary>0.2.35: a section of the open piece itself, made a part of its own - keeps its own material as it is.</summary>
        public bool Own { get; init; }
        /// <summary>0.2.66, hair mashups: wear this material of the open piece instead of bringing its own (the base hair's
        /// look, so colour and shine match). Null: its own.</summary>
        public string? UseMaterial { get; init; }
        /// <summary>0.3.0: the attributes the new part carries (an ear cover hides with the hair it was copied from); null: none.</summary>
        public string[]? Attributes { get; init; }
        /// <summary>0.4.0: put somewhere else on the way in (a jewel on another spot, a mirror); null: where it is in its own model.</summary>
        public System.Numerics.Matrix4x4? Place { get; init; }
        /// <summary>0.4.0: pieces with the same number (over 0, side by side in the list) are one: all of them go on, or none.</summary>
        public int Whole { get; init; }
        /// <summary>What it's called when something is said about it.</summary>
        public string Name { get; init; } = "";
        /// <summary>0.4.4: the look it's in, and the other ones it could have with their materials: to say which would fit when this one doesn't.</summary>
        public string Look { get; init; } = "";
        public IReadOnlyList<(string look, string[] materials)>? Others { get; init; }
    }

    /// <summary>0.2.66: the material most of a model's triangles (LOD 0) use - a hair's own hair material - or "".</summary>
    public static string MainMaterial(MdlFile m)
    {
        var count = new Dictionary<int, long>();
        foreach (int mi in m.LodMeshes(0)) { var me = m.Meshes[mi]; count[me.MaterialIndex] = count.GetValueOrDefault(me.MaterialIndex) + me.IndexCount / 3; }
        if (count.Count == 0) return "";
        int best = count.MaxBy(kv => kv.Value).Key;
        return best < m.MaterialNames.Count ? m.MaterialNames[best] : "";
    }

    public sealed class Result
    {
        public byte[] Model = Array.Empty<byte>();
        /// <summary>Files the added pieces need, by game path (their materials under the open piece's item, and the textures
        /// that came from their mods).</summary>
        public readonly Dictionary<string, byte[]> Files = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<int> NewMeshes = new();
        /// <summary>0.2.35: for each new mesh, which of the pieces (by number) it came from.</summary>
        public readonly List<int> NewFrom = new();
        public readonly List<string> Notes = new();
        /// <summary>0.4.0: whole pieces that didn't go on (From.Whole).</summary>
        public readonly HashSet<int> Refused = new();
    }

    static readonly Regex BodyMaterial = new(@"^/mt_c\d{4}b\d{4}_", RegexOptions.IgnoreCase);
    /// <summary>Every race's code, as material names carry them.</summary>
    public static readonly string[] Races = { "c0101", "c0201", "c0301", "c0401", "c0501", "c0601", "c0701", "c0801", "c0901", "c1001",
                                              "c1101", "c1201", "c1301", "c1401", "c1501", "c1601", "c1701", "c1801" };
    static readonly Regex RaceName = new(@"^/mt_(c\d{4})(.*)\.mtrl$", RegexOptions.IgnoreCase);

    /// <summary>The open piece (target, at targetGamePath) with the pieces added. get: a game path's file as the piece's
    /// own mod has it (fromMod true) or the game (false) - per mod (the mod given with each piece); null if neither has it.
    /// homes: where the open piece's own materials are (race code in the file name, material folder) - each added material
    /// is put in every one of them, so the game finds it however it picks the race (Homes works them out).</summary>
    public static Result Merge(byte[] target, string targetGamePath, IReadOnlyList<From> pieces, Func<string, string, (byte[]? bytes, bool fromMod)> get,
                               IReadOnlyList<(string race, int variant)> homes)
    {
        var res = new Result();
        var m = MdlFile.Read(target);
        var tm = ItemPath.Match(targetGamePath.Replace('\\', '/'));
        var hp = HairPath.Match(targetGamePath.Replace('\\', '/'));
        if (!tm.Success && !hp.Success) throw new InvalidOperationException("Only accessories, gear and hair can take pieces from other mods.");
        string kind = tm.Success ? tm.Groups[1].Value.ToLowerInvariant() : "hair", item = (tm.Success ? tm.Groups[2].Value : hp.Groups[2].Value).ToLowerInvariant();
        // the new materials' names: like the open piece's own ("/mt_c0801a0053_ear_a.mtrl" -> "/mt_c0801a0053_ear_tlr1.mtrl",
        // hair "/mt_c0201h0184_hir_a.mtrl" -> "/mt_c0201h0184_hir_tlr1.mtrl")
        var own = m.MaterialNames.Select(n => Regex.Match(n, @"^/mt_(c\d{4})([aeh]\d{4}_[a-z]{3})", RegexOptions.IgnoreCase)).FirstOrDefault(x => x.Success);
        var modelRace = Regex.Match(System.IO.Path.GetFileName(targetGamePath), @"^(c\d{4})", RegexOptions.IgnoreCase);
        string nameRace = own != null ? own.Groups[1].Value.ToLowerInvariant() : modelRace.Success ? modelRace.Groups[1].Value.ToLowerInvariant() : "c0101";
        string rest = own != null ? own.Groups[2].Value.ToLowerInvariant() : $"{item}_{System.IO.Path.GetFileNameWithoutExtension(targetGamePath).Split('_').LastOrDefault() ?? "acc"}";
        var places = homes.Count > 0 ? homes : new List<(string race, int variant)> { (nameRace, 1) };
        int k = 1;
        while (m.MaterialNames.Any(n => n.Equals($"/mt_{nameRace}{rest}_tlr{k}.mtrl", StringComparison.OrdinalIgnoreCase))) k++;
        var done = new Dictionary<(string mod, string material), string>();      // a material shared by several pieces goes once
        var ours = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // 0.4.4: when all places are taken, a new material goes where a name is that nothing is drawn with; the outfit's own stay where they are
        var reused = new Dictionary<int, string>();
        void Room(string name)
        {
            if (m.MaterialNames.Contains(name) || m.MaterialNames.Count < Jewels.MostMaterials || Jewels.SlotsOf(m).Unused is not { Count: > 0 } free) return;
            reused.TryAdd(free[0], m.MaterialNames[free[0]]); m.RenameMaterial(free[0], name);
        }
        // 0.4.0: a whole piece that can't go on completely leaves nothing behind
        void Refuse(int whole, string why)
        {
            if (!res.Refused.Add(whole)) return;
            for (int i = res.NewMeshes.Count - 1; i >= 0; i--) if (pieces[res.NewFrom[i]].Whole == whole) { m.TakeOut(new[] { res.NewMeshes[i] }, out _); res.NewMeshes.RemoveAt(i); res.NewFrom.RemoveAt(i); }
            var used = Jewels.UsedMaterials(m); foreach (var (i, was) in reused.Where(x => !used.Contains(m.MaterialNames[x.Key])).ToList()) { m.RenameMaterial(i, was); reused.Remove(i); }
            m.DropUnused(n => ours.Contains(n) && !used.Contains(n)); res.Notes.Add(why);
        }
        for (int pi = 0; pi < pieces.Count; pi++)
        {
            var p = pieces[pi]; if (p.Whole > 0 && res.Refused.Contains(p.Whole)) continue;
            var dm = p.Model.Meshes[p.Mesh];
            string mat = dm.MaterialIndex < p.Model.MaterialNames.Count ? p.Model.MaterialNames[dm.MaterialIndex] : "";
            // 0.4.0: room for all of a whole piece, counted before any of it goes on
            if (p.Whole > 0 && (pi == 0 || pieces[pi - 1].Whole != p.Whole))
            {
                var all = pieces.Skip(pi).TakeWhile(x => x.Whole == p.Whole).ToList();
                int fresh = all.Select(x => (x.Mod, mat: x.Model.MaterialNames.ElementAtOrDefault(x.Model.Meshes[x.Mesh].MaterialIndex) ?? "")).Distinct().Count(x => !m.MaterialNames.Contains(x.mat) || !BodyMaterial.IsMatch(x.mat) ? !(done.TryGetValue(x, out var have) && m.MaterialNames.Contains(have)) : false);
                if (Jewels.Full(m, fresh, all.SelectMany(x => x.Attributes ?? Array.Empty<string>()).Distinct().ToList(), p.Others) is { Length: > 0 } full) { Refuse(p.Whole, $"{p.Name} can't go on{(p.Look.Length > 0 ? " in " + p.Look : "")}: {full}"); continue; }
            }
            if (p.Own) done[(p.Mod + "\0own", mat)] = mat;
            if (!string.IsNullOrEmpty(p.UseMaterial)) { done[(p.Mod + "\0use", mat)] = p.UseMaterial; }
            // 0.2.43: skin (a body material, "/mt_c0101b0001_bibo.mtrl"): the game gives it your own skin - kept by name, not copied
            if (BodyMaterial.IsMatch(mat)) done[(p.Mod, mat)] = mat;
            if (!done.TryGetValue((p.Own ? p.Mod + "\0own" : !string.IsNullOrEmpty(p.UseMaterial) ? p.Mod + "\0use" : p.Mod, mat), out var newName))
            {
                var mtrl = FindMaterial(p, mat, get);
                if (mtrl == null) { res.Notes.Add($"{Short(mat)}: its material file couldn't be found, so that piece wasn't added."); if (p.Whole > 0) Refuse(p.Whole, $"{p.Name} stays off."); continue; }
                MtrlFile mf;
                try { mf = MtrlFile.Read(mtrl); }
                catch (Exception e) { res.Notes.Add($"{Short(mat)}: its material file couldn't be read ({e.Message}), so that piece wasn't added."); if (p.Whole > 0) Refuse(p.Whole, $"{p.Name} stays off."); continue; }
                // its textures: the game's stay as they are; the mod's are copied under new names
                var re = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var t in mf.Textures.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var (tb, fromMod) = get(p.Mod, t.TrimStart('/'));
                    if (tb == null || !fromMod) continue;
                    string to = $"{TextureDir(kind, item, nameRace)}/tlr{k}_{System.IO.Path.GetFileName(t.Replace('\\', '/'))}";
                    re[t] = to;
                    res.Files[to] = tb;
                }
                mf.Retexture(re);
                newName = $"/mt_{nameRace}{rest}_tlr{k}.mtrl";
                var bytes = mf.Write();
                foreach (var (race, v) in places) res.Files[$"{MaterialDir(kind, item, race, v)}/mt_{race}{rest}_tlr{k}.mtrl"] = bytes;
                done[(p.Mod, mat)] = newName;
                k++;
            }
            var keep = p.Tris == null ? null : new HashSet<int>(p.Tris);
            if (p.Whole > 0 && !m.MaterialNames.Contains(newName)) ours.Add(newName); if (p.Whole > 0) Room(newName);
            int nm = m.AppendMesh(new[] { new MdlFile.MeshPart(p.Model, p.Mesh, keep == null ? null : t => keep.Contains(t), p.Attributes ?? Array.Empty<string>()) { Place = p.Place } }, out var why, newName);
            if (nm < 0 && p.Whole > 0) { Refuse(p.Whole, $"{p.Name} can't go on: {why}."); continue; }
            if (nm < 0) { res.Notes.Add($"{Short(mat)}: couldn't be added ({why})."); continue; }
            res.NewMeshes.Add(nm); res.NewFrom.Add(pi);
        }
        // files only a refused piece needed
        if (res.Refused.Count > 0) foreach (var gone in ours.Where(n => !m.MaterialNames.Contains(n))) { string end = System.IO.Path.GetFileName(gone); int u = end.LastIndexOf("_tlr", StringComparison.Ordinal); if (u < 0) continue; string no = end[(u + 1)..^5]; foreach (var f in res.Files.Keys.Where(f => f.EndsWith($"_{no}.mtrl") || System.IO.Path.GetFileName(f).StartsWith(no + "_")).ToList()) res.Files.Remove(f); }
        res.Model = m.Write();
        return res;
    }

    /// <summary>0.3.0: a material file as the merge finds it (HairLook).</summary>
    public static byte[]? MaterialFile(From p, string mat, Func<string, string, (byte[]? bytes, bool fromMod)> get) => FindMaterial(p, mat, get);

    /// <summary>A piece's material file: by its name in a material folder of its item (v0001 first), else - as the game
    /// swaps the race in material names - the same name with the piece's own race, then any race.</summary>
    static byte[]? FindMaterial(From p, string mat, Func<string, string, (byte[]? bytes, bool fromMod)> get)
    {
        if (!mat.StartsWith("/")) return get(p.Mod, mat.TrimStart('/')).bytes;
        var names = new List<string> { mat };
        var rm = RaceName.Match(mat);
        if (rm.Success)
        {
            var mr = Regex.Match(System.IO.Path.GetFileName(p.GamePath), @"^(c\d{4})", RegexOptions.IgnoreCase);
            var order = (mr.Success ? new[] { mr.Groups[1].Value.ToLowerInvariant() } : Array.Empty<string>()).Concat(Races).Distinct();
            foreach (var r in order) names.Add($"/mt_{r}{rm.Groups[2].Value}.mtrl");
        }
        foreach (var n in names.Distinct(StringComparer.OrdinalIgnoreCase))
            for (int v = 1; v <= 30; v++)
            {
                var gp = MaterialGamePath(p.GamePath, n, v);
                if (gp.Length == 0) return null;
                if (get(p.Mod, gp).bytes is { } b) return b;
            }
        return null;
    }

    /// <summary>Where the open piece's own materials are: each race code its material files are named with, and each material
    /// folder (v0001...) - in its mod or in the game. The piece's own name and v0001 when none is found.</summary>
    public static List<(string race, int variant)> Homes(MdlFile target, string targetGamePath, Func<string, bool> exists)
    {
        var res = new List<(string, int)>();
        foreach (var mat in target.MaterialNames)
        {
            var rm = RaceName.Match(mat);
            if (!rm.Success) continue;
            foreach (var race in Races)
                for (int v = 1; v <= 30; v++)
                    if (!res.Contains((race, v)) && exists(MaterialGamePath(targetGamePath, $"/mt_{race}{rm.Groups[2].Value}.mtrl", v))) res.Add((race, v));
        }
        return res;
    }

    public sealed class SavePlan
    {
        public readonly Dictionary<string, byte[]> Files = new(StringComparer.OrdinalIgnoreCase);    // path in the mod -> bytes
        public readonly Dictionary<string, string> Expect = new(StringComparer.OrdinalIgnoreCase);   // path in the mod -> its sha now
    }

    public const string Folder = "tailor_merge";

    /// <summary>What saving a merged piece writes into its mod: the model where it is (modelRel), and the added pieces' files
    /// (game path -> bytes) under tailor_merge/, put into the game from every option that brings the model.</summary>
    /// <param name="switches">0.2.78: the on/off switches (PartSwitches.Attrs, with tag: PartSwitches.Tag) - the options are written once, with both.</param>
    public static SavePlan PlanSave(string modRoot, string modelRel, byte[] model, IReadOnlyDictionary<string, byte[]> files, Func<byte[], string> sha,
                                    string tag = "", IReadOnlyList<(string attr, string name)>? switches = null)
    {
        var plan = new SavePlan();
        var opts = new ModOptions(modRoot);
        var providing = opts.AllProviding(modelRel);
        if (providing.Count == 0 && opts.Default() is { } d) providing.Add(d);
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Expect(string rel) { var full = System.IO.Path.Combine(modRoot, rel); if (System.IO.File.Exists(full)) plan.Expect[rel] = sha(System.IO.File.ReadAllBytes(full)); }
        plan.Files[modelRel] = model; Expect(modelRel);
        foreach (var (gp, bytes) in files)
        {
            string rel = $"{Folder}/{gp}";
            plan.Files[rel] = bytes; Expect(rel);
            foreach (var c in providing) changed.Add(opts.SetFile(c, gp, rel));
        }
        if (tag.Length > 0 && switches != null) changed.UnionWith(PartSwitches.Put(opts, tag, switches));
        foreach (var f in changed) { Expect(f); plan.Files[f] = opts.Bytes(f); }
        return plan;
    }

}
