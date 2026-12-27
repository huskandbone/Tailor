// Tailor 0.3.1 - Pick pieces: its buttons and numbers. The plain things first, the rest under More. It only knows what it's told
// (IPieces), so the offline preview draws the very same panel.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImGuizmo;
using Tailor.Core;

namespace Tailor;

/// <summary>How picking and moving pieces is set (for this game session).</summary>
public sealed class PieceChoices
{
    public int How;                             // 0 click, 1 box, 2 paint
    public bool Through, Mirror, Snap, Stay, EachWay;
    public PiecePivot Pivot;
    public float SnapMm = 1f, SnapDeg = 5f, SnapPct = 5f, SoftMm = 10f, NearMm = 0.5f, PaintPx = 14f;
}

/// <summary>What the panel shows, and what its buttons do.</summary>
public interface IPieces
{
    PieceChoices Set { get; }
    /// <summary>Why it can't be used right now, or "".</summary>
    string Wait { get; }
    string Says { get; }
    int Pieces { get; } int Picked { get; } int Triangles { get; } int Twins { get; } int Touching { get; }
    bool Joined { get; } bool CanUndo { get; } bool CanRedo { get; }
    /// <summary>Which part "Only this part" is about (-1: all of them).</summary>
    int OnlyPart { get; }
    Vector3 Move { get; } Vector3 Rotate { get; } Vector3 Scale { get; }
    ImGuizmoOperation Op { get; set; }
    void All(); void None(); void Other(); void AddTouching();
    void Put(Vector3 move, Vector3 rotate, Vector3 scale);
    /// <summary>A setting that changes the step already made.</summary>
    void Again();
    void PivotChanged(); void Undo(); void Redo();
}

public static class PiecesPanel
{
    static Vector3 _typed; static int _typing = -1;

