## Unreleased

### Changes

- **Lighting: set how far away a lamp stands.** With Respect depth on, a new Distance slider
  sets the lamp's distance from the camera. Until you move it, the lamp takes its distance from
  the picture where it sits, as before. So a lamp outside the frame or in front of a far
  background can now light a subject close to the camera.

- **Subject and object masks as precise as before.** Subject and object selection no longer
  smooth their edge afterwards by themselves, which made the mask a little larger and less exact.
  For fine hair and branches, Refine edge is still there when you want it.

- **Refine edge as a slider on every mask layer and selection.** Under mask properties and in
  the selection tool, Refine edge now fits the edge of the whole mask or selection to the picture
  and picks up single strands of hair, fur and fine twigs that it missed. It stays adjustable,
  works the same in the view and in the export, and starts at 0, so nothing changes until you
  move it. Removing an object, deleting and cutting always use the selection as it was, without
  the refined edge. Where subject and background have little contrast, a smaller value works
  better.
