// Tailor - the piece being edited: its original file, the edits, the live
// preview (a Penumbra temporary mod) and saving.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Tailor.Core;

namespace Tailor;

public sealed class Session : IDisposable
{
    readonly Plugin _p;
    public WornModel? Item;
    public byte[] Original = Array.Empty<byte>();     // the file as opened (edits start from this)
    public string DiskSha = "";                       // what the file on disk is now
    public MdlFile? Model;                            // parsed original, for the piece list
    /// <summary>0.1.28: the opened file has the half-done 8-bone change an older build left (weights 4, bone numbers 8 to a
    /// point - it misses weights some exporters store another way, and the game misreads the result).</summary>
    /// <summary>0.2.2: or its bone names were added by 0.2.1 or older in a way Penumbra can't read past (an item swap or
    /// Advanced Editing then saves those bones with no name).</summary>
    public bool NeedsRepair => Model != null && !_repairSaved && (Model.AnyMixedWeights || Model.AnyEightUnmarked || !Model.NamesReadableByPenumbra);
    bool _repairSaved;                                // this session's save already put it right on disk
    public string RepairHint => Model != null && Model.AnyMixedWeights
        ? "This piece was saved by an older Tailor that left its 8-bone change half done (it can crease in game). Save into mod to fix it."
        : Model != null && Model.AnyEightUnmarked
        ? "This piece holds 8 bones to a point but isn't marked that way (Tailor 0.2.12 and older left that out). It can show as bits of skin through your clothes, or long thin shadows. Save into mod to fix it."
        : "This piece was saved by an older Tailor whose bone names a Penumbra item swap or Advanced Editing would lose. Save into mod to fix it before you swap it.";
    public string RepairNote => Model != null && (Model.AnyMixedWeights || Model.AnyEightUnmarked)
        ? "(Nothing else changed - this save just finishes the 8-bone change an older Tailor left half done.)"
        : "(Nothing else changed - this save just tidies the bone names so an item swap keeps them.)";
    public EditSettings Edit = new();
    public EditResult? Last;
    EditResult? _asOpened;
    /// <summary>0.2.20: the piece as it is now, for the body view: the edited one, or before any change the one in the file (the
    /// view showed only your body until something was changed, and no brushes).</summary>
    public EditResult? Shown => Last ?? _asOpened;
    public string Status = "";
    public string Error = "";
    public bool ShowingOriginal;
    public DateTime? SavedAt;                         // saved into the mod since it was opened
    /// <summary>0.2.2: when the last edit was made (for "not saved yet" when you change clothes).</summary>
    public DateTime? EditedAt;
    /// <summary>0.2.2: edits that aren't in the mod yet.</summary>
    public bool Unsaved => Item != null && (Edit.Any || Was != null) && !AsSaved && (SavedAt == null || (EditedAt ?? DateTime.MinValue) > SavedAt);
    public DateTime OpenedAt;
    public bool Busy => _task != null && !_task.IsCompleted;
    /// <summary>Your other body pieces (as they are in their mods), for matching weights where they meet this one.</summary>
    public SeamGuide? Seams;
    /// <summary>0.1.15: the skin of the other body piece you're wearing (your top, for a legs piece; your legs piece, for a
    /// top), as it is in its mod - Tight parts and "follow the upper / lower body" copy its weights.</summary>
    public BodySurface? OtherSkin;
    public string OtherSkinLabel = "";
    /// <summary>0.1.17, hair: your character's hair bones (read from the game when a hair opens), what was found, and what each
    /// part of the hair rides as it was opened.</summary>
    public HairRig? Rig;
    public string RigNote = "";
    public bool RigBusy;
    public List<HairPartCheck>? HairCheckAsOpened;
    public bool IsHair => Item?.SlotName == "Hair";
    /// <summary>0.1.18, new hair bones: ticked on the Hair / Hats tab, laid down the hair's locks, and built into a skeleton + physics file for the
    /// hairstyle (with the EST edit that loads them). Saved into the mod with the hair.</summary>
    public bool BonesOn;
    public HairBoneSettings Bones = new();
    /// <summary>0.2.21: the hair's mod before Tailor's bones, once it has been given some: edits start from it, and Save replaces
    /// the bones. AsSaved: the settings are the ones it was saved with.</summary>
    public HairWas? Was;
    public bool AsSaved;
    string? _savedState;
    /// <summary>Bones from 0.2.20 or older, which kept no settings (used once Add hair bones is ticked).</summary>
    public HairMemory? OldBones;
    public DateTime? BonesFrom;
    HairSource? _keepSource;
    int _wasSkel = -1;                                // the skeleton the hair loaded before Tailor's bones (0: none; -1: not known)
    public const string FindingNote = "Finding the game hairstyle whose bones fit this hair best...";
    public HairBonePlan? BonePlan;
    public HairBoneFiles? BoneFiles;
    public string BoneNote = "";
    public bool BoneBusy;
    /// <summary>0.1.19, the locks placed by hand (Myself), kept per hair in the settings; the one picked (-1: none); and "the next click on the hair adds a lock".</summary>
    public List<HairLock> Locks = new();
    public int LockSel = -1;
    public bool Placing;
    public bool AutoBusy;
    readonly List<List<HairLock>> _lockUndo = new();
    HairBoneTemplates? _boneTpl;
    string _boneTplFor = "", _boneWant = "";
    HairRig? _workRig, _workRigBase;
    HairBonePlan? _workRigFor;
    /// <summary>0.1.25, a game hairstyle's skeleton: its bones on your head (for the skeleton BoneFiles names), and your race's
    /// game hair skeletons to pick from (number, the hairstyles that load it, how many bones it moves).</summary>
    List<GameHairBone>? _gameBones;
    object? _workRigGame;
    public List<(int skel, List<int> sets, int moving)>? GameSkels;
    public bool GameSkelsBusy;
    string _gameSkelsRace = "";
    /// <summary>0.1.28: how well each of those skeletons suits the open hair (GameHairSkeleton.Fit) - worked out once per hair,
    /// in the background, from the game's own files - and whether the one picked is "the best match" (until another is picked).</summary>
    public Dictionary<int, HairFit>? GameFits;
    public bool GameFitsBusy;
    public bool GameSkelAuto = true;
    HairRig? _gameFitsRig;
    /// <summary>The scores are in, for the hair bones as they were last read.</summary>
    public bool GameFitsReady => GameFits != null && Rig != null && ReferenceEquals(_gameFitsRig, Rig);
    /// <summary>The rig the hair's weights are made on: yours, with the new bones when they're on.</summary>
    public HairRig? WorkRig
    {
        get
        {
            if (BonesOn && Bones.OnGame && Rig != null && BoneFiles is { GameSkel: > 0 } gf && _gameBones != null && gf.GameSkel == Bones.GameSkel)
            {
                if (!ReferenceEquals(_workRigGame, _gameBones) || !ReferenceEquals(_workRigBase, Rig)) { _workRig = Rig.WithGame(_gameBones, gf.GameSkel); _workRigGame = _gameBones; _workRigFor = null; _workRigBase = Rig; }
                return _workRig;
            }
            var plan = BonesOn ? BonePlan : null;
            if (plan == null || plan.Chains.Count == 0 || Rig == null || BoneFiles == null || BoneFiles.PhybOnly || BoneFiles.GameSkel > 0) return Rig;
            if (!ReferenceEquals(_workRigFor, plan) || !ReferenceEquals(_workRigBase, Rig)) { _workRig = Rig.With(plan); _workRigFor = plan; _workRigGame = null; _workRigBase = Rig; }
            return _workRig;
        }
    }
    /// <summary>0.2.15: the bones' files the last result needs (held hair: by what it rides).</summary>
    public HairBoneFiles? LastBones;
    /// <summary>The new bones' files, when they're on and ready (what the preview and Save add).</summary>
    public HairBoneFiles? ActiveBones => BoneFiles == null || Rig == null ? null
        : BoneFiles.PhybOnly ? (!BonesOn && Bones.Tuned ? BoneFiles : null)
        : BonesOn && (BoneFiles.GameSkel > 0 ? Bones.OnGame && _gameBones != null : BonePlan != null) ? BoneFiles : null;

