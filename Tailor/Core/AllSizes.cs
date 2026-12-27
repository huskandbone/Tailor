// Tailor - every size of a mod refitted in one go (0.3.1). A mod keeps its sizes in options, however its maker arranged them: one
// pick-one group, several, a tick per piece, a combining group, or all in the default option, and one file may be in many options.
// So nothing is assumed: every option is read, every top and bottom it puts into the game is found once, and each is measured
// against the bodies you have to tell what it was made for. The refitted ones go into a copy of the whole mod, under the very paths
// they had: its options aren't rewritten, so their names, order and rules are the maker's, and every other file is as it was.
// A size that can't be refitted stays as the maker's in the copy, and is said so. The mod itself is only read.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Tailor.Core;

/// <summary>The bodies you have for one half (the chest or the legs), and where their files are.</summary>
public sealed class HalfBodies
{
    public string ModDir = "", Root = "", GamePath = "";
    public List<SizeOption> Sizes = new();
    public List<BodyFinder.Pack> Packs = new();
    public string FileOf(string key) { var (mod, rel) = SizeOptions.Split(key); return Path.Combine(mod.Length == 0 ? Root : Path.Combine(ModDir, mod), rel); }
    public string PackOf(SizeOption o) => o.Mod.Length > 0 ? o.Mod : Path.GetFileName(Root.TrimEnd('\\', '/'));
    public SizeOption? Find(string key) => Sizes.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase));
}

public enum SizeState { Ready, Cannot, Same, Working, Done, Failed, Left }

/// <summary>One model file of the mod: a size of a top or of bottoms.</summary>
public sealed class SizeFileRow
{
    public string Rel = "", Part = "";                       // Part: Chest or Legs
    public readonly List<string> GamePaths = new(), Options = new();
    public long Bytes; public string Sha = "";
    /// <summary>The file to read: its place in the mod, or what a link there leads to.</summary>
    public string From0 = "";
    /// <summary>What it was made for: a shape's key, or RefitField.Self (the body inside it).</summary>
    public string From = "", FromLabel = "", To = "", ToLabel = "", Size = "";
    public double Off; public bool BySkin;
    /// <summary>Ticked: it's refitted. A size that can't be isn't, and Why says so.</summary>
    public bool Use;
    public volatile SizeState State = SizeState.Ready;
    public string Why = "", Said = "";
    /// <summary>Its skin is so far off every body that it's likely another race's own: not ticked until asked.</summary>
    public bool OwnRace;
    public bool CanUse => State is not (SizeState.Cannot or SizeState.Same);
    /// <summary>What it's called: its options ("Size: Small"), or its file.</summary>
    public string Name => Options.Count == 0 ? Path.GetFileName(Rel) : Options.Count <= 2 ? string.Join(", ", Options) : $"{Options[0]}, {Options[1]} and {Options.Count - 2} more";
}

public sealed class AllSizes
{
    public string BaseRoot = "", ModName = "";
    public readonly List<SizeFileRow> Rows = new();
    /// <summary>The whole mod: how many files, and how much room a copy takes.</summary>
    public int Files; public long Room;
    /// <summary>Its links that lead somewhere a copy can't follow: the new mod goes without them (0.3.2; they were left out and nobody said so).</summary>
    public List<(string Rel, string Why)> LeftBehind = new();
    /// <summary>Its models that aren't tops or bottoms (gloves, shoes, hats): copied as they are.</summary>
    public int Others;
    public IReadOnlyDictionary<string, HalfBodies> Bodies = new Dictionary<string, HalfBodies>();

    static string Norm(string p) => p.Replace('\\', '/').TrimStart('/');
    static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    static readonly string[] Accessories = { "Earrings", "Necklace", "Bracelets", "Ring" };

