## Unreleased

### Changes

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
  starting brightness of the Nikon D300, D300S, D700, D800 and D90 and the Sony A7 II, A7R,
  A7R IV and RX100 II has been measured again with this in mind; normal photos from the D700,
  D90 and A7R had been set too dark because of it.

## 0.9.97

### Changes

- **New Midtones slider.** The Light group has a Midtones slider between Highlights and Shadows.
  It brightens or darkens the middle tones while the darkest and brightest parts stay put, and
  each area keeps its texture and colour. It works in masked adjustments as well. Saved edits look
  as before.

- **Faster editing with the graphics card.** With image processing on the graphics card, the
  preview updates faster, and dragging a slider stays smooth with Clarity and with masked
  adjustments. Straightened photos with masked adjustments now update much faster as well. With
  a graphics card, the editor shows pictures up to about 24 megapixels at full size, so sharpening
  and noise reduction look as they will in the export.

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

- **Lifted shadows without coloured speckles.** Raising Shadows or Blacks, lowering Contrast or
  lifting the black point of the curve no longer turns colour noise in dark areas into coloured
  speckles, and dark pixels no longer jump in brightness next to their neighbours. Dark areas keep
  the colour of their surroundings. This applies to new edits; saved edits look as before.

- **Cleaner fine edges in lifted shadows.** Fine edges in strongly raised shadows no longer get a
  thin dark outline. This applies to new edits; saved edits look as before.

- **Steady sharpening while you adjust tones.** Sharpening no longer weakens or strengthens across
  the whole picture when you move the tone sliders, the curve, Clarity or noise reduction, and it
  no longer switches its noise protection off on some brightly exposed photos. This applies to raw
  files without an edit and new edits; saved edits look as before.

- **Raw files open faster in the editor.** A raw photo that stays selected in the gallery is now
  developed in the background, so the editor opens it sooner, the same way the viewer already
  does. It gives way to any other work and can be switched off under Settings, RAW development.
  The first opening of the editor in a session no longer waits for the editor to be built before
  developing starts.

- **No crash when closing during raw development.** If a raw photo was still being developed in
  the background when FerrumPix closed, for example right after selecting it in the gallery or
  while the viewer prepared the next pictures, FerrumPix could crash on its way out. It now stops
  that work cleanly before it quits.

- **Less memory in long sessions with many raw files.** Developing raw photos one after another
  over a long session no longer makes FerrumPix hold on to more and more memory.

- **Inverting an object selection sticks.** Inverting a selection made with the object tool no
  longer jumps back when earlier clicks were still being processed, and the inversion survives
  later changes to the selection, such as the grain or edge sliders or adding another object.

- **A broken rating no longer hides keywords.** If an XMP sidecar file carried a rating that is not
  a real number, FerrumPix ignored the whole file, including its keywords, colour label and flag.
  Now only the rating is skipped.

- **Lens correction for more cameras.** The Nikon Z70, the Fujifilm X-T6 and the Leica Q3 43
  Monochrom are now recognised, and the Canon EF 17-40mm f/4L USM also gets its colour fringes and
  dark corners corrected.

- **Damaged raw files are checked more carefully.** Broken Canon CR3, Nikon HE and lossy
  compressed DNG files are now rejected cleanly when they are opened. Some lossy compressed DNG
  files also open with the right tones, where a tone curve meant for a smaller version of the
  picture used to be applied to the full one.

