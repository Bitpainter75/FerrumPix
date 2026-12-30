## Unreleased

### Changes

- **Show the last import.** *Last import* in the gallery's filter menu lists everything the last import added, across all
  folders, and works together with the other filters. After an import into more than one folder, the gallery opens this
  list by itself. The search term `import:last` finds the same pictures, also in saved searches and on the phone page.

- **The import checks what is really on the disk.** After copying, every file is read back from the drive itself instead
  of from the system's memory, wherever the system allows it, before it counts as imported. This also applies to the
  backup folder. The import can take a little longer.

- **HDR photos from phones keep their HDR data.** Saving in the editor and rotating in the viewer no longer overwrite a
  JPEG in the Ultra HDR format. The edit goes beside the picture, as with motion photos. Exports are ordinary JPEGs as
  before.

- **"Remove metadata" says which pictures still have theirs.** Motion photos and Ultra HDR pictures are skipped when you
  remove everything from the file, because their video or HDR data would be lost. A message now tells you how many were
  skipped and that their metadata, including the location, is still in the file.

- **The crop and rotation from Lightroom come along.** When FerrumPix takes over the edit of a RAW or PSD file from a
  Lightroom sidecar file or catalog, it now includes the crop and its angle, also for photos that were only cropped
  there. For RAW files, a photo turned or mirrored in Lightroom arrives that way from the sidecar file too, not only
  from the catalog. Edits you already have in FerrumPix stay as they are.

- **Drop a file or folder on the viewer to open it.** Drag a picture, RAW file or video from your file manager
  onto the viewer, and FerrumPix shows it and switches to its folder. A folder opens in the gallery. Nothing is copied
  or moved.

- **Keywords you used last come first.** The suggestions in the keyword field start with the keywords you assigned most
  recently, followed by all others in alphabetical order. FerrumPix remembers them after a restart.

- **Opened groups scroll into view.** Open a group of the editing column that sits at the lower edge, and the column
  scrolls until you see all of it. If the group is too long for that, its header moves to the top.

- **Ready for Immich 4.** Browsing, searching, the trash and changes to photos use the current interface of the server.
  On Immich 4, photos added or deleted while a list is loading no longer make others show up twice or go missing. Older
  servers work as before.

- **Objects with a vignette save faster.** Large pictures with an object that got its vignette in an earlier version
  needed many seconds to save or export. The result looks exactly as before.

### Fixes

- **Uploading to Immich servers older than version 3 works.** The server refused every upload and every update of an
  existing photo. When FerrumPix updates a photo there, its description, rating and tags stay.

- **Immich photos stay in the list when the server answers only in part.** If a page of *All photos* failed to load while
  something else succeeded, photos could disappear from the stored list until the next complete load.

- **Searching an Immich server without smart search comes to an end.** After a match by file name, FerrumPix could keep
  asking the server for the same pictures.

- **Previews and HDR data inside a JPEG stay easy to find for other programs.** After a rating, keywords, a title or a
  location was written into the file, its list of additional pictures could point to the wrong place. Files that are
  already affected are corrected the next time FerrumPix writes such details into them, if the pictures can be found
  beyond doubt.

- **The crop of an XMP preset fits photos taken in portrait format.** With *Crop* switched on, a RAW file taken in
  portrait format, or turned or mirrored in the editor, got a different part of the picture than intended.

- **Rotating and mirroring keep the crop on the same part of the picture.** In the editor, after a crop with straightening
  or with the crop tool open, the crop moved to another part. Mirroring a straightened picture no longer tilts it.

- **A locked aspect ratio turns with the picture.** Rotate by 90 degrees in the editor with *3:2* selected for cropping, and
  it becomes *2:3*. A ratio of your own turns too. Undo brings the previous one back.

- **Loading an XMP file with a crop no longer crops twice.** With *Crop* switched on, the crop from the file now replaces
  the one the picture already has. Rotations and straightening of your own stay. The same goes for
  *Straighten & perspective*: loading a file again no longer applies the values twice. Loading both one after the other,
  in either order, gives the same picture as loading them together.

