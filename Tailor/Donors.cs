// Tailor - the models on your character a part can follow (face or sculpt,
// ears, hair, the tail slot), found through Penumbra, plus the racial deformer
// that bends a piece made for another race into your character's shape.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Tailor.Core;

namespace Tailor;

public sealed class DonorModel
{
    public string Kind = "";        // face / ears / hair / tail
    public string Label = "";       // "Face - <mod>"
    public string Race = "";        // c0801 ...
    public string GamePath = "", File = "";
    public BodySurface Surface = new();
}

public sealed class DonorSet
{
    readonly Plugin _p;
    public Dictionary<string, DonorModel> Models = new();
    public string CharRace = "";
    public PbdFile? Pbd;
    public bool Loading;
    public string Note = "Not looked yet.";
    public DateTime When = DateTime.MinValue;
    public int Version;                                  // goes up on every load (the session rebuilds)
    readonly Dictionary<(string from, string to), Dictionary<string, Affine>?> _chains = new();
    // 0.2.95: the body view's worker asks for these too, while a load on the game's thread may be clearing them
    readonly object _lock = new();
    (BodySurface src, string race, BodySurface copy)? _bodyCopy;

    public static readonly (string kind, string label, string pathPart)[] Kinds =
    {
        ("face", "Face", "/obj/face/"), ("ears", "Ears", "/obj/zear/"), ("hair", "Hair", "/obj/hair/"), ("tail", "Tail slot", "/obj/tail/"),
        // 0.2.47: the clothes you're wearing, to copy weights from (several per slot: "top", "top#2"...)
        ("top", "Chest", "_top.mdl"), ("glv", "Hands", "_glv.mdl"), ("dwn", "Legs", "_dwn.mdl"), ("sho", "Feet", "_sho.mdl"),
    };
    public static bool IsGear(string kind) => kind.Split('#')[0] is "top" or "glv" or "dwn" or "sho";

    public DonorSet(Plugin p) { _p = p; }