    // ------------------------------------------------------------------ looking
    /// <summary>Reads the mod's options, finds every top and bottom, and tells what each was made for. Slow: off the game's frame.</summary>
    /// <param name="step">done, of how many.</param>
    public static AllSizes Look(string baseRoot, string modName, IReadOnlyDictionary<string, HalfBodies> bodies, CancellationToken ct, Action<int, int>? step = null)
    {
        var r = new AllSizes { BaseRoot = baseRoot, ModName = modName, Bodies = bodies };
        ModOptions opts;
        try { opts = new ModOptions(baseRoot); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { throw new IOException($"One of this mod's option files can't be read ({e.Message}).", e); }
        var tree = ModTree.Read(baseRoot, ct); r.Files = tree.Files.Count; r.Room = tree.Room; r.LeftBehind = tree.Cannot;
        if (tree.Cannot.FirstOrDefault(x => !x.Rel.Contains('/') && x.Rel.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) is { Rel: { } json } gone) throw new IOException($"Its option file {json} can't come along: {gone.Why.TrimEnd('.')}");
        var by = new Dictionary<string, SizeFileRow>(StringComparer.OrdinalIgnoreCase);
        var names = CombiningNames(opts);
        foreach (var c in opts.Containers())
        {
            if (c.Node["Files"] is not JsonObject files) continue;
            foreach (var (gp, v) in files)
            {
                var g = Norm(gp).ToLowerInvariant(); var said = Norm(Str(v));
                if (!g.EndsWith(".mdl", StringComparison.Ordinal) || said.Length == 0) continue;
                var rel = ModTree.Tidy(baseRoot, said) ?? said;      // 0.3.2: one file is one size, however its path is written
                if (!by.TryGetValue(rel, out var row)) by[rel] = row = new SizeFileRow { Rel = rel };
                if (!row.GamePaths.Contains(g)) row.GamePaths.Add(g);
                var name = names.GetValueOrDefault(c.Node, c.Name);
                if (!row.Options.Contains(name)) row.Options.Add(name);
            }
        }
        var models = new List<(SizeFileRow row, bool skin)>();       // 0.3.2: read when it's their turn (three at once at most), not all of them kept (a big mod filled the memory)
        foreach (var row in by.Values)
        {
            ct.ThrowIfCancellationRequested();
            var slots = row.GamePaths.Select(g => new ModModel { GamePaths = { g } }.Slot).Distinct().ToList();
            string slot = slots.FirstOrDefault(s => s is "Chest" or "Legs") ?? slots.FirstOrDefault(Accessories.Contains) ?? "";
            if (slot.Length == 0) { r.Others++; continue; }
            void Cannot(string why) { row.State = SizeState.Cannot; row.Why = why; row.Use = false; }
            bool half = slot is "Chest" or "Legs"; row.Part = half ? slot : "";
            MdlFile? m = null; string bad = "";
            try
            {
                BackupStore.Within(baseRoot, row.Rel);
                if (tree.Find(row.Rel) is not { } file) bad = tree.Cannot.FirstOrDefault(x => row.Rel.StartsWith(x.Rel, StringComparison.OrdinalIgnoreCase) && (row.Rel.Length == x.Rel.Length || row.Rel[x.Rel.Length] == '/')) is { Why: { } link } ? link : "its file isn't in the mod's folder.";
                else { row.From0 = file.From; var b = File.ReadAllBytes(file.From); row.Bytes = b.Length; row.Sha = BackupStore.Sha(b); m = MdlFile.Read(b); Whole(m); }
            }
            catch (IOException e) when (e.Message.Contains("outside", StringComparison.Ordinal)) { bad = "its file is outside the mod's folder."; }
            catch (UnauthorizedAccessException) { bad = "Windows won't let Tailor read its file."; }
            catch (Exception) { bad = "its file is damaged: part of it is missing or makes no sense."; m = null; }
            if (m != null && !half)
            {
                // a jacket worn as a necklace is clothes; an earring isn't
                try { row.Part = ClothMashup.BodyPartOf(m); } catch { }
                if (row.Part.Length == 0) { r.Others++; continue; }
            }
            if (row.Part.Length == 0) { r.Others++; continue; }
            r.Rows.Add(row);
            if (bad.Length > 0) { Cannot(bad); continue; }
            if (slots.Contains("Chest") && slots.Contains("Legs")) { Cannot("one file is both a top and bottoms, so it has no one body shape."); continue; }
            if (!bodies.TryGetValue(row.Part, out var bd) || bd.Sizes.Count == 0) { Cannot($"no body mod you have has {(row.Part == "Chest" ? "a chest" : "legs")} for it."); continue; }
            bool womens = BodyFinder.IsWomens(bd.GamePath);
            var races = row.GamePaths.Select(g => Regex.Match(g, @"/c(\d\d)\d\d")).Where(x => x.Success).Select(x => int.Parse(x.Groups[1].Value)).Distinct().ToList();
            if (races.Count > 0 && !races.Any(x => x % 2 == 0 == womens)) { Cannot($"it's for {(womens ? "men" : "women")}, and the body is for {(womens ? "women" : "men")}."); continue; }
            if (races.Count > 0 && races.All(x => x is 11 or 12)) { Cannot("it's made for Lalafell, whose body is another one altogether."); continue; }
            models.Add((row, RefitField.SkinPoints(m!) >= 200));
        }
        int all = Math.Max(1, models.Select(x => x.row.Part).Distinct().Sum(p => bodies[p].Sizes.Count)), done = 0; step?.Invoke(0, all);
        foreach (var part in models.Select(x => x.row.Part).Distinct().ToList())
        {
            var bd = bodies[part]; var mine = models.Where(x => x.row.Part == part).ToList();
            var scores = mine.Select(_ => new List<(int idx, double score, string kind)>()).ToArray();
            Parallel.For(0, bd.Sizes.Count, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, i =>
            {
                MdlFile? shape = null; BodySurface? surf = null;
                try
                {
                    shape = MdlFile.Read(File.ReadAllBytes(bd.FileOf(bd.Sizes[i].Key)));
                    surf = new BodySurface(); surf.Add(shape, "shape", BodySurface.SkinOf(shape)); surf.Build();
                }
                catch (Exception e) when (e is not OperationCanceledException) { shape = null; }      // a body file that can't be read isn't a shape to go by
                if (shape != null)
                    for (int k = 0; k < mine.Count; k++)
                    {
                        ct.ThrowIfCancellationRequested();
                        try { var (sc, kind) = RefitField.Fit(MdlFile.Read(File.ReadAllBytes(mine[k].row.From0)), shape, surf); lock (scores) scores[k].Add((i, sc, kind)); } catch (Exception e) when (e is not OperationCanceledException) { }
                    }
                step?.Invoke(Interlocked.Increment(ref done), all);
            });
            for (int k = 0; k < mine.Count; k++) MadeFor(mine[k].row, mine[k].skin, BodyFinder.Best(scores[k], bd.Sizes, -1), bd);
        }
        r.Rows.Sort((a, b) => string.CompareOrdinal(a.Part, b.Part));       // List.Sort isn't stable: put back in the mod's order below
        var order = by.Values.Select((x, i) => (x, i)).ToDictionary(x => x.x, x => x.i);
        var sorted = r.Rows.OrderBy(x => x.Part, StringComparer.Ordinal).ThenBy(x => order[x]).ToList(); r.Rows.Clear(); r.Rows.AddRange(sorted);
        return r;
    }

    /// <summary>Reads to the end of every part, so a file cut short is found now and not halfway through.</summary>
    static void Whole(MdlFile m)
    {
        int points = 0;
        foreach (int mi in m.LodMeshes(0))
        {
            int n = m.Meshes[mi].VertexCount; points += n; if (n == 0) continue;
            foreach (var u in new[] { VUsage.Position, VUsage.Normal, VUsage.UV }) if (m.Element(mi, u) is { } e) m.ReadVec(mi, e, n - 1);
            foreach (var i in m.ReadIndices(mi)) if (i >= n) throw new InvalidDataException("a triangle without its points");
        }
        if (points == 0) throw new InvalidDataException("nothing in it");
    }

    /// <summary>What it was made for, the same way the open piece's is told.</summary>
    static void MadeFor(SizeFileRow row, bool ownSkin, List<(int idx, double score, string kind)> best, HalfBodies bd)
    {
        bool fits = best.Count > 0 && best[0].score < double.MaxValue;
        bool skin = fits && best[0].kind == "skin"; var named = row.Options.Select(BodyFinder.SizeIn).Where(s => s.Length > 0).Distinct().ToList();
        if (ownSkin && (!skin || best[0].score > 0.001))
        {
            row.From = RefitField.Self; row.FromLabel = "the body inside it"; row.Off = skin ? best[0].score : 0; row.Use = true;
            // drawn on another race's own body, it isn't near any of these: it can still be ticked
            var races = row.GamePaths.Select(g => Regex.Match(g, @"/c(\d\d)\d\d")).Where(x => x.Success).Select(x => int.Parse(x.Groups[1].Value)).ToList();
            if (skin && best[0].score > OtherRace && races.Count > 0 && races.All(x => x > 2))
            { row.Use = false; row.OwnRace = true; row.Why = $"its skin is {best[0].score * 100:0.0} cm off every body you have, so it's likely shaped for its own race. Tick it to try."; }
        }
        else if (fits)
        {
            var o = bd.Sizes[best[0].idx]; row.From = o.Key; row.FromLabel = Named(o, bd); row.Off = best[0].score; row.BySkin = skin; row.Use = true; row.Size = BodyFinder.SizeOf(o);
        }
        else { row.State = SizeState.Cannot; row.Why = "it doesn't touch any body you have, so there's nothing to tell its size by."; return; }
        // the maker's own word for the size, where no body you have tells it
        if (named.Count == 1 && row.Size.Length == 0) row.Size = named[0];
    }
    /// <summary>Metres off, on average, before a piece of another race's counts as made on that race's own body.</summary>
    const double OtherRace = 0.005;

    /// <summary>A shape's name in the list: "Bibo+ L".</summary>
    public static string Named(SizeOption o, HalfBodies bd) => o.Body.Length > 0 ? (o.Shape is "Default" or "" ? o.Body : o.Body + " " + o.Shape) : RefitMod.ShapeName(bd.PackOf(o), o);

    // ------------------------------------------------------------------ the target
    /// <summary>Sets what every size becomes. keepSizes: a small stays a small on the new body, where it has one; else all become
    /// the picked shape.</summary>
    /// <param name="part">The half <paramref name="target"/> is a shape of; the other half gets the same body's.</param>
    public void Aim(string part, SizeOption target, bool keepSizes)
    {
        foreach (var row in Rows)
        {
            if (row.State is SizeState.Cannot && row.To.Length == 0 && row.From.Length == 0) continue;
            if (!Bodies.TryGetValue(row.Part, out var bd)) continue;
            bool was = row.State is SizeState.Cannot or SizeState.Same; row.State = SizeState.Ready; row.Said = ""; row.To = row.ToLabel = "";
            SizeOption? to;
            if (row.Part == part) to = keepSizes && row.Size.Length > 0 ? BodyFinder.AtSize(bd.Sizes.Where(o => o.Body == target.Body), target, row.Size) : target;
            else
            {
                var of = bd.Sizes.Where(o => o.Body == target.Body).ToList();
                to = of.Count == 0 ? null : keepSizes && row.Size.Length > 0 ? BodyFinder.AtSize(of, target, row.Size) : SizeOptions.Companion(target.Name, of) ?? BodyFinder.Closest(of, target);
            }
            if (to == null) { row.State = SizeState.Cannot; row.Why = $"{target.Body} has no {(row.Part == "Chest" ? "chest" : "legs")} among your mods."; continue; }
            row.To = to.Key; row.ToLabel = Named(to, bd);
            if (string.Equals(row.To, row.From, StringComparison.OrdinalIgnoreCase)) { row.State = SizeState.Same; row.Why = "it's made for that already."; continue; }
            if (was && !row.OwnRace) { row.Why = ""; row.Use = true; }
            string got = BodyFinder.SizeOf(to);
            if (keepSizes && row.Size.Length > 0 && got.Length > 0 && got != row.Size) row.Said = $"{target.Body} has no {row.Size}: {got} is the nearest.";
        }
    }

    public int Ticked => Rows.Count(x => x.Use && x.CanUse);

    // ------------------------------------------------------------------ doing it
    public sealed class Outcome { public int Done, Failed, Left; public string Folder = ""; public bool Saved; public string Why = ""; }
    /// <summary>What's happening, for the bar: how many of how many, and what.</summary>
    public volatile int Step; public volatile int Steps = 1; public volatile string Doing = "";
    /// <summary>The mod this made, until someone has said so.</summary>
    public readonly ToldOnce Placed = new();
    /// <summary>For the tests: called before each size.</summary>
    public Action<SizeFileRow>? Before;

    /// <summary>Refits every ticked size, one after another, into a new mod. Throws OperationCanceledException when stopped; then,
    /// or when anything stops the whole, there's no new mod at all. A size that fails stays as its maker's.</summary>
    public Outcome Run(string newRoot, string newName, SizeOption target, string targetPart, BodySurface? body, CancellationToken ct)
    {
        var res = new Outcome { Folder = Path.GetFileName(newRoot) };
        var todo = Rows.Where(x => x.Use && x.CanUse && x.To.Length > 0).ToList();
        foreach (var x in Rows) if (x.State is SizeState.Done or SizeState.Failed or SizeState.Left or SizeState.Working) { x.State = SizeState.Ready; x.Said = ""; }
        if (todo.Count == 0) { res.Why = "Nothing is ticked."; return res; }
        var tree = ModTree.Read(BaseRoot, ct); long free = FreeAt(newRoot), room = Math.Max(Room, tree.Room), want = room + room / 20 + (64L << 20);
        if (free >= 0 && free < want) { res.Why = $"There isn't enough room: it needs about {Mb(want)}, and the drive has {Mb(free)} free."; return res; }
        var bd = Bodies[targetPart]; string type = RefitMod.BodyType(bd.PackOf(target), target);
        string oldDir = Path.GetFileName(BaseRoot.TrimEnd('\\', '/')), newDir = Path.GetFileName(newRoot.TrimEnd('\\', '/'));
        Steps = todo.Count + 1; Step = 0;
        try
        {
            BackupStore.NewFolder(newRoot, to =>
            {
                var fields = new Dictionary<string, RefitField>(StringComparer.OrdinalIgnoreCase); var made = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var json = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);          // the option files that changed (a piece's on/off switches)
                bool switches = PartSwitches.InMod(BaseRoot); var labels = switches ? PartSwitches.Names(BaseRoot) : new();
                foreach (var row in todo)
                {
                    ct.ThrowIfCancellationRequested(); row.State = SizeState.Working; Doing = row.Name; Before?.Invoke(row);
                    byte[] done; EditResult r;
                    try
                    {
                        var bytes = File.ReadAllBytes(tree.Find(row.Rel)?.From ?? throw new IOException("its file isn't in the mod's folder any more"));
                        if (row.Sha.Length > 0 && BackupStore.Sha(bytes) != row.Sha) throw new IOException("its file changed since it was looked at. Look again");
                        (done, r) = Refit(bytes, row, Bodies[row.Part], fields, body, ct);
                        if (switches) done = Retag(done, row, PartSwitches.TagOf(oldDir, row.Rel, MdlFile.Read(done)), PartSwitches.Tag(newDir, row.Rel), labels, json);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception e) { row.State = SizeState.Failed; row.Said = e.Message.TrimEnd('.') + ". It stays as it was."; res.Failed++; Step++; continue; }
                    // writing is outside of that: a full drive isn't one size's trouble, it ends the whole
                    var full = BackupStore.Within(to, row.Rel); Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.WriteAllBytes(full, done); made.Add(row.Rel);
                    row.State = SizeState.Done; row.Said = $"{r.RefitPoints:N0} points moved, up to {r.RefitMost * 100:0.0} cm." + (row.Said.Length > 0 ? " " + row.Said : ""); res.Done++;
                    Step++;
                }
                if (res.Done == 0) throw new NothingDone();
                foreach (var x in Rows) if (!todo.Contains(x) && x.CanUse) { x.State = SizeState.Left; x.Said = "Not ticked: as it was."; }
                res.Left = Rows.Count - res.Done - res.Failed;
                Doing = "copying the rest of the mod";
                foreach (var (rel, b) in json) { made.Add(Norm(rel)); File.WriteAllBytes(BackupStore.Within(to, rel), b!); }
                string note = $"{ModName} refitted to {target.Body} with Tailor: {res.Done} of {Rows.Count} sizes.";
                RefitMod.Rename(BaseRoot, to, json, newName, note); made.Add(ModOptions.MetaFile);
                string bodyFile = RefitMod.Folder + "/body.txt", listFile = RefitMod.Folder + "/sizes.txt"; made.Add(bodyFile); made.Add(listFile);
                Directory.CreateDirectory(Path.Combine(to, RefitMod.Folder));
                File.WriteAllText(Path.Combine(to, bodyFile), type); File.WriteAllText(Path.Combine(to, listFile), Report());
                foreach (var f in tree.Files)
                {
                    ct.ThrowIfCancellationRequested(); if (made.Contains(f.Rel)) continue;
                    var full = BackupStore.Within(to, f.Rel); Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.Copy(f.From, full);
                }
                Step++;
            }, ct);
            res.Saved = true; Placed.Put(res.Folder, newName);
        }
        catch (NothingDone) { res.Why = "None of the sizes could be refitted, so no mod was made."; }
        finally { Doing = ""; foreach (var x in Rows) if (x.State == SizeState.Working || !res.Saved && x.State is SizeState.Done or SizeState.Left) { x.State = SizeState.Ready; x.Said = ""; } }
        return res;
    }
    sealed class NothingDone : Exception { }