- **The import stops when the card, the destination or the backup folder is gone or full.** Before, it tried every
  remaining file and reported all of them as failed. Now it tells you the reason, how many pictures are done and how many
  are still to go. Finished pictures stay, and importing again continues with the rest, also when there is no longer
  enough space for the whole selection. A single unreadable file does not stop the import.

- **"Open with" points out a missing quotation mark.** If a quotation mark in the program or the parameters is not closed,
  the settings say so below the entry, and the program is not started with a wrong command.

- **"Open with" warns about a shell that reads file names as commands.** With an entry such as `sh -c "program %f"` or
  `cmd /c script.bat %f`, a file name containing `&` or `;` could run something else. The settings now say so below the
  entry; it still starts as before.

- **Windows: batch files under "Open with" receive every file name as it is.** Characters such as `&` or `%` in a file name
  could be read as part of a command when the program was a `.bat` or `.cmd` file.

- **Stars, labels and picks you removed no longer return in the exported file.** If you set the stars of a photo to 0
  or removed its color label or pick, *Save as* and the export still copied the old value from the original file. A
  rating FerrumPix has not read yet is kept.

- **A keyword you removed stays removed.** If FerrumPix does not write keywords into the picture files, a removed
  keyword could return as soon as anything else changed in the file. If another program adds it again later, it counts
  again.

- **A keyword you removed is missing in the exported file too.** If FerrumPix does not write keywords into the picture
  files, *Save as* and the export still copied a removed keyword from the original file, also as part of a keyword
  hierarchy. All other keywords and details stay.

- **Stars, labels and picks you removed stay removed.** They could return in FerrumPix as soon as anything else changed
  in the picture file or in a sidecar file. If another program assigns a different value, or assigns the same one again
  after taking it out, it counts again.

- **Replacing an edited picture never puts its old edit on the new one.** If the edit beside the picture was locked
  while *Save as* or an export replaced it, the new picture ended up with the old edit on top. Now nothing is replaced in
  that case, the old picture and its edit stay as they are, and a message says so.

- **Saving into a picture never applies its edit twice.** If the edit beside the picture was locked while the editor or a
  batch wrote it into the file, it stayed there and took effect a second time. Now such a picture is left as it is, your
  changes stay open in the editor, a batch goes on with the next picture, and a message names the reason.

- **"Save as" over a link to the open picture no longer applies the edit twice.** If the target was a symbolic link to
  the picture you had open, or the other way round, the edit was saved into the picture and also stayed beside it. The
  same applies to exports.

- **A project remembers a denoise that worked.** If another saved step such as upscaling failed or was left for later,
  the project forgot the finished denoising, and an export with denoising reported the picture as still noisy.

## 1.0.8

### Changes

- **"Stop at edges" is remembered.** The switch of the selection brush and the mask brush in the editor now keeps its
  setting when you close FerrumPix.
  
- **The brush holds edges better.** With "Stop at edges", a stroke of the selection brush or the mask brush now keeps
  the color it started on and follows it only while it changes gradually. It spills less over edges, even when the
  brush center crosses one. Where the subject changes color abruptly, start a new stroke there.
  
- **The linear gradient mask has lines across the whole picture.** Drag one of the two dashed lines anywhere along
  its length to move that edge of the gradient, the dotted middle line or one of its two round points to rotate it
  (SHIFT locks the angle), and the area in between to move it. Press ALT while dragging a dashed line to move both
  together. The *Angle* slider now rotates around the middle as well. The same in the workspace for HDR, focus stacking
  and panorama.
  
- **Linear gradients that fade to both sides.** Turn on *Both sides* for a strip with the full effect in the middle, for
  example along a horizon or a path. It also works on gradients you already have.
  
- **Select subject is faster and needs far less memory.** This needs the updated model: press "Update" next to it in
  the settings, under Models. Until then the previous one keeps working.
  
