import { useEffect, useMemo, useState } from 'react';
import { mockStillFetch } from '../search/mockStills';
import { StillLoader } from '../search/stills';
import { HeldPicture } from '../screens/HeldPicture';
import tile from '../screens/screens.module.css';
import { DoDont } from './DoDont';

/** A moment on a keyframe of the demo stills, so that its picture is of it. */
const AT_MS = Date.UTC(2026, 10, 3, 13, 41, 54);

/** A tile of the grid as it is drawn on a drag: the next picture on its way, the last one held. */
function HeldTile() {
  const loader = useMemo(() => new StillLoader({ fetch: mockStillFetch }), []);
  const [src, setSrc] = useState<string | null>(null);
  useEffect(() => {
    const controller = new AbortController();
    void loader
      .load(`/api/devices/Gate/footage/still?at=${String(AT_MS)}`, controller.signal)
      .then((result) => {
        if (result.kind === 'picture') setSrc(result.url);
      });
    return () => {
      controller.abort();
    };
  }, [loader]);
  return (
    <figure className={tile.tile} aria-label="Gate, a drag of the handle">
      <div className={tile.tileZoom}>
        <HeldPicture className={`${tile.stageHold} ${tile.tileScrubStill}`} src={src} />
      </div>
    </figure>
  );
}

/** The same tile with an <img> whose address was swapped: its background until the next is decoded. */
function BlankTile() {
  return (
    <figure className={tile.tile} aria-label="Gate, a picture swapped in place">
      <div className={tile.tileZoom}>
        <span className={`${tile.stageHold} ${tile.tileScrubStill}`} data-held="" />
      </div>
    </figure>
  );
}

/** A picture over a tile is replaced only by one that is loaded and decoded. */
export function PictureSwapSpecimen() {
  return (
    <DoDont
      good={{
        example: <HeldTile />,
        why: 'the next picture is decoded off the screen and drawn over the last on one canvas (HeldPicture): while it is on its way the last one stays, so a drag shows one picture after another and nothing between.',
      }}
      bad={{
        example: <BlankTile />,
        why: 'an <img> whose address is swapped in place paints its own background until the next picture has come and been decoded: on a phone every step of a slow drag flickers between the pictures.',
      }}
    />
  );
}
