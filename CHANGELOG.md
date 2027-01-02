## Unreleased

### Changes

- **Manage watermarks without opening a picture.** *Adjustments > Manage watermarks* in the context menu lets you create,
  edit, rename, duplicate and delete your watermark templates, with the same controls as in the editor and a large preview
  in which you can move, resize and rotate the watermark.

- **Shooting data in the title bar.** The viewer and the editor can show the camera, lens, focal length, aperture,
  exposure time, ISO and exposure compensation after the file name. Choose what you want to see in the settings under
  *Title bar*. Nothing is ticked at first.

- **A panorama tells you when you zoomed in between.** If the pictures of a panorama have different focal lengths, a note
  next to the result says so, because the panorama can turn out crooked. Untick the picture that differs, and the note
  goes away.

- **Reject pictures with X in the viewer too.** X now marks the picture you are looking at as rejected, also in fullscreen,
  and pressing it again takes the mark back. In the comparison it applies to the active picture.

- **Pasted adjustments go into the selected object.** When you paste copied adjustments or apply a saved one while objects
  are selected, they change these objects instead of the picture, as a preset does. Crop, geometry, frame, camera profile
  and lens correction are left out. Without a selected object, everything works as before.

- **Duplicating and copying takes all selected layers.** CTRL+D, CTRL+C and CTRL+V now cover every selected object, mask
  and selection layer, and whole groups with their opacity and mask. *Discard adjustments* applies to all selected objects.

### Fixes

- **Zooming large pictures is smooth.** Pictures from about 24 megapixels on stuttered while you zoomed, because they were
  sent to the graphics card again and again.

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

- **The dashed ring of the clone stamp disappears with the tool.** It stayed on the picture after you switched to another
  tool, and even came back in the editor with the next picture. The source point now belongs to its picture only.

- **Holding a rating key counts once.** Keeping X, a star, color label or favorite key pressed a little too long switched
  the mark on and off several times. Now it is set once, and only pressing the key again takes it back.

- **Keys in fullscreen only reach what you see.** In HDR, focus stacking, panorama, the settings and the people view, some
  keys still worked on the picture last shown in the viewer: DEL could delete it, F2 rename it, and the rating keys changed it. Now every
  view uses its own keys in fullscreen too, and ESC or F11 only leaves fullscreen.

- **Keys stay in the open dialog.** With a dialog open, the arrow keys, DEL and other shortcuts still worked on the pictures
  behind it. Now they only reach the dialog, and ESC also closes the dialogs for a new picture,
  for collages and for managing keywords.

- **Typing in the info sidebar of the viewer stays in the field.** DEL and F2 in the keyword or name field deleted or
  renamed the picture, and ESC closed the viewer. Now they work on the text, and ESC leaves the field first.

- **Holding DEL deletes only once.** If you have turned off the question before deleting, keeping the key pressed in the
  gallery or the viewer deleted one picture after the other. Now every press deletes once.

- **ESC ends marking a face first.** While you were marking a face by hand in the viewer, ESC closed the viewer. Now it only
  stops the marking, as the hint says, and the next press works as usual.

- **ESC clears the search in the settings first.** It closed the settings right away. Now the first press clears the search
  and the next one closes the settings.

- **Number fields in the print dialog accept all keys.** BACKSPACE, DEL and the arrow keys did nothing there. They now work
  in the fields and lists of the dialog, and TAB moves from one to the next.

- **DEL and F2 no longer pick a folder by themselves.** With nothing selected in the gallery, both keys offered the open
  folder, or even the one opened before. Now they only apply to a folder right after you click it in the folder tree or
  go to it with the arrow keys there. Folders selected in the gallery can be deleted and renamed as before.

- **The map only works with pictures you can see.** Pictures selected in the gallery stayed selected on the map, so DEL, X
  and the rating keys changed them out of sight. Now switching to the map or closing its filmstrip clears the selection,
  and only pictures in the filmstrip can be selected there. Coming back, the grid is scrolled to where you left it.

- **No shortcuts behind the loading display.** While it was shown, for example during a longer batch, keys still worked on
  the pictures behind it. Now they do nothing until it is gone; ESC still cancels where the display offers it.