- **Select an object with a frame.** With the *Object* tool, for selections and for masks, you can now drag a frame
  around an object instead of clicking it. This works best when a click misses parts of it. A click works as before,
  adding and subtracting too.
  
- **Object selection catches the whole object more often.** *How much to select* has a new default, *Automatic*, which
  chooses between *Middle* and *Whole* by itself. The three fixed steps are still there.
  
- **Objects get cleaner edges.** Selections and masks made with the *Object* tool now follow the edges in the picture,
  with fewer steps, bumps and holes, and spill less onto the background. Fine strands of hair can still be missing;
  *Refine edge* remains available for those.

- **Fine edge for objects in a frame.** With the new *Fine edge* switch, a frame drawn with the *Object* tool follows fur
  and uneven borders more closely. It needs the *Select subject* model, takes longer and uses more memory. Off by default.

- **Resize, convert and export from the viewer's toolbar.** Three new buttons next to *Crop picture* open the same dialogs
  as the context menu.

- **Your own aspect ratios for cropping.** Add any ratio, such as 16:10 or 65:24, below the fixed buttons in the editor.
  Each one becomes a button of its own that you can use in the editor and in the viewer, and is still there after a
  restart. Right-click a button to remove it. The collage offers them too.

- **Crop pictures to an aspect ratio during export.** Turn on *Crop to aspect ratio* in the export dialog and choose a
  ratio, one of your own too. FerrumPix cuts the largest matching section from the center of each picture; portrait
  pictures stay portrait. Resizing and the watermark apply to the cropped picture. Off by default, your choice is
  remembered.

- **Sort and group pictures by folder.** With the new sort order *Folders*, the group view shows one block per folder,
  with its name and path. Search results from the whole catalog show at a glance where the pictures are. In a folder,
  choosing it also shows the pictures from the subfolders, until you switch to another sort order.

- **Ascending and descending come first in the sort menu.** You no longer have to scroll past all the sort orders to
  reverse the order in the gallery.

- **File names in the collage.** Turn on *Show file names below the images* in the collage dialog. In the grid, each
  name is below its picture, in the hero layout on a dark strip inside it. Long names are shortened. Off by default;
  FerrumPix remembers your choice.

- **Kept and rejected marks travel into new files.** The new button *Pick mark* under *Carry over* takes them along when
  you export, convert, resize, add a watermark, apply adjustments or use *Save as*. It is on by default and remembers its
  setting like the other buttons.

- **A note when the filter hides everything.** If a folder contains pictures but none of them match the filter, the
  gallery now says so and offers a button to reset all filters.

- **Clean edges around cut-out subjects.** Clarity, structure, sharpening, noise reduction and haze no longer leave a
  light or dark rim where a picture or an object becomes transparent. Dust and scratches stay on the subject instead of
  also appearing beside it. Edits you have already saved keep their look.

- **More lens profiles.** Corrections for the Leica Summilux-M 1:1.4/35 Asph. and the Canon EF 70-200mm f/4L IS USM
  with the 1.4x extender.

- **Brighter corners for new Canon lenses.** RAW files from the EOS R5 Mark II, R6 Mark III, R8 Mark II and R50 V say how
  much light the lens loses towards the corners. FerrumPix now uses this when it has no such data for the lens itself,
  for example for the RF 14mm F1.4, RF 50mm F1.4 or RF 20-50mm F4. Edits you have already saved keep their look.

- **The graphics card is tested more thoroughly.** Before FerrumPix edits pictures on your graphics card, it now compares
  more tools with the processor, among them structure, haze and grain, always the way new edits use them. If the card
  gets one of them wrong, the processor does the work.

- **The comparison shows the reference shot you choose.** When you pick another reference shot for HDR or a focus stack,
  it now also appears on the left of the comparison. Click any other shot in the list to compare that one instead.

### Fixes

