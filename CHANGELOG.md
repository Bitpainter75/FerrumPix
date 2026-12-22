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
