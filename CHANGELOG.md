## Unreleased

### Changes

- **Folder tree: new folders show up without a restart.** Clicking or expanding a folder now reads its
  subfolders again, so folders created in another program appear right away. F5 does the same for the open
  folder.
- **Faster focus stacks from JPEG, PNG and TIFF.** The next picture is read while the current one is being
  merged. Merging such pictures to HDR or a panorama starts a little sooner as well.

### Fixes

- **Black result from JPEG and PNG.** Merging finished pictures to HDR, a focus stack or a panorama failed or
  came out black, often with a note about uncertain alignment, when the files carried a very common sRGB color
  profile. They are now read correctly.
- **macOS: pictures on external drives and in iCloud Drive.** FerrumPix treated these places as hidden folders
  and kept their pictures out of the catalog. They were missing on the map, and ratings, favorites and
  keywords given there could get lost. Both work now.
- **macOS: saving to iCloud Drive.** iCloud Drive could mark a freshly saved or imported picture as hidden, so
  that Finder did not show it. FerrumPix no longer uses the kind of temporary file names
  that trigger this.
- **Map after opening a folder.** With only a few new pictures the map could stay empty until you switched
  the view.

## 1.0.5

### New

- **Panorama.** Select overlapping shots in the gallery and choose Merge, Merge to panorama. FerrumPix finds
  the order, matches the brightness, straightens the horizon and crops to the covered area. Raw files become
  a DNG you develop like any raw file, finished pictures a 16-bit TIFF. You choose the projection and,
  if you like, the reference shot whose brightness and edits apply.
- **AI keywords in the image file.** Two new switches under Settings, AI & resources, Automatic AI
  keywords write the recognized terms into the picture itself, as XMP or as IPTC. Both are off by default.
  With them on, even the catalog run changes your original files. "Synchronise now" adds the terms of
  pictures that were recognized earlier. In FerrumPix they stay separate from your own keywords.
- **Write keywords on demand.** The Metadata submenu has two new entries that write your own keywords or
  the AI keywords of the selected pictures into the image files, whatever the switches say.
- **Crop in the viewer.** A new button next to the rotate buttons puts a crop frame over the picture, with
  fixed aspect ratios if you want them. Raw files and pictures with an edit keep the crop as part of the edit,
  so you can change it later. For JPEG, PNG and WebP you choose between the file itself and a copy. If crop by
  dragging is on, the frame now stays in the viewer instead of opening the editor.
- **Show spots.** The repair brush and the clone stamp have a new switch that shows the picture in gray, so
  that sensor dust stands out as dark dots. "Sensitivity" brings out fainter spots. The brush works as usual,
  and the view stays on when you move to the next picture.

### Changes

- **Batch rename: all or nothing.** If one file cannot be renamed, every file gets its old name back,
  including sidecar files and Live Photo videos. Names can now be swapped or shifted within a batch, and a
  batch interrupted by a crash is put right at the next start.
- **Unapplied steps in the editor.** If a crop, rotation, new image or canvas size or a warp is not applied
  yet, FerrumPix now asks before you leave the picture, close the window or switch tools. You can apply it,
  discard it or stay. Before, it could be lost without a word.
- **Larger panoramas.** A panorama can now have up to 175 megapixels.
- **Copy path for several pictures.** With several pictures selected, Copy path now copies all their paths,
  one per line.
- **No sleep during long jobs.** While FerrumPix exports from the gallery, builds the catalog or searches for
  faces, the computer no longer goes to sleep on its own. The screen may still turn off, except on COSMIC,
  where it stays on. On Linux this depends on the desktop.
- **Default camera profile remembers its tone curve.** If "Profile tone curve" is on for the profile you
  set as the default for a camera, new raw files from that camera start with it switched on.
- **All tools in sight when merging.** The toolbar of the merge workspace shows every tool in its group;
  there is nothing to unfold any more.
- **More lenses recognized.** Four more third-party lenses on Canon and Sony A mount cameras are now identified
  by name.
- **Missing DNG converter.** If dnglab is not installed, the message now links to its download page. In
  the Flatpak, which cannot start dnglab, it points you to DNG linear instead.

### Fixes

- **Graphics card switch turned itself off.** If FerrumPix was ended abruptly while the graphics card was
  working, "Use the graphics card for image editing" was off at the next start. The switch now keeps the
  position you gave it. Only if it happens repeatedly does FerrumPix use the processor until you turn the
  switch off and on again.
- **Missing pictures on the map.** Pictures that carry their location only in embedded XMP, and videos
  that carry one, now appear on the map too. With some system languages, such as Swedish, Norwegian or
  Finnish, places in the west and south were shown on the wrong side of the globe. Pictures already in the
  catalog are read again once.
