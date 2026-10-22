import { Suspense, lazy, useEffect, useRef, useSyncExternalStore } from 'react';
// Registers the leave guard's address listener before the shell subscribes to the address.
import { navigate, parseRoute } from './navigation';
import styles from './App.module.css';
import { cx } from './components/cx';
import { ErrorBoundary } from './components/ErrorBoundary';
import { BottomNav } from './components/BottomNav';
import { IconRail, type RailItem } from './components/IconRail';
import { PHONE_QUERY, useMediaQuery } from './components/useMediaQuery';
import { ThemeToggle } from './components/ThemeToggle';
import { TopBar } from './components/TopBar';
import type { Session } from './api/types';
import { AREAS, DEFAULT_AREA_ID, areaHref, type Area } from './screens/areas';
import { atIn } from './screens/liveAddress';
import { HealthIndicator } from './screens/HealthIndicator';
import { isSearchShortcut, requestSearch } from './screens/settings/search/shortcut';
import { MoreAccount } from './screens/MoreAccount';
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

function subscribeToFullscreen(onChange: () => void) {
  document.addEventListener('fullscreenchange', onChange);
  return () => {
    document.removeEventListener('fullscreenchange', onChange);
  };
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

/**
 * What the phone's bottom bar holds, in the rail's order; the fifth place is More. The rest of
 * the rail (the other main areas, then settings and logs) is what More lists.
 */
const BAR_AREA_IDS = ['live', 'timeline', 'search', 'devices'];
const ALL_ITEMS = [...MAIN_ITEMS, ...FOOTER_ITEMS];
const BAR_ITEMS = BAR_AREA_IDS.flatMap((id) => ALL_ITEMS.filter((item) => item.id === id));
const MORE_ITEMS = ALL_ITEMS.filter((item) => !BAR_AREA_IDS.includes(item.id));

/** The app shell: top bar, icon rail and the current area's screen. */
export function App({
  session = { state: 'signedIn', userName: 'Admin' },
  onSignOut = () => undefined,
}: {
  session?: Session;
  onSignOut?: () => void;
}) {
  const phone = useMediaQuery(PHONE_QUERY);
  // Fullscreen video has the whole screen: the bottom bar steps aside.
  const fullscreen = useSyncExternalStore(subscribeToFullscreen, () =>
    Boolean(document.fullscreenElement),
  );
  const hash = useSyncExternalStore(subscribeToHash, () => window.location.hash);
  const { areaId, path } = parseRoute(hash);
  // The gallery has a route but no rail entry.
  const showGallery = Gallery !== null && areaId === 'gallery';
  const area = showGallery
    ? undefined
    : (AREAS.find((candidate) => candidate.id === areaId) ??
      AREAS.find((candidate) => candidate.id === DEFAULT_AREA_ID));
  // The one-camera view in Playback (`?at=`) is the Recordings place, though its address is the live area's.
  const activeId = area?.id === 'live' && atIn(path) !== null ? 'timeline' : (area?.id ?? null);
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
    <div className={cx(styles.shell, phone && styles.phone)}>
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
      {/* On a phone the bar says where you are; the theme and the account are in More. */}
      <TopBar siteName={phone ? title : 'Home'} className={styles.topbar}>
        <HealthIndicator />
        {!phone && <ThemeToggle />}
        {!phone && <UserMenu userName={session.userName ?? ''} onSignOut={onSignOut} />}
      </TopBar>
      {!phone && (
        <IconRail items={MAIN_ITEMS} footerItems={FOOTER_ITEMS} activeId={activeId} />
      )}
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
      {phone && !fullscreen && (
        <BottomNav
          items={BAR_ITEMS}
          moreItems={MORE_ITEMS}
          activeId={activeId}
          more={<MoreAccount userName={session.userName ?? ''} onSignOut={onSignOut} />}
        />
      )}
    </div>
  );
}
