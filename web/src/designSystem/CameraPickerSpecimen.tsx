import { useMemo } from 'react';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import bar from '../components/TopBar.module.css';
import { CameraPicker } from '../screens/live/CameraPicker';
import tile from '../screens/screens.module.css';
import { mockStillFetch } from '../search/mockStills';
import { StillLoader, StillLoaderContext } from '../search/stills';
import { DoDont } from './DoDont';

const CAMERAS = [
  { id: 'gate', name: 'Gate' },
  { id: 'drive', name: 'Dune' },
  { id: 'yard', name: 'Back yard' },
  { id: 'porch', name: 'Porch' },
];

/** A phone's width, as the other phone specimens. */
const PHONE = { width: 360, maxWidth: '100%' } as const;

/** The top bar of one camera's phone view: the name with a ▾ in the title's place. */
function PickerBar() {
  return (
    <div style={PHONE}>
      <header className={bar.topbar}>
        <div className={bar.startSlot} style={{ flex: 1, paddingLeft: 'var(--space-4)' }}>
          <CameraPicker cameras={CAMERAS} currentId="drive" onPick={() => undefined} />
        </div>
      </header>
      <figure className={tile.tile} aria-label="Dune" style={{ margin: 0 }} />
    </div>
  );
}

/** The wrong one: the page's title in the bar, and a row of its own for the name over the picture. */
function NameRow() {
  return (
    <div style={PHONE}>
      <header className={bar.topbar}>
        <div className={bar.site}>
          <span className={bar.siteName}>Home</span>
        </div>
      </header>
      <p
        style={{
          margin: 0,
          padding: 'var(--space-2) var(--space-4)',
          fontWeight: 'var(--font-weight-bold)',
        }}
      >
        Dune
      </p>
      <figure
        className={tile.tile}
        aria-label="Dune, the wrong name row"
        style={{ margin: 0 }}
      />
    </div>
  );
}

/** The camera picker of one camera's phone view. */
export function CameraPickerSpecimen() {
  const api = useMemo(() => createApiClient({ fetch: createMockControlPlane().fetch }), []);
  const stills = useMemo(() => new StillLoader({ fetch: mockStillFetch }), []);
  return (
    <ApiContext value={api}>
      <StillLoaderContext value={stills}>
        <DoDont
          good={{
            example: <PickerBar />,
            why: "the camera's name with a ▾ in the top bar, in the title's place; a press opens every camera as a tile, two columns, the current one marked, and a press on another switches as a swipe does.",
          }}
          bad={{
            example: <NameRow />,
            why: "a row of its own for the camera's name over the picture: it takes the picture's room, and the name already fits in the top bar.",
          }}
        />
      </StillLoaderContext>
    </ApiContext>
  );
}