- **Closing FerrumPix while it is still working.** If an AI model was loading or had just been loaded, FerrumPix
  could crash on the way out, and the next start then no longer used the graphics card for that model. If a batch
  was running, the last pictures could be saved without the noise reduction you had chosen. FerrumPix now waits up
  to three seconds, no longer blocks a model for this, and a batch only leaves finished pictures.

- **Even outlines around selections.** Thin outlines around round and slanted selections no longer change between thinner
  and thicker. This applies to outlines you add from now on; those in saved edits stay as they are.

- **No more dark corners in merged drone pictures.** HDR, focus stacks and panoramas from DNG files of DJI and Hasselblad
  drones could come out with corners that were too dark or slightly tinted. They now look like the pictures in the editor.

- **Gradient masks keep their shape when you stretch an object.** Making an object wider or flatter changed the direction
  and width of a gradient in its mask as soon as you let go. The gradient now stays exactly as you saw it while dragging.

- **New edits always use the latest calculation.** After you clicked an object from an older edit, light and color sliders you
  then moved elsewhere could still use its older calculation. The same happened with the exposure of some RAW files when
  you copied it to a finished picture such as a JPEG.

- **DELETE removes what you have selected in the picture.** With a light, a perspective line, a point of a path or a path
  you were still drawing, DELETE in the editor could remove a layer or ask to delete the picture file instead. It now
  removes exactly that, for paths only the selected points, and in a gradient the selected color stop. Holding the key
  down no longer deletes one thing after another.

- **No outdated picture after a change to the picture itself.** If you changed a part of the picture while a mask layer
  was hidden and then showed the layer again, the editor could display the picture from before the change.

- **Sliders on an object stay as you set them.** Haze, clarity, blur, vignette, grain, tilt-shift and added noise depended
  on the size of the area around the object, so the object could look different when you painted over it, moved it past
  the edge of the picture or cropped the picture. Edits you have already saved keep their look.

- **Keywords are gone when you remove them.** Exporting with *Keywords* switched off, or removing only the keywords under
  *Remove metadata*, left them in fields that other programs use, for example digiKam and Windows. They are now removed
  there too; all other details stay.

- **Removed keywords no longer come back.** With catalog data written to XMP files, a keyword you removed could return
  because digiKam or another program had also stored it in a hierarchy, for example *Animals/Dog*. That entry now goes
  too; other keywords and hierarchies stay.

- **Keywords another program added to a picture file are kept.** With *Write keywords into the image file*
  (as XMP or IPTC) switched on, adding or removing a keyword, or saving the picture, could delete keywords in the file that
  FerrumPix had not read yet. They now stay and appear in the catalog. The same goes for the menu commands that write
  keywords or catalog data into the files.

- **Photoshop files keep keywords, title, copyright and location.** When you save a RAW, DNG, TIFF or HEIC picture as PSD
  in the editor, the file now carries the same details as a JPEG would, and the switches in the save dialog apply to it
  as well.

- **Pictures from cameras whose clock was never set show a useful date.** Such files carry a capture time made of
  zeros. FerrumPix now treats an unreadable capture time as missing and uses the next best date in the file, also for
  renaming and for importing by date. Pictures already in the catalog follow once they are read again.

- **No pictures of the previous folder after a quick change.** In very large folders, choosing another folder right
  after changing the sort order or a filter could show the pictures of the folder you had just left.

- **Edits that cannot be read are no longer lost or skipped silently.** If the *.fpxmp* file next to a picture is damaged,
  cannot be reached or comes from a newer version of FerrumPix, FerrumPix never deletes or overwrites it. Batch
  functions and exports, to a server too, leave the picture out and name it at the end, together with pictures whose
  original is gone. Print and collage ask first, and the viewer says in the footer that it shows the picture without its
  edits. Shares and the mobile page show a note instead of the unedited picture. If you save into the picture file itself
  in the editor, the unreadable file is kept next to it as *.fpxmp.other*. HDR, focus stacks and panoramas say so when
  the edits of the reference shot could not be read and are missing from the result.

