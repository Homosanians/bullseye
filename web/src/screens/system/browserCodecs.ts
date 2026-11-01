/** A codec the box records or may record. */
export type BrowserCodec = 'h264' | 'h265' | 'av1';

/** How this browser plays a codec: in hardware, in software, or not at all. */
export type BrowserDecodesAnswer = 'hardware' | 'software' | 'no';

/** An MP4 stream of each codec at 1080p, as the box records it, for the browser's own check. */
const CONTENT_TYPES: Readonly<Record<BrowserCodec, string>> = {
  h264: 'video/mp4; codecs="avc1.640028"',
  h265: 'video/mp4; codecs="hvc1.1.6.L120.90"',
  av1: 'video/mp4; codecs="av01.0.08M.08"',
};

/**
 * Asks the browser whether it plays a codec from a media source, and how: power efficient is
 * hardware, supported but not efficient is software, unsupported is no. A browser without
 * `mediaCapabilities`, or one whose check fails, has not said: null ("Not measured yet").
 */
export async function browserDecodes(codec: BrowserCodec): Promise<BrowserDecodesAnswer | null> {
  const capabilities = (navigator as Partial<Navigator>).mediaCapabilities;
  if (!capabilities || typeof capabilities.decodingInfo !== 'function') return null;
  try {
    const info = await capabilities.decodingInfo({
      type: 'media-source',
      video: {
        contentType: CONTENT_TYPES[codec],
        width: 1920,
        height: 1080,
        bitrate: 4_000_000,
        framerate: 25,
      },
    });
    if (info.powerEfficient && info.supported) return 'hardware';
    return info.supported ? 'software' : 'no';
  } catch {
    return null;
  }
}
