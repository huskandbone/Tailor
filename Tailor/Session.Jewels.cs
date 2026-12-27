// Tailor 0.4.0 - jewellery on the open piece: the body's own piercings (Neolithe's, since 0.2.78), each group in the look picked (0.4.4; before that
// each single piece), and your own piercings out of any mod. Every piece is one added section of the mashup machinery (Rebuild) with a mark and a switch of its own; the ones
// an earlier save put on are known again by their marks.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Tailor.Core;

namespace Tailor;

public sealed partial class Session
{
    // ------------------------------------------------------------------ what there is
    /// <summary>The piercings this piece of clothing can take, in their groups (null: not looked for yet).</summary>
    public List<Piercings.Spot>? Piercing;
    public bool PiercingBusy;
    public string PiercingNote = "";
    /// <summary>0.4.1: how many piercings of an older Neolithe the outfit came with.</summary>
    public int OlderOnes;
    /// <summary>What the last change also changed, and why.</summary>
    public string PiercingSays = "";
    string _pierceKey = ""; object? _pierceFrom;
    /// <summary>Tops and legs for women (Neolithe is a women's body; Lalafells have their own).</summary>
    public bool TakesPiercings => TakesJewels && BodyFinder.IsWomens(Item!.Race) && !Item.Race.StartsWith("c12", StringComparison.OrdinalIgnoreCase);
    /// <summary>Tops and legs: jewellery goes on the skin they show, or the skin they fit.</summary>
    public bool TakesJewels => Item != null && IsGear && Item.SlotName is "Chest" or "Legs";

    /// <summary>The shape the piece fits: the one picked (or found) on the Size tab, else the closest.</summary>
    public SizeOption? FitsShape => Sizes.FirstOrDefault(o => string.Equals(o.Key, Edit.RefitFrom, StringComparison.OrdinalIgnoreCase)) ?? (MadeFor.Count > 0 && MadeFor[0].idx < Sizes.Count ? Sizes[MadeFor[0].idx] : null);
    string FileOfShape(SizeOption o) => o.Mod.Length == 0 ? Path.Combine(_sizesRoot, o.RelPath) : Path.Combine(_sizesModDir, o.Mod, o.RelPath);

    /// <summary>A piece an earlier save put on: its mark, its first part, its switch's name, and which spot and look it is (null: none of the body's).</summary>
    public sealed record SavedJewel(string Mark, int Lead, int[] Parts, string Name)
    {
        public string? Spot, Look; public string[] Tags = Array.Empty<string>(); public Matrix4x4? Place;
        /// <summary>0.4.4: the single piece of its group it is, from a save before that ("" the whole group, or a piece that is one by itself).</summary>
        public string Side = "";
        /// <summary>Where each single piece of a group sits, when that isn't where the body has it.</summary>
        public IReadOnlyDictionary<string, Matrix4x4?>? Places;
    }
    public List<SavedJewel> SavedJewels = new();
    /// <summary>The marks of the ones taken off, or put on again in another look.</summary>
    public readonly HashSet<string> JewelsOff = new();

