## Unreleased

### Changes

- **Shooting data in the title bar.** The viewer and the editor can show the camera, lens, focal length, aperture,
  exposure time, ISO and exposure compensation after the file name. Choose what you want to see in the settings under
  *Info sidebar*. Nothing is ticked at first.

- **A panorama tells you when you zoomed in between.** If the pictures of a panorama have different focal lengths, a note
  next to the result says so, because the panorama can turn out crooked. Untick the picture that differs, and the note
  goes away.

### Fixes

- **The automatic white balance measures the picture.** *Automatic* in the white balance list of the editor now sets the
  same white balance as the *Auto* button and leaves all other sliders alone. Before, it made every picture slightly
  warmer. Edits you already have stay as they are.

- **As shot resets the white balance of JPEGs too.** Choosing *As shot* in the white balance list kept the previous
  temperature and tint on pictures without a white balance from the camera.

- **Lens profiles fit pictures taken in crop mode.** When a full-frame camera records only the middle of the sensor, for
  example with an APS-C lens, the corners came out too bright and lines could bend. The lens profile now matches the
  recorded part. Edits you already have stay as they are.

- **The clone stamp works up to the edge of the picture.** When the source moved out of the picture while you were
  painting, the photo turned blurry at the target, and close to the edge the stamp left streaks. Now only the part that
  has a source is stamped, and the rest of the picture stays as it is. The dashed source ring stays visible as long as it
  touches the picture. The stamp no longer makes half-transparent areas more solid than the source, and empty areas of the source change nothing.

- **Blurring keeps transparent areas transparent.** The blur tool made half-transparent areas more solid with every stroke,
  and the edges of cut-out subjects grew outward. Now the edge just gets softer, and on a layer with locked transparency
  the shape stays the same. Pictures without transparency look the same as before.

- **The computer stays awake during longer work.** While the import copies your pictures, and while HDR, focus stacking and
  panorama calculate or save, the computer no longer goes to sleep by itself. The screen may still turn off.

- **Helper files from macOS no longer show up as broken pictures.** macOS puts small files starting with `._` next to your
  pictures on USB sticks, memory cards and network shares. FerrumPix now leaves them out everywhere, and entries already
  in the catalog disappear with the next catalog run. The files themselves stay where they are.

- **Very high ISO values are shown correctly.** Pictures taken above ISO 65535 showed exactly 65535. Now you see the real
  value, for example 102400, and saved pictures keep it. Pictures already in the catalog get the new value the next time
  they are read.

- **Magic wand, color range and luminance range tell empty areas from black.** On pictures with transparency, clicking a
  dark subject no longer selects the empty area around it, and clicking the empty area leaves dark parts of the subject
  alone. The luminance range never includes empty areas, even when it starts at 0. Soft edges now belong to their subject.
  Masks you already have stay as they are.

- **Cancel and reset work for the whole info sidebar.** In the settings, *Cancel* and *Reset to defaults* left the
  entries and sections you had ticked for the info sidebar and the two histogram switches as they were. Both now
  put them back.

## 1.0.9

### Changes

- **Show the last import.** *Last import* in the gallery's filter menu lists everything the last import added, across all
  folders, and works together with the other filters. After an import, the gallery opens this list by itself and
  sets your other filters aside until you leave it with *All*. If you prefer to see the destination folder, turn off
  *Show only the imported pictures afterwards* in the import dialog. The search term `import:last` finds the same
  pictures, also in saved searches and on the phone page.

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

- **Double-click to zoom in the viewer.** Under *On double-clicking the image* in the settings, choose *Zoom*, and a
  double-click switches between 100 % and fit at the spot under the mouse pointer. This also works in fullscreen and in
  the fields of the comparison. By default, a double-click still opens the editor.

- **On to the next picture after keep and reject, too.** With *Next picture after rating* turned on, the viewer also moves
  on when you mark a picture as kept or rejected. If you take the mark off again, the picture stays.

- **Start every picture fitted to the window.** Turn off *Keep zoom when changing pictures* in the settings of the viewer,
  and the zoom no longer carries over to the next picture.

