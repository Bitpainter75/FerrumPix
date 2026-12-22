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
