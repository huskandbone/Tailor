// Tailor 0.4.1 - old piercings on outfits for the ones the installed Neolithe has now. Looking reads every top and bottom of every mod and changes
// nothing: what's on each, what it would become, and what would stay and why. Each new piece comes from the body shape most like the outfit's own skin
// at that spot, and is set on that very skin: an outfit of any size, or one its maker reshaped, gets it where it belongs on it. Anything that wouldn't
// sit right (no skin there, cloth over it, another piece in the way) keeps its old piece. Files are made whole in memory; writing them is PiercingBatch's.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Tailor.Core;

/// <summary>The piercings an installed body has now, for one half: its spots, and where each is on every one of its shapes.</summary>
public sealed class NewPiercings
{
    public string Mod = "", ModName = ""; public bool Legs; public string GamePath = "";
    /// <summary>The piercings in their groups, with their looks (from the fullest shape), for picking.</summary>
    public List<Piercings.Spot> Spots = new();
    sealed class Shape { public string File = "", Name = ""; public HashSet<string> Has = new(); public Vector3[][] At = Array.Empty<Vector3[]>(); }
    readonly List<Shape> _shapes = new(); readonly List<(string key, Vector2[] uv, Vector3[] near)> _spots = new(); BodyLooks _looks = new();
    const int Around = 9;
    /// <summary>The game paths of the metals and stones they wear.</summary>
    public IReadOnlyCollection<string> Wears = Array.Empty<string>();

    /// <summary>Whether a body mod has looks to pick from: the ones without them have nothing newer than what outfits carry.</summary>
    public static bool HasLooks(string root) { try { return BodyLooks.Read(new ModOptions(root)).Styles.Count > 0; } catch { return false; } }