    /// <summary>One size: the very refit the open piece gets with nothing else set.</summary>
    static (byte[] bytes, EditResult r) Refit(byte[] bytes, SizeFileRow row, HalfBodies bd, Dictionary<string, RefitField> fields, BodySurface? body, CancellationToken ct)
    {
        var m = MdlFile.Read(bytes); string key = row.From + ">" + row.To;
        if (row.From == RefitField.Self || !fields.TryGetValue(key, out var f))
        {
            MdlFile Shape(string k)
            {
                var o = bd.Find(k) ?? throw new IOException("the body it needs isn't there any more"); var bare = RefitMod.Bare(o, bd.PackOf(o), bd.GamePath, bd.Sizes);
                try { return MdlFile.Read(File.ReadAllBytes(bd.FileOf(bare.Key))); } catch (Exception e) when (e is not OperationCanceledException) { throw new IOException($"the body {Named(o, bd)} can't be read ({e.Message})", e); }
            }
            var from = row.From == RefitField.Self ? m : Shape(row.From); var to = Shape(row.To); MdlFile? other = null;
            try { if (BodyFinder.OtherHalf(bd.ModDir, bd.Root, bd.Find(row.To)!, bd.GamePath, bd.Packs) is { } of && File.Exists(of)) other = MdlFile.Read(File.ReadAllBytes(of)); }
            catch (Exception) { }                                      // the body's other half only helps at the waist
            ct.ThrowIfCancellationRequested(); f = RefitField.Build(from, to, key, other);
            if (row.From != RefitField.Self) fields[key] = f;
        }
        if (f.LayoutMismatch || f.Matched < f.Points / 2) throw new IOException("the two bodies don't wear the same skin texture, so Tailor can't tell how one becomes the other");
        var r = GearEditor.Apply(bytes, new EditSettings { Slot = row.Part, RefitFrom = row.From, RefitTo = row.To }, body, ct, new NearestCache(), refit: f);
        if (r.RefitPoints == 0) throw new IOException("none of it is near the body, so nothing would move");
        var back = MdlFile.Read(r.Bytes);
        if (!back.Write().AsSpan().SequenceEqual(r.Bytes)) throw new IOException("the refitted model didn't read back the same");
        return (r.Bytes, r);
    }

