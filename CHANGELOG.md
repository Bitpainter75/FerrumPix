## Unreleased

### Changes

- **No mixed values in JPEGs with split metadata.** Some JPEGs carry their XMP metadata in more
  than one part. FerrumPix used to update only the first part when writing stars, keywords or a
  title into such a file, so the old value stayed next to the new one. These files are now left
  untouched, and the values are kept in the catalogue as before.

- **Searching by capture date works with real dates.** A condition like "Capture date after
  2024-05-01" let every photo from 2024 through, and "after 01.05.2024" almost everything. The date
  is now compared as a date, and a day, a month (2024-05) or a year (2024) means the whole period.

- **Camera and lens filters work together with a search.** When the gallery searched the whole
  catalogue, the camera, lens, focal length and ISO column disappeared from the filter as soon as
  a search term was entered, and a camera chosen before let no photo through. The capture date
  range had the same problem, and so did saved searches and the keyword, person and place
  selections. Search results now carry their capture data, and all filters combine with them as
  they do in a folder.

## 0.9.98

### Changes

- **Camera profiles (.dcp) of your own.** Copy camera profiles into the CameraProfiles folder of
  the data folder, or point the RAW settings to another folder, subfolders included. In the editor
  the profiles of the matching camera appear under Calibration, including their colour tables, and
  switching between them is quick. Without a chosen profile photos develop exactly as before. If a
  profile goes missing or changes, the photo develops with the default and the editor and the batch
  report say so. Copying edits to another camera takes along the profile of the same name.
  A profile that brings its own tone curve can use it with a switch, off by default. A DNG that
  carries its own profile can be developed with it. Profile names in XMP files and presets are
  read and written, so edits arrive with the profile they were made with.

- **Nikon High Efficiency raw files open as a preview.** Raw files in Nikon's High Efficiency
  format (HE and HE*) are no longer developed, because the patent situation for this format is
  unclear. FerrumPix shows the preview the camera stores in the file and explains how to convert
  the photo to DNG for editing.

- **HEIC needs a decoder you install yourself.** Because the patent situation of HEVC is unclear,
  FerrumPix no longer brings its own HEIC decoder. If one is installed on your system, HEIC and
  HEIF photos open as before. Without it, FerrumPix shows the preview stored in the file where
  there is one and tells you how to add a decoder for your system. AVIF still opens out of the box.

- **Blacks reaches deeper and is gentler at small values.** Pulling Blacks down now darkens the
  deepest tones fully instead of stopping short at strong settings, and small moves like -10 no
  longer act too strongly. This applies to new edits; saved edits look as before.

- **Hide the selection outline and mask with CTRL+H.** In the editor, CTRL+H hides the marching
  ants, the red mask overlay and the handles of a gradient, so you can judge your edit inside the
  selection. The selection and the mask stay and keep working. Press CTRL+H again or click the
  note at the bottom to show them; they also come back when you start a new selection or paint
  on the mask.

- **Noise measurement no longer fooled by a blown-out sky.** "Measure strength from the image"
  and the automatic strength when denoising several photos now leave out areas that are blown out
  to pure white or have gone completely black. A noisy bird against an overexposed sky is no longer
  called clean. Photos without such areas get the same result as before.

- **Comparing switches in one step.** Hiding and showing the Light group with its eye button, or
  right-clicking the Exposure or Highlights slider of a raw photo, now goes straight to the final
  picture instead of showing an in-between version first.

- **Film negatives find the film base more reliably.** The film base is now looked for on the
  whole scan, next to the cropped area, and stays the same when you crop, so a tight crop no longer
  gives the picture a colour cast. Light shining past the film, through the sprocket holes or from
  the light table, is no longer taken for the film base. Saved edits look as before.

- **Your Immich API key stays with your server.** If the Immich address you entered forwards to
  another address, FerrumPix no longer follows it, so the key is never sent anywhere else. The
  connection test tells you where the server points to, so you can enter that address instead.

