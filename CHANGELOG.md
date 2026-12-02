## 0.9.95

### Changes

- **Less colour noise in unedited raw files.** Raw files without an edit now open with Color
  noise reduction at 25, as do edits taken over from XMP sidecar files or a catalog that set no
  colour noise value of their own. Leaves, sky and shadows show clearly fewer coloured speckles, and fine
  detail stays as it was. Saved edits look exactly as before. If the start value
  under Settings, RAW development stood at 0, it moves to 25 once; any other value you chose
  stays. Set it back to 0 there if you prefer the old look.

- **Sharpening leaves the noise alone in unedited raw files.** The default sharpening of raw
  files without an edit, and of edits taken over from XMP sidecar files or a catalog, now
  measures how much noise the picture has and no longer sharpens what is only noise. Smooth areas such as sky and skin stay calm, while edges and fine detail are
  sharpened as before. Saved edits look exactly as before.

- **Denoising with the AI model starts at full strength.** In the editor and in batches, the
  Strength slider now starts at 100 instead of 70, which removes clearly more noise. A strength
  you used before is remembered as until now.

- **Canon PowerShot SX710 HS: natural colours again.** With the setting that matches colours to
  the camera model, raw files from this camera started with very muted colours. They now start
  with the general camera colours. Saved edits keep their colours.

- **Paging in Manage people always in sight.** Back and Next now sit in the bar at the bottom
  instead of at the end of the page, so further pages of people and faces are easy to find in a
  small window too. The info panel says "No image selected" when nothing is selected.

- **Colour fringes are corrected when a raw file opens.** The first time a raw file without an
  edit, or with an edit taken over from an XMP sidecar file or a catalog, is opened, FerrumPix measures the red and blue fringes along edges in the picture and sets
  Red/Cyan and Blue/Yellow to match, on top of the lens profile. The values show in the sliders
  and can be changed there, and the Automatic button next to them measures again. Opening alone
  does not count as an edit, saved edits keep their values, and the switch under Settings, RAW
  development turns it off.

- **Remove colour fringe is a single switch again.** It works on its own for every picture, purple
  and green fringes alike, without sliders to find the right setting. Fringes that remain toward
  the corners can be fine-tuned with Red/Cyan and Blue/Yellow under Color fringes by hand.

- **Open with: desktop launchers work.** A `.desktop` launcher or a file manager action can now be
  chosen as the program. FerrumPix reads its command line and passes the pictures the way the
  launcher expects, so programs installed as Flatpak and your own launchers work as well.

- **New Blue gray theme.** A fifth look under Settings, Appearance and in the setup assistant:
  a dark gray with a cool blue tint, lighter than the dark theme and bluer than Gray dark.

- **The viewer keeps up with the folder.** Pictures that another program adds, deletes or
  renames now show up in the viewer, the filmstrip and the slideshow right away, in the order of
  the gallery. When the picture you are looking at is overwritten, for example by a new export,
  it reloads as soon as the file is written, without going back to the gallery.

- **Lighting: set how far away a lamp stands.** With Respect depth on, a new Distance slider
  sets the lamp's distance from the camera. Until you move it, the lamp takes its distance from
  the picture where it sits, as before. So a lamp outside the frame or in front of a far
  background can now light a subject close to the camera.

- **Subject and object masks as precise as before.** Subject and object selection no longer
  smooth their edge afterwards by themselves, which made the mask a little larger and less exact.
  For fine hair and branches, Refine edge is still there when you want it.

- **Refine edge as a slider on every mask layer and selection.** Under mask properties and in
  the selection tool, Refine edge now fits the edge of the whole mask or selection to the picture
  and picks up single strands of hair, fur and fine twigs that it missed. It stays adjustable,
  works the same in the view and in the export, and starts at 0, so nothing changes until you
  move it. Removing an object, deleting and cutting always use the selection as it was, without
  the refined edge. Where subject and background have little contrast, a smaller value works
  better.

- **DNG files from a firmware add-on for Canon compact cameras no longer come out too dark.**
  They now get the same development as every other raw file and start with the brightness the
  file asks for. Pictures you edited before keep their look; resetting all edits brings them to
  the new development.

- **Import keeps RAW and JPEG together.** When a name is already taken in the target folder by
  a different picture, the RAW and its JPEG now get the same number added to the name, so they
  still show up as one pair in the gallery instead of two separate pictures.
