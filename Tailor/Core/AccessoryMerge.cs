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
        public string Label => $"{Short(Material)} ({Triangles:N0} triangles){(Attributes.Count > 0 ? " - " + string.Join(", ", Attributes) : "")}";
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
            res.Add(new Piece(mi, mat, tris, Enumerable.Range(me.SubMeshIndex, me.SubMeshCount).Where(si => si < m.Submeshes.Count).SelectMany(si => m.AttributesOf(m.Submeshes[si].AttributeMask)).Distinct().ToList()));
        }
        return res;
    }

    static readonly Regex ItemPath = new(@"^chara/(accessory|equipment)/([ae]\d{4})/", RegexOptions.IgnoreCase);

    /// <summary>Whether a piece (by its game path) can take pieces from other mods: accessories and gear.</summary>
    public static bool CanTake(string gamePath) => ItemPath.IsMatch(gamePath.Replace('\\', '/'));

    /// <summary>Where a model's material file is (gamePath: the model's own game path): a short name ("/mt_...mtrl") sits in
    /// the item's material folder of a variant (v0001...); a full path is where it says.</summary>
    public static string MaterialGamePath(string modelGamePath, string material, int variant)
    {
        var m = ItemPath.Match(modelGamePath.Replace('\\', '/'));
        if (!material.StartsWith("/")) return material.TrimStart('/');
        if (!m.Success) return "";
        return $"chara/{m.Groups[1].Value.ToLowerInvariant()}/{m.Groups[2].Value.ToLowerInvariant()}/material/v{variant:D4}/{material.TrimStart('/')}";
    }

    /// <summary>One piece to add: the model it's from, that model's game path, which part.</summary>
    public sealed record From(MdlFile Model, string GamePath, int Mesh, string Mod);

    public sealed class Result
    {
        public byte[] Model = Array.Empty<byte>();
        /// <summary>Files the added pieces need, by game path (their materials under the open piece's item, and the textures
        /// that came from their mods).</summary>
        public readonly Dictionary<string, byte[]> Files = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<int> NewMeshes = new();
        public readonly List<string> Notes = new();
    }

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
        if (!tm.Success) throw new InvalidOperationException("Only accessories and gear can take pieces from other mods.");
        string kind = tm.Groups[1].Value.ToLowerInvariant(), item = tm.Groups[2].Value.ToLowerInvariant();
        // the new materials' names: like the open piece's own ("/mt_c0801a0053_ear_a.mtrl" -> "/mt_c0801a0053_ear_tlr1.mtrl")
        var own = m.MaterialNames.Select(n => Regex.Match(n, @"^/mt_(c\d{4})([ae]\d{4}_[a-z]{3})", RegexOptions.IgnoreCase)).FirstOrDefault(x => x.Success);
        var modelRace = Regex.Match(System.IO.Path.GetFileName(targetGamePath), @"^(c\d{4})", RegexOptions.IgnoreCase);
        string nameRace = own != null ? own.Groups[1].Value.ToLowerInvariant() : modelRace.Success ? modelRace.Groups[1].Value.ToLowerInvariant() : "c0101";
        string rest = own != null ? own.Groups[2].Value.ToLowerInvariant() : $"{item}_{System.IO.Path.GetFileNameWithoutExtension(targetGamePath).Split('_').LastOrDefault() ?? "acc"}";
        var places = homes.Count > 0 ? homes : new List<(string race, int variant)> { (nameRace, 1) };
        int k = 1;
        while (m.MaterialNames.Any(n => n.Equals($"/mt_{nameRace}{rest}_tlr{k}.mtrl", StringComparison.OrdinalIgnoreCase))) k++;
        var done = new Dictionary<(string mod, string material), string>();      // a material shared by several pieces goes once
        foreach (var p in pieces)
        {
            var dm = p.Model.Meshes[p.Mesh];
            string mat = dm.MaterialIndex < p.Model.MaterialNames.Count ? p.Model.MaterialNames[dm.MaterialIndex] : "";
            if (!done.TryGetValue((p.Mod, mat), out var newName))
            {
                var mtrl = FindMaterial(p, mat, get);
                if (mtrl == null) { res.Notes.Add($"{Short(mat)}: its material file couldn't be found, so that piece wasn't added."); continue; }
                MtrlFile mf;
                try { mf = MtrlFile.Read(mtrl); }
                catch (Exception e) { res.Notes.Add($"{Short(mat)}: its material file couldn't be read ({e.Message}), so that piece wasn't added."); continue; }
                // its textures: the game's stay as they are; the mod's are copied under new names
                var re = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var t in mf.Textures.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var (tb, fromMod) = get(p.Mod, t.TrimStart('/'));
                    if (tb == null || !fromMod) continue;
                    string to = $"chara/{kind}/{item}/texture/tlr{k}_{System.IO.Path.GetFileName(t.Replace('\\', '/'))}";
                    re[t] = to;
                    res.Files[to] = tb;
                }
                mf.Retexture(re);
                newName = $"/mt_{nameRace}{rest}_tlr{k}.mtrl";
                var bytes = mf.Write();
                foreach (var (race, v) in places) res.Files[$"chara/{kind}/{item}/material/v{v:D4}/mt_{race}{rest}_tlr{k}.mtrl"] = bytes;
                done[(p.Mod, mat)] = newName;
                k++;
            }
            int nm = m.AppendMesh(p.Model, p.Mesh, null, null, out var why, newName);
            if (nm < 0) { res.Notes.Add($"{Short(mat)}: couldn't be added ({why})."); continue; }
            res.NewMeshes.Add(nm);
        }
        res.Model = m.Write();
        return res;
    }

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
    public static SavePlan PlanSave(string modRoot, string modelRel, byte[] model, IReadOnlyDictionary<string, byte[]> files, Func<byte[], string> sha)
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
        foreach (var f in changed) { Expect(f); plan.Files[f] = opts.Bytes(f); }
        return plan;
    }

}