    /// <summary>0.1.25: your race's game hair skeletons (with bones their physics moves), read once in the background.</summary>
    public void LoadGameSkels()
    {
        var race = Rig?.Race ?? "";
        if (race.Length == 0 || GameSkelsBusy || (GameSkels != null && _gameSkelsRace == race)) return;
        GameSkelsBusy = true;
        Task.Run(() =>
        {
            List<(int, List<int>, int)>? list = null;
            try { list = GameHairSkeleton.List(Plugin.Data.GetFile(Est.HairPath)?.Data, race, gp => { try { return Plugin.Data.GetFile(gp)?.Data; } catch { return null; } }); }
            catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't list the game's hair skeletons"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                GameSkels = list ?? new(); _gameSkelsRace = race; GameSkelsBusy = false;
                if (BonesOn && Bones.Game && GameSkelAuto) LoadGameFits();
            });
        });
    }

    /// <summary>0.1.28: scores every game hair skeleton of your race against the open hair's shape (once per hair, in the
    /// background): its locks laid on your head, how much of the hair they reach and how many of its bones have hair by them.</summary>
    public void LoadGameFits()
    {
        var item = Item; var rig = Rig; var model = Model; var list = GameSkels;
        if (item == null || rig == null || model == null || list == null || !IsHair || !rig.KaoKnown || GameFitsBusy) return;
        if (GameFits != null && ReferenceEquals(_gameFitsRig, rig)) return;
        GameFitsBusy = true;
        var kao = rig.KaoRest;
        var heads = rig.Bones.Values.ToDictionary(b => b.Name, b => b.Head, StringComparer.Ordinal);
        string race = rig.Race;
        Task.Run(() =>
        {
            var fits = new Dictionary<int, HairFit>();
            try
            {
                var pts = Hair.RigPoints(model, rig);
                foreach (var g in list)
                {
                    try
                    {
                        var sk = ReadGameFile("", Est.SkeletonPath(race, g.skel));
                        var ph = ReadGameFile("", Est.PhysicsPath(race, g.skel));
                        if (sk == null || ph == null) continue;
                        var lines = GameHairSkeleton.Lines(GameHairSkeleton.Read(sk, kao, null), PhybDoc.Read(ph), heads);
                        fits[g.skel] = GameHairSkeleton.Fit(pts, lines, kao.Translation);
                    }
                    catch { }
                }
            }
            catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't match the game's hair skeletons to the hair"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                GameFitsBusy = false;
                if (Item != item) return;
                GameFits = fits; _gameFitsRig = rig;
                if (BonesOn && Bones.Game && GameSkelAuto) { _boneWant = ""; UpdateBones(); }
            });
        });
    }

    /// <summary>0.1.28: the game hair skeletons, best fit for the open hair first (by score to two places, then more moving
    /// bones); before the scores are in: most moving bones first, as before.</summary>
    public List<(int skel, List<int> sets, int moving)> RankedGameSkels()
    {
        var list = GameSkels ?? new();
        var fits = GameFits;
        if (fits == null || fits.Count == 0) return list.OrderByDescending(g => g.moving).ThenBy(g => g.skel).ToList();
        // the skeleton the hair loads already wins a near tie: nothing needs changing for it
        int own = OwnHairSkel;
        float Score((int skel, List<int> sets, int moving) g) => fits.TryGetValue(g.skel, out var f) ? MathF.Round(f.Score + (g.skel == own ? 0.05f : 0f), 2) : -1f;
        return list.OrderByDescending(Score).ThenByDescending(g => g.moving).ThenBy(g => g.skel).ToList();
    }

    /// <summary>The hair skeleton the open hair loads now (the one you're wearing, when that's the open hair); -1: none / not known.</summary>
    public int OwnHairSkel
    {
        get
        {
            if (Item == null || Rig is not { HairSkel: > 0 } rig) return -1;
            int set = Est.HairSetOf(Item.GamePaths);
            return set > 0 && Est.HairSetOf(_wearing.Where(w => w.SlotName == "Hair").SelectMany(w => w.GamePaths)) == set ? rig.HairSkel : -1;
        }
    }

    /// <summary>The skeleton that fits the open hair best (0: none listed).</summary>
    public int BestGameSkel() => RankedGameSkels() is { Count: > 0 } r ? r[0].skel : 0;

    /// <summary>0.1.28: "Add hair bones" ticked - it starts the way most likely to look right: the locks placed for this hair
    /// before, if any; else a game hairstyle's skeleton and physics as they are (the best match for this hair), weights by height.</summary>
    public void StartBones()
    {
        BonesOn = true; Placing = false; KeepHairWeights = false; _keepSource = null;
        if (OldBones is { } old && UseOldBones(true))
        {
            // the same kind of bones as it has, from the hair without them
            if (old.Held) UseHeld();
            else if (old.GameSkel > 0) { UseGameBest(); Bones.GameSkel = old.GameSkel; GameSkelAuto = false; }
            else if (old.OwnBones) { Bones.Game = false; Bones.Held = false; Bones.Manual = Locks.Count > 0; }
            else UseGameBest();
            ReadRig();
            return;
        }
        if (Locks.Count > 0) { Bones.Manual = true; Bones.Game = false; Bones.Held = false; }
        else if (Model != null && Rig != null && HeldHair.Suits(Hair.RigPoints(Model, Rig), Rig)) UseHeld();
        else UseGameBest();
        UpdateBones();
    }

    /// <summary>0.2.15: the hair on the game's side hair skeleton, its long front hair held (HeldHair), the rest as made. Call
    /// UpdateBones after.</summary>
    public void UseHeld()
    {
        Bones.Game = true; Bones.Held = true; Bones.Manual = false; Placing = false; GameSkelAuto = false;
        Bones.GameSkel = HeldHair.Skel;
        KeepHairWeights = false;
        _boneWant = "";
    }

    /// <summary>The hair on the game hairstyle that fits it best (again), weights by height. Call UpdateBones after.</summary>
    public void UseGameBest()
    {
        Bones.Game = true; Bones.Held = false; Bones.Manual = false; Placing = false; GameSkelAuto = true; Edit.Hair.Bands = true;
        KeepHairWeights = false;
        _boneWant = "";
    }

    /// <summary>0.1.28: the weights stay the hair's own when it goes on a game skeleton (a hair that already rides that
    /// hairstyle's bones: a port or a mashup) - not made fresh.</summary>
    public bool KeepHairWeights;

    /// <summary>0.1.28: a hair whose weights already ride game hairstyle skel's bones: that skeleton is loaded with it (the EST
    /// edit alone) and its weights are kept - moveOthers: weights on any other hairstyle's bones go onto the nearest of its bones.</summary>
    public void UseGameSkelKeeping(int skel, bool moveOthers)
    {
        if (skel <= 0) return;
        BonesOn = true; Placing = false;
        Bones.Game = true; Bones.Held = false; Bones.Manual = false; Bones.GameSkel = skel; GameSkelAuto = false;
        KeepHairWeights = true;
        Edit.Whole.Source = moveOthers ? HairSource.Moved : HairSource.Own;
        _boneWant = "";
        UpdateBones();
    }
    /// <summary>0.1.16, the refit: your body mod's shapes for this piece's slot (Neolithe's Chest XS - L, Almond / Hazelnut...,
    /// Default / Neobelly / Buff; Legs Small - Large), the one your body has on, and the ones the piece fits best (by its skin,
    /// else its cloth) - best first.</summary>
    public List<SizeOption> Sizes = new();
    public string SizesMod = "", SizesNote = "";
    public int YourSize = -1;
    public List<(int idx, double score, string kind)> MadeFor = new();
    public int SizesDone;
    public bool SizesBusy;
    string _sizesRoot = "", _sizesModDir = "", _sizesGamePath = "";
    /// <summary>The piece carries enough skin of its own to stand in for the body it was made on.</summary>
    public bool OwnSkin;
    /// <summary>With "the body inside this piece": how much of the cloth has that skin near it (0-1).</summary>
    public float SelfCover = 1f;
    RefitField? _refit;
    string _refitWant = "";
    public bool RefitLoading => Edit.RefitOn && Refit == null;
    /// <summary>The refit for the shapes picked now (null while it loads, or when none).</summary>
    public RefitField? Refit => Edit.RefitOn && _refit != null && _refit.Key == RefitKey(Edit) ? _refit : null;
    static string RefitKey(EditSettings e) => e.RefitFrom + ">" + e.RefitTo;
    IReadOnlyList<WornModel> _wearing = Array.Empty<WornModel>();

    readonly NearestCache _cache = new();
    BodySurface? _cacheBody;
    Task? _task;
    CancellationTokenSource? _cts;
    DateTime _changedAt = DateTime.MaxValue;
    int _previewN;
    string _previewDir;

    public Session(Plugin p)
    {
        _p = p;
        _previewDir = Path.Combine(p.ConfigDir, "preview");
        Directory.CreateDirectory(_previewDir);
        foreach (var f in Directory.EnumerateFiles(_previewDir)) { try { File.Delete(f); } catch { } }
    }

    public void Open(WornModel item, IReadOnlyList<WornModel>? wearing = null)
    {
        Close();
        if (wearing != null) _wearing = wearing.ToList();
        Seams = null;
        OtherSkin = null; OtherSkinLabel = "";
        Rig = null; RigNote = ""; RigBusy = false; HairCheckAsOpened = null;
        Was = null; AsSaved = false; _savedState = null; OldBones = null; BonesFrom = null; _keepSource = null; _wasSkel = -1;
        BonesOn = false; BonePlan = null; BoneFiles = null; BoneNote = ""; BoneBusy = false; _boneTpl = null; _boneTplFor = ""; _boneWant = "";
        _gameBones = null;
        GameFits = null; _gameFitsRig = null; GameFitsBusy = false; GameSkelAuto = true; KeepHairWeights = false;
        _src.Clear();
        Bones = _p.Config.HairBones?.Clone() ?? new HairBoneSettings();
        Bones.ResetTune();                    // how it moves is this hair's own: every hair starts as it is
        Locks = new(); LockSel = -1; Placing = false; AutoBusy = false; _lockUndo.Clear();
        if (_p.Config.HairLocks != null && _p.Config.HairLocks.TryGetValue(LockKey(item), out var saved))
            Locks = saved.Select(HairLock.FromSave).Where(l => l.Points.Count >= 2).ToList();
        Sizes = new(); SizesMod = ""; SizesNote = ""; YourSize = -1; MadeFor = new(); SizesDone = 0; SizesBusy = false; OwnSkin = false; SelfCover = 1f;
        try
        {
            Original = File.ReadAllBytes(item.FullPath);
            Model = MdlFile.Read(Original);
            _repairSaved = false;
            DiskSha = BackupStore.Sha(Original);
            Item = item;
            Edit = new EditSettings { Slot = item.SlotName };
            var c = _p.Config;
            Edit.Yas.FadeStart = c.FadeStartCm / 100f;
            Edit.Yas.FadeEnd = c.FadeEndCm / 100f;
            Edit.Yas.Allow8 = c.Allow8;
            // 0.1.15: every slider tops out at 100%
            Edit.Yas.Master = Math.Clamp(c.MasterJiggle, 0f, 1f);
            foreach (var (k, v) in c.Strength)
                if (Enum.TryParse<YasRegion>(k, out var r)) Edit.Yas.Strength[r] = Math.Clamp(v, 0f, 1f);
            Last = null; _asOpened = new EditResult { Bytes = Original }; Error = ""; Status = NeedsRepair ? RepairHint : $"Opened {item.Label}."; SavedAt = null; OpenedAt = DateTime.UtcNow;
            _cache.Clear();
            _p.BodyFor(item.Race);
            // no seam matching of any kind (0.1.14)
            LoadOtherSkin(item);
            LoadSizes(item);
            if (item.SlotName == "Hair") FindBones(item);
            if (item.SlotName == "Head") LoadHatHair(item);
        }
        catch (Exception e)
        {
            Item = null; Model = null;
            Error = "Can't open this model: " + e.Message;
        }
    }

    public void Close()
    {
        _cts?.Cancel();
        _p.Penumbra.StopPreview();
        if (Item != null) _p.Penumbra.RedrawPlayer();
        Item = null; Model = null; Last = null; _asOpened = null; ShowingOriginal = false; EditedAt = null;
        TuckOn = false; Tucked = null; _tuckKey = ""; _tuckPreview.Clear(); TuckNote = ""; TuckBusy = false;
        MergeFrom = null; MergeFiles.Clear(); MergedLabels.Clear(); _mergePreview.Clear(); _beforeMerge = null; MergeNote = "";
    }

    // ------------------------------------------------------------------ 0.2.21: bones Tailor gave this hair before
    /// <summary>Looks (in the background) for what Tailor saved with this hair: opens with those bones and settings, from the
    /// hair as it was before them. Then reads your hair bones.</summary>
    void FindBones(WornModel item)
    {
        var disk = Original;
        string modRoot = Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir);
        RigBusy = true; RigNote = "Looking for the bones Tailor gave this hair...";
        Task.Run(() =>
        {
            HairMemory? found = null; MdlFile? model = null;
            try
            {
                found = HairMemory.Find(_p.Backups, modRoot, item.ModDir, item.RelPath, disk);
                if (found?.Saved != null) model = MdlFile.Read(found.Was.Model!);
            }
            catch (Exception e) { found = null; Plugin.Log.Warning(e, "Tailor: couldn't read what was saved with this hair"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                RigBusy = false; RigNote = "";
                if (found?.Saved is { } s && model != null && !Edit.Any)
                {
                    StartFrom(found.Was, found.Was.Model!, model);
                    var yas = Edit.Yas;
                    Edit = s.Edit; Edit.Slot = item.SlotName;
                    if (!Edit.Yas.Enabled) Edit.Yas = yas;
                    Bones = s.Bones; BonesOn = s.On; KeepHairWeights = s.KeepWeights; GameSkelAuto = false;
                    if (Bones.Manual) Locks = s.Locks.Select(HairLock.FromSave).Where(l => l.Points.Count >= 2).ToList();
                    BonesFrom = found.When;
                    _keepSource = Edit.Whole.Source;
                    _repairSaved = true;
                    _savedState = State(); AsSaved = true;
                }
                else if (found is { Saved: null }) OldBones = found;
                ReadRig();
            });
        });
    }

    /// <summary>The edits start from these bytes (was: the mod they belong to; null: as it is on disk).</summary>
    void StartFrom(HairWas? was, byte[] bytes, MdlFile model)
    {
        Was = was; Original = bytes; Model = model;
        _src.Clear(); _cache.Clear(); _boneTpl = null; _boneTplFor = ""; _boneWant = ""; _wasSkel = -1;
        GameFits = null; _gameFitsRig = null; HairCheckAsOpened = null; Rig = null;
    }

    SavedHair Saveable(EditSettings e) => new()
    {
        On = BonesOn, KeepWeights = KeepHairWeights, Edit = e, Bones = Bones.Clone(), Locks = Bones.Manual ? Locks.Select(l => l.ToSave()).ToList() : new(),
    };
    string State() => Saveable(Edit).ToJson();

    /// <summary>Bones from an older Tailor: starts from the hair as it was before them (on), or as it is in the mod (off).</summary>
    bool UseOldBones(bool on)
    {
        if (OldBones is not { } old || Item is not { } item || on == (Was != null)) return false;
        try
        {
            var bytes = on && old.Was.Model != null ? old.Was.Model : File.ReadAllBytes(item.FullPath);
            if (!on && BackupStore.Sha(bytes) != DiskSha) return false;
            StartFrom(on ? old.Was : null, bytes, MdlFile.Read(bytes));
            return true;
        }
        catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't go back to the hair before its bones"); return false; }
    }

    /// <summary>Add hair bones unticked: none (Save takes off the ones Tailor gave it before).</summary>
    public void StopBones()
    {
        BonesOn = false; Placing = false;
        if (UseOldBones(false)) { if (Edit.Whole.Source == HairSource.Held) Edit.Whole.Source = HairSource.Own; BonePlan = null; BoneFiles = null; ReadRig(); }
        else
        {
            if (Was != null && Edit.Whole.Source == HairSource.Fresh) Edit.Whole.Source = HairSource.Own;
            UpdateBones();
        }
    }

    /// <summary>Game thread: the file on disk a game path comes from - never Tailor's own preview copies, and with bones from
    /// before, the mod's files as they were without them. "": the game's own.</summary>
    string FileNow(string gamePath)
    {
        if (gamePath.Length == 0) return "";
        string f = _p.Penumbra.ResolvePlayer(gamePath);
        if (f.Length == 0 || Item == null) return f;
        try
        {
            string full = Path.GetFullPath(f), modRoot = Path.GetFullPath(Path.Combine(_p.Penumbra.ModDirectory(), Item.ModDir));
            bool preview = full.StartsWith(Path.GetFullPath(_previewDir), StringComparison.OrdinalIgnoreCase);
            bool inMod = full.StartsWith(modRoot.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            if (!preview && (Was == null || !inMod)) return f;
            return (Was ?? HairWas.AsIs(modRoot)).FileFor(gamePath);
        }
        catch { return ""; }
    }

    /// <summary>Game thread: your hair bones from the game, then (in the background) the hair's physics - which of them move -
    /// and what each part of the hair rides.</summary>
    public void ReadRig()
    {
        var item = Item;
        if (item == null || item.SlotName != "Hair") return;
        var rig = HairRigReader.Read(out var note, out var skels);
        if (rig == null) { Rig = null; RigNote = note; return; }
        // a hair made for another race sits in your race's shape (the same bend the body view uses)
        string charRace = _p.Donors.CharRace.Length > 0 ? _p.Donors.CharRace
            : Plugin.Objects.LocalPlayer is { } me ? Plugin.RaceCode(me.Customize, out _) : "";
        if (item.Race.Length > 0 && charRace.Length > 0 && item.Race != charRace) rig.ToRig = _p.Donors.Bender(item.Race, charRace);
        if (rig.Race.Length == 0) rig.Race = charRace;
        // with bones from before (or the preview's) on your character: the hair's own bones as they were without them
        int hairSet = Est.HairSetOf(item.GamePaths);
        bool worn = hairSet > 0 && Est.HairSetOf(_wearing.Where(w => w.SlotName == "Hair").SelectMany(w => w.GamePaths)) == hairSet;
        bool redo = worn && rig.Race.Length > 0 && rig.KaoKnown && (Was != null || (BonesOn && Rig != null));
        string wasSk = "", wasSkFile = "";
        if (redo)
        {
            if (Was == null) _wasSkel = Math.Max(0, Rig!.HairSkel);
            else if (Was.Options.HairEst(rig.Race, hairSet) is { } own) _wasSkel = Math.Max(0, own);
            else
            {
                _wasSkel = 0;
                try { if (Plugin.Data.GetFile(Est.HairPath)?.Data is { } est && Est.Read(est).TryGetValue((hairSet, int.Parse(rig.Race.Substring(1))), out int gs)) _wasSkel = gs; } catch { }
            }
            skels = new List<string>();
            if (_wasSkel > 0) { wasSk = Est.SkeletonPath(rig.Race, _wasSkel); skels.Add(wasSk); wasSkFile = FileNow(wasSk); }
        }
        int wasSkel = _wasSkel;
        // the hair's physics files, as Penumbra gives them to you (game thread), read below
        var phys = HairRigReader.PhysicsPaths(skels).Select(gp => (gp, file: redo ? FileNow(gp) : _p.Penumbra.ResolvePlayer(gp))).ToList();
        var bodySim = _p.Physics.Info.Loaded ? _p.Physics.Info.Simulated : null;
        var model = Model;
        RigBusy = true;
        RigNote = note.Length > 0 ? note : "Reading the hair's physics...";
        Task.Run(() =>
        {
            HashSet<string>? sim = null;
            if (redo)
            {
                var own = new List<GameHairBone>();
                try { if (wasSkel > 0 && ReadGameFile(wasSkFile, wasSk) is { } sk) own = GameHairSkeleton.Read(sk, rig.KaoRest, null); }
                catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't read the hair's own skeleton"); }
                rig = rig.WithOwn(own, own.Count > 0 ? wasSkel : 0, wasSk);
            }
            var files = new List<string>();
            foreach (var (gp, file) in phys)
            {
                byte[]? bytes = null;
                try { bytes = file.Length > 0 && File.Exists(file) ? File.ReadAllBytes(file) : Plugin.Data.GetFile(gp)?.Data; } catch { }
                if (bytes == null) continue;
                try
                {
                    var ph = PhybFile.Read(bytes);
                    (sim ??= new HashSet<string>(StringComparer.Ordinal)).UnionWith(PhysicsReport.Simulated(ph));
                    files.Add(file.Length > 0 ? file : gp);
                }
                catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: couldn't read the hair physics {gp}"); }
            }
            // vanilla hair (j_kami_*) is moved by the body's own physics file
            if (bodySim != null) (sim ??= new HashSet<string>(StringComparer.Ordinal)).UnionWith(bodySim);
            HairRigReader.SetMoving(rig, sim, string.Join(", ", files));
            rig.BodySim = bodySim;
            List<HairPartCheck>? check = null;
            try { if (model != null) check = Hair.Check(model, rig); } catch { }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                Rig = rig; RigBusy = false; HairCheckAsOpened = check;
                RigNote = note.Length > 0 ? note : "";
                if (BonesOn || Bones.Tuned) { _boneWant = ""; UpdateBones(); }
                Changed();
            });
        });
    }

    /// <summary>Game thread: (re)plans the new hair bones for the settings now and builds their files, in the background. The
    /// hair's weights are then made fresh on them.</summary>
    public void UpdateBones()
    {
        var item = Item; var rig = Rig; var model = Model;
        if (!BonesOn)
        {
            if (Edit.Whole.Source == HairSource.Held) Edit.Whole.Source = HairSource.Own;      // its bones go with it
            UpdateOwnTune();
            return;
        }
        if (item == null || model == null || !IsHair) return;
        if (rig == null) { BoneNote = RigBusy ? "Reading your hair bones first..." : "Your hair bones aren't read yet - Read my hair bones again."; return; }
        if (!rig.KaoKnown || rig.Race.Length == 0 || Est.Names(rig.Race) == null)
        { BoneNote = "Couldn't read your head bone or race - Read my hair bones again with your character drawn."; return; }
        int set = Est.HairSetOf(item.GamePaths);
        if (set <= 0) { BoneNote = "This hair's game path has no hairstyle number, so its skeleton can't be named."; return; }
        // the skeleton your hair loads now is only this hair's if it's the one you're wearing
        int wornSet = Est.HairSetOf(_wearing.Where(w => w.SlotName == "Hair").SelectMany(w => w.GamePaths));
        bool own = rig.HairSkel > 0 && rig.HairSkelPath.Length > 0 && wornSet == set;
        var settings = Bones.Clone();
        _p.Config.HairBones = settings.Clone();
        if (settings.Game)
        {
            if (GameSkelAuto)
            {
                // 0.1.28: the skeleton is the one that fits this hair best - once the game's skeletons are scored against it
                LoadGameSkels();
                LoadGameFits();
                if (GameSkels == null || GameFits == null || !ReferenceEquals(_gameFitsRig, rig))
                {
                    BonePlan = null; BoneFiles = null; _gameBones = null; BoneBusy = false; _boneWant = "";
                    BoneNote = FindingNote;
                    Changed();
                    return;
                }
                int best = BestGameSkel();
                if (best > 0) { Bones.GameSkel = best; settings.GameSkel = best; _p.Config.HairBones = settings.Clone(); }
            }
            UpdateGameBones(item, rig, settings, set);
            return;
        }
        var locks = settings.Manual ? Locks.Select(l => l.Clone()).ToList() : null;
        string want = $"{settings.Key}|{set}|{rig.Race}|{own}|{rig.HairSkel}|" + (locks == null ? "" : string.Join("#", locks.Select(l => l.Key))) + ChestKey(settings.Chest ? ChestShapes() : null);
        if (want == _boneWant && (BoneFiles != null || BoneBusy)) return;
        _boneWant = want;
        string tplFor = $"{rig.Race}|{set}|{own}|{rig.HairSkelPath}";
        var tplCached = _boneTplFor == tplFor ? _boneTpl : null;
        // Penumbra says which files the hair's skeleton and physics come from now (game thread)
        string ownPath = own ? rig.HairSkelPath : "", ownPhyPath = own ? Est.PhysicsPath(rig.Race, rig.HairSkel) : "";
        string ownFile = own ? FileNow(ownPath) : "", ownPhyFile = own ? FileNow(ownPhyPath) : "";
        int ownSkel = own ? rig.HairSkel : -1;
        bool gameEst = true;
        if (!own)
        {
            // a hair you aren't wearing: the skeleton its own mod gives the hairstyle, if it gives one
            try
            {
                var mo = Was ?? HairWas.AsIs(Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir));
                if (mo.Options.HairEst(rig.Race, set) is { } me)
                {
                    gameEst = false;
                    if (me > 0)
                    {
                        ownSkel = me; ownPath = Est.SkeletonPath(rig.Race, me); ownPhyPath = Est.PhysicsPath(rig.Race, me);
                        ownFile = mo.FileFor(ownPath);
                        ownPhyFile = mo.FileFor(ownPhyPath);
                    }
                }
            }
            catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't read the hair mod's options"); }
        }
        // 0.1.27: physics like a game hairstyle's - its files as Penumbra gives them (game thread)
        int like = settings.Like;
        string likeSkPath = like > 0 ? Est.SkeletonPath(rig.Race, like) : "", likePhPath = like > 0 ? Est.PhysicsPath(rig.Race, like) : "";
        string likeSkFile = like > 0 ? FileNow(likeSkPath) : "", likePhFile = like > 0 ? FileNow(likePhPath) : "";
        var kaoRest = rig.KaoRest;
        var bodyHeads = rig.Bones.Values.ToDictionary(b => b.Name, b => b.Head, StringComparer.Ordinal);
        var chest = settings.Chest ? ChestShapes() : null;
        BoneBusy = true;
        BoneNote = "Working out the bones...";
        Task.Run(() =>
        {
            HairBonePlan? plan = null; HairBoneFiles? files = null; string err = "";
            try
            {
                var pts = Hair.RigPoints(model, rig);
                tplCached ??= LoadBoneTemplates(rig.Race, set, ownSkel, ownPath, ownFile, ownPhyPath, ownPhyFile, gameEst);
                int skel = tplCached.OwnSkel > 0 ? tplCached.OwnSkel : set;
                plan = locks != null ? HairBonePlan.FromLocks(pts, rig.KaoRest, skel, settings, locks) : HairBonePlan.Make(pts, rig.KaoRest, skel, settings);
                var tplUse = tplCached;
                if (like > 0)
                {
                    var lph = ReadGameFile(likePhFile, likePhPath) ?? throw new InvalidDataException($"the game has no physics for hair skeleton h{like:D4}");
                    List<Vector3>? roots = null;
                    try
                    {
                        var lsk = ReadGameFile(likeSkFile, likeSkPath);
                        if (lsk != null)
                            roots = GameHairSkeleton.Lines(GameHairSkeleton.Read(lsk, kaoRest, null), PhybDoc.Read(lph), bodyHeads).Select(l => l?[0] ?? new Vector3(0, -10, 0)).ToList();
                    }
                    catch { }
                    tplUse = tplCached.With(lph, roots, $"the game's hair skeleton h{like:D4}");
                }
                if (chest != null) { tplUse = tplUse.With(tplUse.LikePhyb, tplUse.LikeRoots, tplUse.LikeFrom); tplUse.ChestShapes = chest; }
                if (plan.Chains.Count > 0) files = HairBoneBuilder.Build(plan, settings, rig.Race, set, tplUse);
            }
            catch (Exception e) { err = e.Message; Plugin.Log.Warning(e, "Tailor: couldn't make the hair bones"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item || _boneWant != want) return;
                BoneBusy = false;
                if (tplCached != null) { _boneTpl = tplCached; _boneTplFor = tplFor; }
                BonePlan = plan; BoneFiles = files; _gameBones = null;
                BoneNote = err.Length > 0 ? "Couldn't make the bones: " + err : plan != null && plan.Chains.Count == 0 ? plan.Note : "";
                // the hair goes on its new bones: made fresh (stiff at each lock's root, freer down it)
                if (files != null) { Edit.Whole.Source = _keepSource ?? HairSource.Fresh; _keepSource = null; }      // opened again: the weights it was saved with
                Changed();
            });
        });
    }

    /// <summary>0.1.29, game thread: no new bones - but how the hair moves on the bones it has may be changed (Movement): its
    /// own physics file with the changes, saved into the hair's mod (the skeleton and the EST stay as they are).</summary>
    void UpdateOwnTune()
    {
        var item = Item; var rig = Rig;
        var settings = Bones.Clone();
        if (item == null || rig == null || !IsHair || !settings.Tuned)
        {
            BoneBusy = false; BoneNote = "";
            if (BoneFiles is { PhybOnly: true }) BoneFiles = null;
            _boneWant = "";
            Changed();
            return;
        }
        int skel = OwnHairSkel, set = Est.HairSetOf(item.GamePaths);
        if (skel <= 0 || set <= 0)
        {
            BoneFiles = null; BoneBusy = false; _boneWant = "";
            BoneNote = rig.HairSkel > 0 ? "Wear this hair to change how it moves (its physics is read from your character)."
                                        : "This hair has no bones of its own to move - give it some first (Bones).";
            Changed();
            return;
        }
        string want = $"own|{settings.TuneKey}|{skel}|{rig.Race}" + ChestKey(settings.Chest ? ChestShapes() : null);
        if (want == _boneWant && (BoneFiles != null || BoneBusy)) return;
        _boneWant = want;
        string phPath = Est.PhysicsPath(rig.Race, skel), phFile = SrcFile(phPath);
        var chest = settings.Chest ? ChestShapes() : null;
        BoneBusy = true;
        BoneNote = "";
        Task.Run(() =>
        {
            HairBoneFiles? files = null; string err = "";
            try
            {
                var ph = Src(phFile, phPath) ?? throw new InvalidDataException($"hair skeleton h{skel:D4} has no physics file");
                var doc = PhybDoc.Read(ph);
                int chains = PhybTune.Apply(doc, settings, null, chest);
                if (chains == 0) throw new InvalidDataException("its physics moves no hair bones");
                files = new HairBoneFiles { Race = rig.Race, HairSet = set, Skel = skel, Phyb = doc.Write(), Added = true, PhybOnly = true, Bones = chains, Made = $"the physics of hair skeleton h{skel:D4}, changed" };
            }
            catch (Exception e) { err = e.Message; Plugin.Log.Warning(e, "Tailor: couldn't change the hair's physics"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item || _boneWant != want) return;
                BoneBusy = false;
                BonePlan = null; _gameBones = null; BoneFiles = files;
                BoneNote = err.Length > 0 ? "Couldn't change how it moves: " + err : "";
                Changed();
            });
        });
    }

    /// <summary>0.1.25, game thread: the hair goes on a game hairstyle's skeleton - its bones read (as Penumbra gives you the
    /// file) and placed on your head; the files: the EST edit alone.</summary>
    void UpdateGameBones(WornModel item, HairRig rig, HairBoneSettings settings, int set)
    {
        if (settings.GameSkel <= 0)
        {
            BonePlan = null; BoneFiles = null; _gameBones = null; BoneBusy = false; _boneWant = "";
            BoneNote = "Pick one of the game's hair skeletons.";
            Changed();
            return;
        }
        int gs = settings.GameSkel;
        // 0.2.17: the bones the hair came with stay: their skeletons, by the bones' names
        var came = settings.Held && Model != null ? HeldHair.OwnSkels(Model) : new List<int>();
        var model = Model;
        string want = $"{settings.Key}|{set}|{rig.Race}|game|{string.Join(",", came)}{(settings.Held && model != null && HeldHair.MadeForBack(model) ? "b" : "")}" + ChestKey(settings.Chest ? ChestShapes() : null);
        if (want == _boneWant && (BoneFiles != null || BoneBusy)) return;
        _boneWant = want;
        string skPath = Est.SkeletonPath(rig.Race, gs), phPath = Est.PhysicsPath(rig.Race, gs);
        string skFile = SrcFile(skPath), phFile = SrcFile(phPath);
        string backSk = Est.SkeletonPath(rig.Race, HeldHair.BackSkel), backPh = Est.PhysicsPath(rig.Race, HeldHair.BackSkel);
        string backSkFile = settings.Held ? SrcFile(backSk) : "", backPhFile = settings.Held ? SrcFile(backPh) : "";
        var cameFiles = came.Select(n => (n, sk: Est.SkeletonPath(rig.Race, n), ph: Est.PhysicsPath(rig.Race, n))).Select(x => (x.n, x.sk, x.ph, skFile: SrcFile(x.sk), phFile: SrcFile(x.ph))).ToList();
        var kao = rig.KaoRest;
        var chest = settings.Chest ? ChestShapes() : null;
        BoneBusy = true;
        BoneNote = "Reading the game's skeleton...";
        Task.Run(() =>
        {
            List<GameHairBone>? bones = null; HairBoneFiles? files = null; string err = "";
            try
            {
                var sk = Src(skFile, skPath) ?? throw new InvalidDataException($"the game has no hair skeleton h{gs:D4} for your race");
                var ph = Src(phFile, phPath);
                if (settings.Held)
                {
                    // 0.2.15: the side hair's bones and the back hair's; which files it needs shows once its weights are made
                    if (ph == null) throw new InvalidDataException($"skeleton h{gs:D4} has no physics");
                    var sk2 = Src(backSkFile, backSk) ?? throw new InvalidDataException($"the game has no hair skeleton h{HeldHair.BackSkel:D4} for your race");
                    var ph2 = Src(backPhFile, backPh) ?? throw new InvalidDataException($"skeleton h{HeldHair.BackSkel:D4} has no physics");
                    var from = new List<HeldHair.Source> { new() { Skel = gs, Sklb = sk, Phyb = ph }, HeldHair.BackFor(model, sk2, ph2) };
                    foreach (var x in cameFiles)
                    {
                        // one that can't be used is left out: hair on it is held, or rides your head
                        try
                        {
                            if (Src(x.skFile, x.sk) is not { } sk3 || Src(x.phFile, x.ph) is not { } ph3) continue;
                            var more = new HeldHair.Source { Skel = x.n, Sklb = sk3, Phyb = ph3 };
                            var theirs = HeldHair.Bones(new[] { more }, kao);
                            if (!theirs.Any(b => b.Moves)) continue;
                            HeldHair.Files(rig.Race, set, from.Append(more).ToList(), from.Append(more).SelectMany(y => HeldHair.Bones(new[] { y }, kao)).Select(b => b.Name).ToHashSet(), null);
                            from.Add(more);
                        }
                        catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: hair skeleton h{x.n:D4} left out"); }
                    }
                    bones = HeldHair.Bones(from, kao);
                    Action<PhybDoc>? tune = settings.Tuned ? d => PhybTune.Apply(d, settings, null, chest) : null;
                    files = HeldHair.Files(rig.Race, set, from, new HashSet<string>(), tune);
                    files.HeldFor = rides => HeldHair.Files(rig.Race, set, from, rides, tune);
                }
                else
                {
                    HashSet<string>? sim = null;
                    try { if (ph != null) sim = PhybDoc.Read(ph).Simulated(); } catch { }
                    bones = GameHairSkeleton.Read(sk, kao, sim ?? new HashSet<string>(StringComparer.Ordinal));
                    int moving = bones.Count(b => b.Moves && b.Name.StartsWith("j_ex_h", StringComparison.Ordinal));
                    if (moving == 0) throw new InvalidDataException($"skeleton h{gs:D4}'s physics moves none of its bones");
                    if (settings.Tuned)
                    {
                        // its movement changed: the hair gets its own copy of that skeleton (under the hairstyle's own number) and
                        // a physics file with the changes - the game's hairstyle stays as it is
                        if (ph == null) throw new InvalidDataException($"skeleton h{gs:D4} has no physics to change");
                        var doc = PhybDoc.Read(ph);
                        PhybTune.Apply(doc, settings, null, chest);
                        files = new HairBoneFiles { Race = rig.Race, HairSet = set, Skel = set, GameSkel = gs, Sklb = sk, Phyb = doc.Write(), Bones = moving,
                                                    Made = $"a copy of the game's hair skeleton h{gs:D4}, its movement changed" };
                    }
                    else files = new HairBoneFiles { Race = rig.Race, HairSet = set, Skel = gs, GameSkel = gs, EstOnly = true, Bones = moving, Made = $"the game's hair skeleton h{gs:D4}" };
                }
            }
            catch (Exception e) { err = e.Message; Plugin.Log.Warning(e, "Tailor: couldn't read the game's hair skeleton"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item || _boneWant != want) return;
                BoneBusy = false;
                BonePlan = null; BoneFiles = files; _gameBones = bones;
                BoneNote = err.Length > 0 ? "Couldn't use that skeleton: " + err : "";
                if (files != null && !KeepHairWeights) Edit.Whole.Source = _keepSource ?? (settings.Held ? HairSource.Held : HairSource.Fresh);
                if (files != null) _keepSource = null;
                Changed();
            });
        });
    }

    // ------------------------------------------------------------------ locks placed by hand (0.1.19)
    static string LockKey(WornModel w) => (w.ModDir + "|" + w.RelPath).Replace('\\', '/').ToLowerInvariant();

    /// <summary>Before changing the locks: what Undo goes back to.</summary>
    public void LocksBefore()
    {
        _lockUndo.Add(Locks.Select(l => l.Clone()).ToList());
        if (_lockUndo.Count > 40) _lockUndo.RemoveAt(0);
    }

    /// <summary>Before changing lock i, as it was (prior): what Undo goes back to.</summary>
    public void LocksBefore(int i, HairLock prior)
    {
        var snap = Locks.Select(l => l.Clone()).ToList();
        if (i >= 0 && i < snap.Count) snap[i] = prior.Clone();
        _lockUndo.Add(snap);
        if (_lockUndo.Count > 40) _lockUndo.RemoveAt(0);
    }

    /// <summary>A change that didn't happen after all (a click on a dot without a drag): no Undo step for it.</summary>
    public void LocksUnchanged() { if (_lockUndo.Count > 0) _lockUndo.RemoveAt(_lockUndo.Count - 1); }

    public bool CanUndoLocks => _lockUndo.Count > 0;

    public void UndoLocks()
    {
        if (_lockUndo.Count == 0) return;
        Locks = _lockUndo[^1];
        _lockUndo.RemoveAt(_lockUndo.Count - 1);
        if (LockSel >= Locks.Count) LockSel = Locks.Count - 1;
        LocksChanged();
    }

    /// <summary>After changing the locks: kept for this hair, and the bones made again (the weights follow).</summary>
    public void LocksChanged()
    {
        if (Item != null)
        {
            _p.Config.HairLocks ??= new();
            string key = LockKey(Item);
            if (Locks.Count == 0) _p.Config.HairLocks.Remove(key);
            else _p.Config.HairLocks[key] = Locks.Select(l => l.ToSave()).ToList();
            _p.SaveConfig();
        }
        UpdateBones();
    }

    HairLock NewLock() => LockSel >= 0 && LockSel < Locks.Count ? Locks[LockSel] : new HairLock { Swing = Bones.Swing };

    /// <summary>A new lock where the hair was clicked (pts: the hair's points as the body view shows them - your shape): it runs
    /// down the middle of the hair from there. It takes the picked lock's follow, reach and swing.</summary>
    public void AddLockAt(IReadOnlyList<Vector3> pts, Vector3 at)
    {
        Placing = false;
        if (Locks.Count >= HairLock.MaxLocks) return;
        LocksBefore();
        Locks.Add(HairLock.At(pts, at, 0, NewLock()));
        LockSel = Locks.Count - 1;
        LocksChanged();
    }

    /// <summary>A copy of the picked lock on the other side of your head.</summary>
    public void MirrorLock()
    {
        if (LockSel < 0 || LockSel >= Locks.Count || Locks.Count >= HairLock.MaxLocks) return;
        LocksBefore();
        Locks.Add(Locks[LockSel].Mirrored(Rig?.KaoRest.Translation.X ?? 0f));
        LockSel = Locks.Count - 1;
        LocksChanged();
    }

    /// <summary>0.1.24: the picked lock back where the hair was made.</summary>
    public void ResetPose()
    {
        if (LockSel < 0 || LockSel >= Locks.Count || !Locks[LockSel].Posed) return;
        LocksBefore();
        Locks[LockSel].Pose = null;
        LocksChanged();
    }

    public void RemoveLock(int i)
    {
        if (i < 0 || i >= Locks.Count) return;
        LocksBefore();
        Locks.RemoveAt(i);
        if (LockSel == i) LockSel = -1; else if (LockSel > i) LockSel--;
        LocksChanged();
    }

    public void ClearLocks()
    {
        if (Locks.Count == 0) return;
        LocksBefore();
        Locks.Clear();
        LockSel = -1;
        LocksChanged();
    }

    /// <summary>The hand-placed locks replaced by the ones Auto finds (in the background), to move about from there.</summary>
    public void StartFromAuto()
    {
        var item = Item; var rig = Rig; var model = Model;
        if (item == null || rig == null || model == null || AutoBusy || !rig.KaoKnown) return;
        var settings = Bones.Clone();
        settings.Manual = false;
        int set = Math.Max(0, Est.HairSetOf(item.GamePaths));
        AutoBusy = true;
        Task.Run(() =>
        {
            HairBonePlan? plan = null; string err = "";
            try { plan = HairBonePlan.Make(Hair.RigPoints(model, rig), rig.KaoRest, set, settings); }
            catch (Exception e) { err = e.Message; Plugin.Log.Warning(e, "Tailor: couldn't work out the Auto locks"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                AutoBusy = false;
                if (plan == null || plan.Chains.Count == 0) { BoneNote = err.Length > 0 ? "Auto couldn't place locks: " + err : plan?.Note ?? ""; return; }
                LocksBefore();
                Locks = HairLock.FromPlan(plan, settings.Swing);
                LockSel = -1;
                LocksChanged();
            });
        });
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _src = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Game thread: where Penumbra gives you a game path from - "" for the game's own file, and for Tailor's own
    /// preview copies (a file must never be read back from its own preview: a change would pile onto itself).</summary>
    string SrcFile(string gamePath)
    {
        if (gamePath.Length == 0 || _src.ContainsKey(gamePath)) return "";
        return FileNow(gamePath);
    }

    /// <summary>Any thread: a skeleton or physics file as it was when this piece first needed it (kept until the piece closes).</summary>
    byte[]? Src(string file, string gamePath)
    {
        if (_src.TryGetValue(gamePath, out var have)) return have;
        var b = ReadGameFile(file, gamePath);
        if (b != null) _src[gamePath] = b;
        return b;
    }

    /// <summary>A file as Penumbra gives it (file: its path on disk, if any), else the game's (gp: its game path).</summary>
    static byte[]? ReadGameFile(string file, string gp)
    {
        try { return file.Length > 0 && File.Exists(file) ? File.ReadAllBytes(file) : gp.Length > 0 ? Plugin.Data.GetFile(gp)?.Data : null; }
        catch { return null; }
    }

    // ---------------------------------------------------------------- 0.2.3 / 0.2.4: shapes from your body that hair stays off
    List<BodyShape>? _chest; string _chestFor = ""; object? _chestBody, _chestRig;
    public string ChestNote = "";

    /// <summary>The fitted shapes as text, for the rebuild keys (a new body, breast size or race refits the hair).</summary>
    static string ChestKey(List<BodyShape>? c) => c == null ? "" : "|" + string.Join(";", c.Select(b => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"{b.Name}:{b.Offset.X:F3},{b.Offset.Y:F3},{b.Offset.Z:F3},{b.Offset2.X:F3},{b.Radius:F3}")));

    /// <summary>Shapes fitted to the body you have loaded (bent to your character's race first, as the game bends it), each on
    /// the bone that moves that part: breasts, upper chest, upper back, butt. Null: no body, or nothing could be fitted.</summary>
    public List<BodyShape>? ChestShapes()
    {
        var body = _p.Body; var rig = Rig;
        if (body == null || body.Empty || rig == null || rig.BodyRest.Count == 0) { ChestNote = "Needs your body (My body tab) and your character drawn."; return null; }
        var races = _p.BodyRaces;
        string bodyRace = races.Contains(rig.Race) ? rig.Race : races.FirstOrDefault() ?? rig.Race;
        string key = rig.Race + "|" + bodyRace;
        if (ReferenceEquals(body, _chestBody) && ReferenceEquals(rig, _chestRig) && key == _chestFor) return _chest;
        _chestBody = body; _chestRig = rig; _chestFor = key;
        Dictionary<string, Affine>? chain = null;
        if (bodyRace != rig.Race)
        {
            try { chain = BodyShapes.RaceChain(Plugin.Data.GetFile(HairSwap.PbdPath)?.Data, bodyRace, rig.Race); }
            catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't read the game's race shapes"); }
        }
        var shapes = BodyShapes.Fit(BodyPoints.Of(body, chain), rig.BodyRest, out var why);
        _chest = shapes.Count > 0 ? shapes : null;
        var parts = shapes.Select(x => x.Part).Distinct().ToList();
        ChestNote = _chest == null ? "Couldn't fit your body: " + why + "."
                  : $"Fitted to your body{(chain != null ? $" (as your race wears it)" : "")}: {string.Join(", ", parts)}." + (why.Length > 0 && parts.Count < 4 ? " Not fitted - " + why + "." : "");
        return _chest;
    }

    /// <summary>0.1.27: the locks of a game hairstyle's skeleton, copied as your own to edit (Myself), its physics with them.</summary>
    public void StartFromGame(int skel)
    {
        var item = Item; var rig = Rig;
        if (item == null || rig == null || AutoBusy || !rig.KaoKnown || skel <= 0) return;
        string skPath = Est.SkeletonPath(rig.Race, skel), phPath = Est.PhysicsPath(rig.Race, skel);
        string skFile = FileNow(skPath), phFile = FileNow(phPath);
        var kao = rig.KaoRest;
        var heads = rig.Bones.Values.ToDictionary(b => b.Name, b => b.Head, StringComparer.Ordinal);
        AutoBusy = true;
        Task.Run(() =>
        {
            List<HairLock>? locks = null; string err = "";
            try
            {
                var sk = ReadGameFile(skFile, skPath) ?? throw new InvalidDataException($"the game has no hair skeleton h{skel:D4} for your race");
                var ph = ReadGameFile(phFile, phPath) ?? throw new InvalidDataException($"skeleton h{skel:D4} has no physics");
                var doc = PhybDoc.Read(ph);
                locks = GameHairSkeleton.Locks(GameHairSkeleton.Read(sk, kao, doc.Simulated()), doc, heads);
                if (locks.Count == 0) throw new InvalidDataException($"skeleton h{skel:D4}'s physics has no locks");
            }
            catch (Exception e) { err = e.Message; Plugin.Log.Warning(e, "Tailor: couldn't copy the game's hair skeleton"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                AutoBusy = false;
                if (locks == null) { BoneNote = "Couldn't copy that skeleton: " + err; return; }
                LocksBefore();
                Locks = locks;
                LockSel = -1;
                Bones.Manual = true; Bones.Game = false; Bones.Held = false; Bones.Like = skel;
                LocksChanged();
            });
        });
    }

    /// <summary>Background: what the hair's files are made from - its own skeleton and physics (as Penumbra gives them, else the
    /// game's), a game hair skeleton of your race with physics (its format), and your body's skeleton (its types, last resort).</summary>
    static HairBoneTemplates LoadBoneTemplates(string race, int set, int ownSkel, string ownPath, string ownFile, string ownPhyPath, string ownPhyFile, bool gameEst)
    {
        byte[]? Get(string file, string gp)
        {
            try { return file.Length > 0 && File.Exists(file) ? File.ReadAllBytes(file) : gp.Length > 0 ? Plugin.Data.GetFile(gp)?.Data : null; }
            catch { return null; }
        }
        byte[]? ownSk = ownSkel > 0 ? Get(ownFile, ownPath) : null, ownPh = ownSkel > 0 ? Get(ownPhyFile, ownPhyPath) : null;
        return HairBoneTemplates.Load(race, set, ownSkel, ownSk, ownPh, gameEst, gp => Get("", gp), e => Plugin.Log.Warning(e, "Tailor: couldn't read the game's hair skeletons"));
    }

    /// <summary>Your body mod's shapes for this piece's slot, and which the piece fits best (in the background).</summary>
    void LoadSizes(WornModel item)
    {
        string code = item.SlotName == "Chest" ? "top" : item.SlotName == "Legs" ? "dwn" : "";
        if (code.Length == 0) return;
        string modDir = _p.Penumbra.ModDirectory();
        if (modDir.Length == 0) return;
        string root = "", rel = "", gamePath = "";
        if (_p.Config.BodyWorn)
        {
            var wb = _p.WornBody.Where(w => w.Slot == item.SlotName).OrderBy(w => w.Race == item.Race ? 0 : 1).FirstOrDefault();
            if (wb == null) { SizesNote = "My body tab: use the body you're wearing, to refit to its shapes."; return; }
            var full = Path.GetFullPath(wb.File);
            var md = Path.GetFullPath(modDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            if (!full.StartsWith(md, StringComparison.OrdinalIgnoreCase)) return;
            var inside = full.Substring(md.Length).Replace('\\', '/');
            int cut = inside.IndexOf('/');
            if (cut < 0) return;
            root = Path.Combine(modDir, inside.Substring(0, cut)); rel = inside.Substring(cut + 1); gamePath = wb.GamePath;
            SizesMod = wb.ModName;
        }
        else
        {
            var f = _p.Config.BodyFiles.FirstOrDefault(x => BodySurface.SlotOfName(x) == item.SlotName);
            if (f == null || _p.Config.BodyModDir.Length == 0) return;
            root = Path.Combine(modDir, _p.Config.BodyModDir); rel = f.Replace('\\', '/');
            gamePath = $"chara/equipment/e0000/model/{item.Race}e0000_{code}.mdl";
            SizesMod = _p.Config.BodyModDir;
        }
        var piece = Model;
        if (piece == null) return;
        SizesBusy = true;
        var others = _p.Config.OtherBodies.ToList();
        bool ownSkin = RefitField.SkinPoints(piece) >= 200;
        OwnSkin = ownSkin;
        Task.Run(() =>
        {
            List<SizeOption> sizes;
            try { sizes = SizeOptions.For(root, gamePath); }
            catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't read the body mod's options"); sizes = new(); }
            int yours = sizes.FindIndex(o => string.Equals(o.RelPath, rel, StringComparison.OrdinalIgnoreCase));
            // 0.2.0: the shapes of the other body packs you added (TBSE next to W25, Bibo+ next to Neolithe ...)
            string wornRoot = Path.GetFullPath(root).TrimEnd('\\', '/');
            foreach (var mod in others)
            {
                string r2 = Path.Combine(modDir, mod);
                if (string.Equals(Path.GetFullPath(r2).TrimEnd('\\', '/'), wornRoot, StringComparison.OrdinalIgnoreCase)) continue;
                try { foreach (var o in SizeOptions.For(r2, gamePath)) sizes.Add(o with { Mod = mod }); }
                catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: couldn't read the body pack {mod}"); }
            }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                Sizes = sizes; YourSize = yours; _sizesRoot = root; _sizesModDir = modDir; _sizesGamePath = gamePath;
                SizesNote = sizes.Count < 2 && !(ownSkin && sizes.Count == 1) ? $"{SizesMod} has no other shapes for this slot." : "";
            });
            if (sizes.Count < 2 && !(ownSkin && sizes.Count == 1)) { _p.Framework.RunOnFrameworkThread(() => { if (Item == item) SizesBusy = false; }); return; }
            var scores = new List<(int, double, string)>();
            for (int i = 0; i < sizes.Count; i++)
            {
                try
                {
                    var shape = MdlFile.Read(File.ReadAllBytes(ShapeFile(root, modDir, sizes[i].Key)));
                    var (sc, kind) = RefitField.Fit(piece, shape);
                    scores.Add((i, sc, kind));
                }
                catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: couldn't read the shape {sizes[i].Label}"); }
                int done = i + 1;
                _p.Framework.RunOnFrameworkThread(() => { if (Item == item) SizesDone = done; });
                if (Item != item) return;
            }
            var best = scores.OrderBy(x => x.Item2).ThenBy(x => x.Item1).ToList();
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                MadeFor = best; SizesBusy = false;
                if (Edit.RefitFrom.Length > 0) return;
                // made for a body that isn't among the shapes (its skin is off every one of them by more than a
                // millimetre): the body inside the piece is the better guess
                if (ownSkin && (best.Count == 0 || best[0].Item3 != "skin" || best[0].Item2 > 0.001)) Edit.RefitFrom = RefitField.Self;
                else if (best.Count > 0) Edit.RefitFrom = Sizes[best[0].Item1].Key;
            });
        });
    }

    // ------------------------------------------------------------------ a hat over the hair you wear (0.2.1)
    /// <summary>The points of the hair you're wearing (without the parts that hide under hats), for a hat piece. Null: no
    /// modded hair on, or not read yet.</summary>
    public List<Vector3>? HatHair;
    // ---------------------------------------------------------------- 0.2.1: this hairstyle on another race
    public string SwapRace = "";
    public int SwapHair;
    public bool SwapFit = true, SwapEars, SwapKeepEars, SwapBusy, SwapOk;
    public string SwapNote = "";
    public List<int> SwapHairs = new();

    /// <summary>The race and hairstyle number the open hair is made for (from its game path).</summary>
    public (string race, int hair)? HairMadeFor()
    {
        if (Item == null) return null;
        foreach (var g in Item.GamePaths)
        {
            var m = System.Text.RegularExpressions.Regex.Match(g.Replace('\\', '/'), @"chara/human/(c\d{4})/obj/hair/h(\d{4})/model/", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success) return (m.Groups[1].Value.ToLowerInvariant(), int.Parse(m.Groups[2].Value));
        }
        return null;
    }

    public void SetSwapRace(string race)
    {
        SwapRace = race; SwapNote = "";
        try { SwapHairs = HairSwap.HairsOf(race, p => { try { return Plugin.Data.FileExists(p); } catch { return false; } }); }
        catch { SwapHairs = new List<int>(); }
        int own = HairMadeFor()?.hair ?? 0;
        if (!SwapHairs.Contains(SwapHair)) SwapHair = SwapHairs.Contains(own) ? own : SwapHairs.FirstOrDefault();
        // 0.2.4: cat to cat across men and women: the game's own ears of the new one fit best, so that's the starting choice
        var from = HairMadeFor()?.race ?? "";
        if (HairSwap.IsCat(race) && HairSwap.IsCat(from) && !HairSwap.SameSex(from, race)) SwapEars = true;
    }

    /// <summary>Makes the open hairstyle for another race and adds it to the same mod (with a backup set). Works from the
    /// hair as it is saved in the mod.</summary>
    public void MakeSwap()
    {
        if (Item == null || SwapBusy) return;
        var src = HairMadeFor();
        if (src == null) { SwapOk = false; SwapNote = "This doesn't look like a hairstyle from a mod."; return; }
        if (SwapRace.Length == 0 || SwapHair <= 0) { SwapOk = false; SwapNote = "Pick a race and a hairstyle number first."; return; }
        var item = Item;
        string modRoot = Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir);
        var o = new HairSwapOptions { ToRace = SwapRace, ToHair = SwapHair, FitHead = SwapFit, AddEars = SwapEars, KeepEars = SwapKeepEars };
        SwapBusy = true; SwapOk = false; SwapNote = "Working on it...";
        Task.Run(() =>
        {
            string note; bool ok = false;
            try
            {
                var plan = HairSwapSave.Plan(modRoot, src.Value.race, src.Value.hair, o, gp => { try { return Plugin.Data.GetFile(gp)?.Data; } catch { return null; } }, BackupStore.Sha);
                _p.Backups.SaveSet(modRoot, item.ModDir, item.ModName, plan.Files, plan.Expect, $"hairstyle {src.Value.hair} put on {HairSwap.RaceName(o.ToRace)} as {o.ToHair}");
                var r = plan.Results[0];
                var parts = new List<string> { $"Done. {item.ModName} now has this hairstyle for {HairSwap.RaceName(o.ToRace)}, as hairstyle {o.ToHair}." };
                parts.Add(r.Physics);
                if (r.Fitted) parts.Add(r.PokesBent > 0 ? $"Fitted to the new head: {r.PokesBent} spots where the scalp would have shown through, {r.PokesFitted} left." : "Fitted to the new head.");
                if (r.EarsAdded > 0) parts.Add("The game's ears were added; hats hide them like the game's own.");
                if (r.EarsRemoved > 0) parts.Add("The cat ears in it were taken out.");
                if (r.Rebound.Count > 0) parts.Add($"{r.Rebound.Count} bone{(r.Rebound.Count == 1 ? "" : "s")} that race doesn't have handed over to the nearest one it does.");
                parts.AddRange(r.Notes);
                parts.Add(plan.Options.Count == 1 ? $"It's in the option \"{plan.Options[0]}\" - keep that one picked." : $"It's in {plan.Options.Count} options, beside each version of the hairstyle.");
                if (plan.Skipped.Count > 0) parts.Add($"Left alone ({plan.Skipped.Count}): options that already have the mod's own version for that race.");
                parts.Add("To take it out again: Backups.");
                note = string.Join(" ", parts.Where(x => x.Length > 0));
                ok = true;
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or MdlException)
            {
                note = e.Message;
            }
            catch (Exception e)
            {
                Plugin.Log.Error(e, "Tailor: hairstyle swap");
                note = "Couldn't make the swap: " + e.Message;
            }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (ok) { try { _p.Penumbra.ReloadMod(item.ModDir); } catch (Exception e) { Plugin.Log.Error(e, "Tailor: reloading the mod"); } }
                SwapBusy = false; SwapOk = ok; SwapNote = note;
            });
        });
    }

    public string HatHairLabel = "";
    HatFit.Fit? _hatFit; string _hatFitKey = "";

    void LoadHatHair(WornModel item)
    {
        HatHair = null; HatHairLabel = ""; _hatFit = null; _hatFitKey = "";
        var w = _wearing.FirstOrDefault(x => x.SlotName == "Hair");
        if (w == null) return;
        Task.Run(() =>
        {
            List<Vector3>? pts = null;
            try { pts = HatFit.HairPoints(MdlFile.Read(File.ReadAllBytes(w.FullPath)), skipHidden: true); }
            catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: couldn't read the hair {w.Label}"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                HatHair = pts is { Count: > 0 } ? pts : null;
                HatHairLabel = HatHair != null ? w.Label : "";
            });
        });
    }

    /// <summary>How the hat, as it is edited now, sits over that hair. Worked out again only when the hat's edit changed.</summary>
    public HatFit.Fit? HatOverHair()
    {
        if (HatHair == null || Model == null) return null;
        var e = Edit.Whole;
        string key = $"{e.Move}|{e.Rotate}|{e.Scale}|{HatHair.Count}";
        if (key == _hatFitKey) return _hatFit;
        _hatFitKey = key;
        try
        {
            var (xf, _) = GearEditor.WholeXform(Model, e);
            _hatFit = HatFit.Measure(HatFit.Triangles(Model, xf), HatHair);
        }
        catch (Exception ex) { Plugin.Log.Warning(ex, "Tailor: couldn't measure the hat over the hair"); _hatFit = null; }
        return _hatFit;
    }

    // ---------------------------------------------------------------- 0.2.4: pieces from other mods added to this one
    /// <summary>A model whose pieces are being picked: its mod, where it is, its parts, and the ones ticked.</summary>
    public sealed class MergeChoice
    {
        public string ModDir = "", ModName = "", RelPath = "", GamePath = "", Note = "";
        public MdlFile? Model;
        public List<AccessoryMerge.Piece> Pieces = new();
        public readonly HashSet<int> Picked = new();
    }
    public MergeChoice? MergeFrom;
    public bool MergeBusy;
    public string MergeNote = "";
    public readonly List<string> MergedLabels = new();
    /// <summary>The files the added pieces need (game path -> bytes): saved with the piece, shown in the preview.</summary>
    public readonly Dictionary<string, byte[]> MergeFiles = new(StringComparer.OrdinalIgnoreCase);
    byte[]? _beforeMerge;
    readonly Dictionary<string, string> _mergePreview = new(StringComparer.OrdinalIgnoreCase);
    public bool CanMerge => Item != null && AccessoryMerge.CanTake(Item.GamePaths.FirstOrDefault() ?? "");

    /// <summary>Reads a model of another mod (on or off) to pick pieces from.</summary>
    public void LoadMergeFrom(string modDir, string modName, ModModel mm)
    {
        var c = new MergeChoice { ModDir = modDir, ModName = modName, RelPath = mm.RelPath, GamePath = mm.GamePaths.FirstOrDefault() ?? "" };
        try
        {
            c.Model = MdlFile.Read(File.ReadAllBytes(Path.Combine(_p.Penumbra.ModDirectory(), modDir, mm.RelPath)));
            c.Pieces = AccessoryMerge.Pieces(c.Model);
            if (c.Pieces.Count == 0) c.Note = "This model has no parts to add.";
        }
        catch (Exception e) { c.Note = "Couldn't read that model: " + e.Message; }
        MergeFrom = c;
    }

    /// <summary>Adds the ticked pieces to the open piece (each a part of its own), with copies of their materials and the
    /// textures their mod gave them. Shown live; saved with the piece.</summary>
    public void AddPieces()
    {
        var item = Item; var c = MergeFrom;
        if (item == null || c?.Model == null || c.Picked.Count == 0 || MergeBusy) return;
        string gp = item.GamePaths.FirstOrDefault() ?? "";
        string modDirAll = _p.Penumbra.ModDirectory();
        var original = Original;
        var model = Model!;
        MergeBusy = true; MergeNote = "Adding the pieces...";
        var picked = c.Pieces.Where(p => c.Picked.Contains(p.Mesh)).ToList();
        Task.Run(() =>
        {
            AccessoryMerge.Result? r = null; string err = "";
            try
            {
                var opts = new Dictionary<string, ModOptions>(StringComparer.OrdinalIgnoreCase);
                ModOptions Opts(string dir) { if (!opts.TryGetValue(dir, out var o)) opts[dir] = o = new ModOptions(Path.Combine(modDirAll, dir)); return o; }
                byte[]? Game(string p) { try { return Plugin.Data.GetFile(p)?.Data; } catch { return null; } }
                (byte[]?, bool) Get(string dir, string path)
                {
                    if (Opts(dir).FileFor(path) is { } rel && File.Exists(Path.Combine(modDirAll, dir, rel))) return (File.ReadAllBytes(Path.Combine(modDirAll, dir, rel)), true);
                    return (Game(path), false);
                }
                var homes = AccessoryMerge.Homes(model, gp, p => Opts(item.ModDir).FileFor(p) != null || (Game(p) != null));
                var from = picked.Select(p => new AccessoryMerge.From(c.Model, c.GamePath, p.Mesh, c.ModDir)).ToList();
                r = AccessoryMerge.Merge(original, gp, from, Get, homes);
            }
            catch (Exception e) { err = e.Message; Plugin.Log.Warning(e, "Tailor: couldn't add the pieces"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                MergeBusy = false;
                if (Item != item) return;
                if (r == null || r.NewMeshes.Count == 0) { MergeNote = "Nothing was added" + (err.Length > 0 ? ": " + err : r?.Notes.Count > 0 ? ": " + string.Join(" ", r.Notes) : "."); return; }
                _beforeMerge ??= original;
                Original = r.Model;
                Model = MdlFile.Read(r.Model);
                _cache.Clear();
                foreach (var (g, b) in r.Files) MergeFiles[g] = b;
                MergedLabels.Add($"{r.NewMeshes.Count} from {c.ModName}");
                MergeNote = $"Added {r.NewMeshes.Count} piece(s) from {c.ModName} - they're parts of this piece now (Which part, to move them)." + (r.Notes.Count > 0 ? " " + string.Join(" ", r.Notes) : "");
                c.Picked.Clear();
                WriteMergePreview();
                Changed();
            });
        });
    }

    /// <summary>Takes every added piece out again (the piece as it was opened; its other edits stay).</summary>
    public void RemoveAddedPieces()
    {
        if (_beforeMerge == null) return;
        Original = _beforeMerge; Model = MdlFile.Read(Original); _beforeMerge = null;
        _cache.Clear();
        MergeFiles.Clear(); MergedLabels.Clear(); _mergePreview.Clear();
        foreach (var k in Edit.Meshes.Keys.Where(k => k >= Model.LodMeshes(0).Count()).ToList()) Edit.Meshes.Remove(k);
        MergeNote = "The added pieces are out again.";
        Changed();
    }

    void WriteMergePreview()
    {
        _mergePreview.Clear();
        try
        {
            string dir = Path.Combine(_previewDir, "merge");     // its own folder: the piece's previews are cleaned up beside it
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.EnumerateFiles(dir)) { try { File.Delete(old); } catch { } }
            int n = 0;
            foreach (var (g, b) in MergeFiles)
            {
                string f = Path.Combine(dir, $"m{++n}{Path.GetExtension(g)}");
                File.WriteAllBytes(f, b);
                _mergePreview[g] = f;
            }
        }
        catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't write the added pieces' preview files"); }
    }

    // ---------------------------------------------------------------- 0.2.4: your hair tucked under this hat
    public bool TuckOn, TuckBusy, TuckOk;
    public string TuckNote = "";
    public HatTuck.Result? Tucked;
    readonly Dictionary<string, string> _tuckPreview = new(StringComparer.OrdinalIgnoreCase);
    string _tuckKey = "";
    static readonly System.Text.RegularExpressions.Regex HairRace = new(@"chara/human/(c\d{4})/obj/hair/", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    /// <summary>The hair you're wearing with this hat (from a mod), if any.</summary>
    public WornModel? TuckHairItem => _wearing.FirstOrDefault(x => x.SlotName == "Hair");
    string TuckKeyNow() { var e = Edit.Whole; return $"{e.Move}|{e.Rotate}|{e.Scale}|{TuckHairItem?.FullPath}"; }

    /// <summary>Tucks the hair you're wearing under this hat, as the hat is edited now (in the background), and shows the two
    /// together. Worked out again when the hat's size or place changes.</summary>
    public void TuckHair()
    {
        var item = Item; var model = Model; var w = TuckHairItem;
        if (item == null || model == null || w == null || TuckBusy) return;
        TuckOn = true;
        string key = TuckKeyNow();
        if (key == _tuckKey && Tucked != null) return;
        _tuckKey = key;
        TuckBusy = true; TuckOk = false; TuckNote = "Tucking your hair under the hat...";
        Matrix4x4 xf;
        try { (xf, _) = GearEditor.WholeXform(model, Edit.Whole); } catch { xf = Matrix4x4.Identity; }
        var tris = HatFit.Triangles(model, xf);
        var rm = w.GamePaths.Select(g => HairRace.Match(g.Replace('\\', '/'))).FirstOrDefault(x => x.Success);
        string race = rm != null ? rm.Groups[1].Value.ToLowerInvariant() : "";
        Task.Run(() =>
        {
            HatTuck.Result? r = null; string err = "";
            try
            {
                var hair = File.ReadAllBytes(w.FullPath);
                var head = race.Length > 0 ? HairSwap.Probe(race, gp => { try { return Plugin.Data.GetFile(gp)?.Data; } catch { return null; } }) : null;
                r = HatTuck.Tuck(tris, hair, head);
            }
            catch (Exception ex) { err = ex.Message; Plugin.Log.Warning(ex, "Tailor: couldn't tuck the hair"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item || !TuckOn) { TuckBusy = false; return; }
                TuckBusy = false; Tucked = r;
                _tuckPreview.Clear();
                if (r == null) { TuckNote = "Couldn't tuck the hair: " + err; return; }
                try
                {
                    string dir = Path.Combine(_previewDir, "tuck");     // its own folder: the hat's previews are cleaned up beside it
                    Directory.CreateDirectory(dir);
                    foreach (var old in Directory.EnumerateFiles(dir)) { try { File.Delete(old); } catch { } }
                    string f = Path.Combine(dir, $"tuck_{Interlocked.Increment(ref _previewN)}.mdl");
                    File.WriteAllBytes(f, r.Model);
                    foreach (var gp in w.GamePaths) _tuckPreview[gp] = f;
                }
                catch (Exception ex) { TuckNote = "Couldn't show the tucked hair: " + ex.Message; return; }
                TuckOk = true;
                TuckNote = r.PokingBefore == 0 ? "Your hair was already inside this hat - nothing to tuck."
                         : $"Tucked: {r.PokingBefore:N0} hair points poked through, {r.PokingAfter:N0} still do. Hair moved {r.MostCm:0.0} cm at most; what hangs below the hat is as it was.";
                Changed();
            });
        });
    }

    /// <summary>Stops showing the tucked hair (nothing was saved).</summary>
    public void StopTuck()
    {
        bool was = TuckOn || _tuckPreview.Count > 0;
        TuckOn = false; Tucked = null; _tuckKey = ""; _tuckPreview.Clear(); TuckNote = ""; TuckOk = false;
        if (was) Changed();
    }

    /// <summary>Saves the tucked hair into the hair's own mod as the option "Under (this hat's mod)" of the group "Under hats
    /// (Tailor)" (backed up), and turns that option on for your character.</summary>
    public void SaveTuck()
    {
        var w = TuckHairItem; var r = Tucked; var item = Item;
        if (w == null || r == null || item == null) return;
        string hat = item.ModName.Length > 0 ? item.ModName : "this hat";
        string modRoot = Path.Combine(_p.Penumbra.ModDirectory(), w.ModDir);
        try
        {
            var plan = HatTuck.MakePlan(modRoot, w.GamePaths, r.Model, hat, BackupStore.Sha);
            _p.Backups.KeepPerFile = _p.Config.KeepBackups;
            _p.Backups.SaveSet(modRoot, w.ModDir, w.ModName, plan.Files, plan.Expect, $"hair tucked under {hat}");
            try { _p.Penumbra.ReloadMod(w.ModDir); } catch (Exception e) { Plugin.Log.Error(e, "Tailor: reloading the hair mod"); }
            bool on = false;
            if (_p.Penumbra.PlayerCollection() is { } col) on = _p.Penumbra.SetModChoices(col.id, w.ModDir, HatTuck.Group, new[] { plan.Option }, out _);
            TuckOn = false; Tucked = null; _tuckKey = ""; _tuckPreview.Clear();
            TuckOk = true;
            TuckNote = $"Saved into {w.ModName} as the option \"{plan.Option}\" (group \"{HatTuck.Group}\"). " +
                       (on ? "It's on now. Without the hat, pick \"No hat\" there in Penumbra." : "Turn it on in Penumbra when you wear this hat.") +
                       " To take it out again: Backups.";
            Changed();
            _p.Penumbra.RedrawPlayer();
        }
        catch (Exception e) { TuckNote = "Couldn't save the tucked hair: " + e.Message; TuckOk = false; Plugin.Log.Warning(e, "Tailor: saving the tucked hair"); }
    }

    /// <summary>Grows the hat from the middle of the head so the hair is inside it - by all it takes, or by no more than
    /// <paramref name="atMost"/> (1.08 = 8%).</summary>
    public void GrowHat(float atMost = HatFit.MaxScale)
    {
        if (HatOverHair() is not { } f || Model == null || f.Scale <= 1.0005f) return;
        var (_, pivot) = GearEditor.WholeXform(Model, Edit.Whole);
        (Edit.Whole.Move, Edit.Whole.Scale) = HatFit.Grow(Edit.Whole.Move, Edit.Whole.Scale, pivot, f.Centre, MathF.Min(f.Scale, atMost));
        Changed();
    }

    /// <summary>Reads the shapes again (a body pack was added or taken off the list).</summary>
    public void ReloadSizes()
    {
        if (Item is not { } item) return;
        Sizes = new(); MadeFor = new(); SizesDone = 0; YourSize = -1;
        LoadSizes(item);
    }

    /// <summary>The model file of a shape: in the worn body mod, or in another pack ("pack folder|path").</summary>
    static string ShapeFile(string wornRoot, string modDir, string key)
    {
        var (mod, rel) = SizeOptions.Split(key);
        return mod.Length == 0 ? Path.Combine(wornRoot, rel) : Path.Combine(modDir, mod, rel);
    }

    /// <summary>What a shape is called in the lists.</summary>
    public string ShapeLabel(string key) => key == RefitField.Self ? "the body inside this piece"
        : Sizes.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase))?.Label ?? Path.GetFileNameWithoutExtension(SizeOptions.Split(key).rel);

    /// <summary>Picks the shapes to refit between (model paths in the body mod; "" = no refit) and loads them.</summary>
    public void SetRefit(string from, string to)
    {
        Edit.RefitFrom = from; Edit.RefitTo = to;
        Edit.RefitLabel = Edit.RefitOn ? $"{ShapeLabel(from)} -> {ShapeLabel(to)}" : "";
        Changed();
        if (!Edit.RefitOn || Refit != null) return;
        string key = RefitKey(Edit);
        if (_refitWant == key) return;
        _refitWant = key;
        var item = Item;
        string root = _sizesRoot, modDir = _sizesModDir, gamePath = _sizesGamePath;
        var piece = Model;
        var sizes = Sizes;
        // the new body's other piece (its legs for a top, its torso for bottoms): the one you wear when refitting to
        // the shape you wear, else the pack's piece that names the same body
        var toOpt = sizes.FirstOrDefault(o => string.Equals(o.Key, to, StringComparison.OrdinalIgnoreCase));
        string otherSlot = item?.SlotName == "Chest" ? "Legs" : item?.SlotName == "Legs" ? "Chest" : "";
        string wornOther = "";
        if (toOpt != null && toOpt.Mod.Length == 0 && YourSize >= 0 && YourSize < sizes.Count && ReferenceEquals(sizes[YourSize], toOpt) && _p.Config.BodyWorn)
            wornOther = _p.WornBody.FirstOrDefault(w => w.Slot == otherSlot)?.File ?? "";
        Task.Run(() =>
        {
            RefitField? f = null; string err = ""; float cover = 1f;
            try
            {
                var fromM = from == RefitField.Self ? piece ?? throw new MdlException("the piece isn't open") : MdlFile.Read(File.ReadAllBytes(ShapeFile(root, modDir, from)));
                var toM = MdlFile.Read(File.ReadAllBytes(ShapeFile(root, modDir, to)));
                MdlFile? other = null;
                try
                {
                    string of = wornOther;
                    if (of.Length == 0 && toOpt != null && gamePath.Length > 8)
                    {
                        string otherPath = gamePath.EndsWith("_top.mdl", StringComparison.OrdinalIgnoreCase) ? gamePath[..^8] + "_dwn.mdl"
                                         : gamePath.EndsWith("_dwn.mdl", StringComparison.OrdinalIgnoreCase) ? gamePath[..^8] + "_top.mdl" : "";
                        string packRoot = toOpt.Mod.Length == 0 ? root : Path.Combine(modDir, toOpt.Mod);
                        if (otherPath.Length > 0 && SizeOptions.Companion(toOpt.Name, SizeOptions.For(packRoot, otherPath)) is { } comp)
                            of = Path.Combine(packRoot, comp.RelPath);
                    }
                    if (of.Length > 0 && File.Exists(of)) other = MdlFile.Read(File.ReadAllBytes(of));
                }
                catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't read the new body's other piece - going on without it"); }
                f = RefitField.Build(fromM, toM, key, other);
                if (from == RefitField.Self && piece != null) cover = f.ClothNearSkin(piece);
            }
            catch (Exception e) { err = e.Message; }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                if (_refitWant == key) _refitWant = "";
                if (f == null) { Error = "Couldn't load the body shapes: " + err; return; }
                _refit = f; SelfCover = cover;
                if (f.LayoutMismatch || f.Matched < f.Points / 2)
                    Error = $"Those two bodies don't wear the same skin texture, so Tailor can't tell how one becomes the other ({f.Matched:N0} of {f.Points:N0} skin points found) - the refit only moves what it found.";
                Changed();
            });
        });
    }

    /// <summary>Reads the skin of the other body piece you're wearing (a legs piece: your top; a top: your legs piece), in the background.</summary>
    void LoadOtherSkin(WornModel item)
    {
        string other = item.SlotName == "Legs" ? "Chest" : item.SlotName == "Chest" ? "Legs" : "";
        if (other.Length == 0) return;
        var w = _wearing.FirstOrDefault(x => x.SlotName == other && !string.Equals(x.FullPath, item.FullPath, StringComparison.OrdinalIgnoreCase));
        if (w == null) return;
        Task.Run(() =>
        {
            BodySurface? surf = null;
            try
            {
                var bs = new BodySurface();
                if (bs.Add(MdlFile.Read(File.ReadAllBytes(w.FullPath)), w.Label, (_, mat, _) => BodySurface.IsSkinMaterial(mat)) > 0)
                {
                    bs.Build();
                    if (!bs.Empty) surf = bs;
                }
            }
            catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: couldn't read the skin of {w.Label}"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                OtherSkin = surf;
                OtherSkinLabel = surf != null ? w.Label : "";
                if (surf != null && (Edit.FollowOtherBody || Edit.AnyTight)) Changed();
            });
        });
    }

    /// <summary>Reads the other body pieces you're wearing (top / bottom / gloves / shoes), in the background.</summary>
    void LoadSeams(WornModel item)
    {
        if (BodyView.CharSpaceSlot(item.SlotName)) return;          // accessories don't meet other pieces
        var others = _wearing.Where(w => !ReferenceEquals(w, item) && !BodyView.CharSpaceSlot(w.SlotName)
                                         && !string.Equals(w.FullPath, item.FullPath, StringComparison.OrdinalIgnoreCase)).ToList();
        if (others.Count == 0) return;
        Task.Run(() =>
        {
            var g = new SeamGuide();
            foreach (var w in others)
            {
                try { g.Add(MdlFile.Read(File.ReadAllBytes(w.FullPath)), w.Label); }
                catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: seams - couldn't read {w.Label}"); }
            }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                Seams = g.Empty ? null : g;
                if (Seams != null && Edit.Any) Changed();
            });
        });
    }

    /// <summary>Call after any edit: the preview updates a moment later.</summary>
    public void Changed()
    {
        _changedAt = DateTime.UtcNow;
        EditedAt = _changedAt;
        AsSaved = _savedState != null && State() == _savedState;
        var c = _p.Config;
        c.FadeStartCm = Edit.Yas.FadeStart * 100; c.FadeEndCm = Edit.Yas.FadeEnd * 100; c.Allow8 = Edit.Yas.Allow8;
        c.MasterJiggle = Edit.Yas.Master;
        c.Strength = Edit.Yas.Strength.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value);
    }

    /// <summary>Runs every frame.</summary>
    public void Update()
    {
        if (Item == null || Busy) return;
        if (TuckOn && !TuckBusy && Tucked != null && TuckKeyNow() != _tuckKey) TuckHair();      // the hat moved: tuck again
        if (_changedAt == DateTime.MaxValue || (DateTime.UtcNow - _changedAt).TotalMilliseconds < 250) return;
        _changedAt = DateTime.MaxValue;
        Build(preview: _p.Config.LivePreview && !ShowingOriginal);
    }

    void Build(bool preview)
    {
        var item = Item!;
        var settings = Edit.Clone();
        var bytes = Original;
        var body = _p.Body;
        var donors = _p.Donors.Models.Count > 0 ? _p.Donors.For(item.Race) : null;
        var seams = Seams;
        var otherSkin = OtherSkin;
        var refit = Refit;
        if (settings.RefitOn && refit == null) { Status = "Loading the body shapes for the refit..."; return; }   // Changed() again once loaded
        var rig = IsHair ? WorkRig : null;
        var bones = IsHair ? ActiveBones : null;
        if (IsHair && (BonesOn || Bones.Tuned) && BoneBusy) { Status = "Working out the hair's bones and physics..."; _changedAt = DateTime.UtcNow; return; }
        if (!ReferenceEquals(body, _cacheBody)) { _cache.Clear(); _cacheBody = body; }
        // bones from before are in the mod: where new ones don't stand in for them, the preview shows the hair's own again
        bool asSaved = AsSaved;
        int hairSet = IsHair ? Est.HairSetOf(item.GamePaths) : -1;
        int ownSkel = Was != null && Rig != null && _wasSkel >= 0 && hairSet > 0 && Est.Names(Rig.Race) != null ? _wasSkel : -1;
        string ownRace = Rig?.Race ?? "", ownSk = ownSkel > 0 ? Est.SkeletonPath(ownRace, ownSkel) : "", ownPh = ownSkel > 0 ? Est.PhysicsPath(ownRace, ownSkel) : "";
        string ownSkFile = FileNow(ownSk), ownPhFile = FileNow(ownPh);
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Status = "Working...";
        _task = Task.Run(() =>
        {
            try
            {
                var r = GearEditor.Apply(bytes, settings, body, ct, _cache, donors, seams, rig, otherSkin: otherSkin, refit: refit);
                if (ct.IsCancellationRequested) return;
                if (bones != null) bones = HeldHair.Pick(bones, r.Bytes);
                string? file = null;
                var extra = new Dictionary<string, string>();
                if (preview)
                {
                    int n = Interlocked.Increment(ref _previewN);
                    file = Path.Combine(_previewDir, $"preview_{n}.mdl");
                    try
                    {
                        File.WriteAllBytes(file, r.Bytes);
                        if (ownSkel > 0 && (bones == null || bones.PhybOnly))
                        {
                            if (ReadGameFile(ownSkFile, ownSk) is { } sk0) { var f0 = Path.Combine(_previewDir, $"preview_{n}.sklb"); File.WriteAllBytes(f0, sk0); extra[ownSk] = f0; }
                            if (bones == null && ReadGameFile(ownPhFile, ownPh) is { } ph0) { var f0 = Path.Combine(_previewDir, $"preview_{n}.phyb"); File.WriteAllBytes(f0, ph0); extra[ownPh] = f0; }
                        }
                        if (bones != null && !bones.EstOnly)
                        {
                            // the new skeleton and physics stand in for the hairstyle's (with the EST edit that loads them)
                            if (!bones.PhybOnly) { var sk = Path.Combine(_previewDir, $"preview_{n}.sklb"); File.WriteAllBytes(sk, bones.Sklb); extra[bones.SklbPath] = sk; }
                            var ph = Path.Combine(_previewDir, $"preview_{n}.phyb"); File.WriteAllBytes(ph, bones.Phyb); extra[bones.PhybPath] = ph;
                        }
                    }
                    catch { try { File.Delete(file); } catch { } foreach (var x in extra.Values) { try { File.Delete(x); } catch { } } throw; }   // e.g. a full disk: no half files left behind
                }
                _p.Framework.RunOnFrameworkThread(() =>
                {
                    if (Item != item) return;
                    Last = r; LastBones = bones; Error = "";
                    Status = settings.Any ? Summary(r) : NeedsRepair ? RepairHint : bones != null ? $"The hair as it is, {bones.BoneNoteShort}." : "No changes.";
                    if (preview && file != null)
                    {
                        var map = item.GamePaths.ToDictionary(g => g, _ => file);
                        foreach (var (g, f) in extra) map[g] = f;
                        foreach (var (g, f) in _tuckPreview) map[g] = f;          // 0.2.4: the hair tucked under this hat, shown with it
                        foreach (var (g, f) in _mergePreview) map[g] = f;         // 0.2.4: the added pieces' materials and textures
                        string manips = bones != null && bones.NeedsEst ? PenumbraBridge.Manips(new[] { Est.Manipulation(bones.Race, bones.HairSet, bones.Skel) })
                                      : ownSkel >= 0 ? PenumbraBridge.Manips(new[] { Est.Manipulation(ownRace, hairSet, ownSkel) }) : "";
                        if (asSaved) { _p.Penumbra.StopPreview(); _p.Penumbra.RedrawPlayer(); }       // it's what the mod has
                        else if (Was == null && !settings.Any && bones == null && _tuckPreview.Count == 0 && _mergePreview.Count == 0 && _beforeMerge == null) { _p.Penumbra.StopPreview(); _p.Penumbra.RedrawPlayer(); }
                        else if (_p.Penumbra.Preview(map, out var err, manips)) _p.Penumbra.RedrawPlayer();
                        else Error = "Preview failed: " + err;
                    }
                    CleanPreviews(file);
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                _p.Framework.RunOnFrameworkThread(() => { Error = e.Message; Status = ""; });
            }
        }, ct);
    }

    static string Summary(EditResult r)
    {
        var bits = new List<string>();
        if (r.PointsMoved > 0) bits.Add($"{r.PointsMoved:N0} points moved");
        if (r.PointsReweighted > 0) bits.Add($"{r.PointsReweighted:N0} reweighted from the body");
        if (r.PointsWithYas > 0) bits.Add($"{r.PointsWithYas:N0} with YAS weight");
        if (r.TightPoints > 0) bits.Add($"{r.TightPoints:N0} copy the skin under them");
        if (r.SoftPoints > 0) bits.Add($"{r.SoftPoints:N0} soft");
        if (r.RefitPoints > 0) bits.Add($"refit: {r.RefitPoints:N0} points moved (up to {r.RefitMost * 100:0.0} cm)");
        if (r.HairHeld > 0) bits.Add($"{r.HairHeld:N0} hair points held");
        if (r.HairFresh > 0) bits.Add($"{r.HairFresh:N0} hair points with fresh weights");
        if (r.HairPosed > 0) bits.Add($"{r.HairPosed:N0} reshaped by posed locks");
        if (r.HairMoved > 0) bits.Add($"{r.HairMoved:N0} moved onto your hair bones");
        return bits.Count > 0 ? string.Join(", ", bits) + "." : "Nothing changed with these settings.";
    }

    void CleanPreviews(string? keep)
    {
        // the preview's model and, with new hair bones, its skeleton and physics (the same name)
        string? stem = keep != null ? Path.Combine(Path.GetDirectoryName(keep)!, Path.GetFileNameWithoutExtension(keep)) : null;
        foreach (var f in Directory.EnumerateFiles(_previewDir))
        {
            if (stem != null && string.Equals(Path.Combine(Path.GetDirectoryName(f)!, Path.GetFileNameWithoutExtension(f)), stem, StringComparison.OrdinalIgnoreCase)) continue;
            try { File.Delete(f); } catch { }
        }
    }

    public void ToggleOriginal()
    {
        if (Item == null) return;
        ShowingOriginal = !ShowingOriginal;
        if (ShowingOriginal) { _p.Penumbra.StopPreview(); _p.Penumbra.RedrawPlayer(); }
        else Changed();
    }

    public void PreviewNow() { if (Item != null) { _changedAt = DateTime.UtcNow.AddSeconds(-1); } }

    /// <summary>Writes the edited piece into the mod (backing the file up first).</summary>
    public void Save()
    {
        if (Item == null) return;
        if (Busy) { Status = "Still working on the preview - press Save again in a moment."; return; }
        var item = Item;
        var settings = Edit.Clone();
        var bytes = Original;
        var body = _p.Body;
        var donors = _p.Donors.Models.Count > 0 ? _p.Donors.For(item.Race) : null;
        var expect = DiskSha;
        var seams = Seams;
        var otherSkin = OtherSkin;
        var refit = Refit;
        if (settings.RefitOn && refit == null) { Status = "Still loading the body shapes - press Save again in a moment."; return; }
        var rig = IsHair ? WorkRig : null;
        if (settings.HairActive && rig == null) { Status = "Your hair bones aren't read yet - Hair / Hats tab."; return; }
        var bones = IsHair ? ActiveBones : null;
        if (IsHair && !BonesOn && Bones.Tuned && (BoneBusy || bones == null)) { Status = BoneBusy ? "Still working out the hair's physics - press Save again in a moment." : "The movement changes couldn't be made (see Hair / Hats > Movement) - set it back to as it is to save without them."; return; }
        if (IsHair && BonesOn && (BoneBusy || bones == null)) { Status = BoneBusy ? "Still working out the new hair bones - press Save again in a moment." : "The new hair bones aren't made (see the Hair / Hats tab) - untick Add hair bones to save without them."; return; }
        var was = Was;
        if (was != null && Rig == null) { Status = "Your hair bones aren't read yet - Hair / Hats tab."; return; }
        string race = Rig?.Race ?? "";
        int hairSet = IsHair ? Est.HairSetOf(item.GamePaths) : 0;
        var keep = bones != null || was != null ? Saveable(settings) : null;
        string state = keep?.ToJson() ?? "";
        string modRoot = Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir);
        var merge = MergeFiles.Count > 0 ? new Dictionary<string, byte[]>(MergeFiles, StringComparer.OrdinalIgnoreCase) : null;
        Status = "Saving...";
        _cts = new CancellationTokenSource();
        _task = Task.Run(() =>
        {
            try
            {
                var r = GearEditor.Apply(bytes, settings, body, default, _cache, donors, seams, rig, otherSkin: otherSkin, refit: refit);
                // the saved model must read back cleanly before it goes in the mod
                var check = MdlFile.Read(r.Bytes);
                if (!check.Write().AsSpan().SequenceEqual(r.Bytes)) throw new IOException("The edited model didn't read back the same - not saved.");
                _p.Backups.KeepPerFile = _p.Config.KeepBackups;
                var note = Describe(settings);
                if (r.Repaired) note = note == "saved" ? "8-bone fix" : note + ", 8-bone fix";   // shown in the Backups list
                string boneNote = "";
                HairWas? wasNow = null;
                if (bones != null || was != null)
                {
                    // the hair, its new skeleton and physics, and the option file that loads them - one backup set
                    if (bones != null) bones = HeldHair.Pick(bones, r.Bytes);
                    var set = HairBoneSave.Files(modRoot, item.RelPath, bones, out boneNote, was, race, hairSet);
                    set[item.RelPath] = r.Bytes;
                    var expectSet = new Dictionary<string, string> { [item.RelPath] = expect };
                    var entry = _p.Backups.SaveSet(modRoot, item.ModDir, item.ModName, set, expectSet, note + ", " + (bones?.BoneNoteShort ?? "Tailor's hair bones taken off"));
                    // the settings stay with the save: opened again, the hair is as it was left
                    try
                    {
                        keep!.Race = race; keep.Set = hairSet;
                        wasNow = HairMemory.Keep(entry, modRoot, item.RelPath, was, bones != null || settings.Any ? keep : null);
                    }
                    catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't keep the hair's settings with its save"); }
                }
                else
                {
                    var savedYas = SavedYas.From(settings);
                    if (!settings.Any && r.Repaired)
                    {
                        // a save that only repairs the 8-bone change: the YAS the file was last saved with stays on record
                        var prev = _p.Backups.List(item.ModDir, item.RelPath).FirstOrDefault(e => !e.IsSet && e.Settings != null && string.Equals(e.ShaAfter, expect, StringComparison.OrdinalIgnoreCase));
                        if (prev?.Settings != null) savedYas = prev.Settings;
                    }
                    if (merge != null)
                    {
                        // 0.2.4: the model with the added pieces, and their materials and textures - one backup set
                        var plan = AccessoryMerge.PlanSave(modRoot, item.RelPath, r.Bytes, merge, BackupStore.Sha);
                        plan.Expect[item.RelPath] = expect;
                        _p.Backups.SaveSet(modRoot, item.ModDir, item.ModName, plan.Files, plan.Expect, note + ", pieces added");
                    }
                    else _p.Backups.SaveInto(modRoot, item.ModDir, item.ModName, item.RelPath, r.Bytes, expect, note, savedYas);
                }
                _p.Framework.RunOnFrameworkThread(() =>
                {
                    DiskSha = BackupStore.Sha(r.Bytes);
                    Last = r;
                    if (keep != null && Item == item)
                    {
                        if (wasNow != null) { if (Was == null && _wasSkel < 0) _wasSkel = Math.Max(0, OwnHairSkel); Was = wasNow; _savedState = state; AsSaved = State() == state; }
                        OldBones = null; BonesFrom = null;
                    }
                    _repairSaved = true;
                    _p.Penumbra.StopPreview();
                    _p.Penumbra.ReloadMod(item.ModDir);
                    _p.Penumbra.RedrawPlayer();
                    Status = bones != null ? $"Saved into {item.ModName} {(bones.EstOnly ? "on the game's skeleton" : bones.PhybOnly ? "with its physics changed" : bones.GameSkel > 0 ? "on its own copy of the game's skeleton" : "with its new bones")} ({boneNote}). Redraw or change zones if they don't show. The old files are in Backups."
                                           : was != null ? $"Saved into {item.ModName} without Tailor's bones: the hair is on what it had before. The old files are in Backups."
                                           : $"Saved into {item.ModName}. The old file is in Backups.";
                    SavedAt = DateTime.UtcNow;
                    Error = "";
                });
            }
            catch (Exception e)
            {
                _p.Framework.RunOnFrameworkThread(() => { Error = "Not saved: " + e.Message; Status = ""; });
            }
        });
    }

    static string Describe(EditSettings s)
    {
        var bits = new List<string>();
        if (s.RefitOn) bits.Add("refit " + s.RefitLabel);
        if (s.HairActive) bits.Add("hair sway");
        if (s.HatHide.Count > 0) bits.Add("parts under hats");
        if (s.Yas.Enabled) bits.Add("YAS added");
        if (s.Yas.Enabled && s.Yas.Fit == ClothFit.Soft) bits.Add($"soft {s.Yas.Softness:P0}");
        if (s.Yas.Fit == ClothFit.Tight) bits.Add("tight");
        if (s.Meshes.Values.Any(m => m.Fit is ClothFit.Tight or ClothFit.Soft or ClothFit.AsMade)) bits.Add("own fit on some parts");
        if (s.RemoveYas) bits.Add("YAS taken off");
        if (s.Whole.MovesPoints || s.Meshes.Values.Any(m => m.MovesPoints)) bits.Add("moved/scaled");
        if (s.Whole.Reweight || s.Meshes.Values.Any(m => m.Reweight)) bits.Add("reweighted");
        if (s.Follows) bits.Add("follows set");
        if (s.Strokes.Count > 0) bits.Add($"{s.Strokes.Count} brush fix(es)");
        return bits.Count > 0 ? string.Join(", ", bits) : "saved";
    }

    /// <summary>The file on disk changed in a way that keeps its parts (toggle names):
    /// read it again and keep the edits. The preview rebuilds on the next Changed().</summary>
    public void RefreshFromDisk()
    {
        if (Item == null) return;
        if (Was != null) { Reload(); return; }
        try
        {
            var bytes = File.ReadAllBytes(Item.FullPath);
            var m = MdlFile.Read(bytes);
            if (Model != null && m.LodMeshes(0).Count() != Model.LodMeshes(0).Count()) { Reload(); return; }   // not the same shape after all
            Original = bytes;
            Model = m;
            DiskSha = BackupStore.Sha(bytes);
            _cache.Clear();
        }
        catch (Exception e) { Error = "Couldn't read the piece again: " + e.Message; }
    }

    /// <summary>After a restore: start again from the file now on disk, edits cleared.</summary>
    public void Reload()
    {
        if (Item == null) return;
        Open(Item);
    }

    public void Dispose()
    {
        Close();
        CleanPreviews(null);
    }
}
