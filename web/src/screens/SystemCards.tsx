import {
  ChevronRight,
  CircleCheck,
  PanelLeftClose,
  PanelLeftOpen,
  TriangleAlert,
} from 'lucide-react';
import { useEffect, useId, useMemo, useRef, useState, type ReactNode } from 'react';
import { useApi } from '../api/context';
import { usePermissions } from '../api/permissions';
import type { Device, Health } from '../api/types';
import { Badge } from '../components/Badge';
import { BottomSheet } from '../components/BottomSheet';
import { Icon } from '../components/Icon';
import { InfoTip } from '../components/InfoTip';
import { TitleCount } from '../components/TitleCount';
import {
  cameraStates,
  formatAge,
  isStorageAlert,
  noResolutionKnown,
  oldestStart,
  resolutionCounts,
  stateHrefs,
  storageLine,
} from './dashboardFacts';
import { resolutionLabel } from './devices/deviceFilters';
import { STATUS_LABEL } from './format';
import { coverageFailed, coverageServed } from './coverageServed';
import styles from './screens.module.css';
import { useNow } from './useNow';
import { useZoneClock } from './useZoneClock';

/** A stable empty list: the hook's key does not change with each render. */
const NO_IDS: readonly string[] = [];

/** Health is read again this often: the storage line moves slowly. */
export const HEALTH_REFRESH_MS = 30_000;
/** The oldest recording is asked for again this often: retention moves it by the hour. */
export const OLDEST_REFRESH_MS = 5 * 60_000;
/** Where the column remembers, per browser, whether it is folded. */
/** How far from the grid's left edge the pointer reveals the folded column's button. */
const EDGE_PX = 24;
export const CARDS_STORAGE_KEY = 'bullseye.live.systemCards';

/** Builds made with the mocked box say that what the cards show is made up. */
const DEMO = import.meta.env.VITE_API_MOCK === '1';

function readFolded(): boolean {
  try {
    return window.localStorage.getItem(CARDS_STORAGE_KEY) === 'folded';
  } catch {
    return false;
  }
}

function writeFolded(folded: boolean): void {
  try {
    window.localStorage.setItem(CARDS_STORAGE_KEY, folded ? 'folded' : 'open');
  } catch {
    // A private window or blocked storage: the column is simply open next time.
  }
}

/** The health report, or null while it is not known (not asked yet, or the call failed). */
function useHealth(): Health | null {
  const api = useApi();
  const [health, setHealth] = useState<Health | null>(null);
  useEffect(() => {
    let current = true;
    const read = () => {
      api.getHealth().then(
        (answer) => {
          if (current) setHealth(answer);
        },
        () => {
          if (current) setHealth(null);
        },
      );
    };
    read();
    const timer = setInterval(read, HEALTH_REFRESH_MS);
    return () => {
      current = false;
      clearInterval(timer);
    };
  }, [api]);
  return health;
}

/**
 * The start of the oldest recording of any camera, from each camera's footage extent (one search
 * of the box's index per camera); null while it is not known. A box that does
 * not serve the recordings index (it answers 404 for the route) is not asked again while the
 * page lives (coverageServed.ts).
 */
function useOldest(deviceIds: readonly string[]): number | null {
  const api = useApi();
  const [oldest, setOldest] = useState<number | null>(null);
  const key = deviceIds.join('\n');
  useEffect(() => {
    const ids = key === '' ? [] : key.split('\n');
    let current = true;
    const read = () => {
      if (!coverageServed(api) || ids.length === 0) {
        setOldest(null);
        return;
      }
      void Promise.allSettled(ids.map((id) => api.getFootageExtent(id))).then((answers) => {
        if (!current) return;
        const extents = answers.flatMap((answer) =>
          answer.status === 'fulfilled' ? [answer.value] : [],
        );
        if (extents.length === 0) {
          // Not one camera answered: a 404 is the route, not a camera.
          for (const answer of answers) {
            if (answer.status === 'rejected') coverageFailed(api, answer.reason);
          }
          setOldest(null);
          return;
        }
        setOldest(oldestStart(extents));
      });
    };
    read();
    const timer = setInterval(read, OLDEST_REFRESH_MS);
    return () => {
      current = false;
      clearInterval(timer);
    };
  }, [api, key]);
  return oldest;
}

