## Unreleased

### Changes

- **Convert raw photos to a linear DNG.** The convert dialog offers "DNG linear" next to "DNG". It
  needs no extra program, and lens correction and denoising can be built into the file, for a whole
  selection at once. White balance, exposure and highlights stay adjustable, in FerrumPix and in other
  raw editors. FerrumPix remembers what is built in, so nothing is applied twice, and the photo opens
  as bright as the original raw file. The files are compressed without loss and take about 60 to
  190 MB each.

- **Merge to HDR.** Select an exposure bracket, from a tripod or handheld, and choose "Merge to HDR" in
  the gallery. FerrumPix lines the shots up and merges raw files into a linear DNG that you develop
  like any other raw. People or branches that moved are taken from a single shot. JPEG, TIFF and PNG
  brackets work too and become a 16-bit TIFF.

- **Merge to focus stack.** A series in which the focus moves through the subject, such as a macro
  series, becomes one picture that is sharp throughout. Slight changes in framing between the shots
  are evened out, and long series of 30 to 50 shots work as well.

- **A workspace for merging.** Both open in their own view with a toolbar like the editor. Compare each
  shot with the result, see which shot each spot comes from, leave shots out, and paint masks to
  decide where a shot is used. Nothing is written until you save.

- **Continue a merge later.** A saved result remembers its shots, masks and settings. Right-click it in
  the gallery and choose "Open in Merge".

- **Several series in one go.** "Merge several series" splits a whole selection into its brackets or
  focus series and merges them one after the other.

- **Aligned shots as layers.** The workspace can save the lined up shots as a PSD or TIFF with one layer
  per shot, for retouching in another image editor.

- **Similar pictures in the gallery footer.** A button at the bottom shows the similar pictures of a
  folder without opening the filter menu.

- **More room in the gallery footer.** The folder name on the right and the note that nothing is selected
  are gone, so the size slider has its place.

- **The path in the title bar.** The gallery shows the parent folder and the current folder in the middle
  of the title bar, also in narrow windows. A click on the parent folder goes up one level.

### Fixes

- **File names with a dot.** "Save as" suggested a shortened name when the file name itself contained a
  dot, for example "photo.linear_v2.jpg". The full name is kept.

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