    /// <summary>Finds the face, ears, hair and tail models on your character and reads them. Game thread.</summary>
    public void Load()
    {
        if (Loading) return;
        var me = Plugin.Objects.LocalPlayer;
        if (me == null) { Note = "Waiting for your character..."; return; }
        if (!_p.Penumbra.Available) { Note = "Penumbra isn't running."; return; }
        CharRace = Plugin.RaceCode(me.Customize, out _);
        var found = new List<(string kind, string label, string game, string file)>();
        Dictionary<string, string>? names = null;      // 0.2.95: every mod's name, asked for once (it was asked for again for each piece worn)
        foreach (var (actual, games) in _p.Penumbra.AllModels())
        {
            var game = games.FirstOrDefault(g => g.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) ?? "";
            foreach (var (kind, label, part) in Kinds)
            {
                if (!game.Contains(part, StringComparison.OrdinalIgnoreCase)) continue;
                int have = found.Count(f => f.kind.Split('#')[0] == kind);
                if (have > 0 && !IsGear(kind) || have >= 4) break;
                string mod = Path.IsPathRooted(actual) ? _p.Penumbra.ModNameOf(Path.GetFullPath(actual), names ??= _p.Penumbra.ModList()) : "";
                found.Add((have == 0 ? kind : $"{kind}#{have + 1}", $"{label} - {(mod.Length > 0 ? mod : "the game's own")}", game, Path.IsPathRooted(actual) ? actual : ""));
                break;
            }
        }
        // the racial deformer, for pieces made for another race
        var pbdPath = "chara/xls/boneDeformer/human.pbd";
        var pbdFile = _p.Penumbra.ResolvePlayer(pbdPath);
        byte[]? pbdBytes = null;
        if (pbdFile.Length == 0) { try { pbdBytes = Plugin.Data.GetFile(pbdPath)?.Data; } catch { } }
        // 0.2.48: where each found path comes from now (on the game thread, for the read below)
        var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in found) { try { var r = _p.Penumbra.ResolvePlayer(f.game); if (r.Length > 0 && Path.IsPathRooted(r)) resolved[f.game] = r; } catch { } }
        Loading = true;
        Note = "Reading your face, ears, hair and clothes...";
        Task.Run(() =>
        {
            var models = new Dictionary<string, DonorModel>();
            var problems = new List<string>();
            foreach (var (kind, label, game, file) in found)
            {
                try
                {
                    byte[]? bytes = file.Length > 0 && System.IO.File.Exists(file) ? System.IO.File.ReadAllBytes(file) : null;
                    // 0.2.48: a file that's gone (a live preview's copy, replaced since): the mod's own file for that path, then the game's
                    if (bytes == null && resolved.TryGetValue(game, out var rf) && System.IO.File.Exists(rf)) bytes = System.IO.File.ReadAllBytes(rf);
                    bytes ??= Plugin.Data.GetFile(game)?.Data;
                    if (bytes == null) { problems.Add($"{label}: couldn't read it"); continue; }
                    var surf = new BodySurface();
                    surf.Add(MdlFile.Read(bytes), label, (_, _, _) => true);
                    surf.Build();
                    var name = Path.GetFileName(game);
                    models[kind] = new DonorModel
                    {
                        Kind = kind, Label = label, GamePath = game, File = file, Surface = surf,
                        Race = name.Length >= 5 && name[0] == 'c' ? name.Substring(0, 5) : CharRace,
                    };
                }
                catch (Exception e) { problems.Add($"{label}: {e.Message}"); }
            }
            PbdFile? pbd = null;
            try { pbd = new PbdFile(pbdBytes ?? System.IO.File.ReadAllBytes(pbdFile)); } catch { }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                lock (_lock) { Models = models; Pbd = pbd; _chains.Clear(); _bodyCopy = null; }
                Loading = false; When = DateTime.UtcNow; Version++;
                Note = (models.Count == 0 ? "No face, ears, hair, tail or clothes models found on your character." :
                        "Found: " + string.Join(", ", models.Values.Select(m => m.Label)) + ".")
                       + (problems.Count > 0 ? " Problems: " + string.Join("; ", problems) : "")
                       + (pbd == null ? " (No racial deformer - pieces for another race won't be bent to fit.)" : "");
                _p.Session.Changed();
            });
        });
    }

    bool _pbdLoading;
    DateTime _pbdTried = DateTime.MinValue;

    /// <summary>Just the racial deformer and your race (for the gizmo on your character),
    /// without reading the face / ears / hair or touching the preview. Game thread.</summary>
    public void LoadPbd()
    {
        if (Pbd != null || _pbdLoading || Loading || (DateTime.UtcNow - _pbdTried).TotalSeconds < 30) return;
        var me = Plugin.Objects.LocalPlayer;
        if (me == null || !_p.Penumbra.Available) return;
        _pbdTried = DateTime.UtcNow;
        if (CharRace.Length == 0) CharRace = Plugin.RaceCode(me.Customize, out _);
        var pbdPath = "chara/xls/boneDeformer/human.pbd";
        var pbdFile = _p.Penumbra.ResolvePlayer(pbdPath);
        byte[]? pbdBytes = null;
        if (pbdFile.Length == 0) { try { pbdBytes = Plugin.Data.GetFile(pbdPath)?.Data; } catch { } }
        _pbdLoading = true;
        Task.Run(() =>
        {
            PbdFile? pbd = null;
            try { pbd = new PbdFile(pbdBytes ?? System.IO.File.ReadAllBytes(pbdFile)); } catch { }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Pbd == null && pbd != null) lock (_lock) { Pbd = pbd; _chains.Clear(); }
                _pbdLoading = false;
            });
        });
    }

    static ushort RaceId(string r) => r.Length == 5 && ushort.TryParse(r.AsSpan(1), out var n) ? n : (ushort)0;

    /// <summary>Per-bone matrices bending a model made for `from` onto a `to` skeleton; null = same space or unknown.</summary>
    public Dictionary<string, Affine>? Chain(string from, string to)
    {
        if (from.Length == 0 || to.Length == 0 || from == to) return null;
        lock (_lock)
        {
            if (Pbd == null) return null;
            if (_chains.TryGetValue((from, to), out var c)) return c;
            c = Pbd.Chain(RaceId(to), RaceId(from));
            if (c != null && c.Count == 0) c = null;
            _chains[(from, to)] = c;
            return c;
        }
    }

    public Func<Vector3, Dictionary<string, float>, Vector3>? Bender(string from, string to)
    {
        var chain = Chain(from, to);
        if (chain == null) return null;
        return (p, w) => PbdFile.Deform(p, w.Select(kv => (kv.Key, kv.Value)), chain, "j_kao");
    }

    /// <summary>The followable models for a piece made for `pieceRace` (bent into each model's space).</summary>
    public Dictionary<string, Donor> For(string pieceRace)
    {
        var res = new Dictionary<string, Donor>();
        foreach (var m in Models.Values)
            res[m.Kind] = new Donor { Surface = m.Surface, Label = m.Label, ToSurface = Bender(pieceRace, m.Race) };
        return res;
    }

    /// <summary>The body bent into your character's race (for drawing it with the face), cached.</summary>
    public BodySurface BodyForView(BodySurface body, string bodyRace)
    {
        var chain = Chain(bodyRace, CharRace);
        if (chain == null) return body;
        lock (_lock) if (_bodyCopy is { } bc && ReferenceEquals(bc.src, body) && bc.race == bodyRace) return bc.copy;
        var copy = new BodySurface();
        for (int i = 0; i < body.P.Count; i++)
        {
            copy.P.Add(PbdFile.Deform(body.P[i], body.W[i].Select(kv => (kv.Key, kv.Value)), chain, "j_kao"));
            copy.W.Add(body.W[i]);
        }
        copy.Tris.AddRange(body.Tris);
        copy.Build();
        lock (_lock) if (ReferenceEquals(Chain(bodyRace, CharRace), chain)) _bodyCopy = (body, bodyRace, copy);      // (not when it was loaded again meanwhile)
        return copy;
    }
}
