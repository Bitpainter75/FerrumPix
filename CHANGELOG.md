## Unreleased

### Changes

- **FerrumPix updates itself on macOS and Windows.** Click the update notice and FerrumPix downloads
  the new version, checks it and puts it in place when you quit, then starts again. On macOS you no
  longer have to download, unpack and allow each new version in the system settings; that is only
  needed once for the first installation. On Windows this works for the setup and the portable ZIP;
  the setup asks for administrator rights while it installs. The Microsoft Store version keeps
  updating through the Store.

- **Converting can denoise.** The convert dialog now has the same denoising option as Export To,
  so many photos can be denoised and saved in another format in one go.

- **Photoshop files keep Lighter Color and Darker Color.** Layers with these blend modes opened as
  Normal so far.

- **Presets with an extended tone curve open with the right curve.** Newer presets can carry a
  second, extended tone curve that takes priority over the usual one; FerrumPix now reads it.

- **Watched folders are sorted by name.** In the folder tree of the gallery, in the folder list of the
  settings and on the mobile page they no longer appear in the order you added them.

- **Ratings changed in other programs come through.** When a rating, colour label or reject mark is
  changed in Lightroom or another program that writes an XMP sidecar, FerrumPix now takes it over even
  if the photo already had one. If you changed the same value in FerrumPix more recently, yours stays.

- **A camera profile can be the default for a camera.** Under Calibration in the editor, tick the new
  box below the profile to start every new edit of that camera model with it. Photos you have already
  edited keep their profile; untick the box to remove the default.

- **Sony RAW files in sizes M and S get the right brightness with your own white balance.** With a
  colour temperature set by hand, these files came out darker than full-size files from the same
  camera, most visibly at low Kelvin values. Photos you have already edited with their own white
  balance look as before.

- **Automatic image tags in German.** With FerrumPix in German, every keyword the image recognition
  can find is now shown in German, not only the most common ones, and you can search and filter for
  it in German or English. The catalog and XMP files keep the English terms, so nothing has to be
  analysed again.

## 1.0.0

### Changes

- **Denoising RAW files is much faster and cleaner.** FerrumPix now has a denoising model of its
  own, FerrumDenoise, for cameras with a Bayer sensor and for Fujifilm cameras with an X-Trans sensor. It
  works on the sensor data before the photo is developed, and each sensor type has its own small download.
  TreeNet stays available and is always used for special formats. Choose the model in the settings under
  RAW.
  Photos you have already edited keep theirs; remove the denoising and apply it again to switch a photo.

- **The strength of the denoising works directly.** Once a RAW file has been denoised, moving the slider
  is enough. You no longer have to press the button again, and the model does not run a second time. The
  slider now also shows the strength stored with the photo.

- **Batch denoising can stay with the RAW file.** When you export or apply adjustments with denoising,
  a new option notes the denoising in the sidecar file of each RAW file as well and keeps the result next
  to it. The editor then opens these photos already denoised, without computing them again. The option
  starts switched off.

- **DNG files from CHDK are denoised like other RAW files.** Photos from Canon compact cameras running
  CHDK now get FerrumDenoise or TreeNet on their sensor data, as chosen in the settings. Photos you edited
  before keep the denoising they had.

- **Undo in the gallery.** CTRL+Z takes back the last mark you set there: reject, keep, stars, heart or
  colour label, for a whole selection at once. CTRL+Y brings it back. What you marked differently in the
  meantime stays as it is.

- **SHIFT+X no longer touches exposure brackets and pictures you kept.** Rejecting the rest of a burst
  now leaves out shots already marked as keep and says how many. If the burst is an exposure bracket,
  nothing is rejected at all, and its middle exposure stands in front.

- **Bursts say why a shot falls behind.** Next to the sharpness bar you now see when someone has closed
  eyes or when a shot is clearly softer than the best one. The sharpest shot with open eyes moves to the
  front. Closed eyes need a small optional model from the settings; without it, sharpness decides as before.

- **Group photos by scene.** With pictures sorted by date, the group view can now start a new group at
  every longer break between shots, instead of at every new day.

