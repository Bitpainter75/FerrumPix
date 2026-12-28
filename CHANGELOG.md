## Unreleased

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

### Fixes

- **The gradient mask shows the right controls.** The *Aspect* slider was missing after switching to the radial gradient
  and could stay visible on other tools. After undo and redo, the sliders and the list of components also match the mask
  again.

## 1.0.7

### Changes

- **Set the location with a pin on the map.** The "Set location" dialog now shows a map: click to set the pin, drag it
  to move it. Typing coordinates or a place name moves the pin as well. If the map is off, you can turn it on right in
  the dialog.
- **No more pause at the first slider.** The first time you moved a light or color slider after starting FerrumPix on
  Linux, the picture could freeze for about a second when the graphics card was in use. The preparation for this now
  runs in the background.
- **Sliders react sooner.** The picture now follows from the first movement of a slider instead of after a short pause.
- **Smoother dragging with the graphics card on Linux.** Most light and color sliders now move the
  picture with far less work between two steps, also when structure, the median noise reduction or grain is set,
  and with haze if the graphics card is enabled for image editing. With midtones set, white balance,
  exposure and saturation still take a little longer. The window no longer waits for the graphics card while you drag.
- **Haze is faster while you drag.** This also applies to sharpness, grain and vignette when haze is already set.
- **Faster blend modes.** Objects and groups with Linear burn, Vivid light, Linear light, Pin light, Hard mix,
  Subtract, Divide, Lighter color or Darker color are now drawn much faster. Saving with 16 bits per channel is also
  faster with all blend modes. The picture stays the same.
- **Objects are drawn faster.** Text, shapes, image layers and groups take less time to appear, and so does saving a
  picture that contains them. Very small differences in single pixels are possible.
- **RAW files open faster in the editor.** A RAW file selected in the gallery is now prepared sooner and completely,
  as long as enough memory is free. If you wait a few seconds before opening it, it appears almost at once. Opening
  a file without this preparation is also a little faster.
- **AI functions check the free memory of the graphics card first.** If other programs are using it, FerrumPix frees
  its own unused models, then works in smaller steps where the result stays the same, and only then switches to the
  processor. Once there is enough memory again, the card is used again without a restart.
- **AI functions free their memory when they are done.** When removing objects, denoising, enlarging, finding keywords,
  selecting objects or estimating depth runs on the processor, the working memory is now released afterwards instead
  of staying occupied until you close FerrumPix. The result stays the same.
- **Faster focus stacks with AI denoising.** While the noise is being removed from one RAW file, the next one is already
  being read, as long as enough memory is free. Removing the noise on the graphics card also takes a little less time,
  in the editor and in batches too. The result stays the same.
- **Faster focus stacks from RAW files without the graphics card.** While the processor merges one shot, the next RAW
  file is already being read, as long as enough memory is free. The result stays the same.
- **Focus stacks with AI denoising can also be merged on the graphics card.** Merging also needs less memory there
  than before. If the free memory is not enough for both, the processor does the merging, and the message at the end
  says so. Removing ghosts and masks for single shots are still calculated on the processor.
- **Choose what appears on gallery tiles.** Under Settings, Gallery, these can be shown always, only on hover or
  never: stars, heart, quick actions, the delete button, metadata icons and the marks for edited, kept and rejected
  pictures. Your previous settings stay as they were, with one exception: in the photo wall, the mark for edited
  pictures now also follows "Show photo wall icons only on hover". If that is off, it can stay visible there.
  Thanks to nwgat for the idea and the first version.
- **Folder tiles can show a picture.** With "Show thumbnails on folders" under Settings, Gallery, a folder shows its
  first picture instead of only the folder symbol, in the grid, the list and the photo wall. Hidden and rejected
  pictures are left out. The option is off by default. Thanks to nwgat for the idea and the first version.
- **Settings: models come first.** "AI & resources" now starts with the models, followed by extensions, maps and place
  names, people and AI keywords. Maps have moved there, so the other category is now simply called "Connections".
- **See in the editor whether the graphics card is used.** A small card symbol in the footer shows it. It is grayed out
  when the processor does the work. The tooltip names the card or the reason, and a click opens the setting.
- **The graphics card gets another chance.** If it was blocked after crashes or because the driver stopped responding,
  FerrumPix tries it again after an update of FerrumPix or of the graphics driver. On Linux, a few slow frames while
  moving a slider no longer turn off its display on the graphics card for the whole session.

### Fixes

- **Clean exit when the system ends FerrumPix.** When FerrumPix was ended by the system, for example with `kill`,
  settings changed in the last moments and the last opened folder could be lost. They are now saved first.
  Unsaved edits to a picture are not saved this way.
- **ENTER no longer gets past a grayed-out button.** If a dialog cannot be confirmed yet, for example because
  "Set location" has not recognized a location or the import has no valid target, ENTER now leaves it open with your
  input. Before, it closed, and an import could start without the backup that was turned on.
- **HDR keeps the detail in bright windows.** In RAW files, very dark shots taken by hand often could not be aligned,
  and windows in a dark room then stayed white. FerrumPix now aligns many of these shots, and no longer misjudges their
  brightness if it does not succeed. The message at the end names the shots concerned. Dark shots from a slightly
  turned camera now fit too. HDR from finished pictures now keeps far more detail in windows, lamps and flames when
  one of the shots still shows it.
- **HDR and focus stacking try failed shots again.** A shot that could not be aligned stayed that way when you merged the
  series again, for example after turning on AI denoising or opening a saved result. It is now aligned anew. Shots you
  moved by hand stay where you put them.
- **16 bits per channel with all blend modes.** With Hard mix, Lighter color, Darker color, Color burn, Color dodge,
  Vivid light, Divide or Saturation, a picture was often saved with only 8 bits although 16 were chosen. PNG, PSD and
  collages now get the 16 bits.
- **Preset strength keeps the colors of the preset.** Below or above 100, the strength slider could give RAW files a
  strong wrong color cast when the preset sets a white balance, and presets with color grading could tint any picture in
  the wrong color. Both now change evenly between the picture and the preset.

