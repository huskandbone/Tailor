// Tailor 0.3.0 - the hair extras on the open piece: the ear holes covered, added hair made to sway, its look matched. All of it is worked out in the
// background with the rest of the mashup (Rebuild), can be stopped, and is off until it's asked for.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Tailor.Core;

namespace Tailor;

public sealed partial class Session
{
    // ------------------------------------------------------------------ stop and progress
    CancellationTokenSource? _extras;
    /// <summary>What's being worked on now, for the window ("" nothing that takes long).</summary>
    public volatile string ExtraStep = "";
    CancellationToken NewExtras() { _extras = new CancellationTokenSource(); ExtraStep = ""; _made.Begin(new Choices(this)); return _extras.Token; }
    /// <summary>Ends the mashup being made at its next step; the piece stays as it was before.</summary>
    public void StopExtras() { try { _extras?.Cancel(); } catch { } ExtraStep = ""; }
    void ExtrasDone() { ExtraStep = ""; _made.Done(); if (_hold.Open) { _hold.Made(); ProjectNote = _pickedNote; } }
    /// <summary>Stopped: every choice goes back to what the piece on screen was made with.</summary>
    void ExtrasStopped()
    {
        ExtraStep = ""; if (_hold.StopKeeps) return;      // 0.3.2: a project being put back: its choices stay (they were emptied, and the project with them)
        (_made.Now ?? new Choices(null)).PutBack(this); MergeNote = "Stopped. The hair is as it was before."; _projVer++;
    }
    readonly ProjectHold _hold = new();
    /// <summary>A project was being put back and it was stopped, or didn't work: it can be tried again.</summary>
    public bool PutBackEnded => _hold.Open && !MergeBusy && Item != null;
    public void PutBackAgain() { if (PutBackEnded) Rebuild("picked up"); }
    readonly MadeWith<Choices> _made = new();
    void ForgetExtras() { StopExtras(); _made.Forget(); _hold.Made(); Ear = new(); EarSays = ""; _earWaits = false; SeamsHidden = false; }

    /// <summary>The mashup's choices at one moment.</summary>
    sealed class Choices
    {
        readonly List<(MashAdd a, bool front, bool shorts, bool scalp, bool side, bool look, bool onBase, bool sway, float much, bool match, float shade, float high, int[]? tris, Action jewel)> _adds = new();
        readonly List<int> _off = new(); readonly List<string> _jewels = new(); readonly List<HairMashup.CutMark> _cuts = new(); readonly EarCoverSettings _ear = new();
        public Choices(Session? s)
        {
            if (s == null) return;
            foreach (var a in s._merged) _adds.Add((a, a.FrontOnly, a.ShortOnly, a.NoScalp, a.SideOnly, a.OwnLook, a.OnBaseBones, a.Sway, a.SwayMuch, a.Match, a.MatchShade, a.MatchHigh, a.Tris, a.KeepJewel()));
            _off.AddRange(s.MashOff); _jewels.AddRange(s.JewelsOff); _cuts.AddRange(s.MashCuts); _ear = s.Ear.Clone();
        }
        public void PutBack(Session s)
        {
            s._merged.Clear(); foreach (var x in _adds) { (x.a.FrontOnly, x.a.ShortOnly, x.a.NoScalp, x.a.SideOnly, x.a.OwnLook, x.a.OnBaseBones, x.a.Sway, x.a.SwayMuch, x.a.Match, x.a.MatchShade, x.a.MatchHigh, x.a.Tris) = (x.front, x.shorts, x.scalp, x.side, x.look, x.onBase, x.sway, x.much, x.match, x.shade, x.high, x.tris); s._merged.Add(x.a); }
            s.MashOff.Clear(); foreach (int i in _off) s.MashOff.Add(i); s.JewelsOff.Clear(); s.JewelsOff.UnionWith(_jewels);
            s.MashCuts.Clear(); s.MashCuts.AddRange(_cuts); s.Ear = _ear.Clone();
        }
    }

