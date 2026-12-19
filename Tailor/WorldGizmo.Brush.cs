// Tailor - brushes on your character in the game (0.2.73). The piece as it shows now (the live preview) is skinned onto your
// character, and the spot is where the mouse lands on its cloth (BrushSurface). The brush lies on the cloth as a smooth round
// patch, and a click// cloth, and a click or drag makes the same stroke the body view would. Hold Alt and the mouse goes to the game (turn the camera
// by dragging, zoom with the wheel), as do clicks that aren't on the piece.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Tailor.Core;

namespace Tailor;

public sealed unsafe partial class WorldGizmo
{
    sealed class BrushSample { public WornModel Item = null!; public BrushSurface S = null!; }

    /// <summary>One look at where the mouse is on the piece, worked out off the game's frame (a big dress under a busy processor would
    /// cost it milliseconds); the frame only reads the bones, and draws the last one that's done.</summary>
    sealed class Look
    {
        public BrushSample Of = null!; public Matrix4x4?[] Bones = null!; public Vector2 Mouse; public float R; public DateTime At;
        public BrushSurface.Spot? Hit; public (Vector3 at, bool on)[,]? Patch; public Matrix4x4 Bent;
        public Vector2[] Screen = Array.Empty<Vector2>(); public float[] Depth = Array.Empty<float>();      // Select: the points on the screen, its own copy
        public List<BrushSurface.Spot> Way = new(); public Vector2? From; public Vector2 WayTo;      // a drag's stamps since the last look
    }
    Look? _look; Task<Look>? _looking; float _wRpx = 20f;

    BrushSample? _bs;
    object? _bsItem, _bsLast;
    bool _bsBusy;
    bool _bsHoveredPrev;
    // a drag on your character: where it started, and the world-to-piece turn at that spot
    Stroke? _wGrab, _wGrabMirror;
    Vector2 _wGrabFrom, _wLastStamp;
    Matrix4x4 _wGrabInv;
    float _wMetresPerPx;
    bool _wStamping;
    DateTime _wLastStampAt;
    public string BrushStatus = "";
    (Vector3 at, bool on)[,]? _wGrabPatch;

    bool BrushWanted(out string why)
    {
        why = "";
        var s = _p.Session; var v = _p.View;
        if (!_p.ViewWindow.IsOpen || v.Using == BodyView.Tool.Gizmo || s.Item == null || s.Model == null) return false;
        if (!v.WorksOnMe) { why = "On my character: pick a brush (Grab, Pull out, Smooth...)."; return false; }
        if (!_p.Config.LivePreview) { why = "On my character: needs Live preview."; return false; }
        if (s.ShowingOriginal) { why = "On my character: not while the original shows."; return false; }
        if (Plugin.ClientState.IsGPosing) { why = "On my character: not in GPose."; return false; }
        if (Plugin.Objects.LocalPlayer == null) { why = "On my character: waiting for your character."; return false; }
        return true;
    }

    /// <summary>Runs every frame after the windows.</summary>
    public void DrawBrush()
    {
        if (_failed) return;
        try { DrawBrushInner(); }
        catch (Exception e)
        {
            _failed = true;
            BrushStatus = "Brushing on your character stopped: " + e.Message;
            Plugin.Log.Error(e, "Tailor: brush on your character");
            _wGrab = _wGrabMirror = null;
        }
    }

