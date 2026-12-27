// Tailor - adjust gear in game: YAS weights with live sliders, move / scale /
// inflate pieces, copy weights from the body, save into the mod with backups.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Game.Command;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Tailor.Core;

namespace Tailor;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PI { get; private set; } = null!;
    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    [PluginService] internal static IFramework FrameworkService { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IObjectTable Objects { get; private set; } = null!;
    [PluginService] internal static IDataManager Data { get; private set; } = null!;
    [PluginService] internal static ITextureProvider Textures { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;

    public Configuration Config;
    public readonly PenumbraBridge Penumbra;
    public readonly GlamourerBridge Glamourer;
    public readonly BackupStore Backups;
    public readonly Session Session;
    public readonly PhysicsLoader Physics;
    public readonly BodyView View;
    public readonly WorldGizmo World;
    public readonly DonorSet Donors;
    public readonly string ConfigDir;
    /// <summary>Where backups go when no folder has been picked.</summary>
    public string DefaultBackupRoot => Path.Combine(ConfigDir, "Backups");
    /// <summary>The banner's font (big, rounded) and the windows' text font (rounded) - Tailor's own, kept inside the DLL.</summary>
    public readonly IFontHandle TitleFont, TextFont;
    public IFramework Framework => FrameworkService;

    public BodySurface? Body;
    public string BodyStatus = "No body picked yet.";
    public string SettingsNote = "";                 // shown at the top of the window when the settings file can't be read / saved
    public bool BodyLoading;
    public List<string> BodyRaces = new();           // c0201 ... the loaded body models are for
    public List<WornBodyFile> WornBody = new();      // when using the body the character has on
    bool _bodyRetry;
    DateTime _bodyRetryAt = DateTime.MinValue;
    bool _startPending = true;                       // the first frame does what needs the game (see the constructor)

    readonly WindowSystem _windows = new("Tailor");
    readonly MainWindow _main;
    public MainWindow Main => _main;
    /// <summary>The body view's own window (0.1.17).</summary>
    public BodyViewWindow ViewWindow { get; private set; } = null!;

    public Plugin()
    {
        Configuration? cfg = null;
        try { cfg = PI.GetPluginConfig() as Configuration; }
        catch (Exception e)
        {
            // a damaged settings file (Dalamud reads it with no fallback) would otherwise stop Tailor loading
            Log.Error(e, "Tailor: couldn't read its settings");
            SettingsNote = "Tailor's settings file couldn't be read, so it started with fresh settings.";
        }
        Config = cfg ?? new Configuration();
        if (Config.Version < 2)
        {
            // 0.1.15: the sliders top out at 100%, and the Chest slider counts again (0.1.14 ignored it) - a Chest value left
            // over from 0.1.12 / 0.1.13 would quietly change how tops follow the breasts, so it starts again at 100%
            Config.Strength.Remove("Chest");
            foreach (var k in Config.Strength.Keys.ToList()) Config.Strength[k] = Math.Clamp(Config.Strength[k], 0f, 1f);
            Config.MasterJiggle = Math.Clamp(Config.MasterJiggle, 0f, 1f);
            Config.Version = 2;
        }
        ConfigDir = PI.GetPluginConfigDirectory();
        Directory.CreateDirectory(ConfigDir);
        Penumbra = new PenumbraBridge(PI);
        Glamourer = new GlamourerBridge(PI);
        Backups = new BackupStore(Config.BackupFolder.Length > 0 ? BackupStore.RootFor(Config.BackupFolder) : DefaultBackupRoot) { KeepPerFile = Config.KeepBackups };
        Session = new Session(this);
        Physics = new PhysicsLoader(this);
        Donors = new DonorSet(this);
        View = new BodyView(this);
        World = new WorldGizmo(this);
        TitleFont = Art.TitleFont(PI.UiBuilder.FontAtlas);
        TextFont = Art.TextFont(PI.UiBuilder.FontAtlas);
        Changes = new PenumbraChanges(PI, () => Session.Item != null);
        _main = new MainWindow(this);
        _windows.AddWindow(_main);
        ViewWindow = new BodyViewWindow(this) { IsOpen = Config.ShowBodyView };
        _windows.AddWindow(ViewWindow);
        // Every window stays inside the game's window: one past its edge would become a window of its own and cost the game
        // about 10 ms every frame (found 2026-12-10).
        foreach (var each in _windows.Windows)
            each.ForceMainWindow = true;
        PI.UiBuilder.Draw += DrawUi;
        PI.UiBuilder.OpenMainUi += OpenMain;
        PI.UiBuilder.OpenConfigUi += OpenMain;      // the installer's settings button: Tailor's settings live in its window
        Commands.AddHandler("/tailor", new CommandInfo((_, args) => OnCommand(args)) { HelpMessage = "Open Tailor (adjust the gear you're wearing). /tailor view - open the body view." });
        // Nothing here may read the game: Dalamud builds plugins off the game's main thread, and reading
        // your character there throws ("Not on main thread!") - which stopped Tailor loading whenever
        // "Use the body I'm wearing" was on. The body and the physics load on the first frame instead.
        FrameworkService.Update += OnUpdate;
    }

    void OnUpdate(IFramework _)
    {
        _updateCost.Begin();
        try { Update(); }
        finally { _updateCost.End("update"); }
    }

    void Update()
    {
        if (_startPending)
        {
            _startPending = false;
            // a second or two of work: on a thread that gives way to the game's own
            new System.Threading.Thread(() =>
            {
                // 0.2.96: nothing may get out of here, the log's own complaint after Tailor has closed included: it would close the game
                try { GetReady(); }
                catch (Exception e) { try { if (!_closing) Log.Warning(e, "Tailor: warming up"); } catch { } }
            }) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal, Name = "Tailor: warming up" }.Start();
            try
            {
                if (Config.BodyWorn || (Config.BodyModDir.Length > 0 && Config.BodyFiles.Count > 0)) LoadBody();
                Physics.Soon(1);
            }
            catch (Exception e)
            {
                Log.Error(e, "Tailor: start");
                BodyLoading = false;
                BodyStatus = "Couldn't load the body: " + e.Message;
            }
        }
        LookForCutOff();
        // the body you're wearing needs you logged in and Penumbra up: try again every few seconds
        if (_bodyRetry && Config.BodyWorn && DateTime.UtcNow >= _bodyRetryAt)
        {
            _bodyRetryAt = DateTime.UtcNow.AddSeconds(3);
            if (Objects.LocalPlayer != null && Penumbra.Available) LoadBody();
        }
        using (_updateCost.Time("open piece")) Session.Update();
        using (_updateCost.Time("physics")) Physics.Update();
        if (Probe.Running) using (_updateCost.Time("probe")) Probe.Update();
        // 0.2.2: notice a change of clothes (once a second)
        if (DateTime.UtcNow >= _outfitAt)
        {
            _outfitAt = DateTime.UtcNow.AddSeconds(1);
            try
            {
                using var _ = _updateCost.Time("what you have on");
                var o = Tailor.Outfit.Read();
                if (o != null && o.Key != (Outfit?.Key ?? "")) { Outfit = o; OutfitVersion++; }
            }
            catch (Exception e) { Log.Error(e, "Tailor: reading the outfit"); _outfitAt = DateTime.UtcNow.AddSeconds(30); }
        }
    }

    /// <summary>0.2.2: what the character has on (read each second on the game's thread); OutfitVersion goes up when it changes.</summary>
    public Outfit? Outfit;
    public int OutfitVersion;
    /// <summary>0.2.91: mods changed in Penumbra, or your character drawn again.</summary>
    public PenumbraChanges Changes = null!;
    DateTime _outfitAt = DateTime.MinValue;

    byte[]? _eqp;
    readonly object _eqpLock = new();
    /// <summary>The game's equipment table (EQP), read once (0.2.12: ahead, off the game's frame - see WarmUp); null if it
    /// can't be read.</summary>
    public byte[]? EqpTable()
    {
        lock (_eqpLock)
        {
            if (_eqp != null) return _eqp;
            try { _eqp = Data.GetFile(Eqp.GamePath)?.Data; } catch (Exception e) { Log.Error(e, "Tailor: reading the equipment table"); }
            return _eqp;
        }
    }

    public void SaveConfig()
    {
        try
        {
            PI.SavePluginConfig(Config);
            if (SettingsNote.StartsWith("Couldn't save")) SettingsNote = "";
        }
        catch (Exception e)   // e.g. the disk is full: say so instead of breaking the window
        {
            Log.Error(e, "Tailor: couldn't save its settings");
            SettingsNote = "Couldn't save Tailor's settings: " + e.Message;
        }
    }

    // ------------------------------------------------------------------ the body you're wearing
    public sealed record WornBodyFile(string Slot, string Race, string GamePath, string File, string ModName);

    static readonly (string code, string slot)[] BodySlots = { ("top", "Chest"), ("dwn", "Legs"), ("glv", "Hands"), ("sho", "Feet") };

    /// <summary>c0201 etc. for the character, from race / sex / tribe; "" if unknown.</summary>
    public static string RaceCode(ReadOnlySpan<byte> cz, out bool female)
    {
        female = cz.Length > 1 && cz[1] == 1;
        if (cz.Length < 5) return "";
        int race = cz[0], tribe = cz[4];
        int b = race switch
        {
            1 => tribe == 2 ? 3 : 1,   // Hyur: Highlander / Midlander
            2 => 5, 3 => 11, 4 => 7, 5 => 9, 6 => 13, 7 => 15, 8 => 17,
            _ => 0,
        };
        return b == 0 ? "" : $"c{b + (female ? 1 : 0):00}01";
    }

    /// <summary>The smallclothes (e0000) chest, legs, hands and feet your character
    /// has on, as Penumbra resolves them - whatever body mod and options are on.
    /// Per slot: <paramref name="forRace"/> first (the piece being edited), then
    /// your race, then the base body (c0201 / c0101). Game thread.</summary>
    public List<WornBodyFile> FindWornBody(string forRace, out string note)
    {
        note = "";
        var res = new List<WornBodyFile>();
        var me = Objects.LocalPlayer;
        if (me == null) { note = "Waiting for your character..."; return res; }
        string race = RaceCode(me.Customize, out bool female);
        var tries = new List<string>();
        if (IsRace(forRace)) tries.Add(forRace);
        if (race.Length > 0 && !tries.Contains(race)) tries.Add(race);
        string baseRace = female ? "c0201" : "c0101";
        if (!tries.Contains(baseRace)) tries.Add(baseRace);
        string own = Path.GetFullPath(ConfigDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        Dictionary<string, string>? names = null;      // asked for once, not for each slot
        foreach (var (code, slot) in BodySlots)
            foreach (var rc in tries)
            {
                var gp = $"chara/equipment/e0000/model/{rc}e0000_{code}.mdl";
                var f = Penumbra.ResolvePlayer(gp);
                if (f.Length == 0) continue;
                string full;
                try { full = Path.GetFullPath(f); } catch { continue; }
                if (full.StartsWith(own, StringComparison.OrdinalIgnoreCase)) continue;   // our own preview file
                if (!File.Exists(full)) continue;
                var mod = Penumbra.ModNameOf(full, names ??= Penumbra.ModList());
                res.Add(new WornBodyFile(slot, rc, gp, full, mod.Length > 0 ? mod : Path.GetFileName(full)));
                break;
            }
        if (res.Count == 0) note = "No body mod is changing your character's body right now (checked " + string.Join(", ", tries) + ").";
        return res;
    }

    static bool IsRace(string r) => r.Length == 5 && r[0] == 'c' && r.Skip(1).All(char.IsDigit);

    /// <summary>When a piece for another race is opened (e.g. a c0201 piece on a Viera),
    /// switch to that race's body if your body mod has one - the piece sits in that shape.</summary>
    public void BodyFor(string race)
    {
        if (!Config.BodyWorn || BodyLoading || !IsRace(race) || BodyRaces.Contains(race)) return;
        try
        {
            if (Objects.LocalPlayer == null || !Penumbra.Available) return;
            var found = FindWornBody(race, out _);
            if (found.Any(f => f.Race == race)) LoadBody(race);
        }
        catch (Exception e) { Log.Warning(e, "Tailor: body for race"); }
    }

    public void LoadBody(string forRace = "")
    {
        _bodyRetry = false;
        string root;
        string[] files;
        var slotOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // body file -> its slot
        List<string> races;
        bool worn = Config.BodyWorn;
        if (worn)
        {
            if (!Penumbra.Available) { BodyStatus = "Penumbra isn't running."; _bodyRetry = true; return; }
            if (Objects.LocalPlayer == null) { BodyStatus = "Waiting for your character..."; _bodyRetry = true; return; }
            var found = FindWornBody(forRace, out var note);
            WornBody = found;
            if (found.Count == 0) { Body = null; BodyRaces = new(); BodyStatus = note; return; }
            root = "";
            files = found.Select(f => f.File).ToArray();
            foreach (var f in found) slotOf[f.File] = f.Slot;
            races = found.Select(f => f.Race).Distinct().ToList();
        }
        else
        {
            var dir = Penumbra.ModDirectory();
            if (dir.Length == 0) { BodyStatus = "Penumbra isn't running."; return; }
            root = Path.Combine(dir, Config.BodyModDir);
            files = Config.BodyFiles.ToArray();
            races = files.Select(f => Path.GetFileName(f).ToLowerInvariant()).Where(n => n.Length >= 5 && IsRace(n.Substring(0, 5)))
                         .Select(n => n.Substring(0, 5)).Distinct().ToList();
        }
        BodyLoading = true;
        BodyStatus = "Loading the body...";
        Task.Run(() =>
        {
            try
            {
                var b = BodyFiles.Load(root, files, out var problems);
                for (int i = 0; i < b.Sources.Count; i++)
                {
                    var sl = slotOf.TryGetValue(b.Sources[i], out var known) ? known : BodySurface.SlotOfName(b.Sources[i]);
                    if (sl.Length > 0) b.SourceSlot[i] = sl;
                }
                int yas = 0;
                foreach (var w in b.W) foreach (var k in w.Keys) if (GearEditor.IsYas(k)) { yas++; break; }
                FrameworkService.RunOnFrameworkThread(() =>
                {
                    Body = b.Empty ? null : b;
                    BodyRaces = b.Empty ? new() : races;
                    BodyLoading = false;
                    BodyStatus = b.Empty ? "None of those models had skin to copy from." :
                        $"Body{(worn ? " (what you're wearing, " + string.Join("/", races) + ")" : "")}: {files.Length} model(s), {b.P.Count:N0} points ({yas:N0} with YAS weight)." +
                        (problems.Count > 0 ? " Problems: " + string.Join("; ", problems) : "");
                    Session.Changed();
                });
            }
            catch (Exception e)
            {
                FrameworkService.RunOnFrameworkThread(() => { BodyLoading = false; BodyStatus = "Couldn't load the body: " + e.Message; });
            }
        });
    }

    void OpenMain() => _main.IsOpen = true;

    /// <summary>/tailor opens or closes Tailor; /tailor view (or body) opens the body view too (0.1.19).</summary>
    void OnCommand(string args)
    {
        var a = args.Trim().ToLowerInvariant();
        if (a is "view" or "body" or "bodyview" or "body view") { _main.IsOpen = true; ViewWindow.Show(); return; }
        if (a.StartsWith("probe") && PI.IsDev) { Probe.Start(double.TryParse(a[5..].Trim(), out var sec) && sec > 0 ? sec : 8); return; }   // dev only: HairProbe
        _main.Toggle();
    }

    // the windows, then the gizmo on your character (it needs to know what the window showed this frame)
    void DrawUi()
    {
        Cost.Begin();
        using (Cost.Time("windows")) _windows.Draw();
        if (!Dalamud.Bindings.ImGui.ImGui.IsMouseDown(Dalamud.Bindings.ImGui.ImGuiMouseButton.Left) && !Dalamud.Bindings.ImGui.ImGui.IsAnyItemActive()) Session.Moves.Done();      // 0.2.90: a drag is one step to undo
        using (Cost.Time("gizmo")) World.Draw();
        using (Cost.Time("brush on me")) World.DrawBrush();
        Cost.End("drawing");
    }

    /// <summary>0.2.12: how long Tailor's drawing takes, by piece (logged when slow). Update has its own.</summary>
    public readonly FrameCost Cost = new();
    /// <summary>Dev only: measures how far the hair's bones swing ("/tailor probe").</summary>
    public readonly HairProbe Probe = new();
    readonly FrameCost _updateCost = new();

    volatile bool _closing;      // 0.2.96: Tailor is being closed: the warm-up stops where it is
    /// <summary>0.2.12: off the game's frame, once after loading: compiles the code the windows run ahead (WarmUp.cs) and reads the
    /// game's equipment table, so the first frame of the window doesn't do either.</summary>
    void GetReady()
    {
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        int n = WarmUp.Run(() => _closing, typeof(Plugin), typeof(MainWindow), typeof(BodyViewWindow), typeof(BodyView), typeof(WorldGizmo), typeof(Session), typeof(SizeTab), typeof(PutBackPanel), typeof(SizePreview),
                           typeof(PickPreview), typeof(Theme), typeof(Art), typeof(WornStatus), typeof(PenumbraBridge), typeof(FrameCost));
        if (_closing) return;
        new SavedHair().ToJson();      // the hair's settings are written out on the frame: .NET looks the types over the first time
        double code = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        EqpTable();
        if (_closing) return;
        Log.Information($"Tailor: warmed up off the game's frame ({n} methods compiled in {code:F0} ms, then the equipment table read; {System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F0} ms in all)");
    }

    /// <summary>0.4.2: said at the top of the window: mods the game closed on half way through a change.</summary>
    public string CutOff = "";
    DateTime _cutOffAt; bool _cutOffLooked;
    /// <summary>Once, as soon as Penumbra says where the mods are: was one cut off half way the last time?</summary>
    void LookForCutOff()
    {
        if (_cutOffLooked || DateTime.UtcNow < _cutOffAt) return; _cutOffAt = DateTime.UtcNow.AddSeconds(2); string mods = Penumbra.ModDirectory(); if (mods.Length == 0) return; _cutOffLooked = true;
        System.Threading.Tasks.Task.Run(() =>
        {
            var all = Backups.CutOffHalfWay(mods); if (all.Count == 0) return; var h = all.Where(x => !x.Missing).ToList(); var lost = all.Where(x => x.Missing).ToList(); static string Names(List<BackupStore.Half> of) => string.Join(", ", of.Take(3).Select(x => x.Entry.ModName)) + (of.Count > 3 ? $" and {of.Count - 3} more" : "");
            string says = (h.Count > 0 ? $"The last time, Tailor was cut off half way through changing {Names(h)}: part old, part new now. Your files are safe. Put it back, or finish it, on the Backups tab." : "") + (lost.Count > 0 ? $"{(h.Count > 0 ? " " : "")}Tailor was cut off half way through changing {Names(lost)}, and can't find that among your mods now. The Backups tab says more." : "");
            Framework.RunOnFrameworkThread(() => { if (_closing) return; CutOff = says; Chat.Print("[Tailor] " + CutOff); Log.Warning($"Tailor: {all.Count} mods were cut off half way through a change"); });
        });
    }

    /// <summary>Being switched off: nothing new is begun.</summary>
    public bool Gone => _closing;
    /// <summary>0.4.1: files of a mod were written outside the open piece's own save (mod, files).</summary>
    public Action<string, List<string>>? FilesWritten;

    public void Dispose()
    {
        _closing = true;
        PI.UiBuilder.OpenMainUi -= OpenMain;
        PI.UiBuilder.OpenConfigUi -= OpenMain;
        FrameworkService.Update -= OnUpdate;
        Commands.RemoveHandler("/tailor");
        PI.UiBuilder.Draw -= DrawUi;
        _windows.RemoveAllWindows();
        // 0.2.95: one that fails doesn't keep the rest from being let go (the preview in Penumbra would stay on your character)
        foreach (var (what, close) in new (string, Action)[]
        {
            ("Penumbra's messages", () => Changes?.Dispose()), ("the window", _main.Dispose), ("the gizmo", World.Dispose), ("the open piece", Session.Dispose),
            ("the physics preview", Physics.Close), ("the body view", View.Dispose), ("the title font", TitleFont.Dispose), ("the text font", TextFont.Dispose), ("the settings", SaveConfig),
        })
            try { close(); } catch (Exception e) { Log.Error(e, $"Tailor: closing {what}"); }
    }
}
