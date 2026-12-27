// Tailor 0.4.1 - old piercings for the ones the body has now: its buttons and the list to look over. It only knows what it's told (IOldPiercings),
// so the offline preview draws the very same panel.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Tailor.Core;

namespace Tailor;

public interface IOldPiercings
{
    /// <summary>Whether an installed Neolithe has looks to change them for (null: not known yet).</summary>
    bool? HasNew { get; }
    PiercingSwap? Found { get; }
    /// <summary>The one mod that was looked at, by folder ("": all of them).</summary>
    string Only { get; }
    bool Looking { get; } bool Running { get; } bool Thinking { get; } bool Finished { get; }
    int Done { get; } int Of { get; } string Doing { get; } string Says { get; } bool SaysGood { get; }
    /// <summary>An item as it's called in the game ("top e0123" when it isn't known).</summary>
    string ItemName(string item);
    void Look(string only); void Stop(); void Go(); void ShowBackups();
    /// <summary>Another look for one new piece.</summary>
    void Pick(SwapOutfit o, IReadOnlyList<(string key, string look)> looks);
    /// <summary>Puts single new ones on, or not (as in Pick).</summary>
    void Put(SwapOutfit o, IReadOnlyList<string> keys, bool on);
}

public static class OldPiercingsPanel
{
    static string _search = ""; static int _view;

    /// <summary>For one mod (its folder and name), or for all of them ("").</summary>
    public static void Draw(IOldPiercings t, string mod, string modName)
    {
        if (t.HasNew != true) return;
        ImGui.Spacing(); Theme.Section(Ico.Earring, mod.Length > 0 ? "Its old piercings" : "Old piercings on your outfits"); bool mine = t.Only == mod; string id = mod.Length > 0 ? "one" : "all";
        if (t.Looking || t.Running)
        {
            string what = t.Looking ? t.Of > 0 ? $"Looking, {t.Done:N0} of {t.Of:N0} mods" : "Reading the body" : t.Doing;
            ImGui.ProgressBar(t.Of <= 0 ? 0 : Math.Clamp(t.Done / (float)t.Of, 0, 1), new Vector2(-1, 0), t.Looking ? what : $"{Math.Min(t.Done + 1, t.Of)} of {t.Of}"); if (!t.Looking && what.Length > 0) Theme.Wrapped(what, Theme.Muted);
            if (Theme.SoftButton(Ico.Close, "Stop##oldstop" + id)) t.Stop();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(t.Running ? "Every outfit stays whole: the ones done already are new, the others as they were.\nThe list says which." : "Stops looking. Nothing is changed by looking.");
            ImGui.SameLine(); Theme.Wrapped("You can go on with other things.", Theme.Muted); return;
        }
        if (!mine || t.Found is not { } f)
        {
            Theme.Wrapped(mod.Length > 0 ? $"{modName} has piercings from an older Neolithe. They can become the ones your Neolithe has now, in every size of it." : "Finds the outfits that still have the piercings of an older Neolithe, and changes them for the ones your Neolithe has now.", Theme.Muted);
            if (Theme.SoftButton(Ico.Search, (mod.Length > 0 ? "See what they'd become##old" : "Look through my outfits##old") + id)) t.Look(mod);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Shows a list first. Nothing is changed by looking."); if (mine && t.Says.Length > 0) Theme.Wrapped(t.Says, t.SaysGood ? Theme.Mint : Theme.Peach); return;
        }
        if (t.Says.Length > 0) Theme.Wrapped(t.Says, t.SaysGood ? Theme.Mint : Theme.Peach);
        if (f.Outfits.Count == 0) { Theme.Wrapped(mod.Length > 0 ? "None that Tailor knows for certain." : $"None of your {f.Mods:N0} mods has any.", Theme.Muted); if (Theme.SoftButton(Ico.Refresh, "Look again##old" + id)) t.Look(mod); return; }
        if (mod.Length == 0) Filter(f, !t.Finished);
        List(t, f, mod.Length > 0); Foot(t, f, mod, id);
    }

    static bool Shown(SwapOutfit o) => (_view switch { 1 => o.Certain, 2 => o.CanUse && !o.Certain, 3 => !o.CanUse, _ => true }) && (_search.Length == 0 || o.ModName.Contains(_search, StringComparison.OrdinalIgnoreCase));

