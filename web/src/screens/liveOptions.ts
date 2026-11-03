/*
 * The words of the live view's display settings (Task 63), shared by Settings › General › Live
 * view, the camera panel and the View options popover, so that one setting reads the same in
 * every place.
 */

export const LABEL_CHOICES = [
  { value: 'always', label: 'Always' },
  { value: 'hover', label: 'On hover' },
  { value: 'off', label: 'Off' },
];

export const LABELS_INFO =
  'When a live picture shows the camera name and its status. Always: they are always there. On hover: while the pointer is over the picture or it has the keyboard focus; a tap shows them for a moment on a touch screen. Off: no name and no "Live", on hover only the name. Any other status than Live (Catching up, Unreachable, Needs attention, Playback) always shows, so a problem is never hidden. Screen readers always read out the name and the status.';

export const DIM_INFO =
  'Dim the picture while a picture is catching up or holding a frame, so that a frozen frame is not taken for the present. Off: the picture keeps its full brightness and only the status label says "Catching up…".';

export const FOLLOW_INFO =
  'While the large view plays a recording, the small pictures beside it play the same moment of their own cameras, and the pause, play, speed and seeks of the large view move them too. A camera with no footage at that moment says "No recording". Off: the small pictures stay live. Thumbnails always play the sub stream.';

export const KEEP_SUB_OPEN_INFO =
  'Shows every camera at once when you scroll back. Costs one low-quality stream per camera on this device and on the server; best on a PC or tablet on Wi-Fi. On a phone it uses mobile data. A camera that is offline keeps being retried in the background. Kept for this browser only.';

export const FIT_WHOLE_LABEL = 'Fit whole tiles';

export const FIT_WHOLE_INFO =
  'Shows only whole camera tiles, never a row cut at the bottom, at the size of the window or the full screen. Cameras that do not fit go to further pages: the arrows under the grid, Page Up and Page Down, the mouse wheel or a swipe turn them. Off: the grid scrolls. Kept for this browser only.';

export const FIT_CHOICES = [
  { value: 'contain', label: 'Fit (bars)' },
  { value: 'cover', label: 'Fill (crop)' },
  { value: 'stretch', label: 'Stretch' },
];

export const FIT_INFO =
  'How a picture fills its frame when the shapes differ. Fit: the whole picture, with bars on two sides. Fill: the picture fills the frame and the edges are cropped, centred. Stretch: the picture fills the frame and is distorted to fit. A camera can set its own.';
