// Tailor 0.3.0 - the Mashup tab's hair extras: ear holes, how added hair sways, and its look. The plain choice first, the rest under More.
using System;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Tailor.Core;

namespace Tailor;

public sealed partial class MainWindow
{
    EarCoverSettings? _earDrag;        // a slider being dragged: the hair is made again when it's let go

    void DrawEarHoles(Session s)
    {
        ImGui.Spacing();
        Theme.Section(Ico.Hanger, "Ear holes");
        Theme.Wrapped("Many hairs leave a gap at the side for ears. On a character without ears there it shows as bare skin.", Theme.Muted);
        ImGui.BeginDisabled(s.MergeBusy || s.RigBusy);
        bool on = s.Ear.On;
        if (Theme.Check("Cover the ear holes##ear", ref on)) { var e = s.Ear.Clone(); e.On = on; s.SetEar(e); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Copies the hair just above or behind the gap down over it, on the same bones and in the same colour.\nNone of the hair that's there already moves. Untick to take it off again.");
        ImGui.EndDisabled();
        if (!s.Ear.On) return;
        if (s.EarSays.Length > 0) Theme.Wrapped(s.EarSays, s.EarSays.Contains("still open") || s.EarSays.Contains("isn't enough") ? Theme.Peach : Theme.Mint);
        string note = EarCover.RaceNote(s.Item?.Race is { Length: > 0 } r ? r : s.Rig?.Race ?? "");
        if (note.Length > 0) Theme.Wrapped(note, Theme.Muted);
        if (!ImGui.TreeNode("More##earmore")) return;
        ImGui.BeginDisabled(s.MergeBusy);
        var d = _earDrag ?? s.Ear.Clone(); bool now = false, l = d.Left, rt = d.Right;
        if (Theme.Check("Left##earl", ref l)) { d.Left = l; now = true; }
        ImGui.SameLine();
        if (Theme.Check("Right##earr", ref rt)) { d.Right = rt; now = true; }
        now |= Mm("Reach round the ear##ears", ref d.Size, EarCover.SizeMin, EarCover.SizeMax, d, "How far from the ear a gap still counts. Bigger if part of the gap stays open, smaller if it fills something that should be open.");
        now |= Mm("Stand out##earo", ref d.Lift, 0f, EarCover.LiftMax, d, "How far its middle stands out. 0 is level with the hair round it; more hides an ear under it.");
        now |= Mm("Higher or lower##earu", ref d.Up, -EarCover.UpMax, EarCover.UpMax, d, "Moves the spot it looks at, when the gap is above or below where ears usually are.");
        if (ImGui.SmallButton("Back to how it starts##earb")) { d = new EarCoverSettings { On = true }; now = true; }
        ImGui.EndDisabled();
        if (now) { _earDrag = null; s.SetEar(d); }
        foreach (var c in s.EarCovers) { if (ImGui.SmallButton($"Pick {c.Name.ToLowerInvariant()}##earp{c.Part}")) { _piece = c.Part; _p.View.Using = BodyView.Tool.Gizmo; _p.ViewWindow.Show(); } ImGui.SameLine(); }
        ImGui.NewLine();
        Theme.Wrapped("Each cover is a part of its own: you can move or size it like any part. Its see-through ends aren't measured, so look at it on your character.", Theme.Muted);
        ImGui.TreePop();
    }

    /// <summary>A slider in millimetres on a distance in metres; true when it's let go.</summary>
    bool Mm(string label, ref float metres, float min, float max, EarCoverSettings d, string tip)
    {
        float v = metres * 1000f; if (Theme.SliderFloat(label, ref v, min * 1000f, max * 1000f, "%.0f mm")) { metres = v / 1000f; _earDrag = d; }
        bool done = ImGui.IsItemDeactivatedAfterEdit(); if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip); return done;
    }