    static void Filter(PiercingSwap f, bool tick)
    {
        int all = f.Outfits.Count, sure = f.Outfits.Count(o => o.Certain), none = f.Outfits.Count(o => !o.CanUse);
        Theme.Segmented("oldview", new[] { $"All {all}", $"Certain {sure}", $"Some of it {all - sure - none}", $"Can't {none}" }, ref _view, new[] { "", "Every old piece on it can be changed. These start ticked.", "Some pieces stay as they are, or ask you first. Open one to see which, and why.", "Nothing on it can be changed, and why." });
        ImGui.SetNextItemWidth(MathF.Min(240 * Theme.S, ImGui.GetContentRegionAvail().X)); ImGui.InputTextWithHint("##oldsearch", "Search your outfits", ref _search, 80); if (!tick) return;
        var seen = f.Outfits.Where(o => o.CanUse && Shown(o)).ToList(); Theme.Flow(ImGui.CalcTextSize("Tick these").X + 12 * Theme.S); if (ImGui.SmallButton("Tick these")) foreach (var o in seen) o.Use = o.State != SwapState.Done; Theme.Flow(ImGui.CalcTextSize("None").X + 12 * Theme.S); if (ImGui.SmallButton("None##oldnone")) foreach (var o in seen) o.Use = false;
    }

    static void List(IOldPiercings t, PiercingSwap f, bool one)
    {
        var show = one ? f.Outfits : f.Outfits.Where(Shown).ToList(); bool box = show.Count > 7; if (box) ImGui.BeginChild("##oldrows", new Vector2(0, ImGui.GetFrameHeightWithSpacing() * 13), true);
        foreach (var o in show)
        {
            ImGui.PushID(o.ModDir); bool can = o.CanUse && o.State != SwapState.Done && !t.Finished;
            if (can) { bool use = o.Use; if (Theme.Check(o.ModName, ref use)) o.Use = use; }
            else Theme.IconText(o.State == SwapState.Done ? Ico.Check : o.State == SwapState.Failed ? Ico.Close : Ico.StarOff, o.ModName, null, o.State == SwapState.Done ? Theme.Mint : o.State == SwapState.Failed ? Theme.Rose : Theme.Muted);
            ImGui.Indent(26 * Theme.S);
            Theme.Wrapped(string.Join(", ", o.Items.Take(3).Select(t.ItemName)) + (o.Items.Count > 3 ? $" and {o.Items.Count - 3} more" : "") + (o.Files.Count > 1 ? $", {o.Files.Count} files" : ""), Theme.Muted); if (o.Said.Length > 0) Theme.Wrapped(o.Said, o.State == SwapState.Failed ? Theme.Rose : Theme.Muted);
            if (!o.Certain && o.State == SwapState.Ready) Theme.Wrapped(Short(o), Theme.Peach);
            if (ImGui.TreeNodeEx("What each becomes", one ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None)) { Pieces(t, f, o, o.CanPick && o.State != SwapState.Done && !t.Finished); ImGui.TreePop(); }
            ImGui.Unindent(26 * Theme.S); ImGui.PopID();
        }
        if (show.Count == 0) Theme.Wrapped("None here.", Theme.Muted); if (box) ImGui.EndChild();
    }

    /// <summary>In a line, what keeps an outfit from being certain.</summary>
    static string Short(SwapOutfit o)
    {
        if (o.Why.Length > 0) return o.Why; int stay = o.Files.SelectMany(f => f.Changes).Where(c => c.Why.Length > 0).Select(c => c.Key).Distinct().Count(), ask = o.Files.SelectMany(f => f.Changes).Where(c => c.Why.Length == 0 && c.Ask).Select(c => c.Key).Distinct().Count(), odd = o.Files.SelectMany(f => f.Pieces).Count(p => p.Is == OldPiercings.What.Unknown);
        var s = new List<string>(); if (!o.CanUse) s.Add(o.CanPick && !Any(o) ? "Every new one is unticked." : o.CanPick ? "Nothing on it can be changed as it's picked now." : "Nothing on it can be changed."); else if (stay > 0) s.Add($"{stay} {(stay == 1 ? "kind stays" : "kinds stay")} the old one, in some or all of its files."); if (ask > 0) s.Add("Its maker gave them another metal: look it over first."); if (odd > 0) s.Add($"{odd} {(odd == 1 ? "piece" : "pieces")} Tailor doesn't know for certain, left alone."); return string.Join(" ", s);
    }

    static bool Any(SwapOutfit o) => o.Files.Any(x => x.Changes.Any(c => !c.Stuck && c.News.Any(n => PiercingSwap.Wanted(o, x.Legs, n.Spot.Key))));