- **Raw photos taken below the base ISO are no longer too bright.** Nikon photos at Lo 0.3 to Lo
  1.0 and Sony photos below the base ISO (ISO 50 on most models) now open darker by the amount
  the camera recorded, shown in the Exposure slider as with Canon's highlight tone priority. The
  same goes for Olympus and OM System cameras at the Low setting, and for Canon photos at ISO
  settings the camera records with less headroom, such as ISO 160 or 320 on many models. The
  starting brightness of the Nikon D300, D300S, D700, D800 and D90 and the Sony A7 II, A7R
  and A7R IV has been measured again with this in mind; normal photos from the D700,
  D90 and A7R had been set too dark because of it.

- **Back to the whole picture in one click.** The target shown at the bottom left of the editor
  can now be clicked. After working on a mask, a click there closes the mask and your adjustments
  apply to the whole picture again.

- **Graphics card on by default.** New installations now process colour and tones on the
  graphics card, which makes editing noticeably faster. A quick check against the
  processor runs the first time; if it fails, FerrumPix simply stays on the processor. Existing
  installations keep their setting, which you can switch under Settings.

- **Sliders respond faster without the graphics card.** When colour and tones are worked out on
  the processor, the picture follows the tone sliders noticeably quicker again, especially with
  the Midtones slider in use. The picture itself looks exactly the same.

- **Clearer "Overwrite file?" dialog.** For a file that is only about to be saved, size and
  dimensions now read "known after saving" instead of a "being calculated" that never went away.
  When pasting or moving, the incoming file shows its real size, date and dimensions again, and
  both cards have their headings back. The suggested new name uses the word for "copy" in your
  language instead of always the German "Kopie", also when duplicating in the gallery.

- **No more dark specks in DNGs from some compact cameras and phones.** Some compact cameras and
  phones mark the sensor's known faulty pixels in the DNG and leave them black. FerrumPix now
  follows that list in the file and fills those pixels in from their neighbours. The same goes for
  drones that list their faulty pixels. Other photos are not affected.

- **Edits from a newer FerrumPix stay whole.** If a photo was edited with a newer version of
  FerrumPix and you rate or edit it with this one, the settings only the newer version knows are
  now kept everywhere in the edit, including masks, layers, objects, lights and crop or rotation
  steps. Before, they could quietly get lost when saving.

- **The colour mixer works more evenly.** Brightening or darkening a colour band no longer jumps
  at medium brightness, touches nearly grey areas less and hits colours closer to Lightroom,
  including the step from aqua to blue. This applies to new edits; saved edits look as before.

- **Graphics cards show their name.** In the settings, the graphics cards for learned models are
  listed by name instead of a number, also on Windows, and graphics built into the processor is
  marked as built in. Where FerrumPix cannot tell, it says so instead of calling it a graphics
  card, and "Automatic" prefers a dedicated card.

- **Add a second range to your selection.** In the gallery, CTRL+SHIFT+click (CMD+SHIFT+click on
  a Mac) adds a range of photos to what you have already selected, instead of replacing it. This
  way you can pick two separate series in one folder. CTRL+SHIFT with the arrow keys, HOME or END
  does the same from the keyboard.

- **Star ratings from Windows Photos are read correctly.** A photo rated with three stars in the
  Windows photo tools could suddenly show five stars in FerrumPix, for example after adding a
  keyword. The rating is now read the right way every time.

- **Ratings and keywords stored in a photo always arrive.** If you opened a photo in the viewer or
  editor before the gallery had read it, the stars, colour label and keywords stored in or next to
  the file were sometimes never taken over. They now are, whichever way the photo was opened first.
  Photos already in the catalogue are not read again; they pick this up the next time the photo or
  its sidecar changes. A rating that was already taken over wrongly stays as it is, so please check
  photos that show five stars unexpectedly.

- **Development and faces from other programs arrive in the viewer too.** A raw file whose
  development another program saved next to it now opens with that development in the viewer,
  even before the gallery has looked at its folder. Named faces, title and location stored by
  other programs are taken over the same way.

- **Choose the new photo folder when restoring.** When you restore a backup on another computer,
  even one with a different operating system, each photo location from the backup now has a
  folder button next to it. Pick where those photos are on this computer, and the catalogue,
  settings, favourites and saved searches follow them there.

