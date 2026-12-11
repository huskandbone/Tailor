// Tailor - its own art: the sticker icons, the banner and the little star tailor (drawn in art/, stored inside the
// DLL), and the two rounded fonts. Everything here has a plain stand-in, so the windows still work if a picture or a
// font can't be loaded.
using System;
using System.IO;
using System.Numerics;
using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;

namespace Tailor;

public static class Art
{
    static readonly Assembly Asm = typeof(Art).Assembly;
    /// <summary>Where the banner's plain sky ends and its picture starts (share of its width).</summary>
    public const float BannerSplit = 760f / 1440f;
    public const float BannerAspect = 1440f / 160f;

    /// <summary>A picture from the DLL: the texture once it's loaded; failed = it can't be (then the stand-ins are used).</summary>
    static IDalamudTextureWrap? Tex(string name, out bool failed)
    {
        failed = false;
        try
        {
            var shared = Plugin.Textures.GetFromManifestResource(Asm, name);
            if (shared.TryGetWrap(out var wrap, out var error)) return wrap;
            failed = error != null;
        }
        catch { failed = true; }
        return null;
    }

    public static IDalamudTextureWrap? Banner => Tex("Tailor.banner.png", out _);
    public static IDalamudTextureWrap? Mascot => Tex("Tailor.mascot.png", out _);

    /// <summary>Draws a sticker icon with its top-left corner at pos, size pixels square. alpha fades it (the window's own
    /// fade, e.g. a disabled button's, is added). When the sheet can't be loaded: the FontAwesome icon that stands for it.</summary>
    public static void Draw(ImDrawListPtr dl, Ico icon, Vector2 pos, float size, float alpha = 1f)
    {
        uint col = ImGui.GetColorU32(new Vector4(1, 1, 1, alpha));
        // two sheets: one drawn small for icons at text size, one big for the rest
        var sheet = Tex(size <= ArtIcons.SmallCell * 0.9f ? "Tailor.icons_s.png" : "Tailor.icons.png", out bool failed);
        if (sheet != null)
        {
            int i = (int)icon;
            float cw = 1f / ArtIcons.Columns, ch = 1f / ArtIcons.Rows;
            var uv0 = new Vector2(i % ArtIcons.Columns * cw, i / ArtIcons.Columns * ch);
            // whole pixels: a sticker drawn between pixels goes soft
            pos = new Vector2(MathF.Round(pos.X), MathF.Round(pos.Y));
            dl.AddImage(sheet.Handle, pos, pos + new Vector2(size), uv0, uv0 + new Vector2(cw, ch), col);
            return;
        }
        if (!failed) return;                 // still loading: leave the space
        float fs = size * 0.8f;
        dl.AddText(UiBuilder.IconFont, fs, pos + new Vector2((size - fs) / 2), ImGui.GetColorU32(new Vector4(1f, 0.85f, 0.56f, alpha)),
                   ArtIcons.Fallback[(int)icon].ToIconString());
    }

    /// <summary>The same, centred on a point.</summary>
    public static void DrawAt(ImDrawListPtr dl, Ico icon, Vector2 centre, float size, float alpha = 1f) => Draw(dl, icon, centre - new Vector2(size / 2), size, alpha);

    /// <summary>A sticker icon as part of a line of text: it sits on the line the way the text after it does (so it works
    /// on rows lined up with buttons and sliders too). scale: its size against the text's height.</summary>
    public static void Icon(Ico icon, float scale = 1.2f, float alpha = 1f)
    {
        float size = MathF.Round(ImGui.GetTextLineHeight() * scale);
        // a run of spaces holds its place, at the text's own height on the line
        float sp = MathF.Max(1f, ImGui.CalcTextSize(" ").X);
        ImGui.TextUnformatted(new string(' ', Math.Max(1, (int)MathF.Ceiling(size / sp))));
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        Draw(ImGui.GetWindowDrawList(), icon, new Vector2(min.X, (min.Y + max.Y - size) / 2), size, alpha);
    }

    // ------------------------------------------------------------------ fonts
    /// <summary>The rounded text font (Nunito) at the size Dalamud's own font has, with the game's symbols and the glyphs of
    /// the language Dalamud is set to behind it. Nothing here throws: a font that can't be built just isn't used.</summary>
    public static IFontHandle TextFont(IFontAtlas atlas) => atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
    {
        var config = new SafeFontConfig { SizePx = MathF.Round(UiBuilder.DefaultFontSizePx * 1.06f) };   // Nunito runs a little small
        var stream = Asm.GetManifestResourceStream("Tailor.Nunito.ttf") ?? throw new FileNotFoundException("the text font isn't in the DLL");
        config.MergeFont = tk.AddFontFromStream(stream, config, false, "Tailor text");
        tk.AddGameSymbol(config);
        tk.AttachExtraGlyphsForDalamudLanguage(config);
        // everything else (Japanese, symbols in mod names) from Dalamud's own font
        tk.AddDalamudAssetFont(Dalamud.DalamudAsset.NotoSansCjkMedium, config with { GlyphRanges = GlyphRangesJapanese.GlyphRanges });
        tk.Font = config.MergeFont;
    }));

    /// <summary>The banner's font (Fredoka), big.</summary>
    public static IFontHandle TitleFont(IFontAtlas atlas) => atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
    {
        var config = new SafeFontConfig { SizePx = 34f };
        var stream = Asm.GetManifestResourceStream("Tailor.Fredoka.ttf") ?? throw new FileNotFoundException("the title font isn't in the DLL");
        tk.Font = tk.AddFontFromStream(stream, config, false, "Tailor title");
    }));
}