    static void Pieces(IOldPiercings t, PiercingSwap f, SwapOutfit o, bool can)
    {
        ImGui.BeginDisabled(!can); if (can) AllLooks(t, f, o);
        foreach (var half in o.Files.GroupBy(x => x.Legs))
        {
            var body = f.For(half.Key); if (body == null) continue; var files = half.ToList();
            foreach (var g in files.SelectMany(x => x.Changes.Select(c => (file: x, c))).GroupBy(x => x.c.Key))
            {
                var open = g.Where(x => !x.c.Stuck).ToList(); if (open.Count > 0) Kind(t, f, o, half.Key, body, open, files.Count);
                foreach (var w in g.Where(x => x.c.Stuck).GroupBy(x => x.c.Why)) Theme.Wrapped($"{g.First().c.Name} stays{In(w.Select(x => x.file).ToList(), files.Count)}: {w.Key}", Theme.Peach);
            }
            foreach (var g in files.SelectMany(x => x.Pieces).Where(p => p.Is == OldPiercings.What.Unknown).GroupBy(p => (p.Name, p.Why))) Theme.Wrapped($"{g.Key.Name}{(g.Count() > 1 ? $" ({g.Count()} times)" : "")}: left alone, {g.Key.Why}", Theme.Peach);
            var never = files.SelectMany(x => x.Pieces).Where(p => p.Is == OldPiercings.What.Never).Select(p => p.Name).Distinct().ToList(); if (never.Count > 0) Theme.Wrapped($"Never changed: {string.Join(", ", never)}.", Theme.Muted);
        }
        foreach (var n in o.Notes.ToList()) Theme.Wrapped(n, Theme.Muted); if (o.Rethink) ImGui.TextDisabled("Checking how that sits..."); ImGui.EndDisabled();
    }

    static string In(List<SwapFile> some, int all) => some.Count < all ? $" in {string.Join(", ", some.Take(2).Select(x => x.Name))}{(some.Count > 2 ? $" and {some.Count - 2} more" : "")}" : "";

    /// <summary>One kind of old ones, and the new groups for them: whether each goes on, in which look, and why it can't.</summary>
    static void Kind(IOldPiercings t, PiercingSwap f, SwapOutfit o, bool legs, NewPiercings body, List<(SwapFile file, OldPiercings.Change c)> of, int files)
    {
        var c = of[0].c; var news = of.SelectMany(x => x.c.News).DistinctBy(n => n.Spot.Key).ToList(); bool Wanted(OldPiercings.New n) => PiercingSwap.Wanted(o, legs, n.Spot.Key); var goes = of.Where(x => x.c.Goes).ToList();
        if (news.Count > 1) { ImGui.TextUnformatted($"{c.Name}: {Count(c)}"); ImGui.Indent(14 * Theme.S); }
        foreach (var n in news)
        {
            string key = PiercingSwap.LookKey(legs, n.Spot.Key); bool on = Wanted(n); if (Theme.Check($"{n.Spot.Name}##n{key}", ref on)) t.Put(o, new[] { key }, on);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(news.Count > 1 ? "Puts this on. The old ones go when any of these goes on;\nwith all of them unticked, the old ones stay." : "Puts the new ones on, all of them together.\nUnticked: the old ones stay.");
            if (news.Count == 1 && c.Olds.Count > 1) { string count = $"({Count(c)})"; Theme.Flow(ImGui.CalcTextSize(count).X); ImGui.TextDisabled(count); }
            if (!on) continue; ImGui.Indent(26 * Theme.S);
            var looks = body.Spots.FirstOrDefault(s => s.Key == n.Spot.Key)?.Looks ?? n.Spot.Looks;
            if (n.Spot.Hangs) Theme.Wrapped("The one that goes with the belly button's look, if there is one.", Theme.Muted);
            else if (looks.Count > 1)
            {
                string now = f.LookOf(o, legs, n.Spot, n.From); ImGui.SetNextItemWidth(MathF.Min(190 * Theme.S, ImGui.GetContentRegionAvail().X * .8f));
                if (ImGui.BeginCombo($"##l{key}", looks.FirstOrDefault(l => l.Look.Key == now)?.Look.Name ?? "")) { foreach (var l in looks) if (ImGui.Selectable(l.Look.Name, l.Look.Key == now)) t.Pick(o, new[] { (key, l.Look.Key) }); ImGui.EndCombo(); }
            }
            foreach (var w in of.SelectMany(x => x.c.News.Where(y => y.Spot.Key == n.Spot.Key && y.Why.Length > 0).Select(y => (x.file, y.Why))).GroupBy(x => x.Why)) Theme.Wrapped($"Can't go on{In(w.Select(x => x.file).ToList(), files)}: {w.Key}", Theme.Peach);
            ImGui.Unindent(26 * Theme.S);
        }
        if (news.Count > 1) ImGui.Unindent(14 * Theme.S); string olds = c.Olds.Count > 1 ? "old ones stay" : "old one stays";
        if (!news.Any(Wanted)) Theme.Wrapped($"The {olds} on.", Theme.Muted);
        else if (goes.Count < of.Count)
        {
            var stay = of.Where(x => !x.c.Goes).ToList(); bool other = stay.Any(x => x.c.News.Any(n => Wanted(n) && n.Why.Length > 0) && x.c.News.Any(n => Wanted(n) && n.Why.Length == 0 && !n.Spot.Hangs));
            string why = stay.All(x => x.c.News.All(n => n.Why.Length == 0)) ? ": " + stay[0].c.Why : other ? ". Untick the one that can't go on to change the others." : "."; Theme.Wrapped($"So the {olds}{In(stay.Select(x => x.file).ToList(), files)}{why}", Theme.Peach);
        }
    }

