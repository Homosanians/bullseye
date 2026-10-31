import { FRAME_HEIGHT, FRAME_WIDTH, type GrayFrame } from './imageShift';

/** The canvas the live picture is read through; one for the page, made when first needed. */
let canvas: HTMLCanvasElement | null = null;

/**
 * The frame a video shows now, grey and stretched to `FRAME_WIDTH` × `FRAME_HEIGHT` (the whole picture, so that a shift over it is
 * a share of the picture, as a click is). Null when there is no frame to read: no video, nothing decoded yet, or a canvas that
 * will not draw or give its pixels back.
 */
export function readVideoFrame(video: HTMLVideoElement | null): GrayFrame | null {
  // HAVE_CURRENT_DATA: a decoded frame is there to copy (as for a snapshot, StageControls' holdFrame).
  if (!video || video.readyState < 2 || video.videoWidth === 0 || video.videoHeight === 0) {
    return null;
  }
  try {
    canvas ??= document.createElement('canvas');
    canvas.width = FRAME_WIDTH;
    canvas.height = FRAME_HEIGHT;
    const context = canvas.getContext('2d', { willReadFrequently: true });
    if (!context) return null;
    // Scaled down well (an average of the pixels, not a pick of some): fine detail would otherwise alias into false matches.
    context.imageSmoothingEnabled = true;
    context.imageSmoothingQuality = 'high';
    context.drawImage(video, 0, 0, FRAME_WIDTH, FRAME_HEIGHT);
    const rgba = context.getImageData(0, 0, FRAME_WIDTH, FRAME_HEIGHT).data;
    const data = new Float32Array(FRAME_WIDTH * FRAME_HEIGHT);
    for (let i = 0; i < data.length; i++) {
      // Rec. 601 luma.
      data[i] =
        (0.299 * (rgba[i * 4] ?? 0) +
          0.587 * (rgba[i * 4 + 1] ?? 0) +
          0.114 * (rgba[i * 4 + 2] ?? 0)) /
        255;
    }
    return { width: FRAME_WIDTH, height: FRAME_HEIGHT, data };
  } catch {
    return null;
  }
}