    /// <summary>Called while the list is open: looks for the pieces off the game's frame, again when the outfit or its shape changes.</summary>
    public void WantPiercings()
    {
        if (!TakesPiercings || PiercingBusy || SizesBusy || MergeBusy || FitsShape is not { } fits) return;
        var pristine = _beforeMerge ?? Original;
        if (pristine == null || (_pierceKey == fits.Key && ReferenceEquals(_pierceFrom, pristine))) return;
        var item = Item; string root = _sizesRoot, modDir = _sizesModDir, gp = _sizesGamePath; var sizes = Sizes; var packs = _sizesPacks.ToList(); var saved = SavedJewels.ToList();
        var picked = new Dictionary<string, IReadOnlyDictionary<string, List<string>>>(StringComparer.OrdinalIgnoreCase);
        if (_p.Penumbra.PlayerCollection() is { } col) foreach (var p in packs) if (_p.Penumbra.ModSettings(col.id, p.Dir) is { } ms) picked[p.Dir] = ms.choices;
        PiercingBusy = true; _pierceKey = fits.Key; _pierceFrom = pristine;
        Task.Run(() =>
        {
            var found = new List<Piercings.Spot>(); string err = ""; int older = 0;
            try
            {
                var m = MdlFile.Read(pristine); found = Piercings.For(m, modDir, root, sizes, fits, gp, packs, Path.Combine(_p.ConfigDir, "piercings"), picked);
                older = Core.OldPiercings.In(m, gp.EndsWith("_dwn.mdl", StringComparison.OrdinalIgnoreCase), SkinMap.Of(m)).Count(p => p.Is == Core.OldPiercings.What.Old);
                foreach (var s in saved) if (Piercings.Known(found, m, s.Parts, s.Name, Jewels.IsGroup(s.Mark)) is { } k) { s.Spot = k.spot; s.Look = k.look; s.Place = k.place; s.Side = k.side; s.Places = k.places; }
            }
            catch (Exception e) { err = e.Message; Plugin.Log.Warning(e, "Tailor: couldn't look for the piercings"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                PiercingBusy = false;
                if (Item != item) return;
                Piercing = found; OlderOnes = older;
                PiercingNote = err.Length > 0 ? "Couldn't look for the piercings: " + err : "";
                // the shape it fits was changed after some went on: they move to where they are on the new one
                bool moved = false;
                foreach (var a in _merged.Where(a => a.Piercing.Length > 0))
                {
                    if (a.Jewel == 0) { moved |= OldKind(a, found); continue; }
                    if (Piercings.Find(found, a.Spot)?.Looks.FirstOrDefault(l => l.Look.Key == a.Look) is { } o && !string.Equals(o.File, a.SrcFile, StringComparison.OrdinalIgnoreCase)) { Take(a, o); moved = true; }
                }
                if (moved) Rebuild("piercings moved");
            });
        });
    }

    /// <param name="places">Where each single piece of a group goes (null: where they were put before, else where the body has them).</param>
    static void Take(MashAdd a, Piercings.Offer o, IReadOnlyDictionary<string, Matrix4x4?>? places = null)
    {
        places ??= a.Bits.Where(b => b.Side.Length > 0).GroupBy(b => b.Side).ToDictionary(g => g.Key, g => g.First().Place); a.Others = o.Spot.Hangs ? null : o.Spot.Looks.Where(l => l != o).Select(l => (l.Look.Name, l.Materials.ToArray())).ToList(); a.LookName = o.Look.Name;
        a.Src = o.Src; a.SrcFile = o.File; a.GamePath = o.GamePath; a.ModDir = o.Mod; a.Bits = o.BitsAt(places); a.Mesh = a.Bits[0].Mesh; a.Tris = a.Bits[0].Tris; a.Spot = o.Spot.Key; a.Look = o.Look.Key; a.Piercing = o.Kind.Key;
        a.Name = "Piercing: " + o.Spot.Name;
    }
    /// <summary>A whole kind put on by a project from before 0.4.0 (both hips as one): it stays that, on the shape it fits now.</summary>
    static bool OldKind(MashAdd a, List<Piercings.Spot> found)
    {
        var all = Piercings.Singles(found).Where(s => s.Kind.Key == a.Piercing).Select(s => s.At(s.Default)).ToList(); if (all.Count == 0 || string.Equals(all[0].File, a.SrcFile, StringComparison.OrdinalIgnoreCase)) return false;
        var bits = all.SelectMany(o => o.Bits).ToList(); if (bits.Any(b => b.Mesh != bits[0].Mesh)) return false;
        a.Src = all[0].Src; a.SrcFile = all[0].File; a.GamePath = all[0].GamePath; a.ModDir = all[0].Mod; a.Mesh = bits[0].Mesh; a.Tris = bits.SelectMany(b => b.Tris).Distinct().OrderBy(t => t).ToArray(); return true;
    }