- **Keywords you used last come first.** The suggestions in the keyword field start with the keywords you assigned most
  recently, followed by all others in alphabetical order. FerrumPix remembers them after a restart.

- **Opened groups scroll into view.** Open a group of the editing column that sits at the lower edge, and the column
  scrolls until you see all of it. If the group is too long for that, its header moves to the top.

- **Ready for Immich 4.** Browsing, searching, the trash and changes to photos use the current interface of the server.
  On Immich 4, photos added or deleted while a list is loading no longer make others show up twice or go missing. Older
  servers work as before.

- **Objects with a vignette or the Median noise reduction save faster.** Large pictures with an object that was edited
  this way in an earlier version needed many seconds to save or export. The result looks exactly as before.

- **HDR from RAW files opens brighter in dark rooms.** If a series shows a dark room next to bright windows, the automatic
  starting values now lift the room and hold the windows. Other series start as before.

- **HEIC, AVIF and JPEG XL pictures with HDR are never replaced by an SDR version.** With *Update existing assets* on, an
  edit of such a picture becomes a new photo on Immich and the original stays. This covers PQ, HLG and the gain map that
  phones store in their photos. *Save as* no longer overwrites an existing JPEG XL with HDR.

- **Truer colors with a camera profile and your own white balance.** If you choose a camera profile for a RAW file and
  change temperature or tint, the color tables of the profile now follow the white you set. Warm colors no longer keep a
  yellow or orange tint when you cool a picture down. Edits you already saved stay as they are.

- **Saturation keeps colors truer.** Strong colors no longer turn too bright or drift to a neighboring hue when you raise
  *Saturation*: a yellow wall stays yellow, and a blue sky stays deep. Lowering it is more even, too. This applies to RAW
  files, JPEG and other finished pictures, and also to masks. Edits you already saved stay as they are, and film negatives
  work as before.

- **The *Structure* slider works on surfaces instead of grain.** Raising it brings out stone, bark and foliage and lifts
  the noise far less. Lowering it softens them without blurring the finest lines. The picture fitted to the window
  now shows the effect as strong as the export does. Edits you already saved stay as they are.

- **Blown-out skies stay bright when you raise the exposure and lower the highlights.** On RAW files, such areas turned
  into an even light grey; now they stay closer to white. This applies to new edits, and edits you already saved keep
  their look.

- **FerrumPix stays responsive while you mark many pictures.** Stars, labels, picks, favorites and keywords on a large
  selection are now written in the background, and the status bar shows the progress. You can keep scrolling and
  browsing. Anything that needs the same files waits its turn, and closing FerrumPix waits until everything is written.
  When a drive stops answering, you can keep waiting or quit anyway.

- **New look *Heat Lightning*.** In the filter tool, it brings out clouds and distant hills for a dramatic sky.

- **Filters remember their strength.** Set the strength of a filter in the editor, and the filter starts with it the next
  time, also on other pictures and after a restart. The previews, *Apply adjustments* and the export start with it, too.
  Double-click the slider to go back to the default. Filters now start at 75 % instead of half strength; *B&W* and
  *Sepia* still start at full strength. Edits you already saved stay as they are.

- **Portrait pictures get the full size you set.** When you resize or export with a width and a height, the box now turns
  with the picture: with Full-HD, a portrait comes out up to 1080 x 1920 instead of only 1080 pixels high. Turn off
  *Rotate box to match the image* to fit every picture into the box exactly as entered.

### Fixes

- **Keep and reject in the viewer always mark RAW and JPEG together.** With stacking turned on, the context menu and the
  info panel only marked the file you were looking at, unlike the rating bar in fullscreen.

- **Rejected pictures leave the viewer right away.** With rejected pictures hidden in the gallery, a picture you rejected in
  the viewer came back when you paged on. Now it stays only until you move on, and it returns to its place if you take the
  mark off before that.

