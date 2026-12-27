// Tailor - the body view panel: your loaded body (and, for accessories, your
// face, ears and hair) drawn small beside the sliders, coloured by physics or by
// the piece's jiggle, with a move / turn / size gizmo on the picked part.
// Click a spot on the piece to pick that part.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImGuizmo;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Textures.TextureWraps;
using Tailor.Core;

namespace Tailor;

public sealed partial class BodyView : IDisposable
{
    public const int GizmoId = 0x7A10;
    public const int MinW = 200, MinH = 260;
    /// <summary>The picture's size: the pop-out window's (0.1.17).</summary>
    public int W = 300, H = 520;
    readonly Plugin _p;
    public ViewMode Mode = ViewMode.Jiggle;
    public PhysArea? Area;
    public bool FitPiece = true;              // frame on the piece (off: the whole body)
    public bool ShowHair = true;
    // 0.2.50: what else is drawn round the piece (each can be hidden, to reach the piece)
    public bool ShowBody = true, ShowFace = true, ShowClothes;
    public bool GizmoOn = true;
    public ImGuizmoOperation Op = ImGuizmoOperation.Translate;
    public enum Tool { Gizmo, Grab, PushOut, PullIn, FixClip, MatchSkin, Smooth, Stiffen, Loosen, Bones, Paint, BlurBounce, SmoothShape, Group, MoveStrand, Cut, Select, Relax, Bridge, Pieces }
    /// <summary>0.1.25, the Paint brush: the hair bone it paints on ("j_kao": back onto the head).</summary>
    public string PaintBone = "";
    /// <summary>0.1.26: a bone picked in the list of which hair each bone carries - the hair shows its share (Hair: sway).</summary>
    public string ShowBone = "";
    public Tool Using = Tool.Gizmo;
    // 0.2.74: a picked brush works on your character in the game too, with no tick; the picture here is the
    // other place to brush
    /// <summary>0.2.15: the Groups brush's group, and the groups drawn spread out.</summary>
    public HairGroup BrushGroup = HairGroup.Front;
    public bool PullApart;
    public float BrushCm = 2f;     // 0.1 to 15
    public float BrushStrength = 1f;
    public float BrushLimitMm;      // 0.2.73: the most one stroke may move the surface (0 = no limit)
    /// <summary>0.2.2, the Blur bounce brush: how far the bounce is spread (cm).</summary>
    public float BlurCm = 3f;
    public bool BrushPartOnly;
    /// <summary>0.2.37, Cut away: the whole loose strand under the mouse (else only what's inside the brush).</summary>
    public bool CutWhole = true;
    Dictionary<int, HashSet<int>>? _markSnap; byte[]? _pieceMarks;
    HashSet<int>? _lockSnap, _tickSnap;
    /// <summary>0.2.38, Select: the whole strand under the mouse (else what's inside the brush).</summary>
    public bool SelectWhole = true;
    /// <summary>0.2.35: the parts that aren't picked: 0 shown, 1 faded, 2 hidden (easier to reach the picked one).</summary>
    public int Others;
    /// <summary>0.2.13, Fix clipping: how far the cloth around a clipping spot eases out (cm).</summary>
    public float SoftCm = 2f;
    /// <summary>0.2.13: every stroke also goes on the other side (left/right).</summary>
    public bool BrushMirror;
    // 0.2.47: soft / even / point; 0.2.48: softer, and each brush keeps its own (Grab and Move strand start Softer)
    readonly Dictionary<Tool, int> _edges = new() { [Tool.Grab] = 3, [Tool.MoveStrand] = 3 };
    List<Stroke>? _cleared; string _clearedFor = "";
    public int BrushEdge { get => _edges.GetValueOrDefault(Using); set => _edges[Using] = value; }
    Stroke? _grab, _grabMirror;                     // the grab being dragged (and its other side)
    DateTime _lastStampAt;
    Vector2 _grabFrom, _lastStamp;
    Matrix4x4 _grabUndo = Matrix4x4.Identity;
    bool _stamping;
    /// <summary>The mouse is over the picture (or dragging it): the window shouldn't move.</summary>
    public bool WantsMouse;
    /// <summary>Set by the main window: show the body's physics (Physics tab, or no piece open).</summary>
    public bool PhysicsOnly;

    // the camera (0.1.17): turned with the right mouse
    // button (or the left on empty space), moved with the middle one (or Shift), zoomed to the mouse with the wheel
    public float Yaw, Pitch, Zoom = 1f;
    public Vector2 Pan;
    enum Nav { None, Orbit, Move }
    Nav _nav;
    ImGuiMouseButton _navButton;
    Vector3 _navCentre;
    DateTime _quietAt = DateTime.MinValue;          // a quick picture while moving; the fine one once it's still

    IDalamudTextureWrap? _tex;
    int[] _pick = Array.Empty<int>();
    ViewFrame? _frame;
    object? _shownKey;
    bool _busy;
    string _note = "";

    /// <summary>Counts from the last piece drawn (for the guide's checks), and the result they belong to.</summary>
    public sealed record PieceStats(int Points, int NearSkin, int Less, int More, int Tear, int Stretch, int WrongSide, PhysArea? Area);
    public PieceStats? Stats;
    public EditResult? StatsFor;

    // the piece, rebuilt when the edit result changes
    PieceView? _piece;
    object? _pieceFrom;
    object? _pieceKey;
    readonly Dictionary<(int, int, int), (float, Dictionary<string, float>)?> _skin = new();
    BodySurface? _skinBody;

    // the open piece's pivots (centres of its parts in the original file)
    Dictionary<int, Vector3> _pivots = new();
    Vector3 _wholePivot;

    static readonly (ViewMode m, string label)[] Modes =
    {
        (ViewMode.BodyPhysics, "Physics on the body"),
        (ViewMode.Place, "Piece: placing"),
        (ViewMode.Jiggle, "Piece: jiggle"),
        (ViewMode.VsSkin, "Piece vs the skin"),
        (ViewMode.Problems, "Piece: problems"),
        (ViewMode.HairSway, "Hair: sway"),
        (ViewMode.HairGroups, "Hair: groups"),
    };
    static readonly PhysArea?[] AreaChoices = { null, PhysArea.Chest, PhysArea.Butt, PhysArea.Belly, PhysArea.Thighs, PhysArea.Groin };

    public BodyView(Plugin p) { _p = p; Loose = new PieceTool(p); }

    /// <summary>Pieces drawn in your character's own shape, with your face, ears and hair:
    /// everything but the body slots.</summary>
    public static bool CharSpaceSlot(string slot) => slot is not ("Chest" or "Legs" or "Hands" or "Feet" or "Body");

    /// <summary>What to show first when a piece opens.</summary>
    public void PieceOpened(string slot)
    {
        Mode = slot == "Hair" ? ViewMode.HairSway : CharSpaceSlot(slot) ? ViewMode.Place : ViewMode.Jiggle;
        ShowHair = slot != "Hair";                  // the hair you wear is the piece itself
        if (slot != "Hair" && Using is Tool.Stiffen or Tool.Loosen or Tool.Bones or Tool.Paint or Tool.Group) Using = Tool.Gizmo;
        if (slot == "Hair" && Using is Tool.FixClip or Tool.MatchSkin) Using = Tool.Gizmo;
        ResetCamera();
    }

    /// <summary>0.2.20: the main window went to another of the piece's tabs. Edits works on the piece itself, so it's drawn plain, with
    /// the picked part marked (by how it jiggles, cloth that doesn't is nearly black); Jiggle has the jiggle colours.</summary>
    public void TabOpened(string tab, string slot)
    {
        if (slot == "Hair" || CharSpaceSlot(slot)) return;
        if (tab == "edits" && (Mode is ViewMode.Jiggle or ViewMode.BodyPhysics)) Mode = ViewMode.Place;
        else if (tab == "jiggle" && Mode == ViewMode.Place) Mode = ViewMode.Jiggle;
    }

    public void ResetCamera() { Yaw = 0; Pitch = 0; Zoom = 1; Pan = Vector2.Zero; _quietAt = DateTime.MinValue; }

    /// <summary>Turns to look at one side, keeping the same spot in the middle.</summary>
    void LookFrom(float yaw, float pitch)
    {
        var c = _frame?.Mid;
        var fit = _frame?.FitMid;
        Yaw = yaw; Pitch = pitch;
        if (c != null && fit != null) KeepCentre(c.Value, fit.Value);
        else Pan = Vector2.Zero;
    }

    /// <summary>Pan so that a world point stays in the picture's middle after a turn.</summary>
    void KeepCentre(Vector3 centre, Vector3 fitMid)
    {
        var (r, u, _) = ViewFrame.Basis(Yaw, Pitch);
        var rel = centre - fitMid;
        Pan = new Vector2(Vector3.Dot(rel, r), Vector3.Dot(rel, u));
    }

    /// <summary>Zooms (with the wheel) toward the spot under the mouse: that spot stays put.</summary>
    void ZoomAt(Vector2 at, float wheel)
    {
        float nz = Math.Clamp(Zoom * MathF.Pow(1.18f, wheel), 0.3f, 40f);
        float f = nz / Zoom;
        var fr = _frame;
        if (fr != null && fr.PxPerM > 0)
        {
            var u = (at.X - fr.W / 2f) / fr.PxPerM;
            var v = -(at.Y - fr.H / 2f) / fr.PxPerM;
            Pan += new Vector2(u, v) * (1f - 1f / f);
        }
        Zoom = nz;
    }

    /// <summary>Centres on the picked part (or the whole piece) and zooms in.</summary>
    static string PartLabel(Session s, int part)
    {
        if (s.JewelName(part) is { Length: > 0 } jewel) return $" ({jewel})";
        var pp = s.PickedParts.FirstOrDefault(a => a.Part == part) ?? s.MashAddedList.FirstOrDefault(a => a.Part == part);
        if (pp != null) return $" ({pp.Name})";
        if (s.Model == null) return "";
        var lm = s.Model.LodMeshes(0).ToList();
        if (part >= lm.Count) return "";
        var me = s.Model.Meshes[lm[part]];
        string mat = me.MaterialIndex < s.Model.MaterialNames.Count ? System.IO.Path.GetFileNameWithoutExtension(s.Model.MaterialNames[me.MaterialIndex]) : "";
        return mat.Length > 0 ? $" ({mat})" : "";
    }

