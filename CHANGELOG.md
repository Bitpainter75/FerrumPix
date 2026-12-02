## Unreleased

### Changes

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

- **Color noise reduction keeps the brightness.** Removing colour noise no longer makes
  individual pixels lighter or darker, so noisy high ISO pictures no longer turn slightly darker
  and grainier in brightness when the colour speckles go. Only very bright, strongly coloured
  light can still lose a little brightness, less than before. This applies to raw files without an
  edit, to edits taken over from XMP sidecar files or a catalog and whenever you add colour noise
  reduction in the editor. Saved edits look exactly as before.
