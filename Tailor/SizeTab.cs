// Tailor - the Size tab (0.2.8): what makes your character big for other players to download and draw, by mod, and
// what to do about it. 0.2.9: every kind of file, and not only what's loaded on you now - the emotes, effects and sounds
// your switched-on mods swap in for you count too (they travel with you even while they aren't playing). 0.2.10:
// lighter suggestions (bump and mask textures 1024, colour 1024 away from the face), dye maps never touched, a before
// and after preview, and "Put everything back". Textures can be made smaller here (their biggest copy dropped, with a backup first); whole
// mods can be turned off in your collection and back on.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Tailor.Core;

namespace Tailor;

public sealed class SizeTab
{
    readonly Plugin _p;
    List<SizeFile> _files = new();
    List<SizeMod> _mods = new();
    SizeTotals _totals = new();
    Dictionary<string, string> _names = new();
    int _unread, _modsUnread;
    bool _everything = true;                           // the view: everything your mods add for you, or only what's on you now
    bool _busy, _scanned;
    string _note = "", _err = "";
    string _confirm = "";                              // "all", or a mod folder: the fix waiting for a yes
    List<(string modDir, BackupEntry entry)> _lastFix = new();
    readonly List<(Guid coll, string dir, string name)> _off = new();   // turned off from here, this session

    static float S => ImGuiHelpers.GlobalScale;
    static string MiB(long b) => SizeReport.MiB(b);

    readonly SizePreview _preview;
    string _confirmBack = "";

    public SizeTab(Plugin p) { _p = p; _preview = new SizePreview(ConvertedCopy); }

    public void Dispose() => _preview.Dispose();

