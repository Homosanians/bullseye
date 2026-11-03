/** The words of the wanted camera settings: the rows, and the settings search. */

export const WANTED_CAMERA_SETTINGS_INFO =
  "What the server sets on a camera when it is added and each time its streams are refreshed. Each list is tried in order: a stream is set to the first codec it offers. This changes the camera's own setting, which its other apps and recorders also get. An empty list leaves the camera as it is.";

export const WANTED_VIDEO_INFO =
  'Most wanted first. The server records H.264 and H.265; ONVIF never offers MJPEG for recording, so a list goes past it.';

export const WANTED_AUDIO_INFO =
  'Most wanted first. Only a stream whose audio is on is changed: audio is never turned on. AAC plays in every browser without the server converting it. G.711 is either law, as the camera has it.';

export const WANTED_EMPTY = 'Leaves the camera as it is';