- **A location you correct or delete stays that way.** On RAW files, DNG, HEIC, AVIF, JPEG XL, TIFF, PSD and .fpx with a
  location of their own, the old one came back. Exports now carry the corrected location, and a deleted one no longer ends up in
  them. If a deleted location came back earlier, delete it once more. The original file is not changed and still contains
  its location. In JPEG, PNG and WebP the location is changed in the file itself: deleting also removes the place names,
  and after a correction the old location is left nowhere in the file or in exports. A write-protected file keeps its
  location and is not counted as changed. JPEGs you corrected with an earlier version still contain the old location until you
  set or delete it again. There is one exception: if FerrumPix also reads data from other photo programs, a location you
  delete from a JPEG, PNG or WebP can come back, also in exports, as long as their sidecar file or your Lightroom catalog
  still contains one.

- **Edits from Lightroom arrive with the right brightness.** RAW files that carry their own brightness setting, such as
  Fujifilm with DR200 or DR400, Canon with Highlight Tone Priority and some DNGs, came out too dark or too bright when
  FerrumPix took over their edit from a Lightroom sidecar file or catalog. Edits already taken over stay as they are.

- **Phone photos no longer get the correction of another lens.** RAW photos from some phones, such as the telephoto camera
  of the iPhone 16 Pro Max, came out with corners far too bright. Edits you have already saved keep their look; reset the
  picture to get the corrected version.

- **Auto corrects a color cast on RAW files instead of making it stronger.** Pictures with a green cast came out even
  greener, and those with a magenta cast even more magenta. Edits you have already saved keep their look; use Auto again to
  get the corrected tint.

- **Auto keeps foliage and grass green.** It took a lot of foliage for a green cast, which made the green dull and gray
  areas pinkish.

- **The *Tint* slider goes the right way for JPEG, PNG and TIFF.** Moving it to the right made these pictures and inserted
  image layers greener, although the slider shows magenta there. Now right is magenta and left is green, as with RAW
  files. Built-in looks and XMP presets that use *Tint* therefore look different when you apply them to such a picture.
  Edits you have already saved keep their look; only the number on the slider changes its sign.

- **HDR pictures in HEIC, AVIF and JPEG XL no longer look flat and grey.** Files with an HDR curve (PQ or HLG) now show
  natural brightness and colors in the gallery, viewer, editor and exports. Pictures you have already edited keep their
  look; *Reset all edits* in the editor switches them over.

- **Uploading to Immich servers older than version 3 works.** The server refused every upload. Updating an existing photo
  works from Immich 2.2 on and keeps everything you entered there, including a changed location and date. On older
  servers, FerrumPix says so before it changes anything.

- **Updating a photo on Immich never loses the original silently.** The original goes to the trash only after the new
  photo is confirmed to have its description, rating and tags. If a step fails, for example because the API key lacks a
  permission, the original stays and FerrumPix tells you, also when you edit several photos at once. Archived photos stay
  archived.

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

- **A removed color label or pick no longer returns from an XMP sidecar file.** Some programs write them in a second
  notation or in a field of their own. FerrumPix left those in place when you removed the label or pick, and it came back.
  The fields of other programs stay unchanged. If another program assigns a different value, it counts again.

- **RAW files keep the stars, label and pick from their sidecar file.** If you rated, labeled or edited a RAW or PSD file
  before FerrumPix had read its XMP sidecar file, the other details in there no longer showed up. This applies to files you
  rate, label or edit from now on.

- **Setting stars, a label or a pick no longer deletes the other details.** On a picture FerrumPix had not read yet, one
  such change could clear the rest in its sidecar file: stars removed the pick, a label reset the stars, and RAW files
  also lost the favorite and the keywords. The same happened when you edited, rotated or titled such a RAW file. Now only
  what you change is changed, and everything else also appears in FerrumPix.

- **A label text from another program stays in the file.** If a picture or its XMP sidecar file carried a label that is
  not one of the known colors, such as a customer name, changing the stars, the pick or the keywords could delete it. Now
  it stays until you set or remove a color label yourself.

- **Keywords reach programs that work with keyword hierarchies.** darktable, for example, did not see a keyword you
  added in FerrumPix once its sidecar file carried a hierarchy. Now your keywords are written there too, with their
  place in your keyword order (*Animals > Dogs*), in sidecar files and picture files. Entries of other programs stay.

- **Synchronizing marks with Nextcloud works with Memories.** If your server uses the Memories app, *Synchronise now*
  skipped every picture and wrote nothing. Now stars, labels and keywords reach the sidecar files on the server,
  also when you remove them.