- **Entering a location with a degree sign.** Decimal coordinates such as 48.13012°, 11.57012° are now read
  correctly.
- **Removing a location removes it completely.** For JPEG, PNG and WebP the coordinates now also leave the
  XMP inside the file. If a picture cannot be changed, FerrumPix now says so and keeps the location in the catalog.
- **Removing single details from PNG and WebP.** Remove metadata now also takes location and copyright out of
  the EXIF data and text blocks of these files. If a file cannot be cleaned safely, it stays unchanged and is
  no longer counted as cleaned.
- **Clearing the copyright.** Compare metadata now removes it from PNG and WebP files too, and in JPEG also
  from the embedded XMP and IPTC.
- **Data after the end of a PNG.** Writing keywords, ratings or descriptions no longer discards it.
- **Color labels from Spanish and Italian Lightroom.** Red, yellow and purple are now recognized.
- **Deselected details stay out of the new file.** If you turn off location or copyright when saving,
  exporting or converting, PNG, WebP, TIFF and JPEG XL files no longer contain them. In JPEG XL this also
  applies to rating, label, keywords and description.
- **Layers from TIFF, AVIF and JPEG 2000.** Painting, erasing and retouching now work on them, and DELETE
  with a selection no longer cuts into the photo underneath. A floating point TIFF inserted as a layer is
  no longer empty.
- **Watched folders that are missing.** If the catalog run cannot reach a watched folder, the message at
  the end now names it. What the catalog knows about its pictures is kept.
- **Lasso when merging.** While you draw around an area in the merge workspace, a moving dashed line
  now shows the path, as in the editor.
- **File names with #.** A # in the name of a picture stays as it is in Save as, Batch rename and batch
  exports with a name pattern. It used to turn into a number.
- **Deleting and renaming in the mobile view.** Before you delete or rename a raw file, the question now
  names every other file that goes with it, such as a JPEG of the same name.
- **Saving files whose name starts with an underscore.** The temporary file written while saving no longer
  gets a name that some network shares reject.
- **Square window corners when maximized.** On Linux and Windows the desktop no longer shows through at
  the corners when the window is maximized or in full screen.
- **Snapping the window on Windows.** WIN with the arrow keys and dragging the window to the edge of the
  screen now place FerrumPix in a half or a quarter of the screen.
- **Shots missing from a finished panorama.** With some cameras, mainly those with more than about 36
  megapixels, Merge could leave out shots that the preview had matched, above all in noisy pictures. Both
  now look for matching details at the same size.
- **Merging with little free memory.** The hint no longer suggests choosing fewer shots, which does not
  save memory. If you merge several series, FerrumPix now tries each one instead of skipping it, and tells
  you if the memory really was not enough.
- **Merging raw files from newer cameras.** Focus stack, HDR, panorama and DNG linear refused the raw files
  of some cameras, such as the Fujifilm X-T6. They now work.
- **Focus stacking needs less memory.** Large stacks take clearly less memory, and the amount shown
  before you start is closer to what is really used.
- **Stripes at the edge of focus stacks.** Along the edge of the picture, where not every shot reaches, a
  focus stack could show fine stripes. They are gone.
- **Resetting on a mask or an object.** Resetting light there now sets the exposure to zero instead of
  the start value of the raw file, and resetting all sliders there leaves the lens correction of the whole picture alone.
  With a mask from an XMP preset selected, resetting or applying a filter returns to the picture's own values.
- **Why merging failed.** If a focus stack or an HDR cannot be created because of a single shot, the message
  now names the file and the reason.
- **Rejected shots in a series.** A collapsed series no longer shows a rejected shot as long as there is
  another one. A shot you marked as kept comes first.
- **Closing while the graphics card is busy.** FerrumPix now briefly waits for the graphics card before it
  exits, which could otherwise end in a crash.
- **People after a failed face search.** If the Immich server did not answer or a picture could not be read
  during a face search, the faces already found in it are now kept.
- **Rotating a flipped picture in the editor.** If a picture was flipped horizontally or vertically, rotate
  left turned it to the right and the other way round.
- **Folders with an emoji in their name.** Renaming or moving such a folder no longer costs the ratings,
  keywords and people of the pictures inside.
- **Photo libraries of macOS.** The gallery and the catalog no longer look inside them.
- **Thumbnails of merged raw files.** The gallery now shows an HDR or focus stack with the crop you saved
  it with, not the uncropped picture.
- **Watermark presets.** A preset you have just chosen in the editor can be deleted again. Saving or
  deleting one preset no longer removes outline, gradient, shadow, glow and font style from the presets.
  A new watermark now takes shadow, glow, bold, italic and spacing from the chosen preset.