- **Edits made elsewhere are kept when a picture file is written.** If another computer or program changed the edits of a
  picture while you were working on it, saving into the picture file or overwriting it in a batch deleted those changes.
  They are now kept next to it as *.fpxmp.other*.

- **Virtual copies stay visible after a short drive failure.** If a network drive or an external disk did not respond
  for a moment, the virtual copies of a picture could be missing in the gallery until the next start.

- **You are told when a saved object removal or retouching fails.** If the AI model for removing objects is missing,
  or saved retouching or brush strokes cannot be calculated, FerrumPix names the pictures at the end of a batch. New
  files are saved without these steps, an original that was to be overwritten stays as it is. The editor says which
  part of a saved edit could not be applied, and a FerrumPix project (.fpx) saved then offers that part again when you
  open it. The same goes for saved noise reduction. Print and collage name the pictures too. If a project still has such
  steps open, batch functions, print and collage tell you to apply them in the editor first.

- **Printing includes saved steps when you ask for it.** If you chose to include a saved object removal, retouching or
  noise reduction, the pictures were still printed without it. Pictures whose edits cannot be read were left out, even
  if you chose to print them anyway.

- **Saved edits you put off are no longer lost.** If you chose *Later* for a saved object removal, retouching or
  noise reduction, or if applying it was canceled or failed, saving over the picture deleted these steps for good. The
  editor now asks first and keeps the complete edits next to the picture as *.fpxmp.other*. Automatic saving leaves
  such pictures alone. If you run such a step yourself instead, for example noise reduction, it replaces the postponed one
  and is not applied twice later, in FerrumPix projects (.fpx) either.

- **An overwritten picture no longer passes on its edits.** When *Save as* or an export replaced another picture, the
  edits of the old picture were applied to the new one. They are now kept next to it as *.fpxmp.other*.

- **Object removal and retouching are not lost in batches.** If you resized pictures or added a watermark with *Overwrite
  originals* and left out saved steps such as object removal or retouching, those steps were deleted. The edits are now
  kept next to the picture as *.fpxmp.other*, and FerrumPix names the file at the end.

- **Resizing in the viewer uses the version you see.** For a virtual copy, *Resize image* (CTRL+R) took the main version
  of the picture instead.

- **CTRL+Z while painting a mask for HDR or a focus stack.** Pressing it in the middle of a stroke could leave a stroke that
  could no longer be undone. As in the editor, it now takes back the step before, and the stroke goes on.

- **RAW files next to a JPEG with damaged edits can be downloaded.** On the mobile page and in shares, the RAW file
  was left out of the download if the edits of the JPEG of the same name could not be read.

- **Noise reduction always works in batch functions.** With *Develop unedited RAWs in batch runs* turned off, exporting,
  converting or applying adjustments to unedited RAW files ignored the requested noise reduction without a word. These
  files are now developed whenever you ask for noise reduction, or when a preset brings a camera profile for the camera. A
  RAW file that cannot be developed is reported instead of being saved without noise reduction.

- **You are told when noise reduction fails in a batch.** If the model is missing or there is not enough memory, new files
  are still saved, and FerrumPix names the pictures that were saved without noise reduction. An original that was to be
  overwritten stays as it is. This applies to exporting, converting and applying adjustments, and also to FerrumPix
  projects (.fpx) that cannot be denoised in a batch.

- **Projects of RAW files keep their noise reduction in a batch.** Exporting, converting or applying adjustments to a
  FerrumPix project (.fpx) left out the noise reduction saved in it without a word. It is now calculated as it is for the
  RAW file itself, when you choose to include saved steps. Noise reduction requested in the dialog works for these projects
  too.

- **Projects keep their retouching.** With some cameras, retouching and other edits calculated into the picture were
  missing when a FerrumPix project (.fpx) of a RAW file was opened again, and saving the project then lost them. The same
  happened to projects with an AI-upscaled picture. Projects not saved again since show these edits once more. If such
  edits ever do not match the original picture, FerrumPix now tells you and keeps them in the project.

