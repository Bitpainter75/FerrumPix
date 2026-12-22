## Unreleased

### Changes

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
  you press Save, which puts the linear DNG next to the first shot. While it works, each shot appears in the result field as soon as it is lined up, and the result
  shows there as it builds up, shot by shot. Maps over the result show which
  shot each spot comes from, where the stack is sharp and where movement was taken from the
  reference shot; an eyedropper picks the shot behind a spot. Zoom and pan keep the shot and the
  result on the same spot, and after merging the shot sits exactly as it was lined up. A quick
  preview at a small size shows the result in moments, and single shots can be left out without
  lining up the others again. The list of shots can switch to large previews, which makes a shaken
  or badly exposed shot easy to spot. Masks painted per shot decide where a shot is preferred, avoided or
  only gives its fine detail, made with the editor's mask tools: brush, gradients, rectangle, lasso,
  color, subject, background, brightness and depth, and a mask can also lighten or darken only. As in
  the editor, the parts of a mask are listed, gradients keep their handles and sliders, the edge can
  be refined and an object can be picked with a click. A
  focus stack can also take exactly one shot per area. Every result stays in a list of intermediate
  states for the session, and one click brings it back with the masks and settings it was made with.
  An earlier result can also serve as a brush source, so a mask paints it into the next one, for
  example soft transitions at one edge and the sharp blend everywhere else; with the brush preview
  (P) the source shows inside the brush circle before you paint, and a letter next to the brush
  circle tells which effect it paints with. The name of the shot under the
  pointer shows above the stage, and the brush can stop at edges like in the editor, comparing
  colors in the shot the mask belongs to. After merging, each shot in the list shows its share of
  the result; in a focus stack the list also points out gaps in sharpness between neighbouring shots
  and shots at the start or end that are nowhere sharp, which one click leaves out. Each shot also
  shows its scale and how far its centre moved, and a shot whose position jumps against the
  previous one, for example after a knock against the tripod, is marked. Holding X shows the chosen
  shot on its own instead of the result, and on the origin map the chosen shot keeps its color
  while the others turn pale. The options are grouped in the order of the run, and the workspace
  asks before mask edits that are not in any result get lost.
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
  subject, such as a macro series, and choose "Merge to focus stack". If a Canon, OM System, Olympus
  or Panasonic camera shot the series with its focus or exposure bracketing, a right-click on the
  series tile is enough to merge it. FerrumPix lines the shots up,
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

## 1.0.2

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

- **Colour strength shown as colour samples.** In the setup assistant and in the settings, each
  strength from 100 % to 0 % shows a bar in your accent color as it will look, so you can pick by eye.

- **Switching the design reacts right away.** Choosing a design in the setup assistant or in the
  settings no longer makes FerrumPix stall for a moment.

- **A notice when settings could not be read.** If the settings, favorites, search lists or shares
  were damaged and had to be set aside, FerrumPix now says so once at the top of the window, with
  the path of the old file to copy. The old file stays as it was; the defaults apply instead.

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

- **Exposure on JPEG and other finished pictures.** Raising the exposure now brightens the mid tones
  more naturally, keeps white white and never makes bright areas darker; lowering it keeps the
  highlights bright instead of turning them grey. Colors keep their hue, and auto enhance now sets the
  exposure to match. New edits get this; pictures you already edited look as before.

- **More compact color mixer.** In the draw and object tools the hex value and the R, G, B and A
  fields now stand in a column beside the color wheel, so the mixer takes less height. All fields
  have the same size and show their numbers right-aligned, also in the color pop-up.

- **Move the content of a selection.** In the Move mode of the selection tool, dragging inside a
  selection lifts its content onto a layer of its own and moves it, the selection travels along.
  The old place becomes transparent, just as when cutting. With ALT a copy moves and the original
  stays, SHIFT keeps the drag straight or at 45 degrees, and the arrow keys nudge by one pixel,
  with SHIFT by ten. One undo puts everything back. A mask still moves itself.

- **Slimmer, uniform toolbars and footers.** The button bars at the top and the footers of the
  gallery, viewer and editor now have one height each. The buttons inside are a little smaller and
  sit centered with the same room above and below, up to the separator line, so the photo gets
  more space.

- **A tidier gallery sidebar.** Tabs, searches, the folder tree, the buttons at the bottom and the
  free space bar now line up along the same edges, with less empty room at the sides. The tabs are
  now buttons with icons across the full width, level with the buttons of the top bar; when the
  sidebar is too narrow for their names, they show only their icons.

