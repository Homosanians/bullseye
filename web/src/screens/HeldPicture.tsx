import { useLayoutEffect, useRef, useState } from 'react';
import { decodePicture, paintPicture, PictureLayer, type PictureSource } from './pictureLayer';

/**
 * A picture laid over a tile's video (the grid's scrub preview, the keyframes of 32× and above),
 * replaced only by a picture that is ready (`pictureLayer.ts`): the next one is decoded off the
 * screen and drawn over the last, so the tile never shows a background between two pictures. The
 * canvas is shown (`data-held`) only once it holds one; `src` null takes it away. `src` is a
 * still's address or a keyframe decoded here (trick play). `data-picture` names the picture on
 * screen.
 */
export function HeldPicture({
  src,
  className,
  testId,
}: {
  src: PictureSource | null;
  className: string;
  testId?: string;
}) {
  const canvas = useRef<HTMLCanvasElement | null>(null);
  const [shown, setShown] = useState<string | null>(null);
  const layer = useRef<PictureLayer | null>(null);
  // Made before the first picture is asked for (layout effects run in order), dropped on leaving.
  useLayoutEffect(() => {
    const made = new PictureLayer({
      decode: decodePicture,
      paint: (picture) => paintPicture(canvas.current, picture),
      onShown: setShown,
    });
    layer.current = made;
    return () => {
      made.stop();
      layer.current = null;
    };
  }, []);
  useLayoutEffect(() => {
    layer.current?.show(src);
  }, [src]);
  // Made while a picture is wanted or on screen, so that the next one has a canvas to be drawn on.
  if (src === null && shown === null) return null;
  return (
    <canvas
      ref={canvas}
      className={className}
      data-held={shown !== null ? '' : undefined}
      data-picture={shown ?? undefined}
      data-testid={testId}
      aria-hidden="true"
    />
  );
}
