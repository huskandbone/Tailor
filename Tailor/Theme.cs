// Tailor - the look: violet and starlight gold on a night-sky indigo, rounded everything, sticker icons, stitched
// seams, pins for sliders and stars for ticks. Pushed around each of the plugin's own windows (PreDraw / PostDraw), so
// the rest of the game's UI is left alone.
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;

namespace Tailor;

public static class Theme
{
    // the palette
    public static readonly Vector4 Gold = Rgb(0xFFD98F);        // stars, icons, headers
    public static readonly Vector4 Bright = Rgb(0xC3B1FF);      // light violet: hovers, highlights
    public static readonly Vector4 Accent = Rgb(0x8466F0);      // violet: buttons, the picked thing
    public static readonly Vector4 Rose = Rgb(0xFF7A93);        // errors
    public static readonly Vector4 Mint = Rgb(0x8FF0C4);        // done / fine
    public static readonly Vector4 Peach = Rgb(0xFFC58F);       // heads-up
    public static readonly Vector4 Cream = Rgb(0xF5F2FF);       // text
    public static readonly Vector4 Muted = Rgb(0xA8A2C6);       // quiet text
    public static readonly Vector4 Night = Rgb(0x191630);       // the window
    public static readonly Vector4 NightLight = Rgb(0x231F40);  // panels
    public static readonly Vector4 NightFrame = Rgb(0x332C58);  // boxes, quiet buttons
    static readonly Vector4 FrameHover = Rgb(0x40376B);
    static readonly Vector4 FrameActive = Rgb(0x4D4380);
    static readonly Vector4 Hover = Rgb(0x967BFF);
    static readonly Vector4 Pressed = Rgb(0xA994FF);

    public static Vector4 Rgb(uint hex, float a = 1f) =>
        new(((hex >> 16) & 0xFF) / 255f, ((hex >> 8) & 0xFF) / 255f, (hex & 0xFF) / 255f, a);
    public static Vector4 A(Vector4 c, float a) => new(c.X, c.Y, c.Z, a);
    public static uint U(Vector4 c) => ImGui.ColorConvertFloat4ToU32(c);

    /// <summary>0.2.95: a long list of rows of one height: only the ones in sight are drawn.</summary>
    public static void Rows(int count, Action<int> row)
    {
        var c = ImGui.ImGuiListClipper();
        c.Begin(count);
        while (c.Step()) for (int i = c.DisplayStart; i < c.DisplayEnd; i++) row(i);
        c.End();
        c.Destroy();
    }

    static readonly (ImGuiCol col, Vector4 v)[] Colors =
    {
        (ImGuiCol.Text, Cream),
        (ImGuiCol.TextDisabled, Muted),
        (ImGuiCol.WindowBg, A(Night, 0.97f)),
        (ImGuiCol.ChildBg, A(NightLight, 0.85f)),
        (ImGuiCol.PopupBg, A(NightLight, 0.98f)),
        (ImGuiCol.Border, A(Bright, 0.26f)),
        (ImGuiCol.FrameBg, NightFrame),
        (ImGuiCol.FrameBgHovered, FrameHover),
        (ImGuiCol.FrameBgActive, FrameActive),
        (ImGuiCol.TitleBg, Rgb(0x221C48)),
        (ImGuiCol.TitleBgActive, Rgb(0x4B3CA6)),
        (ImGuiCol.TitleBgCollapsed, Rgb(0x221C48, 0.8f)),
        (ImGuiCol.ScrollbarBg, A(Night, 0.4f)),
        (ImGuiCol.ScrollbarGrab, A(Bright, 0.35f)),
        (ImGuiCol.ScrollbarGrabHovered, A(Bright, 0.55f)),
        (ImGuiCol.ScrollbarGrabActive, A(Bright, 0.75f)),
        (ImGuiCol.CheckMark, Gold),
        (ImGuiCol.SliderGrab, Bright),
        (ImGuiCol.SliderGrabActive, Gold),
        (ImGuiCol.Button, A(Accent, 0.80f)),
        (ImGuiCol.ButtonHovered, Hover),
        (ImGuiCol.ButtonActive, Pressed),
        (ImGuiCol.Header, A(Accent, 0.38f)),
        (ImGuiCol.HeaderHovered, A(Accent, 0.55f)),
        (ImGuiCol.HeaderActive, A(Accent, 0.70f)),
        (ImGuiCol.Separator, A(Bright, 0.25f)),
        (ImGuiCol.SeparatorHovered, A(Bright, 0.5f)),
        (ImGuiCol.SeparatorActive, Bright),
        (ImGuiCol.ResizeGrip, A(Bright, 0.25f)),
        (ImGuiCol.ResizeGripHovered, A(Bright, 0.6f)),
        (ImGuiCol.ResizeGripActive, Bright),
        (ImGuiCol.Tab, Rgb(0x2C2650)),
        (ImGuiCol.TabHovered, Hover),
        (ImGuiCol.TabActive, A(Accent, 0.90f)),
        (ImGuiCol.TabUnfocused, Rgb(0x242043)),
        (ImGuiCol.TabUnfocusedActive, A(Accent, 0.6f)),
        (ImGuiCol.TableHeaderBg, Rgb(0x2C2650)),
        (ImGuiCol.TableBorderStrong, A(Bright, 0.25f)),
        (ImGuiCol.TableBorderLight, A(Bright, 0.12f)),
        (ImGuiCol.TableRowBg, new Vector4(0, 0, 0, 0)),
        (ImGuiCol.TableRowBgAlt, A(Bright, 0.05f)),
        (ImGuiCol.TextSelectedBg, A(Bright, 0.35f)),
        (ImGuiCol.ModalWindowDimBg, Rgb(0x0B0A18, 0.6f)),
        (ImGuiCol.PlotHistogram, Bright),
    };