- **Settings and Manage people have a button bar at the top.** Like the other views, both now start
  with a bar and no longer have a footer. In the settings it holds a home button, the search field
  across the free space, and Reset to defaults, Cancel and Save, with Save on the right; the home
  button leaves like Cancel or ESC, so only Save keeps your changes. In Manage people it holds a
  home button, the page buttons, Refresh, Settings and Done on the right, which is much easier to
  find. In a narrow
  window the buttons show only their icons. The section list in the settings has the same even
  margins as the gallery sidebar, with its title level with the bar.

### Fixes

- **Keyword, person and place filters in Favorites.** A folder or saved search opened from the
  Favorites tab now shows only the matching photos when you pick a keyword, person or place, just
  like in the Folders tab.

- **Gallery toolbar in a narrow window.** In a narrow window the sort button now hides its name
  together with the filter buttons and keeps only its direction arrow, and the view buttons, Info,
  Settings, Fullscreen and the home button move into a More menu, so the search
  field keeps its room and no button runs out of the bar, down to the smallest window size.

- **Footer buttons sit centered.** Stars, icons, texts and the zoom group in the footers of the
  gallery, viewer and editor now share the same vertical middle, and so does the text in the
  gallery search field. The minus and plus buttons next to the size slider in the gallery now look
  the same as those next to the zoom slider in the viewer and editor.

- **History names in your language.** The history panel names clone stamp, repair brush, smudge and
  gradient mask steps in the chosen language instead of in German.

- **No horizontal scroll bar in short lists.** The format list in the convert and Save As dialogs
  and the rating list in the search no longer show a horizontal scroll bar, and the opacity label of
  the color picker is no longer cut off in Russian.

- **Cancel after Restore defaults.** Cancel in the settings after Restore defaults now also brings
  back your choice for colors matched to the camera model.

- **darktable duplicates stay with their photo.** Moving, copying, renaming or deleting a raw file
  in FerrumPix takes the sidecar files of duplicates you made in darktable along, and an existing
  file at the target is never overwritten.

- **A photo copied into its own folder keeps its edits.** Copying or moving a photo into its own
  folder through a link or another spelling of the path no longer offers to overwrite it, which could
  delete its edits and XMP: copying makes a copy with a new name, moving leaves it where it is.

- **Safer import backup.** The import no longer accepts a backup folder that is the destination
  itself, lies inside it or contains it, or lies in a watched catalog folder; the dialog says why.

- **Selections and crops down to a single pixel.** Rectangle and ellipse selections and the crop
  frame in the editor can now be as small as one pixel; before, depending on the zoom, they stopped
  at a dozen pixels or more. On a very small crop frame the handles move outward so each one can
  still be grabbed, and the frame itself can still be moved; a click without dragging still changes
  nothing.

- **Layers down to a single pixel.** Shapes, pictures and moved selection content can now be made as
  narrow or as low as one pixel with the handles of their frame; before, they stopped at about one
  percent of the picture. On a very small frame the handles move outward so each one can still be
  grabbed, and the handles of a layer win over a selection lying underneath.

- **The selection follows moved content.** When you move, resize, rotate or flip content you moved
  out of a selection, at its frame or with the number fields, the selection now transforms with it
  instead of staying behind in its old size. The next drag inside it still moves the same content,
  and undo brings layer and selection back together.

- **Moved content stays sharp at any size.** Moving content out of a picture layer that you made
  smaller or turned now keeps all of the layer's pixels. Before, the new layer only kept what the
  smaller layer showed and turned blurry when you made it larger again.

- **Undo right after cutting from a layer.** Undo and redo now wait the moment it takes to cut a hole
  into a picture layer, when moving selection content out of it or cutting it out. Before, an undo
  in that moment could lose the hole, and redo brought the content back with the original still
  whole underneath.

- **Faster batch moves in big folders.** Moving, copying or deleting many photos in a folder with
  thousands of files no longer takes up to a minute while FerrumPix looks for their sidecar files.

- **Import dialog stays responsive with an unreachable backup folder.** The import dialog now checks
  the backup folder in the background, so a network folder that does not answer no longer freezes
  it. Until the check is done, the dialog says so and the import cannot be started yet.

- **A notice when moving onto a hard link.** Moving a photo into a folder where the very same file
  already lies as a hard link now says so at the top of the window instead of silently doing nothing.

- **Small liquify brushes work everywhere.** On large photos a liquify brush of a few dozen pixels
  could do nothing at all or only work in some places. Small brushes now push, twirl and bloat the
  same wherever you paint, in the preview and in the saved picture. Edits you already made look as
  before.