- **Blurring keeps transparent areas transparent.** The blur tool made half-transparent areas more solid with every stroke,
  and the edges of cut-out subjects grew outward. Now the edge just gets softer, and on a layer with locked transparency
  the shape stays the same. Pictures without transparency look the same as before.

- **The computer stays awake during longer work.** While the import copies your pictures, and while HDR, focus stacking and
  panorama calculate or save, the computer no longer goes to sleep by itself. The screen may still turn off.

- **External drives on macOS are back in the folder tree.** The *Volumes* folder was missing under *Root*, so pictures on an
  external drive could not be reached there.

- **A stacked RAW and JPEG stay together.** When a RAW and its JPEG are stacked, a keyword you set in the viewer now goes to
  both files, deleting in the viewer deletes both and lists them first, and renaming one picture or many gives both the same
  new name. If the name is taken for one of them, nothing is renamed. Setting or deleting the location, the capture date,
  title and description, copyright and *Remove metadata* apply to both as well, so the hidden JPEG no longer keeps its
  location. Renaming and deleting in the editor take both files too. When a stack is expanded, every action applies to the
  file you chose.

- **Renaming in the editor keeps your work.** The picture no longer disappears from the editor after renaming, and objects you
  have not saved yet stay intact.

- **Prints and collages follow the gallery.** The pictures now appear in the order you see in the gallery, no matter in which
  order you clicked them.

- **The editor no longer interrupts you with a server picture.** When you opened a picture from Immich or Nextcloud in the
  editor and went somewhere else while it was still loading, the editor pulled you back. Now you stay where you are.

- **iCloud Drive and other cloud folders are in the folder tree on macOS.** They are right below your personal folder when they are
  set up on the Mac. macOS hides the folder they are in, so they were missing.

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

- **Numbers follow the order in the gallery.** When you picked pictures one by one and renamed or exported them with a
  counter, they were numbered in the order of your clicks. Now the numbers follow the order you see in the gallery.

- **The opened picture stays selected in the gallery.** When you opened a picture while
  the gallery was still loading another folder, the selection sometimes disappeared right after the new folder had loaded.

- **A new layer mask stays on its layer.** When you added a mask to a selected object or group while one of the adjustment
  tools was open, the mask was lost. Now it sits on the object or group, whichever tool you are using,
  and the sliders keep working on that object or group instead of the whole picture.

- **Deleting several objects works in the adjustment tools too.** When you selected several objects or a group while one
  of the adjustment tools was open, *Delete objects* only removed the selection. Now the objects are gone.

- **Objects in a group keep their own adjustments.** Opening an adjustment tool with a group or several selected objects
  gave all of them the same values. Now each keeps its own until you move a slider.

- **Editing a group mask leaves the group selected.** When you opened the mask of a group and then switched to an
  adjustment tool, a new correction layer with a second mask appeared. Now the sliders work on the group.

- **DEL removes all selected objects.** With several objects or a group selected, the key removed only one of them.

- **Deleting a group removes its mask too.** The mask of a deleted group stayed in the saved edit without being used.

- **Cancel and reset work for the whole info sidebar.** In the settings, *Cancel* and *Reset to defaults* left the
  entries and sections you had ticked for the info sidebar and the two histogram switches as they were. Both now
  put them back.

- **Ungrouping keeps the mask of the group.** The mask disappeared with the group, and everything it had hidden came back.
  It now moves to the layers that were in the group. A layer that already has a mask keeps both, combined into one. Where
  layers overlap and the mask is only partly opaque, the picture can look slightly different there.

- **The mask of a copy moves with the copy.** When you duplicated or pasted an object or a group, the copy was placed a
  little to the side, but its mask stayed in the old place. Now it covers the same part of the copy as of the original.

- **Copies are always placed the same way.** A single duplicated or pasted object was moved by a fixed distance, far too much
  in a small picture and hardly visible in a large one. It now moves by 2 % of the picture size, like several objects, and
  always to the lower right, also when the picture is rotated, mirrored or straightened.

- **Undo leaves no empty correction layer behind.** When you switched from a selection or mask to an adjustment tool, a
  layer appeared, and CTRL+Z left it there empty or even added one. Now only the selection is left, and the layer comes back with
  redo or the next slider you move.

