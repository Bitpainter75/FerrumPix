## Unreleased

### Changes

- **Several keywords at once.** Type "holiday, beach, sun" into the keyword field and all three are
  added, with suggestions for each word after a comma. Until now this became one keyword at first
  and turned into several later, and on Immich and Nextcloud it stayed a single one with commas.

- **ALT shows where a slider works.** Hold ALT over Exposure, Highlights, Shadows, Whites or Blacks
  and the picture shows only what is clipped, channel by channel. Over the colour mixer and colour
  grading, ALT shows where in the photo the control takes effect. A short tap keeps the view until
  you tap again or leave the slider.

- **Focus peaking looks at crispness, not contrast.** Photos with little contrast now show where
  they are in focus, and blurred edges with a lot of contrast are no longer marked. Fine detail that
  is sharp throughout, such as leaves or water, gets marked more densely than before.

- **Remove single AI keywords.** Each AI keyword in the info panel now has an x, so a wrong one can
  go while the good ones stay. It only comes back if you have the picture analysed again.

- **Colour labels from older sidecar files are read as labels.** With reading data from other
  programs switched on, some of these files brought in a keyword such as "color:red" instead of
  the label.

- **Masks from Lightroom arrive with the photo.** Linear and radial gradients, brush strokes and masks
  combined from several parts are now taken over from the XMP file and the Lightroom catalogue, and
  brush strokes and combined masks from presets too. AI masks cannot be read yet. When a mask could
  not be taken over, the status line of the editor says so. Photos that FerrumPix already took over
  keep their edit as it is.

- **Lightroom's mask files stay with the photo.** Lightroom stores AI masks and brushes in an .acr
  file next to the photo. Renaming, moving, copying and deleting in FerrumPix now takes that file
  along instead of leaving it behind.

- **The Windows installer speaks your language.** It now comes in the same languages as FerrumPix
  and falls back to English. Until now it was German on every system that was not set to English.

## 0.9.99

### Changes

- **FerrumPix starts again after choosing a data folder on another drive.** When moving the data
  took longer than a moment, the window showing the progress could not open and FerrumPix closed
  without a word, at every start and even after reinstalling. The window opens now, the move
  carries on where it stopped, and nothing has to be set up again.

- **Nextcloud photos keep their capture date.** Photos taken before 1970, such as dated scans,
  were shown without a date, search results never got theirs, and without the Memories app search
  conditions on the capture date found nothing.

- **Gradient masks in XMP presets come through at their real strength.** Exposure in a mask arrived
  four times too weak and colour toning hardly at all; texture was missing. Inverted masks worked on
  the wrong side, and a mask that was switched off still had an effect. Tilted gradients, tilted
  ellipses and soft edges now have the right shape too. Photos you have already edited stay as they
  are; a preset applied again can look stronger than before.

- **Face frames from other programs stay on the faces.** When a photo carries named faces and is
  cropped, rotated, straightened or resized on saving, the frames now move with the picture.
  People who were cut away no longer remain in the file by name. With a perspective correction or
  a distortion the frames are left out.

- **Raw photos are developed once on opening.** When a raw photo had an exposure or highlights
  setting, from your edit or from the camera, the editor prepared it a second time shortly after
  it had opened. That second pass is gone.

- **Transparent areas no longer count as black in the histogram,** nor in the waveform and the RGB
  parade. A cut-out PNG or empty corners after straightening used to pile up at the left edge and
  flatten the rest.

- **Places are found under their names in other languages and by region.** A photo taken in
  Munich now turns up when you search for München, Monaco di Baviera or Bayern, and a place name
  from the file such as München is found as Munich too. Setting a place by hand finds München as
  well. Place names are also shown in the language of the interface, so Munich reads München in
  German and Monaco di Baviera in Italian, in the info panel, the place filter and on the mobile
  page. Names that come from the file itself stay as they are. This needs the new place table,
  which the settings offer as an update next to the existing one; until then everything works as
  before.

- **Rename and Delete on the mobile page act on the picture you see.** With the menu opened on
  one picture and then swiped to the next, Rename and Delete could still act on the first one.
  The menu now closes when you move to another picture, and it only opens once the details of
  the shown picture are loaded.