- **A color label or pick you set while a folder is being read stays.** On pictures FerrumPix had not read yet, the
  value from the file could replace the one you had just set.

- **Marks set right after moving a picture stay with it.** Stars, labels, picks, favorites and keywords could end up at
  the old place and were missing on the picture.

- **Moving pictures while a folder is still being read leaves nothing behind.** A moved picture could stay in the catalog
  at its old place as well, although no file was there any more.

- **Renaming while a folder is still being read keeps every picture's own details.** When pictures swapped or passed on
  their names in a batch, one could take over the camera, capture time, stars and keywords of another.

- **A title that could not be saved for a RAW or PSD file leaves no trace.** If the file with your edits could not be
  written, the new title or description was already in the XMP sidecar file. Now that file gets its old content back.

- **Changes by other programs survive a failed save.** If a JPEG, PNG or WebP could not be written, FerrumPix put the
  old XMP sidecar file back, even when another program had changed it in the meantime. That change now stays.

- **HDR pictures in JPEG XL are recognized on older Linux systems too.** With an older version of the system's
  JPEG XL library, such files looked flat and could be replaced by an SDR version.

- **Moved keywords are updated in your files.** When you move a keyword in your keyword order, a file still carrying the
  old place gets the new one the next time its keywords are written. Places set by other programs stay.

- **Stars and flags in sidecar files with several sections.** Changing the stars or the flag could leave the old value in
  another section of the file, so other programs might show it instead of the new one. Now only the new value remains.

- **Keywords in sidecar files with several sections.** Some programs spread the keywords of a sidecar file over several
  sections or store a single one in a short form. FerrumPix now reads all of them, writes each keyword once, and a
  removed keyword no longer stays behind in the file.

- **darktable's internal keywords stay out of your keyword list.** Its sidecar files also carry entries such as
  *darktable*, *format* and *cr2*, which FerrumPix took over as your own keywords. New pictures no longer bring them in,
  and they stay in the file for darktable. Keywords already in your catalog are not touched.

- **A title or description you cleared stays empty.** Next to files FerrumPix does not write into, such as RAW, HEIC and
  TIFF, the value from the file came back at once. Now the field stays empty, also in the search and in exported files,
  until you or another program enters something new. The picture file itself is not changed.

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

- **Nothing overlaps in a narrow viewer window.** In small windows the zoom slider covered the picture number in the
  footer. In the comparison the color labels covered the rating stars, with the info sidebar open even in larger windows.
  Now the zoom slider moves aside, long texts in the footer are shortened, and the color labels get their own line.

- **ENTER no longer deletes for good by accident.** When something would be gone for good, ENTER only confirms after you
  have selected the button for it. This covers deleting without the trash, deleting permanently on Immich and Nextcloud,
  emptying the trash of a server and deleting a variant. Moving to the trash is still confirmed with ENTER.

- **ENTER presses the button you selected.** In dialogs, ENTER always carried out the main action, even with another
  button selected: *Skip* still overwrote the file, *Don't save* saved, and *Cancel* confirmed. Without a selected
  button, ENTER confirms as before.

- **Holding ENTER answers only one dialog.** Keeping the key pressed on *Skip* skipped the first file and overwrote the
  next ones. Now every new dialog waits until you press ENTER again.

- **ENTER in the name field renames.** When a file already exists and you typed a new name, ENTER overwrote the existing
  file. Now it does the same as *Rename*. An empty name no longer skips the file, *Rename* waits until you enter one.

- **An unreadable XMP file is reported.** When a rating, label, mark or keyword could not be written to a damaged XMP
  file, FerrumPix left the file alone but said nothing. Now a message names the picture, or the number of pictures. This
  includes AI keywords and the names of people.

- **Nextcloud: writing the catalog to XMP keeps other keywords.** Keywords that another program had put into the XMP file
  on the server were lost. Now only the keywords from FerrumPix change, and an unreadable XMP file is counted in the
  message at the end.

- **Links from map services give the place itself.** When you paste a link under *Set location*, FerrumPix now takes the
  marked place instead of the center of the map shown. Links with encoded characters such as `%2C` are understood too.

