// Tailor - the Size tab's before and after (0.2.10): a texture as it is and as the fix would make it, side by side and
// zoomable, before anything is changed. The "after" is made exactly as the fix would make it, into a spare file outside
// the mod (deleted once it's on screen); the mod's own file is only read.
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Lumina.Data.Files;
using Tailor.Core;

namespace Tailor;

public sealed class SizePreview : IDisposable
{
    readonly Func<string, TexInfo, int, byte[]> _convert;     // Penumbra's converter (background thread)
    List<(SizeFile f, int target)> _list = new();
    int _i;
    IDalamudTextureWrap? _before, _after;
    string _status = "", _beforeLabel = "", _afterLabel = "";
    float _zoom = 1f;
    Vector2 _centre = new(0.5f, 0.5f);
    int _gen;

    static float S => ImGuiHelpers.GlobalScale;

    public SizePreview(Func<string, TexInfo, int, byte[]> convert) { _convert = convert; }

    public bool IsOpen => _list.Count > 0;

    public void Show(List<(SizeFile f, int target)> list, int index = 0)
    {
        if (list.Count == 0) return;
        _list = list; _i = Math.Clamp(index, 0, list.Count - 1);
        Load();
    }

    public void Close() { _list = new(); _gen++; Free(); }

    void Free()
    {
        _before?.Dispose(); _before = null;
        _after?.Dispose(); _after = null;
    }

    public void Dispose() => Close();

    void Load()
    {
        int gen = ++_gen;
        Free();
        _zoom = 1f; _centre = new(0.5f, 0.5f);
        var (f, target) = _list[_i];
        _status = "Getting it ready...";
        _beforeLabel = _afterLabel = "";
        Task.Run(async () =>
        {
            string tmp = Path.Combine(Path.GetTempPath(), "Tailor-size", "preview_" + Guid.NewGuid().ToString("N") + ".tex");
            IDalamudTextureWrap? before = null, after = null;
            try
            {
                var b = File.ReadAllBytes(f.FullPath);
                var t = TexShrink.Read(b) ?? throw new InvalidOperationException("not a texture Tailor understands");
                var plan = TexShrink.PlanFor(t, target);
                if (!plan.Ok) throw new InvalidOperationException(plan.Why);
                var from = plan.ViaPenumbra ? _convert(f.FullPath, t, plan.PenumbraType) : b;
                var small = plan.Drops > 0 ? TexShrink.Shrink(from, plan.Drops) : from;
                var a = TexShrink.Read(small)!;
                Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
                File.WriteAllBytes(tmp, small);
                before = await Plugin.Textures.CreateFromTexFileAsync(Plugin.Data.GameData.GetFileFromDisk<TexFile>(f.FullPath), "Tailor size before");
                after = await Plugin.Textures.CreateFromTexFileAsync(Plugin.Data.GameData.GetFileFromDisk<TexFile>(tmp), "Tailor size after");
                string bl = $"Now: {t.Width}x{t.Height} {t.FormatName}, {SizeReport.MiB(t.Vram)}";
                string al = $"After: {a.Width}x{a.Height} {a.FormatName}, {SizeReport.MiB(a.Vram)}" + (plan.ViaPenumbra ? " (Penumbra's converter)" : " (the copy already inside)");
                await Plugin.FrameworkService.RunOnFrameworkThread(() =>
                {
                    if (gen != _gen) { before.Dispose(); after.Dispose(); return; }
                    _before = before; _after = after; _beforeLabel = bl; _afterLabel = al; _status = "";
                });
            }
            catch (Exception e)
            {
                before?.Dispose(); after?.Dispose();
                Plugin.Log.Warning(e, $"Tailor: couldn't preview {f.RelPath}");
                await Plugin.FrameworkService.RunOnFrameworkThread(() => { if (gen == _gen) _status = "Couldn't show it: " + e.Message; });
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        });
    }

    public void Draw()
    {
        if (!IsOpen) return;
        var (f, target) = _list[_i];
        ImGui.Spacing();
        Theme.Section(Ico.Search, "Before and after");
        Theme.Wrapped($"{Path.GetFileName(f.RelPath)}  ({_i + 1} of {_list.Count})  ·  {f.SuggestWhy}", Theme.Cream);
        if (f.Role is TexRole.Bump or TexRole.Mask)
            ImGui.TextDisabled(f.Role == TexRole.Bump ? "A bump texture looks blue or red-green as a picture: that's normal. Compare the detail, not the colours."
                                                      : "A mask texture looks odd as a picture: that's normal. Compare the detail, not the colours.");
        if (_list.Count > 1)
        {
            if (Theme.SoftButton(Ico.Eye, "Previous##pv")) { _i = (_i + _list.Count - 1) % _list.Count; Load(); }
            ImGui.SameLine();
            if (Theme.SoftButton(Ico.Eye, "Next##pv")) { _i = (_i + 1) % _list.Count; Load(); }
            ImGui.SameLine();
        }
        if (Theme.SoftButton(Ico.Close, "Close##pv")) { Close(); return; }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(160 * S);
        ImGui.SliderFloat("Zoom##pv", ref _zoom, 1f, 8f, "%.0fx");
        if (_status.Length > 0) { Theme.Wrapped(_status, _status.StartsWith("Couldn't") ? Theme.Rose : Theme.Muted); return; }
        if (_before == null || _after == null) return;

        float side = Math.Min(340 * S, (ImGui.GetContentRegionAvail().X - 12 * S) / 2f);
        float aspect = _before.Height / (float)Math.Max(1, _before.Width);
        var size = new Vector2(side, side * aspect);
        float half = 0.5f / _zoom;
        var c = new Vector2(Math.Clamp(_centre.X, half, 1 - half), Math.Clamp(_centre.Y, half, 1 - half));
        Vector2 uv0 = c - new Vector2(half), uv1 = c + new Vector2(half);

        ImGui.BeginGroup();
        ImGui.TextDisabled(_beforeLabel);
        var p0 = ImGui.GetCursorScreenPos();
        ImGui.Image(_before.Handle, size, uv0, uv1);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Click a spot to look at it closer (with the zoom).");
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                var rel = (ImGui.GetMousePos() - p0) / size;
                _centre = uv0 + rel * (uv1 - uv0);
                if (_zoom < 2f) _zoom = 4f;
            }
        }
        ImGui.EndGroup();
        ImGui.SameLine(0, 12 * S);
        ImGui.BeginGroup();
        ImGui.TextDisabled(_afterLabel);
        ImGui.Image(_after.Handle, size, uv0, uv1);
        ImGui.EndGroup();
        ImGui.TextDisabled("Nothing has changed yet. The game shows the smaller picture whenever you're a few steps from the camera, so up close is where to look.");
    }
}