    void DrawBrushInner()
    {
        if (!BrushWanted(out var why)) { BrushStatus = why; EndGrab(); return; }
        var s = _p.Session; var view = _p.View;
        var item = s.Item!;
        if (!_bsBusy && (!ReferenceEquals(_bsItem, item) || !ReferenceEquals(_bsLast, s.Last))) StartBrushSample(item, s.Last?.Bytes is { Length: > 0 } lb ? lb : s.Original);
        var smp = _bs;
        if (smp == null || !ReferenceEquals(smp.Item, item)) { BrushStatus = "On my character: reading the piece..."; return; }
        if (!Camera(out var viewM, out var proj)) { BrushStatus = "On my character: can't read the game camera."; return; }
        var sk = PlayerSkeleton();
        if (sk == null) { BrushStatus = "On my character: your character isn't drawn right now."; return; }
        Bones(sk);
        var charM = CharMatrix(sk);
        var chain = _p.Donors.Chain(item.Race, _p.Donors.CharRace);
        var surf = smp.S;
        var viewProj = viewM * proj;
        var vp = ImGui.GetMainViewport();
        Vector2 at = vp.Pos, size = vp.Size;
        var io = ImGui.GetIO();
        var mouse = io.MousePos;
        BrushStatus = "On my character: brush on the cloth; Shift/Ctrl+wheel = size/strength; hold Alt for the camera.";

        // a drag in progress runs to the end, wherever the mouse goes
        if (_wGrab != null)
        {
            var d = (mouse - _wGrabFrom) * _wMetresPerPx;
            Matrix4x4.Invert(viewM, out var camW);
            var world = new Vector3(camW.M11, camW.M12, camW.M13) * d.X - new Vector3(camW.M21, camW.M22, camW.M23) * d.Y;
            _wGrab.Delta = Vector3.TransformNormal(world, _wGrabInv);
            if (_wGrabMirror != null) _wGrabMirror.Delta = new Vector3(-_wGrab.Delta.X, _wGrab.Delta.Y, _wGrab.Delta.Z);
            Capture(mouse, 40f);
            // the brush goes along with the cloth it holds
            if (_wGrabPatch is { } gp) DrawPatch(ImGui.GetForegroundDrawList(), gp, world, viewProj, at, size, view.BrushEdge, 0x40C0FFu);
            if (ImGui.IsMouseDragging(ImGuiMouseButton.Left)) s.Changed();
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) { EndGrab(); s.Changed(); }
            return;
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _wStamping = false;
        if (io.KeyAlt) { _bsHoveredPrev = false; return; }                                     // the camera's turn
        if (ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow) && !_bsHoveredPrev) { BrushStatus = "On my character: a window is under the mouse."; return; }

        bool selecting = view.Using == BodyView.Tool.Select, whole = selecting && view.SelectWhole; float r = view.BrushCm / 100f, slack = 6f * ImGuiHelpers.GlobalScale;
        if (_looking is { IsCompleted: true } done) { _looking = null; if (done.IsCompletedSuccessfully) { _look = done.Result; if (ReferenceEquals(_look.Of, smp)) StampAlong(s, view, _look); } else if (done.Exception is { } ex) throw ex.GetBaseException(); }
        if (_looking == null)
        {
            var bones = new Matrix4x4?[surf.Bones.Length]; for (int i = 0; i < bones.Length; i++) bones[i] = SkinMatrix(sk, surf.Bones[i], charM, chain, out var m) ? m : null;
            var locked = BodyView.LockedOf(s).ToHashSet(); Func<int, bool>? skip = locked.Count > 0 ? locked.Contains : null;       // 0.2.74: locked parts let clicks through
            var from = _wStamping ? _wLastStamp : (Vector2?)null; float patchR = whole ? MathF.Min(r, 0.012f) : r, step0 = MathF.Max(4f, _wRpx * 0.5f);
            _looking = Task.Run(() =>
            {
                var k = new Look { Of = smp, Bones = bones, Mouse = mouse, R = r, From = from, At = DateTime.UtcNow };
                surf.Pose(bones, viewProj, at, size); if (selecting) { k.Screen = (Vector2[])surf.Screen.Clone(); k.Depth = (float[])surf.Depth.Clone(); }
                k.Hit = surf.Pick(mouse, skip, slack);
                if (k.Hit is { } h0) { k.Patch = surf.Patch(h0, patchR, skip); k.Bent = surf.BentAt(h0, bones); }
                if (from is { } f)
                {
                    // a drag: evenly spaced all along the way the mouse went, however fast it was
                    var way = mouse - f; float len = way.Length(); int steps = Math.Min(12, (int)(len / step0)); k.WayTo = f;
                    for (int i = 1; i <= steps; i++) { k.WayTo = f + way * (step0 * i / len); if (surf.Pick(k.WayTo, skip, slack) is { } w) k.Way.Add(w); }
                    if (steps == 12) k.WayTo = mouse;
                }
                return k;
            });
        }
        var look = _look != null && ReferenceEquals(_look.Of, smp) && (_look.Mouse - mouse).Length() < 250f && (DateTime.UtcNow - _look.At).TotalSeconds < 0.5 ? _look : null;
        // 0.2.74: what's selected, pink on your character (Select)
        var dl = ImGui.GetForegroundDrawList();
        if (selecting && s.SelectedPoints.Count > 0 && _look is { } seen && ReferenceEquals(seen.Of, smp) && seen.Screen.Length == surf.P.Length)
        {
            int nS = 0;
            foreach (var (a, b, c) in surf.Tris)
            {
                if (nS >= 12000) break;
                if (!s.SelectedPoints.TryGetValue(surf.Part[a], out var on) || !on.Contains(surf.V[a]) || !on.Contains(surf.V[b]) || !on.Contains(surf.V[c])) continue;
                if (seen.Depth[a] <= 0 || seen.Depth[b] <= 0 || seen.Depth[c] <= 0) continue;
                dl.AddTriangleFilled(seen.Screen[a], seen.Screen[b], seen.Screen[c], 0x70FF80FFu); nS++;
            }
        }
        if (look?.Hit is not { } h || look.Patch is not { } patch) { _bsHoveredPrev = false; return; }