- **Retouching is kept when a batch denoises a RAW file.** Requesting noise reduction and including saved steps at the same
  time dropped the saved retouching.

- **Noise reduction saved with a RAW file is applied when you ask for noise reduction.** Batch functions skipped it for
  such files if you had not also chosen to include the saved steps.

- **Resizing by percent no longer distorts pictures.** When exporting with 75%, 50% or 25%, portrait, rotated and
  cropped pictures came out stretched, and RAW files slightly off. The size is now always taken from the finished
  picture. The same goes for the width and height shown in *Resize image*: a portrait picture showed them swapped and
  came out smaller, even if you changed nothing.

- **Original size keeps every picture at its own size.** With several pictures selected, *Original* fitted all of them into
  the size of the first one, when exporting and in *Resize image*. Now width and height stay empty, and each picture
  keeps its own size.

- **Portrait RAW files no longer come out sideways.** This happened in exports and other batch functions when the setting
  *Develop unedited RAWs in batch runs* was off. RAW files without an embedded preview, such as many DNG files from
  phones, failed in this case; they are now developed. So are RAW files whose embedded preview is very small, instead of
  coming out as a tiny picture.

- **Canon CR3 files come out in full size without developing.** With *Develop unedited RAWs in batch runs* switched off,
  exports, *Resize image* and uploads used a small preview of 1620 x 1080 pixels, although most of these files also
  contain one in full size. FerrumPix now uses the largest usable preview.

- **A failed save or export tells you why.** The message in the editor and at the end of a batch now says whether writing
  is not allowed there, the disk is full or the memory is not enough. For anything else it points to the log.

- **Automatic enhancement gives the same result for several pictures as in the editor.** Applied to a selection or during
  an export, it now sets the same values as *Auto* in the editor. Pictures can look a little different than before; in
  RAW files that already had their own white balance, it is now adjusted too.

- **Copied and saved adjustments leave the start values of a RAW behind.** The color calibration of its camera, the
  exposure stored in the file and the default sharpening and noise reduction were carried over too and could tint
  another picture or make it much too bright. Now every picture keeps its own, when pasting, with saved adjustments and
  in batches. What you changed yourself is still transferred. Adjustments you saved before work as they did; save them
  again to change that.

- **White balance between JPEG and RAW.** Transferred from a JPEG to a RAW, it now appears in the *Temperature* and
  *Tint* sliders of the RAW. A white balance set on a RAW cannot be used for a JPEG; FerrumPix now says so in the
  status line.

- **The white balance list shows what applies.** After pasting, applying a preset, undo, redo and reopening, it could say
  *As shot* although the picture had another white balance. It now names the matching setting, otherwise *Custom*.

- **XMP presets give the same result everywhere.** In the editor, a preset switched off the exposure stored in a RAW, the
  color calibration of its camera and the default sharpening and noise reduction, which could make the picture much too
  dark. What a preset does not mention now stays as it was when you opened the picture, and its exposure is added to the
  one stored in the file. A white balance in Kelvin is now exact for several RAW files too, in the gallery and during an
  export, and a preset with only a tint works in the editor. Pictures you have already edited stay as they are.

- **Built-in looks no longer switch off the start values of a RAW.** In the editor, they set the exposure stored in the
  file, the color calibration of its camera and the default sharpening and noise reduction to zero, which could make the
  picture much too dark or shift its colors. The same look now gives the same picture in the editor, for several
  pictures and during an export. Pictures you have already edited stay as they are.

- **Filters and LUTs keep the sharpening of a RAW.** Choosing a filter such as *B&W*, a LUT or no filter at
  all in the editor turned the default sharpening and noise reduction of a RAW off. They now stay on, as with several
  pictures and during an export. Pictures you have already edited stay as they are.

