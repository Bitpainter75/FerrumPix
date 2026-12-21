## Unreleased

### Changes

- **The setup assistant has a page for the editor.** There you choose how the toolbar is shown, the
  side of the toolbar and of the adjustments panel, colored sliders, the tool switcher and the compact
  adjustments mode, while a small sketch of the editor shows the result. The page with
  additional features shows all of them again instead of running into the buttons at the bottom.

- **New defaults.** The toolbar sits next to the adjustments panel on the right and shows icons only,
  colored sliders and the tool switcher are on, the accent color is a little calmer at 75 %, the
  favorite and metadata marks on gallery tiles appear when you point at them, and unedited raw photos
  start with the colors matched to their camera model. After this update these defaults are set once
  and the setup assistant appears again, so you can change them right away; whatever you choose
  afterwards stays.

- **Denoising is one choice again.** In the model settings and in the setup assistant there is a
  single entry for denoising that brings all its models along. When you denoise, FerrumPix still only
  fetches the model the picture needs. In the convert dialog the denoising option now sits at the top,
  as it does in Export To.

- **Switching the design reacts right away.** Choosing a design in the setup assistant or in the
  settings no longer makes FerrumPix stall for a moment.

- **A notice when settings could not be read.** If the settings, favorites, search lists or shares
  were damaged and had to be set aside, FerrumPix now says so once at the top of the window, with
  the path of the old file to copy. The old file stays as it was; the defaults apply instead.

- **Convert raw photos to a linear DNG.** The convert dialog offers "DNG linear" next to "DNG". It
  needs no extra program, and lens correction and denoising can be built into the file. FerrumPix
  remembers that when it opens the DNG, so nothing is applied twice, and the photo opens as bright as
  the original raw file.

- **A workspace for merging.** "Merge to HDR" and "Merge to focus stack" open their own view with a
  toolbar like the editor: the shots are listed on the right, and one stage shows the result with the
  editor's before/after divider against the chosen shot, zoomed with the editor's zoom controls,
  with progress right there and a cancel button. Raw shots are denoised with the model while
  merging, automatically and with one strength for the whole series; the quick preview stays
  without the model. Nothing is written until
  you press Save, which puts the linear DNG next to the first shot. While it works, each shot appears in the result field as soon as it is lined up. Maps over the result show which
  shot each spot comes from, where the stack is sharp and where movement was taken from the
  reference shot; an eyedropper picks the shot behind a spot. Zoom and pan keep the shot and the
  result on the same spot, and after merging the shot sits exactly as it was lined up. A quick
  preview at a small size shows the result in moments, and single shots can be left out without
  lining up the others again. Masks painted per shot decide where a shot is preferred, avoided or
  only gives its fine detail, made with the editor's mask tools: brush, gradients, rectangle, lasso,
  color, subject, background, brightness and depth, and a mask can also lighten or darken only. As in
  the editor, the parts of a mask are listed, gradients keep their handles and sliders, the edge can
  be refined and an object can be picked with a click. A
  focus stack can also take exactly one shot per area. Every result stays in a list of intermediate
  states for the session, and one click brings it back with the masks and settings it was made with.
  An earlier result can also serve as a brush source, so a mask paints it into the next one, for
  example soft transitions at one edge and the sharp blend everywhere else; with the brush preview
  (P) the source shows inside the brush circle before you paint. The name of the shot under the
  pointer shows above the stage, and the brush can stop at edges like in the editor, comparing
  colors in the shot the mask belongs to. After merging, each shot in the list shows its share of
  the result; in a focus stack the list also points out gaps in sharpness between neighbouring shots
  and shots at the start or end that are nowhere sharp, which one click leaves out. Each shot also
  shows its scale and how far its centre moved, and a shot whose position jumps against the
  previous one, for example after a knock against the tripod, is marked. Holding X shows the chosen
  shot on its own instead of the result.
  A difference view (D) shows how the chosen shot differs from the reference shot, so a shot that
  is not lined up well stands out with bright double edges; it can then be moved by hand in whole
  or tenths of a pixel, with the arrow keys or two sliders. The correction stays with the shot for
  every further run, the quick preview and the intermediate states, and can be reset per shot.
  An optional alignment area (A) limits the alignment to one part of the picture, for example to
  leave out a moving subject so that the still background decides how the shots line up.
  The result opens cropped to the area all shots cover, shown as a frame you can adjust; the crop is
  only part of the edits, so the file keeps its full area and the crop can be widened in the editor.
- **Reopen a merge.** A saved merge result keeps its work state: the shots, the reference shot, the
  shots left out, the masks, the manual corrections and the settings. Right-click the result in the
  gallery and choose "Open in Merge" to continue where you left off. Shots that were moved next to
  the result are found again; shots that are missing or have changed since are named, and their
  masks stay in the file. Saving after a new run always creates a new file next to the old one.