    /// <summary>0.4.0: a click picks the spot one of your own piercings goes on.</summary>
    void JewelSpot(int id, bool charSpace)
    {
        var s = _p.Session; Vector3? at = null;
        if (id <= -2 && _piece is { } pv && -2 - id < pv.Where.Count) { var (part, v) = pv.Where[-2 - id]; at = s.AsOpened(part, v) ?? (s.Refit == null ? pv.P[-2 - id] : null); }
        else if (id >= 0 && !charSpace && s.Refit == null && _p.Body is { } b && id < b.P.Count) at = b.P[id];
        ImGui.SetTooltip(at != null ? "Click: the piercing goes in the skin here" : "Click the spot on the skin");
        if (at != null && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { s.JewelSpot = at; s.JewelClick = false; }
    }

    void FramePart(int selected)
    {
        var pv = _piece; var fr = _frame;
        if (pv == null || fr == null || pv.P.Count == 0) return;
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        for (int i = 0; i < pv.P.Count; i++)
            if (selected < 0 || pv.Where[i].part == selected) { lo = Vector3.Min(lo, pv.P[i]); hi = Vector3.Max(hi, pv.P[i]); }
        if (lo.X > hi.X) return;
        var c = (lo + hi) / 2;
        float span = MathF.Max(0.04f, (hi - lo).Length());
        // the part should fill about two thirds of the picture
        float want = 0.66f * Math.Min(fr.W, fr.H) / span;
        Zoom = Math.Clamp(want / Math.Max(fr.FitPxPerM, 1e-3f), 0.3f, 40f);
        KeepCentre(c, fr.FitMid);
    }

    /// <summary>The mouse on the picture: turning, moving, zooming. leftFree: the left button isn't the gizmo's or a
    /// brush's here (empty space), so it turns too.</summary>
    void Navigate(bool over, Vector2 at, bool leftFree)
    {
        var io = ImGui.GetIO();
        if (over && io.MouseWheel != 0 && BrushPicked && (io.KeyShift || io.KeyCtrl))
        {
            // 0.2.47: Shift+wheel sizes the brush, Ctrl+wheel sets its strength
            if (io.KeyShift) BrushCm = Math.Clamp(BrushCm * (io.MouseWheel > 0 ? 1.15f : 1 / 1.15f), 0.1f, 15f);
            else BrushStrength = Math.Clamp(BrushStrength + (io.MouseWheel > 0 ? 0.05f : -0.05f), 0.05f, 1f);
        }
        else if (over && io.MouseWheel != 0) { ZoomAt(at, io.MouseWheel); _quietAt = DateTime.UtcNow.AddMilliseconds(350); }
        if (_nav == Nav.None && over)
        {
            void Begin(Nav n, ImGuiMouseButton b) { _nav = n; _navButton = b; _navCentre = _frame?.Mid ?? Vector3.Zero; }
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Right)) Begin(io.KeyShift ? Nav.Move : Nav.Orbit, ImGuiMouseButton.Right);
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Middle)) Begin(Nav.Move, ImGuiMouseButton.Middle);
            else if (leftFree && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) ResetCamera();
            else if (leftFree && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) Begin(io.KeyShift ? Nav.Move : Nav.Orbit, ImGuiMouseButton.Left);
        }
        if (_nav == Nav.None) return;
        var d = io.MouseDelta;
        var fr = _frame;
        if (d != Vector2.Zero && fr != null)
        {
            if (_nav == Nav.Orbit)
            {
                Yaw -= d.X * 0.5f;
                if (Yaw > 180) Yaw -= 360; else if (Yaw < -180) Yaw += 360;
                Pitch = Math.Clamp(Pitch + d.Y * 0.5f, -85f, 85f);
                KeepCentre(_navCentre, fr.FitMid);
            }
            else if (fr.PxPerM > 0) Pan += new Vector2(-d.X, d.Y) / fr.PxPerM;
            _quietAt = DateTime.UtcNow.AddMilliseconds(350);
        }
        if (!ImGui.IsMouseDown(_navButton)) _nav = Nav.None;
    }

    /// <summary>Draws the view: controls, then the picture filling what's left of the window. onPart: called with a part
    /// number when a spot on the piece is clicked. selected: the part the sliders are on (-1 = whole piece) - the gizmo
    /// moves it.</summary>
    public void Draw(Action<int>? onPart = null, int selected = -1)
    {
        bool hadNav = _nav != Nav.None;
        WantsMouse = hadNav;
        var body = _p.Body;
        var s = _p.Session;
        bool havePiece = s.Item != null && s.Shown != null;
        bool charSpace = havePiece && CharSpaceSlot(s.Item!.SlotName);
        bool hair = havePiece && s.Item!.SlotName == "Hair";
        if (body == null && !(charSpace && _p.Donors.Models.Count > 0)) { ImGui.TextWrapped("No body loaded yet - My body tab."); return; }
        body ??= new BodySurface();
        bool physicsOnly = PhysicsOnly || !havePiece;
        var mode = physicsOnly ? ViewMode.BodyPhysics : Mode;
        // 0.1.19: hair bones placed by hand - the Bones tool moves them; the picked lock's weights colour the hair
        bool lockTool = hair && !physicsOnly && s.BonesOn && s.Bones.Manual;
        if (Using == Tool.Bones && !(hair && s.BonesOn && s.Bones.Manual)) Using = Tool.Gizmo;
        // 0.2.15: the groups only mean something on hair that's held
        bool held = hair && !physicsOnly && s.BonesOn && s.Bones.OnHeld && !s.HeldIsShort;       // (short hair has none)
        if (Using == Tool.Group && !held) Using = Tool.Gizmo;
        if (mode == ViewMode.HairGroups && !held) mode = Mode = hair ? ViewMode.HairSway : charSpace ? ViewMode.Place : ViewMode.Jiggle;
        _hoverDot = null;
        if (!physicsOnly && !hair && mode == ViewMode.HairSway) mode = Mode = charSpace ? ViewMode.Place : ViewMode.Jiggle;
        if (!physicsOnly && hair && mode is ViewMode.Jiggle or ViewMode.VsSkin) mode = Mode = ViewMode.HairSway;

        // controls
        if (!physicsOnly)
        {
            ImGui.SetNextItemWidth(170 * ImGuiHelpers.GlobalScale);
            if (ImGui.BeginCombo("##vmode", Modes.First(x => x.m == mode).label))
            {
                foreach (var (m, label) in Modes)
                {
                    if (m == ViewMode.HairSway && !hair) continue;
                    if (m == ViewMode.HairGroups && !held) continue;
                    if (hair && m is ViewMode.Jiggle or ViewMode.VsSkin) continue;   // body jiggle means nothing on hair
                    if (ImGui.Selectable(label, m == mode)) Mode = m;
                }
                ImGui.EndCombo();
            }
            ImGui.SameLine();
        }
        if (mode is not (ViewMode.Place or ViewMode.HairSway or ViewMode.HairGroups))
        {
            ImGui.SetNextItemWidth(110 * ImGuiHelpers.GlobalScale);
            if (ImGui.BeginCombo("##varea", Area?.ToString() ?? "All areas"))
            {
                foreach (var a in AreaChoices)
                    if (ImGui.Selectable(a?.ToString() ?? "All areas", a == Area)) Area = a;
                ImGui.EndCombo();
            }
            ImGui.SameLine();
        }
        if (mode != ViewMode.BodyPhysics)
        {
            Theme.Check("Fit the piece##vz", ref FitPiece);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Frame the picture on the piece (off: the whole body).");
            ImGui.SameLine(); Theme.Check("Body##vbody", ref ShowBody);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Show the body. Off: only the piece (and what's ticked next to this).");
            if (charSpace)
            {
                ImGui.SameLine(); Theme.Check("Hair##vh", ref ShowHair);
                ImGui.SameLine(); Theme.Check("Face, ears##vfe", ref ShowFace);
                ImGui.SameLine(); Theme.Check("Clothes##vcl", ref ShowClothes);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Show the other clothes you're wearing round the piece.");
            }
            if (mode == ViewMode.HairGroups)
            {
                ImGui.SameLine();
                Theme.Check("Pull apart##vpa", ref PullApart);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Spreads the groups out so you can see and mark each one. Only in this picture: the hair itself doesn't move.");
            }
        }
        else ImGui.NewLine();
        foreach (var sd in Enum.GetValues<ViewSide>())
        {
            if (sd != ViewSide.Front) ImGui.SameLine();
            bool on = MathF.Abs(Pitch) < 0.5f && MathF.Abs(Yaw - ViewCam.YawOf(sd)) < 0.5f;
            if (on) ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.ButtonActive));
            if (ImGui.Button(sd.ToString() + "##vs")) LookFrom(ViewCam.YawOf(sd), 0f);
            if (on) ImGui.PopStyleColor();
        }
        ImGui.SameLine();
        if (ImGui.Button("Reset##vr")) ResetCamera();
        if (havePiece && !physicsOnly)
        {
            ImGui.SameLine();
            if (ImGui.Button("Frame part##vf")) FramePart(selected);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Centre on the part you've picked (or the whole piece) and zoom in.");
        }
        // 0.2.39: which part the gizmo and "Only the picked part" brushes work on, on a line of its own (it was cut off at the edge)
        if (havePiece && !physicsOnly)
        {
            if (selected >= 0)
            {
                var tk = _p.Main.TickedParts;
                Theme.Wrapped((tk.Count > 1 ? $"Moving parts {string.Join(", ", tk.Select(x => x + 1))} together - " : $"Working on part {selected + 1}{PartLabel(s, selected)} - ") +
                              (mode == ViewMode.Place ? "yellow" : "in colour, the others grey") + ".", Theme.Gold);
                ImGui.SetNextItemWidth(150f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
                string[] oth = { "Others shown", "Others faded", "Others hidden" };
                ImGui.Combo("##voth", ref Others, oth, oth.Length);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("The parts you haven't picked: shown, faded, or hidden - so the picked part is easy to see and brush.");
                ImGui.SameLine(); if (ImGui.SmallButton("Whole piece##vwp")) _p.Main.PickPart(-1);
            }
            else ImGui.TextDisabled("Working on the whole piece. Click a part to work on just it (Ctrl-click more to move them together).");
        }
        ImGui.SameLine();
        ImGui.TextDisabled("(?)");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Turn: drag with the right mouse button (or the left, on empty space).\n" +
                             "Move: drag with the middle button, or Shift + drag.\n" +
                             "Zoom: the mouse wheel - toward where the mouse is.\n" +
                             "Double-click empty space: back to the front, fitted.\n" +
                             "Resize the window to make the picture bigger.");
        if (Using != Tool.Pieces && Loose.Dragging) Loose.Stop();
        if (!physicsOnly && havePiece) Tools(s, selected, hair);

        // the picture fills the rest of the window (less the legend)
        var avail = ImGui.GetContentRegionAvail();
        float legendH = ImGui.GetTextLineHeightWithSpacing() * (mode == ViewMode.VsSkin ? 3.2f : 2.2f) + (_note.Length > 0 ? ImGui.GetTextLineHeightWithSpacing() : 0);
        W = Math.Max(MinW, (int)(avail.X / 4) * 4);
        H = Math.Max(MinH, (int)((avail.Y - legendH) / 4) * 4);
        bool moving = _nav != Nav.None || DateTime.UtcNow < _quietAt;
        int ss = moving ? 1 : 2;

        // (re)draw in the background when anything it shows changed
        if (mode == ViewMode.BodyPhysics) _p.Physics.Watching();
        var phys = _p.Physics.Info;
        int sel = mode == ViewMode.BodyPhysics ? -2 : selected;
        var cam = new ViewCam(Yaw, Pitch, Zoom, Pan);
        HashSet<string>? focus = null;
        if (hair && Using == Tool.Paint && mode == ViewMode.HairSway && PaintBone.Length > 0 && PaintBone != "j_kao")
            focus = new HashSet<string>(StringComparer.Ordinal) { PaintBone };   // 0.1.25: the bone being painted on
        else if (lockTool && mode == ViewMode.HairSway && s.BonePlan is { Manual: true } fp && fp.Chains.FirstOrDefault(c => c.Lock == s.LockSel) is { } fc)
            focus = new HashSet<string>(fc.Names, StringComparer.Ordinal);
        else if (hair && mode == ViewMode.HairSway && ShowBone.Length > 0 && s.WorkRig is { } sr && sr.Bones.ContainsKey(ShowBone))
            focus = new HashSet<string>(StringComparer.Ordinal) { ShowBone };
        var lk = LockedOf(s);
        _lockSnap = lk.Count == 0 ? null : new HashSet<int>(lk);
        string focusKey = (focus == null ? "" : string.Join(",", focus)) + "|o" + (sel >= 0 ? Others : 0) + "|s" + s.SelectVersion
                          + (Using == Tool.Pieces && havePiece && !physicsOnly ? "|p" + Loose.MarkKey : "") + "|l" + string.Join(",", lk.OrderBy(x => x)) + "|t" + string.Join(",", _p.Main.TickedParts);
        _tickSnap = _p.Main.TickedParts.Count > 1 ? new HashSet<int>(_p.Main.TickedParts) : null;
        var key = (body, phys, mode, cam, Area, FitPiece, (ShowHair, ShowBody, ShowFace, ShowClothes), sel, _p.Donors.Version, charSpace,
                   mode == ViewMode.BodyPhysics ? null : s.Shown, (W, H, ss), focusKey + (mode == ViewMode.HairGroups && PullApart ? "|apart" : ""));
        if (!_busy && !Equals(key, _shownKey))
        {
            // 0.2.95: only when a picture is made (every picked point was copied on every frame). A part's points are a new set each
            // time they change (Session.SelectAt), so the sets themselves can be shared with the worker
            _pieceMarks = Using == Tool.Pieces ? Loose.Marks : null;
            _markSnap = s.SelectedPoints.Count == 0 ? null : new Dictionary<int, HashSet<int>>(s.SelectedPoints);
            Start(key, body, phys, mode, havePiece ? s.Shown : null, charSpace, charSpace ? s.Item!.Race : "", sel, cam, W, H, ss, focus);
        }

        if (_tex != null && _frame != null)
        {
            var min = ImGui.GetCursorScreenPos();
            var size = new Vector2(_frame.W, _frame.H);
            ImGui.Image(_tex.Handle, size);
            var mouse = ImGui.GetMousePos();
            var rel = mouse - min;
            bool over = rel.X >= 0 && rel.Y >= 0 && rel.X < size.X && rel.Y < size.Y && ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows);
            WantsMouse = over || hadNav || _nav != Nav.None;
            int x = (int)rel.X, y = (int)rel.Y;
            int id = over && x < _frame.W && y < _frame.H && _pick.Length == _frame.W * _frame.H ? _pick[y * _frame.W + x] : -1;
            bool gizmoBusy = false, boneBusy = false;
            bool brushing = Using is not (Tool.Gizmo or Tool.Bones) && !(lockTool && s.Placing) && !physicsOnly && mode != ViewMode.BodyPhysics && havePiece;
            if (_nav == Nav.None && s.JewelClick && havePiece) { JewelSpot(id, charSpace); gizmoBusy = true; }
            else if (_nav == Nav.None)
            {
                if (lockTool && (Using == Tool.Bones || s.Placing)) boneBusy = BoneTool(min, over, id);
                else if (!physicsOnly && mode != ViewMode.BodyPhysics && GizmoOn && Using == Tool.Gizmo && havePiece)
                    gizmoBusy = Gizmo(min, selected, charSpace);
                if (over && Using == Tool.Gizmo && !ImGui.GetIO().WantTextInput)
                {
                    // 0.2.90: Ctrl+Z / Ctrl+Y for the gizmo, with the mouse on the picture (as with the brushes)
                    if (!ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && !ImGui.IsAnyItemActive()) ImGui.SetWindowFocus();
                    var io = ImGui.GetIO();
                    if (io.KeyCtrl && (ImGui.IsKeyPressed(ImGuiKey.Y) || (io.KeyShift && ImGui.IsKeyPressed(ImGuiKey.Z)))) s.RedoMove();
                    else if (io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.Z)) s.UndoMove();
                }
                if (brushing && Using == Tool.Pieces) gizmoBusy = PiecesInView(min, over, charSpace);
                else if (brushing) Brush(min, over, selected, charSpace);
                else if (over && !gizmoBusy && !boneBusy) Hover(body, mode, onPart, min);
            }
            // 0.1.18: the new hair bones, drawn over the hair (lines down each lock, a dot per bone, the root bigger). 0.1.19: the
            // locks placed by hand as they are right now (while a dot is dragged too), the picked one in blue, numbered
            if (hair && !physicsOnly && s.BonesOn)
            {
                var dl = ImGui.GetWindowDrawList();
                dl.PushClipRect(min, min + size, true);
                if (s.Bones.Manual)
                {
                    for (int li = 0; li < s.Locks.Count; li++)
                    {
                        var P = s.Locks[li].PosedPoints();
                        bool picked = li == s.LockSel;
                        uint line = picked ? 0xF0FFC040u : 0xE040E0FFu, dot = picked ? 0xFFFFD060u : 0xFF40E0FFu, root = picked ? 0xFFFFA020u : 0xFF2080FFu;
                        for (int k = 0; k < P.Count; k++)
                        {
                            var a = min + _frame.ToScreen(P[k]);
                            if (k + 1 < P.Count) dl.AddLine(a, min + _frame.ToScreen(P[k + 1]), line, picked ? 3f : 2f);
                            dl.AddCircleFilled(a, k == 0 ? 5f : 3.5f, k == P.Count - 1 ? 0xFFFFFFFFu : k == 0 ? root : dot);
                            if (_hoverDot is { } hd && hd.lk == li && hd.pt == k) dl.AddCircle(a, 8f, 0xFFFFFFFFu, 20, 2f);
                        }
                        if (P.Count > 0) dl.AddText(min + _frame.ToScreen(P[0]) + new Vector2(7, -16), picked ? 0xFFFFD060u : 0xFFFFFFFFu, (li + 1).ToString());
                    }
                }
                else if (s.Bones.Game) { }
                else if (s.BonePlan is { } bp)
                    foreach (var ch in bp.Chains)
                        for (int k = 0; k < ch.Points.Count; k++)
                        {
                            var a = min + _frame.ToScreen(ch.Points[k]);
                            if (k + 1 < ch.Points.Count) dl.AddLine(a, min + _frame.ToScreen(ch.Points[k + 1]), 0xE040E0FFu, 2f);
                            if (k + 1 < ch.Points.Count) dl.AddCircleFilled(a, k == 0 ? 4.5f : 3f, k == 0 ? 0xFF2080FFu : 0xFF40E0FFu);
                        }
                dl.PopClipRect();
            }
            // 0.1.25: the bones the hair can ride (a game skeleton's, or while painting) - the one painted on in blue
            if (hair && !physicsOnly && ((s.BonesOn && s.Bones.Game) || Using == Tool.Paint || ShowBone.Length > 0) && s.WorkRig is { } wr)
            {
                var dl = ImGui.GetWindowDrawList();
                dl.PushClipRect(min, min + size, true);
                DrawRigBones(dl, min, wr, Using == Tool.Paint ? PaintBone : ShowBone);
                dl.PopClipRect();
            }
            // the left button turns the view anywhere but on the piece (clicking it picks a part / brushes), the gizmo, or a bone
            bool leftFree = id > -2 && !gizmoBusy && !boneBusy && _grab == null && _boneDrag == null;
            Navigate(over, rel, leftFree);
        }
        else ImGui.Dummy(new Vector2(W, H));
        if (_note.Length > 0) ImGui.TextWrapped(_note);
        Legend(mode, phys, focus != null, hair && (Using == Tool.Paint || (ShowBone.Length > 0 && !lockTool)));
    }

    // ------------------------------------------------------------------ hair bones placed by hand (0.1.19)
    (int lk, int pt)? _boneDrag, _hoverDot;
    bool _dragPose;
    /// <summary>0.1.24: the Bones tool poses the locks (moves where their points sit in game) instead of placing their bones in the hair.</summary>
    public bool PoseMode;
    Vector2 _boneFrom;
    List<Vector3>? _boneOrig;

    static float SegDist(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float l2 = ab.LengthSquared();
        float t = l2 < 1e-6f ? 0f : Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0f, 1f);
        return (p - (a + ab * t)).Length();
    }

    /// <summary>The locks in the picture: drag a dot to move that bone (Shift: the rest of the lock below it comes too), click a
    /// lock's line to pick it, and - after Add a lock - click the hair where a new one starts. True while the mouse is on a lock
    /// (the left button doesn't turn the view then).</summary>
    bool BoneTool(Vector2 min, bool over, int id)
    {
        var s = _p.Session;
        var fr = _frame!;
        var mouse = ImGui.GetMousePos();
        // a drag going on: the dot (and with Shift, the rest of the lock below it) follows the mouse across the picture
        if (_boneDrag is { } d)
        {
            if (d.lk >= s.Locks.Count || _boneOrig == null) { _boneDrag = null; return false; }
            var lk = s.Locks[d.lk];
            var delta = fr.FromScreenDelta(mouse - _boneFrom);
            bool rest = ImGui.GetIO().KeyShift;
            // posing moves the posed points (0.1.24); placing moves the bones in the hair
            var moved = new List<Vector3>(_boneOrig);
            for (int k = 0; k < moved.Count; k++)
                if (k == d.pt || (rest && k > d.pt)) moved[k] = _boneOrig[k] + delta;
            if (_dragPose) lk.Pose = moved;
            else lk.Points = moved;
            _hoverDot = d;
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                _boneDrag = null;
                if ((mouse - _boneFrom).LengthSquared() > 1f) s.LocksChanged(); else s.LocksUnchanged();
            }
            return true;
        }
        if (!over) return false;
        // Add a lock: a click on the hair starts one there
        if (s.Placing)
        {
            var pv = _piece;
            int i = -2 - id;
            bool onHair = id <= -2 && pv != null && i < pv.P.Count;
            ImGui.SetTooltip(onHair ? "Click: a new lock starts here and runs down the hair" : "Click on the hair where the new lock starts");
            if (onHair && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) s.AddLockAt(pv!.P, pv.P[i]);
            return onHair;
        }
        // the dot nearest the mouse (within 8 pixels; the picked lock's first)
        int bl = -1, bk = -1;
        float best = 64f;
        for (int li = 0; li < s.Locks.Count; li++)
        {
            var P = s.Locks[li].PosedPoints();
            for (int k = 0; k < P.Count; k++)
            {
                float d2 = (min + fr.ToScreen(P[k]) - mouse).LengthSquared();
                if (d2 < best || (d2 <= best && li == s.LockSel)) { best = d2; bl = li; bk = k; }
            }
        }
        if (bl >= 0)
        {
            _hoverDot = (bl, bk);
            var lk = s.Locks[bl];
            int last = lk.Points.Count - 1;
            string what = bk == 0 ? "its root (bone a)" : bk == last ? "its end" : $"bone {(char)('a' + bk)}";
            bool can = PoseMode || !lk.Posed;
            ImGui.SetTooltip(PoseMode ? $"Lock {bl + 1}, {what}: drag to move where it sits in game - just this point\n(hold Shift: the rest of the lock below comes too). The hair is reshaped to match."
                           : lk.Posed ? $"Lock {bl + 1} is posed: Pose (above) moves it; Reset pose (Hair / Hats tab) to move its bones in the hair again"
                                      : $"Lock {bl + 1}, {what}: drag to move it\n(hold Shift: the rest of the lock below comes too)");
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                s.LockSel = bl;
                if (can)
                {
                    s.LocksBefore();
                    _dragPose = PoseMode;
                    _boneDrag = (bl, bk); _boneFrom = mouse; _boneOrig = PoseMode ? lk.PosedPoints() : new List<Vector3>(lk.Points);
                }
            }
            return true;
        }
        // a lock's line: a click picks it
        for (int li = 0; li < s.Locks.Count; li++)
        {
            var P = s.Locks[li].PosedPoints();
            for (int k = 0; k + 1 < P.Count; k++)
                if (SegDist(mouse, min + fr.ToScreen(P[k]), min + fr.ToScreen(P[k + 1])) < 5f)
                {
                    ImGui.SetTooltip($"Lock {li + 1}: click to pick it");
                    if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) s.LockSel = li;
                    return true;
                }
        }
        return false;
    }

    // ------------------------------------------------------------------ brushes
    static readonly (Tool t, string label, string tip)[] Brushes =
    {
        (Tool.Grab, "Grab", "Drag a spot: the cloth around it follows, softly (like Blender's elastic grab)."),
        (Tool.Select, "Select", "Click a piece: it and everything joined to it is selected (pink), like Blender's L - one bar, chain,\n" +
                                "ring or strand. Click more to add them; Shift+click takes one off again. Whole piece off: what's inside\n" +
                                "the brush. Then Move the selection: the gizmo moves, turns and sizes just that (here or on your character)."),
        (Tool.Pieces, "Pick pieces", "Pick loose pieces - a buckle, a button, a strand - by click, box or paint, and move, turn or size them\n" +
                                     "together, right here. They stay in the part they're in."),
        (Tool.Cut, "Cut away", "Mashup: click a piece of hair to take it away - the whole strand under the mouse, or (Whole strand off)\n" +
                               "just what's inside the brush. Mirror left/right cuts the other side too. Undo takes the last cut back."),
        (Tool.MoveStrand, "Move strand", "Hair: drag a strand - the whole strand moves, its root stays on the scalp and it bends\n" +
                                         "smoothly down to where you grabbed it. Strands lying against it stay where they are."),
        (Tool.PushOut, "Pull out", "Click, or hold, where the body pokes through: the cloth moves straight away from the skin under it,\n" +
                                   "1 mm a click (5 mm a second held) at full strength, strongest in the middle and fading to nothing at the edge.\n" +
                                   "Both sides of a thick or two-sided skirt move together. (Without a body picked: along the cloth's own facing.)"),
        (Tool.PullIn, "Pull in", "Click, or hold, where the cloth stands off too far: it moves straight in toward the skin, 1 mm a click\n(5 mm a second held) at full strength."),
        (Tool.FixClip, "Fix clipping", "Click a spot where skin shows through: the cloth under the brush goes just over it (1.5 mm), and the cloth\n" +
                                       "around eases out over the soft edge, so there's no step. Fix all clipping does the whole piece at once."),
        (Tool.Relax, "Relax", "Click (or drag): the cloth evens out and its curves flatten - it shrinks a little, so it can sink toward the\n" +
                              "body (Smooth shape keeps the curves). Strength = how quickly it works."),
        (Tool.Bridge, "Bridge", "Paint across a hollow - a crease, the dip between two shapes: the cloth stretches straight over it.\n" +
                                "It only ever lifts, never pushes cloth into the body. Strength = how far it reaches across."),
        (Tool.SmoothShape, "Smooth shape", "Click (or drag) over bumps, dents or a ridge: the cloth under the brush is laid in one clean curve from the\n" +
                                           "cloth around it. It doesn't shrink and doesn't go into your skin. Make the brush bigger than the bump;\nStrength = how much of it goes with each click."),
        (Tool.MatchSkin, "Match skin", "Click (or drag): the cloth under the brush takes the weights of the skin under it - fixes spots that\ndon't move with the body (skin poking through when you move). Softly blended at the edge."),
        (Tool.Smooth, "Smooth weights", "Click (or drag): evens out the weights under the brush with their neighbours - fixes stretching\nand tearing spots."),
        (Tool.BlurBounce, "Blur bounce", "Click (or drag) over a hard edge in the breasts' bounce (Piece: jiggle shows it): the bounce fades out\n" +
                                         "softly there instead of stopping in a step, so loose cloth doesn't fold into a ledge when the breasts move.\n" +
                                         "Every part under the brush is blurred together, so layers stay together. Only the bounce changes, and the\n" +
                                         "cloth never bounces less than the skin right under it. Best on tops that don't hug the body."),
        (Tool.Stiffen, "Stiffen", "Hair: click (or drag) where it swings too much - a quarter less sway each click at full strength."),
        (Tool.Loosen, "Loosen", "Hair: click (or drag) where it's too stiff - a quarter more of it rides its hair bones each click."),
        (Tool.Group, "Groups", "Hair that's held: click (or drag) hair to say what it does. Every strand the brush touches goes into the\n" +
                               "group picked below, whole. Pull apart (Hair: groups) helps to reach them."),
        (Tool.Paint, "Paint", "Hair: paint the hair onto one bone (pick it below, click its dot, or Ctrl+click the hair) - a quarter of\n" +
                              "the way each click at full strength. Head: paints it back onto your head (stiff)."),
    };

    /// <summary>0.2.20: the brushes by what they're for, the one most people need first: the Edits tab shows these with their
    /// headings, the body view in the same order.</summary>
    static readonly (string title, Tool[] tools)[] ForClothes =
    {
        ("Skin shows through", new[] { Tool.FixClip, Tool.MatchSkin, Tool.PushOut }),
        ("Its shape", new[] { Tool.Pieces, Tool.Select, Tool.Grab, Tool.PullIn, Tool.SmoothShape, Tool.Relax, Tool.Bridge }),     // 0.2.74: Select, Relax, Bridge
        ("How it moves", new[] { Tool.Smooth, Tool.BlurBounce }),
    };
    static readonly (string title, Tool[] tools)[] ForHair =
    {
        ("Its shape", new[] { Tool.Pieces, Tool.Select, Tool.Cut, Tool.MoveStrand, Tool.Grab, Tool.PushOut, Tool.PullIn, Tool.SmoothShape, Tool.Relax }),
        ("How it moves", new[] { Tool.Smooth, Tool.Stiffen, Tool.Loosen, Tool.Paint, Tool.Group }),
    };

    /// <summary>The brushes this piece can use, by what they're for.</summary>
    static IEnumerable<(string title, List<(Tool t, string label, string tip)> brushes)> BrushesFor(Session s, bool hair) =>
        (hair ? ForHair : ForClothes).Select(x => (x.title, x.tools.Where(t => t != Tool.Group || (s.BonesOn && s.Bones.OnHeld && !s.HeldIsShort))
                                                                   .Select(t => Brushes.First(b => b.t == t)).ToList()));

    public bool BrushPicked => Using is not (Tool.Gizmo or Tool.Bones);

    void PickBrush(Tool t)
    {
        Using = t;
        if (t == Tool.Group) Mode = ViewMode.HairGroups;
        else if (Mode == ViewMode.BodyPhysics) Mode = ViewMode.Place;         // that one leaves the piece out: nothing to brush
    }

    /// <summary>0.2.20: the brushes in the main window (Edits tab). Picking one opens the body view, where it's used.</summary>
    public void BrushPanel(Session s)
    {
        bool hair = s.IsHair;
        foreach (var (title, brushes) in BrushesFor(s, hair))
        {
            ImGui.TextDisabled(title);
            int at = brushes.FindIndex(b => b.t == Using);
            if (Theme.Segmented("eb" + title, brushes.Select(b => b.label).ToArray(), ref at, brushes.Select(b => b.tip).ToArray()))
            {
                PickBrush(brushes[at].t);
                _p.ViewWindow.Show();
            }
        }
        ImGui.Spacing();
        if (!BrushPicked) { Theme.Wrapped("Pick a brush, then use it on the piece in the body view.", Theme.Muted); return; }
        if (ToolWhat.TryGetValue(Using, out var what)) Theme.Wrapped("In the body view: " + char.ToLowerInvariant(what[0]) + what[1..], Theme.Cream);
        if (Using == Tool.FixClip) FixAll(s);
        if (_p.Body == null && ((Using is Tool.FixClip && !s.OwnSkin && s.Refit == null) || (Using == Tool.MatchSkin && MatchFrom is "" or Follow.Body))) Theme.Wrapped("This brush needs your body: load it on the My body tab.", Theme.Peach);
        BrushSettings(s, hair, 300);
        if (Theme.SoftButton(Ico.Close, "Put the brush down")) Using = Tool.Gizmo;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Back to the gizmo: clicking in the body view picks a part again.");
        if (!_p.ViewWindow.IsOpen)
        {
            Theme.Flow(Theme.ButtonWidth("Open body view"));
            if (Theme.SoftButton(Ico.Eye, "Open body view##ebv")) _p.ViewWindow.Show();
        }
    }

    static readonly (HairGroup g, string label, string tip)[] GroupChoices =
    {
        (HairGroup.Front, "In front", "Hangs down the front: held by the side hair bones (pink)."),
        (HairGroup.Back, "Behind", "Hangs down the back: held by the game's back hair bones (blue)."),
        (HairGroup.AsMade, "As made", "Keeps the weights it was made with (white). Good for bangs and short hair."),
        (HairGroup.Head, "On the head", "Doesn't swing at all (yellow). Good for clips and the hair on your scalp."),
    };

    static readonly Dictionary<Tool, string> ToolWhat = new()
    {
        [Tool.Gizmo] = "Drag the arrows to move, the rings to turn, the boxes to size the picked part (yellow) - or the whole piece.",
        [Tool.Bones] = "Drag a dot to move a bone. Click a lock's line to pick that lock.",
        [Tool.Grab] = "Drag a spot: the cloth around it follows, softly.",
        [Tool.MoveStrand] = "Drag a strand: all of it moves, its root stays on the scalp.",
        [Tool.Cut] = "Click a strand to take it away (Mashup). Fade or hide the other parts to reach the one you want.",
        [Tool.Select] = "Click strands to select them (pink), then Make it a part - then move, size or brush just that.",
        [Tool.Pieces] = "Click a loose piece to pick it, Shift-click to add more; then drag the arrows, rings or boxes to move, turn or size them.",
        [Tool.PushOut] = "Click or hold where the body pokes through: the cloth moves straight away from the skin, softly at the edge.",
        [Tool.PullIn] = "Click or hold where the cloth stands off too far: it moves in toward the skin, softly at the edge.",
        [Tool.FixClip] = "Click where skin shows through: the cloth there goes just outside the skin, and the cloth around eases out.",
        [Tool.SmoothShape] = "Click or drag over bumps and ridges: the cloth's shape evens out.",
        [Tool.MatchSkin] = "Click where skin pokes through when you move: the cloth there moves with the skin under it.",
        [Tool.Smooth] = "Click where the cloth stretches or tears when you move: its weights even out with the cloth around.",
        [Tool.BlurBounce] = "Drag over a hard edge in the breasts' bounce: it fades out softly there instead.",
        [Tool.Stiffen] = "Click where the hair swings too much.",
        [Tool.Loosen] = "Click where the hair is too stiff.",
        [Tool.Group] = "Click hair to put it in the group picked below - whole strands at a time.",
        [Tool.Paint] = "Paint the hair onto one bone (pick it below) - Head paints it back onto your head.",
    };

    void Tools(Session s, int selected, bool hair)
    {
        if (hair && s.BonesOn && s.Bones.Manual)
        {
            if (ImGui.RadioButton("Bones##vt", Using == Tool.Bones)) Using = Tool.Bones;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Your hair bones: drag a dot to move a bone (hold Shift: the rest of the lock below comes too),\n" +
                                                        "click a lock's line to pick it. Add a lock (Hair / Hats tab), then click the hair where it starts.");
            ImGui.SameLine();
            if (Using == Tool.Bones)
            {
                ImGui.TextDisabled("(");
                ImGui.SameLine(0, 2);
                if (ImGui.RadioButton("Place##vbm", !PoseMode)) PoseMode = false;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Place the bones in the hair as it was made: drag a dot to move a bone.");
                ImGui.SameLine();
                if (ImGui.RadioButton("Pose##vbm", PoseMode)) PoseMode = true;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Change where the hair sits: drag a dot to move just that point of the lock (Shift: the rest below too) -\n" +
                                                            "the hair riding it is reshaped to match, and its physics swings round the new place.");
                ImGui.SameLine(0, 2);
                ImGui.TextDisabled(")");
                ImGui.SameLine();
            }
        }
        if (ImGui.RadioButton("Gizmo##vt", Using == Tool.Gizmo)) Using = Tool.Gizmo;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Arrows to move, rings to turn, boxes to size the picked part (or the whole piece) right in the picture.");
        if (Using == Tool.Gizmo)
            foreach (var (op, label) in new[] { (ImGuizmoOperation.Translate, "Move"), (ImGuizmoOperation.Rotate, "Turn"), (ImGuizmoOperation.Scale, "Size") })
            {
                ImGui.SameLine();
                if (ImGui.RadioButton(label + "##vgo", Op == op)) Op = op;
            }
        if (Using == Tool.Gizmo) { ImGui.SameLine(); _p.Main.MoveUndoButtons(s, "vgu"); }
        int k = 0;
        foreach (var (t, label, tip) in BrushesFor(s, hair).SelectMany(x => x.brushes))
        {
            if (k++ % 3 != 0) ImGui.SameLine();
            if (ImGui.RadioButton(label + "##vb", Using == t)) PickBrush(t);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        }
        // 0.2.4: what the picked tool does, in a line (not only on hover)
        if (ToolWhat.TryGetValue(Using, out var what)) Theme.Wrapped(what, Theme.Muted);
        if (BrushPicked) BrushSettings(s, hair, W - 110);
    }

    /// <summary>The picked brush's own settings, and Undo.</summary>
    /// <summary>0.2.65: where Match skin copies from: "" = your body, else a Weights from choice (a piece you wear, this
    /// piece as made, one of its parts).</summary>
    public string MatchFrom = "";

    void MatchFromPicker(Session s, float width)
    {
        var d = _p.Donors;
        string Label(string k) => k switch
        {
            "" or Follow.Body => "Your body (My body tab)",
            Follow.Piece => $"{s.Item?.Label ?? "This piece"} (as the mod made it)",
            _ when Follow.PartOf(k) >= 0 => $"Part {Follow.PartOf(k) + 1} of this piece",
            _ => d.Models.TryGetValue(k, out var dm) ? dm.Label : k + " (not on your character)",
        };
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("Copy from##vmf", Label(MatchFrom)))
        {
            if (d.When == DateTime.MinValue && !d.Loading) d.Load();
            var keys = new List<string> { "" };
            foreach (var (kind, _, _) in DonorSet.Kinds)
                foreach (var mk in d.Models.Keys.Where(x => x.Split('#')[0] == kind && DonorSet.IsGear(x)).OrderBy(x => x)) keys.Add(mk);
            if (s.IsGear) keys.Add(Follow.Piece);
            if (s.Model != null) { int np = s.Model.LodMeshes(0).Count(); for (int pn = 0; pn < np; pn++) keys.Add($"part:{pn}"); }
            foreach (var k in keys)
                if (ImGui.Selectable(Label(k) + "##vmf" + k, MatchFrom == k)) MatchFrom = k;
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("What the cloth under the brush takes its weights from: your body's skin, or another piece -\n" +
                                                    "socks from the shoe under them, a strap from the top it sits on.");
    }

    void BrushSettings(Session s, bool hair, float width)
    {
        if (Using == Tool.Pieces)
        {
            Loose.Tick(); PiecesPanel.Draw(Loose, width, width == 300 ? "e" : "v"); if (_p.World.BrushStatus.Length > 0) Theme.Wrapped(_p.World.BrushStatus, Theme.Muted);
            var held = LockedOf(s); if (held.Count > 0) { ImGui.TextDisabled($"Locked: part {string.Join(", ", held.OrderBy(x => x).Select(x => x + 1))}"); ImGui.SameLine(); if (ImGui.SmallButton("Unlock all##ppul")) held.Clear(); }
            return;
        }
        if (Using == Tool.Paint && hair) PaintPicker(s);
        if (Using == Tool.MatchSkin && !hair) MatchFromPicker(s, width);
        if (Using == Tool.Group)
            foreach (var (g, gl, gt) in GroupChoices)
            {
                if (g != HairGroup.Front) ImGui.SameLine();
                if (ImGui.RadioButton(gl + "##vbg", BrushGroup == g)) BrushGroup = g;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(gt);
            }
        ImGui.SetNextItemWidth(width);
        Theme.SliderFloat("Size (cm)##vbs", ref BrushCm, 0.1f, 15f, BrushCm < 1f ? "%.2f" : "%.1f");
        if (Using != Tool.Group)                // a strand is in a group or it isn't
        {
            ImGui.SetNextItemWidth(width);
            float st = BrushStrength * 100;
            if (Theme.SliderFloat("Strength##vbt", ref st, 5, 100, "%.0f%%")) BrushStrength = st / 100;
        }
        if (Using is Tool.Grab or Tool.MoveStrand or Tool.PushOut or Tool.PullIn or Tool.SmoothShape or Tool.FixClip or Tool.Relax or Tool.Bridge)
        {
            ImGui.SetNextItemWidth(width);
            Theme.SliderFloat("Limit (mm)##vbl", ref BrushLimitMm, 0f, 30f, BrushLimitMm <= 0 ? "no limit" : "%.1f");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("The furthest the brushes may take any point from where it was (all strokes together): painting stops\nthere, so a heavy hand can't wreck it. Raise it for a bigger change. 0 = no limit.");
        }
        if (Using is not (Tool.Group or Tool.Select or Tool.Cut))
        {
            ImGui.TextUnformatted("Edge:");
            foreach (var (k, lab, tip) in new[] { (3, "Softer", "Blends out gently past the ring (the faint outer ring): no crease where the moved\ncloth meets the rest. Best for Grab."),
                                                  (0, "Soft", "Strongest in the middle, fading smoothly to the ring."),
                                                  (1, "Even", "Full strength across the brush, a quick fade at the rim."),
                                                  (2, "Point", "Strong only in the middle: for small fixes.") })
            {
                ImGui.SameLine();
                if (ImGui.RadioButton(lab + "##vbe" + k, BrushEdge == k)) BrushEdge = k;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
            }
        }
        ImGui.TextDisabled("Over the picture: [ ] (Shift: finer) or Shift+wheel = size, Ctrl+wheel = strength, Ctrl+Z / Ctrl+Y = undo / redo.");
        if (Using == Tool.BlurBounce)
        {
            ImGui.SetNextItemWidth(width);
            Theme.SliderFloat("Softness (cm)##vbb", ref BlurCm, 1f, 8f, "%.1f");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("How far the bounce is spread: wider = a softer, longer fade.\nOn a top with big triangles, go wider than the triangles.");
        }
        if (Using == Tool.FixClip)
        {
            ImGui.SetNextItemWidth(width);
            Theme.SliderFloat("Soft edge (cm)##vbsoft", ref SoftCm, 0.3f, 8f, "%.1f");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("How far the cloth around a clipping spot eases out: wider = a gentler slope.\nSmall: only the cloth right at the spot moves.");
        }
        if (Using == Tool.Select)
        {
            Theme.Check((s.IsHair ? "Whole strand" : "Whole piece") + "##vbsw", ref SelectWhole);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("On: a click selects everything joined to the spot under the mouse (like Blender's L). Off: what's inside the brush.");
            ImGui.SameLine();
            Theme.Check("Mirror left/right##vbsm", ref BrushMirror);
            int nsel = s.SelectedCount;
            if (nsel > 0)
            {
                if (Theme.SoftButton(Ico.Move, $"Move the selection ({nsel:N0} triangles)##vbsmk")) { s.MakeSelectedAPart(); Using = Tool.Gizmo; }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("What's selected becomes a part of its own and the gizmo picks it up: move, turn and size it here or on\n" +
                                                            "your character (or with the Edits tab), and brush it with Only the picked part. Put back joins it again.");
                ImGui.SameLine(); if (ImGui.SmallButton("Clear##vbscl")) s.ClearSelection();
            }
            else ImGui.TextDisabled("Nothing selected yet.");
            if (s.SelectNote.Length > 0) Theme.Wrapped(s.SelectNote, Theme.Peach);
            int pk = 0;
            foreach (var a in s.PickedParts.ToList())
            {
                ImGui.TextDisabled(a.Name);
                if (a.Part >= 0) { ImGui.SameLine(); if (ImGui.SmallButton($"Pick it##vbpp{pk}")) { s.PickNext = a.Part; Using = Tool.Gizmo; } }
                ImGui.SameLine(); if (ImGui.SmallButton($"Put back##vbpb{pk}")) s.PutPickedBack(a);
                pk++;
            }
            return;
        }
        if (Using == Tool.Cut)
        {
            Theme.Check("Whole strand##vbcw", ref CutWhole);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("On: a click takes the whole strand under the mouse. Off: only what's inside the brush.");
            ImGui.SameLine();
            Theme.Check("Mirror left/right##vbcm", ref BrushMirror);
            int nc = s.MashCuts.Count;
            if (nc > 0) { ImGui.SameLine(); if (ImGui.SmallButton("Undo##vbcu")) s.UndoCut(); }
            if (s.CutRedoCount > 0) { ImGui.SameLine(); if (ImGui.SmallButton("Redo##vbcr")) s.RedoCut(); }
            if (nc > 0) { ImGui.SameLine(); if (ImGui.SmallButton($"Clear {nc}##vbcc")) s.ClearCuts(); }
            return;
        }
        if (WorksOnMe)
        {
            ImGui.TextDisabled(_p.World.BrushStatus.Length > 0 ? _p.World.BrushStatus : "Brush here or straight on your character in the game.");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("This brush works on the picture here and on your character in the game: the brush glows on the cloth\n" +
                                                        "under the mouse. Hold Alt and the mouse goes to the game (drag turns the camera, wheel zooms).\n" +
                                                        "Pick Gizmo to stop brushing. Needs Live preview.\n" +
                                                        "Shift-click a part to lock it: it fades, clicks go through it and brushes leave it alone.");
            var lockedNow = LockedOf(s);
            if (lockedNow.Count > 0)
            {
                ImGui.TextDisabled($"Locked: part {string.Join(", ", lockedNow.OrderBy(x => x).Select(x => x + 1))}");
                ImGui.SameLine();
                if (ImGui.SmallButton("Unlock all##vbunl")) { lockedNow.Clear(); _note = ""; }
            }
        }
        Theme.Check("Only the picked part##vbp", ref BrushPartOnly);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Brush only the part picked in Which part (yellow in Piece: placing), so a strap or a layer under it isn't touched.");
        ImGui.SameLine();
        Theme.Check("Mirror left/right##vbm", ref BrushMirror);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Every stroke also goes on the other side, mirrored (both legs, both arms).");
        int n = s.Edit.Strokes.Count;
        if (n > 0)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Undo##vbu")) UndoStroke(s);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Takes the last stroke back (Ctrl+Z over the picture).");
        }
        if (RedoOf(s).Count > 0)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Redo##vbr")) RedoStroke(s);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Puts back the stroke Undo took (Ctrl+Y or Ctrl+Shift+Z over the picture).");
        }
        if (n > 0)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton($"Clear {n}##vbc"))
            {
                s.KeepCopy($"before Clear {n} strokes");
                _cleared = s.Edit.Strokes.ToList(); _clearedFor = s.Item?.FullPath ?? "";
                s.Edit.Strokes.Clear(); s.Changed();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Takes every stroke away. A copy is kept first: Bring them back right after, or\nProjects > earlier copies.");
        }
        // 0.2.51: a Clear by accident - straight back
        if (_cleared != null && _clearedFor == (s.Item?.FullPath ?? "") && s.Edit.Strokes.Count == 0)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton($"Bring back {_cleared.Count}##vbbb")) { s.Edit.Strokes.AddRange(_cleared); _cleared = null; s.Changed(); }
        }
    }

    // 0.2.74: parts locked with Shift-click (per piece): faded, clicks go through them, brushes leave them alone
    static readonly HashSet<int> _locked = new();
    static string _lockedFor = "";
    public static HashSet<int> LockedOf(Session s)
    {
        var who = s.Item?.FullPath ?? "";
        if (who != _lockedFor) { _locked.Clear(); _lockedFor = who; }
        return _locked;
    }
    /// <summary>Shift-click on a part: locks it, or unlocks it.</summary>
    public static void ToggleLock(Session s, int part)
    {
        var l = LockedOf(s);
        if (!l.Remove(part)) l.Add(part);
    }

    // 0.2.72: strokes taken back, for Redo (per piece; a new stroke empties it)
    static readonly List<List<Stroke>> _redo = new();
    static string _redoFor = "";
    static List<List<Stroke>> RedoOf(Session s)
    {
        var who = s.Item?.FullPath ?? "";
        if (who != _redoFor) { _redo.Clear(); _redoFor = who; }
        return _redo;
    }

    static void UndoStroke(Session s)
    {
        int n = s.Edit.Strokes.Count;
        if (n == 0) return;
        var back = new List<Stroke>();
        bool pair = s.Edit.Strokes[n - 1].Mirrored;
        back.Insert(0, s.Edit.Strokes[n - 1]); s.Edit.Strokes.RemoveAt(n - 1);
        if (pair && s.Edit.Strokes.Count > 0) { back.Insert(0, s.Edit.Strokes[^1]); s.Edit.Strokes.RemoveAt(s.Edit.Strokes.Count - 1); }
        RedoOf(s).Add(back);
        s.Changed();
    }

    static void RedoStroke(Session s)
    {
        var r = RedoOf(s);
        if (r.Count == 0) return;
        s.Edit.Strokes.AddRange(r[^1]); r.RemoveAt(r.Count - 1);
        s.Changed();
    }

    /// <summary>A new stroke: what was taken back can't come back any more (as in any editor).</summary>
    static void NewStroke(Session s) => RedoOf(s).Clear();

    /// <summary>0.2.47: lights up the points a brush at point i will touch - brightest in the middle, fading to the rim,
    /// as strong as the brush's edge makes them; only points you can see (the picture's own spot there is in the brush).</summary>
    void Glow(ImDrawListPtr dl, Vector2 min, PieceView pv, Vector3 c, float r, int part, uint rgb, int edge)
    {
        var fr = _frame!;
        float r2 = r * r;
        int fw = fr.W, fh = fr.H, drawn = 0;
        bool pick = _pick.Length == fw * fh;
        for (int j = 0; j < pv.P.Count && drawn < 8000; j++)
        {
            if (part >= 0 && pv.Where[j].part != part) continue;
            if (_locked.Count > 0 && _locked.Contains(pv.Where[j].part)) continue;
            float d2 = Vector3.DistanceSquared(pv.P[j], c);
            if (d2 >= r2) continue;
            var sp = fr.ToScreen(pv.P[j]);
            int px = (int)sp.X, py = (int)sp.Y;
            if (px < 0 || py < 0 || px >= fw || py >= fh) continue;
            if (pick)
            {
                int id = _pick[py * fw + px], k = -2 - id;
                if (id > -2 || k >= pv.P.Count || Vector3.DistanceSquared(pv.P[k], c) > r2 * 1.4f) continue;
            }
            float f = Stroke.Fall(d2 / r2, edge);
            if (f < 0.03f) continue;
            uint a = (uint)(50 + 205 * f);
            var at = min + sp;
            dl.AddRectFilled(at - new Vector2(1.5f), at + new Vector2(1.5f), (a << 24) | rgb);
            drawn++;
        }
    }

    /// <summary>The bend from the piece's own shape into the picture's (identity when they're the same).</summary>
    Matrix4x4 PieceToView(bool charSpace, int i)
    {
        var pv = _piece;
        // 0.2.15: drawn pulled apart - the stroke goes where the hair really is
        var apart = pv?.Apart is { } ap && i >= 0 && i < ap.Length ? Matrix4x4.CreateTranslation(ap[i]) : Matrix4x4.Identity;
        return BendToView(charSpace, i) * apart;
    }

    Matrix4x4 BendToView(bool charSpace, int i)
    {
        if (!charSpace) return Matrix4x4.Identity;
        var chain = _p.Donors.Chain(_p.Session.Item?.Race ?? "", _p.Donors.CharRace);
        var pv = _piece;
        if (chain == null || pv == null || i < 0 || i >= pv.W.Count) return Matrix4x4.Identity;
        var bone = pv.W[i].Count > 0 ? pv.W[i].OrderByDescending(kv => kv.Value).First().Key : "j_kao";
        return chain.TryGetValue(bone, out var a) || chain.TryGetValue("j_kao", out a) ? a.ToMatrix() : Matrix4x4.Identity;
    }

    /// <summary>A part of the piece the shape brushes leave alone (BodySurface.StaysPut).</summary>
    static bool SkinPart(Session s, int part)
    {
        if (s.Model is not { } m || part < 0) return false;
        int mi = m.LodMeshes(0).Skip(part).DefaultIfEmpty(-1).First();
        if (mi < 0 || m.Meshes[mi].MaterialIndex >= m.MaterialNames.Count) return false;
        return BodySurface.StaysPut(m, mi);
    }

    void Brush(Vector2 min, bool over, int selected, bool charSpace)
    {
        var s = _p.Session;
        var fr = _frame!;
        var mouse = ImGui.GetMousePos();
        var dl = ImGui.GetWindowDrawList();
        float rpx = BrushCm / 100f * fr.PxPerM;     // (worked out again after the size keys)
        // a grab in progress follows the mouse until the button comes up
        if (_grab != null)
        {
            var d = fr.FromScreenDelta(mouse - _grabFrom);
            _grab.Delta = Vector3.TransformNormal(d, _grabUndo);
            if (_grabMirror != null) _grabMirror.Delta = new Vector3(-_grab.Delta.X, _grab.Delta.Y, _grab.Delta.Z);
            dl.AddCircle(_grabFrom, rpx, 0xFF40C0FF, 40, 1.5f);
            dl.AddLine(_grabFrom, mouse, 0xFF40C0FF, 2f);
            if (ImGui.IsMouseDragging(ImGuiMouseButton.Left)) s.Changed();
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) { _grab = _grabMirror = null; s.Changed(); }
            return;
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _stamping = false;
        if (!over) return;
        if (Using == Tool.Paint && s.WorkRig is { } drig && DotUnder(min, drig) is { } dot)
        {
            ImGui.SetTooltip(MainWindow.Short(dot) + " - click to paint on it");
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { PaintBone = dot; _note = ""; }
            return;
        }
        // the spot under the mouse, on the piece
        var rel = mouse - min;
        int x = (int)rel.X, y = (int)rel.Y;
        int fw = fr.W, fh = fr.H;
        int id = x >= 0 && y >= 0 && x < fw && y < fh && _pick.Length == fw * fh ? _pick[y * fw + x] : -1;
        var pv = _piece;
        int i = -2 - id;
        bool onPiece = id <= -2 && pv != null && i < pv.P.Count;
        // 0.2.47: quick keys over the picture (0.2.72: the window takes the keyboard while the mouse is over the picture - the
        // game kept "[" and "]" otherwise)
        if (!ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && !ImGui.IsAnyItemActive()) ImGui.SetWindowFocus();
        float stepK = ImGui.GetIO().KeyShift ? 1.03f : 1.15f;      // 0.2.73: Shift for fine steps
        if (ImGui.IsKeyPressed(ImGuiKey.LeftBracket)) BrushCm = Math.Clamp(BrushCm / stepK, 0.1f, 15f);
        if (ImGui.IsKeyPressed(ImGuiKey.RightBracket)) BrushCm = Math.Clamp(BrushCm * stepK, 0.1f, 15f);
        var io = ImGui.GetIO();
        bool redoKey = io.KeyCtrl && (ImGui.IsKeyPressed(ImGuiKey.Y) || (io.KeyShift && ImGui.IsKeyPressed(ImGuiKey.Z)));
        if (redoKey) { if (Using == Tool.Cut) s.RedoCut(); else RedoStroke(s); }
        else if (io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.Z)) { if (Using == Tool.Cut) s.UndoCut(); else UndoStroke(s); }
        rpx = BrushCm / 100f * fr.PxPerM;
        dl.AddCircle(mouse, rpx, onPiece ? 0xFF40C0FFu : 0x8080808Fu, 40, 1.5f);
        if (!onPiece || pv == null) { ImGui.SetTooltip("Brush on the piece"); return; }
        var at = pv.P[i];
        // 0.2.74: Shift-click (brushes that don't use Shift) locks / unlocks the part under the mouse
        if (WorksOnMe && Using != Tool.Select && io.KeyShift && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            ToggleLock(s, pv.Where[i].part);
            _note = LockedOf(s).Count == 0 ? "" : $"Locked: part {string.Join(", ", LockedOf(s).OrderBy(x => x).Select(x => x + 1))} (Shift-click again to unlock).";
            return;
        }
        // 0.2.47: what it will touch, lit up (and the other side's spot with Mirror on); whole-strand picks show the ring only
        bool strandPick = (Using == Tool.Select && SelectWhole) || (Using == Tool.Cut && CutWhole) ;
        if (!strandPick)
        {
            int gp = BrushPartOnly ? (selected >= 0 ? selected : pv!.Where[i].part) : -1;
            uint rgb = Using switch { Tool.Cut => 0x4040FFu, Tool.Select => 0xFF80FFu, Tool.PullIn => 0xFFA040u, _ => 0x40A0FFu };
            int edge = Using is Tool.Select or Tool.Cut ? 1 : BrushEdge;
            float r = BrushCm / 100f;
            if (edge == 3) { r *= Stroke.SofterReach; dl.AddCircle(mouse, rpx * Stroke.SofterReach, 0x5040C0FFu, 48, 1f); }
            Glow(dl, min, pv!, at, r, gp, rgb, edge);
            if (BrushMirror && MathF.Abs(at.X) > r * 0.25f)
            {
                var mc = new Vector3(-at.X, at.Y, at.Z);
                Glow(dl, min, pv, mc, r, gp, rgb, edge);
                var ms = min + fr.ToScreen(mc);
                dl.AddCircle(ms, rpx, 0x9040C0FFu, 40, 1.2f);
            }
        }
        // 0.2.14: the shape brushes never move skin; over skin they still move the cloth around it
        if (Using is Tool.Grab or Tool.MoveStrand or Tool.PushOut or Tool.PullIn or Tool.FixClip or Tool.SmoothShape or Tool.Relax or Tool.Bridge && SkinPart(s, pv!.Where[i].part))
            ImGui.SetTooltip("That's skin: it stays put. Only the clothes under the brush move.");
        var toView = PieceToView(charSpace, i);
        Matrix4x4.Invert(toView, out var toPiece);
        var center = Vector3.Transform(at, toPiece);
        int part = BrushPartOnly ? (selected >= 0 ? selected : pv.Where[i].part) : -1;
        var stroke = new Stroke { Center = center, Radius = BrushCm / 100f, Strength = BrushStrength, Part = part, Edge = BrushEdge, Limit = BrushLimitMm / 1000f, Skip = SkipNow() };
        bool click = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        if (Using == Tool.Paint && click && s.WorkRig is { } prig)
        {
            // a bone's dot, or Ctrl+click on the hair (the bone it rides most): that's the bone to paint on
            string? pick = ImGui.GetIO().KeyCtrl ? MostOn(pv.W[i], prig) : null;
            if (pick != null) { PaintBone = pick; _note = ""; return; }
        }
        if (Using == Tool.Select)
        {
            bool off = ImGui.GetIO().KeyShift;
            ImGui.SetTooltip(off ? "Shift+click: take this off the selection" : SelectWhole ? "Click: select this strand" : "Click: select what's inside the brush");
            if (click && !s.MergeBusy)
            {
                var (sp, sv) = pv.Where[i];
                s.SelectAt(sp, sv, SelectWhole ? 0f : BrushCm / 100f, off);
                if (BrushMirror)
                {
                    // the point nearest the mirrored spot, on any part
                    var want = new Vector3(-pv.P[i].X, pv.P[i].Y, pv.P[i].Z);
                    int best = -1; float bd = 0.0004f;
                    for (int j = 0; j < pv.P.Count; j++) { float d = Vector3.DistanceSquared(pv.P[j], want); if (d < bd) { bd = d; best = j; } }
                    if (best >= 0 && best != i) { var (mp, mv) = pv.Where[best]; s.SelectAt(mp, mv, SelectWhole ? 0f : BrushCm / 100f, off); }
                }
            }
            return;
        }
        if (Using == Tool.Cut)
        {
            ImGui.SetTooltip(CutWhole ? "Click: take this strand away" : "Click: take away what's inside the brush");
            if (click && !s.MergeBusy) s.AddCut(new HairMashup.CutMark(center, BrushCm / 100f, CutWhole), BrushMirror);
            return;
        }
        if (Using is Tool.Grab or Tool.MoveStrand)
        {
            if (click)
            {
                stroke.Kind = Using == Tool.MoveStrand ? StrokeKind.Strand : StrokeKind.Grab;
                _grab = stroke; _grabFrom = mouse; _grabUndo = toPiece;
                NewStroke(s);
                s.Edit.Strokes.Add(stroke);
                _grabMirror = BrushMirror ? stroke.MirroredCopy() : null;
                if (_grabMirror != null) s.Edit.Strokes.Add(_grabMirror);
            }
            return;
        }
        // stamping brushes: a click stamps once; holding and dragging stamps every half brush; Pull out / in held still
        // keep pulling (a stamp every fifth of a second)
        bool down = _stamping && ImGui.IsMouseDown(ImGuiMouseButton.Left);
        bool stamp = click || (down && (mouse - _lastStamp).Length() > Math.Max(4f, rpx * 0.5f))
                     || (down && Using is Tool.PushOut or Tool.PullIn && (DateTime.Now - _lastStampAt).TotalSeconds >= 0.2);
        if (!stamp) return;
        _stamping = true; _lastStamp = mouse; _lastStampAt = DateTime.Now;
        Stamp(s, stroke);
    }

    /// <summary>0.2.73: the brushes that work on your character in the game too (the ones that stamp or drag at a spot).</summary>
    public bool WorksOnMe => Using is Tool.Grab or Tool.MoveStrand or Tool.PushOut or Tool.PullIn or Tool.FixClip or Tool.SmoothShape
                                   or Tool.MatchSkin or Tool.Smooth or Tool.BlurBounce or Tool.Stiffen or Tool.Loosen or Tool.Select
                                   or Tool.Relax or Tool.Bridge;

    /// <summary>0.2.73: a stroke at a spot on the piece (its own space), with the brush as set.</summary>
    public Stroke StrokeAt(Vector3 center, int hitPart, int selected) =>
        new() { Center = center, Radius = BrushCm / 100f, Strength = BrushStrength, Part = BrushPartOnly ? (selected >= 0 ? selected : hitPart) : -1, Edge = BrushEdge,
                Limit = BrushLimitMm / 1000f, Skip = SkipNow() };

    /// <summary>The locked parts, for a new stroke (null when none).</summary>
    int[]? SkipNow() => _locked.Count == 0 ? null : _locked.OrderBy(x => x).ToArray();

    /// <summary>0.2.73: starts a Grab / Move strand drag (and its mirror); the caller sets Delta as the mouse moves.</summary>
    public (Stroke main, Stroke? mirror) BeginGrab(Session s, Stroke stroke)
    {
        stroke.Kind = Using == Tool.MoveStrand ? StrokeKind.Strand : StrokeKind.Grab;
        NewStroke(s);
        s.Edit.Strokes.Add(stroke);
        var m = BrushMirror ? stroke.MirroredCopy() : null;
        if (m != null) s.Edit.Strokes.Add(m);
        return (stroke, m);
    }

    /// <summary>One stamp of the brush in use (Push / Pull, Fix clipping, Smooth, weights...).</summary>
    public void Stamp(Session s, Stroke stroke)
    {
        switch (Using)
        {
            case Tool.PushOut: stroke.Kind = StrokeKind.Push; stroke.Amount = Math.Clamp(BrushCm * 0.0015f, 0.001f, 0.005f); break;
            case Tool.PullIn: stroke.Kind = StrokeKind.Push; stroke.Amount = -Math.Clamp(BrushCm * 0.0015f, 0.001f, 0.005f); break;
            case Tool.FixClip: stroke.Kind = StrokeKind.FixClip; stroke.Amount = 0.0015f; stroke.Soft = SoftCm / 100f; break;
            case Tool.SmoothShape: stroke.Kind = StrokeKind.SmoothShape; stroke.Fair = true; break;
            case Tool.Relax: stroke.Kind = StrokeKind.Relax; break;
            case Tool.Bridge: stroke.Kind = StrokeKind.Bridge; break;
            case Tool.MatchSkin: stroke.Kind = StrokeKind.CopySkin; stroke.Against = MatchFrom; break;
            case Tool.Smooth: stroke.Kind = StrokeKind.Smooth; break;
            case Tool.BlurBounce: stroke.Kind = StrokeKind.BlurBounce; stroke.Amount = BlurCm / 100f; break;
            case Tool.Stiffen: stroke.Kind = StrokeKind.Stiffen; break;
            case Tool.Loosen: stroke.Kind = StrokeKind.Loosen; break;
            case Tool.Group: stroke.Kind = StrokeKind.Group; stroke.Group = BrushGroup; break;
            case Tool.Paint: stroke.Kind = StrokeKind.Paint; stroke.Bone = PaintBone; break;
        }
        if (stroke.Kind is StrokeKind.Stiffen or StrokeKind.Loosen or StrokeKind.Paint && s.Rig == null) { _note = "Stiffen, Loosen and Paint need your hair bones (Hair/Hats tab: Read my hair bones)."; return; }
        if (stroke.Kind == StrokeKind.Paint && PaintBone.Length == 0) { _note = "Pick the bone to paint on first (under the brushes)."; return; }
        if (_p.Body == null && (stroke.Kind == StrokeKind.CopySkin || (stroke.Kind == StrokeKind.FixClip && !s.OwnSkin && s.Refit == null))) { _note = "Fix clipping and Match skin need a body (My body tab)."; return; }
        NewStroke(s);
        s.Edit.Strokes.Add(stroke);
        if (BrushMirror && stroke.MirroredCopy() is { } other) s.Edit.Strokes.Add(other);
        s.Changed();
    }

    /// <summary>0.2.77: Fix clipping on the whole piece at once - one dab as big as the piece, so Undo and Limit work on it too.</summary>
    void FixAll(Session s)
    {
        if (Theme.SoftButton(Ico.Wand, "Fix all clipping##fixall"))
        {
            NewStroke(s);
            s.Edit.Strokes.Add(new Stroke { Kind = StrokeKind.FixClip, Center = Vector3.Zero, Radius = 10f, Strength = 1f, Part = -1, Amount = 0.0015f, Soft = SoftCm / 100f, Limit = BrushLimitMm / 1000f, Skip = SkipNow() });
            s.Changed();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Every spot on the whole piece where skin shows through: the cloth goes just over it and the cloth around eases out.\nLocked parts stay put. Undo takes it back.");
    }

    // ------------------------------------------------------------------ painting weights (0.1.25)
    /// <summary>The bone to paint on: the bones the hair can ride, and the head.</summary>
    void PaintPicker(Session s)
    {
        var rig = s.WorkRig;
        if (rig == null) { ImGui.TextDisabled("Read your hair bones first (Hair / Hats tab)."); return; }
        var names = rig.Moving().Select(b => b.Name).Where(n => n != "j_kao").ToList();
        if (PaintBone.Length > 0 && PaintBone != "j_kao" && !names.Contains(PaintBone)) PaintBone = "";
        if (PaintBone.Length == 0 && names.Count > 0) PaintBone = names[0];
        string Label(string n) => n == "j_kao" ? "Head (stiff)" : MainWindow.Short(n);
        ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
        if (ImGui.BeginCombo("Paint on##vpb", PaintBone.Length > 0 ? Label(PaintBone) : "(no hair bones)"))
        {
            foreach (var n in names.Append("j_kao"))
                if (ImGui.Selectable(Label(n) + "##vpb" + n, n == PaintBone)) PaintBone = n;
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("The bone the brush paints the hair onto (blue in the picture; Hair: sway shows how much rides it).\n" +
                                                    "Click a bone's dot, or Ctrl+click the hair to pick the bone it rides most.");
        if (!(s.Edit.Whole.Source == HairSource.Fresh || s.BonesOn))
        {
            ImGui.SameLine();
            ImGui.TextDisabled("(paints on the hair's weights as they are)");
        }
    }

    /// <summary>The bone a point rides most (of the ones that move), else null.</summary>
    static string? MostOn(Dictionary<string, float> w, HairRig rig)
    {
        var moving = rig.Moving().Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        return w.Where(kv => moving.Contains(kv.Key) && kv.Value > 0.05f).OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault();
    }

    /// <summary>The bone whose dot is under the mouse (within 7 px), else null.</summary>
    string? DotUnder(Vector2 min, HairRig rig)
    {
        if (_frame == null) return null;
        var mouse = ImGui.GetMousePos();
        string? best = null;
        float bd = 7f * 7f;
        foreach (var b in rig.Moving())
        {
            float d = (min + _frame.ToScreen(b.Head) - mouse).LengthSquared();
            if (d < bd) { bd = d; best = b.Name; }
        }
        return best;
    }

    /// <summary>The bones the hair can ride, as lines from each to the next and a dot each (picked: blue, named).</summary>
    void DrawRigBones(ImDrawListPtr dl, Vector2 min, HairRig rig, string picked)
    {
        if (_frame == null) return;
        var bones = rig.Moving();
        var set = bones.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var b in bones)
        {
            var a = min + _frame.ToScreen(b.Head);
            if (set.Contains(b.Parent) && rig.Bones.TryGetValue(b.Parent, out var pb))
                dl.AddLine(min + _frame.ToScreen(pb.Head), a, 0xE040E0FFu, 2f);
            else if (rig.Bones.TryGetValue("j_kao", out var kb) && b.Parent == "j_kao")
                dl.AddLine(min + _frame.ToScreen(kb.Head), a, 0x6040E0FFu, 1f);
        }
        foreach (var b in bones)
        {
            var a = min + _frame.ToScreen(b.Head);
            bool on = b.Name == picked;
            dl.AddCircleFilled(a, on ? 5.5f : 3.5f, on ? 0xFFFFD060u : 0xFF40E0FFu);
            if (on) dl.AddText(a + new Vector2(7, -16), 0xFFFFD060u, MainWindow.Short(b.Name));
        }
    }

    // ------------------------------------------------------------------ gizmo
    bool Gizmo(Vector2 min, int selected, bool charSpace)
    {
        var s = _p.Session;
        if (s.Item == null || s.Model == null || _frame == null) return false;
        (_pivots, _wholePivot) = s.Pivots();
        // 0.2.90: several parts ticked: the gizmo sits in their middle and moves them as one
        var group = s.Together(_p.Main.TickedParts);
        MeshEdit e;
        if (group != null) e = group.Edit;
        else if (selected < 0) e = s.Edit.Whole;
        else if (!s.Edit.Meshes.TryGetValue(selected, out e!)) { e = new MeshEdit(); s.Edit.Meshes[selected] = e; }
        var pivot = group != null ? group.Pivot : selected < 0 ? _wholePivot : _pivots.GetValueOrDefault(selected, _wholePivot);
        var local = GizmoMath.Compose(e.Move, e.Rotate, e.Scale, pivot);
        // a part rides the whole piece's edit; both are shown bent into your character's shape
        var wholeM = selected < 0 ? Matrix4x4.Identity
            : Matrix4x4.CreateTranslation(-_wholePivot) * GizmoMath.Compose(s.Edit.Whole.Move, s.Edit.Whole.Rotate, s.Edit.Whole.Scale, _wholePivot);
        var bendM = charSpace ? BendMatrix(selected) : Matrix4x4.Identity;
        var shown = local * wholeM * bendM;
        var (view, proj) = _frame.Camera();

        // its own id: the gizmo on your character in the game shares ImGuizmo with this one
        ImGuizmo.SetID(GizmoId);
        ImGuizmo.BeginFrame();
        ImGuizmo.SetDrawlist();
        ImGuizmo.SetOrthographic(true);
        ImGuizmo.AllowAxisFlip(true);
        ImGuizmo.SetGizmoSizeClipSpace(0.1f);
        ImGuizmo.SetRect(min.X, min.Y, _frame.W, _frame.H);
        var mode = Op == ImGuizmoOperation.Translate ? ImGuizmoMode.World : ImGuizmoMode.Local;
        if (ImGuizmo.Manipulate(ref view, ref proj, Op, mode, ref shown))
        {
            if (Matrix4x4.Invert(wholeM * bendM, out var undo))
            {
                var (mv, rt, sc) = GizmoMath.Decompose(shown * undo, pivot);
                s.Moves.Before(s.Edit);
                if (Op == ImGuizmoOperation.Translate) e.Move = mv;
                else if (Op == ImGuizmoOperation.Rotate) e.Rotate = rt;
                else e.Scale = Vector3.Clamp(sc, new Vector3(0.2f), new Vector3(5f));
                group?.Apply(s.Edit);
                s.Changed();
            }
        }
        return ImGuizmo.IsOver() || ImGuizmo.IsUsing();
    }

    PieceView? _bendFor; int _bendPart; string _bendBone = "j_kao";
    /// <summary>The racial deformer matrix of the bone the part mostly hangs from (identity if none).</summary>
    Matrix4x4 BendMatrix(int selected)
    {
        var s = _p.Session;
        var chain = _p.Donors.Chain(s.Item?.Race ?? "", _p.Donors.CharRace);
        if (chain == null) return Matrix4x4.Identity;
        var pv = _piece;
        // 0.2.95: worked out once for the piece as it's drawn and the picked part (it added up every point's weights on every frame)
        string bone = "j_kao";
        if (pv != null && ReferenceEquals(pv, _bendFor) && selected == _bendPart) bone = _bendBone;
        else if (pv != null)
        {
            var sum = new Dictionary<string, float>();
            for (int i = 0; i < pv.P.Count; i++)
                if (selected < 0 || pv.Where[i].part == selected)
                    foreach (var kv in pv.W[i]) sum[kv.Key] = sum.GetValueOrDefault(kv.Key) + kv.Value;
            if (sum.Count > 0) bone = sum.OrderByDescending(kv => kv.Value).First().Key;
            _bendFor = pv; _bendPart = selected; _bendBone = bone;
        }
        return chain.TryGetValue(bone, out var a) || chain.TryGetValue("j_kao", out a) ? a.ToMatrix() : Matrix4x4.Identity;
    }

    // ------------------------------------------------------------------ drawing
    void Start(object key, BodySurface body, PhysicsInfo phys, ViewMode mode, EditResult? last, bool charSpace, string pieceRace, int selected,
               ViewCam cam, int w, int h, int ss, IReadOnlySet<string>? focus = null)
    {
        _busy = true;
        var area = mode is ViewMode.Place or ViewMode.HairSway or ViewMode.HairGroups ? null : Area; bool zoom = FitPiece;
        bool apart = mode == ViewMode.HairGroups && PullApart;
        var donors = _p.Donors;
        var extras = charSpace ? donors.Models.Values.Where(m => DonorSet.IsGear(m.Kind) ? ShowClothes : m.Kind == "hair" ? ShowHair : ShowFace)
                                                     .Select(m => m.Surface).ToList() : null;
        bool drawBody = ShowBody;
        var bend = charSpace ? donors.Bender(pieceRace, donors.CharRace) : null;
        string bodyRace = _p.BodyRaces.FirstOrDefault() ?? "";
        Task.Run(() =>
        {
            try
            {
                var shownBody = charSpace && !body.Empty ? donors.BodyForView(body, bodyRace) : body;
                PieceView? piece = null;
                if (mode != ViewMode.BodyPhysics && last != null)
                {
                    lock (_skin)
                    {
                        if (!ReferenceEquals(_skinBody, shownBody)) { _skin.Clear(); _skinBody = shownBody; }
                        var pk = ((object?)shownBody, (IReadOnlySet<string>?)phys.Simulated, area, (object?)bend, apart);
                        if (!ReferenceEquals(_pieceFrom, last) || !Equals(_pieceKey, pk) || _piece == null)
                        {
                            var m = MdlFile.Read(last.Bytes);
                            _piece = PieceView.Build(m, shownBody.Empty ? null : q => SkinAt(shownBody, q), phys.Simulated, area, 0.08f, default, bend);
                            _piece.SetGroups(last.HairGroups, apart);
                            _pieceFrom = last; _pieceKey = pk;
                            var pv = _piece;
                            int near = 0, less = 0, more = 0, tear = 0, stretch = 0, wrong = 0;
                            for (int i = 0; i < pv.P.Count; i++)
                            {
                                if (!float.IsNaN(pv.Skin[i]))
                                {
                                    near++;
                                    float d = pv.Jiggle[i] - pv.Skin[i];
                                    if (d < -0.15f) less++; else if (d > 0.15f) more++;
                                }
                                if (pv.Seam[i] > 0.05f) tear++;
                                if (pv.Jump[i] > 0.3f) stretch++;
                                if (pv.WrongSide[i] > 0.05f) wrong++;
                            }
                            var st = new PieceStats(pv.P.Count, near, less, more, tear, stretch, wrong, area);
                            _p.Framework.RunOnFrameworkThread(() => { Stats = st; StatsFor = last; });
                        }
                        piece = _piece;
                    }
                }
                float[]? vals = mode == ViewMode.BodyPhysics ? WeightView.BodyPhysics(body, phys.Loaded ? phys.Areas : null, phys.Simulated, area) : null;
                if (piece != null)
                {
                    var pm = _pieceMarks; piece.Pieces = pm != null && pm.Length == piece.P.Count ? pm : null;
                    var ms = _markSnap;
                    if (ms == null) piece.Marked = null;
                    else
                    {
                        var mk = new bool[piece.P.Count];
                        for (int i = 0; i < mk.Length; i++) { var (pt, vx) = piece.Where[i]; mk[i] = ms.TryGetValue(pt, out var hs) && hs.Contains(vx); }
                        piece.Marked = mk;
                    }
                }
                var img = WeightView.Render(shownBody, vals, piece, mode, cam, w, h, out var pick, out var frame, zoom, ss, extras, selected, swayOn: focus, others: Others, drawBody: drawBody, locked: _lockSnap, ticked: _tickSnap);
                _p.Framework.RunOnFrameworkThread(() =>
                {
                    if (_gone) return;      // Tailor was switched off meanwhile: nothing would let the picture go
                    var old = _tex;
                    _tex = Plugin.Textures.CreateFromRaw(RawImageSpecification.Rgba32(w, h), img, "Tailor body view");
                    old?.Dispose();
                    _pick = pick;
                    _frame = frame;
                    _shownKey = key;
                    _note = "";
                    _busy = false;
                });
            }
            catch (Exception e)
            {
                _p.Framework.RunOnFrameworkThread(() => { _note = "Body view: " + e.Message; _shownKey = key; _busy = false; });
            }
        });
    }

    (float, Dictionary<string, float>)? SkinAt(BodySurface body, Vector3 q)
    {
        var k = ((int)MathF.Round(q.X * 10000), (int)MathF.Round(q.Y * 10000), (int)MathF.Round(q.Z * 10000));
        if (_skin.TryGetValue(k, out var hit)) return hit;
        var (d, w, _) = body.Nearest(q, 0.1f);
        hit = d > 1e9f ? null : (d, w);
        _skin[k] = hit;
        return hit;
    }

    void Hover(BodySurface body, ViewMode mode, Action<int>? onPart, Vector2 min)
    {
        var rel = ImGui.GetMousePos() - min;
        int x = (int)rel.X, y = (int)rel.Y;
        int fw = _frame?.W ?? 0, fh = _frame?.H ?? 0;
        if (x < 0 || y < 0 || x >= fw || y >= fh || _pick.Length != fw * fh) return;
        int id = _pick[y * fw + x];
        if (id == -1) return;
        var sim = _p.Physics.Info.Simulated;
        if (id >= 0)
        {
            if (mode == ViewMode.Place || id >= body.W.Count) return;
            var w = body.W[id];
            float t = Math.Max(w.Values.Sum(), 1e-6f);
            ImGui.SetTooltip($"Skin: {PieceView.Moved(w, sim, null) / t:P0} on bones physics moves\n" + Bones(w, sim));
            return;
        }
        var pv = _piece;
        int i = -2 - id;
        if (pv == null || i >= pv.P.Count) return;
        var (part, v) = pv.Where[i];
        var lines = new List<string> { $"Part {part + 1}, point {v}  (click to pick this part)" };
        var last = _p.Session.Last;
        if (last != null && last.Followed.TryGetValue(part, out var f)) lines.Add($"Follows: {Follow.Describe(f.w)}{(f.bends ? " (bends)" : "")}");
        if (mode == ViewMode.HairSway) lines.Add($"Sway: {pv.Sway[i]:P0} on hair bones");
        else if (mode == ViewMode.HairGroups) lines.Add("Group: " + GroupChoices.First(x => x.g == (pv.Group?[i] ?? HairGroup.AsMade)).label);
        else if (mode != ViewMode.Place)
        {
            lines.Add($"Jiggle: {pv.Jiggle[i]:P0} on bones physics moves");
            if (!float.IsNaN(pv.Skin[i])) lines.Add($"Skin under it: {pv.Skin[i]:P0}  ({(pv.Jiggle[i] - pv.Skin[i]) * 100:+0;-0;0} points)");
            else lines.Add("No skin within 8 cm.");
            if (pv.Seam[i] > 0.02f) lines.Add($"Split from a point at the same spot: {pv.Seam[i]:P0} different - can tear open");
            if (pv.Jump[i] > 0.15f) lines.Add($"Sudden change to a neighbour: {pv.Jump[i]:P0} - can stretch");
            if (pv.WrongSide[i] > 0.02f) lines.Add($"On the other side's bones: {pv.WrongSide[i]:P0} (the skin isn't)");
        }
        lines.Add(Bones(pv.W[i], sim));
        ImGui.SetTooltip(string.Join("\n", lines));
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && onPart != null) onPart(part);
    }

    static string Bones(Dictionary<string, float> w, IReadOnlySet<string> sim) =>
        string.Join("\n", w.OrderByDescending(kv => kv.Value).Take(8)
            .Select(kv => $"  {Follow.Friendly(kv.Key)} ({kv.Key}) {kv.Value:P0}{(PhysicsReport.MovedBy(kv.Key, sim) is PhysArea a ? "  - " + a.ToString().ToLowerInvariant() + " physics" : "")}"));

    static void Legend(ViewMode mode, PhysicsInfo phys, bool focus = false, bool painting = false)
    {
        if (mode == ViewMode.HairSway && focus)
        {
            ImGui.TextDisabled(painting ? "The picked bone: red = rides it completely,\nblue = not at all (its dot is blue)."
                                        : "The picked lock's weights: red = rides it completely,\nblue = not at all (its line and dots are blue).");
            return;
        }
        switch (mode)
        {
            case ViewMode.BodyPhysics:
                ImGui.TextDisabled(phys.Loaded ? "Blue = still, red = moves most (weights x how bouncy\nthat area's physics is - a rough guide)." :
                                                 "Blue = still, red = on bones physics can move\n(physics file not read yet - Physics tab).");
                break;
            case ViewMode.Place:
                ImGui.TextDisabled("Yellow = the part you've picked (the gizmo moves it).\nClick another part to pick it.");
                break;
            case ViewMode.Jiggle:
                ImGui.TextDisabled($"Share on bones physics moves: blue 0%, red {PieceView.JiggleScale:P0}+.\nGrey = the body.");
                break;
            case ViewMode.VsSkin:
                ImGui.TextDisabled($"White = moves like the skin under it.\nBlue = less (skin may poke through when it bounces).\nRed = more (may float off / stretch). Full colour = {PieceView.VsSkinScale * 100:F0} points.");
                break;
            case ViewMode.Problems:
                ImGui.TextDisabled("Red = split seams (tear), sudden jumps (stretch),\nor weights on the other side's bones. Grey = fine.");
                break;
            case ViewMode.HairGroups:
                ImGui.TextDisabled("Pink = held in front, blue = held behind,\nwhite = as it was made, yellow = stays on the head.");
                break;
            case ViewMode.HairSway:
                ImGui.TextDisabled("Share on hair bones: blue = stays with the head,\nred = rides its hair bones completely (sways).");
                break;
        }
    }

    bool _gone;
    public void Dispose() { _gone = true; Loose.Dispose(); _tex?.Dispose(); _tex = null; }
}
