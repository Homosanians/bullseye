import { Suspense, lazy, useEffect, useSyncExternalStore } from 'react';
import styles from './App.module.css';
import { ErrorBoundary } from './components/ErrorBoundary';
import { IconRail, type RailItem } from './components/IconRail';
import { TopBar } from './components/TopBar';
import { AREAS, DEFAULT_AREA_ID, areaHref, type Area } from './screens/areas';

/*
 * The component gallery is a development page. Only a build made with VITE_GALLERY=1
 * (development and e2e) has it: the flag is replaced at build time, so in any other
 * build this import is dead code and the gallery is not in the bundle.
 */
const Gallery =
  import.meta.env.VITE_GALLERY === '1'
    ? lazy(async () => ({ default: (await import('./screens/Gallery')).Gallery }))
    : null;

export interface Route {
  /** The first segment: which area. Empty or unknown means the default area. */
  areaId: string;
  /** Everything after it, handed to the area's screen. */
  path: string;
}

/** `#/devices/gate/streams` is the area `devices` and the path `gate/streams`. */
export function parseRoute(hash: string): Route {
  const [areaId = '', ...rest] = hash.replace(/^#\/?/, '').split('/');
  return { areaId, path: rest.join('/') };
}

function subscribeToHash(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function toRailItems(group: Area['group']): RailItem[] {
  return AREAS.filter((area) => area.group === group).map((area) => ({
    id: area.id,
    label: area.label,
    icon: area.icon,
    href: areaHref(area.id),
  }));
}

const MAIN_ITEMS = toRailItems('main');
const FOOTER_ITEMS = toRailItems('footer');

/** The app shell: top bar, icon rail and the current area's screen. */
export function App() {
  const hash = useSyncExternalStore(subscribeToHash, () => window.location.hash);
  const { areaId, path } = parseRoute(hash);
  // The gallery has a route but no rail entry.
  const showGallery = Gallery !== null && areaId === 'gallery';
  const area = showGallery
    ? undefined
    : (AREAS.find((candidate) => candidate.id === areaId) ??
      AREAS.find((candidate) => candidate.id === DEFAULT_AREA_ID));
  const title = showGallery ? 'Components' : (area?.label ?? '');
  const Screen = area?.screen;

  useEffect(() => {
    document.title = `${title} · Bullseye`;
  }, [title]);

  return (
    <div className={styles.shell}>
      <TopBar siteName="Home" userName="Admin" className={styles.topbar} />
      <IconRail items={MAIN_ITEMS} footerItems={FOOTER_ITEMS} activeId={area?.id ?? null} />
      <main className={styles.main}>
        <h1 className="sr-only">{title}</h1>
        {/* A screen that throws must not take the shell with it; another area starts clean. */}
        <ErrorBoundary key={area?.id ?? 'gallery'}>
          {Gallery && showGallery && (
            <Suspense fallback={null}>
              <Gallery />
            </Suspense>
          )}
          {area && Screen && <Screen area={area} path={path} />}
        </ErrorBoundary>
      </main>
    </div>
  );
}
