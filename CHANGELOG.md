## Unreleased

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