        // the brush's size on the screen at that depth
        Matrix4x4.Invert(viewM, out var camI);
        var right = Vector3.Normalize(new Vector3(camI.M11, camI.M12, camI.M13));
        ToScreen(h.World, viewProj, at, size, out var hs);
        ToScreen(h.World + right * r, viewProj, at, size, out var hr);
        float rpx = _wRpx = MathF.Max(3f, (hr - hs).Length());
        Capture(mouse, rpx);
        // over the cloth: Shift+wheel = size, Ctrl+wheel = strength (as in the body view)
        if (io.MouseWheel != 0 && io.KeyShift) view.BrushCm = Math.Clamp(view.BrushCm * (io.MouseWheel > 0 ? 1.15f : 1 / 1.15f), 0.1f, 15f);
        if (io.MouseWheel != 0 && io.KeyCtrl) view.BrushStrength = Math.Clamp(view.BrushStrength + (io.MouseWheel > 0 ? 0.05f : -0.05f), 0.05f, 1f);

        // the brush: a soft patch lying on the cloth, brightest where it works most
        uint colour = selecting ? 0xFF80FFu : 0x40B0FFu;
        DrawPatch(dl, patch, Vector3.Zero, viewProj, at, size, view.BrushEdge, colour);
        if (whole) ImGui.SetTooltip(io.KeyShift ? "Shift+click: take this piece off the selection" : "Click: select this piece and all that's joined to it");