    // ------------------------------------------------------------------ what's on
    /// <summary>The kinds an older project put on whole.</summary>
    public IEnumerable<MashAdd> OldPiercings => _merged.Where(a => a.Piercing.Length > 0 && a.Jewel == 0);
    public MashAdd? PiercingOn(string spot) => _merged.FirstOrDefault(a => a.Jewel > 0 && a.Spot == spot);
    public SavedJewel? SavedOn(string spot) => SavedJewels.FirstOrDefault(s => s.Spot == spot && s.Side.Length == 0 && !JewelsOff.Contains(s.Mark));
    /// <summary>A single piece of a group that is on by itself, from 0.4.0 to 0.4.3: in the work here (Add), or on the outfit as it was saved (Saved).</summary>
    public sealed record SinglePiece(Piercings.Spot Side, string Look, MashAdd? Add, SavedJewel? Saved);
    /// <summary>The ones of a group. They stay as they are until something is pressed: then the group goes on in their place.</summary>
    public List<SinglePiece> SinglesOn(Piercings.Spot s) => s.Sides.SelectMany(x => _merged.Where(a => a.Jewel > 0 && a.Spot == x.Key).Select(a => new SinglePiece(x, a.Look, a, null))
        .Concat(SavedJewels.Where(j => j.Side == x.Key && !JewelsOff.Contains(j.Mark)).Select(j => new SinglePiece(x, j.Look ?? x.Default, null, j)))).ToList();
    public bool IsPiercingPart(int part) => SavedJewels.Any(j => j.Parts.Contains(part)) || _merged.Any(a => a.IsPiercing && part >= a.Part && a.Part >= 0 && part < a.Part + a.PartsWide);
    /// <summary>Parts of the model that are pieces of jewellery put on here.</summary>
    public int PiercingCount => _merged.Where(a => a.IsPiercing).Sum(a => a.PartsWide);
    public IEnumerable<MashAdd> OwnPiercings => _merged.Where(a => a.Jewel > 0 && a.Piercing.Length == 0);

    /// <summary>The look a spot has now, and the part it is; null: nothing on it. (own: the outfit had one itself: not Tailor's to change.)</summary>
    public (string look, int part, bool own)? OnSpot(Piercings.Spot s)
    {
        if (PiercingOn(s.Key) is { } a) return (a.Look, a.Part, false);
        if (SavedOn(s.Key) is { } b) return (b.Look ?? s.Default, b.Lead, false);
        if (SinglesOn(s) is { Count: > 0 } few) return (few.GroupBy(x => x.Look).OrderByDescending(g => g.Count()).First().Key, -1, false);
        if (OldPiercings.FirstOrDefault(x => Piercings.OfKind(s, x.Piercing)) is { } o) return (s.Default, o.Part, true);
        return s.Has is { } h && !SavedJewels.Any(x => x.Spot == s.Key) ? (h.Look.Key, -1, true) : null;
    }

