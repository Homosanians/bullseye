import {
  Suspense,
  lazy,
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  useSyncExternalStore,
} from 'react';
// Registers the leave guard's address listener before the shell subscribes to the address.
import { currentHash, navigate, parseRoute, replaceAddress } from './navigation';
import styles from './App.module.css';
import { ConnectionAnnouncer, ConnectionBar } from './components/ConnectionBar';
import { UpdateNotice } from './components/UpdateNotice';
import { cx } from './components/cx';
import { ErrorBoundary } from './components/ErrorBoundary';
import { BottomNav } from './components/BottomNav';
import { IconRail, type RailItem } from './components/IconRail';
import { PHONE_QUERY, useMediaQuery } from './components/useMediaQuery';
import { ThemeToggle } from './components/ThemeToggle';
import { ModeButton } from './components/ModeButton';
import { TopBar } from './components/TopBar';
import { TopBarSlotsProvider, useTopBarSlotTargets } from './components/TopBarSlots';
import { featureLevel } from './api/featureAccess';
import { MeContext, meets } from './api/permissions';
import { useApi } from './api/context';
import { followAccountTheme } from './theme';
import { PERMISSIONS, type Me, type Session } from './api/types';
import {
  AREAS,
  DEFAULT_AREA_ID,
  areaHref,
  preloadScreens,
  preferencesRedirect,
  redirectOf,
  type Area,
} from './screens/areas';
import { atIn } from './screens/liveAddress';
import { NotFound } from './screens/NotFound';
import { ScreenPending } from './screens/ScreenPending';
import { HealthIndicator } from './screens/HealthIndicator';
import { isSearchShortcut, requestSearch } from './screens/settings/search/shortcut';
import { MoreAccount } from './screens/MoreAccount';
import { modulesOn, useModules } from './modules/useModules';
import { ModulePage } from './modules/ModulePage';
import type { LatePasswordAnswer } from './screens/ChangePassword';
import { LatePasswordToast } from './screens/LatePasswordAnswer';
import { UserMenu, type UserMenuProps } from './screens/UserMenu';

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

/**
 * Whether the user may open the area: they hold what it needs, they view its feature (if any;
 * permissions layer 1), and its module (if any) is on.
 */
function opens(area: Area, me: Me | null, on: ReadonlySet<string>): boolean {
  return (
    meets(me, area.needs) &&
    (area.feature === undefined || featureLevel(me, area.feature) !== 'none') &&
    (area.module === undefined || on.has(area.module))
  );
}

/** The rail's items for a group: the areas the user may open. */
function toRailItems(group: Area['group'], me: Me | null, on: ReadonlySet<string>): RailItem[] {
  return AREAS.filter((area) => area.group === group && opens(area, me, on)).map((area) => ({
    id: area.id,
    label: area.label,
    icon: area.icon,
    href: areaHref(area.id),
  }));
}

/**
 * What the phone's bottom bar holds, in the rail's order; the last place is More. The rest of
 * the rail (the other main areas, then settings and logs) is what More lists. Events took the
 * places of Alerts and Search; Devices moves up from More into the freed place.
 */
const BAR_AREA_IDS = ['live', 'events', 'timeline', 'devices'];

/** Who the shell is for when it is given no session: every permission, as the first account has. */
const FULL_ME: Me = {
  id: 'admin',
  name: 'Admin',
  email: null,
  level: 'full',
  permissions: [...PERMISSIONS],
  isAdmin: true,
  mustChangePassword: false,
};

/** Runs `run` once the page is idle (a timer where the browser has no idle callback). */
function whenIdle(run: () => void): () => void {
  if (typeof window.requestIdleCallback === 'function') {
    const id = window.requestIdleCallback(run);
    return () => {
      window.cancelIdleCallback(id);
    };
  }
  const id = window.setTimeout(run, 2000);
  return () => {
    window.clearTimeout(id);
  };
}