/** The storage line: a link to the storage settings, or, without an address, the same facts as text. */
function StorageLine({
  href,
  label,
  children,
}: {
  href: string | undefined;
  label: string;
  children: ReactNode;
}) {
  if (href === undefined) {
    return (
      <div className={styles.cardStorage} role="group" aria-label={label}>
        {children}
      </div>
    );
  }
  return (
    <a href={href} className={styles.cardStorage} aria-label={label}>
      {children}
    </a>
  );
}

// The words are the Devices page's (STATUS_LABEL), so a state reads the same in both.
const STATE_WORDS = {
  online: STATUS_LABEL.online,
  connecting: STATUS_LABEL.connecting,
  unreachable: STATUS_LABEL.unreachable,
  needsAttention: STATUS_LABEL['needs-attention'],
  disabled: STATUS_LABEL.disabled,
  unknown: STATUS_LABEL.unknown,
  alerts: 'With warnings',
} as const;

/** Online and Unreachable are always listed; the rest only while a camera is in them. */
const ALWAYS_LISTED = new Set<keyof typeof STATE_WORDS>([
  'online',
  'unreachable',
  'needsAttention',
]);
const STATE_ORDER = [
  'online',
  'connecting',
  'unreachable',
  'needsAttention',
  'disabled',
  'unknown',
] as const;

/**
 * The live dashboard's left column: system cards beside the grid. Each card is drawn only
 * when the box answers what it shows. Folded or open is remembered per browser; on a phone the
 * column is behind a button above the grid, closed at first. With `sheet` (a phone's grid with
 * its standing timeline, where nothing above the cameras may push the scale away) there is no
 * button or column in the page: the header's "⋯" opens the same cards in a sheet.
 */