- **Similar pictures leaves out merged results.** A finished HDR, focus stack or RAW panorama no longer appears in a
  group next to the shots it was made from.

- **Intel Macs no longer offer AI models they cannot run.** The setup assistant leaves them out, and grayed-out buttons
  say that models do not run on this device instead of asking for a missing file. *Name where photos were taken* works
  there now, and *Models* in the settings lists only the place table.

- **A logo with its own color profile keeps its colors as a watermark.** A logo saved in Adobe RGB, Display P3 or another
  color space came out too pale or shifted, on screen and in the exported file. The same goes for picture layers in
  older projects that still point to such a file.

- **ENTER no longer throws away an unsaved result by accident.** Discarding an unsaved HDR, focus stack or panorama now
  needs the button itself: ENTER only confirms after you have selected it. The same goes for removing faces, people and
  AI keywords, taking folders out of the catalog, deleting server albums and users, revoking a shared link, and for
  every question on the mobile page, such as deleting pictures.

- **Closing FerrumPix no longer cuts off a running batch without asking.** While pictures are still being exported or edited
  in a batch, FerrumPix asks first. *Keep going* leaves the batch running, even if it is waiting for your answer about an
  existing file. Dismissing another batch dialog, or an import, a search for similar pictures or a merge that ends
  meanwhile, no longer takes away the X that cancels the running batch.

- **Closing FerrumPix during an import asks too.** If you quit anyway, the file being copied is cleaned up, and the pictures
  already imported are listed under *Last import*. Importing again continues with the rest.

- **Quitting on the Mac asks before unsaved work is lost.** *Quit* in the application menu and in the Dock closed FerrumPix
  without a question, even with unsaved edits. Now it asks just like closing the window.

- **Closing FerrumPix while files are being moved no longer loses ratings and people.** A picture could arrive in its new
  folder while its stars, labels, keywords and people stayed behind. Now FerrumPix asks first and finishes the file in
  progress with everything that belongs to it. The remaining files stay where they are.

- **Downloading server pictures into a folder never leaves half a file behind.** Dragging or pasting pictures from Immich or
  Nextcloud into a folder now shows each file only once it is complete, even if FerrumPix is closed in between.

- **Uploading to an Immich album adds each picture right away.** Before, the album was filled only after the last upload, so
  closing FerrumPix in between left the pictures on the server but not in the album.

- **An interrupted backup cleans up after itself.** Closing FerrumPix during a backup could leave a copy of the catalog in the
  temporary folder and half a ZIP file next to the target. Both are now removed, at the latest on the next start.

- **Restoring a backup never starts before your current data is saved.** If FerrumPix ended while it was preparing a restore, the
  next start could replace the catalog and settings although the backup of your current data was not finished yet. Now
  nothing is replaced in that case; just start the restore again.

- **Pictures missing from an Immich album are reported.** If a picture reaches Immich but cannot be added to the album,
  FerrumPix now tells you how many pictures are affected.

- **Writing marks to Nextcloud with Memories no longer loads your pictures.** The first run used to download every
  original and silently left out the ones that failed. Now it transfers only the XMP files. Whatever cannot be written is
  counted in the final message and tried again in the next run.

- **XMP presets with open automatic values.** A slider for which a preset contains only a placeholder instead of a value
  now stays as it is instead of jumping to its limit. This also applies to the sliders of masks.

- **Shortcuts work again right after choosing from a list in the editor.** After you pick a font, a blend mode or another
  entry from a list in the editing panel or the layers panel, the keyboard goes back to the picture, or to the text you
  are writing. Before, the next letter picked a different entry and SPACE opened the list again.

- **Placeholders in the rename dialog are added at the end.** Clicking a placeholder without first clicking into the name
  field put it at the start of the name. If you have placed the cursor yourself, the placeholder still goes there.

- **Move whole folders to another drive.** Cutting and pasting a folder or dragging it to another drive failed with an error.
  Now it moves with everything in it, including ratings, keywords, people and edits. The status bar shows the progress, and
  you can stop at any time. The old folder is removed only after everything has arrived.