    static readonly (ImGuiStyleVar v, float f)[] Floats =
    {
        (ImGuiStyleVar.WindowRounding, 12f),
        (ImGuiStyleVar.ChildRounding, 10f),
        (ImGuiStyleVar.FrameRounding, 10f),
        (ImGuiStyleVar.PopupRounding, 10f),
        (ImGuiStyleVar.GrabRounding, 10f),
        (ImGuiStyleVar.TabRounding, 10f),
        (ImGuiStyleVar.ScrollbarRounding, 8f),
        (ImGuiStyleVar.GrabMinSize, 12f),
        (ImGuiStyleVar.WindowBorderSize, 1f),
        (ImGuiStyleVar.ChildBorderSize, 1f),
    };

    static readonly (ImGuiStyleVar v, Vector2 f)[] Vecs =
    {
        (ImGuiStyleVar.WindowPadding, new Vector2(12, 12)),
        (ImGuiStyleVar.FramePadding, new Vector2(10, 5)),
        (ImGuiStyleVar.ItemSpacing, new Vector2(8, 6)),
        (ImGuiStyleVar.CellPadding, new Vector2(6, 4)),
    };

    static IDisposable? _font;
    public static float S => ImGuiHelpers.GlobalScale;

    /// <summary>The colours, the rounding and (unless turned off) the rounded font - around one window.</summary>
    public static void Push(Plugin p)
    {
        foreach (var (c, v) in Colors) ImGui.PushStyleColor(c, v);
        foreach (var (v, f) in Floats) ImGui.PushStyleVar(v, f * (v is ImGuiStyleVar.WindowBorderSize or ImGuiStyleVar.ChildBorderSize ? 1f : ImGuiHelpers.GlobalScale));
        foreach (var (v, f) in Vecs) ImGui.PushStyleVar(v, f * ImGuiHelpers.GlobalScale);
        try { _font = p.Config.CuteFont ? p.TextFont.Push() : null; } catch { _font = null; }
    }

    public static void Pop()
    {
        try { _font?.Dispose(); } catch { }
        _font = null;
        ImGui.PopStyleVar(Floats.Length + Vecs.Length);
        ImGui.PopStyleColor(Colors.Length);
    }

    // ------------------------------------------------------------------ little drawing helpers

    /// <summary>A sticker icon, inline with the text after it. (color: only its alpha is used - stickers have their own colours.)</summary>
    public static void Icon(Ico icon, Vector4? color = null) => Art.Icon(icon, 1.2f, color?.W ?? 1f);

