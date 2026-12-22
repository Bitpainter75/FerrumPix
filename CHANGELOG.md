## Unreleased

### Changes

- **Convert raw photos to a linear DNG.** The convert dialog offers "DNG linear" next to "DNG". It
  needs no extra program, and lens correction and denoising can be built into the file, for a whole
  selection at once. White balance, exposure and highlights stay adjustable, in FerrumPix and in other
  raw editors. FerrumPix remembers what is built in, so nothing is applied twice, and the photo opens
  as bright as the original raw file. The files are compressed without loss and take about 60 to
  190 MB each.

### Fixes

- **File names with a dot.** "Save as" suggested a shortened name when the file name itself contained a
  dot, for example "photo.linear_v2.jpg". The full name is kept.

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
  while the others turn pale. The list of shots always stays in view, with tabs for
  settings, mask and intermediate states below it, and the workspace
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

## 1.0.3

### Changes

- **Settings sorted into categories.** The list on the left now shows eleven categories instead of one
  long page, and the right side shows only the chosen one. Its sections appear at the top as links,
  so you can jump straight to them. Every setting has one fixed place; the search still looks through
  all categories at once and shows each hit under its category.

- **Changed settings at a glance.** A new view lists every setting that differs from its default.
  A click takes you to the setting and briefly highlights it.

- **Settings by task.** A second view collects the settings for common tasks, such as fast culling,
  RAW starting points or a self-hosted photo server, as links to where each setting lives.

### Fixes

- **Opening the editor for the first time.** After an update, the first photo you opened in the
  editor could take several seconds to appear. The editor now opens right away, and the graphics
  card is set up quietly in the background shortly after FerrumPix starts.

- **Changing only upper and lower case in a name.** On network shares, USB drives, Windows and macOS,
  renaming "band.jpg" to "Band.jpg" was refused because the name supposedly existed already, and
  batch rename added "_1". Photos, Live Photos, folders and their edits now simply take the new
  spelling. A different file that already has the name is still never touched.

- **Thumbnails after renaming.** Renaming or moving a single photo no longer discards the stored
  thumbnails of the other photos in its folder.

- **Renaming Live Photos on the phone page.** Photo and video now get the new name together, so they
  stay a Live Photo. If the name is already taken for one of them, nothing is renamed, and the page
  tells you if a file could not be renamed along with the photo.

- **Saved searches survive an unreadable file.** If the file with your saved searches could not be
  read at startup, the next saved search replaced all the others. They are now kept.

- **Places you set yourself stay.** Some cameras store an empty position when they have no GPS
  signal. FerrumPix took it for a real place, which could hide the one you had set by hand.

- **Time zone kept when exporting.** Photos saved from RAW, HEIC, TIFF and PSD files now keep the time
  zone and fractions of a second of the capture time, so the original and the export show the same time.

- **Duplicating several layers.** The copies now sit directly above their originals, in the same order,
  and groups stay together. Before, they all ended up on top, sometimes in the wrong order.

- **Panning with SPACE in the editor.** Holding SPACE now also pans right after you clicked a button.
  Before, it pressed that button again.

- **Rotating and batch changes keep the original safe.** When a changed photo replaces its original,
  the file is now swapped in one step. If that fails, for example because the drive is full, the
  original stays exactly as it was.

- **Browsing photos on Nextcloud or Immich.** Editing, deleting and rotating now wait until the photo
  you moved to has loaded. Before, a quick key press could open the previous photo and save it over
  the new one, or delete a photo that was not yet on screen.

- **Hidden photos are no longer part of the selection.** Photos that a filter hides are deselected, so
  deleting or moving only affects what you can see. If a mark hides the photo you are working on, the
  next one is selected.

- **Folder access in the browser follows a rename.** Renaming or moving a folder in FerrumPix now takes
  its access rules along. Before, a folder set to "No access" could become visible under its new name.

- **Moving the content of a selection and saving right away.** Saving now waits until the moved part is
  in place. Before, the photo could be saved with only the hole. Brush strokes on a layer that are
  still being processed are saved as well.

- **Unapplied warps stay with their photo.** Liquify, grid, lines and shape changes that were not
  applied no longer carry over to the next photo.

- **Large uploads to Immich.** Uploads no longer stop after 30 seconds; they run as long as data is
  flowing.

- **Two FerrumPix windows at once.** Settings and saved searches changed in one window are no longer
  overwritten by the other. The other window shows them after its next start.

- **WebP and JPEG XL photos taken in portrait.** Exported as JPEG or PNG, they no longer appear rotated
  twice.

- **Filter and LUT strength 0.** The value stays at 0 after undoing or reopening instead of jumping
  to 100.

- **Keywords and ratings written into photos.** Changes made just before closing FerrumPix now still
  reach the files.

- **PDF export.** If a PDF cannot be written, FerrumPix says so and keeps the existing file.

- **Slideshow with videos.** The slideshow moves on when a video cannot be played or has already ended.

- **Texts with a font that is not installed.** The text keeps its font name instead of being switched to
  Arial as soon as you select it.

- **Undo while a brush stroke is still being processed on a layer.** Undo now waits for the stroke.
  Before, it took back the step before it and the stroke was lost.

- **Leaving a photo with an unapplied warp.** FerrumPix now asks whether to apply or discard it.

- **TIFF, AVIF and JPEG 2000 as a layer.** They are now inserted at their real size.

- **Photos as a layer.** Photos taken in portrait are now inserted upright, and photos with a color profile
  such as Adobe RGB or Display P3 keep their colors. Layers in existing projects stay as they are.

- **TIFF files with transparency or taken in portrait.** Soft edges no longer look too dark, and portrait
  photos that carry only an orientation tag are shown upright.

- **PNG files with an orientation tag.** Exported as WebP or JPEG XL, they keep their orientation.

- **Deleting on Windows.** If a file does not fit into the recycle bin or the drive has none, Windows now
  asks before deleting it for good.

- **Moving to another drive.** The original is only removed once the copy is completely written to the
  target drive.

- **Renaming right after adding keywords or ratings.** They now reach the file under its new name.

- **Transfers that stall.** Downloads and uploads for Immich, Nextcloud, AI models, extensions and updates
  now stop with a message when no more data arrives, instead of waiting forever. Large files are no
  longer cut off after half an hour.

- **Uploading from the phone.** A long upload no longer ends because the session expires, and failed
  uploads are shown even if you closed the panel in the meantime.

- **Shared links.** If revoking a link or pausing all links cannot be saved, FerrumPix now says so.

- **Deleting on the phone page.** The page tells you when files belonging to the photo were left behind.

- **Folder tree on slow drives.** Opening a folder in the tree no longer freezes the window, and copying,
  renaming or deleting photos no longer rereads the whole tree. Open branches stay open.

- **Photos added while a folder is loading.** They now show up without a refresh.

- **Saved searches on a disconnected drive.** They now search the catalog instead of stopping with "Start
  folder not found".

- **Removing a saved search that is still running.** The view now stays empty.

- **Moving or pasting that stops halfway.** Photos already moved disappear from search results, and the rest
  stay selected so you can try again.

- **Batch rename.** Conflicts with existing edit files are now reported before anything is renamed.

- **Fullscreen and compare with server photos.** F11 opens a selected server photo in fullscreen, and
  opening one ends a running comparison.

- **Searching large server libraries.** The window stays responsive while results are filtered.
