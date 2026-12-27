## Unreleased

### Changes

- **No more pause at the first slider.** The first time you moved a light or color slider after starting FerrumPix on
  Linux, the picture could freeze for about a second when the graphics card was in use. The preparation for this now
  runs in the background.
- **AI functions check the free memory of the graphics card first.** If other programs are using it, FerrumPix frees
  its own unused models, then works in smaller steps where the result stays the same, and only then switches to the
  processor. Once there is enough memory again, the card is used again without a restart.
- **Faster focus stacks with AI denoising.** While the noise is being removed from one RAW file, the next one is already
  being read, as long as enough memory is free. Removing the noise on the graphics card also takes a little less time,
  in the editor and in batches too. The result stays the same.
- **Focus stacks with AI denoising can also be merged on the graphics card.** Merging also needs less memory there
  than before. If the free memory is not enough for both, the processor does the merging, and the message at the end
  says so. Removing ghosts and masks for single shots are still calculated on the processor.
- **Choose what appears on gallery tiles.** Under Settings, Gallery, these can be shown always, only on hover or
  never: stars, heart, quick actions, the delete button, metadata icons and the marks for edited, kept and rejected
  pictures. Your previous settings stay as they were, with one exception: in the photo wall, the mark for edited
  pictures now also follows "Show photo wall icons only on hover". If that is off, it can stay visible there.
  Thanks to nwgat for the idea and the first version.
- **Settings: models come first.** "AI & resources" now starts with the models, followed by extensions, maps and place
  names, people and AI keywords. Maps have moved there, so the other category is now simply called "Connections".

### Fixes

- **Clean exit when the system ends FerrumPix.** When FerrumPix was ended by the system, for example with `kill`,
  settings changed in the last moments and the last opened folder could be lost. They are now saved first.
  Unsaved edits to a picture are not saved this way.

## 1.0.6

### Changes

- **Folder tree: new folders show up without a restart.** Clicking or expanding a folder now reads its
  subfolders again, so folders created in another program appear right away. F5 does the same for the open
  folder.
- **Faster focus stacks.** The graphics card now does most of the merging when it is turned on for image editing
  (Windows and Linux) and has enough free memory. With JPEG, PNG and TIFF, the next pictures are also read
  and aligned while the current one is being merged. JPEG and 8-bit PNG files are read faster, now also those
  with an embedded color profile. Merging such pictures to HDR or a panorama starts sooner as well.
- **Choose the graphics card on Windows too.** On computers with several graphics cards, "Graphics card in use" now
  also applies to image editing and focus stacks on Windows, as it already did on Linux. "Automatic" takes the
  dedicated card instead of the one built into the processor. It takes effect after a restart.
- **See which graphics card was detected.** The settings and the setup assistant always show the card, even if there
  is only one, or say that none was found.
- **Focus stacks say where they were calculated.** The message at the end names the graphics card or the processor. If it
  was the processor although the graphics card is turned on, it also gives the reason.
- **Faster HDR and panoramas.** The final panorama reuses the work already done for its preview, and changing the
  projection updates the preview sooner. HDR merging takes less time as well.
- **Faster merging with AI denoising.** Focus stacks, HDR, panoramas and the conversion to linear DNG take less time
  when noise is removed with AI. Focus stacks gain the most, as long as enough memory is free.
- **Printing several copies.** A picture printed more than once is now developed only once, also across several
  pages. This saves the most time with RAW files.
- **Thumbnails stay when you leave a folder.** Going back to a folder shows them right away, and opening
  folders on network drives needs far fewer file requests. The footer now counts only thumbnails that are
  being created, not finished ones that are just being loaded.
- **Lightroom catalog.** Point colors saved by Lightroom Classic 13.3 and later are imported, and RAW and PSD
  photos rotated or flipped in Lightroom arrive that way.
- **Renaming says why it is not allowed.** On other drives, FerrumPix renames files only if you allow it in the
  settings. Until now nothing happened when you tried. A message now gives the reason and names the setting.
- **Immich and Nextcloud: clearer connection errors.** If "Test connection" fails, the message now gives the reason,
  such as an untrusted or expired certificate, a wrong server name or port, or a rejected API key, and in most cases
  what you can check. Gallery, viewer and editor show the same reasons if the connection is lost later.
