import { Cctv, Download, X } from 'lucide-react';
import { useMemo } from 'react';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { CaseClip } from '../api/types';
import { Badge } from '../components/Badge';
import { Icon } from '../components/Icon';
import { ClipRow, type ClipsView } from '../screens/cases/CasePage';
import type { QualityChoice } from '../screens/cases/clipQualities';
import { SavedText } from '../screens/cases/SavedText';
import { formatMoment, formatSpan } from '../screens/cases/caseText';
import { mockStillFetch } from '../search/mockStills';
import { StillLoader, StillLoaderContext } from '../search/stills';
import addToCaseStyles from '../screens/cases/addToCase.module.css';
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

const OWN: QualityChoice = { stream: 'main', reason: 'own' };

/** The case's clips as the page draws them: the real rows, on the demo box's stills. */
function Clips({
  view,
  choiceOf = () => OWN,
}: {
  view: ClipsView;
  /** The quality kept of each clip; its own HQ unless said. */
  choiceOf?: (clip: CaseClip) => QualityChoice;
}) {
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
              choice={choiceOf(clip)}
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

/** A clip's head as `ClipRow` draws it: the date, and under it one muted line of length, camera, quality. */
function ClipHead({ clip, quality = 'HQ' }: { clip: CaseClip; quality?: 'HQ' | 'LQ' }) {
  return (
    <div className={cases.clipHead}>
      <div className={cases.clipTime}>
        <time dateTime={clip.start}>{formatMoment(clip.start)}</time>
        <span className={cases.clipMeta}>
          <span>{formatSpan(clip.start, clip.end)}</span>
          <span className={cases.clipCamera}>
            <Icon icon={Cctv} size="sm" />
            <span className={cases.clipCameraName} title={clip.cameraName}>
              {clip.cameraName}
            </span>
          </span>
          <Badge variant="subtle">{quality}</Badge>
        </span>
      </div>
      <div className={cases.clipActions}>
        <button type="button" className={cases.clipPlay} onClick={noop}>
          Play
        </button>
        <button type="button" className={cases.iconButton} aria-label="Download" onClick={noop}>
          <Icon icon={Download} />
        </button>
        <button type="button" className={cases.iconButton} aria-label="Remove" onClick={noop}>
          <Icon icon={X} />
        </button>
      </div>
    </div>
  );
}

/** The head before 2026-11-23: the camera and its badge floating on the date's row, on another baseline. */
function CrookedHead({ clip }: { clip: CaseClip }) {
  return (
    <div className={cases.clipHead} style={{ flexWrap: 'wrap' }}>
      <div className={cases.clipTime} style={{ flex: 'none' }}>
        <time dateTime={clip.start}>{formatMoment(clip.start)}</time>
        <span className={cases.clipMeta}>{formatSpan(clip.start, clip.end)}</span>
      </div>
      <span className={cases.clipCamera}>
        <Icon icon={Cctv} size="sm" />
        {clip.cameraName}
        <Badge variant="subtle">HQ</Badge>
      </span>
      <button
        type="button"
        className={cases.clipPlay}
        style={{ marginLeft: 'auto' }}
        onClick={noop}
      >
        Play
      </button>
    </div>
  );
}

const LONG_NAME: CaseClip = {
  ...(CLIPS[0] as CaseClip),
  id: 'ds-long',
  cameraName: 'Dune and side gate by the gantry',
};

/** The clip's head: one place for each fact at every width, a long camera name shortened. */
export function CaseClipHeadSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <div className={cases.clipBody} style={{ maxWidth: 'var(--size-case-card)' }}>
            <ClipHead clip={CLIPS[0] as CaseClip} />
            <ClipHead clip={LONG_NAME} />
          </div>
        ),
        why: 'the date on the first line; its length, the camera and the quality kept on one muted line under it; the actions at the right. A long camera name is shortened on that line, its whole name the tooltip.',
      }}
      bad={{
        example: (
          <div className={cases.clipBody} style={{ maxWidth: 'var(--size-case-card)' }}>
            <CrookedHead clip={LONG_NAME} />
          </div>
        ),
        why: "the camera and its badge on the date's row, on another baseline and height: at some widths they wrap and float mid-line between the date and the actions.",
      }}
    />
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
            <ClipHead clip={clip} />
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

/** The second clip has only LQ left: its HQ aged out. */
const lqOnly = (clip: CaseClip): QualityChoice =>
  clip.id === 'ds-2' ? { stream: 'sub', reason: 'missing' } : OWN;

/** Cards before 2026-11-23: a sentence under the LQ card's actions that the badge already says. */
function RepeatedQuality() {
  return (
    <ol className={cases.clipGrid}>
      {CLIPS.map((clip) => (
        <li key={clip.id} className={cases.clipCard}>
          <div className={cases.clipBody}>
            <ClipHead clip={clip} quality={clip.id === 'ds-2' ? 'LQ' : 'HQ'} />
            {clip.id === 'ds-2' && (
              <p className={addToCaseStyles.hint}>Only standard quality is kept for this clip.</p>
            )}
            <SavedText
              label={`Note for the clip from ${clip.cameraName}`}
              placeholder="Describe what this clip shows"
              value={clip.note}
              onSave={quiet}
            />
          </div>
        </li>
      ))}
    </ol>
  );
}

/** The quality a clip has left: on its badge, whose tip says why; the cards stay level. */
export function CaseClipQualitySpecimen() {
  return (
    <DoDont
      good={{
        example: <Clips view="grid" choiceOf={lqOnly} />,
        why: "the LQ badge of a clip whose HQ aged out is the explanation's place: a hover, the focus or a tap on it says that only standard quality is kept. Every card's note starts at the same height.",
      }}
      bad={{
        example: <RepeatedQuality />,
        why: "a sentence under the actions that repeats the quality badge: it says LQ twice and pushes that card's note below its neighbours'.",
      }}
    />
  );
}