- **Saved adjustments and XMP presets apply their white balance completely.** Applied to several pictures or during an
  export, a white balance *As shot*, only a tint, or a color temperature with a tint of 0 left some of the other
  picture's own white balance in place. The result is now the same as in the editor. If the white balance is not part
  of the saved adjustments, the picture keeps its own.

- **The note about a white balance that was left out counts correctly.** At the end of a batch, it also included pictures
  that could not be saved.

- **New HDR pictures follow the editor.** The automatic settings of an HDR picture from RAW files still calculated
  highlights and shadows the way older versions did. They now use the same calculation as the sliders in the editor, so
  new HDR pictures can look a little different. If you had edited the reference photo, the picture now also starts with
  the exposure its camera asks for, as it does without edits.

- **HDR pictures no longer open darker than their photos.** Some RAW files, for example from the Fujifilm X-T1 or
  several phones, ask for a brighter exposure themselves. The automatic settings of HDR pictures now take this into
  account, as the editor does.

- **Dark HDR pictures open brighter.** New HDR pictures of scenes with very bright and very dark areas, such as a dim
  room with bright windows, could open much too dark. They now open brighter, and the windows keep their detail.

- **The picture no longer jumps while you drag *Exposure*.** With lowered *Highlights*, the brightness of the whole picture
  could change abruptly at some positions of the slider. It now changes evenly. The highlights can look slightly
  different, and with strongly lowered *Highlights*, pure white turns a little darker. This applies to new edits;
  existing edits look the same as before.

- **No more dark corners when merging phone pictures.** HDR pictures, focus stacks and panoramas from the DNG files of
  many phones came out much too dark in the corners. The correction these files carry is now applied, as in the editor.

- **Single shots match the reference when merging.** In the workspace for HDR and panorama, a shot shown on its own and
  the difference view barely evened out the exposure of the shots. They now appear as bright as the reference shot, and
  so do the layers exported as PSD or TIFF.

- **Merging respects the lens correction of the photo.** If you had switched the lens correction on for the reference
  photo while it is off in the settings, panoramas left it out, and HDR pictures and focus stacks could miss it when the
  camera supplies the correction itself. The photo now has priority, as in the editor.

- **Resetting a filter leaves your own settings alone.** After you changed a slider of a built-in look by hand and reset
  the filter group, the slider kept its value, but the picture could still change.

- **Removed rejections stay removed.** Some programs store "rejected" as a rating of -1. Removing the mark in FerrumPix
  left that rating in the file, and the picture came back as rejected.

- **The Immich API key stays with its server.** After you changed the server URL, FerrumPix sent the saved key to the new
  address as well, and the same went for the Nextcloud app password. Both now go only to the server you entered them
  for. For a new server, enter its own; if you go back to the previous address, the saved one works again.

- **Cleaning the database keeps what is only out of reach.** Ratings, keywords and people of pictures in folders you have
  no access to, or on a drive mounted in an unusual place that is not connected, were removed as if the pictures had been
  deleted. FerrumPix now asks first. It also asks about a folder that is completely empty.

- **Number fields accept a point and a comma.** Depending on your regional settings, typing 0.5 or 0,5 became 5. Both now
  mean one half everywhere. In fields for large values such as picture sizes, 1.250 and 1,250 still mean 1250.

- **Thumbnails recover after a short read error.** A drive that was briefly unavailable no longer leaves an edited picture
  with an unedited thumbnail or without its edited mark.

- **More programs can show FerrumPix DNG files.** Some simple image viewers refused to open focus stacks, HDR pictures,
  panoramas and linear DNGs saved with FerrumPix. New files now also contain a small picture these viewers can read.

- **DNG files from FerrumPix look right in other raw developers.** HDR pictures and panoramas could appear completely
  blown out there. They, focus stacks and linear DNGs could also be too dark or too bright and show different colors than
  the original photos. This applies to newly saved files; merge existing HDR pictures and panoramas again if you want to
  open them in another program. In FerrumPix, your existing files and their edits look the same as before.

- **Fine grain is even across wide pictures.** Calculated on the graphics card, fine grain was slightly smeared in the
  right part of wide pictures.