    /// <summary>A sticker then a line of text, on one line.</summary>
    public static void IconText(Ico icon, string text, Vector4? iconColor = null, Vector4? textColor = null)
    {
        Art.Icon(icon, 1.2f, iconColor?.W ?? 1f);
        ImGui.SameLine(0, 6 * S);
        if (textColor is { } t) ImGui.TextColored(t, text); else ImGui.TextUnformatted(text);
    }

    /// <summary>A row of stitches from a to b (a seam): short gold dashes.</summary>
    public static void Stitch(ImDrawListPtr dl, Vector2 a, Vector2 b, uint col, float thick = 1.6f, float dash = 5f, float gap = 4f)
    {
        var d = b - a;
        float len = d.Length();
        if (len < 1f) return;
        d /= len;
        dash *= S; gap *= S;
        for (float t = 0; t < len; t += dash + gap)
            dl.AddLine(a + d * t, a + d * MathF.Min(len, t + dash), col, thick * S);
    }

    /// <summary>Stitches round a box, a little inside its edge (a sewn-on patch).</summary>
    public static void StitchBox(ImDrawListPtr dl, Vector2 min, Vector2 max, uint col, float inset = 3.5f, float corner = 5f)
    {
        float i = inset * S, c = corner * S;
        Stitch(dl, new Vector2(min.X + i + c, min.Y + i), new Vector2(max.X - i - c, min.Y + i), col);
        Stitch(dl, new Vector2(min.X + i + c, max.Y - i), new Vector2(max.X - i - c, max.Y - i), col);
        Stitch(dl, new Vector2(min.X + i, min.Y + i + c), new Vector2(min.X + i, max.Y - i - c), col);
        Stitch(dl, new Vector2(max.X - i, min.Y + i + c), new Vector2(max.X - i, max.Y - i - c), col);
    }

    /// <summary>A header: a sticker, the title, and a seam running to the edge.</summary>
    public static void Section(Ico icon, string title)
    {
        ImGui.Spacing();
        Art.Icon(icon, 1.35f);
        ImGui.SameLine(0, 7 * S);
        ImGui.TextColored(Cream, title);
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        float right = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        float y = MathF.Round((min.Y + max.Y) / 2) + 1;
        if (right - max.X > 30 * S) Stitch(ImGui.GetWindowDrawList(), new Vector2(max.X + 10 * S, y), new Vector2(right, y), U(A(Gold, 0.45f)));
        ImGui.Dummy(new Vector2(0, 2 * S));
    }

    /// <summary>Wrapped text in a colour.</summary>
    public static void Wrapped(string text, Vector4 color)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    /// <summary>A small rounded tag (YAS, saved...) drawn at a screen position; returns its width.</summary>
    public static float Pill(ImDrawListPtr dl, Vector2 at, string text, Vector4 bg, Vector4 fg)
    {
        var ts = ImGui.CalcTextSize(text);
        var pad = new Vector2(7, 2) * S;
        var size = ts + pad * 2;
        dl.AddRectFilled(at, at + size, U(bg), size.Y / 2);
        dl.AddText(at + pad, U(fg), text);
        return size.X;
    }

    public static float PillWidth(string text) => ImGui.CalcTextSize(text).X + 14 * S;

    static string Shown(string label)
    {
        int cut = label.IndexOf("##", StringComparison.Ordinal);
        return cut >= 0 ? label.Substring(0, cut) : label;
    }

    /// <summary>How wide a sticker button with this label comes out.</summary>
    public static float ButtonWidth(string label, bool icon = true)
    {
        float fh = ImGui.GetFrameHeight();
        string shown = Shown(label);
        float isz = icon ? MathF.Min(MathF.Round(ImGui.GetFontSize() * 1.2f), fh - 2 * S) : 0;
        return ImGui.GetStyle().FramePadding.X * 2 + isz + (icon && shown.Length > 0 ? 6 * S : 0) + ImGui.CalcTextSize(shown).X;
    }