- **The newest Clarity, Dehaze and Grain layers in PSD files are recognised.** Opening such a PSD
  now asks, as with other adjustment layers, whether to open it as layers or as the flattened
  image. Before, these layers came in as empty layers without a word.

- **Each camera appears once in the filters.** Olympus and OM System cameras could show up twice
  in the camera filter, once with several spaces in the name, because these cameras pad the maker
  name with blanks. Makers that repeat their name in the model field (HTC, Canon, Nikon) showed it
  twice, as in "HTC HTC Sensation Z710e". The camera name is now cleaned up the same way
  everywhere, and the names already in the catalogue are rewritten at start.

- **Show in file manager opens the picture's own folder.** With "Show pictures from subfolders"
  on, the gallery opened the folder chosen in the folder pane instead of the one the selected
  picture lies in.

- **Moving the data folder no longer gets lost.** If FerrumPix was started a second time while
  it moved its data folder, the second window could write the old location back into the
  settings when it closed. The data was complete in the new place, but FerrumPix started with an
  empty catalogue in the old one and said everything was still there. The settings are now read
  again after the move, and a finished move is recognised as such. A data folder that is only
  reachable under a second path, such as a link to the same folder, is no longer moved onto
  itself.

- **No mixed values in JPEGs with split metadata.** Some JPEGs carry their XMP metadata in more
  than one part. FerrumPix used to update only the first part when writing stars, keywords or a
  title into such a file, so the old value stayed next to the new one. These files are now left
  untouched, and the values are kept in the catalogue as before.

- **Searching by capture date works with real dates.** A condition like "Capture date after
  2024-05-01" let every photo from 2024 through, and "after 01.05.2024" almost everything. The date
  is now compared as a date, and a day, a month (2024-05) or a year (2024) means the whole period.
  A short date is read the way the interface language writes it, such as 05/01/2024 in English,
  whatever language the system itself uses.

- **Camera and lens filters work together with a search.** When the gallery searched the whole
  catalogue, the camera, lens, focal length and ISO column disappeared from the filter as soon as
  a search term was entered, and a camera chosen before let no photo through. The capture date
  range had the same problem, and so did saved searches and the keyword, person and place
  selections. Search results now carry their capture data, and all filters combine with them as
  they do in a folder.

- **No subfolder view on the personal folder or a whole drive.** With "Show pictures from
  subfolders" on, a click on the personal folder or the root of a drive went through the whole
  computer and read every picture into the catalogue. There the gallery now shows only the
  pictures of that folder; one level down the setting works as before. A watched folder keeps
  the subfolder view, even when it is a whole drive.

- **FerrumPix leaves its own data folder alone.** If the data folder lies inside a folder the
  gallery or the catalogue goes through, its thumbnails were listed as pictures and got
  thumbnails of their own, so the storage kept growing. The data folder is now always skipped,
  and what was stored about it is removed at start.

- **Fine adjustment with SHIFT.** Holding SHIFT while dragging a slider moves it ten times more
  slowly, for small corrections. Pressing or releasing SHIFT during the drag doesn't make the
  slider jump.

- **More placeholders when importing from a card.** Folder and file names for the import now
  also take {iso}, {aperture}, {focal}, {width} and {height}, like batch rename. Before, they
  stayed in the name as written.

- **The window fits the screen with display scaling.** With Windows scaling at 200 %, the window
  opened twice as large as intended on the first start and ran off the screen, so the setup
  assistant could not be finished. The window now fits the screen at any scaling. While the setup
  assistant is open, the window can also be dragged by its free areas, and a double-click
  maximises it.

- **Hidden folders stay hidden on Windows too.** FerrumPix only treated folders starting with a
  dot as hidden, so AppData, Cookies and similar folders showed up under the personal folder.
  With "Show pictures from subfolders" the gallery went through them, and program folders with
  icons or another program's preview cache ended up under "Other folders" in the catalogue
  settings. Hidden folders now stay out of the folder pane, the gallery, the subfolder view and
  the catalogue unless "Show hidden folders" is on. At start FerrumPix removes what it had stored
  about them; ratings, keywords, labels and named faces are kept.

