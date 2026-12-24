import { useMemo } from 'react';
import { KindPictureBadge } from '../events/EventGlyph';
import { mockStillFetch } from '../search/mockStills';
import { StillImage } from '../search/StillImage';
import { StillLoader, StillLoaderContext, type StillFetch } from '../search/stills';
import strip from '../screens/timeline/eventPictures.module.css';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/*
 * A picture slot with no picture. Small (PR 467): under 96 px the slot shows its glyph, its words
 * kept as its name, beside the counter-example of the words cut to a letter or two. Under chips
 * (the timeline strip's kind badge and "+N", `overlaid`): drawn as a picture, the time in its
 * chip, beside the counter-example of the words run under the badge.
 */

const FRAME = { position: 'relative' as const, display: 'block' };

/** A strip picture's chips over a slot: the kind badge at the top left, "+N" at the top right. */
function UnderChips({ overlaid }: { overlaid: boolean }) {
  return (
    <span style={FRAME} className={styles.stillFallback160}>
      <StillImage cameraName="Camera 2" time="5:10 PM" overlaid={overlaid} />
      <KindPictureBadge source="onvif_profile_m" kind="person" />
      <span className={strip.pictureMore} aria-hidden="true">
        +3
      </span>
    </span>
  );
}

const LOST_MS = Date.UTC(2026, 11, 24, 11, 48, 7);

/** A server that recorded nothing at the moment, and kept a picture of the object. */
const noRecording: StillFetch = (url, signal) =>
  url === '/lost'
    ? Promise.resolve(new Response(null, { status: 404 }))
    : mockStillFetch(`/devices/Gate/footage/still?at=${String(LOST_MS)}`, signal);

/** A result's picture where nothing was recorded: the kept one, or the empty slot without it. */
function Lost({ kept }: { kept: boolean }) {
  const loader = useMemo(() => new StillLoader({ fetch: noRecording }), []);
  return (
    <StillLoaderContext value={loader}>
      <StillImage
        cameraName="Gate"
        time="11:48:07"
        still={{
          url: '/lost',
          atMs: LOST_MS,
          eventMs: LOST_MS,
          ...(kept ? { keptUrl: '/kept' } : {}),
        }}
        overlaid
        className={styles.stillFallback160}
      />
    </StillLoaderContext>
  );
}

const SQUEEZED = {
  display: 'flex',
  flexDirection: 'column' as const,
  width: 56,
  aspectRatio: '1 / 1',
  overflow: 'hidden',
  padding: 'var(--space-1) var(--space-1-5)',
  boxSizing: 'border-box' as const,
  borderRadius: 'var(--radius-control)',
  background: 'var(--color-surface-inverse-soft)',
  color: 'var(--color-text-on-inverse)',
  fontSize: 'var(--font-size-sm)',
  whiteSpace: 'nowrap' as const,
  textOverflow: 'ellipsis',
};

export function StillFallbackSpecimen() {
  return (
    <div className={styles.stack}>
      <DoDont
        good={{
          example: (
            <div style={{ display: 'flex', gap: 'var(--space-3)', alignItems: 'center' }}>
              <StillImage
                cameraName="A face seen on Gate"
                time="11/26/2026, 3:58 AM"
                timeChip={false}
                aspect="1 / 1"
                className={styles.stillFallback56}
              />
              <StillImage
                cameraName="Gate"
                time="3:58:12 AM"
                timeChip={false}
                className={styles.stillFallback160}
              />
            </div>
          ),
          why: 'Under 96 px the glyph alone, centred, its words its name; at 96 px and up the camera and the time as before.',
        }}
        bad={{
          example: (
            <span style={SQUEEZED}>
              <strong>A fac…</strong>
              <span>11/26/…</span>
              <span>No rec…</span>
            </span>
          ),
          why: 'The words cut to a letter or two in a 56 px face: noise that says nothing.',
        }}
      />
      <DoDont
        good={{
          example: <UnderChips overlaid />,
          why: "Under the strip's chips, drawn as a picture: the dark base, a muted glyph, the time chip at the bottom right, the badge and +N where a picture has them.",
        }}
        bad={{
          example: <UnderChips overlaid={false} />,
          why: 'The camera and the time written from the top left, run under the kind badge and +N.',
        }}
      />
      <DoDont
        good={{
          example: <Lost kept />,
          why: 'Nothing was recorded then, but Bullseye kept a picture of the object: it is shown, with the no-video glyph before the time.',
        }}
        bad={{
          example: <Lost kept={false} />,
          why: 'An empty tile while a picture of the object is kept. It is right only when there is none.',
        }}
      />
    </div>
  );
}