export function SystemCards({
  devices,
  sheet,
}: {
  devices: readonly Device[];
  sheet?: { open: boolean; onClose: () => void };
}) {
  const columnId = useId();
  const [folded, setFolded] = useState(readFolded);
  const [phoneOpen, setPhoneOpen] = useState(false);
  const now = useNow();
  const clock = useZoneClock();
  const health = useHealth();
  const ids = useMemo(() => devices.map((device) => device.id), [devices]);
  // The oldest recording is a fact about Playback: a user without it neither sees it nor makes the calls.
  const { has, isAdmin } = usePermissions();
  const canPlay = has('playback');
  const oldest = useOldest(canPlay ? ids : NO_IDS);

  const storage = health?.storage ?? null;
  // An info alert (short recording history) is worth knowing and is no trouble with the storage.
  const storageAlert =
    health?.alerts.some((alert) => alert.severity !== 'info' && isStorageAlert(alert.kind)) ??
    false;
  const line = storage === null ? null : storageLine(storage, storageAlert);
  const states = cameraStates(devices, health);
  const hrefs = stateHrefs();
  const resolutions = resolutionCounts(devices);

  // Folded, the expand button shows while the pointer is over the left edge of the grid, which
  // the column (no width of its own) sits at. Tracked here because the strip is no element: the
  // tiles under it must keep their clicks and their hover.
  const column = useRef<HTMLDivElement>(null);
  const foldButton = useRef<HTMLButtonElement>(null);
  const [atEdge, setAtEdge] = useState(false);
  useEffect(() => {
    if (!folded) return;
    const onMove = (event: PointerEvent) => {
      const box = column.current?.getBoundingClientRect();
      // The strip is at the grid's edge, which is the column's own edge unless the time
      // scroller lies between them (Task 78): where the button is, is where the edge is.
      const left = foldButton.current?.getBoundingClientRect().left ?? box?.left ?? 0;
      setAtEdge(
        box !== undefined &&
          event.clientX >= left &&
          event.clientX <= left + EDGE_PX &&
          event.clientY >= box.top &&
          event.clientY <= box.bottom,
      );
    };
    document.addEventListener('pointermove', onMove);
    return () => {
      document.removeEventListener('pointermove', onMove);
      setAtEdge(false);
    };
  }, [folded]);

  const fold = (next: boolean) => {
    setFolded(next);
    writeFolded(next);
  };

  const cards = (
    <aside id={columnId} className={styles.cards} aria-label="System status">
      <section className={styles.systemCard} aria-label="Clock and recorder">
        <p className={styles.cardClock}>
          <time dateTime={new Date(now).toISOString()}>{clock.clock(now)}</time>
        </p>
        {DEMO && (
          <p className={styles.cardDemo}>
            <Badge variant="subtle">Demo data</Badge>
            <span>Made-up figures of the demo server.</span>
          </p>
        )}
        {line !== null && (
          <StorageLine
            href={isAdmin ? '#/settings/storage' : undefined}
            label={`${line.tone === 'success' ? 'Storage working' : 'Storage needs attention'}. Recordings use ${line.used} of the ${line.limit} space limit${line.capped ? ', limited by free space' : ''}.${isAdmin ? ' Storage settings' : ''}`}
          >
            <span className={styles.cardStorageMark} data-tone={line.tone}>
              <Icon icon={line.tone === 'success' ? CircleCheck : TriangleAlert} size="sm" />
            </span>
            <span className={styles.cardStorageText}>
              {line.used} of {line.limit} limit{line.capped ? ' (limited by free space)' : ''}
            </span>
            {isAdmin && <Icon icon={ChevronRight} size="sm" className={styles.cardChevron} />}
          </StorageLine>
        )}
        {oldest !== null && (
          <dl className={styles.cardFacts}>
            <div className={styles.cardFact}>
              <dt>Oldest recording</dt>
              <dd>{formatAge(Math.max(0, now - oldest))}</dd>
            </div>
          </dl>
        )}
      </section>
      {devices.length > 0 && (
        <section className={styles.systemCard} aria-labelledby={`${columnId}-cameras`}>
          <div className={styles.cardTitleLine}>
            <h2 id={`${columnId}-cameras`} className={styles.cardTitle}>
              <TitleCount title="Cameras" count={devices.length} />
            </h2>
            <InfoTip about="Cameras">With warnings also counts cameras listed above.</InfoTip>
          </div>
          <ul className={styles.cardStates}>
            {[
              ...STATE_ORDER.filter((state) => ALWAYS_LISTED.has(state) || states[state] > 0),
              'alerts' as const,
            ].map((state) => (
              <li key={state}>
                <a
                  href={hrefs[state]}
                  className={styles.cardState}
                  // The state's colour only while a camera is in it: a zero needs no attention.
                  data-state={states[state] > 0 ? state : undefined}
                  aria-label={`${states[state]} ${STATE_WORDS[state]}`}
                >
                  <span className={styles.cardStateCount}>{states[state]}</span>
                  <span>{STATE_WORDS[state]}</span>
                </a>
              </li>
            ))}
          </ul>
          {!noResolutionKnown(devices) && (
            <>
              <h3 id={`${columnId}-resolution`} className={styles.cardSubtitle}>
                By resolution
              </h3>
              <ul className={styles.cardChips} aria-labelledby={`${columnId}-resolution`}>
                {resolutions.classes.map(({ name, count }) => (
                  <li key={name} className={styles.cardChip}>
                    <span className={styles.cardChipName}>{name}</span>
                    <span aria-hidden="true">×{count}</span>
                    <span className="sr-only">: {count}</span>
                  </li>
                ))}
                {resolutions.unknown > 0 && (
                  <li className={styles.cardChip}>
                    <span className={styles.cardChipName}>{resolutionLabel('unknown')}</span>
                    <span aria-hidden="true">×{resolutions.unknown}</span>
                    <span className="sr-only">: {resolutions.unknown}</span>
                  </li>
                )}
              </ul>
            </>
          )}
        </section>
      )}
    </aside>
  );

  if (sheet !== undefined) {
    return sheet.open ? (
      <BottomSheet title="System status" onClose={sheet.onClose}>
        {cards}
      </BottomSheet>
    ) : null;
  }

  return (
    <div
      ref={column}
      className={styles.cardsColumn}
      data-edge={folded && atEdge ? '' : undefined}
      data-folded={folded ? '' : undefined}
      // The grid's time scroller lies between this column and the pictures when there are cameras.
      data-scroller={devices.length > 0 ? '' : undefined}
      data-phone-open={phoneOpen ? '' : undefined}
    >
      <button
        type="button"
        className={styles.cardsPhoneToggle}
        aria-expanded={phoneOpen}
        aria-controls={columnId}
        onClick={() => {
          setPhoneOpen((open) => !open);
        }}
      >
        System status
      </button>
      <button
        ref={foldButton}
        type="button"
        className={styles.cardsFold}
        aria-expanded={!folded}
        aria-controls={columnId}
        aria-label={folded ? 'Show system status' : 'Hide system status'}
        title={folded ? 'Show system status' : 'Hide system status'}
        onClick={() => {
          fold(!folded);
        }}
      >
        <Icon icon={folded ? PanelLeftOpen : PanelLeftClose} />
      </button>
      {cards}
    </div>
  );
}