        // 0.2.74: Select on your character: a click picks everything joined to the spot (Shift+click takes it off)
        if (selecting)
        {
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !s.MergeBusy)
                s.SelectAt(h.Part, surf.V[h.Point], view.SelectWhole ? 0f : view.BrushCm / 100f, io.KeyShift);
            return;
        }
        // 0.2.74: Shift-click locks / unlocks the part under the mouse
        if (io.KeyShift && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { BodyView.ToggleLock(s, h.Part); return; }
        bool click = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        if (view.Using is BodyView.Tool.Grab or BodyView.Tool.MoveStrand)
        {
            if (!click) return;
            // the world-to-piece turn at the spot: its bones, as they bend it now
            if (!Matrix4x4.Invert(look.Bent, out _wGrabInv)) return;
            _wMetresPerPx = r / rpx;
            _wGrabFrom = mouse; _wGrabPatch = patch;
            (_wGrab, _wGrabMirror) = view.BeginGrab(s, view.StrokeAt(h.Own, h.Part, _p.Main.SelectedPart));
            return;
        }
        if (click) { _wStamping = true; _wLastStamp = mouse; _wLastStampAt = DateTime.Now; view.Stamp(s, view.StrokeAt(h.Own, h.Part, _p.Main.SelectedPart)); return; }
        if (!_wStamping || !ImGui.IsMouseDown(ImGuiMouseButton.Left)) return;
        if (view.Using is BodyView.Tool.PushOut or BodyView.Tool.PullIn && (DateTime.Now - _wLastStampAt).TotalSeconds >= 0.2)
        { _wLastStampAt = DateTime.Now; view.Stamp(s, view.StrokeAt(h.Own, h.Part, _p.Main.SelectedPart)); }
    }

    /// <summary>The stamps of a drag since the last look - only for the drag it was made for, so no stretch is done twice.</summary>
    void StampAlong(Session s, BodyView view, Look k)
    {
        if (!_wStamping || k.Way.Count == 0 || k.From != _wLastStamp || view.Using is BodyView.Tool.Grab or BodyView.Tool.MoveStrand or BodyView.Tool.Select) return;
        foreach (var w in k.Way) view.Stamp(s, view.StrokeAt(w.Own, w.Part, _p.Main.SelectedPart));
        _wLastStamp = k.WayTo; _wLastStampAt = DateTime.Now;
    }

    /// <summary>The brush's patch on the screen: shaded smoothly by how much it works there, with a ring round it.</summary>
    static void DrawPatch(ImDrawListPtr dl, (Vector3 at, bool on)[,] patch, Vector3 moved, in Matrix4x4 viewProj, Vector2 at, Vector2 size, int edge, uint colour)
    {
        int R = patch.GetLength(0), K = patch.GetLength(1); var p = new Vector2[R, K]; var ok = new bool[R, K];
        for (int i = 0; i < R; i++) for (int k = 0; k < K; k++) ok[i, k] = ToScreen(patch[i, k].at + moved, viewProj, at, size, out p[i, k]);
        var uv = ImGui.GetFontTexUvWhitePixel();
        uint C(int i) { float t = (float)i / (R - 1); return ((uint)(150 * Stroke.Fall(t * t, edge)) << 24) | colour; }
        for (int i = 0; i + 1 < R; i++)
        {
            uint c0 = C(i), c1 = C(i + 1);
            for (int k = 0; k < K; k++)
            {
                int l = (k + 1) % K;
                if (!patch[i, k].on || !patch[i + 1, k].on || !patch[i + 1, l].on || !patch[i, l].on || !ok[i, k] || !ok[i + 1, k] || !ok[i + 1, l] || !ok[i, l]) continue;
                dl.PrimReserve(6, 6);
                dl.PrimVtx(p[i, k], uv, c0); dl.PrimVtx(p[i + 1, k], uv, c1); dl.PrimVtx(p[i + 1, l], uv, c1);
                dl.PrimVtx(p[i, k], uv, c0); dl.PrimVtx(p[i + 1, l], uv, c1); dl.PrimVtx(p[i, l], uv, c0);
            }
        }
        float w = ImGuiHelpers.GlobalScale;
        for (int pass = 0; pass < 2; pass++)            // a dark line under a bright one: to be seen on any cloth
            for (int k = 0; k < K; k++)
            {
                int l = (k + 1) % K; if (!ok[R - 1, k] || !ok[R - 1, l]) continue;
                bool on = patch[R - 1, k].on && patch[R - 1, l].on;
                dl.AddLine(p[R - 1, k], p[R - 1, l], pass == 0 ? (on ? 0x90000000u : 0x40000000u) : (on ? 0xFF000000u : 0x60000000u) | colour, (pass == 0 ? 3.5f : 1.75f) * w);
            }
    }

    void EndGrab() { _wGrab = _wGrabMirror = null; _wGrabPatch = null; }

    /// <summary>An invisible window under the mouse, so the game doesn't take the click (targeting yourself, turning the camera).</summary>
    void Capture(Vector2 mouse, float radius)
    {
        float half = MathF.Max(24f, radius) + 8f;
        ImGui.SetNextWindowPos(mouse - new Vector2(half));
        ImGui.SetNextWindowSize(new Vector2(half * 2));
        ImGui.SetNextWindowViewport(ImGui.GetMainViewport().ID);
        const ImGuiWindowFlags fl = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings
            | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove;
        if (ImGui.Begin("##tailor_brush_on_me", fl)) _bsHoveredPrev = ImGui.IsWindowHovered();
        ImGui.End();
    }

    void StartBrushSample(WornModel item, byte[] bytes)
    {
        _bsBusy = true; _bsItem = item; _bsLast = _p.Session.Last;
        Task.Run(() =>
        {
            BrushSample? smp = null;
            try { smp = BuildBrushSample(item, bytes); }
            catch (Exception ex) { Plugin.Log.Warning(ex, "Tailor: brush on your character - reading the piece"); }
            _p.Framework.RunOnFrameworkThread(() => { if (smp != null) _bs = smp; _bsBusy = false; });
        });
    }

    static BrushSample BuildBrushSample(WornModel item, byte[] bytes)
    {
        var surf = BrushSurface.Read(MdlFile.Read(bytes));
        return new BrushSample { Item = item, S = surf };
    }
}
