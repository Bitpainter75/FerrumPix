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

- **The window fits the screen with display scaling.** With Windows scaling at 200 %, the window
  opened twice as large as intended on the first start and ran off the screen, so the setup
  assistant could not be finished. The window now fits the screen at any scaling. While the setup
  assistant is open, the window can also be dragged by its free areas, and a double-click
  maximises it.

- **Hidden folders stay hidden on Windows too.** FerrumPix only treated folders starting with a
  dot as hidden, so AppData, Cookies and similar folders showed up under the personal folder.
  With "Show pictures from subfolders" the gallery went through them, and program folders with
  icons or another program's preview cache ended up under "Other folders" in the catalogue
  settings. Hidden folders now stay out of the folder pane, the gallery, the subfolder view and
  the catalogue unless "Show hidden folders" is on. At start FerrumPix removes what it had stored
  about them; ratings, keywords, labels and named faces are kept.

