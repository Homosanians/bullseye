import { Suspense, lazy, useEffect, useRef, useSyncExternalStore } from 'react';
// Registers the leave guard's address listener before the shell subscribes to the address.
import './navigation';
import styles from './App.module.css';
import { ErrorBoundary } from './components/ErrorBoundary';
import { IconRail, type RailItem } from './components/IconRail';
import { ThemeToggle } from './components/ThemeToggle';
import { TopBar } from './components/TopBar';
import type { Session } from './api/types';
import { AREAS, DEFAULT_AREA_ID, areaHref, type Area } from './screens/areas';
import { HealthIndicator } from './screens/HealthIndicator';
import { UserMenu } from './screens/UserMenu';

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

/**
 * `#/devices/gate/streams` is the area `devices` and the path `gate/streams`. A query stays
 * with the path: `#/devices?status=offline` is the area `devices` and the path `?status=offline`.
 */
export function parseRoute(hash: string): Route {
  const route = hash.replace(/^#\/?/, '');
  const queryAt = route.indexOf('?');
  const where = queryAt < 0 ? route : route.slice(0, queryAt);
  const query = queryAt < 0 ? '' : route.slice(queryAt);
  const [areaId = '', ...rest] = where.split('/');
  return { areaId, path: rest.join('/') + query };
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
export function App({
  session = { state: 'signedIn', userName: 'Admin' },
  onSignOut = () => undefined,
}: {
  session?: Session;
  onSignOut?: () => void;
}) {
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
  const main = useRef<HTMLElement>(null);

  useEffect(() => {
    document.title = `${title} · Bullseye`;
  }, [title]);

  return (
    <div className={styles.shell}>
      {/* The address is the router, so the link must not navigate: it only moves the focus. */}
      <a
        href="#main"
        className={styles.skipLink}
        onClick={(event) => {
          event.preventDefault();
          main.current?.focus();
        }}
      >
        Skip to content
      </a>
      <TopBar siteName="Home" className={styles.topbar}>
        <HealthIndicator />
        <ThemeToggle />
        <UserMenu userName={session.userName ?? ''} onSignOut={onSignOut} />
      </TopBar>
      <IconRail items={MAIN_ITEMS} footerItems={FOOTER_ITEMS} activeId={area?.id ?? null} />
      <main ref={main} tabIndex={-1} className={styles.main}>
        <h1 className="sr-only">{title}</h1>
        {/* A screen that throws must not take the shell with it; another area starts clean. */}
        <ErrorBoundary key={area?.id ?? 'gallery'}>
          {Gallery && showGallery && (
            <Suspense fallback={null}>
              <Gallery path={path} />
            </Suspense>
          )}
          {area && Screen && <Screen area={area} path={path} />}
        </ErrorBoundary>
      </main>
    </div>
  );
}