- **Reopened merges keep their alignment and origin map.** When the shots are unchanged, the quick
  preview, leaving shots out, exporting layers and the difference view work right away without a new
  run, and a focus stack shows each shot's share again together with gaps in sharpness and shots
  that are nowhere sharp. If shots have changed, the workspace says that a new run is needed first.

- **Painted areas on the origin map.** Areas painted in from an earlier result show in their own
  color on the origin map, with an entry beneath it that explains the color.

- **Merge to HDR.** Select an exposure bracket, from a tripod or handheld, or right-click a series
  the gallery recognised as a bracket, and choose "Merge to HDR". FerrumPix lines the shots up, even
  when they are shifted far apart, turned or tilted, and merges them into a linear DNG, which keeps the
  shadows of the brightest and the highlights of the darkest shot and opens with the edits of the
  chosen reference shot, apart from exposure and model denoising, or with automatic settings
  measured on the result, which the merge workspace picks by default. These pull the highlights down
  until the detail the merge recovered in the bright parts is visible, while the mid tones stay close
  to where the usual automatic would put them. Moving people or branches can be
  taken from a single shot only, the reference shot or another one you pick, with four levels from off
  to high depending on how slight a movement should still count, and keywords and people of all shots come along.
  Brackets of finished pictures, such as JPEG, TIFF or PNG from a phone or camera, merge as well: each
  picture contributes where it is well exposed, and the result is a 16-bit TIFF in the color space of
  the pictures, with the same alignment and removal of moving parts.

- **Merge to focus stack.** Select a series of raw shots in which the focus moves through the
  subject, such as a macro series, and choose "Merge to focus stack". FerrumPix lines the shots up,
  including the slight change in framing many lenses show while focusing, and blends them into a
  linear DNG that is sharp throughout. Long series of 30 to 50 shots work as well. With "Remove
  ghosts", leaves moving in the wind or other things that moved between the shots appear once, as in
  the reference shot, instead of twice; for HDR it is on by default. Finished pictures can
  be stacked too: TIFF, JPEG and PNG become a 16-bit TIFF in their own color space. Featureless areas
  such as sky or a blurred background are averaged across the shots, so they show less noise, and
  dark rings and bright fringes at hard edges are kept within the brightness the shots have there; this
  is on by default and can be switched off.
  A shot knocked out of place, for example by a bump against the tripod, is still found, even when it
  moved by up to almost a third of the picture. If a shot cannot be lined up at all, FerrumPix names
  it and lines up the next shot against the last good one, so the rest of the series stays in place.

- **Several series in one go.** Select a whole outing of exposure brackets or focus series and choose
  "Merge several series". FerrumPix splits the selection by the pause between shots or by a fixed
  count and shows the series it found, which you can split or join shot by shot before starting. Each series is merged with the settings of the workspace and its
  result lands next to its shots. A series that does not fit is reported and the next one starts;
  cancelling stops the current series without leaving anything behind and keeps the finished results.

- **Aligned shots as layers.** After merging, "Layers" saves the lined up shots as a 16-bit PSD or
  TIFF with one layer per shot, named after its file, optionally with the result on top, the shot
  masks as layer masks and the crop applied, ready for retouching in another image editor.

- **Sturdier raw decoding.** Damaged raw files are turned away more reliably, and the quick preview
  of Fujifilm X-Trans photos now comes out the same every time.

- **Index the catalog regularly.** In Settings, Catalog, the watched folders can be read again every
  15 minutes, every hour, every 6 hours or daily, so photos that other computers put on a network
  share show up in search without pressing a button. Only new and changed files are read; it is off
  by default.

- **The gallery timeline works with every sort order.** Sorted by rating it shows the stars, by
  camera, type or favorite one mark per value, and ISO, aperture, width, height and size in ranges.
  In camera folders, sorting by name shows number blocks like IMG_1000-1999 instead of one letter.

- **Calmer deep blues with color noise reduction.** In strongly saturated blue areas such as a
  night sky, color noise reduction no longer makes the blue grainier than in the original photo,
  while the brightness stays the same. Raw photos you have not edited yet and new edits get this;
  photos you already edited look as before.

- **Newest step on top in the history.** The history panel now lists the latest step first and the
  original at the bottom, so the step you just made is always in view.

### Fixes

- **History names in your language.** The history panel names clone stamp, repair brush, smudge and
  gradient mask steps in the chosen language instead of in German.

- **No horizontal scroll bar in short lists.** The format list in the convert and Save As dialogs
  and the rating list in the search no longer show a horizontal scroll bar, and the opacity label of
  the color picker is no longer cut off in Russian.

- **Cancel after Restore defaults.** Cancel in the settings after Restore defaults now also brings
  back your choice for colors matched to the camera model.
