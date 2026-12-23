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
  series, becomes one picture that is sharp throughout. Handheld series work too: FerrumPix lines the
  shots up, also where near and far parts moved against each other. Long series of 30 to 50 shots are
  no problem.

- **A workspace for merging.** Both open in their own view with a toolbar like the editor. Compare each
  shot with the result, see which shot each spot comes from, leave shots out, and paint masks to
  decide where a shot is used. Nothing is written until you save. "Open in editor" saves the result and
  continues in the editor right away.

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

- **The path in the title bar.** The gallery shows the path of the open folder in the middle of the title
  bar, also in narrow windows. A click on any folder in it opens that folder.

### Fixes

- **File names with a dot.** "Save as" suggested a shortened name when the file name itself contained a
  dot, for example "photo.linear_v2.jpg". The full name is kept.