- **An open layer mask no longer turns into a correction layer.** When you deselected the layer or group while its mask was
  open and then switched to an adjustment tool, a correction layer with a second mask appeared. Now the mask is closed,
  and the sliders work on the picture.

- **DEL closes the open mask of a layer first.** In the mask tool the key deleted the layer together with its mask, and a
  selection stayed on the picture. Now the first press closes the mask and the second deletes the layer, as with a group.

- **Delete objects removes selected correction layers too.** Mask and selection layers that were selected together with
  objects or in a group stayed behind, and with only such layers selected, just one of them or none was deleted.

- **Reset works on every selected object.** Resetting a group of sliders did nothing when the object selected last was
  already at its start values. In all other cases every object also got the remaining values of that one. Now each
  object only loses what you reset.

- **Extension sliders act on a selected layer right away.** Moving a slider of an extension while an object was selected
  did not change the object on the canvas until you left the tool.

- **A slider changes only its own value on several objects.** With several objects or a group selected, moving one slider
  gave all of them every adjustment of the last selected object. Now they all get the value you moved and keep the rest.
  Presets, filters and reset still apply as a whole.

- **The automatic enhancement works on layers.** With a picture layer selected, *Auto* measured the picture behind it, so
  the layer often hardly changed. Now it measures the layer itself, and with several selected each one on its own. All other
  adjustments of the layers stay. *Automatic* in the white balance list works the same way.

- **Painting goes on in the open mask after undo.** After undoing a stroke or a move in a layer mask, the next
  stroke ended up in a new selection next to the mask instead of in the mask, and could even become an extra correction
  layer.

- **Saving no longer evens out selected objects.** With several objects selected, saving, printing or changing any
  property such as the fill color gave all of them the opacity, blend mode, outline blending and visibility of the last
  one. Now only the property you change goes to all of them.

- **Selected correction layers keep their own values.** Selecting two mask or selection layers in an adjustment tool gave
  the second all values of the first, without touching a slider. Now a slider changes only its own value on all of them,
  and reset works on each.

- **Deselected layers are left alone.** After reducing a selection to one object or correction layer, the sliders could
  go on changing the deselected one as well.

- **The sliders stay on the selected layer.** After saving, printing, trimming, grouping, duplicating, reordering or undoing in
  an adjustment tool, the sliders sometimes worked on the picture or on a different layer, although yours was still
  selected. *Auto* is also shown as active only for the picture or layer you used it on.

- **Grouping leaves the objects as they are.** Changing the opacity right after grouping could give one object the position
  and color of another.

- **Painting goes into the mask you just pasted.** When you pasted a mask onto a layer whose mask was open, the next stroke
  went into the old one and was lost. The same happened after undoing the removal of an open mask.

- **Unlocking a group keeps single locks.** Layers you had locked one by one were unlocked together with their group. The lock
  of a group now also covers the groups inside it.

- **Undo steps match what you did.** Dragging the opacity of a group added a step for every move of the slider, and starting
  to rename a layer added one even if you kept the name.

- **Merging layers keeps the look of their groups.** When you merged layers from nested groups, or a group with other layers,
  the opacity and mask of the groups were lost.

- **No selection is left behind after merging or rasterizing.** With the mask of a layer open, merging, rasterizing or
  flattening it left a selection on the picture that limited the next adjustment.

- **Undo after going back to an earlier HDR or focus stacking result leaves its masks alone.** CTRL+Z brought back masks from
  the work you had just left.

- **Opacity applies to all selected mask and selection layers.** With several of them selected, the slider in the layers
  panel changed only one. Now it changes them all, as with objects.

- **Dragging an adjustment layer next to another puts it there.** Dropped next to a layer outside its group, it now leaves
  the group, and dropped next to a layer inside a group, it joins it, as with objects.

- **Forward and backward pass a group as a whole.** A layer next to a group did not move at all. Now it goes past the group
  in one step. Inside a group, a layer stays in its group.

- **The strength of a preset works on layers.** After you applied a preset to an object or a mask layer, the *Strength*
  slider had no effect on it. Now it blends the preset on exactly these layers. While another layer or the picture is
  selected, the slider is hidden.
