// Tailor - the gizmo on your character in the game: the same move / turn / size
// gizmo as the body view, drawn over the game on the part picked in Which part.
// It sits on the bone the part mostly hangs from (bent for your race when the
// piece is made for another). While dragging it holds still (your idle doesn't
// nudge the edit) and a dotted outline shows where the part is going; letting
// go puts the change into the preview.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImGuizmo;
using Dalamud.Interface.Utility;
using Tailor.Core;
using CameraManager = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager;
using CharacterBase = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using hkaPose = FFXIVClientStructs.Havok.Animation.Rig.hkaPose;
using hkQsTransformf = FFXIVClientStructs.Havok.Common.Base.Math.QsTransform.hkQsTransformf;
using RenderSkeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;
using SceneObjectType = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;

namespace Tailor;

public sealed unsafe partial class WorldGizmo : IDisposable
{
    public const int GizmoId = 0x7A11;              // the body view's is BodyView.GizmoId
    const int MaxPts = 2000, MaxDraw = 6000;        // points kept per part / dots drawn per frame
    const ImGuiWindowFlags Flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoInputs
        | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoFocusOnAppearing
        | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove;

    readonly Plugin _p;
    /// <summary>One line for the Edits tab: what the gizmo is on, or why it isn't showing.</summary>
    public string Status = "";

    // ---- the piece: pivots, a sample of its points with their weights, the bone each part mostly hangs from
    sealed class PartSample
    {
        public Vector3[] P = Array.Empty<Vector3>();
        public (string bone, float w)[][] W = Array.Empty<(string, float)[]>();
        public Dictionary<string, float> Sum = new();
        public string Bone = "j_kao";
    }

    sealed class Sample
    {
        public WornModel Item = null!;
        public Dictionary<int, Vector3> Pivots = new();
        public Vector3 WholePivot;
        public List<PartSample> Parts = new();
        public string WholeBone = "j_kao";
        public string[]? AllBones;
    }

    Sample? _sample;
    object? _sampledItem, _sampledLast;
    bool _sampling;
    string _sampleError = "";

    // ---- your character's bones by name, rebuilt when the skeleton changes (and every few seconds)
    Dictionary<string, (int partial, int bone)> _bones = new();
    Dictionary<string, string> _parents = new();
    nint _bonesFor;
    int _bonesCount;
    DateTime _bonesAt = DateTime.MinValue;

    // ---- a drag in progress: what the gizmo stood on when it started
    sealed class Drag
    {
        public Matrix4x4 X, F, FInv;
        public Dictionary<string, Matrix4x4> Skin = new();
        public int Part;
        public WornModel Item = null!;
        public int Released;
    }

    Drag? _drag;
    bool _hoverPrev;            // the mouse was on this gizmo (nothing being dragged) last frame
    bool _failed;

    public WorldGizmo(Plugin p) { _p = p; }

    /// <summary>Runs every frame, after the windows.</summary>
    public void Draw()
    {
        if (_failed) return;
        try { DrawInner(); }
        catch (Exception e)
        {
            // never take the game's UI down with us: log once and stay off until reloaded
            _failed = true;
            Status = "Gizmo on your character stopped: " + e.Message;
            Plugin.Log.Error(e, "Tailor: world gizmo");
            Stop();
        }
    }

    bool Wanted(out string why)
    {
        why = "";
        var s = _p.Session;
        if (!_p.Config.WorldGizmo || s.Item == null || s.Model == null) return false;
        if (_p.Main.ShapeFrame < ImGui.GetFrameCount() - 1) return false;        // Move, scale and reweight isn't open
        if (!_p.Config.LivePreview) { why = "Gizmo on your character: needs Live preview."; return false; }
        if (s.ShowingOriginal) { why = "Gizmo on your character: hidden while the original shows."; return false; }
        if (Plugin.ClientState.IsGPosing) { why = "Gizmo on your character: not in GPose."; return false; }
        if (Plugin.Objects.LocalPlayer == null) { why = "Gizmo on your character: waiting for your character."; return false; }
        return true;
    }

