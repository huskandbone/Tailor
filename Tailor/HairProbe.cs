// Tailor - a measuring tool (dev only, "/tailor probe"): for a few seconds, how far each hair bone of your character
// actually swings, seen from the head. Compares two versions of a hair by numbers instead of by eye: do the same moves
// with each and compare the lines it logs. Reads only. Remove or gate before a published build.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Tailor.Core;
using CharacterBase = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using hkQsTransformf = FFXIVClientStructs.Havok.Common.Base.Math.QsTransform.hkQsTransformf;
using RenderSkeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;
using SceneObjectType = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;

namespace Tailor;

public sealed unsafe class HairProbe
{
    sealed class Track { public Vector3 Last, Min = new(float.MaxValue), Max = new(float.MinValue); public float Path; public bool Any;
        public Quaternion First, LastQ; public float Turn, TurnPath; }

    DateTime _until = DateTime.MinValue;
    readonly Dictionary<string, Track> _t = new(StringComparer.Ordinal);
    string _file = "";
    int _frames;
    public bool Running => _until > DateTime.MinValue;

    public void Start(double seconds)
    {
        _t.Clear(); _file = ""; _frames = 0;
        _until = DateTime.UtcNow.AddSeconds(seconds);
        Plugin.Log.Information($"Tailor probe: measuring the hair's bones for {seconds:0} s");
    }

    public void Update()
    {
        if (!Running) return;
        if (DateTime.UtcNow >= _until) { _until = DateTime.MinValue; Report(); return; }
        try { Sample(); } catch (Exception e) { Plugin.Log.Warning(e, "Tailor probe"); _until = DateTime.MinValue; }
    }

    void Sample()
    {
        var me = Plugin.Objects.LocalPlayer;
        if (me == null || me.Address == 0) return;
        var draw = ((GameObjectStruct*)me.Address)->DrawObject;
        if (draw == null || draw->GetObjectType() != SceneObjectType.CharacterBase) return;
        RenderSkeleton* sk = ((CharacterBase*)draw)->Skeleton;
        if (sk == null || sk->PartialSkeletons == null) return;
        // the head, from the body's own skeleton
        Matrix4x4? kao = null;
        for (int p = 0; p < sk->PartialSkeletonCount && kao == null; p++)
            if (Find(sk, p, "j_kao") is { } k) kao = k;
        if (kao == null || !Matrix4x4.Invert(kao.Value, out var inv)) return;
        _frames++;
        for (int p = 0; p < sk->PartialSkeletonCount; p++)
        {
            ref var ps = ref sk->PartialSkeletons[p];
            if (ps.SkeletonResourceHandle == null || ps.HavokPoses.IsEmpty) continue;
            var file = System.Text.Encoding.UTF8.GetString(ps.SkeletonResourceHandle->FileName.AsSpan()).Replace('\\', '/');
            var hp = ps.GetHavokPose(0);
            if (hp == null || hp->Skeleton == null || hp->ModelPose.Data == null) continue;
            var hs = hp->Skeleton;
            int n = Math.Min(hs->Bones.Length, hp->ModelPose.Length);
            // 0.2.81: the hair's is found by its bones (its file name isn't always there), and its file is told as it is
            if (p == 0 || n == 0 || !Enumerable.Range(0, n).Any(i => IsHair(Name(hs, i)))) continue;
            _file = file.TrimEnd('\0');
            for (int i = 0; i < n; i++)
            {
                var name = Name(hs, i);
                if (!IsHair(name)) continue;
                var m = Qs(hp->ModelPose.Data[i]) * inv;
                var at = m.Translation;
                // short hair's bones turn on the spot: how far they turn counts too
                if (!Matrix4x4.Decompose(m, out _, out var q, out _)) q = Quaternion.Identity;
                if (!_t.TryGetValue(name, out var t)) _t[name] = t = new Track();
                if (t.Any) t.Path += Vector3.Distance(t.Last, at);
                if (t.Any) { t.TurnPath += Degrees(t.LastQ, q); t.Turn = MathF.Max(t.Turn, Degrees(t.First, q)); } else t.First = q;
                t.LastQ = q;
                t.Last = at; t.Any = true;
                t.Min = Vector3.Min(t.Min, at); t.Max = Vector3.Max(t.Max, at);
            }
        }
    }

    static string Name(FFXIVClientStructs.Havok.Animation.Rig.hkaSkeleton* hs, int i) => hs->Bones.Data[i].Name.String ?? "";
    static bool IsHair(string name) => name.StartsWith("j_ex_h", StringComparison.Ordinal) || name.StartsWith("j_kami", StringComparison.Ordinal);
    static float Degrees(Quaternion a, Quaternion b) => 2f * MathF.Acos(MathF.Min(1f, MathF.Abs(Quaternion.Dot(a, b)))) * 180f / MathF.PI;

    static Matrix4x4? Find(RenderSkeleton* sk, int p, string bone)
    {
        ref var ps = ref sk->PartialSkeletons[p];
        if (ps.HavokPoses.IsEmpty) return null;
        var hp = ps.GetHavokPose(0);
        if (hp == null || hp->Skeleton == null || hp->ModelPose.Data == null) return null;
        var hs = hp->Skeleton;
        int n = Math.Min(hs->Bones.Length, hp->ModelPose.Length);
        for (int i = 0; i < n; i++) if (hs->Bones.Data[i].Name.String == bone) return Qs(hp->ModelPose.Data[i]);
        return null;
    }

    static Matrix4x4 Qs(in hkQsTransformf t) => GizmoMath.Qs(new Vector3(t.Translation.X, t.Translation.Y, t.Translation.Z),
        new Quaternion(t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W), new Vector3(t.Scale.X, t.Scale.Y, t.Scale.Z));

    void Report()
    {
        Plugin.Log.Information($"Tailor probe: {_frames} frames, hair skeleton {_file}");
        foreach (var (name, t) in _t.OrderBy(x => x.Key, StringComparer.Ordinal))
            Plugin.Log.Information($"Tailor probe: {name,-32} moved {t.Path * 100f,7:0.0} cm in all, across {(t.Max - t.Min).Length() * 100f,6:0.0} cm; turned up to {t.Turn,5:0.0} deg, {t.TurnPath,6:0} deg in all (seen from the head)");
        Plugin.Log.Information("Tailor probe: done");
    }
}
