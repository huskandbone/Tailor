<p align="center"><img src="images/icon.png" width="128" alt="Tailor"></p>

<h1 align="center">Tailor</h1>

<p align="center"><b>Change the gear you're wearing, live in game - and save it into the mod.</b><br>
A Dalamud plugin for FFXIV, by Husk & Bone.</p>

---

## What it does

Pick a piece you're wearing (from any Penumbra mod), change it, and see it change on your character a moment later. Nothing is written until you press **Save into mod**, and the old file is backed up first.

**Clothes**
- **Jiggle:** copies the YAS jiggle from your body onto a top, bottoms, gloves or shoes, with a slider per area (butt, chest, belly, thighs...) and per part (a belt at 0%, say).
- **Fit:** *As made*, *Tight* (leggings, bodysuits - the skin can't poke through) or *Soft* (skirts, dresses - they hang instead of hugging every curve).
- **Refit:** a top or bottoms made for one body shape, moved onto another (another size, or another body of the same family). Pick the body by name; another body is saved as a new mod.
- **Every size at once:** all the sizes in a mod refitted to one body in one go, saved as one new mod with the same options.
- **Brushes:** fix clipping (a spot or the whole piece), push cloth out or pull it in, smooth weights, soften a hard edge in the breasts' bounce. They work on your character in the game too.
- **Piercings:** with the Neolithe body installed, put its piercings on any women's top or legs, with one tick and one look for each place (collarbones top, hips, back...), in any look your Neolithe has.
- **Old piercings for new:** finds the older Neolithe piercings on your outfits and changes them for the ones your Neolithe has now, after showing you a list; one button puts them all back.
- **Your own piercings:** a belly ring, an earring or one piece of an outfit, out of any of your mods, set in the skin of any top or legs, and kept in a list for the next outfit.

**Any piece**
- **Move, turn, size, puff out** the whole piece or one part of it, or several together - with numbers, or by dragging it on your character, with undo and redo.
- **Pick pieces:** a buckle, a button or a strand inside a part, or several together, and move, turn or size just those - on both sides if there's a match.
- **What it moves with:** piercings and earrings that follow your lips, brows, nose or ears.
- **On/off switches:** give any part its own tick in Penumbra.

**Accessories**
- **Add pieces from another mod:** piercings or earrings from mods that can't be on at the same time, put into one piece, look and all.
- **Fix piercing toggles:** tick boxes from two mods that switch each other get names of their own.

**Hair**
- **Bones and physics** for hair that sits still like a helmet: put it on a game hairstyle's own skeleton (Tailor picks the best fit), or give it bones of its own.
- **Held:** long hair swings as one piece, front and back, and keeps off your body instead of sinking into it. On short hair (bobs, ear length) the top stays still and only the ends sway. Stiff bangs on long hair can sway too.
- **Movement:** bounce, swing, weight, wind - and keep it off your body (breasts, upper chest, upper back, butt).
- **Under hats:** pick which parts of the hair hide when you wear a hat.
- **Another race:** make a hairstyle for another race, fitted to its head.

**Hats**
- Move and size a hat, and flip the game's own hat switches (hide the top of the hair, show on Viera or Hrothgar, keep ears).
- Hair poking through? **Grow the hat to fit**, or **tuck your hair under it** (saved into the hair's mod as an option you can switch off).

**How heavy you are for other players**
- The **Size** tab lists every file your mods add to you, biggest first, mod by mod, with the reasons: what other players
  download and keep in their graphics memory when they see you.
- **Lighter textures:** suggested smaller sizes (face, eyes, hair, ears and hats keep every texture; dye maps are never
  touched), with a before and after picture first. Or turn a whole mod off. Every change is backed up and can be put back.

**Mashups**
- Leave out any section of a hair or a piece of clothing, or add sections from another mod (any slot), trimmed to fit.
- **Hair that fits together:** cover the holes left for ears, make added hair sway, match its shading and highlights, close the gap at the temple, and rest its layers on the hair instead of through it.
- **Fit onto:** socks over or into shoes, sleeves over gloves - they sit right and move with what's under them.
- Saved as a new mod, a new version each time: the mods you started from stay as they are.

**And**
- **Projects:** your work is kept as you go and can be opened again, with earlier copies to go back to.
- A **body view** that shows where a piece jiggles, problem spots, and hair bones.
- A **Physics** tab that shows what your physics mod does, and changes how much each area swings and bounces (saved as its own mod).
- **Backups** of every save and every texture change, in a folder you pick, one click to put them back.
- Open a piece from **any installed mod**, on or off, and export a mod as one **.pmp** file.

## Install

1. In game, open Dalamud's settings (`/xlsettings`) and go to **Experimental**.
2. Under **Custom Plugin Repositories**, paste this and click **+**, then **Save**:
   ```
   https://raw.githubusercontent.com/huskandbone/plugins/main/repo.json
   ```
   It's one link for every Husk & Bone plugin, so you'll see the others there too. Only want Tailor? Use its own link
   instead (add one or the other, not both):
   ```
   https://raw.githubusercontent.com/huskandbone/Tailor/main/repo.json
   ```
3. Open the plugin installer (`/xlplugins`), search for **Tailor**, and install it.

You'll also need [Penumbra](https://github.com/xivdev/Penumbra). For jiggle: a YAS body (for example the Neolithe YAS AIO) and the YAS skeleton. Hair and hats need nothing else.

## Your first edit

1. Wear the outfit (and, for jiggle, turn on your YAS body and the YAS skeleton in Penumbra).
2. `/tailor`. The line under the banner says which body the jiggle comes from - if it doesn't, click **Use the body I'm wearing**.
3. **Dress up** tab: click a piece on the left. It opens on the right, on its own tabs.
4. Change things. **Show original** flips back to compare.
5. Happy? **Save into mod**. Then the next piece.

Most things explain themselves when you hover over them.

## Where things are

| Tab | What it's for |
| --- | --- |
| **Dress up** | Your outfit on the left; the piece you open, on the right. |
| ↳ **Jiggle** | YAS jiggle, and how the cloth fits. |
| ↳ **Refit** | Move a top or bottoms onto another body shape, one size or every size in the mod. |
| ↳ **Edits** | Brushes (fix clipping and more); move, turn, size; what a part moves with; add pieces from another mod. |
| ↳ **Hair / Hats** | Hair: bones, movement, weights, parts, hats, races. Hats: fit, the hat's switches, your hair under it. |
| **My body** | The body the jiggle is copied from. |
| **Physics** | What your physics mod does, and its options. |
| **Size** | What makes you heavy for other players, and lighter textures. |
| **Backups** | Put back a file from before a save or a texture change. |

`/tailor view` opens the body view.

## Good to know

- Tailor never changes your body or physics files. How bouncy things are comes from your skeleton / physics mod; Tailor sets how much of it each piece follows.
- The live preview is a temporary Penumbra mod - nothing is written until you save. Closing a piece without saving throws the edits away.
- Backups live in Tailor's settings folder, under `Backups`, unless you pick a folder of your own on the **Backups** tab
  (a drive with room is best). The first backup of every file is always kept.
- Tailor takes over from [Yassify](https://github.com/huskandbone/Yassify): everything Yassify did (YAS jiggle and
  Neolithe refits) is in Tailor, and Yassify gets no more updates.

## What's new

What each version brought, the newest first, is in the [changelog](CHANGELOG.md).

Some of the earlier steps: **0.2.20** put the brushes, Fix clipping first, on the Edits tab, and the body view shows your piece as soon as you open it.

**0.2.19**: long hair that moves well and keeps off your body (Held), softer clipping brushes, and a fix for skin showing through some tops after adding YAS.

**0.2.12** is the first public release: the Size tab (what makes you heavy for other players, and lighter textures), backups in a folder you pick, a simpler view to start in (All options shows the rest), refits between men's bodies, tuck your hair under a hat, and add pieces from another mod.

## Something wrong?

[Open an issue](https://github.com/huskandbone/Tailor/issues/new/choose): the form asks for what helps (your version, the piece and its mod, the lines from `/xllog`). Please don't attach mod files you didn't make; just say which mod it is.

## Credits

Made by **Husk & Bone**. The fonts are Nunito and Fredoka, under the SIL Open Font License (see `Tailor/Assets`).

## Building

You need the .NET 10 SDK and Dalamud's dev files. On Windows with XIVLauncher installed, `dotnet build -c Release` in `Tailor/` just works. Anywhere else, unzip [Dalamud's latest.zip](https://goatcorp.github.io/dalamud-distrib/latest.zip) and point `DALAMUD_HOME` at it first. The package lands in `Tailor/bin/Release/Tailor/latest.zip`. `art/make_art.py` draws the icons, banner and mascot (it needs Pillow and rsvg-convert).

To release: raise `<Version>` in `Tailor/Tailor.csproj`, add a `## X.Y.Z` section to `CHANGELOG.md`, and push to `main` (or press **Run workflow** under Actions > Release). GitHub Actions builds it, makes a release with `latest.zip` and that section as its notes, and updates `repo.json` (the same notes show in Dalamud's installer) so everyone gets the update. A version that already has a release is skipped.
