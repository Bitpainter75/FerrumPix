## Unreleased

### Changes

- **Numbers in file names sort by value.** IMG_2 now comes before IMG_10, in the gallery, the
  filmstrip and the folder tree.

- **Face names from other programs sit in the right place on rotated photos.** On portrait shots
  the frames taken over from a sidecar file could end up beside the face. Frames that were already
  taken over stay where they are.

- **Raw photos shot in Adobe RGB no longer look pale.** Many cameras note the colour space only in the
  raw file and not in the preview inside it, so gallery, viewer and the "before" picture in the editor
  showed washed-out colours. This works for Canon, Nikon, Pentax and Sony. Thumbnails that already exist
  stay as they are until you clear the thumbnail cache.

- **CTRL turns snapping off while resizing too.** Until now it only worked while moving an object in the
  editor, and resizing needed ALT. Both keys now do the same in both cases.

- **Colour labels and pick flags stored in the picture file are taken over.** So far FerrumPix read
  only the stars and keywords there and looked for label and flag next to the picture. What you set
  yourself always stays. Pictures already in your catalogue get them once the file changes.

- **AI functions no longer wait forever for a graphics card that stopped answering.** After three
  minutes without an answer FerrumPix continues on the processor and stops using the card for AI until
  you check it again in the settings.

- **Colours of the Nikon D5000.** With "Match colors to the camera model" switched on, its RAW files
  now start with values of their own. Photos you already edited stay as they are.

- **Lightroom's preview folders are left out.** The smart previews next to a Lightroom catalogue
  no longer show up as photos of their own in the catalogue, the search and the people view.

- **Sharing the data folder through a sync service works on the second computer.** Some services
  leave out files that start with a dot, and FerrumPix then refused its own folder because it
  "already contains a folder FerrumPix with other files". Start FerrumPix once on the computer
  that already uses the folder, let it sync, then choose it on the other one.

- **Samsung and iPhone raw photos open at the right brightness.** DNG files from Samsung's Expert RAW
  app and Apple ProRAW came out one to two stops too dark and flat. They are now developed like any other
  raw photo. Photos you have already edited keep their look; "Reset all edits" gives them the new one.

- **ALT works over Midtones too.** Hold ALT over the slider and the picture shows which parts it reaches,
  bright where it acts fully and black where it does nothing.

- **Exports from Sony compacts name the lens.** The RX100, RX10, RX1 and ZV-1 series write no lens name
  into their raw files, so exported photos showed none. They now carry one such as "9.4-25.7mm f/1.8-2.8".

- **More lens profiles.** Corrections for the Sigma 85mm F1.4 DG HSM Art and the Pergear 35mm f/1.4 are
  new, and the Canon EF 28mm f/1.8 is now also corrected for vignetting and colour fringes.

- **Live Photos stay together after converting the video.** When the film half was repacked with another
  tool, it still belongs to its photo.

- **AI features return to the graphics card.** When a model once did not fit into graphics memory because
  another program was using it, it kept running on the processor for good. FerrumPix now tries the card
  again after a restart. Models that crashed the graphics driver stay on the processor as before.