- **Compare folders.** Mark two to four folders in the gallery and choose Compare: every folder gets
  its own field, and you see the pictures that carry the same name in all of them side by side, for
  example one shoot developed in several versions. Paging moves all fields to the next name together.
  Delete a single picture right there, or keep the one you like with ENTER and remove the others of that
  name in one go.

- **Compare against another variant in the editor.** For a RAW file with variants, the small arrow next
  to Compare now also lists every variant of the photo, including the one you are editing. The before side
  then shows that variant as it was last saved, in the crop and rotation of the photo you are editing.
  Each photo starts with your own development again.

- **Affinity files open with their layers.** The editor now opens .af, .afphoto, .afdesign and .afpub files
  in full size with their picture layers, masks, groups, text and shapes. Simple text stays text you can
  keep typing on. Effects and adjustments do not come along. If only a few effects are missing and the
  picture still matches the preview stored in the file, it opens right away and the status line names
  them; if more is missing, FerrumPix names it first and lets you choose between the layers and that
  small preview. Colours of CMYK
  documents can look different. Gallery and viewer show the stored preview. What you make of it is saved as
  a new file, and the Affinity file is never changed.

- **The Docker image opens HEIC photos.** Pictures from an iPhone now show up there without installing
  anything. All other packages still use the HEIC decoder of your system.

- **HEIC on Windows without extra files.** If the HEIF and HEVC extensions from the Microsoft Store are
  installed, FerrumPix now opens HEIC photos through Windows. A libheif.dll you set up yourself keeps
  working and comes first.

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

- **More raw photos open at the right brightness.** Canon sRAW and mRAW files came out too dark, on the
  EOS 7D by almost a stop. Fixed as well: Fujifilm photos at very low or very high ISO (X-T30, X70,
  X-T1, X-E2S, X-H1), some Hasselblad X2D II photos, and the Sony A550, A560, A850 and A900 below
  ISO 200.

- **Brightness matched to more cameras.** With "Match base brightness to the camera model" on, the
  Fujifilm X-T2 is no longer half a stop too bright, and six more cameras have values of their own,
  such as the Canon EOS M100 and the Panasonic S1. This also applies to photos you already edited.
  Photos of the Hasselblad X2D 100C open about a third of a stop darker, as they came out too bright.
  The base brightness of about 75 more cameras is now hit more closely, most clearly on the Panasonic
  FZ1000, which came out a little too dark, and the Nikon COOLPIX P1100, which came out a little too
  bright.

- **Fujifilm X-T6 and Panasonic DC-L10.** RAW files of both cameras opened with pale colours. They now
  have colours and a base brightness of their own.

- **Canon raw photos with enhanced highlight tone priority open at the right brightness.** With the
  camera set to D+2 they started one stop too dark. D+ was already right. Photos you already edited stay
  as they are.

- **Colours of more cameras.** With "Match colors to the camera model" switched on, RAW files of the
  Canon EOS 7D, Nikon D5000, Panasonic GH7 and Sony A7R III and A7R V now start with values of their own,
  and those of the Panasonic S1R II and OM System OM-1 were measured again with new photos. Photos you already edited stay as they are.

- **Guides and the SPACE key no longer get stuck in the editor.** When a pen left the tablet while
  pulling a guide from the ruler, the guide kept following the pointer. Switching to another window with
  SPACE held left panning on.

- **Olympus and OM System raw photos keep the format chosen in the camera.** A photo taken in 3:2 or 16:9
  now opens in that format, as with other cameras. The switch is "Camera aspect ratio". Photos you
  have already edited keep their full frame.

- **More shooting data in exported raw photos.** Exposure compensation, exposure program, metering, flash
  and focus distance are now written into the saved picture too.

- **The comparison keeps an offset.** Unlink the photos, move one until both show the same spot, and link
  them again: the offset now stays while you pan and zoom. Link them while they are fitted to the window to
  reset it.

- **JPEG XL says when it is lossless.** In the save dialog, a quality of 100 now reads "Lossless".

- **The title bar also announces corrected builds.** When a new build of the same version is out, such as
  0.9.99-3 after 0.9.99-2, the update notice next to the logo now shows it, not only the settings.