    /// <summary>A button with a sticker and a label, in whatever button colours are pushed. Text after ## is its id only.</summary>
    static bool StickerButton(Ico? icon, string label, Vector4? text = null)
    {
        var st = ImGui.GetStyle();
        float fh = ImGui.GetFrameHeight();
        string shown = Shown(label);
        float isz = icon != null ? MathF.Min(MathF.Round(ImGui.GetFontSize() * 1.2f), fh - 2 * S) : 0;
        float gap = icon != null && shown.Length > 0 ? 6 * S : 0;
        var ts = ImGui.CalcTextSize(shown);
        bool r = ImGui.Button("##sb" + label, new Vector2(st.FramePadding.X * 2 + isz + gap + ts.X, fh));
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var dl = ImGui.GetWindowDrawList();
        float cy = (min.Y + max.Y) / 2;
        if (icon is { } ic) Art.Draw(dl, ic, new Vector2(min.X + st.FramePadding.X, cy - isz / 2), isz);
        if (shown.Length > 0)
            dl.AddText(new Vector2(min.X + st.FramePadding.X + isz + gap, cy - ts.Y / 2), ImGui.GetColorU32(text ?? st.Colors[(int)ImGuiCol.Text]), shown);
        return r;
    }

    /// <summary>Buttons in a row where one is picked (like radio buttons, but chunkier). Returns true when the pick changed.</summary>
    public static bool Segmented(string id, string[] labels, ref int picked, string[]? tips = null, Ico[]? icons = null)
    {
        bool changed = false;
        float right = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        for (int i = 0; i < labels.Length; i++)
        {
            Ico? ic = icons != null && i < icons.Length ? icons[i] : null;
            // onto the next line when the window is too narrow for the row
            if (i > 0 && ImGui.GetItemRectMax().X + 4 * S + ButtonWidth(labels[i], ic != null) <= right) ImGui.SameLine(0, 4 * S);
            bool on = picked == i;
            ImGui.PushStyleColor(ImGuiCol.Button, on ? A(Accent, 0.95f) : NightFrame);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, on ? Hover : FrameHover);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, on ? Pressed : FrameActive);
            bool clicked = StickerButton(ic, labels[i] + "##" + id + i, on ? Rgb(0xFFFFFF) : Cream);
            ImGui.PopStyleColor(3);
            if (on)
            {
                var a = ImGui.GetItemRectMin(); var b = ImGui.GetItemRectMax();
                StitchBox(ImGui.GetWindowDrawList(), a, b, U(A(Gold, 0.9f)), 2.5f, 6f);
            }
            if (clicked && picked != i) { picked = i; changed = true; }
            if (tips != null && i < tips.Length && tips[i].Length > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(tips[i]);
        }
        return changed;
    }

    /// <summary>The window's main tabs, as round pills with stickers: the picked one filled, with a seam under it.</summary>
    public static bool Tabs(string id, IReadOnlyList<(string key, string label, Ico icon)> tabs, ref string current, float reserve = 0)
    {
        bool changed = false;
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 99f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(13, 6) * S);
        float right = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X - reserve;
        for (int i = 0; i < tabs.Count; i++)
        {
            var (key, label, icon) = tabs[i];
            // side by side while they fit; a narrow window gets a second row (with room for the seam under the first)
            if (i > 0)
            {
                if (ImGui.GetItemRectMax().X + 6 * S + ButtonWidth(label) <= right) ImGui.SameLine(0, 6 * S);
                else ImGui.Dummy(new Vector2(0, 3 * S));
            }
            bool on = current == key;
            ImGui.PushStyleColor(ImGuiCol.Button, on ? A(Accent, 0.95f) : A(NightFrame, 0.75f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, on ? Hover : FrameHover);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, on ? Pressed : FrameActive);
            if (StickerButton(icon, label + "##" + id + key, on ? Rgb(0xFFFFFF) : Muted) && !on) { current = key; changed = true; }
            ImGui.PopStyleColor(3);
            if (on)
            {
                var a = ImGui.GetItemRectMin(); var b = ImGui.GetItemRectMax();
                Stitch(ImGui.GetWindowDrawList(), new Vector2(a.X + 12 * S, b.Y + 3 * S), new Vector2(b.X - 12 * S, b.Y + 3 * S), U(Gold));
            }
        }
        ImGui.PopStyleVar(2);
        ImGui.Dummy(new Vector2(0, 4 * S));
        return changed;
    }

    /// <summary>0.2.5: two pills side by side at the right end of the current line (Simple / All options).
    /// Returns true when the other one was clicked; <paramref name="second"/> says which is on.</summary>
    public static bool PairSwitch(string id, string a, string b, ref bool second, string tipA = "", string tipB = "")
    {
        bool changed = false;
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 99f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(11, 4) * S);
        float wa = ButtonWidth(a, false), wb = ButtonWidth(b, false), gap = 4 * S;
        ImGui.SetCursorPosX(ImGui.GetWindowContentRegionMax().X - wa - wb - gap);
        for (int i = 0; i < 2; i++)
        {
            if (i == 1) ImGui.SameLine(0, gap);
            bool on = (i == 1) == second;
            ImGui.PushStyleColor(ImGuiCol.Button, on ? A(Accent, 0.95f) : A(NightFrame, 0.75f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, on ? Hover : FrameHover);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, on ? Pressed : FrameActive);
            if (StickerButton(null, (i == 0 ? a : b) + "##" + id + i, on ? Rgb(0xFFFFFF) : Muted) && !on) { second = i == 1; changed = true; }
            ImGui.PopStyleColor(3);
            string tip = i == 0 ? tipA : tipB;
            if (tip.Length > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        }
        ImGui.PopStyleVar(2);
        return changed;
    }

    /// <summary>The width <see cref="PairSwitch"/> takes, with a little room before it.</summary>
    public static float PairSwitchWidth(string a, string b)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(11, 4) * S);
        float w = ButtonWidth(a, false) + ButtonWidth(b, false) + 16 * S;
        ImGui.PopStyleVar();
        return w;
    }

    /// <summary>Puts the next thing (this wide) beside the last one if there's room, else on a new line.</summary>
    public static void Flow(float nextWidth, float gap = 8f)
    {
        if (ImGui.GetItemRectMax().X + gap * S + nextWidth <= ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X) ImGui.SameLine(0, gap * S);
    }

    /// <summary>A big friendly button in the main violet (Save), with a seam sewn round it.</summary>
    public static bool BigButton(Ico icon, string label, bool enabled = true)
    {
        if (!enabled) ImGui.BeginDisabled();
        ImGui.PushStyleColor(ImGuiCol.Button, Accent);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Hover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Pressed);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(16, 9) * S);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 14f * S);
        bool r = StickerButton(icon, label, Rgb(0xFFFFFF));
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(3);
        StitchBox(ImGui.GetWindowDrawList(), ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), ImGui.GetColorU32(A(Gold, 0.85f)), 3f, 9f);
        if (!enabled) ImGui.EndDisabled();
        return r && enabled;
    }

    /// <summary>A quiet button (frame-coloured) with a sticker.</summary>
    public static bool SoftButton(Ico icon, string label)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, NightFrame);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, FrameHover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, FrameActive);
        bool r = StickerButton(icon, label);
        ImGui.PopStyleColor(3);
        return r;
    }

    /// <summary>A quiet button that's just text (no sticker) - for rows of small choices.</summary>
    public static bool SoftText(string label)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, NightFrame);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, FrameHover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, FrameActive);
        bool r = ImGui.Button(label);
        ImGui.PopStyleColor(3);
        return r;
    }

    /// <summary>A small round button that is only a sticker.</summary>
    public static bool IconOnly(string id, Ico icon)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, A(NightFrame, 0.6f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, FrameHover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, FrameActive);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 99f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(ImGui.GetStyle().FramePadding.Y, ImGui.GetStyle().FramePadding.Y));
        bool r = StickerButton(icon, "##" + id);
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(3);
        return r;
    }

    /// <summary>A little gold star and a line of text after it - the "this is the one to try first" mark.</summary>
    public static void Starred(string text, Vector4? textColor = null) => IconText(Ico.Star, text, null, textColor ?? Gold);

    /// <summary>A tick box whose tick is a star.</summary>
    public static bool Check(string label, ref bool value)
    {
        ImGui.PushStyleColor(ImGuiCol.CheckMark, Vector4.Zero);
        bool r = ImGui.Checkbox(label, ref value);
        ImGui.PopStyleColor();
        if (value)
        {
            float sq = ImGui.GetFrameHeight();
            Art.DrawAt(ImGui.GetWindowDrawList(), Ico.Star, ImGui.GetItemRectMin() + new Vector2(sq / 2), MathF.Round(sq * 0.86f));
        }
        return r;
    }

    /// <summary>What a slider gets on top: the part up to its value filled in, and a sewing pin stuck in at the value.</summary>
    static void Pin(Vector2 min, float width, float t, float grab)
    {
        var io = ImGui.GetIO();
        if (ImGui.IsItemActive() && io.WantTextInput) return;          // a number is being typed in it
        float fh = ImGui.GetFrameHeight();
        const float pad = 2f;
        float cx = min.X + pad + grab / 2 + (width - pad * 2 - grab) * Math.Clamp(t, 0f, 1f);
        var dl = ImGui.GetWindowDrawList();
        float round = ImGui.GetStyle().FrameRounding;
        if (cx - min.X > 3 * S) dl.AddRectFilled(min + new Vector2(1, 1), new Vector2(cx, min.Y + fh - 1), ImGui.GetColorU32(A(Accent, 0.42f)), round, ImDrawFlags.RoundCornersLeft);
        uint gold = ImGui.GetColorU32(Gold);
        dl.AddLine(new Vector2(cx, min.Y + 2 * S), new Vector2(cx, min.Y + fh - 1), ImGui.GetColorU32(A(Cream, 0.9f)), 1.6f * S);
        dl.AddCircleFilled(new Vector2(cx, min.Y + 1.5f * S), 3.6f * S, gold);
        dl.AddCircleFilled(new Vector2(cx - 1.1f * S, min.Y + 0.6f * S), 1.1f * S, ImGui.GetColorU32(Rgb(0xFFF3D0)));
    }

    /// <summary>ImGui's slider, with the filled part and the pin. Same arguments.</summary>
    public static bool SliderFloat(string label, ref float v, float min, float max, string format = "%.3f")
    {
        float w = ImGui.CalcItemWidth();
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, Vector4.Zero);
        bool r = ImGui.SliderFloat(label, ref v, min, max, format);
        ImGui.PopStyleColor(2);
        Pin(ImGui.GetItemRectMin(), w, max > min ? (v - min) / (max - min) : 0f, ImGui.GetStyle().GrabMinSize);
        return r;
    }

    public static bool SliderInt(string label, ref int v, int min, int max, string format = "%d")
    {
        float w = ImGui.CalcItemWidth();
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, Vector4.Zero);
        bool r = ImGui.SliderInt(label, ref v, min, max, format);
        ImGui.PopStyleColor(2);
        float grab = MathF.Max(ImGui.GetStyle().GrabMinSize, (w - 4f) / (max - min + 1));
        Pin(ImGui.GetItemRectMin(), w, max > min ? (float)(v - min) / (max - min) : 0f, grab);
        return r;
    }

    /// <summary>Cuts text to fit a width, with "..." at the end.</summary>
    public static string Fit(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width) return text;
        const string dots = "...";
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (ImGui.CalcTextSize(text.Substring(0, mid) + dots).X <= width) lo = mid; else hi = mid - 1;
        }
        return text.Substring(0, Math.Max(0, lo)).TrimEnd() + dots;
    }

    /// <summary>A few stars that slowly twinkle, scattered over a box (the banner, the corners of a window). Fixed spots,
    /// worked out from seed, so they don't jump about.</summary>
    public static void Twinkles(ImDrawListPtr dl, Vector2 min, Vector2 max, int count, int seed, float size, float alpha, bool animate)
    {
        double t = ImGui.GetTime();
        uint h = (uint)seed * 2654435761u + 12345u;
        float Next() { h ^= h << 13; h ^= h >> 17; h ^= h << 5; return (h & 0xFFFFFF) / (float)0x1000000; }
        for (int i = 0; i < count; i++)
        {
            float x = Next(), y = Next(), sz = 0.55f + Next() * 0.9f, phase = Next() * 6.283f, speed = 0.5f + Next() * 1.1f;
            bool sparkle = Next() > 0.45f;
            float a = alpha * (animate ? 0.35f + 0.65f * (0.5f + 0.5f * MathF.Sin((float)t * speed + phase)) : 0.8f);
            Art.DrawAt(dl, sparkle ? Ico.Sparkle : Ico.Star, new Vector2(min.X + (max.X - min.X) * x, min.Y + (max.Y - min.Y) * y), MathF.Round(size * sz * S), a);
        }
    }
}