    /// <summary>Reads the newest set there is. Null: no installed Neolithe has one. Slow: off the game's frame.</summary>
    /// <param name="first">Body mods to take before the others (the one that's on), by folder.</param>
    public static NewPiercings? Read(string modDir, IReadOnlyList<BodyFinder.Pack> packs, IEnumerable<string> first, bool legs, IReadOnlyDictionary<string, IReadOnlyDictionary<string, List<string>>>? choices, CancellationToken ct)
    {
        string gp = "chara/equipment/e0000/model/c0201e0000_" + (legs ? "dwn" : "top") + ".mdl"; var before = first.ToList();
        foreach (var p in packs.Where(p => p.Paths.Contains(gp, StringComparer.OrdinalIgnoreCase)).OrderBy(p => before.FindIndex(f => f.Equals(p.Dir, StringComparison.OrdinalIgnoreCase)) is var i and >= 0 ? i : int.MaxValue))
        {
            ct.ThrowIfCancellationRequested(); string root = Path.Combine(modDir, p.Dir); BodyLooks looks; List<SizeOption> sizes;
            try { looks = BodyLooks.Read(new ModOptions(root), choices?.GetValueOrDefault(p.Dir)); if (looks.Styles.Count == 0) continue; sizes = SizeOptions.For(root, gp).Where(o => RefitMod.BodyName(p.Dir, o) == Piercings.Body).ToList(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { continue; }
            var r = new NewPiercings { Mod = p.Dir, Legs = legs, GamePath = gp, _looks = looks }; r.Fill(root, sizes, ct); if (r.Spots.Count == 0) continue;
            var mats = r.Spots.SelectMany(s => s.Looks).SelectMany(l => Piercings.MaterialsOf(l.Src, l.Bits.Select(b => b.Mesh))).Distinct().ToList(); r.Wears = Piercings.Look(root, choices?.GetValueOrDefault(p.Dir), mats, null, out _).Keys.ToList(); return r;
        }
        return null;
    }

    void Fill(string root, List<SizeOption> sizes, CancellationToken ct)
    {
        var files = sizes.Select(o => (o, file: Path.Combine(root, o.RelPath))).Where(x => File.Exists(x.file)).DistinctBy(x => Path.GetFullPath(x.file).ToLowerInvariant()).ToList(); if (files.Count == 0) return;
        // the spots, from the shape that has the most of them
        using var read = new MdlReader(); string best = ""; int most = 0;
        foreach (var (_, file) in files.Take(12)) { ct.ThrowIfCancellationRequested(); try { var m = read.Open(file); read.All(); int n = Piercings.Singles(Piercings.SpotsIn(m, _looks, Legs, file, GamePath, Mod)).Count(); if (n > most) { most = n; best = file; } } catch (Exception e) when (e is IOException or MdlException) { } Thread.Sleep(5); }
        if (most == 0) return; var full = MdlFile.Read(File.ReadAllBytes(best)); Spots = Piercings.SpotsIn(full, _looks, Legs, best, GamePath, Mod); var body = new OwnJewels.BodyMap(true, full);
        foreach (var s in Piercings.Singles(Spots))
        {
            if (s.Hangs) continue; var at = OwnJewels.Spot(s.At(s.Default).Points(), body.Skin); var (_, _, on, way) = body.Skin.NearestDetail(at, 0.05f); var frame = OwnJewels.Frame(on, way); var near = new Vector3[Around];
            for (int i = 0; i < Around; i++) { float r = i == 0 ? 0 : i < 5 ? 0.004f : 0.008f, a = MathF.PI / 2 * i + (i < 5 ? 0 : MathF.PI / 4); near[i] = body.Skin.NearestDetail(Vector3.Transform(new Vector3(r * MathF.Cos(a), r * MathF.Sin(a), 0), frame), 0.05f).at; }
            _spots.Add((s.Key, near.Select(body.UvAt).ToArray(), near));
        }
        var skin = new SkinMap();
        foreach (var (o, file) in files)
        {
            ct.ThrowIfCancellationRequested();
            try { var m = read.Open(file); read.All(); skin.Fill(new[] { m }, true); _shapes.Add(new Shape { File = file, Name = o.Name, Has = Piercings.Singles(Piercings.SpotsIn(m, _looks, Legs, "", "", "")).Select(s => s.Key).ToHashSet(), At = Places(skin) }); }
            catch (Exception e) when (e is not OperationCanceledException) { }      // a body file that can't be read isn't one to take from
            Thread.Sleep(5);
        }
    }

    static readonly Vector3 None = new(float.NaN);
    /// <summary>Where every spot, and the skin round it, is on a body by its texture.</summary>
    Vector3[][] Places(SkinMap skin) => _spots.Select(s => s.uv.Select((uv, i) => skin.Find(uv, s.near[i], out var p, out _) ? p : None).ToArray()).ToArray();

    /// <summary>An outfit's skin at every spot.</summary>
    public sealed class On { public Vector3[][] At = Array.Empty<Vector3[]>(); }
    public On Of(SkinMap skin) => new() { At = Places(skin) };
    public Vector3? Middle(On on, string key) => _spots.FindIndex(s => s.key == key) is var i and >= 0 && !float.IsNaN(on.At[i][0].X) ? on.At[i][0] : null;

    /// <summary>The body shape most like the outfit at a spot, and the move from there onto the outfit's own skin (null: where it is on that shape is
    /// right). why: it can't be told.</summary>
    public (string file, Matrix4x4? move, float off)? Match(On on, string key, out string why, Func<string, bool>? may = null)
    {
        why = "the outfit has no skin there."; int k = _spots.FindIndex(s => s.key == key); if (k < 0 || float.IsNaN(on.At[k][0].X) || on.At[k].Count(p => !float.IsNaN(p.X)) < 6) return null;
        (int i, float score, HardBits.Rigid t, float worst, float far)? best = null;
        for (int i = 0; i < _shapes.Count; i++)
        {
            if (!_shapes[i].Has.Contains(key) || may != null && !may(_shapes[i].File)) continue; var a = new List<Vector3>(); var b = new List<Vector3>();
            for (int p = 0; p < Around; p++) if (!float.IsNaN(_shapes[i].At[k][p].X) && !float.IsNaN(on.At[k][p].X)) { a.Add(_shapes[i].At[k][p]); b.Add(on.At[k][p]); }
            if (a.Count < 6) continue; float far = a.Zip(b).Max(x => (x.First - x.Second).Length()); var t = HardBits.Fit(a, b); float worst = a.Zip(b).Max(x => (t.At(x.First) - x.Second).Length()), score = worst + far * 0.02f;
            if (best is { } h && score >= h.score - 1e-6f) continue; best = (i, score, t, worst, far);
        }
        if (best is not { } x) { why = "none of the body's shapes has that piece."; return null; }
        // the skin is bent or stretched another way than on any shape of the body: it isn't that body there
        if (x.worst > Bent) { why = $"the skin there isn't shaped like any size of the body you have ({x.worst * 1000:0.0} mm off)."; return null; }
        why = ""; bool same = x.far < 0.00005f; return (_shapes[x.i].File, same ? null : Matrix4x4.CreateTranslation(-x.t.From) * Matrix4x4.CreateFromQuaternion(x.t.Turn) * Matrix4x4.CreateTranslation(x.t.To), x.far);
    }
    /// <summary>Metres the skin round a spot may differ from the body's own once it's laid on it.</summary>
    public const float Bent = 0.0012f;

    /// <summary>A shape with its pieces taken apart, and its skin.</summary>
    public sealed record Source(MdlFile Model, List<Piercings.Spot> Spots, BodySurface Skin);
    readonly Dictionary<string, (Source s, long used)> _read = new(); long _tick;
    public Source Read(string file)
    {
        lock (_read)
        {
            if (_read.TryGetValue(file, out var h)) { _read[file] = (h.s, ++_tick); return h.s; }
            var m = MdlFile.Read(File.ReadAllBytes(file)); var skin = new BodySurface { ShapeOnly = true }; skin.Add(m, "shape", BodySurface.SkinOf(m)); skin.Build(); var s = new Source(m, Piercings.SpotsIn(m, _looks, Legs, file, GamePath, Mod), skin);
            if (_read.Count >= 8) _read.Remove(_read.MinBy(x => x.Value.used).Key); _read[file] = (s, ++_tick); return s;
        }
    }
    /// <summary>The look the old piece had: the one whose parts are made like it (a plain stud, the Neolithe bar); else the first.</summary>
    public static string LookLike(Piercings.Spot spot, OldPiercings.Piece old)
    {
        var l = spot.Looks.OrderBy(o => Math.Abs((o.Parts.Count > 0 ? o.Parts[0] : o).Bits.Sum(b => b.Tris.Length) - old.Triangles)).First();
        return spot.Hangs ? Piercings.NavelKey : l.Look.Key;
    }
}

public enum SwapState { Ready, Working, Done, Failed, Left }

/// <summary>One mod with old piercings on its tops or legs.</summary>
public sealed class SwapOutfit
{
    public string ModDir = "", ModName = "", Root = "";
    /// <summary>The items it changes, as told ("top e0123").</summary>
    public List<string> Items = new();
    public List<SwapFile> Files = new();
    /// <summary>Ticked: it's changed. Only one where every piece is certain starts ticked.</summary>
    public bool Use; public volatile SwapState State = SwapState.Ready; public string Said = "";
    /// <summary>The look picked for a new spot (its key, "T:" or "L:" in front for its half); none: the one the old piece had.</summary>
    public readonly Dictionary<string, string> Looks = new();
    /// <summary>The new pieces not to put on (as in Looks). A kind with none of its new ones on stays the old one.</summary>
    public readonly HashSet<string> Off = new();
    /// <summary>What stands in the way of the whole mod ("": nothing).</summary>
    public string Why = "";
    public bool CanUse => Why.Length == 0 && Files.Any(f => f.Changes.Any(c => c.Goes));
    /// <summary>With other pieces ticked, or in other looks, some of it could be changed: worth picking in.</summary>
    public bool CanPick => Why.Length == 0 && Files.Any(f => f.Changes.Any(c => !c.Stuck));
    /// <summary>Every old piece in every file becomes a new one, by its own material's name, and nothing unknown is there.</summary>
    public bool Certain => Why.Length == 0 && Files.Count > 0 && Files.All(f => f.Why.Length == 0 && f.Changes.All(c => c.Why.Length == 0 && !c.Ask) && f.Pieces.All(p => p.Is != OldPiercings.What.Unknown)) && CanUse;
    /// <summary>Other things to know (a maker's switch with nothing left to switch).</summary>
    public List<string> Notes = new();
    /// <summary>Another look was picked, and it isn't worked out yet.</summary>
    public volatile bool Rethink;
}

/// <summary>One model file of an outfit.</summary>
public sealed class SwapFile
{
    public string Rel = "", Sha = "", Why = ""; public bool Legs; public long Bytes; public string Set = "";
    public readonly List<string> GamePaths = new(), Options = new();
    public List<OldPiercings.Piece> Pieces = new(); public List<OldPiercings.Change> Changes = new();
    /// <summary>What the body's rules leave off, in words.</summary>
    public List<string> Rules = new();
    public string Name => Options.Count == 0 ? Path.GetFileName(Rel) : Options.Count <= 2 ? string.Join(", ", Options) : $"{Options[0]}, {Options[1]} and {Options.Count - 2} more";
}

public sealed class PiercingSwap
{
    public string ModDir = ""; public NewPiercings? Top, Legs; /* every body mod, by folder */ public List<string> Bodies = new(); string _bodies = "";
    public readonly List<SwapOutfit> Outfits = new();
    /// <summary>What was read: mods, models, and the ones that couldn't be.</summary>
    public int Mods, Models, Unreadable; public TimeSpan Took;
    public NewPiercings? For(bool legs) => legs ? Legs : Top;

    static readonly Regex Gear = new(@"^chara/equipment/(e\d{4})/model/(c\d{4})e\d{4}_(top|dwn)\.mdl$", RegexOptions.IgnoreCase);
    static string Norm(string p) => p.Replace('\\', '/').TrimStart('/');
    static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    // ------------------------------------------------------------------ looking
    /// <summary>Reads the mods (all, or only some) and finds the ones with old piercings. Null: no installed Neolithe has newer ones. Nothing is written.</summary>
    /// <param name="only">These mods alone (null: all).</param>
    /// <param name="names">Mods' names by folder.</param>
    /// <param name="step">done, of how many, and what.</param>
    /// <param name="bodiesIn">For the tests: where the body mods are, when that's another folder.</param>
    public static PiercingSwap? Look(string modDir, IReadOnlyCollection<string>? only, IReadOnlyDictionary<string, string> names, IEnumerable<string> bodiesFirst,
                                     IReadOnlyDictionary<string, IReadOnlyDictionary<string, List<string>>>? choices, CancellationToken ct, Action<int, int, string>? step = null, string? bodiesIn = null)
    {
        bodiesIn ??= modDir; var clock = System.Diagnostics.Stopwatch.StartNew(); step?.Invoke(0, 0, "Reading the body"); var packs = BodyFinder.Packs(bodiesIn); var first = bodiesFirst.ToList();
        var r = new PiercingSwap { ModDir = modDir, _bodies = bodiesIn, Bodies = packs.Select(p => p.Dir).ToList(), Top = NewPiercings.Read(bodiesIn, packs, first, false, choices, ct), Legs = NewPiercings.Read(bodiesIn, packs, first, true, choices, ct) };
        if (r.Top == null && r.Legs == null) return null; r.Through(only, names, ct, step); r.Took = clock.Elapsed; return r;
    }

    /// <summary>Goes through the mods, with the body read already.</summary>
    internal void Through(IReadOnlyCollection<string>? only, IReadOnlyDictionary<string, string> names, CancellationToken ct, Action<int, int, string>? step = null)
    {
        var bodies = Bodies.ToHashSet(StringComparer.OrdinalIgnoreCase); Outfits.Clear(); Mods = Models = Unreadable = 0;
        var dirs = Directory.EnumerateDirectories(ModDir).Select(d => Path.GetFileName(d)).Where(d => !bodies.Contains(d) && !d.StartsWith('.') && (only == null || only.Contains(d, StringComparer.OrdinalIgnoreCase)) && File.Exists(Path.Combine(ModDir, d, ModOptions.MetaFile))).ToList();
        int done = 0; var found = new List<SwapOutfit>(); step?.Invoke(0, dirs.Count, "");
        // one after another in the same room, with a rest between: the game is running
        using var room = new Room();
        foreach (var d in dirs)
        {
            ct.ThrowIfCancellationRequested();
            try { if (LookAt(d, names.GetValueOrDefault(d, d), room, ct) is { } o) found.Add(o); }
            catch (Exception e) when (e is not OperationCanceledException) { Unreadable++; }
            Mods++; step?.Invoke(++done, dirs.Count, ""); room.Rest();
        }
        Outfits.AddRange(found.OrderByDescending(o => o.Certain).ThenByDescending(o => o.CanUse).ThenBy(o => o.ModName, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>What a look works in: one reader, one skin and so on, filled again for every file, so there's next to nothing to clean up after it.</summary>
    sealed class Room : IDisposable
    {
        public readonly MdlReader Reader = new(); public readonly SkinMap Map = new(); public readonly BodySurface Skin = new() { ShapeOnly = true }; public readonly Piercings.Near Cloth = new();
        readonly System.Diagnostics.Stopwatch _busy = System.Diagnostics.Stopwatch.StartNew(); byte[] _text = new byte[1 << 16];
        /// <summary>A fifth of the time it's idle.</summary>
        public void Rest() { if (_busy.ElapsedMilliseconds < 12) return; Thread.Sleep((int)Math.Min(40, _busy.ElapsedMilliseconds / 4)); _busy.Restart(); }

        /// <summary>Whether an option file names a top or legs, by its bytes.</summary>
        public bool Names(string json)
        {
            using var f = new FileStream(json, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.ReadWrite | FileShare.Delete, BufferSize = 0 }); if (f.Length > int.MaxValue) return false; int n = (int)f.Length; if (_text.Length < n) _text = new byte[Math.Max(n, 2 * _text.Length)]; f.ReadExactly(_text, 0, n); var t = _text.AsSpan(0, n);
            if (n >= 2 && (t[0] == 0xFF && t[1] == 0xFE || t[0] == 0xFE && t[1] == 0xFF)) return File.ReadAllText(json) is var s && (s.Contains("_top.mdl", StringComparison.OrdinalIgnoreCase) || s.Contains("_dwn.mdl", StringComparison.OrdinalIgnoreCase));
            for (int at = 0; t[at..].IndexOf((byte)'.') is var i and >= 0; at += i + 1) { int p = at + i; if (p >= 4 && p + 3 < n && System.Text.Ascii.EqualsIgnoreCase(t.Slice(p, 4), ".mdl"u8) && (System.Text.Ascii.EqualsIgnoreCase(t.Slice(p - 4, 4), "_top"u8) || System.Text.Ascii.EqualsIgnoreCase(t.Slice(p - 4, 4), "_dwn"u8))) return true; }
            return false;
        }
        public void Dispose() => Reader.Dispose();
    }

    SwapOutfit? LookAt(string dir, string name, Room room, CancellationToken ct)
    {
        string root = Path.Combine(ModDir, dir);
        // most mods have no top or legs at all: told by the text of their option files
        if (!Directory.EnumerateFiles(root, "*.json").Any(room.Names)) return null;
        var o = new SwapOutfit { ModDir = dir, ModName = name, Root = root }; var by = new Dictionary<string, SwapFile>(StringComparer.OrdinalIgnoreCase); var races = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase); var opts = new ModOptions(root);
        foreach (var c in opts.Containers())
        {
            if (c.Node["Files"] is not JsonObject files) continue;
            foreach (var (gp, v) in files)
            {
                var g = Norm(gp).ToLowerInvariant(); if (Gear.Match(g) is not { Success: true } x || Str(v) is not { Length: > 0 } said) continue;
                var rel = ModTree.Tidy(root, said); if (rel == null) continue;
                if (!by.TryGetValue(rel, out var f)) { by[rel] = f = new SwapFile { Rel = rel, Legs = x.Groups[3].Value == "dwn", Set = x.Groups[1].Value }; races[rel] = new(); }
                if (!f.GamePaths.Contains(g)) f.GamePaths.Add(g); if (!f.Options.Contains(c.Name)) f.Options.Add(c.Name); races[rel].Add(int.Parse(x.Groups[2].Value.AsSpan(1, 2)));
            }
        }
        foreach (var f in by.Values)
        {
            ct.ThrowIfCancellationRequested(); string file = Path.Combine(root, f.Rel); if (!File.Exists(file) || For(f.Legs) is not { }) continue; MdlFile m; room.Rest();
            Models++;
            // its names first; then, unless they say it, only the parts that could have a stud among them
            try { m = room.Reader.Open(file); if (!OldPiercings.SaysSo(m)) { foreach (int mi in OldPiercings.Worth(m)) room.Reader.Points(mi); if (!OldPiercings.May(m)) continue; } f.Sha = room.Reader.All(); f.Bytes = room.Reader.Length; if (m.AttributeNames.Any(Jewels.IsMark)) m = MdlFile.Read(File.ReadAllBytes(file)); } catch (Exception e) when (e is not OperationCanceledException) { Unreadable++; continue; }
            // women's bodies only (Lalafells have their own); one file for both a top and legs has no one half
            if (!races[f.Rel].Any(n => n % 2 == 0 && n is not (11 or 12))) f.Why = "it isn't for a body these piercings are for.";
            else if (f.GamePaths.Select(g => g.EndsWith("_dwn.mdl", StringComparison.Ordinal)).Distinct().Count() > 1) f.Why = "one file is both a top and legs.";
            else if (Linked(root, f.Rel)) f.Why = "its file is a link to somewhere else.";
            Think(o, f, m, opts, room);
            if (!f.Pieces.Any(p => p.Is == OldPiercings.What.Old || p.Is == OldPiercings.What.Unknown)) continue;
            o.Files.Add(f);
        }
        if (o.Files.Count == 0) return null;
        o.Files = o.Files.OrderBy(f => f.Legs).ThenBy(f => f.Rel, StringComparer.OrdinalIgnoreCase).ToList(); o.Items = o.Files.Select(f => (f.Legs ? "legs " : "top ") + f.Set).Distinct().ToList(); o.Use = o.Certain; Notes(o, opts); return o;
    }

    /// <summary>The file, or a folder on the way to it, is a link: written there, it would change something outside this mod.</summary>
    static bool Linked(string root, string rel)
    {
        string at = root; foreach (var part in rel.Split('/')) { at = Path.Combine(at, part); if ((File.GetAttributes(at) & FileAttributes.ReparsePoint) != 0) return true; }
        return false;
    }

    /// <summary>Looks at one file again with the looks picked now.</summary>
    public void Again(SwapOutfit o)
    {
        var opts = new ModOptions(o.Root); using var room = new Room();
        foreach (var f in o.Files)
        {
            var b = File.ReadAllBytes(Path.Combine(o.Root, f.Rel)); if (BackupStore.Sha(b) != f.Sha) throw new IOException($"{f.Rel} changed since it was looked at. Look again.");
            Think(o, f, MdlFile.Read(b), opts, room);
        }
        Notes(o, opts); o.Rethink = false;
    }

    // ------------------------------------------------------------------ what each becomes
    /// <summary>One new single piece, ready to go on: where it's taken from, the move onto the outfit's skin, and the old piece it takes over from, with what
    /// its maker's switches know it by.</summary>
    sealed record Add(Piercings.Offer Offer, Matrix4x4? Move, OldPiercings.New New, OldPiercings.Piece From, List<Vector3> Points)
    {
        public IEnumerable<string> Tags => Kept(From.Tags).Concat(From.Shapes.Select(ShapeSwitches.NameFor)).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    static string Half(bool legs) => legs ? "L:" : "T:";
    public static string LookKey(bool legs, string spot) => Half(legs) + spot;

    /// <summary>What a spot will be in: the look picked, else the one the old piece had.</summary>
    public string LookOf(SwapOutfit o, bool legs, Piercings.Spot spot, OldPiercings.Piece old)
    {
        var plain = For(legs)!.Spots.FirstOrDefault(s => s.Key == spot.Key) ?? spot;
        return o.Looks.GetValueOrDefault(LookKey(legs, spot.Key)) ?? (spot.Hangs ? "" : NewPiercings.LookLike(plain, old));
    }

    /// <summary>Whether a new piece is to go on, as ticked.</summary>
    public static bool Wanted(SwapOutfit o, bool legs, string spot) => !o.Off.Contains(LookKey(legs, spot));

    /// <summary>Works out one file: what every old piece becomes, what stays and why, and the new pieces ready to go on.</summary>
    List<Add> Think(SwapOutfit o, SwapFile f, MdlFile m, ModOptions opts, Room room)
    {
        var body = For(f.Legs)!; var map = room.Map; map.Fill(new[] { m }, true); var on = body.Of(map); f.Pieces = OldPiercings.In(m, f.Legs, map); f.Rules = new();
        f.Changes = OldPiercings.Pairs(f.Pieces, body.Spots, k => body.Middle(on, k));
        foreach (var c in f.Changes)
        {
            foreach (var p in c.Olds) { p.Shapes = ShapeSwitches.Hiding(m, p.Bits, out var why); if (why.Length == 0) why = p.Shapes.Select(s => ShapeSwitches.Cannot(opts, s)).FirstOrDefault(w => w.Length > 0) ?? ""; if (c.Why.Length == 0) c.Why = why; }
            if (c.Why.Length == 0) c.Why = f.Why; c.Stuck = c.Why.Length > 0;
        }
        if (f.Changes.All(c => c.Stuck)) return new();
        var fit = new Fitting(m, f, body, on, room); var marked = Marked(m, body, on, opts); var blocked = f.Changes.Where(c => c.Stuck).ToHashSet();

        // what stays old (a tick taken off, cloth in the way) can change what the others may be: worked out again until nothing more is held back
        while (true)
        {
            var want = new Dictionary<string, string>(); var there = new Dictionary<string, string>(marked); var adds = new List<(OldPiercings.Change c, Add a)>(); bool again = false;
            foreach (var c in f.Changes)
            {
                c.Goes = false; foreach (var n in c.News) { n.On = false; n.Look = LookOf(o, f.Legs, n.Spot, n.From); }
                foreach (var n in c.News.Where(n => !blocked.Contains(c) && Wanted(o, f.Legs, n.Spot.Key))) if (!n.Spot.Hangs || Wanted(o, f.Legs, Piercings.NavelKey)) want[n.Spot.Key] = n.Look;
                if (c.News.FirstOrDefault(n => n.Spot.Key == Piercings.NavelKey) is { } ring && !want.ContainsKey(ring.Spot.Key)) there.TryAdd(ring.Spot.Key, NewPiercings.LookLike(ring.Spot, ring.From));
            }
            // the looks, by the body's own rules: a dangle goes with the belly button's, and something may not hang over something else
            if (want.TryGetValue(Piercings.NavelKey, out var navel) && want.ContainsKey(Piercings.Dangle)) want[Piercings.Dangle] = navel;
            var (settled, said) = Piercings.Settle(body.Spots, want, want, Piercings.NavelKey, there);
            void Hold(OldPiercings.Change c, string why) { if (c.Why.Length == 0) c.Why = why; blocked.Add(c); again = true; }
            foreach (var c in f.Changes)
            {
                var mine = new List<Add>(); var asked = c.News.Where(n => want.ContainsKey(n.Spot.Key)).OrderBy(n => n.Spot.Hangs).ToList(); if (asked.Count == 0) continue;
                foreach (var n in asked)
                {
                    if (!settled.TryGetValue(n.Spot.Key, out var look)) continue; n.Look = look;
                    var (add, why) = marked.ContainsKey(n.Spot.Key) ? (new(), "there's a new one on that spot already.") : fit.Put(c, n, look); if (why.Length > 0) { n.Why = why; Hold(c, why); } else mine.AddRange(add);
                }
                if (!again && mine.Count == 0) Hold(c, "nothing would be left there: the look picked has no piece for it."); adds.AddRange(mine.Select(a => (c, a)));
            }
            if (again) continue;
            // a new one never touches what stays, or another new one: then the old one stays as well (and that may be in another's way)
            foreach (var c in f.Changes) c.Goes = adds.Any(a => a.c == c);
            var left = fit.Staying();
            for (int i = 0; i < adds.Count && !again; i++)
            {
                var (c, a) = adds[i]; bool Near(List<Vector3> p) => Jewels.Gap(a.Points, p, 0.0004f, out _) < 0.0004f;
                string why = left.Any(Near) ? "a piece that stays is in the way." : adds.Take(i).Any(x => x.c != c && Near(x.a.Points)) ? "another new one is in the way." : ""; if (why.Length > 0) { a.New.Why = why; Hold(c, why); }
            }
            if (again) continue;
            foreach (var (_, a) in adds) a.New.On = true; f.Rules = said; return adds.Select(a => a.a).ToList();
        }
    }

    /// <summary>The body's pieces an earlier change or save put on this file already, by their marks: group and look (a single one of 0.4.0 to 0.4.3 speaks
    /// for its group: nothing goes on beside it).</summary>
    static Dictionary<string, string> Marked(MdlFile m, NewPiercings body, NewPiercings.On on, ModOptions opts)
    {
        var res = new Dictionary<string, string>(); if (!m.AttributeNames.Any(Jewels.IsMark)) return res; var apart = MdlFile.Read(Jewels.Apart(m.Write())); var names = PartSwitches.Names(opts); var files = new List<string>();
        foreach (var (mark, parts) in Jewels.On(apart))
        {
            string name = names.GetValueOrDefault(mark, ""); bool group = Jewels.IsGroup(mark); var k = Piercings.Known(body.Spots, apart, parts, name, group);
            var called = body.Spots.SelectMany(g => Piercings.Singles(new[] { g }).Select(s => (g, s, called: name.EndsWith(g.Name, StringComparison.OrdinalIgnoreCase) ? g.Name.Length : name.EndsWith(s.Name, StringComparison.OrdinalIgnoreCase) ? s.Name.Length : 0))).Where(x => x.called > 0).ToList();
            // (another shape of the body may have it a little otherwise: the one this outfit is most like)
            foreach (var x in called.Where(x => !x.g.Hangs)) if (k == null && body.Match(on, x.s.Key, out _) is { } at) k = Piercings.Known(body.Read(at.file).Spots, apart, parts, name, group);
            if (k is { } hit) res[hit.spot] = hit.look; else if (called.Count > 0 && called.MaxBy(x => x.called) is { g: { } g0 }) res.TryAdd(g0.Key, g0.Default);
        }
        return res;
    }

    /// <summary>Puts new pieces on one file's skin, and says why one doesn't sit right. Each spot in each look is worked out once.</summary>
    sealed class Fitting
    {
        readonly MdlFile _m; readonly SwapFile _f; readonly NewPiercings _body; readonly NewPiercings.On _on; readonly Piercings.Near _near; readonly BodySurface _skin;
        readonly Dictionary<(string spot, string look), (Add? add, string why)> _done = new(); readonly Dictionary<OldPiercings.Piece, (float under, List<Vector3> pts)> _was = new(); readonly Dictionary<string, (Vector3 way, float by)> _shift = new();
        List<List<Vector3>>? _marked;
        public Fitting(MdlFile m, SwapFile f, NewPiercings body, NewPiercings.On on, Room room)
        {
            _m = m; _f = f; _body = body; _on = on; _near = room.Cloth; _near.ClothOf(m, f.Pieces.Where(p => p.Is != OldPiercings.What.Unknown).SelectMany(p => p.Bits).SelectMany(b => b.Tris.Select(t => (b.Mesh, t))).ToHashSet()); _skin = room.Skin; _skin.Clear(); _skin.Add(m, "own", BodySurface.SkinOf(m)); _skin.Build();
        }
        (float under, List<Vector3> pts) Was(OldPiercings.Piece p) { if (!_was.TryGetValue(p, out var w)) { var pts = p.Bits.SelectMany(b => Piercings.PointsOf(_m, b.Mesh, b.Tris)).ToList(); _was[p] = w = (_near.Under(pts, _skin), pts); } return w; }

        /// <summary>The points of everything that stays: old pieces, and the ones put on before.</summary>
        public List<List<Vector3>> Staying()
        {
            if (_marked == null) { _marked = new(); if (_m.AttributeNames.Any(Jewels.IsMark)) { var a = MdlFile.Read(Jewels.Apart(_m.Write())); var lod = a.LodMeshes(0).ToList(); foreach (var (_, parts) in Jewels.On(a)) _marked.Add(parts.SelectMany(k => Piercings.PointsOf(a, lod[k], Enumerable.Range(0, (int)a.Meshes[lod[k]].IndexCount / 3).ToArray())).ToList()); } }
            var goes = _f.Changes.Where(c => c.Goes).SelectMany(c => c.Olds).ToHashSet(); return _f.Pieces.Where(p => !goes.Contains(p)).Select(p => p.Bits.SelectMany(b => Piercings.PointsOf(_m, b.Mesh, b.Tris)).ToList()).Concat(_marked).ToList();
        }

        /// <summary>A group in a look, on the outfit: each single piece set in the skin by itself. One that can't be keeps all of them off (why); none and no
        /// reason: that look has none.</summary>
        public (List<Add> add, string why) Put(OldPiercings.Change c, OldPiercings.New n, string look)
        {
            var res = new List<Add>();
            foreach (var (side, from) in n.Sides)
            {
                if (!_done.TryGetValue((side.Key, look), out var r)) _done[(side.Key, look)] = r = Work(c, n, side, from, look);
                if (r.why.Length > 0) return (new(), n.Sides.Count > 1 ? $"{r.why.TrimEnd('.')} ({side.Side})." : r.why); if (r.add != null) res.Add(r.add);
            }
            return (res, "");
        }

        (Add?, string) Work(OldPiercings.Change c, OldPiercings.New n, Piercings.Spot side, OldPiercings.Piece from, string look)
        {
            var spot = n.Spot; if (_body.Match(_on, spot.Hangs ? Piercings.NavelKey : side.Key, out var why) is not { } match) return (null, why);
            var src = _body.Read(match.file); var there = src.Spots.FirstOrDefault(s => s.Key == spot.Key); if (there == null || Piercings.Find(new[] { there }, side.Key) == null) return (null, "that size of the body doesn't have it.");
            var offer = there.Looks.FirstOrDefault(l => l.Look.Key == look); if (offer is { Parts.Count: > 0 }) offer = offer.Parts.FirstOrDefault(p => p.Spot.Key == side.Key); if (offer == null) return (null, spot.Hangs ? "" : "that size of the body doesn't have this look.");
            var pts = offer.Points(); var move = match.move; if (move is { } t) pts = pts.Select(p => Vector3.Transform(p, t)).ToList();
            void Shift(Vector3 way, float by) { move = (move ?? Matrix4x4.Identity) * Matrix4x4.CreateTranslation(way * by); pts = pts.Select(p => p + way * by).ToList(); }
            if (!spot.Hangs)
            {
                // as deep in this skin as in the body's own
                float Deep(BodySurface s, List<Vector3> of, out Vector3 way) { float best = 9; way = Vector3.UnitZ; foreach (var p in of) { float d = Jewels.Depth(s, p, out _, out var w); if (!float.IsNaN(d) && d < best) { best = d; way = w; } } return best; }
                float want = Deep(src.Skin, offer.Points(), out _), now = Deep(_skin, pts, out var dir); if (now > 8) return (null, "the outfit has no skin there.");
                if (MathF.Abs(want - now) is > 0.0001f and < 0.0015f) { Shift(dir, want - now); if (spot.Key == Piercings.NavelKey) _shift[look] = (dir, want - now); now = Deep(_skin, pts, out _); }
                if (MathF.Abs(want - now) > 0.0004f) return (null, $"it wouldn't sit in the skin the way it should ({MathF.Abs(want - now) * 1000:0.0} mm off).");
            }
            else if (_shift.TryGetValue(look, out var s)) Shift(s.way, s.by);        // it hangs from the belly button's: moved as that was
            var mid = pts.Aggregate(Vector3.Add) / pts.Count; var old = c.Olds.Where(p => p.Kind == from.Kind).MinBy(p => (p.Mid - mid).LengthSquared()) ?? from;
            why = InCloth(_near.Under(pts, _skin), Was(old).under); return why.Length > 0 ? (null, why) : (new Add(offer, move, n, from, pts), "");
        }
    }

    /// <summary>What a piece's cloth has against the new one, given how much of each lies under it (0 - 1). It may be as hidden, and stick out as far, as
    /// the old one was; not more. Both as good as hidden: nothing to see either way.</summary>
    public static string InCloth(float now, float was)
    {
        const float More = 0.1f, Hidden = 0.85f; if (now > Hidden && was > Hidden) return "";
        // half under, half out: the cloth cuts through it
        static float Through(float under) => MathF.Min(under, 1 - under);
        if (now > Hidden && now > was + More) return "the new one would be hidden under the cloth.";
        return now > was + More || Through(now) > Through(was) + More ? "the new one would poke through the cloth." : "";
    }

    /// <summary>What changes on the way that a list of pieces doesn't say: what the body's rules leave off, and what the maker's own switches still do.</summary>
    void Notes(SwapOutfit o, ModOptions opts)
    {
        var told = new List<string>();
        foreach (bool legs in new[] { false, true })
        {
            var of = o.Files.Where(f => f.Legs == legs).ToList(); if (of.Count == 0 || For(legs) is not { } body) continue;
            var pairs = of.SelectMany(f => f.Changes.Where(c => c.Goes)).ToList(); foreach (var said in of.SelectMany(f => f.Rules)) if (!told.Contains(said)) told.Add(said);
            // a maker's tag goes on to the piece that takes over: their switch works as it did. One whose pieces are all gone has nothing to switch.
            static IEnumerable<string> By(OldPiercings.Piece p) => Kept(p.Tags).Concat(p.Shapes); var had = pairs.SelectMany(c => c.Olds).SelectMany(By).Distinct().ToList(); var has = pairs.SelectMany(c => c.News).Where(n => n.On).SelectMany(n => n.Sides).SelectMany(x => By(x.from)).ToHashSet();
            var works = had.Where(has.Contains).SelectMany(t => Switches(opts, t, legs)).Distinct().ToList(); var dead = had.Where(t => !has.Contains(t)).SelectMany(t => Switches(opts, t, legs)).Distinct().Where(s => !works.Contains(s)).ToList();
            if (works.Count > 0) told.Add($"The outfit's own {(works.Count == 1 ? "switch" : "switches")} ({string.Join(", ", works.Take(4))}{(works.Count > 4 ? ", ..." : "")}) still {(works.Count == 1 ? "turns" : "turn")} them on and off. A piece shows when that and its own tick are both on.");
            if (dead.Count > 0) told.Add($"Nothing is left for the outfit's own {(dead.Count == 1 ? "switch" : "switches")} {string.Join(", ", dead)} to turn on.");
        }
        o.Notes = told;
    }

    /// <summary>The tags a new piece takes over from an old one: all its maker gave it, but not a number Tailor gave the part (each new piece gets its own).</summary>
    static IEnumerable<string> Kept(IEnumerable<string> tags) => tags.Where(t => !PartSwitches.IsName(t));

    /// <summary>The options of a mod that turn a tag on or off, by name.</summary>
    static IEnumerable<string> Switches(ModOptions opts, string tag, bool legs)
    {
        int bit = Regex.Match(tag, legs ? @"^atr_dv_([a-j])$" : @"^atr_tv_([a-j])$", RegexOptions.IgnoreCase) is { Success: true } x ? 1 << (char.ToLowerInvariant(x.Groups[1].Value[0]) - 'a') : 0;
        foreach (var g in opts.Groups())
        {
            bool imc = Str(g["Type"]).Equals("Imc", StringComparison.OrdinalIgnoreCase) && Str((g["Identifier"] as JsonObject)?["EquipSlot"]) == (legs ? "Legs" : "Body");
            foreach (var o in (g["Options"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
            {
                bool hit = imc && bit > 0 && o["AttributeMask"] is JsonValue mv && mv.TryGetValue<int>(out var mask) && (mask & bit) != 0
                    || (o["Manipulations"] as JsonArray)?.OfType<JsonObject>().Any(n => Str(n["Type"]) is "Atr" or "Shp" && n["Manipulation"] is JsonObject e && (Str(e["Attribute"]).Equals(tag, StringComparison.OrdinalIgnoreCase) || Str(e["Shape"]).Equals(tag, StringComparison.OrdinalIgnoreCase))) == true;
                if (hit && Str(o["Name"]) is { Length: > 0 } name) yield return name;
            }
        }
    }

    // ------------------------------------------------------------------ making it
    /// <summary>All the files of one outfit as they'll be: its models, its option files with a switch for every new piece, and what the pieces wear.</summary>
    public sealed class Made
    {
        public readonly Dictionary<string, byte[]> Files = new(StringComparer.OrdinalIgnoreCase); public readonly Dictionary<string, string> Expect = new(StringComparer.OrdinalIgnoreCase);
        public int Pieces, Models; public readonly List<string> Switches = new();
        /// <summary>The mod had Tailor's group of switches already: what's ticked in it has to get the new ones as well.</summary>
        public bool HadGroup;
    }

    /// <summary>Makes them, in memory. Throws, with nothing written, when anything about it isn't right.</summary>
    /// <param name="given">Game paths a body mod that's on brings (its metals and stones): the outfit doesn't need them. Null: it brings all itself.</param>
    public Made Make(SwapOutfit o, Func<string, bool>? given, IReadOnlyDictionary<string, IReadOnlyDictionary<string, List<string>>>? choices, CancellationToken ct = default)
    {
        using var room = new Room(); var res = new Made(); var opts = new ModOptions(o.Root); foreach (var j in opts.Files.Keys) res.Expect[j] = File.Exists(Path.Combine(o.Root, j)) ? BackupStore.Sha(File.ReadAllBytes(Path.Combine(o.Root, j))) : "";
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var names = PartSwitches.Names(opts); var shapes = new List<string>(); res.HadGroup = names.Count > 0; var numbers = new Dictionary<string, int>(); var puts = new List<(string tag, List<(string attr, string name)> on)>(); var sets = o.Files.Select(f => (f.Legs, f.Set)).Distinct().GroupBy(x => x.Legs).ToDictionary(g => g.Key, g => g.Count());
        foreach (var f in o.Files)
        {
            ct.ThrowIfCancellationRequested(); var was = File.ReadAllBytes(Path.Combine(o.Root, f.Rel)); if (BackupStore.Sha(was) != f.Sha) throw new IOException($"{f.Rel} changed since it was looked at. Look again.");
            var m = MdlFile.Read(was); var adds = Think(o, f, m, opts, room); var goes = f.Changes.Where(c => c.Goes).ToList(); if (goes.Count == 0) continue;
            string tag = PartSwitches.TagOf(o.ModDir, f.Rel, m);
            // called as a save calls them, so they're known again when the piece is opened (two tops in one mod: told apart)
            string called = sets[f.Legs] > 1 ? $"Piercing ({f.Set}): " : "Piercing: ";
            var now = Changed(m, was, goes, adds, tag, called, names, numbers.TryGetValue(tag, out int last) ? last : 0, out last, out var on); numbers[tag] = last;
            // the metals and stones, when no body mod that's on brings them
            var mats = adds.SelectMany(a => Piercings.MaterialsOf(a.Offer.Src, a.Offer.Bits.Select(b => b.Mesh))).Distinct().ToList(); var body = For(f.Legs)!; var look = Piercings.Look(Path.Combine(_bodies, body.Mod), Picked(choices, body.Mod), mats, given, out _);
            if (mats.FirstOrDefault(n => Piercings.BodyMaterialPath(n) is { Length: > 0 } gp && given?.Invoke(gp) != true && !look.Keys.Contains(gp, StringComparer.OrdinalIgnoreCase)) is { } none) throw new InvalidOperationException($"the body mod doesn't have what they're made of ({Path.GetFileName(none)}).");
            var homes = opts.AllProviding(f.Rel); foreach (var (gp, b) in look) { string rel = $"{AccessoryMerge.Folder}/{gp}"; res.Files[rel] = b; foreach (var c in homes) if (c.Node["Files"] is not JsonObject have || !have.Any(x => Norm(x.Key).Equals(gp, StringComparison.OrdinalIgnoreCase))) changed.Add(opts.SetFile(c, gp, rel)); }
            res.Files[f.Rel] = now; res.Expect[f.Rel] = f.Sha; res.Pieces += adds.Count; res.Models++; puts.Add((tag, on)); shapes.AddRange(adds.SelectMany(a => a.From.Shapes));
        }
        if (res.Models == 0) throw new InvalidOperationException("nothing here can be changed.");
        foreach (var g in puts.GroupBy(p => p.tag)) changed.UnionWith(PartSwitches.Put(opts, g.Key, g.SelectMany(p => p.on).ToList()));
        changed.UnionWith(ShapeSwitches.Follow(opts, shapes));
        res.Switches.AddRange(puts.SelectMany(p => p.on).Select(x => x.name).Distinct());
        foreach (var j in changed) res.Files[j] = opts.Bytes(j);
        foreach (var rel in res.Files.Keys) { BackupStore.Writable(o.Root, rel); if (!res.Expect.ContainsKey(rel) && File.Exists(Path.Combine(o.Root, rel))) res.Expect[rel] = BackupStore.Sha(File.ReadAllBytes(Path.Combine(o.Root, rel))); }
        foreach (var k in res.Files.Where(x => res.Expect.TryGetValue(x.Key, out var s) && s == BackupStore.Sha(x.Value)).Select(x => x.Key).ToList()) res.Files.Remove(k);
        return res;
    }
    static IReadOnlyDictionary<string, List<string>>? Picked(IReadOnlyDictionary<string, IReadOnlyDictionary<string, List<string>>>? choices, string mod) => choices?.GetValueOrDefault(mod);

    /// <summary>One model with the old pieces out and the new ones on. Everything else in it stays as it was, point for point.</summary>
    static byte[] Changed(MdlFile m, byte[] was, List<OldPiercings.Change> goes, List<Add> adds, string tag, string called, IReadOnlyDictionary<string, string> names, int from, out int last, out List<(string attr, string name)> on)
    {
        var src = MdlFile.Read(was); var olds = goes.SelectMany(c => c.Olds).ToList(); var clouds = olds.Select(p => p.Bits.SelectMany(b => Piercings.PointsOf(src, b.Mesh, b.Tris)).ToList()).ToList(); var touched = new HashSet<int>();
        void Fold(int mesh, IEnumerable<int> tris) { HairMashup.LeaveOut(m, new[] { new AccessoryMerge.Piece(mesh, "", 0, Array.Empty<string>()) { Tris = tris.ToArray() } }); touched.Add(mesh); }
        foreach (var b in olds.SelectMany(p => p.Bits)) Fold(b.Mesh, b.Tris);
        // the same pieces as seen from further off: in the same materials, where the old ones were
        var mats = olds.SelectMany(p => p.Bits).Select(b => src.Meshes[b.Mesh].MaterialIndex).ToHashSet();
        for (int lod = 1; lod < src.LodCount; lod++) foreach (int mi in src.LodMeshes(lod)) if (mats.Contains(src.Meshes[mi].MaterialIndex) && !BodySurface.IsSkin(src, mi))
            foreach (var bit in LooseBits.Of(src, mi)) if (clouds.Any(c => { var lo = c.Aggregate(Vector3.Min) - new Vector3(0.0015f); var hi = c.Aggregate(Vector3.Max) + new Vector3(0.0015f); return bit.Lo.X >= lo.X && bit.Lo.Y >= lo.Y && bit.Lo.Z >= lo.Z && bit.Hi.X <= hi.X && bit.Hi.Y <= hi.Y && bit.Hi.Z <= hi.Z; })) Fold(mi, bit.Tris);
        // a part with nothing left in it goes, with its material; the parts' own ticks move along with their new numbers
        bool Bare(int mi) { var i = m.ReadIndices(mi); for (int k = 0; k + 2 < i.Length; k += 3) if (i[k] != i[k + 1] && i[k + 1] != i[k + 2] && i[k] != i[k + 2]) return false; return true; }
        var lod0 = m.LodMeshes(0).ToList(); var ticks = PartSwitches.Found(src, tag, names).Where(t => Jewels.MarkOf(src, lod0[t.Key]).Length == 0).ToList(); foreach (var n in m.AttributeNames.Where(n => PartTag(n, tag)).ToList()) for (int mi = 0; mi < m.Meshes.Count; mi++) m.SetMeshAttribute(mi, n, false);
        var empty = lod0.Where(mi => touched.Contains(mi) && Bare(mi)).ToList(); var used = empty.Select(mi => m.MaterialNames[m.Meshes[mi].MaterialIndex]).ToHashSet(); var tick = new SortedDictionary<int, string>();
        if (empty.Count > 0 && empty.Count < lod0.Count && m.TakeOut(empty, out _)) { int n = 0; for (int k = 0; k < lod0.Count; k++) if (!empty.Contains(lod0[k])) { foreach (var t in ticks.Where(t => t.Key == k)) tick[n] = t.Value; n++; } m.DropUnused(used.Contains); }
        else foreach (var (k, v) in ticks) if (!empty.Contains(lod0[k])) tick[k] = v;
        var taken = m.AttributeNames.Where(Jewels.IsMark).Select(Jewels.NumberOf).ToHashSet(); int next = from; int Free() { do next++; while (taken.Contains(next)); return next; }
        var parts = new List<AccessoryMerge.From>(); var made = new List<(string attr, string name)>(); int whole = 0;
        foreach (var g in adds.GroupBy(a => a.New))
        {
            var spot = g.Key.Spot; string mark = Jewels.Mark(tag, Free(), spot.Sides.Count > 0); whole++; made.Add((mark, called + spot.Name)); var look = spot.Looks.FirstOrDefault(l => l.Look.Key == g.Key.Look); var others = spot.Hangs ? null : spot.Looks.Where(l => l != look).Select(l => (l.Look.Name, l.Materials.ToArray())).ToList();
            foreach (var a in g) foreach (var b in a.Offer.Bits) parts.Add(new AccessoryMerge.From(a.Offer.Src, a.Offer.GamePath, b.Mesh, a.Offer.Mod) { Tris = b.Tris, Attributes = new[] { mark }.Concat(a.Tags).ToArray(), Place = a.Move, Whole = whole, Name = spot.Name, Look = look?.Look.Name ?? "", Others = others });
        }
        last = next; var bytes = m.Write();
        if (parts.Count > 0)
        {
            var r = AccessoryMerge.Merge(bytes, "chara/equipment/e0000/model/c0201e0000_top.mdl", parts, (_, _) => (null, false), new[] { ("c0201", 1) });
            if (r.Refused.Count > 0 || r.NewMeshes.Count != parts.Count) throw new InvalidOperationException(string.Join(" ", r.Notes.Distinct()) is { Length: > 0 } n ? n : "the new pieces couldn't be added."); bytes = r.Model;
        }
        m = MdlFile.Read(bytes); var skin = new BodySurface(); skin.Add(m, "own", BodySurface.SkinOf(m)); skin.Build(); if (Jewels.Ride(m, new[] { skin }) > 0) bytes = m.Write(); bytes = Jewels.Packed(bytes);
        m = MdlFile.Read(bytes); if (m.AttributeNames.Any(n => PartTag(n, tag)) || tick.Count > 0) { PartSwitches.Mark(m, tag, tick); m.DropUnused(n => PartTag(n, tag)); bytes = m.Write(); }
        m = MdlFile.Read(bytes); if (!m.Write().AsSpan().SequenceEqual(bytes)) throw new IOException("the model didn't read back the same.");
        if (m.MaterialNames.Count > Jewels.MostMaterials || m.AttributeNames.Count > Jewels.MostAttributes) throw new InvalidOperationException("the game doesn't take that many materials or names in one model.");
        // pieces put on by an earlier save keep their ticks
        on = PartSwitches.Attrs(m, tag, tick).Where(x => !Jewels.IsMark(x.attr)).ToList();
        foreach (var (mark, _) in Jewels.On(MdlFile.Read(Jewels.Apart(was)))) if (names.TryGetValue(mark, out var name)) on.Add((mark, name));
        on.AddRange(made); return bytes;
    }
    static bool PartTag(string n, string tag) => n.StartsWith($"atrx_t{tag}p", StringComparison.OrdinalIgnoreCase);
}