    /// <summary>Puts pieces on (a look), takes them off (null) or changes their look. What goes with them by the body's rules changes along.</summary>
    public void SetPiercings(params (string spot, string? look)[] changes)
    {
        if (MergeBusy || Item == null || Piercing is not { } spots) return;
        var there = new Dictionary<string, string>(); var on = new Dictionary<string, string>();
        foreach (var s in spots) if (OnSpot(s) is { } x) (x.own ? there : on)[s.Key] = x.look;
        var was = on; var notes = new List<string>();
        foreach (var (spot, look) in changes)
        {
            if (there.ContainsKey(spot)) continue; var want = new Dictionary<string, string>(on); if (look == null) want.Remove(spot); else want[spot] = look;
            (var next, var say) = Piercings.Settle(spots, on, want, spot, there); on = next; notes.AddRange(say);
        }
        // pressed on a group that has single pieces on: it goes on whole, whatever look they have
        var renew = spots.Where(s => on.ContainsKey(s.Key) && changes.Any(c => c.spot == s.Key && c.look != null) && SinglesOn(s).Count > 0).Select(s => s.Key).ToHashSet();
        PiercingSays = string.Join(" ", notes.Distinct()); if (renew.Count == 0 && was.Count == on.Count && was.All(k => on.TryGetValue(k.Key, out var l) && l == k.Value)) return;
        foreach (var s in spots)
        {
            string? now = on.GetValueOrDefault(s.Key), had = was.GetValueOrDefault(s.Key); if (now == had && !renew.Contains(s.Key)) continue;
            var a = PiercingOn(s.Key); var saved = SavedOn(s.Key); var few = SinglesOn(s); var places = saved?.Places;
            if (few.Count > 0 && now != null) places = few.GroupBy(x => x.Side.Key).ToDictionary(g => g.Key, g => g.First() is { Add: { } add } ? add.Place == null && !Edit.Meshes.ContainsKey(add.Part) ? null : PlaceNow(add) : g.First().Saved is { } j && (j.Place != null || Edit.Meshes.ContainsKey(j.Lead)) ? (j.Place ?? Matrix4x4.Identity) * PlaceNow(j) : (Matrix4x4?)null);
            foreach (var x in few) if (x.Add != null) _merged.Remove(x.Add); else JewelsOff.Add(x.Saved!.Mark);
            if (now == null) { if (a != null) _merged.Remove(a); if (saved != null) JewelsOff.Add(saved.Mark); continue; }
            if (a == null)
            {
                // (one that was taken off and goes on again before a save has its maker's switch as well)
                a = new MashAdd { NewSwitch = true, Group = s.Sides.Count > 0, Tags = saved?.Tags ?? few.SelectMany(x => x.Add?.Tags ?? x.Saved!.Tags).Concat(few.Count > 0 ? Array.Empty<string>() : SavedJewels.Where(j => j.Spot == s.Key).SelectMany(j => j.Tags)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() };
                if (saved != null) { JewelsOff.Add(saved.Mark); a.Jewel = Jewels.NumberOf(saved.Mark); a.Place = saved.Place; a.WasLead = saved.Lead; a.SwitchName = saved.Name; } else a.Jewel = NextJewel();
                PutAdd(a);
            }
            Take(a, s.At(now), places);
        }
        Rebuild(changes.Length == 1 ? changes[0].look == null ? "piercing off" : "piercing on" : "piercings changed");
    }

    /// <summary>A mark's number nothing on this piece has.</summary>
    int NextJewel()
    {
        var used = _merged.Select(a => a.Jewel).Concat(SavedJewels.Where(s => !JewelsOff.Contains(s.Mark)).Select(s => Jewels.NumberOf(s.Mark))).ToHashSet(); int n = 1; while (used.Contains(n)) n++;
        return n;
    }
    /// <summary>Adds a section; jewellery stays last, so the others' numbers don't depend on it.</summary>
    void PutAdd(MashAdd a) { int i = a.Jewel > 0 ? -1 : _merged.FindIndex(x => x.Jewel > 0); if (i < 0) _merged.Add(a); else _merged.Insert(i, a); }

    void PiercingsIn(List<MashAdd> adds, List<string>? notes)
    {
        foreach (var s in SavedJewels.Where(s => JewelsOff.Contains(s.Mark))) { Edit.Switches.Remove(s.Lead); if (!adds.Any(a => a.WasLead == s.Lead)) { Edit.Meshes.Remove(s.Lead); } }
        foreach (var a in adds.Where(a => a.IsPiercing && a.NewSwitch && a.Part >= 0))
        {
            a.NewSwitch = false; Edit.Switches[a.Part] = a.SwitchName.Length > 0 ? a.SwitchName : a.Name;
            if (a.WasLead >= 0 && Edit.Meshes.Remove(a.WasLead, out var e)) Edit.Meshes[a.Part] = e;       // moved here before its look was changed
            a.WasLead = -1;
        }
        var off = adds.Where(a => a.IsPiercing && a.Part < 0).ToList();
        if (off.Count == 0) { if (adds.Any(a => a.IsPiercing)) PiercingNote = ""; return; }
        PiercingNote = "Couldn't go on this piece: " + string.Join(", ", off.Select(a => a.Name.Replace("Piercing: ", ""))) + "." + (notes?.Count > 0 ? " " + string.Join(" ", notes.Distinct()) : "");
        foreach (var a in off) _merged.Remove(a);
    }
    /// <summary>After Reset all edits: the piercings stay on, so they get their switches back.</summary>
    public void SwitchPiercingsAgain()
    {
        foreach (var a in _merged.Where(a => a.IsPiercing && a.Part >= 0)) Edit.Switches[a.Part] = a.SwitchName.Length > 0 ? a.SwitchName : a.Name;
        foreach (var s in SavedJewels.Where(s => !JewelsOff.Contains(s.Mark))) Edit.Switches[s.Lead] = s.Name;
    }

    Dictionary<int, int> _leads = new(); object? _leadsFrom;
    /// <summary>The part a piece of jewellery is edited by (its first), for any of its parts; every other part is its own.</summary>
    public int LeadOf(int part) { if (!ReferenceEquals(_leadsFrom, Model)) { _leads = Model == null ? new() : Jewels.Leads(Model); _leadsFrom = Model; } return _leads.GetValueOrDefault(part, part); }
    /// <summary>A saved piece that was taken off (its part is still there, empty).</summary>
    public bool IsAway(int part) => SavedJewels.Any(j => JewelsOff.Contains(j.Mark) && j.Parts.Contains(part));
    public string NameOf(SavedJewel j) => Edit.Switches.GetValueOrDefault(j.Lead, j.Name);
    /// <summary>What the piece of jewellery a part belongs to is called ("" none).</summary>
    public string JewelName(int part) => _merged.FirstOrDefault(a => a.Jewel > 0 && a.Part >= 0 && part >= a.Part && part < a.Part + a.PartsWide) is { } a ? a.Name : SavedJewels.FirstOrDefault(j => j.Parts.Contains(part)) is { } b ? NameOf(b) : "";
    /// <summary>Where a point of the piece was before any edit; null: a part that was added.</summary>
    public Vector3? AsOpened(int part, int vertex)
    {
        if ((_beforeMerge ?? Original) is not { } pristine || part >= OwnPartCount) return null;
        if (!ReferenceEquals(_openedFrom, pristine)) { var m = MdlFile.Read(pristine); _openedAt = m.LodMeshes(0).Select(mi => m.Element(mi, VUsage.Position) is not { } pe ? Array.Empty<Vector3>() : Enumerable.Range(0, m.Meshes[mi].VertexCount).Select(v => { var p = m.ReadVec(mi, pe, v); return new Vector3(p.X, p.Y, p.Z); }).ToArray()).ToList(); _openedFrom = pristine; }
        return part >= 0 && vertex < _openedAt[part].Length ? _openedAt[part][vertex] : null;
    }
    List<Vector3[]> _openedAt = new(); object? _openedFrom;

    /// <summary>A kind a project from before 0.4.0 put on whole: the group as it is now, or off.</summary>
    public void RenewOld(MashAdd a, bool on)
    {
        if (MergeBusy || a.Jewel > 0) return; _merged.Remove(a); var to = on ? Piercing?.Where(x => Piercings.OfKind(x, a.Piercing) && x.Has == null).Select(x => (x.Key, (string?)x.Default)).ToArray() : null;
        if (to is { Length: > 0 }) SetPiercings(to); else Rebuild("piercing off");
    }
    public void NameJewel(MashAdd a, string name) { a.Name = a.SwitchName = name; if (a.Part >= 0) { Edit.Switches[a.Part] = name; Changed(); } }
    public void TakeJewelOff(MashAdd a) { if (MergeBusy || !_merged.Remove(a)) return; Rebuild("piercing off"); }
    /// <summary>One an earlier save put on: off, or back.</summary>
    public void ShowSaved(SavedJewel j, bool on)
    {
        if (MergeBusy) return; if (on) { if (_merged.Any(a => a.Jewel == Jewels.NumberOf(j.Mark))) { JewelNote = "Its place was given to another piece. Take that off first."; return; } JewelsOff.Remove(j.Mark); Edit.Switches[j.Lead] = j.Name; } else JewelsOff.Add(j.Mark);
        Rebuild(on ? "piercing on" : "piercing off");
    }

    // ------------------------------------------------------------------ their look
    /// <summary>The body mod that's on brings every material the pieces wear, so they follow the colour picked in it.</summary>
    public bool PiercingLookOn = true;
    public string PiercingColour = "";

    /// <summary>What the pieces have to bring themselves: the body's materials and textures that no body mod that's on brings (each by itself: another
    /// version may bring the metal and not the stones). Any thread but the game's.</summary>
    Dictionary<string, byte[]> PierceLook(List<MashAdd> adds, string modDirAll, IReadOnlyList<string> packs, IReadOnlyDictionary<string, Dictionary<string, List<string>>> picked)
    {
        var res = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase); string colour = "";
        foreach (var g in adds.Where(a => a.IsPiercing).GroupBy(a => a.ModDir))
        {
            var mats = g.SelectMany(a => Piercings.MaterialsOf(a.Src, a.Bits.Count > 0 ? a.Bits.Select(b => b.Mesh) : new[] { a.Mesh })).Distinct().Where(n => Piercings.BodyMaterialPath(n).Length > 0 && !BodySurface.IsSkinMaterial(n)).ToList();
            // (a piece out of an outfit wears a body mod's metal, which that outfit may not bring)
            foreach (var dir in new[] { g.Key }.Concat(packs).Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (mats.Count == 0) break;
                try
                {
                    var files = Piercings.Look(Path.Combine(modDirAll, dir), picked.GetValueOrDefault(dir), mats, null, out var c); if (c.Length > 0) colour = c;
                    mats.RemoveAll(n => files.ContainsKey(Piercings.BodyMaterialPath(n))); foreach (var (gp, b) in files) res.TryAdd(gp, b);
                }
                catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: couldn't read the piercings' look in {dir}"); }
            }
        }
        if (res.Count > 0)
        {
            var given = _p.Framework.RunOnFrameworkThread(() => res.Keys.Where(gp => GivenByBody(gp, modDirAll, packs)).ToList()).GetAwaiter().GetResult();
            foreach (var gp in given) res.Remove(gp);
        }
        PiercingColour = colour; PiercingLookOn = res.Count == 0;
        return res;
    }
    /// <summary>Game thread: a body mod that's on puts this file in the game (an outfit's own copy doesn't count: it goes with that outfit).</summary>
    internal bool GivenByBody(string gamePath, string modDirAll, IReadOnlyList<string> packs)
    {
        var f = _p.Penumbra.ResolvePlayer(gamePath); if (!Path.IsPathRooted(f) || !File.Exists(f)) return false; f = Path.GetFullPath(f);
        return packs.Any(d => f.StartsWith(Path.GetFullPath(Path.Combine(modDirAll, d)).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The skins jewellery lies on: the outfit's own, then the body's it fits (where the outfit shows none).</summary>
    OwnJewels.BodyMap SkinsFor(byte[] pristine, string shapeFile)
    {
        MdlFile? shape = null; try { if (File.Exists(shapeFile)) shape = MdlFile.Read(File.ReadAllBytes(shapeFile)); } catch { }
        return new OwnJewels.BodyMap(MdlFile.Read(pristine), shape);
    }
    /// <summary>Gives new pieces the weights of the skin at their spot.</summary>
    static byte[] Riding(byte[] model, string shapeFile)
    {
        var m = MdlFile.Read(model); if (Jewels.On(m).Count == 0) return model; var own = new BodySurface(); own.Add(m, "own", BodySurface.SkinOf(m)); own.Build(); var skins = new List<BodySurface> { own };
        if (File.Exists(shapeFile)) { var b = MdlFile.Read(File.ReadAllBytes(shapeFile)); var s = new BodySurface(); s.Add(b, "shape", BodySurface.SkinOf(b)); s.Build(); skins.Add(s); }
        return Jewels.Ride(m, skins) > 0 ? m.Write() : model;
    }

    // ------------------------------------------------------------------ your own piercings
    public OwnJewels.Store MyPiercings => _mine ??= new OwnJewels.Store(_p.ConfigDir); OwnJewels.Store? _mine;
    /// <summary>A model your own piercing is picked out of.</summary>
    public sealed class JewelChoice { public string ModDir = "", ModName = "", RelPath = "", GamePath = "", Note = ""; public MdlFile? Model; public List<OwnJewels.Piece> Pieces = new(); public readonly HashSet<int> Picked = new(); }
    public JewelChoice? JewelFrom;
    /// <summary>Where the next one goes: "" where it sits in its own model, "click" on the spot clicked in the body view, else one of the body's spots.</summary>
    public string JewelTo = "";
    /// <summary>The spot clicked on the skin (as opened, before any edit).</summary>
    public Vector3? JewelSpot;
    public bool JewelBothSides;
    /// <summary>The next click in the body view picks the spot.</summary>
    public bool JewelClick;
    public string JewelNote = ""; public bool JewelBusy;

    public void LoadJewelFrom(string modDir, string modName, ModModel mm)
    {
        var wait = JewelFrom = new JewelChoice { ModDir = modDir, ModName = modName, RelPath = mm.RelPath, GamePath = mm.GamePaths.FirstOrDefault() ?? "", Note = "Reading the mod..." }; string root = Path.Combine(_p.Penumbra.ModDirectory(), modDir); JewelNote = "";
        Task.Run(() =>
        {
            var c = new JewelChoice { ModDir = modDir, ModName = modName, RelPath = wait.RelPath, GamePath = wait.GamePath };
            try { c.Model = MdlFile.Read(File.ReadAllBytes(Path.Combine(root, mm.RelPath))); c.Pieces = OwnJewels.In(c.Model, new ModOptions(root)); if (c.Pieces.Count == 0) c.Note = "Nothing small enough to be a piercing in this model."; }
            catch (Exception e) { c.Model = null; c.Note = "Couldn't read that model: " + e.Message; }
            _p.Framework.RunOnFrameworkThread(() => { if (JewelFrom == wait) JewelFrom = c; });
        });
    }

    /// <summary>Puts the ticked pieces on, each as one of your own piercings.</summary>
    public void AddJewels()
    {
        if (Item == null || JewelFrom is not { Model: not null } c || c.Picked.Count == 0 || MergeBusy || JewelBusy) return;
        var picked = c.Picked.OrderBy(i => i).Where(i => i < c.Pieces.Count).Select(i => c.Pieces[i]).ToList(); string to = JewelTo; var spotAt = JewelSpot; bool both = JewelBothSides;
        if (to == "click" && spotAt == null) { JewelNote = "Click the spot on the skin in the body view first."; return; }
        var known = to is "" or "click" ? null : Piercings.Find(Piercing ?? new(), to) is { } ks ? ks.At(ks.Default) : null;
        string file = Path.Combine(_p.Penumbra.ModDirectory(), c.ModDir, c.RelPath);
        InSkin(skins =>
        {
            var res = new List<MashAdd>();
            foreach (var p in picked)
            {
                var pts = OwnJewels.PointsOf(c.Model!, p.Bits); Matrix4x4? place = null;
                if (to.Length == 0 && !OwnJewels.LiesOn(pts, skins.Skin)) throw new InvalidOperationException($"{p.Name} doesn't lie on this body where it is. Pick a spot for it.");
                if (to.Length > 0) place = OwnJewels.PlaceOn(pts, OwnJewels.Outward(pts, skins.Skin), skins.Skin, known != null ? OwnJewels.Spot(known.Points(), skins.Skin) : spotAt!.Value);
                MashAdd One(Matrix4x4? at, string name) => new() { Src = c.Model!, SrcFile = file, GamePath = c.GamePath, ModDir = c.ModDir, ModName = c.ModName, Bits = p.Bits, Mesh = p.Bits[0].Mesh, Tris = p.Bits[0].Tris, PieceName = p.Name, Name = name, Place = at, NewSwitch = true };
                res.Add(One(place, p.Name)); if (both) res.Add(One(OwnJewels.OtherSide(place ?? Matrix4x4.Identity), p.Name + ", other side"));
            }
            return res;
        }, () => c.Picked.Clear());
    }

    /// <summary>Works out pieces on the skins off the game's frame, then puts them on.</summary>
    void InSkin(Func<OwnJewels.BodyMap, List<MashAdd>> make, Action? then = null)
    {
        var item = Item!; var pristine = _beforeMerge ?? Original!; string shape = FitsShape is { } f ? FileOfShape(f) : ""; int run = _openRun; JewelBusy = true; JewelNote = "";
        Task.Run(() =>
        {
            var res = new List<MashAdd>(); string err = ""; try { var skins = SkinsFor(pristine, shape); if (skins.Skin.Empty) throw new InvalidOperationException("there's no skin here to put it on: this outfit shows none, and the body it fits isn't known"); res = make(skins); }
            catch (Exception e) { err = e.Message; if (e is not InvalidOperationException) Plugin.Log.Warning(e, "Tailor: couldn't place a piercing"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                JewelBusy = false; if (Item != item || _openRun != run) return; if (err.Length > 0) { JewelNote = err.EndsWith('.') ? err : err + "."; return; }
                if (MergeBusy) { JewelNote = "Still making the last change: press it again in a moment."; return; }
                foreach (var a in res) { a.Jewel = NextJewel(); PutAdd(a); } then?.Invoke(); if (res.Count > 0) Rebuild(res.Count == 1 ? "piercing on" : "piercings on");
            });
        });
    }

    /// <summary>A piece with everything done to it here: the move that takes it from its own model to where it is now.</summary>
    Matrix4x4 PlaceNow(MashAdd a)
    {
        var at = a.Place ?? Matrix4x4.Identity; if (Model == null || a.Part < 0 || !Edit.Meshes.TryGetValue(a.Part, out var e)) return at;
        return at * GearEditor.PartXform(Model, e, a.Part);
    }
    Matrix4x4 PlaceNow(SavedJewel j) => Model != null && Edit.Meshes.TryGetValue(j.Lead, out var e) ? GearEditor.PartXform(Model, e, j.Lead) : Matrix4x4.Identity;
    /// <summary>0.4.1: the same for one an earlier save put on: taken off this outfit as it was opened.</summary>
    public void OtherSideToo(SavedJewel j)
    {
        if (MergeBusy || Item is not { } item || (_beforeMerge ?? Original) is not { } pristine) return; var m = MdlFile.Read(pristine); var lod = m.LodMeshes(0).ToList(); var bits = j.Parts.Select(p => new Piercings.Bits(lod[p], Enumerable.Range(0, (int)m.Meshes[lod[p]].IndexCount / 3).ToArray())).ToList(); string name = NameOf(j);
        PutAdd(new MashAdd { Src = m, SrcFile = "", GamePath = item.GamePaths.FirstOrDefault() ?? "", ModDir = item.ModDir, ModName = item.ModName, Bits = bits, Mesh = bits[0].Mesh, Tris = bits[0].Tris, PieceName = name, Name = name + ", other side", Place = OwnJewels.OtherSide(PlaceNow(j)), Tags = j.Tags, NewSwitch = true, Jewel = NextJewel() });
        Rebuild("the other side too");
    }
    public void KeepJewel(SavedJewel j)
    {
        if (Item is not { } item || JewelBusy) return; var place = PlaceNow(j); string name = NameOf(j); var m = MdlFile.Read(File.ReadAllBytes(item.FullPath)); var bits = OwnJewels.Marked(m, j.Mark); if (bits.Count == 0) { JewelNote = "The file on disk doesn't have it. Open the piece again."; return; }
        Keep(new OwnJewels.Kept { Name = name, ModDir = item.ModDir, ModName = item.ModName, RelPath = item.RelPath, GamePath = item.GamePaths.FirstOrDefault() ?? "", Piece = name, Mark = j.Mark, Bits = bits.Select(b => new ProjectBits { Mesh = b.Mesh, Tris = b.Tris }).ToList() }, m, bits, place);
    }
    public void OtherSideToo(MashAdd a)
    {
        if (MergeBusy || a.Jewel == 0) return; var at = OwnJewels.OtherSide(PlaceNow(a));
        PutAdd(new MashAdd { Src = a.Src, SrcFile = a.SrcFile, GamePath = a.GamePath, ModDir = a.ModDir, ModName = a.ModName, Bits = a.Bits, Mesh = a.Mesh, Tris = a.Tris, PieceName = a.PieceName, Name = a.Name + ", other side", Place = at, Tags = a.Tags, NewSwitch = true, Jewel = NextJewel() });
        Rebuild("the other side too");
    }
    /// <summary>Keeps one of your own in My piercings, as it sits now.</summary>
    public void KeepJewel(MashAdd a, string name)
    {
        if (Item == null || JewelBusy) return; var place = PlaceNow(a);
        Keep(new OwnJewels.Kept { Name = name.Trim().Length > 0 ? name.Trim() : a.Name, ModDir = a.ModDir, ModName = a.ModName, RelPath = Path.GetRelativePath(Path.Combine(_p.Penumbra.ModDirectory(), a.ModDir), a.SrcFile), GamePath = a.GamePath, Piece = a.PieceName, Bits = a.Bits.Select(b => new ProjectBits { Mesh = b.Mesh, Tris = b.Tris }).ToList() }, a.Src, a.Bits, place);
    }
    void Keep(OwnJewels.Kept k, MdlFile src, IReadOnlyList<Piercings.Bits> bits, Matrix4x4 place)
    {
        InSkin(skins => { var pts = OwnJewels.PointsOf(src, bits); k.Points = pts.Count; k.Seat = OwnJewels.KeepSeat(pts, place, skins); return new(); }, () =>
        {
            try { MyPiercings.All.Add(k); MyPiercings.Save(); JewelNote = $"{k.Name} is in My piercings now. It needs {k.ModName} to stay in your mods."; }
            catch (Exception e) { MyPiercings.All.Remove(k); JewelNote = "Couldn't keep it: " + e.Message; }
        });
    }
    public void ForgetJewel(OwnJewels.Kept k) { MyPiercings.All.Remove(k); try { MyPiercings.Save(); } catch (Exception e) { JewelNote = "Couldn't save the list: " + e.Message; } }
    /// <summary>Puts one of My piercings on this piece, where it sat on the skin.</summary>
    public void AddKept(OwnJewels.Kept k)
    {
        if (Item == null || MergeBusy || JewelBusy) return; string modDir = _p.Penumbra.ModDirectory();
        InSkin(skins =>
        {
            var (m, bits, why) = OwnJewels.Find(k, modDir); if (m == null) throw new InvalidOperationException(why);
            return new() { new MashAdd { Src = m, SrcFile = Path.Combine(modDir, k.ModDir, k.RelPath), GamePath = k.GamePath, ModDir = k.ModDir, ModName = k.ModName, Bits = bits, Mesh = bits[0].Mesh, Tris = bits[0].Tris, PieceName = k.Piece, Name = k.Name, Place = OwnJewels.PutSeat(k.Seat, skins), NewSwitch = true } };
        });
    }
}