- **Older edits keep their look when you change the strength of a filter.** The *Strength* slider of a built-in look
  could also change how highlights and other tones are calculated in an edit from an earlier version.

- **Linear DNGs from small Canon RAW files keep their brightness.** Files made from the camera's reduced sizes, mRAW and
  sRAW, came out brighter or darker than the RAW file itself.

- **Warm bright tones keep a natural color when you lower the highlights.** Lamplight, sunsets and skin in dark pictures
  could turn too colorful when *Highlights* darkened them a lot. This applies to new edits; existing edits look the same
  as before.

- **RAW files from some cameras open with a more accurate brightness.** With several models, mostly from Canon, pictures
  were a little too dark or too bright depending on the ISO, most visibly those from the EOS R6 below ISO 250 and the
  Pentax KP at high ISO. The *Exposure* slider of an unedited picture can therefore start at a value other than 0.
  Edited pictures look the same as before.

- **DNG files converted from reduced or special RAW formats are no longer too dark.** This applies to DNGs that another
  program made from Canon and Nikon sRAW or mRAW, Sony RAW files in the sizes M and S, Pentax Pixel Shift or Sigma X3F
  files. They now look like the original RAW file, with correct colors too, and HDR pictures, focus stacks and panoramas
  made from them do as well. Edited pictures look the same as before.

- **RAW pictures from the camera app of Samsung phones are no longer too dark.** This applies to DNG files made without
  *Expert RAW*. Edited pictures look the same as before.

- **RAW files from the Pentax K-3 Mark III Monochrome open with the right brightness.** They came out too bright, with
  blown-out highlights and, as PEF, with a red tint. This applies to PEF and DNG files. Edited pictures look the same as
  before.

- **The gradient mask shows the right controls.** The *Aspect* slider was missing after switching to the radial gradient
  and could stay visible on other tools. After undo and redo, the sliders and the list of components also match the mask
  again.

- **The red preview of a gradient matches the mask on stretched pictures.** After resizing a picture to a different aspect
  ratio or correcting its perspective, the preview of linear and radial gradients showed a different shape than the mask.

- **Object selection notices changes to layers.** After you moved, changed, hid or deleted a layer, the *Object* tool kept
  working with the picture from before.

- **ESC discards the drag you are in the middle of.** While you hold the mouse button in the editor, ESC now takes back
  exactly this drag, whether you are moving an object, painting, retouching, cropping, warping or drawing a selection
  or gradient. Before, half a stroke or a half drawn gradient could stay behind, or an object ended up apart from its
  mask. In the workspace for HDR, focus stacking and panorama, ESC left the workspace in the middle of a drag; there too
  it now takes back the drag first.

- **The mask of a group moves with the group.** Moving, resizing, rotating or flipping a group left its mask where it
  was, also in groups from Photoshop and Affinity files. If only part of the group moves because other members are
  locked, the mask stays. The mask of a single object now also follows it
  correctly in a rotated, flipped or straightened picture.

- **Flipping objects mirrors what you see.** Tilted objects flipped along their own axis instead of the visible one, and in
  a rotated picture horizontal and vertical were swapped. This applies to single objects, several objects and groups.

- **Rotating or flipping an object is one step.** After a click on rotate or flip you had to undo twice.

- **Undo and redo keep the preview of an open warp.** While a grid, envelope or line warp was not applied yet, undoing a
  step showed the picture without any warp, although the earlier steps still counted.

- **Clicking a gradient mask no longer counts as a change.** A click without dragging left an empty undo step and cleared
  redo. A step is now added only once the gradient really moves. The same in the workspace for HDR, focus stacking and
  panorama.

- **Nothing overlaps in a narrow viewer window.** In small windows the zoom slider covered the picture number in the
  footer. In the comparison the color labels covered the rating stars, with the info sidebar open even in larger windows.
  Now the zoom slider moves aside, long texts in the footer are shortened, and the color labels get their own line.
