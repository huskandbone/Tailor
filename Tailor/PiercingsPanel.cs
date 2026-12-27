// Tailor 0.4.0 - the piercings on the Edits tab: the body's own, one row per group with its look (0.4.4: as the body itself switches them), by place on
// the body, and your own out of any mod.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Tailor.Core;

namespace Tailor;

public sealed partial class MainWindow
{
    readonly Dictionary<string, string> _pierceWant = new();      // the look picked for a piece that isn't on yet
    bool _pickForJewel;
    readonly PickPreview _jewelPic = new(); bool _showJewelPic;
    (object? from, List<AccessoryMerge.Piece> all, List<int> of) _jewelBits = (null, new(), new());

    void DrawPiercings(Session s)
    {
        if (!s.TakesJewels) return;
        ImGui.Spacing();
        if (s.TakesPiercings) DrawBodyPiercings(s);
        if (s.TakesPiercings && s.Item is { } it && (s.OlderOnes > 0 || s.OldOnes.Only == it.ModDir)) OldPiercingsPanel.Draw(s.OldOnes, it.ModDir, it.ModName);
        DrawOwnPiercings(s);
    }

    void MoveJewel(int part, string id)
    {
        ImGui.SameLine();
        if (ImGui.SmallButton("Move it##jm" + id)) { PickPart(part); _p.View.Using = BodyView.Tool.Gizmo; _p.ViewWindow.Show(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Picks it, to move, turn or size it with the gizmo in the body view.");
    }

    void DrawBodyPiercings(Session s)
    {
        Theme.Section(Ico.Earring, "Neolithe piercings");
        if (s.SizesBusy) { ImGui.TextDisabled("Finding the body this piece fits..."); return; }
        if (s.FitsShape is not { } fits) { Theme.Wrapped(s.SizesNote.Length > 0 ? s.SizesNote : "No body mod to take them from.", Theme.Muted); return; }
        s.WantPiercings();
        if (s.Piercing is not { } list) { ImGui.TextDisabled("Looking for the piercings..."); return; }
        if (list.Count == 0)
        {
            Theme.Wrapped(s.PiercingNote.Length > 0 ? s.PiercingNote : "Neolithe isn't in your mods. They're taken from its body shapes, so install it in Penumbra and open this piece again.", Theme.Peach);
            return;
        }
        Theme.Wrapped($"Tick the ones you want. They sit where they belong on {fits.Label}, the body this piece fits, and go along when you refit it. Each row gets one tick in Penumbra, under Show parts.", Theme.Muted);
        ImGui.BeginDisabled(s.MergeBusy || s.PiercingBusy);
        foreach (var a in s.OldPiercings.ToList())
        {
            ImGui.TextUnformatted(a.Name); ImGui.SameLine(); ImGui.TextDisabled("(from an older project)"); ImGui.SameLine();
            if (ImGui.SmallButton($"Give it a look and a tick##prs{a.Piercing}")) s.RenewOld(a, true);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("From an older project: it gets a look you can pick and its own tick in Penumbra.\nA move you made with the gizmo starts again from where they belong.");
            ImGui.SameLine(); if (ImGui.SmallButton($"Take off##prt{a.Piercing}")) s.RenewOld(a, false);
        }
        bool second = false;
        foreach (var g in list.GroupBy(x => (x.Own, x.Kind.Place)).OrderBy(g => !g.Key.Own).ThenBy(g => Array.IndexOf(Piercings.Places, g.Key.Place)))
        {
            // the other half's ones (hips on a long top) under their own line
            if (!g.Key.Own && !second) { second = true; ImGui.TextDisabled("On the skin this piece also shows:"); }
            var spots = g.ToList(); int on = spots.Count(x => s.OnSpot(x) != null);
            if (!ImGui.TreeNodeEx($"{g.Key.Place}  ({(on > 0 ? $"{on} of {spots.Count} on" : spots.Count.ToString())})###prp{g.Key}", on > 0 ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None)) continue;
            if (spots.Count > 1) DrawPierceAll(s, spots, $"{g.Key}");
            foreach (var x in spots) DrawPierceRow(s, list, x);
            ImGui.TreePop();
        }
        ImGui.EndDisabled();
        if (s.PiercingSays.Length > 0) Theme.Wrapped(s.PiercingSays, Theme.Cream);
        if (s.PiercingCount > 0)
            Theme.Wrapped(s.PiercingLookOn ? "They wear the colour picked in your body mod's own options. Keep that mod on."
                                           : "Not all of their look comes from a body mod that's on, so it" + (s.PiercingColour.Length > 0 ? $" ({s.PiercingColour}, as picked in it)" : "") + " is saved with this piece.", Theme.Muted);
        if (s.PiercingNote.Length > 0) Theme.Wrapped(s.PiercingNote, Theme.Peach);
    }

    /// <summary>The whole place at once, as a shortcut beside the ticks.</summary>
    void DrawPierceAll(Session s, List<Piercings.Spot> spots, string id)
    {
        ImGui.SetNextItemWidth(150 * S);
        if (!ImGui.BeginCombo($"##pra{id}", "All of these...")) return;
        var free = spots.Where(x => s.OnSpot(x) is not { own: true }).ToList();
        void All(Func<Piercings.Spot, string?> look) => s.SetPiercings(free.Select(x => (x.Key, look(x))).ToArray());
        if (ImGui.Selectable("Take all off")) All(_ => null);
        var names = free.Where(x => !x.Hangs).SelectMany(x => x.Looks.Select(l => l.Look.Name)).Where(n => n.Length > 0).Distinct().ToList();
        if (names.Count == 0 && ImGui.Selectable("Put all on")) All(x => s.OnSpot(x)?.look ?? x.Default);
        foreach (var n in names)
            if (ImGui.Selectable("All " + n)) s.SetPiercings(free.Where(x => !x.Hangs).Select(x => (x.Key, x.Looks.FirstOrDefault(l => l.Look.Name == n)?.Look.Key)).Where(x => x.Item2 != null).ToArray());
        ImGui.EndCombo();
    }

    /// <summary>A group with single pieces on, as saves before 0.4.4 left them: what's on, and a button to make it one. Nothing changes by itself.</summary>
    static void DrawPierceSingles(Session s, Piercings.Spot x, Piercings.Offer o)
    {
        if (x.Sides.Count < 2 || s.SinglesOn(x) is not { Count: > 0 } few) return; ImGui.Indent(26 * S);
        Theme.Wrapped(Piercings.SaysSingle(x, few.Select(f => (f.Side, f.Look)).ToList()), Theme.Peach);
        if (ImGui.SmallButton($"Make it one##pro{x.Key}")) s.SetPiercings((x.Key, o.Look.Key));
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Puts all of {x.Name} on" + (o.Look.Name.Length > 0 ? $" in {o.Look.Name}" : "") + ", with one tick in Penumbra.\nUntil then it stays as it is. Picking a look does the same; unticking takes them all off.");
        ImGui.Unindent(26 * S);
    }

    void DrawPierceRow(Session s, List<Piercings.Spot> list, Piercings.Spot x)
    {
        var now = s.OnSpot(x); bool on = now != null, own = now is { own: true };
        // a dangle hangs from the belly button's look: it has no look of its own to pick
        var navel = x.Hangs ? list.FirstOrDefault(n => n.Key == Piercings.NavelKey) : null; string? from = navel != null && s.OnSpot(navel) is { } nv ? nv.look : null;
        bool follows = navel != null && x.Looks.Any(l => l.Look.Style.Length > 0 && navel.Looks.Any(n => n.Look.Style == l.Look.Style)), none = follows && from != null && x.Looks.All(l => l.Look.Key != from);
        string look = now?.look ?? (follows && from != null ? from : _pierceWant.GetValueOrDefault(x.Key, x.Default)); var o = x.At(look);
        ImGui.BeginDisabled(own || none && !on);
        if (Theme.Check($"{x.Name}##prc{x.Key}", ref on)) s.SetPiercings((x.Key, on ? o.Look.Key : null));
        ImGui.EndDisabled();
        if (!own && !follows && x.Looks.Count > 1)
        {
            ImGui.SameLine(); ImGui.SetNextItemWidth(Math.Min(190 * S, Math.Max(90 * S, ImGui.GetContentRegionAvail().X * 0.5f)));
            if (ImGui.BeginCombo($"##prl{x.Key}", o.Look.Name))
            {
                foreach (var l in x.Looks)
                    if (ImGui.Selectable(l.Look.Name, l.Look.Key == o.Look.Key)) { _pierceWant[x.Key] = l.Look.Key; if (on) s.SetPiercings((x.Key, l.Look.Key)); }
                ImGui.EndCombo();
            }
        }
        if (now is { own: false, part: >= 0 } p) MoveJewel(p.part, x.Key);
        string say = own ? "(already on this piece)" : none ? $"(none goes with {navel!.At(from!).Look.Name})" : o.Hidden ? "(under the cloth, won't show)" : o.Partly ? "(partly under the cloth)" : follows && on ? $"(goes with {o.Look.Name})" : "";
        if (say.Length > 0) { Theme.Flow(ImGui.CalcTextSize(say).X); ImGui.TextDisabled(say); }
        DrawPierceSingles(s, x, o);
    }

    // ------------------------------------------------------------------ your own
    void DrawOwnPiercings(Session s)
    {
        ImGui.Spacing();
        Theme.Section(Ico.Star, "Your own piercings");
        Theme.Wrapped("Any piercing or small jewel out of any of your mods: a belly ring made for the ring slot, an earring, one piece of an outfit. It sits in the skin, moves with it, and gets its own tick in Penumbra.", Theme.Muted);
        bool busy = s.MergeBusy || s.JewelBusy;
        ImGui.BeginDisabled(busy);
        foreach (var a in s.OwnPiercings.ToList())
        {
            string name = a.Name; ImGui.SetNextItemWidth(170 * S);
            if (ImGui.InputText($"##jn{a.Jewel}", ref name, 40) && name.Trim().Length > 0) s.NameJewel(a, name.Trim());
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Its name, here and in Penumbra.\n{a.PieceName}, from {a.ModName}");
            if (a.Part >= 0) MoveJewel(a.Part, "o" + a.Jewel);
            Theme.Flow(ImGui.CalcTextSize("Other side too").X); if (ImGui.SmallButton($"Other side too##jo{a.Jewel}")) s.OtherSideToo(a);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Puts the same piece on the other side, mirrored, with a switch of its own.");
            Theme.Flow(ImGui.CalcTextSize("Keep it").X); if (ImGui.SmallButton($"Keep it##jk{a.Jewel}")) s.KeepJewel(a, a.Name);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Puts it in My piercings, under this name and as it sits now, to use on other outfits.");
            Theme.Flow(ImGui.CalcTextSize("Take off").X); if (ImGui.SmallButton($"Take off##jt{a.Jewel}")) s.TakeJewelOff(a);
        }
        // put on by an earlier save, and none of the body's (or the body isn't there to tell)
        if (!s.TakesPiercings || s.Piercing != null || s.FitsShape == null)
            foreach (var j in s.SavedJewels.Where(j => j.Spot == null))
            {
                bool on = !s.JewelsOff.Contains(j.Mark);
                if (Theme.Check($"{s.NameOf(j)}##js{j.Mark}", ref on)) s.ShowSaved(j, on);
                if (!on) continue; MoveJewel(j.Lead, j.Mark);
                Theme.Flow(ImGui.CalcTextSize("Other side too").X); if (ImGui.SmallButton($"Other side too##jo{j.Mark}")) s.OtherSideToo(j); if (ImGui.IsItemHovered()) ImGui.SetTooltip("Puts the same piece on the other side, mirrored, with a switch of its own.");
                Theme.Flow(ImGui.CalcTextSize("Keep it").X); if (ImGui.SmallButton($"Keep it##jk{j.Mark}")) s.KeepJewel(j); if (ImGui.IsItemHovered()) ImGui.SetTooltip("Puts it in My piercings, under this name and as it sits now, to use on other outfits.\nIt's taken from this outfit, so this mod has to stay.");
            }
        if (Theme.SoftButton(Ico.Folder, "Pick a piece from a mod...")) { _pickForJewel = _pickForMerge = true; _pickOpenRequest = true; _pickNote = ""; _pickModFilter = ""; LoadModList(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Pick a mod (on or off) and one of its models, then tick the pieces.");
        if (s.JewelFrom is { } c) DrawJewelChoice(s, c);
        var mine = s.MyPiercings;
        if (mine.All.Count > 0 && ImGui.TreeNodeEx($"My piercings ({mine.All.Count})###myprc", ImGuiTreeNodeFlags.DefaultOpen))
        {
            foreach (var k in mine.All.ToList())
            {
                ImGui.TextUnformatted(k.Name); if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{k.Piece}, from {k.ModName}");
                Theme.Flow(ImGui.CalcTextSize("Put it on").X); if (ImGui.SmallButton($"Put it on##mj{k.Id}")) s.AddKept(k);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Sits at the same spot on this outfit's skin.");
                Theme.Flow(ImGui.CalcTextSize("Off the list").X); if (ImGui.SmallButton($"Off the list##mf{k.Id}")) s.ForgetJewel(k);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Only takes it off this list. Outfits that have it keep it.");
            }
            ImGui.TreePop();
        }
        ImGui.EndDisabled();
        if (mine.Unreadable) Theme.Wrapped("My piercings couldn't be read. The file is kept beside a new one when you keep the next piece.", Theme.Peach);
        if (s.JewelBusy) ImGui.TextDisabled("Placing it...");
        else if (s.JewelNote.Length > 0) Theme.Wrapped(s.JewelNote, s.JewelNote.Contains("is in My piercings now") ? Theme.Mint : Theme.Peach);
    }

    void DrawJewelChoice(Session s, Session.JewelChoice c)
    {
        ImGui.TextDisabled($"{c.ModName} - {System.IO.Path.GetFileName(c.RelPath)}");
        if (c.Note.Length > 0) Theme.Wrapped(c.Note, Theme.Peach);
        if (c.Model == null || c.Pieces.Count == 0) return;
        int hov = -1; float h = Math.Min(c.Pieces.Count, 8) * ImGui.GetFrameHeightWithSpacing() + 8 * S;
        if (ImGui.BeginChild("##jwl", new Vector2(0, h), true))
            for (int i = 0; i < c.Pieces.Count; i++)
            {
                bool on = c.Picked.Contains(i);
                if (ImGui.Checkbox($"{c.Pieces[i].Label}##jw{i}", ref on)) { if (on) c.Picked.Add(i); else c.Picked.Remove(i); }
                if (ImGui.IsItemHovered()) hov = i;
            }
        ImGui.EndChild();
        if (_showJewelPic)
        {
            if (!ReferenceEquals(_jewelBits.from, c))
            {
                var all = new List<AccessoryMerge.Piece>(); var of = new List<int>();
                for (int i = 0; i < c.Pieces.Count; i++) foreach (var b in c.Pieces[i].Bits) { all.Add(new AccessoryMerge.Piece(b.Mesh, "", b.Tris.Length, Array.Empty<string>()) { Tris = b.Tris }); of.Add(i); }
                _jewelBits = (c, all, of);
            }
            _jewelPic.Draw(_p, c.Model, _jewelBits.all, Enumerable.Range(0, _jewelBits.of.Count).Where(k => c.Picked.Contains(_jewelBits.of[k])).ToHashSet(), hov < 0 ? -1 : _jewelBits.of.IndexOf(hov), _p.Body);
        }
        if (ImGui.SmallButton((_showJewelPic ? "Hide the picture" : "Show a picture") + "##jwp")) _showJewelPic = !_showJewelPic;
        var known = Piercings.Singles(s.Piercing ?? new()).ToList(); if (s.JewelTo is not ("" or "click") && known.All(k => k.Key != s.JewelTo)) s.JewelTo = "";
        string Says(string to) => to switch { "" => "Where it sits in its own mod", "click" => "On the spot I click", _ => "Where this goes: " + known.First(k => k.Key == to).Name };
        ImGui.SetNextItemWidth(Math.Min(300 * S, ImGui.GetContentRegionAvail().X * 0.75f));
        if (ImGui.BeginCombo("Put it##jwto", Says(s.JewelTo)))
        {
            foreach (var to in new[] { "", "click" }.Concat(known.Where(k => !k.Hangs).Select(k => k.Key)))
                if (ImGui.Selectable(Says(to), s.JewelTo == to)) { s.JewelTo = to; s.JewelClick = to == "click"; if (s.JewelClick) _p.ViewWindow.Show(); }
            ImGui.EndCombo();
        }
        if (s.JewelTo == "click")
        {
            if (s.JewelClick) Theme.Wrapped("Click the spot in the body view.", Theme.Cream);
            else { ImGui.TextDisabled("Spot picked."); ImGui.SameLine(); if (ImGui.SmallButton("Pick another##jwc")) { s.JewelClick = true; _p.ViewWindow.Show(); } }
        }
        Theme.Check("On the other side too (mirrored)##jwb", ref s.JewelBothSides);
        ImGui.BeginDisabled(c.Picked.Count == 0 || s.JewelTo == "click" && s.JewelSpot == null);
        if (Theme.SoftButton(Ico.Plus, c.Picked.Count > 1 ? $"Put {c.Picked.Count} pieces on" : "Put it on")) s.AddJewels();
        ImGui.EndDisabled();
    }
}
