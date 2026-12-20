// Tailor - your character's hair bones, read from the game (0.1.17): every bone your character has; for the head and the hair bones, where each sits at rest in your character's model
// space and what it hangs from; which hairstyle's own bones (j_ex_hNNNN) are loaded; and the hair skeleton's file, whose
// physics says which hair bones move. 0.1.18: also your head bone's full rest place and your race, which new hair bones
// (HairBones.cs) hang from.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using Tailor.Core;
using CharacterBase = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using hkaSkeleton = FFXIVClientStructs.Havok.Animation.Rig.hkaSkeleton;
using hkQsTransformf = FFXIVClientStructs.Havok.Common.Base.Math.QsTransform.hkQsTransformf;
using RenderSkeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;
using SceneObjectType = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;

namespace Tailor;

public static unsafe class HairRigReader
{
    static readonly Regex BaseSkel = new(@"chara/human/(c\d{4})/skeleton/base/", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Game thread. The rig (null if your character isn't drawn), what was found, and the hair skeletons' game
    /// paths (chara/human/c0801/skeleton/hair/h0123/skl_c0801h0123.sklb) - their physics files sit beside them.</summary>
    public static HairRig? Read(out string note, out List<string> hairSkeletons, Func<string, List<string>?>? gamesOf = null)
    {
        note = "";
        hairSkeletons = new List<string>();
        var sk = PlayerSkeleton();
        if (sk == null || sk->PartialSkeletons == null || sk->PartialSkeletonCount <= 0) { note = "Your character isn't drawn right now."; return null; }
        var rig = new HairRig();
        var baseBind = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        int count = sk->PartialSkeletonCount;
        hkaSkeleton* root = Havok(sk, 0);
        for (int p = 0; p < count; p++)
        {
            var hs = Havok(sk, p);
            if (hs == null) continue;
            ref var ps = ref sk->PartialSkeletons[p];
            if (ps.SkeletonResourceHandle != null)
            {
                var file = Utf8(ps.SkeletonResourceHandle->FileName.AsSpan()).Replace('\\', '/');
                if (Est.SkeletonOf(file, gamesOf?.Invoke(file)) is { } hair)
                {
                    string gp = Est.SkeletonPath(hair.race, hair.skel);
                    if (!hairSkeletons.Contains(gp)) hairSkeletons.Add(gp);
                    if (rig.HairSkel < 0) { rig.HairSkel = hair.skel; rig.HairSkelPath = gp; }
                }
                if (p == 0 && BaseSkel.Match(file) is { Success: true } bm) rig.Race = bm.Groups[1].Value.ToLowerInvariant();
            }
            int n = hs->Bones.Length;
            if (n <= 0 || hs->Bones.Data == null || hs->ParentIndices.Data == null || hs->ParentIndices.Length < n
                || hs->ReferencePose.Data == null || hs->ReferencePose.Length < n) continue;
            // a partial skeleton (face, hair...) hangs off one bone of the body's: its bones are placed from there
            int conn = p == 0 ? -1 : ps.ConnectedBoneIndex;
            string? connName = null;
            var attach = Matrix4x4.Identity;
            if (p > 0 && root != null)
            {
                int ci = ps.ConnectedParentBoneIndex;
                if (ci >= 0 && ci < root->Bones.Length && root->Bones.Data != null) connName = root->Bones.Data[ci].Name.String;
                if (connName != null && baseBind.TryGetValue(connName, out var cb)) attach = cb;
            }
            for (int i = 0; i < n; i++)
            {
                string? name = hs->Bones.Data[i].Name.String;
                if (string.IsNullOrEmpty(name)) continue;
                rig.All.Add(name);
                // rest pose, model space: up the chain to the root (the body), or to the bone the partial hangs from
                var mm = Matrix4x4.Identity;
                int j = i;
                for (int guard = 0; j >= 0 && j < n && guard < 256; guard++)
                {
                    if (p > 0 && j == conn) break;
                    mm *= Qs(hs->ReferencePose.Data[j]);
                    j = hs->ParentIndices.Data[j];
                }
                var model = p > 0 ? mm * attach : mm;
                if (p == 0) { baseBind[name] = model; rig.BodyRest[name] = model; }
                if (p == 0 && name == "j_kao") { rig.KaoRest = model; rig.KaoKnown = true; }
                if (!(name == "j_kao" || HairRig.IsSway(name)) || rig.Bones.ContainsKey(name)) continue;
                int pi = hs->ParentIndices.Data[i];
                string parent = pi >= 0 && pi < n ? hs->Bones.Data[pi].Name.String ?? "" : connName ?? "";
                rig.Bones[name] = new HairRig.Bone { Name = name, Parent = parent, Head = model.Translation };
            }
        }
        // 0.2.92: the sizes the game draws your body's bones at (the bust slider, Customize+)
        try { rig.BodyShape = ReadShape(sk, out var shapeNote); rig.ShapeNote = shapeNote; }
        catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't read your body's shape"); }
        // the hairstyle whose own bones are loaded: its j_ex_hNNNN set (one hair skeleton at a time)
        var sets = rig.Bones.Keys.Select(HairRig.ExParts).Where(x => x != null).GroupBy(x => x!.Value.num).OrderByDescending(g => g.Count()).ToList();
        if (sets.Count > 0) rig.ExSet = sets[0].Key;
        int sway = rig.Bones.Keys.Count(HairRig.IsSway);
        note = sway == 0 ? "No hair bones on your character (nothing for hair to sway on)." : "";
        return rig;
    }

    /// <summary>The hair physics files to read for the rig: each hair skeleton's phy_*.phyb beside it.</summary>
    public static IEnumerable<string> PhysicsPaths(IEnumerable<string> hairSkeletons) =>
        hairSkeletons.Select(g => g.Replace("/skl_", "/phy_").Replace(".sklb", ".phyb"));

    /// <summary>Marks the bones the physics moves (simulated: bone names from the hair's and the body's physics).</summary>
    public static void SetMoving(HairRig rig, IReadOnlySet<string>? simulated, string file)
    {
        if (simulated == null) return;
        rig.PhysicsKnown = true;
        rig.PhysicsFile = file;
        foreach (var b in rig.Bones.Values) b.Moves = simulated.Contains(b.Name);
    }

    static string Utf8(Span<byte> s)
    {
        int end = s.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end >= 0 ? s[..end] : s);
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

    /// <summary>0.2.92: the body skeleton's bones at rest and as drawn now - BodyShapeRead keeps only their sizes.</summary>
    static Dictionary<string, Matrix4x4> ReadShape(RenderSkeleton* sk, out string note)
    {
        note = "";
        var hs = Havok(sk, 0);
        if (hs == null || sk->PartialSkeletons[0].HavokPoses.IsEmpty) return new();
        var hp = sk->PartialSkeletons[0].GetHavokPose(0);
        if (hp == null || hp->ModelPose.Data == null) return new();
        int n = Math.Min(hs->Bones.Length, hp->ModelPose.Length);
        if (n <= 0 || hs->Bones.Data == null || hs->ParentIndices.Data == null || hs->ParentIndices.Length < n || hs->ReferencePose.Data == null || hs->ReferencePose.Length < n) return new();
        var names = new string[n]; var parent = new int[n]; var rest = new BodyShapeRead.Qs[n]; var live = new BodyShapeRead.Qs[n];
        static BodyShapeRead.Qs Of(in hkQsTransformf t) => new(new Vector3(t.Translation.X, t.Translation.Y, t.Translation.Z),
            new Quaternion(t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W), new Vector3(t.Scale.X, t.Scale.Y, t.Scale.Z));
        for (int i = 0; i < n; i++)
        {
            names[i] = hs->Bones.Data[i].Name.String ?? ""; parent[i] = hs->ParentIndices.Data[i];
            rest[i] = Of(hs->ReferencePose.Data[i]); live[i] = Of(hp->ModelPose.Data[i]);
        }
        var res = BodyShapeRead.Changes(names, parent, rest, live, out note);
        Plugin.Log.Information("Tailor: " + note + (res.Count > 0 ? " " + string.Join(", ", res.Keys.Take(12)) : ""));
        return res;
    }

    static hkaSkeleton* Havok(RenderSkeleton* sk, int p)
    {
        if (sk == null || sk->PartialSkeletons == null || p < 0 || p >= sk->PartialSkeletonCount) return null;
        ref var ps = ref sk->PartialSkeletons[p];
        if (!ps.HavokPoses.IsEmpty)
        {
            var hp = ps.GetHavokPose(0);
            if (hp != null && hp->Skeleton != null) return hp->Skeleton;
        }
        return ps.SkeletonResourceHandle != null ? ps.SkeletonResourceHandle->HavokSkeleton : null;
    }

    static Matrix4x4 Qs(in hkQsTransformf t) => GizmoMath.Qs(new Vector3(t.Translation.X, t.Translation.Y, t.Translation.Z),
        new Quaternion(t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W), new Vector3(t.Scale.X, t.Scale.Y, t.Scale.Z));
}