/** The shell's top bar, with the slots the current screen can fill. */
function ShellTopBar({
  siteName,
  phone,
  userName,
  me,
  onSignOut,
  onLatePassword,
}: {
  siteName: string;
  phone: boolean;
  userName: string;
  me: Me | null;
  onSignOut: () => void;
  onLatePassword: UserMenuProps['onLatePassword'];
}) {
  const slots = useTopBarSlotTargets();
  return (
    <TopBar
      siteName={siteName}
      className={styles.topbar}
      // The account is the bar's far right end, after the screen's View options and Full screen.
      account={
        !phone && (
          <UserMenu
            userName={userName}
            me={me}
            onSignOut={onSignOut}
            onLatePassword={onLatePassword}
          />
        )
      }
      {...slots}
    >
      {/* Home or Away, before the health: a mode, never drawn as a status. */}
      <ModeButton />
      <HealthIndicator />
      {!phone && <ThemeToggle />}
    </TopBar>
  );
}

/** The app shell: top bar, icon rail and the current area's screen. */
export function App({
  session = { state: 'signedIn', userName: 'Admin', me: FULL_ME },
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
  const hash = useSyncExternalStore(subscribeToHash, currentHash);
  const route = parseRoute(hash);
  // An old address (a renamed area, the Alerts and Search pages Events replaced) opens the new
  // one, and the address says so: the same results, without a new history entry.
  const me = session.me;
  const redirect =
    redirectOf(route.areaId, route.path) ?? preferencesRedirect(route.areaId, me?.isAdmin ?? null);
  const target = redirect === null ? route : parseRoute(redirect);
  const areaId = target.areaId;
  const path = target.path;
  // Before the screen's own effects, so that a screen that writes its address (Events names its
  // list) has the last word.
  useLayoutEffect(() => {
    if (redirect === null) return;
    replaceAddress(redirect);
  }, [redirect]);
  // The gallery has a route but no rail entry.
  const showGallery = Gallery !== null && areaId === 'gallery';
  const modules = useModules();
  const on = useMemo(() => modulesOn(modules), [modules]);
  // The rail, the bottom bar and More list only what the user may open.
  const { mainItems, footerItems, barItems, moreItems } = useMemo(() => {
    const main = toRailItems('main', me, on);
    const footer = toRailItems('footer', me, on);
    const all = [...main, ...footer];
    return {
      mainItems: main,
      footerItems: footer,
      barItems: BAR_AREA_IDS.flatMap((id) => all.filter((item) => item.id === id)),
      moreItems: all.filter((item) => !BAR_AREA_IDS.includes(item.id)),
    };
  }, [me, on]);
  const found = showGallery
    ? undefined
    : (AREAS.find((candidate) => candidate.id === areaId) ??
      AREAS.find((candidate) => candidate.id === DEFAULT_AREA_ID));
  // An area the user may not open is a page that is not there: a typed address does not reveal it.
  // Signed in, but who is not known yet: no screen and no Not found until they are, so a Settings
  // address never shows a person who is not an admin a page that is not there.
  const meId = me?.id ?? null;
  const meTheme = me?.theme ?? null;
  const admin = me?.isAdmin ?? false;
  const waiting = session.state === 'signedIn' && meId === null;
  const refused = found !== undefined && !opens(found, me, on);
  const area = refused || waiting ? undefined : found;
  // The one-camera view in Playback (`?at=`) is the Recordings place, though its address is the live area's.
  const activeId =
    area?.id === 'live' && atIn(path) !== null && meets(me, 'playback')
      ? 'timeline'
      : (area?.id ?? null);
  // The title is the place's: Recordings for the one-camera view in Playback, as the bar says.
  const shownArea =
    activeId === null ? area : (AREAS.find((candidate) => candidate.id === activeId) ?? area);
  const title = showGallery ? 'Components' : refused ? 'Not found' : (shownArea?.label ?? '');
  const Screen = area?.screen;
  const main = useRef<HTMLElement>(null);
  const [latePassword, setLatePassword] = useState<LatePasswordAnswer | null>(null);

  useEffect(() => {
    document.title = `${title} – Bullseye`;
  }, [title]);

  // Once the first screen is drawn, the likely next screens' code is fetched while nothing else runs.
  useEffect(() => whenIdle(preloadScreens), []);

  // The theme follows the signed-in account, from the session's copy before the first paint; the
  // browser's own choice from before moves to the first account once.
  const api = useApi();
  useLayoutEffect(() => {
    if (meId === null) return;
    return followAccountTheme(
      {
        read: () => api.getPreferences(),
        save: (theme) => api.putPreferences({ theme }),
      },
      { id: meId, theme: meTheme },
    );
  }, [api, meId, meTheme]);

  // Ctrl+K (Cmd+K) anywhere: the settings search, ready to type in. Not over a dialog. Settings is
  // an admin's, so for anyone else the keys do nothing.
  useEffect(() => {
    function onKeyDown(event: KeyboardEvent) {
      if (!admin || !isSearchShortcut(event) || event.defaultPrevented) return;
      if (document.querySelector('[aria-modal="true"]')) return;
      event.preventDefault();
      requestSearch();
      if (parseRoute(window.location.hash).areaId !== 'settings') navigate(areaHref('settings'));
    }
    window.addEventListener('keydown', onKeyDown);
    return () => {
      window.removeEventListener('keydown', onKeyDown);
    };
  }, [admin]);

  return (
    <MeContext value={me}>
      <TopBarSlotsProvider>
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
          <ShellTopBar
            siteName={phone ? title : 'Home'}
            phone={phone}
            userName={session.userName ?? ''}
            me={me}
            onSignOut={onSignOut}
            onLatePassword={setLatePassword}
          />
          {/* While Bullseye cannot be reached (on a phone; wider, the top bar says it), or came back
              updated: one calm word for every screen, and one live region that says it once. Else,
              to an admin, a newer release (UpdateNotice), which says nothing while the connection
              has the strip: one strip at a time. The strip has a row of its own, always there and
              empty while all is well, so the screen starts under it and never sits beneath it. */}
          <div className={styles.notice}>
            <ConnectionBar />
            <UpdateNotice />
          </div>
          <ConnectionAnnouncer />
          {!phone && <IconRail items={mainItems} footerItems={footerItems} activeId={activeId} />}
          <main ref={main} tabIndex={-1} className={styles.main}>
            <h1 className="sr-only">{title}</h1>
            {/* A screen that throws must not take the shell with it; another area starts clean. */}
            <ErrorBoundary key={area?.id ?? (refused ? 'not-found' : 'gallery')}>
              {Gallery && showGallery && (
                <Suspense fallback={null}>
                  <Gallery path={path} />
                </Suspense>
              )}
              {/* A screen loads when it is first opened (`screens/areas.ts`, `modules/screens.ts`). */}
              {area && Screen && (
                <Suspense fallback={<ScreenPending label={title} />}>
                  {area.module === undefined ? (
                    <Screen area={area} path={path} />
                  ) : (
                    <ModulePage key={area.module} module={area.module} title={title}>
                      <Screen area={area} path={path} />
                    </ModulePage>
                  )}
                </Suspense>
              )}
              {refused && !waiting && <NotFound />}
            </ErrorBoundary>
          </main>
          {phone && !fullscreen && (
            <BottomNav
              items={barItems}
              moreItems={moreItems}
              activeId={activeId}
              more={
                <MoreAccount
                  userName={session.userName ?? ''}
                  me={me}
                  onSignOut={onSignOut}
                  onLatePassword={setLatePassword}
                />
              }
            />
          )}
          <LatePasswordToast
            answer={latePassword}
            onDismiss={() => {
              setLatePassword(null);
            }}
          />
        </div>
      </TopBarSlotsProvider>
    </MeContext>
  );
}
