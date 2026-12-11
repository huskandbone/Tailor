using System;
using System.Collections.Generic;
using Dalamud.Configuration;

namespace Tailor;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    // the body YAS weights are taken from: a Penumbra mod folder and the
    // models in it (relative paths)
    public string BodyModDir = "";
    public List<string> BodyFiles = new();
    // or: whatever body the character has on (Penumbra resolves the smallclothes models)
    public bool BodyWorn = false;
    // other body packs whose shapes Refit offers besides the worn one (Penumbra mod folder names) - 0.2.0
    public List<string> OtherBodies = new();

    public bool LivePreview = true;
    public int KeepBackups = 20;
    /// <summary>0.2.11: the folder picked for backups ("Tailor Backups" goes inside it); empty: the plugin's own folder.</summary>
    public string BackupFolder = "";

    // last used YAS settings, as the starting point for the next piece
    public float FadeStartCm = 1.5f, FadeEndCm = 8f;
    public bool Allow8 = true;
    public Dictionary<string, float> Strength = new();
    public float MasterJiggle = 1f;
    public bool ShowBodyView = true;
    public bool WorldGizmo = true;                       // the gizmo on your character in the game, too
    public bool CuteFont = true;                         // 0.1.29: Tailor's own rounded font in its windows
    public bool Twinkle = true;                          // 0.1.29: the stars twinkle
    public bool AllOptions = false;                      // 0.2.5: everyone starts in Simple; All options shows the finer controls
    public Tailor.Core.HairBoneSettings? HairBones;      // 0.1.18: the last settings for new hair bones
    /// <summary>0.1.19: the hair bone locks placed by hand, per hair ("mod folder|model path in it", lower case).</summary>
    public Dictionary<string, List<Tailor.Core.HairLockSave>>? HairLocks;
}