    // ------------------------------------------------------------------ looking
    public void Scan()
    {
        if (_busy) return;
        _busy = true; _err = "";
        _p.Framework.RunOnFrameworkThread(() =>
        {
            if (!_p.Penumbra.Available) { _err = "Penumbra isn't running (or is too old)."; _busy = false; return; }
            List<(string actual, List<string> games)> loaded;
            using (_p.Cost.Time("Size: your files (Penumbra)")) loaded = _p.Penumbra.AllFiles();
            string dir = _p.Penumbra.ModDirectory();
            var names = _p.Penumbra.ModList();
            var coll = _p.Penumbra.PlayerCollection();
            Task.Run(async () =>
            {
                try
                {
                    var list = new List<(string, string, string, List<string>, bool)>();
                    int modsUnread = 0;
                    if (dir.Length > 0)
                    {
                        string root = Path.GetFullPath(dir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                        // what's loaded on you now
                        foreach (var (actual, games) in loaded)
                        {
                            string full;
                            try { full = Path.GetFullPath(actual); } catch { continue; }
                            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;   // the game's own files: nobody downloads those
                            var rel = full.Substring(root.Length);
                            int cut = rel.IndexOfAny(new[] { '\\', '/' });
                            if (cut <= 0) continue;
                            list.Add((full, rel.Substring(0, cut), rel.Substring(cut + 1), games, true));
                        }
                        // what your switched-on mods swap in that could load on you later (emotes, effects, sounds)
                        if (coll is { } c)
                        {
                            var settings = await _p.Framework.RunOnFrameworkThread(() =>
                            {
                                // 0.2.12: on the game's frame, so timed (logged when slow)
                                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                                var all = _p.Penumbra.AllModSettings(c.id);
                                double ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                                if (ms >= FrameCost.Slow) Plugin.Log.Warning($"Tailor took {ms:F1} ms of a game frame (Size: every mod's settings from Penumbra, {all?.Count ?? 0} mods)");
                                return all;
                            });
                            if (settings == null)
                            {

                                settings = new(StringComparer.OrdinalIgnoreCase);
                                var dirs = names.Keys.ToList();
                                for (int i = 0; i < dirs.Count; i += 40)       // a few mods a frame, so the game doesn't stutter
                                {
                                    var batch = dirs.Skip(i).Take(40).ToList();
                                    var got = await _p.Framework.RunOnFrameworkThread(() => batch.Select(d => (d, s: _p.Penumbra.ModSettings(c.id, d))).ToList());
                                    foreach (var (d, st) in got) if (st is { } v) settings[d] = v;
                                }
                            }
                            var wearer = new ModFiles.Wearer(loaded.SelectMany(x => x.games));
                            var best = new Dictionary<string, (int pri, string mod, string rel)>(StringComparer.OrdinalIgnoreCase);
                            foreach (var (mod, st) in settings)
                            {
                                if (!st.on) continue;
                                Dictionary<string, string> chosen;
                                try { chosen = ModFiles.Chosen(Path.Combine(root, mod), st.choices); }
                                catch { modsUnread++; continue; }
                                foreach (var (gp, rel) in chosen)
                                    if (!best.TryGetValue(gp, out var had) || st.priority > had.pri) best[gp] = (st.priority, mod, rel);
                            }
                            var byFile = new Dictionary<string, (string mod, string rel, List<string> games)>(StringComparer.OrdinalIgnoreCase);
                            foreach (var (gp, (_, mod, rel)) in best)
                            {
                                if (!ModFiles.CouldTravel(gp, wearer)) continue;
                                string full = Path.GetFullPath(Path.Combine(root, mod, rel));
                                if (!byFile.TryGetValue(full, out var e)) byFile[full] = e = (mod, rel, new List<string>());
                                e.games.Add(gp);
                            }
                            foreach (var (full, (mod, rel, games)) in byFile)
                                if (File.Exists(full)) list.Add((full, mod, rel, games, false));
                        }
                    }
                    var files = SizeReport.Read(list, out var unread);
                    await _p.Framework.RunOnFrameworkThread(() =>
                    {
                        _files = files; _names = names; _unread = unread; _modsUnread = modsUnread;
                        Regroup();
                        _scanned = true; _busy = false;
                    });
                }
                catch (Exception e)
                {
                    Plugin.Log.Warning(e, "Tailor: couldn't size up the character");
                    _err = "Couldn't look: " + e.Message; _busy = false;
                }
            });
        });
    }

    /// <summary>The mods and totals for the view picked (everything, or only what's on you now).</summary>
    void Regroup() => _mods = SizeReport.Group(_everything ? _files : _files.Where(f => f.OnYou), _names, _unread, out _totals);

    // ------------------------------------------------------------------ fixing
    /// <summary>Makes these textures smaller (each to its own target), a backup of each first.</summary>
    void Shrink(List<(SizeFile f, int target)> todo, string what)
    {
        if (_busy || todo.Count == 0) return;
        _busy = true; _note = ""; _err = "";
        string modRoot = _p.Penumbra.ModDirectory();
        var names = _p.Penumbra.ModList();
        Task.Run(() =>
        {
            var done = new List<(string, BackupEntry)>();
            var failed = new List<string>();
            string why = "";
            long saved = 0;
            foreach (var (f, target) in todo)
            {
                try
                {
                    var b = File.ReadAllBytes(f.FullPath);
                    var t = TexShrink.Read(b) ?? throw new InvalidOperationException("not a texture Tailor understands");
                    var plan = TexShrink.PlanFor(t, target);
                    if (!plan.Ok) throw new InvalidOperationException(plan.Why);
                    var from = plan.ViaPenumbra ? ConvertedCopy(f.FullPath, t, plan.PenumbraType) : b;
                    var small = plan.Drops > 0 ? TexShrink.Shrink(from, plan.Drops) : from;
                    var after = TexShrink.Read(small)!;
                    string how = target == t.Largest ? $"texture compressed to {after.FormatName} (was {t.FormatName})"
                               : $"texture made {after.Width}x{after.Height} (was {t.Width}x{t.Height})";
                    var e = _p.Backups.SaveInto(Path.Combine(modRoot, f.ModDir), f.ModDir, names.GetValueOrDefault(f.ModDir, f.ModDir), f.RelPath, small,
                                                BackupStore.Sha(b), how + (plan.ViaPenumbra ? " through Penumbra's converter" : "") + ", Size tab");
                    done.Add((f.ModDir, e));
                    saved += b.Length - small.Length;
                }
                catch (Exception e)
                {
                    failed.Add(Path.GetFileName(f.RelPath));
                    if (why.Length == 0) why = e.Message;
                    Plugin.Log.Warning(e, $"Tailor: couldn't make {f.RelPath} smaller");
                }
            }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                foreach (var d in done.Select(x => x.Item1).Distinct()) _p.Penumbra.ReloadMod(d);
                if (done.Count > 0) { _p.Penumbra.RedrawPlayer(); _lastFix = done; }
                _note = $"{what}: {done.Count} texture{(done.Count == 1 ? "" : "s")} made smaller, {MiB(saved)} saved (backups on the Backups tab)." +
                        (failed.Count > 0 ? $" Couldn't change: {string.Join(", ", failed.Take(4))}{(failed.Count > 4 ? "..." : "")} ({why})" : "") +
                        (done.Count > 0 ? " Your sync plugin doesn't notice by itself: run its analysis again to see the new size." : "");
                _busy = false;
                Scan();
            });
        });
    }

    /// <summary>The texture as Penumbra's converter writes it (same format, or BC7 for an uncompressed one, with its smaller
    /// copies), into a spare file outside the mod; checked before it's used. Background thread.</summary>
    byte[] ConvertedCopy(string modFile, TexInfo src, int penumbraType)
    {
        string dir = Path.Combine(Path.GetTempPath(), "Tailor-size");
        Directory.CreateDirectory(dir);
        string tmp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tex");
        try
        {
            var task = _p.Penumbra.ConvertTexture(modFile, tmp, penumbraType, true, out var error)
                       ?? throw new InvalidOperationException("Penumbra's texture converter didn't start: " + error);
            if (!task.Wait(TimeSpan.FromSeconds(90))) throw new TimeoutException("Penumbra's texture converter took too long.");
            if (!File.Exists(tmp)) throw new InvalidOperationException("Penumbra's texture converter didn't write a file.");
            var got = File.ReadAllBytes(tmp);
            if (!TexShrink.CheckConverted(src, TexShrink.Read(got), penumbraType, out var why)) throw new InvalidOperationException(why + " Nothing was changed.");
            return got;
        }
        catch (AggregateException ae) { throw new InvalidOperationException("Penumbra's texture converter: " + (ae.InnerException?.Message ?? ae.Message)); }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    void UndoLast()
    {
        if (_busy || _lastFix.Count == 0) return;
        _busy = true; _note = ""; _err = "";
        var todo = _lastFix.ToList();
        string modRoot = _p.Penumbra.ModDirectory();
        Task.Run(() =>
        {
            int back = 0; var failed = new List<string>();
            foreach (var (dir, e) in todo)
            {
                try { _p.Backups.Restore(e, Path.Combine(modRoot, dir)); back++; }
                catch (Exception ex) { failed.Add(Path.GetFileName(e.File)); Plugin.Log.Warning(ex, $"Tailor: couldn't put back {e.File}"); }
            }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                foreach (var d in todo.Select(x => x.modDir).Distinct()) _p.Penumbra.ReloadMod(d);
                _p.Penumbra.RedrawPlayer();
                _lastFix = new();
                _note = $"Put back {back} texture{(back == 1 ? "" : "s")} as they were." + (failed.Count > 0 ? " Couldn't put back: " + string.Join(", ", failed.Take(4)) + "." : "");
                _busy = false;
                Scan();
            });
        });
    }

    /// <summary>Every texture the Size tab has changed, put back as it first was (its oldest Size-tab backup). A file
    /// changed since by something else (a mod update, another tool) is left as it is and named.</summary>
    void PutAllBack()
    {
        if (_busy) return;
        _busy = true; _note = ""; _err = "";
        string modRoot = _p.Penumbra.ModDirectory();
        Task.Run(() =>
        {
            int back = 0, already = 0;
            var changed = new List<string>(); var failed = new List<string>(); var mods = new HashSet<string>();
            try
            {
                var groups = _p.Backups.List().Where(e => !e.IsSet && e.Note.EndsWith("Size tab", StringComparison.Ordinal))
                                       .GroupBy(e => (e.Mod, e.File.Replace('\\', '/').ToLowerInvariant()));
                foreach (var g in groups)
                {
                    var first = g.OrderBy(e => e.Saved).First();
                    var last = g.OrderBy(e => e.Saved).Last();
                    string target = Path.Combine(modRoot, first.Mod, first.File);
                    try
                    {
                        string now = File.Exists(target) ? BackupStore.Sha(File.ReadAllBytes(target)) : "";
                        if (now == first.ShaBefore) { already++; continue; }
                        if (now != last.ShaAfter) { changed.Add(Path.GetFileName(first.File)); continue; }
                        _p.Backups.Restore(first, Path.Combine(modRoot, first.Mod));
                        back++; mods.Add(first.Mod);
                    }
                    catch (Exception ex) { failed.Add(Path.GetFileName(first.File)); Plugin.Log.Warning(ex, $"Tailor: couldn't put back {first.File}"); }
                }
            }
            catch (Exception ex) { failed.Add(ex.Message); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                foreach (var d in mods) _p.Penumbra.ReloadMod(d);
                if (back > 0) _p.Penumbra.RedrawPlayer();
                _lastFix = new();
                _note = back == 0 && changed.Count == 0 && failed.Count == 0
                    ? "Nothing to put back: every texture the Size tab changed is already as it was."
                    : $"Put back {back} texture{(back == 1 ? "" : "s")} as they first were." + (already > 0 ? $" {already} already were." : "");
                if (changed.Count > 0) _err = $"Left as they are, because they changed since (a mod update?): {string.Join(", ", changed.Take(5))}{(changed.Count > 5 ? "..." : "")}.";
                if (failed.Count > 0) _err += (_err.Length > 0 ? " " : "") + $"Couldn't put back: {string.Join(", ", failed.Take(4))}.";
                _busy = false;
                Scan();
            });
        });
    }

    void SetMod(string dir, string name, bool on)
    {
        _note = ""; _err = "";
        _p.Framework.RunOnFrameworkThread(() =>
        {
            if (_p.Penumbra.PlayerCollection() is not { } coll) { _err = "Penumbra didn't say which collection your character uses."; return; }
            if (!_p.Penumbra.SetModEnabled(coll.id, dir, on, out var error)) { _err = $"Couldn't turn {name} {(on ? "on" : "off")}: {error}"; return; }
            if (on) _off.RemoveAll(x => x.dir == dir);
            else if (!_off.Any(x => x.dir == dir)) _off.Add((coll.id, dir, name));
            _p.Penumbra.RedrawPlayer();
            _note = $"{name} is {(on ? "on again" : "off")} in your collection \"{coll.name}\".";
            Scan();
        });
    }

    // ------------------------------------------------------------------ drawing
    public void Draw()
    {
        if (!_scanned && !_busy) Scan();
        Theme.Section(Ico.Search, "What makes you big");
        Theme.Wrapped("Every file your mods add for you, biggest first. Other players download these files and keep the textures in their " +
                      "graphics memory, so big ones make you slow to appear and heavy to draw. The game's own files don't count: everyone has those.", Theme.Muted);
        bool every = _everything;
        if (Theme.PairSwitch("szview", "Only what's on you now", "Everything your mods add for you", ref every,
                "What's loaded on your character this moment: your gear, hair, body and the like.",
                "Also the emotes, animations, effects and sounds your switched-on mods swap in for you, even while they aren't playing:\n" +
                "they could travel with you. So this can be more than your sync plugin counts - it only counts what it has seen you play."))
        { _everything = every; if (_scanned) Regroup(); }
        if (Theme.SoftButton(Ico.Refresh, _busy ? "Looking...##sz" : "Look again##sz")) Scan();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Look at what you're wearing now (after changing clothes or mods).");
        if (_lastFix.Count > 0)
        {
            ImGui.SameLine();
            if (Theme.SoftButton(Ico.Undo, "Undo the last fix##sz")) UndoLast();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Puts the textures from the last fix back as they were (from their backups).");
        }
        ImGui.SameLine();
        if (_confirmBack == "yes")
        {
            if (Theme.SoftButton(Ico.Check, "Yes, put them all back##szback")) { _confirmBack = ""; PutAllBack(); }
            ImGui.SameLine();
            if (Theme.SoftButton(Ico.Close, "Not now##szback")) _confirmBack = "";
        }
        else if (Theme.SoftButton(Ico.Undo, "Put everything back##sz")) _confirmBack = "yes";
        if (ImGui.IsItemHovered() && _confirmBack != "yes")
            ImGui.SetTooltip("Every texture this tab has ever made smaller goes back to how it first was, from its backups.\nOne that changed since (a mod update) is left alone and named.");
        if (_err.Length > 0) Theme.Wrapped(_err, Theme.Rose);
        if (_note.Length > 0) Theme.Wrapped(_note, Theme.Mint);
        DrawTurnedOff();
        if (!_scanned) return;
        if (_mods.Count == 0) { ImGui.Spacing(); Theme.Wrapped("Nothing from a mod on your character right now.", Theme.Cream); return; }

        ImGui.Spacing();
        var t = _totals;
        Theme.Wrapped($"{t.Files} files from {t.Mods} mod{(t.Mods == 1 ? "" : "s")}:  {MiB(t.Bytes)} on disk  ·  {MiB(t.Vram)} graphics memory  ·  about {t.Triangles:N0} triangles", Theme.Cream);
        if (_everything)
        {
            long could = _mods.Sum(m => m.NotOnYouBytes);
            if (could > 0) ImGui.TextDisabled($"{MiB(could)} of it could travel with you: emotes, effects and sounds your mods swap in that aren't playing now.");
        }
        if (t.Unread > 0) ImGui.TextDisabled($"{t.Unread} file{(t.Unread == 1 ? "" : "s")} couldn't be opened (in use, or moved since).");
        if (_modsUnread > 0) ImGui.TextDisabled($"{_modsUnread} switched-on mod{(_modsUnread == 1 ? "'s" : "s'")} options couldn't be read, so their files aren't counted.");
        DrawKinds(t);
        int dye = _mods.Sum(m => m.Files.Count(f => f.Role == TexRole.Dye));
        if (dye > 0) ImGui.TextDisabled($"{dye} dye map{(dye == 1 ? " is" : "s are")} never touched (shrinking one makes dye colours bleed).");
        if (t.Saves > 0) DrawFixAll(t.Saves);
        _preview.Draw();
        ImGui.Spacing();

        if (!ImGui.BeginTable("##sizemods", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY, new Vector2(0, 0))) return;
        ImGui.TableSetupColumn("Mod", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("On disk", ImGuiTableColumnFlags.WidthFixed, 78 * S);
        ImGui.TableSetupColumn("Graphics", ImGuiTableColumnFlags.WidthFixed, 78 * S);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 230 * S);
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableHeadersRow();
        foreach (var m in _mods) DrawMod(m);
        ImGui.EndTable();
    }

    /// <summary>Size on disk by kind (textures, emotes and animations, effects, sounds...), four to a row.</summary>
    void DrawKinds(SizeTotals t)
    {
        if (t.Kinds.Count == 0) return;
        var biggest = t.Kinds.Where(k => k.kind != ModFiles.Textures && k.bytes > 0).OrderByDescending(k => k.bytes).Select(k => k.kind).FirstOrDefault();
        ImGui.Spacing();
        if (!ImGui.BeginTable("##sizekinds", 4, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.BordersInnerV)) return;
        foreach (var (kind, count, bytes) in t.Kinds)
        {
            ImGui.TableNextColumn();
            ImGui.TextDisabled($"{kind} · {count}");
            ImGui.TextColored(kind == biggest ? Theme.Peach : Theme.Cream, count > 0 ? MiB(bytes) : "-");
            if (ImGui.IsItemHovered() && kind == ModFiles.Textures && t.Vram > 0) ImGui.SetTooltip($"On disk. In graphics memory: {MiB(t.Vram)}.");
        }
        ImGui.EndTable();
    }

    void DrawFixAll(long saves)
    {
        var all = _mods.SelectMany(m => m.Files).Where(f => f.Suggest > 0).Select(f => (f, f.Suggest)).ToList();
        Theme.Wrapped($"The suggested fixes would save about {MiB(saves)} of graphics memory ({all.Count} texture{(all.Count == 1 ? "" : "s")}).", Theme.Mint);
        if (_confirm == "all")
        {
            Theme.Wrapped("Make every suggested texture smaller? Each file is backed up first; \"Undo the last fix\" puts them all back. " +
                          "Trying one mod first (its Shrink button) and looking at it up close in gpose is the careful way.", Theme.Peach);
            if (Theme.SoftButton(Ico.Check, "Yes, make them smaller##szall")) { _confirm = ""; Shrink(all, "Every suggested fix"); }
            ImGui.SameLine();
            if (Theme.SoftButton(Ico.Close, "Not now##szall")) _confirm = "";
        }
        else
        {
            if (Theme.SoftButton(Ico.Wand, "Do every suggested fix##sz")) _confirm = "all";
            ImGui.SameLine();
            if (Theme.SoftButton(Ico.Eye, "See them first##szall")) _preview.Show(all.OrderByDescending(x => x.f.SuggestSaves).ToList());
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Each suggested texture as it is and as it would be, side by side. Nothing changes.");
        }
    }

    void DrawTurnedOff()
    {
        foreach (var (coll, dir, name) in _off.ToList())
        {
            ImGui.TextColored(Theme.Peach, $"Turned off here: {name}");
            ImGui.SameLine();
            if (ImGui.SmallButton($"Turn back on##on{dir}")) SetMod(dir, name, true);
        }
    }

    /// <summary>0.2.12: small buttons side by side in a table cell, onto the next line when the next one wouldn't fit.</summary>
    sealed class ButtonRow
    {
        readonly float _right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        bool _first = true;

        public bool Button(string label)
        {
            int cut = label.IndexOf("##", StringComparison.Ordinal);
            float w = ImGui.CalcTextSize(cut < 0 ? label : label[..cut]).X + ImGui.GetStyle().FramePadding.X * 2, gap = ImGui.GetStyle().ItemSpacing.X;
            if (!_first && ImGui.GetItemRectMax().X + gap + w <= _right) ImGui.SameLine(0, gap);
            _first = false;
            return ImGui.SmallButton(label);
        }
    }

    void DrawMod(SizeMod m)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        bool open = ImGui.TreeNodeEx($"{m.ModName}##sm{m.ModDir}", ImGuiTreeNodeFlags.SpanAvailWidth);
        if (ImGui.IsItemHovered())
        {
            int notOn = m.Files.Count(f => !f.OnYou);
            ImGui.SetTooltip($"{m.Files.Count} file{(m.Files.Count == 1 ? "" : "s")} from this mod" +
                             (notOn > 0 ? $" ({notOn} not on you now: they load when you emote, cast or the like)" : "") + ". Open it for each file.");
        }
        var kinds = m.ByKind.Where(k => k.count > 0).OrderByDescending(k => k.bytes).Select(k => $"{k.kind} {MiB(k.bytes)}");
        ImGui.PushTextWrapPos();
        ImGui.TextDisabled(string.Join("  ·  ", kinds));
        ImGui.PopTextWrapPos();
        foreach (var r in m.Reasons)
        {
            ImGui.PushTextWrapPos();
            ImGui.TextColored(Theme.Peach, "· " + r);
            ImGui.PopTextWrapPos();
        }
        if (m.Triangles > 0 && m.Triangles < SizeReport.DenseModel) ImGui.TextDisabled($"about {m.Triangles:N0} triangles");
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(MiB(m.Bytes));
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(m.Vram > 0 ? MiB(m.Vram) : "-");
        ImGui.TableNextColumn();
        // 0.2.12: the buttons wrap onto a second line when the column is too narrow for them all (See, Shrink, Turn off,
        // Open didn't fit in one: Turn off was cut off at the edge)
        var row = new ButtonRow();
        bool Button(string label) => row.Button(label);
        var sug = m.Files.Where(f => f.Suggest > 0).Select(f => (f, f.Suggest)).ToList();
        if (_confirm == m.ModDir)
        {
            if (Button($"Yes, shrink##y{m.ModDir}")) { _confirm = ""; Shrink(sug, m.ModName); }
            if (Button($"Cancel##n{m.ModDir}")) _confirm = "";
        }
        else if (sug.Count > 0)
        {
            if (Button($"See##pv{m.ModDir}")) _preview.Show(sug.OrderByDescending(x => x.f.SuggestSaves).ToList());
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("This mod's suggested textures as they are and as they would be, side by side. Nothing changes.");
            if (Button($"Shrink ({(sug.Any(x => x.f.SuggestViaPenumbra) ? "about " : "")}{MiB(m.Saves)})##s{m.ModDir}")) _confirm = m.ModDir;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(string.Join("\n", sug.Select(x => $"{Path.GetFileName(x.f.RelPath)}: {x.f.SuggestWhy}")) +
                                                        "\n\nChanges the files in the mod (a backup of each first), so every outfit using them gets the smaller ones.\n" +
                                                        "If you update or reinstall the mod, they're big again: look again here.");
        }
        if (_confirm != m.ModDir)
        {
            if (Button($"Turn off##off{m.ModDir}")) SetMod(m.ModDir, m.ModName, false);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Turns this whole mod off in the collection your character uses (as its tick box in Penumbra does).\nIt shows up above with a button to turn it back on.");
            if (Button($"Open##open{m.ModDir}"))
            {
                if (!_p.Penumbra.OpenMod(m.ModDir, out var error)) _err = $"Couldn't open {m.ModName} in Penumbra: {error}";
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Opens this mod in Penumbra, to untick the options you don't use (emotes, effects and sounds\ncan't be made smaller here, but options you don't need can go).");
        }
        if (open)
        {
            foreach (var f in m.Files.Take(60)) DrawFile(f);
            if (m.Files.Count > 60) { ImGui.TableNextRow(); ImGui.TableNextColumn(); ImGui.TextDisabled($"... and {m.Files.Count - 60} smaller files"); }
            ImGui.TreePop();
        }
    }

    void DrawFile(SizeFile f)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.Indent(18 * S);
        string what = f.Tex is { } t ? $"{t.Width}x{t.Height} {t.FormatName}{(t.Compressed ? "" : " (uncompressed)")}"
                    : f.Triangles > 0 ? $"about {f.Triangles:N0} triangles" : f.Kind;
        ImGui.TextUnformatted(Path.GetFileName(f.RelPath));
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(f.RelPath + "\n\nFor: " + string.Join("\n     ", f.GamePaths.Take(6)));
        ImGui.SameLine();
        ImGui.TextDisabled(f.OnYou ? what : what + "  (not on you now)");
        ImGui.Unindent(18 * S);
        ImGui.TableNextColumn();
        ImGui.TextDisabled(MiB(f.Bytes));
        ImGui.TableNextColumn();
        ImGui.TextDisabled(f.Vram > 0 ? MiB(f.Vram) : "-");
        ImGui.TableNextColumn();
        if (f.Tex is not { } tex) return;
        if (f.LeftAlone.Length > 0)
        {
            ImGui.TextDisabled(f.Role == TexRole.Dye ? "dye map: never" : "left alone");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(f.LeftAlone);
            return;
        }
        var targets = new List<int>();
        if (!tex.Compressed) targets.Add(tex.Largest);                         // compress at its own size
        foreach (int target in new[] { 2048, 1024, 512 }) if (target < tex.Largest) targets.Add(target);
        bool any = false;
        string firstWhy = "";
        var row = new ButtonRow();
        foreach (int target in targets)
        {
            var plan = TexShrink.PlanFor(tex, target);
            if (!plan.Ok) { if (firstWhy.Length == 0) firstWhy = plan.Why; continue; }
            if (!any)
            {
                int look = f.Suggest > 0 ? f.Suggest : target;
                if (row.Button($"See##pv{f.FullPath}")) _preview.Show(new() { (f, look) });
                if (ImGui.IsItemHovered()) ImGui.SetTooltip($"This texture as it is and at {(look == tex.Largest ? "BC7" : look.ToString())}, side by side. Nothing changes.");
            }
            any = true;
            bool star = f.Suggest == target;
            string label = target == tex.Largest ? "BC7" : target.ToString();
            if (row.Button($"{(star ? "* " : "")}{label}##t{target}{f.FullPath}")) Shrink(new() { (f, target) }, Path.GetFileName(f.RelPath));
            if (ImGui.IsItemHovered())
            {
                string doing = target == tex.Largest ? "Compress it to BC7 at the same size" : $"Make it {target}";
                string saves = (plan.ViaPenumbra ? "about " : "") + MiB(tex.Vram - plan.After);
                string how = plan.ViaPenumbra
                    ? "It has no smaller copies inside, so Penumbra's texture converter redraws it (the same kind of compression" +
                      (tex.Compressed ? "" : ", BC7 here") + ") with them added,\nand Tailor keeps the size you picked. Tailor checks Penumbra's file before using it."
                    : "The smaller picture is the one already inside the file, so nothing is redrawn.";
                ImGui.SetTooltip($"{doing} (saves {saves}).\n{how}\nA backup is made first." + (star ? "\n\n* suggested: " + f.SuggestWhy : ""));
            }
        }
        if (!any && firstWhy.Length > 0) { ImGui.TextDisabled("can't shrink"); if (ImGui.IsItemHovered()) ImGui.SetTooltip(firstWhy); }
    }
}
