import { Suspense, lazy, useEffect, useRef, useSyncExternalStore } from 'react';
// Registers the leave guard's address listener before the shell subscribes to the address.
import { navigate, parseRoute } from './navigation';
import styles from './App.module.css';
import { ErrorBoundary } from './components/ErrorBoundary';
import { IconRail, type RailItem } from './components/IconRail';
import { ThemeToggle } from './components/ThemeToggle';
import { TopBar } from './components/TopBar';
import type { Session } from './api/types';
import { AREAS, DEFAULT_AREA_ID, areaHref, type Area } from './screens/areas';
import { HealthIndicator } from './screens/HealthIndicator';
import { isSearchShortcut, requestSearch } from './screens/settings/search/shortcut';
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

// The route parser lives with the leave guard, which screens use too; it is exported here as well.
export { parseRoute, type Route } from './navigation';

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

  // Ctrl+K (Cmd+K) anywhere: the settings search, ready to type in. Not over a dialog.
  useEffect(() => {
    function onKeyDown(event: KeyboardEvent) {
      if (!isSearchShortcut(event) || event.defaultPrevented) return;
      if (document.querySelector('[aria-modal="true"]')) return;
      event.preventDefault();
      requestSearch();
      if (parseRoute(window.location.hash).areaId !== 'settings') navigate(areaHref('settings'));
    }
    window.addEventListener('keydown', onKeyDown);
    return () => {
      window.removeEventListener('keydown', onKeyDown);
    };
  }, []);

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