    void DrawInner()
    {
        if (!Wanted(out var why)) { Status = why; Stop(); return; }
        var s = _p.Session;
        var item = s.Item!;
        // the sample follows the piece and its latest preview (an edit can change the weights)
        if (!_sampling && (!ReferenceEquals(_sampledItem, item) || !ReferenceEquals(_sampledLast, s.Last)))
            using (_p.Cost.Time("gizmo: start sample")) StartSample(item, s.Original, s.Last);
        var smp = _sample;
        if (smp == null || !ReferenceEquals(smp.Item, item))
        {
            Status = _sampleError.Length > 0 && !_sampling ? "Gizmo on your character: " + _sampleError : "Gizmo on your character: reading the piece...";
            Stop();
            return;
        }

        int part = _p.Main.SelectedPart;
        if (part >= smp.Parts.Count) part = -1;
        if (_drag != null && (_drag.Part != part || !ReferenceEquals(_drag.Item, item))) Stop();

        if (!Camera(out var view, out var proj)) { Status = "Gizmo on your character: can't read the game camera."; Stop(); return; }
        var sk = PlayerSkeleton();
        if (sk == null) { Status = "Gizmo on your character: your character isn't drawn right now."; Stop(); return; }
        using (_p.Cost.Time("gizmo: bones")) Bones(sk);
        var charM = CharMatrix(sk);
        Dictionary<string, Affine>? chain;
        using (_p.Cost.Time("gizmo: race chain")) chain = _p.Donors.Chain(item.Race, _p.Donors.CharRace);
        if (chain == null && _p.Donors.Pbd == null) using (_p.Cost.Time("gizmo: deform file")) _p.Donors.LoadPbd();

        MeshEdit e;
        if (part < 0) e = s.Edit.Whole;
        else if (!s.Edit.Meshes.TryGetValue(part, out e!)) { e = new MeshEdit(); s.Edit.Meshes[part] = e; }
        var pivot = part < 0 ? smp.WholePivot : smp.Pivots.GetValueOrDefault(part, smp.WholePivot);
        var wholeM = part < 0 ? Matrix4x4.Identity
            : Matrix4x4.CreateTranslation(-smp.WholePivot) * GizmoMath.Compose(s.Edit.Whole.Move, s.Edit.Whole.Rotate, s.Edit.Whole.Scale, smp.WholePivot);

        // where the part's bone is now: X carries the piece's own space onto your character in the world
        string bone = part < 0 ? smp.WholeBone : smp.Parts[part].Bone;
        string where;
        Matrix4x4 X, F, FInv;
        if (_drag != null) { X = _drag.X; F = _drag.F; FInv = _drag.FInv; where = "dragging - let go and the preview updates."; }
        else
        {
            bool found = SkinMatrix(sk, bone, charM, chain, out var dk);
            if (!found && !SkinMatrix(sk, "j_kao", charM, chain, out dk))
            { Status = $"Gizmo on your character: can't find the {bone} bone on your character."; Stop(); return; }
            X = wholeM * dk;
            F = GizmoMath.Frame(X);
            if (!Matrix4x4.Invert(F, out FInv)) { Stop(); return; }
            where = found ? $"follows {Follow.Friendly(bone)} ({bone})." : $"its bone ({bone}) isn't on your character - placed on the head.";
        }
        Status = $"On your character: {(part < 0 ? "whole piece" : $"part {part + 1}")} - {where}";

        var local = GizmoMath.Compose(e.Move, e.Rotate, e.Scale, pivot);
        var shownF = local * X * FInv;          // the gizmo, in a frame lined up with the piece's own axes
        var viewF = F * view;
        var viewProj = view * proj;

        // behind the camera or well off the screen: nothing to draw or grab (a drag in progress still runs to the end)
        var c = Vector4.Transform(new Vector4((local * X).Translation, 1f), viewProj);
        if (_drag == null && (c.W <= 0.01f || MathF.Abs(c.X / c.W) > 1.3f || MathF.Abs(c.Y / c.W) > 1.3f))
        {
            Status += " (off the screen right now)";
            _hoverPrev = false;
            return;
        }

        var vp = ImGui.GetMainViewport();
        ImGuiHelpers.ForceNextWindowMainViewport();
        ImGui.SetNextWindowPos(vp.Pos);
        ImGui.SetNextWindowSize(vp.Size);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        // Kept inside the game's window: past its edge it would become a window of its own (about 10 ms a frame).
        ImGui.SetNextWindowViewport(ImGui.GetMainViewport().ID);
        bool open = ImGui.Begin("##TailorWorldGizmo", Flags);
        ImGui.PopStyleVar(2);
        try
        {
            if (!open) return;
            var dl = ImGui.GetWindowDrawList();
            // dots: where the part is going (dragging), or which part it is (mouse on the gizmo)
            if (_drag != null || _hoverPrev)
            {
                var skin = _drag?.Skin ?? SkinAll(sk, smp, part, charM, chain);
                Dots(dl, smp, part, s.Edit, skin, viewProj, vp.Pos, vp.Size, _drag != null);
            }

            ImGuizmo.SetID(GizmoId);
            ImGuizmo.BeginFrame();
            ImGuizmo.SetDrawlist(dl);
            ImGuizmo.SetOrthographic(false);
            ImGuizmo.AllowAxisFlip(true);
            ImGuizmo.SetGizmoSizeClipSpace(0.1f);
            ImGuizmo.SetRect(vp.Pos.X, vp.Pos.Y, vp.Size.X, vp.Size.Y);
            var op = _p.View.Op;
            var mode = op == ImGuizmoOperation.Translate ? ImGuizmoMode.World : ImGuizmoMode.Local;
            bool moved = ImGuizmo.Manipulate(ref viewF, ref proj, op, mode, ref shownF);
            bool usingNow = ImGuizmo.IsUsing();

            // a drag of this gizmo starts: the mouse was on it, or clicked over the game (not on a window)
            bool mine = _hoverPrev || (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow));
            if (_drag == null && usingNow && mine)
                _drag = new Drag { X = X, F = F, FInv = FInv, Skin = SkinAll(sk, smp, part, charM, chain), Part = part, Item = item };

            if (_drag != null && moved && Matrix4x4.Invert(X, out var undo))
            {
                var (mv, rt, sc) = GizmoMath.Decompose(shownF * F * undo, pivot);
                if (Finite(mv) && Finite(rt) && Finite(sc))
                {
                    if (op == ImGuizmoOperation.Translate) e.Move = mv;
                    else if (op == ImGuizmoOperation.Rotate) e.Rotate = rt;
                    else e.Scale = Vector3.Clamp(sc, new Vector3(0.2f), new Vector3(5f));
                }
            }

            bool over = !usingNow && ImGuizmo.IsOver();
            if (_drag != null)
            {
                if (!usingNow) End();
                // the button came up but the gizmo didn't notice (let go over a window): stop it
                else if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && ++_drag.Released > 2) { Reset(); End(); }
            }
            // keep the click and the drag away from the game (no camera turning while dragging)
            if (over || _drag != null) ImGui.SetNextFrameWantCaptureMouse(true);
            _hoverPrev = over;
        }
        finally { ImGui.End(); }
    }

    /// <summary>The drag ended: the edit (already in place) goes into the preview now.</summary>
    void End()
    {
        _drag = null;
        _p.Session.Changed();
        _p.Session.PreviewNow();
    }

    /// <summary>Not showing (or something changed under it): finish any drag, forget the hover.</summary>
    void Stop()
    {
        if (_drag != null) { Reset(); End(); }
        _hoverPrev = false;
    }

    static void Reset() { ImGuizmo.Enable(false); ImGuizmo.Enable(true); }

    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    // ------------------------------------------------------------------ the dotted outline
    void Dots(ImDrawListPtr dl, Sample smp, int part, EditSettings ed, Dictionary<string, Matrix4x4> skin,
              in Matrix4x4 viewProj, Vector2 at, Vector2 size, bool bright)
    {
        int total = 0;
        for (int i = 0; i < smp.Parts.Count; i++) if (part < 0 || i == part) total += smp.Parts[i].P.Length;
        if (total == 0) return;
        int step = Math.Max(1, (total + MaxDraw - 1) / MaxDraw);
        uint col = bright ? 0xE040C0FFu : 0x8040C0FFu;
        var r = new Vector2(Math.Max(1f, ImGuiHelpers.GlobalScale));
        var wholeX = Xform(ed.Whole, smp.WholePivot);
        int k = 0;
        for (int pi = 0; pi < smp.Parts.Count; pi++)
        {
            if (part >= 0 && pi != part) continue;
            var ps = smp.Parts[pi];
            var meshX = Xform(ed.For(pi), smp.Pivots.GetValueOrDefault(pi, smp.WholePivot)) * wholeX;
            for (int i = 0; i < ps.P.Length; i++, k++)
            {
                if (k % step != 0) continue;
                var q = Vector3.Transform(ps.P[i], meshX);
                Vector3 acc = Vector3.Zero;
                float tot = 0;
                foreach (var (b, w) in ps.W[i])
                    if (skin.TryGetValue(b, out var m)) { acc += Vector3.Transform(q, m) * w; tot += w; }
                if (tot <= 1e-6f || !ToScreen(acc / tot, viewProj, at, size, out var sp)) continue;
                dl.AddRectFilled(sp - r, sp + r, col);
            }
        }
    }

    /// <summary>Points go (p - pivot) x Scale x Turn + pivot + Move - as the editor does.</summary>
    static Matrix4x4 Xform(MeshEdit e, Vector3 pivot) =>
        Matrix4x4.CreateTranslation(-pivot) * GizmoMath.Compose(e.Move, e.Rotate, e.Scale, pivot);

    public static bool ToScreen(Vector3 p, in Matrix4x4 viewProj, Vector2 at, Vector2 size, out Vector2 screen)
    {
        var c = Vector4.Transform(new Vector4(p, 1f), viewProj);
        screen = default;
        if (c.W <= 0.001f) return false;
        screen = new Vector2(at.X + (c.X / c.W * 0.5f + 0.5f) * size.X, at.Y + (0.5f - c.Y / c.W * 0.5f) * size.Y);
        return true;
    }

    /// <summary>Bend-then-skin matrices for every bone the part (or the whole piece) uses.</summary>
    Dictionary<string, Matrix4x4> SkinAll(RenderSkeleton* sk, Sample smp, int part, in Matrix4x4 charM, Dictionary<string, Affine>? chain)
    {
        IEnumerable<string> names;
        if (part >= 0) names = smp.Parts[part].Sum.Keys;
        else names = smp.AllBones ??= smp.Parts.SelectMany(p => p.Sum.Keys).Distinct().ToArray();
        var res = new Dictionary<string, Matrix4x4>();
        foreach (var n in names)
            if (SkinMatrix(sk, n, charM, chain, out var m)) res[n] = m;
        return res;
    }

    // ------------------------------------------------------------------ the piece
    void StartSample(WornModel item, byte[] original, EditResult? last)
    {
        _sampling = true;
        _sampledItem = item;
        _sampledLast = last;
        Task.Run(() =>
        {
            Sample? smp = null;
            string err = "";
            try { smp = BuildSample(item, original, last); }
            catch (Exception ex) { err = "couldn't read the piece (" + ex.Message + ")."; Plugin.Log.Warning(ex, "Tailor: world gizmo - reading the piece"); }
            _p.Framework.RunOnFrameworkThread(() => { if (smp != null) _sample = smp; _sampleError = err; _sampling = false; });
        });
    }

    static Sample BuildSample(WornModel item, byte[] original, EditResult? last)
    {
        var orig = MdlFile.Read(original);
        MdlFile? edited = null;
        if (last != null && last.Bytes.Length > 0) { try { edited = MdlFile.Read(last.Bytes); } catch { } }
        var smp = new Sample { Item = item };
        var (pv, whole) = GearEditor.Pivots(orig);
        smp.Pivots = pv;
        smp.WholePivot = whole;
        var om = orig.LodMeshes(0).ToList();
        var em = edited?.LodMeshes(0).ToList();
        var wholeSum = new Dictionary<string, float>();
        var one = new List<(string, float)>(8);
        for (int k = 0; k < om.Count; k++)
        {
            var ps = new PartSample();
            smp.Parts.Add(ps);
            int mi = om[k];
            var me = orig.Meshes[mi];
            var pe = orig.Element(mi, VUsage.Position);
            if (pe == null || me.VertexCount == 0) continue;
            // weights from the edited piece when it lines up (they're what the game shows), else the original's
            var src = orig;
            int smi = mi;
            if (edited != null && em != null && k < em.Count && edited.Meshes[em[k]].VertexCount == me.VertexCount) { src = edited; smi = em[k]; }
            var sme = src.Meshes[smi];
            var table = sme.BoneTableIndex < src.BoneTables.Count ? src.BoneTables[sme.BoneTableIndex] : null;
            int n = me.VertexCount, step = Math.Max(1, (n + MaxPts - 1) / MaxPts);
            var P = new List<Vector3>(n / step + 1);
            var W = new List<(string, float)[]>(n / step + 1);
            for (int v = 0; v < n; v++)
            {
                bool keep = v % step == 0;
                one.Clear();
                if (table != null)
                    foreach (var (sl, w) in src.ReadWeights(smi, v))
                    {
                        if (w == 0 || sl >= table.Count || table[sl] >= src.BoneNames.Count) continue;
                        string bn = src.BoneNames[table[sl]];
                        float f = w / 255f;
                        ps.Sum[bn] = ps.Sum.GetValueOrDefault(bn) + f;
                        if (keep) one.Add((bn, f));
                    }
                if (!keep) continue;
                var p4 = orig.ReadVec(mi, pe, v);
                P.Add(new Vector3(p4.X, p4.Y, p4.Z));
                W.Add(one.ToArray());
            }
            ps.P = P.ToArray();
            ps.W = W.ToArray();
            ps.Bone = GizmoMath.Anchor(ps.Sum);
            foreach (var kv in ps.Sum) wholeSum[kv.Key] = wholeSum.GetValueOrDefault(kv.Key) + kv.Value;
        }
        smp.WholeBone = GizmoMath.Anchor(wholeSum);
        return smp;
    }

    // ------------------------------------------------------------------ the game: camera, character, bones
    /// <summary>The game camera's view and projection (projection with a plain depth range, as Ktisis does for ImGuizmo).</summary>
    static bool Camera(out Matrix4x4 view, out Matrix4x4 proj)
    {
        view = proj = Matrix4x4.Identity;
        var mgr = CameraManager.Instance();
        if (mgr == null) return false;
        var cam = mgr->GetActiveCamera();
        if (cam == null) return false;
        var sc = &cam->CameraBase.SceneCamera;
        var rc = sc->RenderCamera;
        if (rc == null) return false;
        view = sc->ViewMatrix;
        view.M44 = 1f;
        proj = rc->ProjectionMatrix;
        float far = rc->FarPlane, near = rc->NearPlane;
        if (!(near > 0f) || !float.IsFinite(near)) near = 0.1f;
        if (!float.IsFinite(far) || far <= near) far = 10000f;
        float clip = far / (far - near);
        proj.M33 = -((far + near) / (far - near));
        proj.M43 = -(clip * near);
        return float.IsFinite(view.M11) && float.IsFinite(proj.M11);
    }

    static RenderSkeleton* PlayerSkeleton()
    {
        var me = Plugin.Objects.LocalPlayer;
        if (me == null || me.Address == 0) return null;
        var go = (GameObjectStruct*)me.Address;
        var draw = go->DrawObject;
        if (draw == null || draw->GetObjectType() != SceneObjectType.CharacterBase) return null;
        return ((CharacterBase*)draw)->Skeleton;
    }

    /// <summary>Your character's place in the world (points in model space x this = world).</summary>
    static Matrix4x4 CharMatrix(RenderSkeleton* sk)
    {
        var t = sk->Transform;
        var q = new Quaternion(t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W);
        q = q.LengthSquared() > 1e-12f ? Quaternion.Normalize(q) : Quaternion.Identity;
        var sc = new Vector3(t.Scale.X, t.Scale.Y, t.Scale.Z);
        if (!(sc.X > 1e-4f && sc.Y > 1e-4f && sc.Z > 1e-4f)) sc = Vector3.One;
        return Matrix4x4.CreateScale(sc) * Matrix4x4.CreateFromQuaternion(q) * Matrix4x4.CreateTranslation(t.Position.X, t.Position.Y, t.Position.Z);
    }

    static hkaPose* Pose(RenderSkeleton* sk, int p)
    {
        if (sk == null || sk->PartialSkeletons == null || p < 0 || p >= sk->PartialSkeletonCount) return null;
        ref var ps = ref sk->PartialSkeletons[p];
        if (ps.HavokPoses.IsEmpty) return null;
        var hp = ps.GetHavokPose(0);
        return hp != null && hp->Skeleton != null ? hp : null;
    }

    void Bones(RenderSkeleton* sk)
    {
        int count = sk->PartialSkeletonCount;
        if ((nint)sk == _bonesFor && count == _bonesCount && (DateTime.UtcNow - _bonesAt).TotalSeconds < 5) return;
        _bonesFor = (nint)sk;
        _bonesCount = count;
        _bonesAt = DateTime.UtcNow;
        var map = new Dictionary<string, (int, int)>();
        var parents = new Dictionary<string, string>();
        for (int p = 0; p < count; p++)
        {
            var hp = Pose(sk, p);
            if (hp == null) continue;
            var hs = hp->Skeleton;
            int n = hs->Bones.Length;
            if (n <= 0 || hs->Bones.Data == null || hs->ParentIndices.Data == null || hs->ParentIndices.Length < n) continue;
            for (int i = 0; i < n; i++)
            {
                var name = hs->Bones.Data[i].Name.String;
                if (string.IsNullOrEmpty(name) || map.ContainsKey(name)) continue;     // the body's own skeleton first
                map[name] = (p, i);
                int pi = hs->ParentIndices.Data[i];
                string? parent = pi >= 0 && pi < n ? hs->Bones.Data[pi].Name.String : p > 0 ? ConnectedParent(sk, p) : null;
                if (!string.IsNullOrEmpty(parent)) parents[name] = parent;
            }
        }
        _bones = map;
        _parents = parents;
    }

    static string? ConnectedParent(RenderSkeleton* sk, int p)
    {
        int ci = sk->PartialSkeletons[p].ConnectedParentBoneIndex;
        var root = Pose(sk, 0);
        if (root == null || ci < 0 || root->Skeleton->Bones.Data == null || ci >= root->Skeleton->Bones.Length) return null;
        return root->Skeleton->Bones.Data[ci].Name.String;
    }

    static Matrix4x4 Qs(in hkQsTransformf t) => GizmoMath.Qs(new Vector3(t.Translation.X, t.Translation.Y, t.Translation.Z),
        new Quaternion(t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W), new Vector3(t.Scale.X, t.Scale.Y, t.Scale.Z));

    /// <summary>A bone's bind pose and its pose now, both in your character's model space.</summary>
    bool BoneMatrices(RenderSkeleton* sk, string name, out Matrix4x4 rest, out Matrix4x4 pose)
    {
        rest = pose = Matrix4x4.Identity;
        if (!_bones.TryGetValue(name, out var at)) return false;
        var hp = Pose(sk, at.partial);
        if (hp == null) return false;
        var hs = hp->Skeleton;
        int i = at.bone, n = hs->Bones.Length;
        if (i < 0 || i >= n || hs->Bones.Data == null || hp->ModelPose.Data == null || i >= hp->ModelPose.Length
            || hs->ReferencePose.Data == null || hs->ReferencePose.Length < n || hs->ParentIndices.Data == null || hs->ParentIndices.Length < n)
            return false;
        if (hs->Bones.Data[i].Name.String != name) { _bonesAt = DateTime.MinValue; return false; }   // the skeleton changed: look again
        pose = Qs(hp->ModelPose.Data[i]);
        var m = Matrix4x4.Identity;
        for (int guard = 0; i >= 0 && i < n && guard < 256; guard++)
        {
            m *= Qs(hs->ReferencePose.Data[i]);
            i = hs->ParentIndices.Data[i];
        }
        rest = m;
        return true;
    }

    /// <summary>Bend (racial deformer) then skin, for one bone: a point of the piece x this = where the game draws it.</summary>
    bool SkinMatrix(RenderSkeleton* sk, string bone, in Matrix4x4 charM, Dictionary<string, Affine>? chain, out Matrix4x4 m)
    {
        m = Matrix4x4.Identity;
        if (!BoneMatrices(sk, bone, out var rest, out var pose) || !Matrix4x4.Invert(rest, out var inv)) return false;
        m = Bend(bone, chain) * inv * pose * charM;
        return float.IsFinite(m.M11) && float.IsFinite(m.M41);
    }

    /// <summary>The racial deformer of a bone: its own, else the nearest bone above it that has one.</summary>
    Matrix4x4 Bend(string bone, Dictionary<string, Affine>? chain)
    {
        if (chain == null) return Matrix4x4.Identity;
        string? b = bone;
        for (int guard = 0; b != null && guard < 64; guard++)
        {
            if (chain.TryGetValue(b, out var a)) return a.ToMatrix();
            b = _parents.GetValueOrDefault(b);
        }
        return chain.TryGetValue("j_kao", out var k) ? k.ToMatrix() : Matrix4x4.Identity;
    }

    public void Dispose() { if (_drag != null) Reset(); _drag = null; }
}