    float _swayDrag; Session.MashAdd? _swayOf;
    /// <summary>What an added section moves with: this hair's bones, the ones it came with, or ones made for it.</summary>
    void DrawSway(Session s, Session.MashAdd a, int k)
    {
        int way = Session.SwayWay(a), to = way;
        ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted("Sways:"); ImGui.SameLine();
        if (ImGui.RadioButton($"As it came##mxb{k}", way == 1)) to = 1;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("It brings the bones it came with, so it sways as it did in its own hair.\nHair that came stiff stays stiff.");
        ImGui.SameLine(); if (ImGui.RadioButton($"With this hair##mxb{k}", way == 0)) to = 0;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("It rides this hair's bones, so it moves with the hair under it.");
        ImGui.SameLine(); if (ImGui.RadioButton($"Made to sway##mxb{k}", way == 2)) to = 2;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("For a piece that hangs stiff: its strands are put on the game's own long or short hair bones,\nas its own set, so the hair under it keeps moving as it did. Look at it moving before you save.");
        if (to != way) s.SetSway(a, to, a.SwayMuch);
        if (way == 1) { ImGui.SameLine(); ImGui.TextDisabled(a.Brings.Length > 0 ? $"(its bones {a.Brings})" : "(on this hair's bones: its own couldn't be brought)"); }
        if (way != 2) return;
        if (a.SwaySays.Length > 0) Theme.Wrapped(a.SwaySays, a.SwaySays.StartsWith("It stays") ? Theme.Peach : Theme.Mint);
        if (!ImGui.TreeNode($"More##mxsw{k}")) return;
        float v = (ReferenceEquals(_swayOf, a) ? _swayDrag : a.SwayMuch) * 100f;
        if (Theme.SliderFloat($"How much it sways##mxsm{k}", ref v, AddedSway.MuchMin * 100f, AddedSway.MuchMax * 100f, "%.0f%%")) { _swayDrag = v / 100f; _swayOf = a; }
        if (ImGui.IsItemDeactivatedAfterEdit() && ReferenceEquals(_swayOf, a)) { _swayOf = null; s.SetSway(a, 2, _swayDrag); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("100% is what well-moving hair has. Less keeps more of it on the head.");
        ImGui.TreePop();
    }

    float _shadeDrag, _highDrag; Session.MashAdd? _matchOf;
    /// <summary>A section that keeps its own colour: its shading and highlights brought to this hair's.</summary>
    void DrawMatch(Session s, Session.MashAdd a, int k)
    {
        bool on = a.Match; if (Theme.Check($"Match this hair's shading and highlights##mxm{k}", ref on)) s.SetMatch(a, on, a.MatchShade, a.MatchHigh);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Makes a copy of its texture as light and as highlighted as this hair's; the drawing on it stays.\nThe mod it came from isn't changed.");
        if (!a.Match) return;
        if (a.MatchSays.Length > 0) Theme.Wrapped(a.MatchSays, a.MatchSays.StartsWith("Not") ? Theme.Peach : Theme.Mint);
        if (!ImGui.TreeNode($"More##mxmm{k}")) return;
        if (!ReferenceEquals(_matchOf, a)) { _shadeDrag = a.MatchShade; _highDrag = a.MatchHigh; }
        float sh = _shadeDrag * 100f, hi = _highDrag * 100f; bool go = false;
        if (Theme.SliderFloat($"Shading##mxms{k}", ref sh, 0f, 100f, "%.0f%%")) { _shadeDrag = sh / 100f; _matchOf = a; }
        go |= ImGui.IsItemDeactivatedAfterEdit();
        if (Theme.SliderFloat($"Highlights##mxmh{k}", ref hi, 0f, 100f, "%.0f%%")) { _highDrag = hi / 100f; _matchOf = a; }
        go |= ImGui.IsItemDeactivatedAfterEdit();
        if (go && ReferenceEquals(_matchOf, a)) { _matchOf = null; s.SetMatch(a, true, _shadeDrag, _highDrag); }
        ImGui.TreePop();
    }

    /// <summary>One added section's seams: the gap at the temple, and its layers against the hair's.</summary>
    void DrawSeam(Session s, Session.MashAdd a, int k)
    {
        var e = s.Edit.Meshes.TryGetValue(a.Part, out var x) ? x : new MeshEdit(); bool close = e.SeamClose > 0;
        if (Theme.Check($"Close the gap at the temple##mxg{k}", ref close)) s.SetSeam(a.Part, z => z.SeamClose = close ? 0.008f : 0f, "before closing the gap at the temple");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Its edge in front of the ear slides over to the hair next to it, and the rest of it gives way smoothly.\nOnly this section moves.");
        float mm = e.SeamClose * 1000f; if (close && Theme.SliderFloat($"Widest gap to close##mxgw{k}", ref mm, 1f, HairSeam.CloseMost * 1000f, "%.0f mm")) s.SetSeam(a.Part, z => z.SeamClose = mm / 1000f);
        ImGui.AlignTextToFramePadding(); Theme.IconText(Ico.Hanger, "Where it cuts through:", null, Theme.Cream);
        for (int i = 0; i < 3; i++)
        {
            int to = i; ImGui.SameLine(); if (ImGui.RadioButton(new[] { "Leave it", "Rest it on top", "Tuck it under" }[i] + $"##mxr{i}{k}", e.SeamRest == i) && e.SeamRest != i) s.SetSeam(a.Part, z => z.SeamRest = to, "before resting an added section");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(new[] { "As it came.", "Its layers lie on this hair where they cut into it, as one smooth lift.", "Its layers go under this hair where they poke through." }[i]);
        }
        if (!e.Seams()) return;
        if (!s.SeamsHidden && !s.Busy && s.Last is { Seams.Count: > 0 } l) foreach (var t in l.Seams) Theme.Wrapped(t, Theme.Mint);
        if (ImGui.SmallButton((s.SeamsHidden ? "Show with the seams fixed" : "Show it without, to compare") + $"##mxsv{k}")) s.ShowSeams(s.SeamsHidden);
        if (!ImGui.TreeNode($"More about the seams##mxgm{k}")) return;
        float past = (e.SeamPast ?? HairSeam.PastStart) * 1000f, deep = (e.SeamDeep ?? HairSeam.RestStart) * 1000f;
        if (e.SeamClose > 0 && Theme.SliderFloat($"Go past the edge##mxgp{k}", ref past, 0f, HairSeam.PastMost * 1000f, "%.1f mm")) s.SetSeam(a.Part, z => z.SeamPast = past / 1000f);
        if (e.SeamClose > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip("Hair thins out at its edges: more if skin still shows through where they meet.");
        if (e.SeamRest > 0 && Theme.SliderFloat($"Move it at most##mxgd{k}", ref deep, 1f, HairSeam.RestMost * 1000f, "%.0f mm")) s.SetSeam(a.Part, z => z.SeamDeep = deep / 1000f);
        if (e.SeamRest > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip("Layers that cross deeper than this are left where they are.");
        ImGui.TreePop();
    }

    /// <summary>0.3.2: a project that was being put back when it was stopped (or didn't work): once more.</summary>
    static void PutBackLine(Session s)
    {
        if (!s.PutBackEnded) return;
        if (Theme.SoftButton(Ico.Undo, "Try again##pbagain")) s.PutBackAgain();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Makes it with everything you had chosen. Or change what's chosen on the Mashup tab first.");
    }

    /// <summary>What's being worked on, with Stop, while it is.</summary>
    static void StopLine(Session s)
    {
        if (!s.MergeBusy || s.ExtraStep is not { Length: > 0 } step) return;
        ImGui.TextDisabled(step); ImGui.SameLine(); if (ImGui.SmallButton("Stop##extras")) s.StopExtras();
    }
}
