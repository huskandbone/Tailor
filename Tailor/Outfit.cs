// Tailor 0.2.2 - what the character has on right now, read from the game (each slot's model and the hairstyle), so Tailor
// notices a change of clothes: the outfit list updates by itself, and a piece you're no longer wearing doesn't stay open.
using System;
using System.Linq;
using System.Text.RegularExpressions;
using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace Tailor;

public sealed class Outfit
{
    /// <summary>The model set in each slot: Head, Body, Hands, Legs, Feet, Ears, Neck, Wrists, right ring, left ring
    /// (0 = nothing on - the game draws its own smallclothes there).</summary>
    public readonly ushort[] Gear = new ushort[10];
    public byte Hair, Race, Sex, Tribe;

    public string Key => string.Join(",", Gear) + $"|{Hair}|{Race}|{Sex}|{Tribe}";

    /// <summary>Game thread: the local character's outfit, or null when there is no character.</summary>
    public static unsafe Outfit? Read()
    {
        var me = Plugin.Objects.LocalPlayer;
        if (me == null || me.Address == IntPtr.Zero) return null;
        var ch = (Character*)me.Address;
        var o = new Outfit();
        for (int i = 0; i < 10; i++) o.Gear[i] = ch->DrawData.Equipment((DrawDataContainer.EquipmentSlot)i).Id;
        var c = ch->DrawData.CustomizeData;
        o.Hair = c.Hairstyle; o.Race = c.Race; o.Sex = c.Sex; o.Tribe = c.Tribe;
        return o;
    }

    static readonly string[] Gearish = { "met", "top", "glv", "dwn", "sho" };
    static readonly string[] Accessory = { "ear", "nek", "wrs", "rir", "ril" };
    static readonly Regex EqPath = new(@"chara/equipment/e(\d{4})/model/c\d{4}e\d{4}_(met|top|glv|dwn|sho)\.mdl$", RegexOptions.IgnoreCase);
    static readonly Regex AccPath = new(@"chara/accessory/a(\d{4})/model/c\d{4}a\d{4}_(ear|nek|wrs|rir|ril)\.mdl$", RegexOptions.IgnoreCase);
    static readonly Regex HairPath = new(@"chara/human/c\d{4}/obj/hair/h(\d{4})/model/", RegexOptions.IgnoreCase);

    /// <summary>Whether this outfit still has the piece on: true / false, or null for a piece the slots say nothing about
    /// (a face, a tail, a body part).</summary>
    public bool? Wears(WornModel w)
    {
        bool known = false;
        foreach (var g0 in w.GamePaths)
        {
            var g = g0.Replace('\\', '/');
            var m = EqPath.Match(g);
            if (m.Success)
            {
                known = true;
                int slot = Array.IndexOf(Gearish, m.Groups[2].Value.ToLowerInvariant());
                if (slot >= 0 && Gear[slot] == ushort.Parse(m.Groups[1].Value)) return true;
                continue;
            }
            m = AccPath.Match(g);
            if (m.Success)
            {
                known = true;
                int slot = 5 + Array.IndexOf(Accessory, m.Groups[2].Value.ToLowerInvariant());
                if (slot >= 5 && Gear[slot] == ushort.Parse(m.Groups[1].Value)) return true;
                continue;
            }
            m = HairPath.Match(g);
            if (m.Success)
            {
                known = true;
                if (Hair == ushort.Parse(m.Groups[1].Value)) return true;
            }
        }
        return known ? false : null;
    }
}
