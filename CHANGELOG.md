## Unreleased

### Changes

- **Bright areas keep their colour.** Lowering Highlights on a raw photo now brings back the colour
  of bright clouds, skies and sunlit walls instead of only darkening them, and blown-out areas no
  longer turn pink. This applies to new edits and unedited raw files; saved edits look as before.

- **Launchers with single quotes work in Open with.** A desktop launcher or file manager action
  whose command puts a path in single quotes now starts the program with that path and passes
  each picture once, the same way the desktop does. If the program quits right away with an
  error, the status bar now says so instead of nothing happening.

- **The Whites slider is gentler at small values.** A small positive value already brightened the
  picture strongly; the effect now builds up gradually and grows towards the top of the range.
  Lowering Whites now darkens the brightest parts a little more. This applies to new edits; saved
  edits look as before.

- **Raised shadows keep their colour and detail in large dark areas.** Lifting the Shadows slider
  on a big, almost black area such as a row of trees used to make it lighter but grey and flat.
  Such areas now open up with their own colour and texture, without adding colour noise. This
  applies to new edits; saved edits look as before.

## 0.9.96

### Changes

- **The Highlights slider no longer jumps on small changes.** On some pictures a tiny change of
  exposure could make the whole picture with lowered highlights noticeably darker or brighter at
  once. Highlights now follow the picture smoothly. This applies to new edits; saved edits look as
  before.

- **Mask and selection layers calculate like the picture.** Highlights, contrast, grain, haze,
  colour noise reduction and sharpening on a layer now always work the same way as on the rest of
  the picture, also on layers that come from a preset. On a raw file, contrast on a layer now turns
  around the picture's own middle like the picture itself. A layer from a much older edit shows
  its white balance again as it was saved. Saved edits look different only where the picture and
  one of its layers used a slider in different ways, or where a layer of a recent edit has
  contrast.

- **Keep and reject marks reach more photo programs.** With syncing to the XMP file switched on,
  the mark is now also written in the form Lightroom reads, and read back from it. A picture that
  another program rejected in its XMP file stays rejected there when FerrumPix updates labels or
  keywords, until you give it stars or lift the rejection.

- **The first password in the browser comes from your Compose file.** Whoever reached the page
  first used to choose user name and password. Now the Compose templates carry
  FERRUMPIX_BROWSER_INITIAL_USER and FERRUMPIX_BROWSER_INITIAL_PASSWORD: put your own values
  there before the first start, sign in with them, and FerrumPix asks for your own password at
  once; nothing else opens before that. The start password then stops working, even if it stays
  in the file, and works once more after an administrator password reset. Without these values,
  a FerrumPix reachable from other devices only shows a hint to set them. Existing installations
  with a password are not affected, and on the computer itself without these values the first
  visit still sets the password directly.

- **Passwords and keys are only readable for you.** On Linux and macOS, FerrumPix now keeps its
  settings and data folders and the files with password hashes, second factor keys, server
  passwords and share links readable for your own user only, also for existing installations.
  The templates create the data folder that way too.

- **The full interface in the browser can no longer be shown inside another website**, so no
  other page can lay invisible buttons over it.

- **Paintings from painting programs (.kra, .ora).** They now appear in the gallery and open in
  the viewer with their full picture and size, and can be exported or converted to other formats.
  They do not open in the editor and are never changed.

- **Saving no longer overwrites changes made by another program.** If a picture or project open
  in the editor was changed, replaced or deleted by another program in the meantime, Save now
  asks whether to overwrite, save the edit as a new file or cancel, instead of silently replacing
  the other version. For raw files and other pictures whose edit is kept next to the file, it
  asks before putting the edit next to a file that is no longer the one you opened.

- **Saved JPEGs no longer point to pictures they do not contain.** When a camera or phone JPEG
  is written anew, for example with Save as, export or a batch, it no longer carries the original's
  list of attached pictures, such as a large preview or an HDR gain map, and no longer
  announces a gain map, because those pictures are not part of the new file. Capture data,
  keywords and the rest of the metadata are kept as before.

- **Deconvolution sharpening leaves the noise alone too.** When you choose Deconvolution as the
  sharpening method in the editor, it now also measures how much noise the picture has and no
  longer sharpens what is only noise, like the default sharpening of raw files. Edits saved
  with Deconvolution look exactly as before.

- **Contrast fits each raw picture.** The contrast slider now turns around a point taken from the
  light of the picture itself instead of a fixed middle, so the middle tones of bright and dark
  scenes no longer get lighter or darker than they should. This applies to raw files whenever you
  set contrast in a new edit, from an XMP preset or a built-in look. Saved edits and pictures
  without an edit look exactly as before.

- **Color noise reduction keeps the brightness.** Removing colour noise no longer makes
  individual pixels lighter or darker, so noisy high ISO pictures no longer turn slightly darker
  and grainier in brightness when the colour speckles go. Only very bright, strongly coloured
  light can still lose a little brightness, less than before. This applies to raw files without an
  edit, to edits taken over from XMP sidecar files or a catalog and whenever you add colour noise
  reduction in the editor. Saved edits look exactly as before.

- **Pictures with the same name no longer share their XMP file.** A DNG next to a raw file of
  the same name, or two pictures such as photo.jpg and photo.png, used to read and write the same
  photo.xmp, so ratings, labels, keywords and even the raw development of one showed up on the
  other. Now photo.xmp belongs to the raw file and the DNG uses photo.dng.xmp, and two pictures of
  the same name each keep their own file, such as photo.jpg.xmp. A single picture without a
  namesake works as before.

- **Scrolling a panel no longer changes the sliders that pass under the pointer.** Once the mouse
  wheel scrolls a panel, such as the adjustments in the editor or the settings, it keeps
  scrolling it until the wheel rests for a moment, even over a slider, a number field or a list.
  Turning the wheel over a slider without scrolling first changes its value as before. This now
  also holds at the top and bottom of a panel: turning on there, even with short pauses, no longer
  changes sliders or number fields.