    /// <summary>A piece's own on/off switches are named after the mod they're in: the names of the new one go on.</summary>
    byte[] Retag(byte[] b, SizeFileRow row, string was, string now, IReadOnlyDictionary<string, string> labels, Dictionary<string, byte[]?> json)
    {
        if (was == now) return b; var m = MdlFile.Read(b); var on = PartSwitches.Found(m, was, labels); var attrs = PartSwitches.Attrs(m, now, on);
        b = PartSwitches.Renamed(b, was, now); if (attrs.Count == 0) return b;
        foreach (var (f, x) in PartSwitches.Files(BaseRoot, was, new Dictionary<int, string>(), json)) json[f] = x;
        foreach (var (f, x) in PartSwitches.Files(BaseRoot, now, attrs, json)) json[f] = x;
        return b;
    }

    /// <summary>The plain list: what worked, what didn't and why.</summary>
    public string Report()
    {
        var sb = new StringBuilder();
        void Of(string title, Func<SizeFileRow, bool> which)
        {
            var l = Rows.Where(which).ToList(); if (l.Count == 0) return; sb.Append(title).Append('\n');
            foreach (var x in l) sb.Append($"- {x.Name} ({(x.Part == "Chest" ? "top" : "bottoms")}{(x.ToLabel.Length > 0 && x.State == SizeState.Done ? $", {x.FromLabel} to {x.ToLabel}" : "")}): {(x.Said.Length > 0 ? x.Said : x.Why)}\n");
        }
        Of("Refitted:", x => x.State == SizeState.Done); Of("Didn't work, so as it was:", x => x.State == SizeState.Failed);
        Of("Left as it was:", x => x.State is not (SizeState.Done or SizeState.Failed));
        return sb.ToString();
    }