- **Fujifilm star ratings.** Stars given in the camera are read from more RAF files, both from older models
  and from newer ones such as the X-T5 and X-S10, where they were missing until now. New JPEG files from these
  newer cameras bring their stars along too.

### Fixes

- **Black result from JPEG and PNG.** Merging finished pictures to HDR, a focus stack or a panorama failed or
  came out black, often with a note about uncertain alignment, when the files carried a very common sRGB color
  profile. They are now read correctly.
- **Ratings and keywords in picture files.** If a file could not be written because a network drive was briefly
  unavailable or another program was using it, FerrumPix now tries again up to three times within a few minutes.
  A rating and a keyword given shortly after each other can no longer overwrite one another in the file.
  The same goes for a rating, keyword or location written while an edited picture is being saved over the original.
- **Colors of merged pictures and linear DNGs.** For the Canon EOS R6 Mark II, R5 Mark II and M50 Mark II, several
  other Canon models (Rebel, for example), many Hasselblads and a few older Sony cameras, focus stacks, HDR, panoramas
  and linear DNGs opened with slightly different colors than the single shot. They match now.
- **Offline folders.** The tile of a folder just removed from the offline list could stay visible.
- **macOS: pictures on external drives and in iCloud Drive.** FerrumPix treated these places as hidden folders
  and kept their pictures out of the catalog. They were missing on the map, and ratings, favorites and
  keywords given there could get lost. Both work now.
- **macOS: saving to iCloud Drive.** iCloud Drive could mark a freshly saved or imported picture as hidden, so
  that Finder did not show it. FerrumPix no longer uses the kind of temporary file names
  that trigger this.
- **macOS: moving to the trash.** Deleting a picture could report that the trash is not available and only offer to
  delete it permanently.
- **Merging with AI denoising: single noisy shots.** If a thumbnail or another photo was opened in the background
  at the wrong moment, one shot could be merged without noise reduction.
- **Focus stack: nearly black areas.** Next to bright details, tiny rounding errors could decide which shot was
  used in nearly black areas. The choice there is now stable.
- **Map after opening a folder.** With only a few new pictures the map could stay empty until you switched
  the view.
- **Missing camera data.** When a camera or program had written invalid characters into the XMP data, lens, time
  zone and technical details of the picture were missing. They are read now.
- **SVG files.** FerrumPix shows only what is inside the file itself and no longer loads images, styles or
  fonts from the internet or from other files.
- **Smooth brush strokes.** Fine brush work at high zoom no longer turns angular, and fast strokes keep their
  curves when the computer is busy (Windows and Linux). This applies to brush, eraser, mask brush, lasso, repair,
  clone stamp, smudge and liquify, and to mask brush, eraser and lasso when merging HDR shots and focus stacks.
- **Faulty results from the graphics card.** Some graphics drivers can return unusable values from AI models.
  FerrumPix now notices this and lets the processor take over. This applies to AI denoising, upscaling, removing
  objects, object selection, depth maps and comparing faces. Before, noise, black areas or many wrong new people
  could be left behind without a message. Named people are still recognized if one of their faces is affected.
- **Imported retouching stays.** Spot removal taken over from an XMP file or a Lightroom catalog was missing in the
  editor and was lost when you saved. The editor now offers to apply it when you open the picture, and it stays part
  of the saved edits.
- **Chosen graphics card is kept.** If the chosen card was not connected, trying another one in the model download
  dialog and then canceling could reset the choice to "Automatic".
- **Upscaling that fails is reported.** If a picture could not be enlarged with an AI model during export or in
  another batch action, it was saved in its original size without a message. New files are still saved, and
  FerrumPix tells you which ones were not enlarged. When overwriting, the original and its edits now stay
  untouched, and you see which pictures were not changed. The editor also tells you when saved edits were applied
  without the upscaling, and asks before the smaller picture replaces the original.
- **Gradient masks.** A slightly shaky click no longer leaves an empty gradient mask and layer behind. A new
  gradient starts after a short drag, at any zoom level and picture size.