    // ------------------------------------------------------------------ ear holes
    public EarCoverSettings Ear = new();
    public string EarSays = "";
    bool _earWaits;
    readonly MashAdd[] _covers = { new() { Cover = true, Name = "Ear cover, left" }, new() { Cover = true, Name = "Ear cover, right" } };
    public bool IsEarCover(int part) => _partsNow != null && _partsNow.TryGetValue(part, out var a) && a.Cover;
    public IReadOnlyList<MashAdd> EarCovers => _partsNow == null ? Array.Empty<MashAdd>() : _partsNow.Values.Where(a => a.Cover).ToList();

    /// <summary>The ear settings changed: the hair is made again with them. The first press keeps a copy of the work before it.</summary>
    public void SetEar(EarCoverSettings s)
    {
        if (!IsHair || s.Key == Ear.Key) return;
        if (s.On != Ear.On) KeepCopy(s.On ? "before covering the ear holes" : "before taking the ear covers off");
        bool made = s.On || Ear.On; Ear = s; if (!s.On) EarSays = "";
        if (made) Rebuild(s.On ? "ear holes covered" : "ear covers off");
    }

    /// <summary>Background: the model with its ear covers added (the same model when there's no hole).</summary>
    static byte[] WithEarCover(byte[] model, string gamePath, string modDir, EarCoverSettings s, HairRig? rig, CancellationToken ct, out EarCover.Result res, out int[] sides)
    {
        var hair = MdlFile.Read(model); res = EarCover.Make(hair, s, EarCover.SpotOf(hair, rig), ct); sides = Array.Empty<int>();
        if (res.Patches.Count == 0) return model;
        var froms = res.Patches.Select(p => new AccessoryMerge.From(p.Model, gamePath, p.Mesh, modDir) { Tris = p.Tris, Own = true, Attributes = p.Attributes }).ToList();
        var r = AccessoryMerge.Merge(model, gamePath, froms, (_, _) => (null, false), Array.Empty<(string, int)>());
        if (r.Files.Count > 0) throw new InvalidOperationException("the ear cover couldn't use the hair's own material");
        var got = res.Patches; sides = r.NewFrom.Take(r.NewMeshes.Count).Select(i => got[i].Side).ToArray();
        return sides.Length > 0 ? r.Model : model;
    }

    /// <summary>Game thread: the covers that went in, with the part numbers they have now.</summary>
    List<MashAdd> CoversIn(int[] sides, int first)
    {
        foreach (var c in _covers) c.Part = -1;
        for (int i = 0; i < sides.Length; i++) _covers[sides[i] > 0 ? 0 : 1].Part = first + i;
        return _covers.Where(c => c.Part >= 0).ToList();
    }

    /// <summary>Game thread: a new cover takes its weights the way the hair it's copied from does.</summary>
    void CoversLike(EarCover.Result? made, List<MashAdd> covers)
    {
        if (made == null) return;
        foreach (var c in covers)
        {
            var p = made.Patches.First(x => x.Side > 0 == ReferenceEquals(c, _covers[0]));
            if (!Edit.Meshes.ContainsKey(c.Part) && Edit.Meshes.TryGetValue(p.Part, out var like) && like.Source != HairSource.Same) Edit.Meshes[c.Part] = new MeshEdit { Source = like.Source };
        }
    }

    // ------------------------------------------------------------------ added hair made to sway
    /// <summary>What an added section moves with: 0 this hair's bones, 1 the ones it came with, 2 ones made for it.</summary>
    public static int SwayWay(MashAdd a) => a.Sway ? 2 : a.OnBaseBones ? 0 : 1;
    public void SetSway(MashAdd a, int way, float much)
    {
        much = Math.Clamp(much, AddedSway.MuchMin, AddedSway.MuchMax); if (SwayWay(a) == way && (way != 2 || a.SwayMuch == much)) return;
        if (SwayWay(a) != way) KeepCopy("before changing how an added section sways");
        a.Sway = way == 2; a.SwayMuch = much; if (way != 2) a.OnBaseBones = way == 0; else a.OnBaseBones = false;
        Rebuild(way switch { 0 => "on this hair's bones", 1 => "on its own bones", _ => "made to sway" });
    }