    // ------------------------------------------------------------------ files
    static long FreeAt(string path) { try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace; } catch { return -1; } }
    public static string Mb(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} GB" : $"{Math.Max(1, b >> 20):N0} MB";

    /// <summary>A combining group keeps its files by mix of ticks, most without a name: named by the ticks they stand for.</summary>
    static Dictionary<JsonNode, string> CombiningNames(ModOptions opts)
    {
        var res = new Dictionary<JsonNode, string>(ReferenceEqualityComparer.Instance);
        foreach (var root in opts.Files.Values)
            foreach (var g in opts.OneFile ? (root["Groups"] as JsonArray)?.OfType<JsonObject>() ?? Array.Empty<JsonObject>() : new[] { root }.OfType<JsonObject>())
            {
                if (Str(g["Type"]) != "Combining" || g["Containers"] is not JsonArray cs) continue;
                var names = (g["Options"] as JsonArray)?.Select(o => Str(o?["Name"])).ToList() ?? new();
                for (int i = 0; i < cs.Count; i++)
                    if (cs[i] is JsonObject c && Str(c["Name"]).Length == 0)
                    { var on = names.Where((_, k) => (i >> k & 1) != 0).ToList(); res[c] = $"{Str(g["Name"])}: {(on.Count == 0 ? "none ticked" : string.Join(" + ", on))}"; }
            }
        return res;
    }
}