    static string Count(OldPiercings.Change c)
    {
        if (c.Key == "navel") return "with its dangle"; int a = c.Olds.Count, b = c.News.Sum(n => n.Sides.Count); return a == b && c.Key != "belly" ? $"{a} new ones" : c.Key == "belly" && c.News.Count == 2 ? $"{c.News[0].Sides.Count} above, {c.News[1].Sides.Count} below" : $"{a} old become {b} new";
    }

    /// <summary>One look for every row that has it, as a shortcut beside their own pickers.</summary>
    static void AllLooks(IOldPiercings t, PiercingSwap f, SwapOutfit o)
    {
        var spots = o.Files.SelectMany(x => x.Changes.Where(c => !c.Stuck).SelectMany(c => c.News).Select(n => (x.Legs, spot: n.Spot))).Where(x => !x.spot.Hangs && PiercingSwap.Wanted(o, x.Legs, x.spot.Key)).DistinctBy(x => (x.Legs, x.spot.Key)).ToList(); var names = spots.SelectMany(x => x.spot.Looks).Select(l => l.Look.Name).Where(n => n.Length > 0).Distinct().ToList(); if (spots.Count < 2 || names.Count < 2) return;
        ImGui.SetNextItemWidth(MathF.Min(170 * Theme.S, ImGui.GetContentRegionAvail().X * .6f)); if (!ImGui.BeginCombo("##oldlooks", "All of these...")) return;
        foreach (var n in names) if (ImGui.Selectable("All " + n)) t.Pick(o, spots.Select(x => (PiercingSwap.LookKey(x.Legs, x.spot.Key), x.spot.Looks.FirstOrDefault(l => l.Look.Name == n)?.Look.Key ?? "")).Where(x => x.Item2.Length > 0).ToList()); ImGui.EndCombo();
    }

    static void Foot(IOldPiercings t, PiercingSwap f, string mod, string id)
    {
        if (t.Finished)
        {
            if (Theme.SoftButton(Ico.Clock, "Their backups##old" + id)) t.ShowBackups(); if (ImGui.IsItemHovered()) ImGui.SetTooltip("Backups has them as one line, with a button to put all of them back."); Theme.Flow(Theme.ButtonWidth("Look again")); if (Theme.SoftButton(Ico.Refresh, "Look again##old" + id)) t.Look(mod); return;
        }
        int n = f.Outfits.Count(o => o.Use && o.CanUse && o.State != SwapState.Done);
        Theme.Wrapped("They start on the look the old ones have. Each row gets one tick in Penumbra, under Show parts. All of it is backed up first, as one, and Backups can put it all back.", Theme.Muted);
        if (Theme.BigButton(Ico.Needle, t.Thinking ? "One moment..." : mod.Length > 0 ? "Change them" : n == 1 ? "Change 1 outfit" : $"Change {n} outfits", n > 0 && !t.Thinking)) t.Go();
        Theme.Flow(Theme.ButtonWidth("Look again")); ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 3 * Theme.S); if (Theme.SoftButton(Ico.Refresh, "Look again##old" + id)) t.Look(mod);
        if (mod.Length > 0 && n == 0 && f.Outfits.Any(o => o.CanUse)) Theme.Wrapped("Tick it above first: not all of it is certain, so look it over.", Theme.Peach);
    }
}
