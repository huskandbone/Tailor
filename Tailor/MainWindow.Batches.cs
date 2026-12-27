// Tailor 0.4.1 - the Backups tab's lines for a change to several mods at once, with one button for all of it, and (0.4.2) the mods that were cut off
// half way through a change, at the top. The putting back itself, and what it asks first, is in PutBackPanel.cs (0.4.3).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Tailor.Core;

namespace Tailor;

public sealed partial class MainWindow
{
    readonly PutBackPanel _back; List<BackupStore.Half> _halves = new();

    /// <summary>Puts a mod that was cut off half way back, or finishes it. With later changes on top, it's asked about like any other.</summary>
    void SettleHalf(BackupStore.Half h, bool finish)
    {
        if (!finish && h.Other.Count > 0 && h.Later.Count > 0) { _back.Ask(new() { h.Entry }); return; } var store = _p.Backups;
        _back.Run(1, (tell, _) => { try { store.Settle(h, finish); } finally { tell(h.Dir, h.Entry.Paths); } return (true, $"{h.Entry.ModName} is whole again: {(finish ? "the change is done." : "it's what it was before.")}", null); });
    }

    void DrawHalves()
    {
        foreach (var h in _halves.ToList())
        {
            string change = $"The change from {h.Entry.Saved:g} ({(h.Entry.BatchName.Length > 0 ? h.Entry.BatchName : h.Entry.Note)}) didn't get to its end";
            if (h.Missing)
            {
                Theme.Section(Ico.Undo, $"{h.Entry.ModName} was cut off half way, and can't be found"); Theme.Wrapped($"{change}, and none of your mods has its files now. Its backup is safe. If you renamed the mod's folder, call it \"{h.Entry.Mod}\" again and look here once more.", Theme.Peach);
                if (Theme.SoftButton(Ico.Close, $"Forget it##half{h.Entry.Folder}")) { try { _p.Backups.Forget(h); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Plugin.Log.Warning(e, "Tailor: forgetting a half done mod"); } LoadBackups(); } if (ImGui.IsItemHovered()) ImGui.SetTooltip("For a mod you deleted. Tailor stops looking for it; the backup stays."); ImGui.Spacing(); continue;
            }
            Theme.Section(Ico.Undo, $"{h.Entry.ModName} was cut off half way"); Theme.Wrapped($"{change}, so part of this mod is old and part new. Your files are safe." + (h.Moved ? $" Its folder is called \"{h.Dir}\" now." : "") + (h.Other.Count > 0 ? $" {h.Other.Count} {(h.Other.Count == 1 ? "file was" : "files were")} changed since: what's there now is backed up first." : ""), Theme.Peach);
            if (Theme.SoftButton(Ico.Undo, $"Put it back##half{h.Entry.Folder}")) SettleHalf(h, false); if (ImGui.IsItemHovered()) ImGui.SetTooltip("The mod becomes what it was before that change, every file.");
            if (h.CanFinish) { Theme.Flow(Theme.ButtonWidth("Finish it")); if (Theme.SoftButton(Ico.Needle, $"Finish it##half{h.Entry.Folder}")) SettleHalf(h, true); if (ImGui.IsItemHovered()) ImGui.SetTooltip("The rest of the change is written. It can still be put back after."); } ImGui.Spacing();
        }
    }

    /// <summary>One line for a batch, and its outfits under it when it's opened.</summary>
    void DrawBatchRow(List<BackupEntry> of)
    {
        var e = of[0]; int mods = of.Select(x => x.Mod).Distinct(StringComparer.OrdinalIgnoreCase).Count(); ImGui.TableNextRow(); ImGui.TableNextColumn(); ImGui.Text(of.Min(x => x.Saved).ToString("g")); ImGui.TableNextColumn();
        bool open = ImGui.TreeNodeEx($"{mods} {(mods == 1 ? "mod" : "mods")} at once##{e.Batch}"); if (!open) ImGui.TextDisabled(string.Join(", ", of.Take(3).Select(x => x.ModName)) + (of.Count > 3 ? ", ..." : ""));
        ImGui.TableNextColumn(); ImGui.TextUnformatted("One batch"); ImGui.TableNextColumn(); ImGui.TextWrapped(e.BatchName); ImGui.TableNextColumn(); if (Theme.SoftButton(Ico.Undo, $"All back##{e.Batch}")) _back.Ask(of); if (ImGui.IsItemHovered()) ImGui.SetTooltip("Puts all of it back. It asks first, and says what changed since.");
        if (!open) return;
        foreach (var x in of.OrderBy(x => x.ModName, StringComparer.OrdinalIgnoreCase)) { ImGui.TableNextRow(); ImGui.TableNextColumn(); ImGui.TableNextColumn(); ImGui.Text(x.ModName); ImGui.TextDisabled($"{x.Files.Count} files"); ImGui.TableNextColumn(); ImGui.TableNextColumn(); ImGui.TextWrapped(x.Note); ImGui.TableNextColumn(); if (Theme.SoftButton(Ico.Undo, $"Restore##{x.Folder}")) _back.Ask(new() { x }); }
        ImGui.TreePop();
    }
}
