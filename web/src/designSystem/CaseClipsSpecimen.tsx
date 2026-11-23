import { Cctv } from 'lucide-react';
import { useMemo } from 'react';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { CaseClip } from '../api/types';
import { Badge } from '../components/Badge';
import { Icon } from '../components/Icon';
import { ClipRow, type ClipsView } from '../screens/cases/CasePage';
import { formatMoment, formatSpan } from '../screens/cases/caseText';
import { mockStillFetch } from '../search/mockStills';
import { StillLoader, StillLoaderContext } from '../search/stills';
import cases from '../screens/cases/cases.module.css';
import { DoDont } from './DoDont';

const DS_CASE_API = createApiClient({ fetch: createMockControlPlane().fetch });
const noop = () => undefined;
const quiet = () => Promise.resolve();

const CLIPS: readonly CaseClip[] = [
  {
    id: 'ds-1',
    cameraId: 'gate',
    cameraName: 'Gate',
    stream: 'main',
    start: '2026-10-13T11:02:00Z',
    end: '2026-10-13T11:02:55Z',
    note: 'The van stops by the gate.',
    addedBy: 'admin',
    addedAt: '2026-10-13T12:00:00Z',
  },
  {
    id: 'ds-2',
    cameraId: 'yard',
    cameraName: 'Yard',
    stream: 'main',
    start: '2026-10-13T11:03:10Z',
    end: '2026-10-13T11:04:20Z',
    note: '',
    addedBy: 'admin',
    addedAt: '2026-10-13T12:00:00Z',
  },
];

/** The case's clips as the page draws them: the real rows, on the demo box's stills. */
function Clips({ view }: { view: ClipsView }) {
  // The page has no box: the stills come from the demo pictures, as the picture swap's do.
  const loader = useMemo(() => new StillLoader({ fetch: mockStillFetch }), []);
  return (
    <ApiContext value={DS_CASE_API}>
      <StillLoaderContext value={loader}>
        <ol className={view === 'grid' ? cases.clipGrid : cases.clipList}>
          {CLIPS.map((clip) => (
            <ClipRow
              key={clip.id}
              clip={clip}
              view={view}
              choice={{ stream: 'main', reason: 'own' }}
              mayDownload
              editable
              downloading={false}
              onPlay={noop}
              onDownload={noop}
              onNote={quiet}
              onRemove={noop}
            />
          ))}
        </ol>
      </StillLoaderContext>
    </ApiContext>
  );
}

/** The case's line before 2026-11-10: words only, nothing to see which clip is which. */
function WordsOnly() {
  return (
    <ol className={cases.clipList}>
      {CLIPS.map((clip) => (
        <li key={clip.id} className={cases.clip}>
          <span className={cases.clipDot} aria-hidden="true" />
          <div className={cases.clipBody}>
            <div className={cases.clipHead}>
              <div className={cases.clipTime}>
                <time dateTime={clip.start}>{formatMoment(clip.start)}</time>
                <span className={cases.clipSpan}>{formatSpan(clip.start, clip.end)}</span>
              </div>
              <span className={cases.clipCamera}>
                <Icon icon={Cctv} size="sm" />
                {clip.cameraName}
                <Badge variant="subtle">HQ</Badge>
              </span>
            </div>
          </div>
        </li>
      ))}
    </ol>
  );
}

export function CaseClipsSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <>
            <Clips view="list" />
            <Clips view="grid" />
          </>
        ),
        why: "each clip shows Bullseye's picture of it, beside its row on the line or across the top of its card in the grid; a click on the picture plays the clip, and the row's Play is the same action for the keyboard.",
      }}
      bad={{
        example: <WordsOnly />,
        why: 'a long case of times and camera names only: the clip that matters is found by playing them one by one.',
      }}
    />
  );
}