    public static void Draw(IPieces t, float width, string where)
    {
        var c = t.Set; var id = "##pp" + where;
        if (t.Wait.Length > 0) { Theme.Wrapped(t.Wait, Theme.Muted); return; }
        Theme.Segmented("pphow" + where, new[] { "Click", "Box", "Paint" }, ref c.How, new[]
        {
            "Click a piece to pick it. Shift-click adds one, or takes it away again.\nClick the same spot again for the piece behind it.",
            "Drag a box round the pieces you want. Shift adds them, Ctrl takes them away.\nOnly the ones you can see are taken (More: hidden ones too).",
            "Hold the button and go over the pieces you want. Shift takes them away.",
        }, new[] { Ico.Hand, Ico.Tight, Ico.Brush });

        string part = t.OnlyPart >= 0 ? $" in part {t.OnlyPart + 1}" : "";
        if (Theme.SoftButton(Ico.Check, "All" + part + id)) t.All();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Picks every loose piece" + (part.Length > 0 ? part : " of all the parts") + ". Skin and locked parts are left out.");
        Theme.Flow(Theme.ButtonWidth("None")); if (Theme.SoftButton(Ico.Close, "None" + id)) t.None();
        Theme.Flow(Theme.ButtonWidth("The others instead")); if (Theme.SoftButton(Ico.Refresh, "The others instead" + id)) t.Other();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("The other way round: what isn't picked is picked, and what is isn't.");

        if (t.Picked == 0)
        {
            Theme.Wrapped($"Nothing picked yet. {t.Pieces:N0} loose pieces: a buckle, a button, a strand each.", Theme.Muted);
            if (t.Says.Length > 0) Theme.Wrapped(t.Says, Theme.Peach);
            Undo(t, id); More(t, width, id); return;
        }
        Theme.IconText(Ico.Puzzle, $"{t.Picked:N0} {(t.Picked == 1 ? "piece" : "pieces")} picked ({t.Triangles:N0} triangles)", null, Theme.Gold);
        if (t.Touching > 0)
        {
            string add = t.Touching == 1 ? "Add the one touching" : $"Add the {t.Touching:N0} touching";
            Theme.Flow(Theme.ButtonWidth(add)); if (Theme.SoftButton(Ico.Plus, add + id)) t.AddTouching();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Pieces that touch what's picked, such as the pin in a buckle. Press again for what touches those.\nHow close counts is under More.");
        }
        if (t.Says.Length > 0) Theme.Wrapped(t.Says, Theme.Peach);

        ImGui.Spacing();
        int op = t.Op == ImGuizmoOperation.Rotate ? 1 : t.Op == ImGuizmoOperation.Scale ? 2 : 0;
        if (Theme.Segmented("ppop" + where, new[] { "Move", "Turn", "Size" }, ref op, new[] { "Drag the arrows, or type how far.", "Drag the rings, or type how much.", "Drag the boxes, or type how big." }))
            t.Op = op == 1 ? ImGuizmoOperation.Rotate : op == 2 ? ImGuizmoOperation.Scale : ImGuizmoOperation.Translate;
        Numbers(t, op, width, id);
        if (Theme.Check("Snap to steps" + id, ref c.Snap)) { }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Goes in steps: {c.SnapMm:0.##} mm, {c.SnapDeg:0.##}°, {c.SnapPct:0.##}% (change them under More).\nHold Ctrl while dragging for the other way.");
        if (Theme.Check("Same on the other side" + id, ref c.Mirror)) t.Again();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Where there's a matching piece on the other side, it does the same, as in a mirror.");
        if (c.Mirror) { ImGui.SameLine(); ImGui.TextDisabled(t.Twins == 0 ? "(no match there)" : t.Twins == t.Picked ? "(all have a match)" : $"({t.Twins} of {t.Picked} have a match)"); }
        if (t.Joined)
        {
            int stay = c.Stay ? 1 : 0; ImGui.TextUnformatted("Where they're joined to something not picked:");
            if (Theme.Segmented("ppst" + where, new[] { "It follows softly", "The edge stays put" }, ref stay, new[] { "What it's joined to comes along at the edge and fades out from there.", "The edge doesn't move, and the picked piece eases in from it.\nEdges on skin or a locked part always stay." })) { c.Stay = stay == 1; t.Again(); }
            ImGui.SetNextItemWidth(width); Theme.SliderFloat("How softly" + id, ref c.SoftMm, 0f, 80f, "%.0f mm"); if (ImGui.IsItemDeactivatedAfterEdit()) t.Again();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("How far from the edge it eases out.");
        }
        Undo(t, id); More(t, width, id);
    }

    static void Numbers(IPieces t, int op, float width, string id)
    {
        var now = op == 0 ? t.Move * 1000f : op == 1 ? t.Rotate : t.Scale * 100f; bool one = op == 2 && !t.Set.EachWay && MathF.Abs(now.X - now.Y) < 0.01f && MathF.Abs(now.X - now.Z) < 0.01f;
        var v = _typing == op ? _typed : now; ImGui.SetNextItemWidth(width);
        bool typed = one ? ImGui.InputFloat("%" + id, ref v.X, 0, 0, "%.1f") : ImGui.InputFloat3((op == 0 ? "mm" : op == 1 ? "°" : "%") + id, ref v, 0, 0, op == 0 ? "%.2f" : "%.1f");
        if (typed) { _typed = one ? new Vector3(v.X) : v; _typing = op; }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(op == 0 ? "Left / right, up / down, forward / back." : op == 1 ? "Round the left-right, up-down and front-back line." : one ? "100% is as made." : "Left-right, up-down, front-back. 100% is as made.");
        if (ImGui.IsItemDeactivatedAfterEdit() && _typing == op)
        {
            var w = _typed; _typing = -1; if (!(float.IsFinite(w.X) && float.IsFinite(w.Y) && float.IsFinite(w.Z))) return;
            t.Put(op == 0 ? Vector3.Clamp(w, new(-2000), new(2000)) / 1000f : t.Move, op == 1 ? w : t.Rotate, op == 2 ? Vector3.Clamp(w, new(PieceTool.SizeMin * 100), new(PieceTool.SizeMax * 100)) / 100f : t.Scale);
        }
        else if (!ImGui.IsItemActive() && _typing == op) _typing = -1;
        if (t.Move != Vector3.Zero || t.Rotate != Vector3.Zero || t.Scale != Vector3.One)
        {
            Theme.Flow(ImGui.CalcTextSize("Back to where they were").X + 16); if (ImGui.SmallButton("Back to where they were" + id)) t.Put(Vector3.Zero, Vector3.Zero, Vector3.One);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Undoes the whole move since these were picked.");
        }
    }

    static void Undo(IPieces t, string id)
    {
        if (!t.CanUndo && !t.CanRedo) return;
        ImGui.BeginDisabled(!t.CanUndo); if (Theme.SoftButton(Ico.Undo, "Undo" + id)) t.Undo(); ImGui.EndDisabled();
        ImGui.SameLine(); ImGui.BeginDisabled(!t.CanRedo); if (Theme.SoftButton(Ico.Refresh, "Redo" + id)) t.Redo(); ImGui.EndDisabled();
    }

    static void More(IPieces t, float width, string id)
    {
        if (!ImGui.TreeNode("More" + id)) return; var c = t.Set; float w = MathF.Min(width, 220f * Theme.S);
        ImGui.TextUnformatted("Turn and size round:"); int p = (int)c.Pivot;
        if (Theme.Segmented("pppv" + id, new[] { "Their middle", "Each its own", "The last picked" }, ref p, new[] { "All of them together, round the middle of them all.", "Every piece round its own middle.", "All of them, round the middle of the one picked last." })) { c.Pivot = (PiecePivot)p; t.PivotChanged(); }
        Theme.Check("Size each way by itself" + id, ref c.EachWay);
        Theme.Check("Box takes hidden pieces too" + id, ref c.Through);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Off: only pieces you can see. On: also the ones behind something.");
        ImGui.SetNextItemWidth(w); Theme.SliderFloat("Touching within" + id, ref c.NearMm, 0.05f, 20f, "%.2f mm");
        ImGui.SetNextItemWidth(w); Theme.SliderFloat("Paint: brush size" + id, ref c.PaintPx, 4f, 80f, "%.0f px");
        ImGui.SetNextItemWidth(w); Theme.SliderFloat("Step when moving" + id, ref c.SnapMm, 0.1f, 20f, "%.1f mm");
        ImGui.SetNextItemWidth(w); Theme.SliderFloat("Step when turning" + id, ref c.SnapDeg, 1f, 90f, "%.0f°");
        ImGui.SetNextItemWidth(w); Theme.SliderFloat("Step when sizing" + id, ref c.SnapPct, 1f, 50f, "%.0f%%");
        ImGui.TreePop();
    }
}