- **Lightroom's preview folders are left out.** The smart previews next to a Lightroom catalogue
  no longer show up as photos of their own in the catalogue, the search and the people view.

- **Sharing the data folder through a sync service works on the second computer.** Some services
  leave out files that start with a dot, and FerrumPix then refused its own folder because it
  "already contains a folder FerrumPix with other files". Start FerrumPix once on the computer
  that already uses the folder, let it sync, then choose it on the other one.

- **Several keywords at once.** Type "holiday, beach, sun" into the keyword field and all three are
  added, with suggestions for each word after a comma. Until now this became one keyword at first
  and turned into several later, and on Immich and Nextcloud it stayed a single one with commas.

- **ALT shows where a slider works.** Hold ALT over Exposure, Highlights, Shadows, Whites or Blacks
  and the picture shows only what is clipped, channel by channel. Over the colour mixer and colour
  grading, ALT shows where in the photo the control takes effect. A short tap keeps the view until
  you tap again or leave the slider.

- **Focus peaking looks at crispness, not contrast.** Photos with little contrast now show where
  they are in focus, and blurred edges with a lot of contrast are no longer marked. Fine detail that
  is sharp throughout, such as leaves or water, gets marked more densely than before.

- **Remove single AI keywords.** Each AI keyword in the info panel now has an x, so a wrong one can
  go while the good ones stay. It only comes back if you have the picture analysed again.

- **Colour labels from older sidecar files are read as labels.** With reading data from other
  programs switched on, some of these files brought in a keyword such as "color:red" instead of
  the label.

- **Title, caption and place from another raw developer's sidecar files.** With reading data from
  other programs switched on, FerrumPix now also takes over the title, caption, creator, copyright,
  place and GPS position stored there. They only fill what the photo itself leaves empty; title,
  caption and creator arrive for RAW and PSD files.

- **Masks from Lightroom arrive with the photo.** Linear and radial gradients, brush strokes and masks
  combined from several parts are now taken over from the XMP file and the Lightroom catalogue, and
  brush strokes and combined masks from presets too. AI masks cannot be read yet. When a mask could
  not be taken over, the status line of the editor says so. Photos that FerrumPix already took over
  keep their edit as it is.

- **Lightroom's mask files stay with the photo.** Lightroom stores AI masks and brushes in an .acr
  file next to the photo. Renaming, moving, copying and deleting in FerrumPix now takes that file
  along instead of leaving it behind.

- **The Windows installer speaks your language.** It now comes in the same languages as FerrumPix
  and falls back to English. Until now it was German on every system that was not set to English.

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

- **More highlight detail for the Canon EOS 400D at ISO 200.** The brightest parts of these raw files
  were cut off a little too early. The base brightness of the Nikon D750 and Sony A7R was also
  measured again with new files.

- **Settings no longer get lost.** Leaving the settings with Cancel or ESC no longer puts the display
  scaling back to 100 %. Changing one setting no longer resets others you changed elsewhere in the
  meantime, such as panels in the editor or the gallery. A single unreadable entry in the settings file
  no longer throws away all the others, entries from newer or older versions are kept, and a settings
  file that cannot be read is backed up before anything replaces it, without overwriting earlier backups.

- **A denoised RAW file no longer stays noisy.** When the denoising result kept next to a RAW file came
  from a FerrumPix version that develops the file at a slightly different size, the editor reported the
  photo as denoised but showed it unchanged. Such a result is now computed again and replaced when you
  save.

- **A star no longer changes how a RAW photo looks.** Giving an unedited RAW a star, a label, a keyword
  or a title made it open without its starting values: darker on many Fujifilm photos, and without colour
  noise reduction and sharpening. It now opens as before, and photos you already marked are right again
  without doing anything. Your edits stay as they are.

- **DNG files converted from RAW open as bright as the original.** If the shot was taken with a Fujifilm
  dynamic range setting, Canon's highlight tone priority, Pentax highlight correction or below the base
  ISO, its converted DNG opened clearly too dark or too bright. It now starts with the same brightness as the
  RAW file. Photos you have already edited stay as they are.
