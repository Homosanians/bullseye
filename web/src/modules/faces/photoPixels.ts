import type { FacePhotoPixels } from '../../api/types';
import { testSize, toBgr } from '../../video/pictureRows';

/**
 * A photo's pixels as Bullseye takes them for enrolling (1h Q6): decoded here in the browser, turned
 * upright as its EXIF says, and scaled down (never up) to the model test's limits, as packed BGR
 * rows. Only these go to Bullseye: the file, and the metadata in it (EXIF, GPS, the camera), never
 * leave the browser.
 */
export async function photoPixels(file: File): Promise<FacePhotoPixels> {
  const bitmap = await createImageBitmap(file, { imageOrientation: 'from-image' });
  try {
    const { width, height } = testSize(bitmap.width, bitmap.height);
    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;
    const context = canvas.getContext('2d');
    if (!context) throw new Error('no canvas');
    context.drawImage(bitmap, 0, 0, width, height);
    return {
      width,
      height,
      bgr: toBgr(context.getImageData(0, 0, width, height).data, width, height),
    };
  } finally {
    bitmap.close();
  }
}
