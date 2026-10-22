import { areaHref } from '../../areas';
import { matchText, QUALITY, tokenize, type Query } from './match';

/*
 * Things the settings search finds that are not a row of the global settings: a camera's stream
 * settings (codec, resolution, frame rate, bitrate, keyframe interval) are read from each camera
 * over ONVIF and live in its panel, so the search leads to Settings › Cameras, where a camera is
 * chosen, and its Streams tab.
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
}

const cameras = `${areaHref('settings')}/cameras`;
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
];

/** The actions every word of the query matches, in the order above. */
export function matchActions(query: Query): SearchAction[] {
  if (query.words.length === 0) return [];
  return SEARCH_ACTIONS.filter((action) => {
    const texts = tokenize([action.label, ...action.keywords].join(' '));
    return query.words.every((word) => matchText(word, texts) >= QUALITY.prefix);
  });
}
