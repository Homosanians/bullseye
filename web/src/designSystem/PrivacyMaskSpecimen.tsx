import type { CSSProperties, ReactNode } from 'react';
import { PrivacyMaskLayer } from '../video/PrivacyMaskLayer';
import { DoDont } from './DoDont';

/*
 * A privacy mask over a picture on the design-system page: the real layer, opaque
 * black in both themes, beside the counter-example, a mask the picture shows through.
 */

const WINDOW = [
  [
    { x: 0.58, y: 0.12 },
    { x: 0.86, y: 0.12 },
    { x: 0.86, y: 0.52 },
    { x: 0.58, y: 0.52 },
  ],
];

/** A stand-in picture: a sky, a house front and its window, with no camera behind it. */
const PICTURE: CSSProperties = {
  position: 'relative',
  width: '100%',
  aspectRatio: '16 / 9',
  overflow: 'hidden',
  borderRadius: 'var(--radius-control)',
  background:
    'linear-gradient(to bottom, var(--color-series-1) 0 40%, var(--color-series-4) 40% 100%)',
};

const PANE: CSSProperties = {
  position: 'absolute',
  left: '62%',
  top: '18%',
  width: '20%',
  height: '28%',
  background: 'var(--color-series-3)',
  boxShadow: 'inset 0 0 0 var(--space-1) var(--color-surface-inverse)',
};

function Picture({ children }: { children?: ReactNode }) {
  return (
    <div style={PICTURE}>
      <span style={PANE} />
      {children}
    </div>
  );
}

export function PrivacyMaskSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <Picture>
            <PrivacyMaskLayer masks={WINDOW} />
          </Picture>
        ),
        why: 'Opaque black in both themes, the same black Bullseye burns into stills and exports: nothing under the mask shows, and it moves with the zoom.',
      }}
      bad={{
        example: (
          <Picture>
            <span
              style={{
                position: 'absolute',
                left: '58%',
                top: '12%',
                width: '28%',
                height: '40%',
                background: 'var(--color-thumb-overlay)',
                backdropFilter: 'blur(var(--space-1))',
              }}
            />
          </Picture>
        ),
        why: 'A dimmed or blurred mask: the window still shows through it, and a brighter screen or a screenshot brings it back.',
      }}
    />
  );
}
