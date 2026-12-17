// Tailor 0.2.34 - what it asks Glamourer: wearing another hairstyle for a while (to see a hair opened from any mod, a mashup,
// on the character), and putting the hair back as it was. Only the hairstyle changes; everything else stays as Glamourer has it.
using System;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Newtonsoft.Json.Linq;

namespace Tailor;

public sealed class GlamourerBridge
{
    const ulong Once = 1, Customization = 4;
    readonly ICallGateSubscriber<int, uint, (int, JObject?)> _get;
    readonly ICallGateSubscriber<object, int, uint, ulong, int> _apply;
    JObject? _before;                       // the state before we changed the hairstyle (put back as it was)
    public int WearingFor { get; private set; } = -1;     // the hairstyle we put on, -1 = none

    public GlamourerBridge(IDalamudPluginInterface pi)
    {
        _get = pi.GetIpcSubscriber<int, uint, (int, JObject?)>("Glamourer.GetState");
        _apply = pi.GetIpcSubscriber<object, int, uint, ulong, int>("Glamourer.ApplyState");
    }

    /// <summary>The hairstyle the character has now (from Glamourer), or -1.</summary>
    public int Hairstyle(out string error)
    {
        error = "";
        try
        {
            var (ec, st) = _get.InvokeFunc(0, 0);
            if (ec != 0 || st == null) { error = $"Glamourer couldn't read your character ({ec})."; return -1; }
            return st["Customize"]?["Hairstyle"]?["Value"]?.Value<int>() ?? -1;
        }
        catch (Exception e) { error = "Glamourer isn't answering: " + e.Message; return -1; }
    }

    /// <summary>Puts hairstyle on the character for now (remembering the state before, the first time).</summary>
    public bool Wear(int hairstyle, out string error)
    {
        error = "";
        try
        {
            var (ec, st) = _get.InvokeFunc(0, 0);
            if (ec != 0 || st == null) { error = $"Glamourer couldn't read your character ({ec})."; return false; }
            if (st["Customize"]?["Hairstyle"] is not JObject hs) { error = "Glamourer's state has no hairstyle."; return false; }
            _before ??= (JObject)st.DeepClone();
            hs["Value"] = hairstyle; hs["Apply"] = true;
            int r = _apply.InvokeFunc(st, 0, 0, Once | Customization);
            if (r != 0) { error = $"Glamourer didn't change the hairstyle ({r})."; return false; }
            WearingFor = hairstyle;
            Plugin.Log.Information($"Tailor: wearing hairstyle {hairstyle} for now (Glamourer)");
            return true;
        }
        catch (Exception e) { error = "Glamourer isn't answering: " + e.Message; return false; }
    }

    /// <summary>Puts the hair back as it was before Wear.</summary>
    public void PutBack()
    {
        if (_before == null) return;
        try
        {
            int r = _apply.InvokeFunc(_before, 0, 0, Once | Customization);
            Plugin.Log.Information($"Tailor: hair put back as it was ({r})");
        }
        catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't put the hair back"); }
        _before = null; WearingFor = -1;
    }
}