    /// <summary>Background: the sections made to sway get their weights and bones; one that can't stays as it came and says why.</summary>
    void MakeSway(List<MashAdd> adds, List<AccessoryMerge.From> froms, List<int> fromAdd, Dictionary<MashAdd, float> sway, HairRig? rig, string race,
                  Func<MashBones, HairBoneFiles?, HairBoneFiles>? join, ref MashBones mash, Dictionary<MashAdd, (string says, bool all)> brought, Dictionary<MashAdd, string> says, CancellationToken ct)
    {
        var kits = new Dictionary<int, (byte[], byte[])?>();
        (byte[] sklb, byte[] phyb)? Kit(int n)
        {
            if (kits.TryGetValue(n, out var k)) return k;
            var a = ReadGameFile("", Est.SkeletonPath(race, n)); var b = ReadGameFile("", Est.PhysicsPath(race, n)); return kits[n] = a != null && b != null ? (a, b) : null;
        }
        int done = 0; ExtraStep = "Making added hair sway...";
        for (int j = 0; j < froms.Count; j++)
        {
            var a = adds[fromAdd[j]]; if (!sway.TryGetValue(a, out float much)) continue; ct.ThrowIfCancellationRequested();
            ExtraStep = $"Making added hair sway ({++done} of {sway.Count})...";
            if (rig == null) { says[a] = "It stays as it came: your hair bones aren't read yet."; continue; }
            if (join == null) { says[a] = "It stays as it came: the game has no place for new bones on this hairstyle."; continue; }
            AddedSway.Result r;
            try { r = AddedSway.Make(froms[j].Model, froms[j].Mesh, froms[j].Tris, rig, Kit, much, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { Plugin.Log.Warning(e, $"Tailor: {a.Name}: couldn't make it sway"); says[a] = "It stays as it came: the game's hair bones couldn't be read."; continue; }
            says[a] = r.Says; if (r.Model == null) continue;
            var rides = MashBones.Rides(r.Model, froms[j].Mesh, froms[j].Tris).Where(n => HairRig.ExParts(n) != null).ToHashSet(StringComparer.Ordinal);
            var trial = mash.Copy(); var names = trial.Add(rides, r.Kits);
            try { if (rides.Any(n => !names.ContainsKey(n))) throw new InvalidOperationException("a bone is missing"); join(trial, null); }
            catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: {a.Name}: couldn't bring the bones to sway on"); says[a] = "It stays as it came: its new bones couldn't be joined to this hair's."; continue; }
            mash = trial; froms[j] = froms[j] with { Model = MashBones.Renamed(r.Model, names) };
            brought[a] = (string.Join(", ", rides.Select(n => "h" + HairRig.ExParts(n)!.Value.num).Distinct().OrderBy(x => x)), true);
        }
    }

    // ------------------------------------------------------------------ an added section's look matched to this hair's
    static string MaterialOf(MashAdd a) => a.Src.Meshes[a.Mesh].MaterialIndex is var i && i < a.Src.MaterialNames.Count ? a.Src.MaterialNames[i] : "";
    /// <summary>Matches a section that keeps its own colour (and the others on the same material, which share its texture).</summary>
    public void SetMatch(MashAdd a, bool on, float shade, float high)
    {
        if (a.Match == on && (!on || a.MatchShade == shade && a.MatchHigh == high)) return; if (a.Match != on) KeepCopy("before matching an added section's look");
        string mat = MaterialOf(a); foreach (var x in _merged.Where(x => x == a || x.Hair && x.OwnLook && x.ModDir == a.ModDir && MaterialOf(x) == mat)) { x.Match = on; x.MatchShade = Math.Clamp(shade, 0f, 1f); x.MatchHigh = Math.Clamp(high, 0f, 1f); }
        Rebuild(on ? "look matched" : "look as it came");
    }

    void MatchLooks(AccessoryMerge.Result r, string gp, string modDir, List<MashAdd> adds, List<int> fromAdd, Dictionary<MashAdd, (float shade, float high)> match, Func<string, string, (byte[]?, bool)> get, Dictionary<MashAdd, string> says, CancellationToken ct)
    {
        ExtraStep = "Matching the added hair's look..."; var of = new Dictionary<int, MashAdd>(); for (int j = 0; j < r.NewMeshes.Count; j++) of[r.NewMeshes[j]] = adds[fromAdd[r.NewFrom[j]]];
        var sets = of.Where(x => match.ContainsKey(x.Value)).GroupBy(x => (x.Value.ModDir, MaterialOf(x.Value))).Select(g => g.ToList()).ToList();
        try
        {
            var said = HairLook.Match(r, gp, modDir, sets.Select(g => new HairLook.Ask(g.Select(x => x.Key).ToList(), match[g[0].Value].shade, match[g[0].Value].high)).ToList(), mi => of[mi].ModDir, get, ct);
            for (int i = 0; i < sets.Count; i++) foreach (var x in sets[i]) says[x.Value] = said[i];
        }
        catch (Exception e) when (e is not OperationCanceledException) { Plugin.Log.Warning(e, "Tailor: couldn't match the added hair's look"); foreach (var a in match.Keys) says[a] = "Not matched: its textures couldn't be read."; }
    }

    // ------------------------------------------------------------------ too many materials
    string _matKey = "", _matSays = ""; byte[]? _matOf; List<string> _matOwn = new();
    /// <summary>A warning when the hair with what's added (and what's ticked to add) has more materials than is safe ("" fine).</summary>
    public string MaterialWarning()
    {
        if (!IsHair || Model == null || MergeBusy) return MergeBusy ? _matSays : ""; var c = MergeFrom is { Model: not null } f && f.Picked.Count > 0 ? f : null;
        string key = $"{_openRun}|{Model.MaterialNames.Count}|{string.Join(",", _merged.Select(a => (a.OwnLook ? "1" : "0") + a.Name))}|{c?.ModDir}/{c?.RelPath}|{(c == null ? "" : string.Join(",", c.Picked.OrderBy(i => i)))}"; if (key == _matKey) return _matSays; _matKey = key;
        if (_beforeMerge != null && !ReferenceEquals(_matOf, _beforeMerge)) { _matOf = _beforeMerge; _matOwn = MdlFile.Read(_beforeMerge).MaterialNames.ToList(); }       // (read once for each hair)
        var own = _beforeMerge != null ? _matOwn : _merged.Count == 0 ? Model.MaterialNames.ToList() : new List<string>(); var mains = new Dictionary<MdlFile, string>(); string Main(MdlFile m) => mains.TryGetValue(m, out var x) ? x : mains[m] = AccessoryMerge.MainMaterial(m);
        var all = _merged.Where(a => !a.Own).Select(a => new MaterialCount.Section(a.Name, a.ModDir, MaterialOf(a), a.Hair && MaterialOf(a) == Main(a.Src), a.OwnLook, false)).ToList();
        if (c != null) foreach (int i in c.Picked.Where(i => i < c.Pieces.Count)) { var me = c.Model!.Meshes[c.Pieces[i].Mesh]; string mat = me.MaterialIndex < c.Model.MaterialNames.Count ? c.Model.MaterialNames[me.MaterialIndex] : ""; all.Add(new(c.Pieces[i].Name.Length > 0 ? c.Pieces[i].Name : c.Pieces[i].Label, c.ModDir, mat, c.Hair && mat == Main(c.Model), false, true)); }
        var (total, merge) = MaterialCount.Of(own, all); return _matSays = all.Count == 0 ? "" : MaterialCount.Says(total, merge);
    }

    // ------------------------------------------------------------------ seams
    /// <summary>The preview shows the hair without its seams' fixes, to compare (saving always has them).</summary>
    public bool SeamsHidden { get; private set; }
    public void ShowSeams(bool on) { if (SeamsHidden == on) { SeamsHidden = !on; Changed(); } }
    /// <summary>Changes one added section's seams.</summary>
    public void SetSeam(int part, Action<MeshEdit> put, string copy = "")
    {
        if (copy.Length > 0) KeepCopy(copy); if (!Edit.Meshes.TryGetValue(part, out var e)) Edit.Meshes[part] = e = new MeshEdit(); put(e); SeamsHidden = false; Changed();
    }
}
