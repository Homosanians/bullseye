import { areaHref } from '../../areas';
import { matchText, QUALITY, tokenize, type Query } from './match';

/*
 * Things the settings search finds that are not a row of the global settings: a camera's stream
 * settings (codec, resolution, frame rate, bitrate, keyframe interval) are read from each camera
 * over ONVIF and live in its panel, so the search leads to Settings › Cameras, where a camera is
 * chosen, and its Streams tab. What follows one person (the theme, Talk, how notices reach them)
 * is in Preferences: the search leads there.
 */

export interface SearchAction {
  id: string;
  /** The name of what is found, as the camera's Streams tab calls it. */
  label: string;
  /** One sentence on where it is. */
  where: string;
  /** Words people search with, besides the label. */
  keywords: readonly string[];
  href: string;
  /** The page it is on, as the result reads: "Cameras" when not given. */
  place?: string;
}

const cameras = `${areaHref('settings')}/cameras`;
const users = `${areaHref('settings')}/users`;
const api = `${areaHref('settings')}/api`;
const preferences = areaHref('preferences');
const WHERE =
  "Choose a camera, then open its Streams tab. The camera's own settings are read from it.";

export const SEARCH_ACTIONS: readonly SearchAction[] = [
  {
    id: 'streams',
    label: 'Streams',
    where: WHERE,
    keywords: [
      'camera streams',
      'tune',
      'tuning',
      'encoder',
      'encoding',
      'codec',
      'h264',
      'h265',
      'hevc',
      'main stream',
      'sub stream',
    ],
    href: cameras,
  },
  {
    id: 'resolution',
    label: 'Resolution',
    where: WHERE,
    keywords: ['picture size', 'pixels', '1080p', '4k', '720p', 'smaller picture'],
    href: cameras,
  },
  {
    id: 'frame-rate',
    label: 'Frame rate',
    where: WHERE,
    keywords: ['fps', 'frames per second', 'smoother'],
    href: cameras,
  },
  {
    id: 'bitrate',
    label: 'Bitrate',
    where: WHERE,
    keywords: ['kbps', 'mbps', 'cbr', 'vbr', 'quality', 'file size', 'bandwidth'],
    href: cameras,
  },
  {
    id: 'keyframe-interval',
    label: 'Keyframe interval',
    where: WHERE,
    keywords: ['gop', 'group of pictures', 'i-frame', 'iframe', 'keyframes', 'tile starts slowly'],
    href: cameras,
  },
  {
    id: 'users',
    label: 'Users',
    place: 'Users & Access',
    where: 'Add, change, disable or delete the people who sign in to this server.',
    keywords: ['people', 'accounts', 'add user', 'new user', 'members', 'who can sign in', 'admin'],
    href: users,
  },
  {
    id: 'invite',
    label: 'Invite',
    place: 'Users & Access',
    where: 'Add a user with an invite link, or choose a person and send a new invite.',
    keywords: ['invitation', 'invite link', 'send invite', 'new user', 'join', 'first sign-in'],
    href: users,
  },
  {
    id: 'permissions',
    label: 'Permissions',
    place: 'Users & Access',
    where:
      'Choose a person, then Custom, to tick what they may do. The cameras they may watch or change are set there too.',
    keywords: [
      'access',
      'level',
      'custom',
      'roles',
      'playback download',
      'delete footage',
      'edit device settings',
      'remove device',
      'camera scope',
      'which cameras',
    ],
    href: users,
  },
  {
    id: 'live-only',
    label: 'Live only',
    place: 'Users & Access',
    where:
      "A level for people who may watch live video and nothing else. Set it on a person's panel.",
    keywords: ['live only user', 'viewer', 'no playback', 'level'],
    href: users,
  },
  {
    id: 'password',
    label: 'Set a password',
    place: 'Users & Access',
    where: 'Choose a person, then Set password. They must change it the first time they sign in.',
    keywords: ['reset password', 'first password', 'must change', 'change password'],
    href: users,
  },
  {
    id: 'access-tokens',
    label: 'Access tokens',
    place: 'API',
    where: 'Make, replace, extend or revoke what a program uses Bullseye with.',
    keywords: [
      'token',
      'api key',
      'bearer',
      'automation',
      'home automation',
      'integration',
      'program',
      'openapi',
      'curl',
    ],
    href: api,
  },
  {
    id: 'theme',
    label: 'Theme',
    place: 'Preferences',
    where: 'System, Light or Dark, saved to your account. The top bar has the same three.',
    keywords: ['dark mode', 'light mode', 'night mode', 'appearance', 'colours', 'colors', 'look'],
    href: preferences,
  },
  {
    id: 'language',
    label: 'Language',
    place: 'Preferences',
    where: 'English only until translations ship.',
    keywords: ['translation', 'locale', 'english'],
    href: preferences,
  },
  {
    id: 'talk',
    label: 'Talk',
    place: 'Preferences',
    where: "This device's microphone and voice shaping for Hold to talk.",
    keywords: [
      'hold to talk',
      'intercom',
      'microphone',
      'noise suppression',
      'echo cancellation',
      'noise gate',
      'loudness',
    ],
    href: preferences,
  },
  {
    id: 'push',
    label: 'Push notifications',
    place: 'Preferences',
    where: 'Turn push on for this device, and see every device that gets it.',
    keywords: ['push', 'notifications', 'phone', 'browser', 'web push', 'your devices', 'test'],
    href: preferences,
  },
  {
    id: 'email',
    label: 'E-mail address',
    place: 'Preferences',
    where: 'Where your e-mail notices go.',
    keywords: ['e-mail', 'email', 'my address', 'notifications'],
    href: preferences,
  },
  {
    id: 'channels',
    label: 'Channels',
    place: 'Preferences',
    where: 'Which channels, push or e-mail, each level of notice reaches you by.',
    keywords: ['push', 'e-mail', 'email', 'level', 'critical', 'notifications'],
    href: preferences,
  },
  {
    id: 'quiet-hours',
    label: 'Quiet hours',
    place: 'Preferences',
    where: 'Hours your normal notices are held back and important ones arrive silently.',
    keywords: ['quiet', 'night', 'do not disturb', 'dnd', 'silent', 'sleep', 'schedule'],
    href: preferences,
  },
  {
    id: 'pause',
    label: 'Pause until',
    place: 'Preferences',
    where: 'Pause every notice but critical ones for a while.',
    keywords: ['pause', 'mute', 'snooze', 'do not disturb', 'vacation', 'resume'],
    href: preferences,
  },
  {
    id: 'volume',
    label: 'Volume',
    place: 'Preferences',
    where: "How loud cameras' sound plays on this device.",
    keywords: ['sound', 'audio', 'loud', 'speaker'],
    href: preferences,
  },
  {
    id: 'step-size',
    label: 'Step size',
    place: 'Preferences',
    where: 'How far the back and forward buttons of playback move, on this device.',
    keywords: ['step', 'frame', 'skip', 'playback', 'seconds'],
    href: preferences,
  },
];

/** The actions every word of the query matches, in the order above. */
export function matchActions(query: Query): SearchAction[] {
  if (query.words.length === 0) return [];
  return SEARCH_ACTIONS.filter((action) => {
    const texts = tokenize([action.label, ...action.keywords].join(' '));
    return query.words.every((word) => matchText(word, texts) >= QUALITY.prefix);
  });
}

/** A camera the search can find by its name. */
export interface NamedCamera {
  id: string;
  name: string;
}

/**
 * The cameras whose name every word of the query matches, each leading to its panel in
 * Settings › Cameras (its own settings, streams and facts), in the order given.
 */
export function matchCameras(query: Query, from: readonly NamedCamera[]): SearchAction[] {
  if (query.words.length === 0) return [];
  return from
    .filter((camera) => {
      const texts = tokenize(camera.name);
      return query.words.every((word) => matchText(word, texts) >= QUALITY.prefix);
    })
    .map((camera) => ({
      id: `camera:${camera.id}`,
      label: camera.name,
      where: 'Open this camera’s panel: its own settings, streams and facts.',
      keywords: [],
      href: `${cameras}/${encodeURIComponent(camera.id)}`,
    }));
}
