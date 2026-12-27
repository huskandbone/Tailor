// Tailor 0.3.1 - Every size at once: its buttons and list. It only knows what it's told (IAllSizes), so the offline preview draws the
// very same panel.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Tailor.Core;

namespace Tailor;

public interface IAllSizes
{
    /// <summary>The open piece's mod.</summary>
    string ModName { get; }
    /// <summary>The picked body and shape ("Bibo+", "Bibo+ Large"), or "".</summary>
    string BodyName { get; } string ShapeName { get; }
    /// <summary>What was found, once it was looked for.</summary>
    AllSizes? Found { get; }
    bool Looking { get; } bool Running { get; }
    /// <summary>The mod being worked on (it may not be the open piece's any more).</summary>
    string WorkingOn { get; }
    int Done { get; } int Of { get; } string Doing { get; }
    string Says { get; } bool SaysGood { get; }
    bool Finished { get; }
    bool KeepSizes { get; set; } bool SwapOn { get; set; } string NewName { get; set; }
    void Look(); void Stop(); void Go(); void Open();
}

public static class AllSizesPanel
{
    public static void Draw(IAllSizes t)
    {
        ImGui.Spacing();
        Theme.Section(Ico.Dress, "Every size at once");
        if (t.Looking || t.Running)
        {
            string of = t.WorkingOn != t.ModName ? t.WorkingOn + ": " : "";
            ImGui.ProgressBar(t.Of <= 0 ? 0 : Math.Clamp(t.Done / (float)t.Of, 0, 1), new Vector2(-1, 0), t.Looking ? $"{of}{(of.Length > 0 ? "looking" : "Looking")}, {t.Done} of {t.Of}" : $"{of}{Math.Min(t.Done + 1, t.Of)} of {t.Of}");
            if (t.Doing.Length > 0) Theme.Wrapped(t.Doing, Theme.Muted);
            if (Theme.SoftButton(Ico.Close, "Stop##allstop")) t.Stop();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(t.Running ? "Stops, and no new mod is made. Nothing is left half done.\nOne that's just been finished stays, and says so." : "Stops looking.");
            ImGui.SameLine(); Theme.Wrapped("You can go on with other things.", Theme.Muted);
            return;
        }
        if (t.Found is not { } a)
        {
            Theme.Wrapped($"Refits all the sizes in {t.ModName} to a body, and saves them as one new mod with the same options. {t.ModName} isn't changed.", Theme.Muted);
            if (t.ShapeName.Length == 0) Theme.Wrapped("Pick the body under Refit to first.", Theme.Peach);
            else
            {
                if (Theme.SoftButton(Ico.Search, "Look at its sizes##alllook")) t.Look();
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Lists every top and bottom in this mod and what each was made for.\nNothing is written yet.");
            }
            if (t.Says.Length > 0) Theme.Wrapped(t.Says, t.SaysGood ? Theme.Mint : Theme.Peach);
            return;
        }
        if (t.Says.Length > 0) Theme.Wrapped(t.Says, t.SaysGood ? Theme.Mint : Theme.Peach);
        int able = a.Rows.Count(r => r.CanUse), ticked = a.Ticked;
        if (!t.Finished && t.ShapeName.Length > 0)
        {
            int one = t.KeepSizes ? 0 : 1;
            if (Theme.Segmented("allkeep", new[] { "Keep the sizes", "All to " + t.ShapeName }, ref one, new[]
                { $"A small becomes a small on {t.BodyName}, a large a large.\nWhere it hasn't got a size, the nearest one.", $"Every size becomes {t.ShapeName}, whatever it was." })) t.KeepSizes = one == 0;
        }
        Rows(a, t.Finished);
        if (t.Finished)
        {
            if (t.SaysGood)
            {
                if (Theme.SoftButton(Ico.Dress, "Open the new one##allopen")) t.Open();
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Opens this piece in the new mod, to look it over or go on with it.");
                Theme.Flow(Theme.ButtonWidth("Look again"));
            }
            if (Theme.SoftButton(Ico.Refresh, "Look again##allagain")) t.Look();
            return;
        }
        if (t.ShapeName.Length == 0) { Theme.Wrapped("Pick the body under Refit to first.", Theme.Peach); return; }
        if (able == 0) { Theme.Wrapped("There's nothing here to refit.", Theme.Peach); return; }
        var name = t.NewName; ImGui.SetNextItemWidth(MathF.Min(380 * Theme.S, ImGui.GetContentRegionAvail().X - 50 * Theme.S));
        if (ImGui.InputText("Name##allname", ref name, 120)) t.NewName = name;
        bool on = t.SwapOn; if (Theme.Check($"Turn it on in place of {t.ModName}##allswap", ref on)) t.SwapOn = on;
        Theme.Wrapped($"The new mod has {a.Files:N0} files and takes about {AllSizes.Mb(a.Room)}. Only the refit goes on: other edits on the open piece don't.", Theme.Muted);
        if (Theme.BigButton(Ico.Needle, ticked == 1 ? "Refit 1 size into a new mod" : $"Refit {ticked} sizes into a new mod", ticked > 0)) t.Go();
        ImGui.SameLine(); ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 3 * Theme.S);
        if (Theme.SoftButton(Ico.Refresh, "Look again##allagain")) t.Look();
    }

    static void Rows(AllSizes a, bool finished)
    {
        float line = ImGui.GetFrameHeightWithSpacing(); bool box = a.Rows.Count > 7;
        if (box) ImGui.BeginChild("##allrows", new Vector2(0, line * 9), true);
        string part = "";
        for (int i = 0; i < a.Rows.Count; i++)
        {
            var r = a.Rows[i];
            if (r.Part != part) { part = r.Part; ImGui.TextColored(Theme.Gold, part == "Chest" ? "Tops" : "Bottoms"); }
            string id = "##allr" + i, to = r.ToLabel.Length > 0 && r.CanUse ? $"{r.FromLabel} to {r.ToLabel}" : "";
            if (finished)
            {
                bool good = r.State == SizeState.Done, bad = r.State == SizeState.Failed;
                Theme.IconText(good ? Ico.Check : bad ? Ico.Close : Ico.StarOff, r.Name, null, good ? Theme.Mint : bad ? Theme.Rose : Theme.Muted);
                Note((good ? to + ". " : "") + (r.Said.Length > 0 ? r.Said : r.Why), Theme.Muted);
            }
            else if (r.CanUse)
            {
                bool use = r.Use; if (Theme.Check(r.Name + id, ref use)) r.Use = use;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(r.Rel + (r.Options.Count > 1 ? "\nIn: " + string.Join(", ", r.Options) : ""));
                Note(to + (r.Said.Length + r.Why.Length > 0 ? ". " + (r.Why + " " + r.Said).Trim() : ""), r.Said.Length + r.Why.Length > 0 ? Theme.Peach : Theme.Muted);
            }
            else { Theme.IconText(Ico.StarOff, r.Name, null, Theme.Muted); Note(r.Why, r.State == SizeState.Same ? Theme.Muted : Theme.Peach); }
        }
        if (a.Others > 0) Theme.Wrapped($"{a.Others} other {(a.Others == 1 ? "piece" : "pieces")} (gloves, shoes and such) and everything else in the mod come along as they are.", Theme.Muted);
        if (box) ImGui.EndChild();
        if (a.LeftBehind.Count > 0 && !finished)
        {
            Theme.Wrapped(a.LeftBehind.Count == 1 ? "One thing in this mod can't come along, and the new mod goes without it:" : $"{a.LeftBehind.Count} things in this mod can't come along, and the new mod goes without them:", Theme.Peach);
            foreach (var (rel, why) in a.LeftBehind.Take(6)) Note($"\"{rel}\": {why}", Theme.Peach); if (a.LeftBehind.Count > 6) Note($"and {a.LeftBehind.Count - 6} more.", Theme.Peach);
        }
    }

    static void Note(string text, Vector4 colour) { if (text.Length > 0) text = char.ToUpperInvariant(text[0]) + text[1..]; ImGui.Indent(26 * Theme.S); Theme.Wrapped(text, colour); ImGui.Unindent(26 * Theme.S); }
}
