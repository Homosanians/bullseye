import { Suspense, useCallback, useEffect, useId, useMemo, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../api/context';
import { usePermissions } from '../api/permissions';
import { SERVER_MOTION_PATH, eventRecordDefault } from '../api/eventRecordPaths';
import { settingDefault } from '../api/settingDefaults';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { SETTINGS_CAMERA_UNDOCKED_QUERY, SETTINGS_MENU_PAGE_QUERY } from '../breakpoints';
import { useMediaQuery } from '../components/useMediaQuery';
import { navigate, replaceAddress, setNavigationGuard, type NavigationGuard } from '../navigation';
import type { Device, Health } from '../api/types';
import { SearchField } from '../components/SearchField';
import { SettingsLayout, SettingsMenu } from '../components/SettingsLayout';
import { Tabs } from '../components/Tabs';
import { Status } from '../components/Status';
import { describeError } from './errors';
import { areaHref, type ScreenProps } from './areas';
import { lazyPart } from './lazyPart';
import { ScreenPending } from './ScreenPending';
import { CamerasSection, cameraHref } from './settings/CamerasSection';
import { NotificationsSection } from './settings/NotificationsSection';
import { TimeSection } from './settings/TimeSection';
import { IntelligenceSection } from './settings/Intelligence';
import { intelligenceTabHref } from './settings/intelligenceHrefs';
import { intelligenceTabs } from './settings/intelligenceTabs';
import { focusRow, SaveBar, ScopeLoading, SectionForm } from './settings/SectionForm';
import {
  ApiLimitsCard,
  EventsSection,
  GeneralSection,
  RecordingSection,
  SystemSection,
} from './settings/sections';
import { RetentionTab, StorageTab } from './settings/StorageSection';
import styles from './settings/settings.module.css';
import { groupsFor, SECTIONS } from './settings/sectionList';
import { ModulesSection } from './settings/ModulesSection';
import { ModeAutotrackCard } from './settings/ModeAutotrackCard';
import { ModeFiltersCard } from './settings/ModeFiltersCard';
import { ModesSection } from './settings/ModesSection';
import { NetworkSection } from './settings/NetworkSection';
import { globalPaths, sectionPaths, settingPlaces } from './settings/sectionPaths';
import { useModules } from '../modules/useModules';
import { ownsPath, useSettingsScope } from './settings/useSettingsScope';
import { jumpCandidates, searchCardOf, type SearchCard } from './settings/search/catalog';
import { drawnRow, focusCardHeading } from './settings/search/jump';
import {
  focusFirstResult,
  pathsOf,
  SearchResults,
  useSettingsSearch,
} from './settings/search/SearchResults';
import { SEARCH_REQUEST, takeSearchRequest } from './settings/search/shortcut';

export { SECTIONS };

const sectionHref = (id: string) => `${areaHref('settings')}/${id}`;

/** The tabs of Storage & Retention. */
export const STORAGE_TABS = [
  { value: 'storage', label: 'Storage' },
  { value: 'retention', label: 'Retention' },
];

/** The access tokens, whose code is asked for when their section opens: the settings' own is near its budget. */
const ApiSection = lazyPart(async () => ({
  default: (await import('./settings/ApiSection')).ApiSection,
}));

/** The users and their panel, later for the same reason. */
const UsersSection = lazyPart(async () => ({
  default: (await import('./settings/UsersSection')).UsersSection,
}));

type StorageTabId = 'storage' | 'retention';

/** "The unsaved change … is lost." / "The 3 unsaved changes … are lost." */
const lostText = (count: number, where: string) =>
  count === 1
    ? `The unsaved change ${where} is lost.`
    : `The ${count} unsaved changes ${where} are lost.`;

/** `storage/storage?q=disk` is the place `storage/storage` and the search `disk`. */
function splitPath(path: string): { where: string; query: string; asks: string } {
  const at = path.indexOf('?');
  if (at < 0) return { where: path, query: '', asks: '' };
  const asks = path.slice(at + 1);
  return { where: path.slice(0, at), query: new URLSearchParams(asks).get('q') ?? '', asks };
}

/** The address of a settings place with a search: `#/settings/storage/storage?q=disk`. */
const searchAddress = (where: string, query: string) =>
  `${areaHref('settings')}${where === '' ? '' : `/${where}`}${
    query.trim() === '' ? '' : `?q=${encodeURIComponent(query)}`
  }`;

/** A search result chosen: its card, the rows that may take the focus, and where it was chosen. */
interface PendingJump {
  card: SearchCard;
  keys: string[];
  /** The path the jump was made from: another path means the person went elsewhere. */
  from: string;
  /** The setting asked to take the focus (opening a closed Advanced card), if any. */
  asked: string | null;
}

/** A change of address the person is asked about first. */
interface Leaving {
  to: string;
  /**
   * `camera`: the open camera panel's edits are lost; `global`: the settings pages' edits;
   * `users`: the open user panel's; `key`: an access token's key that nobody has yet.
   */
  what: 'camera' | 'global' | 'users' | 'table' | 'key';
}

/**
 * The settings area: a menu of sections and the current section's rows, driven by the settings
 * API. One state per settings layer for the whole area (the global layer here, a camera's in
 * its panel), so every section saves with the layer's current revision. At phone width
 * `#/settings` is the menu as a page of its own; on a wide screen it shows General.
 */
export function Settings({ path = '' }: Partial<ScreenProps>) {
  const { t } = useTranslation('core');
  const api = useApi();
  const { where, query: addressQuery, asks } = splitPath(path);
  const [sectionId = '', sub = '', third = '', fourth = ''] = where.split('/');
  // The search is typed here and written to the address without a history entry per key; a new
  // address (a link, Back) brings its own.
  const [query, setQuery] = useState(addressQuery);
  const [seenPath, setSeenPath] = useState(path);
  if (seenPath !== path) {
    setSeenPath(path);
    setQuery(addressQuery);
  }
  const searchField = useRef<HTMLInputElement>(null);
  /** A result chosen, until its page is drawn and a row (or the card's heading) has the focus. */
  const pendingJump = useRef<PendingJump | null>(null);
  // Hiding is by what the signed-in user is: a section for administrators is neither listed nor opened
  // for anyone else (the address falls back to General).
  const { isAdmin } = usePermissions();
  const groups = useMemo(() => groupsFor(isAdmin), [isAdmin]);
  const visible = useMemo(() => groups.flat(), [groups]);
  const section = visible.find((candidate) => candidate.id === sectionId) ?? visible[0];
  const tabsId = useId().replaceAll(':', '');

  const [health, setHealth] = useState<Health | null>(null);
  const [devices, setDevices] = useState<Device[] | null>(null);
  /** Why the cameras could not be read; null while they are read or once they are. */
  const [devicesFailure, setDevicesFailure] = useState<string | null>(null);
  /** A save that took, only read out: Save's own state shows it (README rule 23). */
  const [said, setSaid] = useState<string | null>(null);
  const [cameraDirty, setCameraDirty] = useState(0);
  const [usersDirty, setUsersDirty] = useState(false);
  /** An access token's panel stands beside the page. */
  const [apiDocked, setApiDocked] = useState(false);
  const [leaving, setLeaving] = useState<Leaving | null>(null);
  /** An access token is being made, or its key stands on the page and nobody has it yet. */
  const [keyHeld, setKeyHeld] = useState(false);
  const holdKey = useCallback((held: boolean) => {
    setKeyHeld(held);
    // Answered by the key itself: the question must not be there when the next token is made.
    if (!held) setLeaving((was) => (was?.what === 'key' ? null : was));
  }, []);
  /** Where the person said to go without the key. The other questions are still asked on the way. */
  const letKeyGo = useRef<string | null>(null);
  const [tableDirty, setTableDirty] = useState(0);
  /** Intelligence's cameras are all known: its tabs are drawn under a layer per camera. */
  const [intelligenceCameras, setIntelligenceCameras] = useState(false);
  // The section list is a page of its own below 820 px (`SETTINGS_MENU_PAGE_QUERY`).
  const phone = useMediaQuery(SETTINGS_MENU_PAGE_QUERY);
  // A camera's panel docks only where the page keeps 600 px beside it (breakpoints.ts).
  const docks = !useMediaQuery(SETTINGS_CAMERA_UNDOCKED_QUERY);
  // On the list-then-page view the focus follows the move (PR 478 review): a chosen section's
  // heading takes it, and back on the list (All settings, the browser's Back) the section's link.
  const shownSection = useRef(sectionId);
  useEffect(() => {
    const was = shownSection.current;
    shownSection.current = sectionId;
    if (!phone || was === sectionId) return;
    if (was === '') {
      document.querySelector<HTMLElement>('[data-settings-title]')?.focus();
    } else if (sectionId === '') {
      const href = sectionHref(was);
      Array.from(document.querySelectorAll<HTMLElement>('nav[aria-label="Settings"] a'))
        .find((link) => link.getAttribute('href') === href)
        ?.focus();
    }
  }, [sectionId, phone]);
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  /** After a save the numbers of the old limit are no longer true; when they cannot be read again they go. */
  function loadHealth() {
    api.getHealth().then(
      (answer) => {
        if (mounted.current) setHealth(answer);
      },
      () => {
        if (mounted.current) setHealth(null);
      },
    );
  }
  /** The cameras as they are now; what is known stays where they cannot be read. After a failure they are read as at first. */
  function readDevicesAgain() {
    const failed = devicesFailure !== null;
    if (failed) {
      setDevices(null);
      setDevicesFailure(null);
    }
    api.listDevices().then(
      (answer) => {
        if (!mounted.current) return;
        setDevices(answer);
        setDevicesFailure(null);
      },
      (error: unknown) => {
        if (!mounted.current || !failed) return;
        setDevices([]);
        setDevicesFailure(describeError(error).title);
      },
    );
  }
  const onSaved = () => {
    // Emptied first, so that a second save is read out again.
    setSaid(null);
    window.setTimeout(() => {
      if (mounted.current) setSaid('Settings saved');
    }, 0);
    loadHealth();
  };

  useEffect(() => {
    let current = true;
    api.getHealth().then(
      (answer) => {
        if (current) setHealth(answer);
      },
      () => undefined,
    );
    api.listDevices().then(
      (answer) => {
        if (current) setDevices(answer);
      },
      (error: unknown) => {
        if (!current) return;
        setDevices([]);
        setDevicesFailure(describeError(error).title);
      },
    );
    return () => {
      current = false;
    };
  }, [api]);

  // A page's rows are its own and what the modules that are on contribute to it.
  const modules = useModules();
  const global = useSettingsScope({
    layer: 'global',
    load: () => api.getSettings(),
    update: (request) => api.updateSettings(request),
    onSaved,
    ownPaths: globalPaths(modules),
    // Bullseye's motion returns to what the global detector gives it: off where it is on.
    inheritedValue: (path) =>
      path === SERVER_MOTION_PATH ? eventRecordDefault(path) : settingDefault(path),
  });
  const globalDirty = global.changed().length;

  const searching = query.trim() !== '';
  const search = useSettingsSearch(searching ? query : '', global);

  function changeQuery(next: string) {
    setQuery(next);
    replaceAddress(searchAddress(where, next));
  }

  /**
   * A result chosen: its page, scrolled to the row found, which takes the focus. The search
   * closes with the change of address (a refused change keeps it open), or at once when the
   * card is on the page the search began on.
   */
  function jump(card: SearchCard, key: string | null) {
    pendingJump.current = {
      card,
      keys: key === null ? [] : jumpCandidates(key),
      from: path,
      asked: null,
    };
    navigate(card.href);
    // On the page the search began on, the path does not change (typing wrote the address
    // without a change of route), so the search closes here.
    if (searchAddress(where, '') === card.href) setQuery('');
  }

  // Once the page of a chosen result is drawn: the first of its rows that is drawn takes the
  // focus. A row in a closed Advanced card is asked for first, which opens the card. When no row
  // can take it (a row the values do not draw), the card's heading does. Nothing is left asked
  // for afterwards, so no focus jumps later.
  useEffect(() => {
    const jumping = pendingJump.current;
    if (!jumping) return;
    if (window.location.hash !== jumping.card.href) {
      // Gone somewhere else, or the change was refused and the person stayed.
      if (path !== jumping.from || leaving !== null) {
        if (jumping.asked !== null && global.focusRequest === jumping.asked) {
          global.requestFocus(null);
        }
        pendingJump.current = null;
      }
      return;
    }
    if (global.settings === null || searching) return;
    // On Intelligence a camera that comes late draws the tab anew (a layer more around it), and a
    // row focused before that loses the focus: the jump waits for the cameras.
    if (section?.id === 'intelligence' && !intelligenceCameras) return;
    const found = drawnRow(jumping.keys);
    if (found) {
      pendingJump.current = null;
      if (found.row.contains(document.activeElement)) return;
      if (found.row.hasAttribute('data-setting-path')) {
        // The save bar focuses a row asked for (scrolled into view) once it is drawn.
        global.requestFocus(found.key);
      } else {
        focusRow(found.row);
        if (!found.row.contains(document.activeElement)) focusCardHeading(jumping.card);
      }
      return;
    }
    const setting = jumping.keys.find((key) => !key.startsWith('label:'));
    if (jumping.asked === null && setting !== undefined) {
      jumping.asked = setting;
      global.requestFocus(setting);
      return;
    }
    pendingJump.current = null;
    if (jumping.asked !== null) global.requestFocus(null);
    focusCardHeading(jumping.card);
  });

  // Ctrl+K (in the shell): the field takes the focus, its words selected to be typed over.
  useEffect(() => {
    function onRequest() {
      if (!takeSearchRequest()) return;
      searchField.current?.focus();
      searchField.current?.select();
    }
    onRequest();
    window.addEventListener(SEARCH_REQUEST, onRequest);
    return () => {
      window.removeEventListener(SEARCH_REQUEST, onRequest);
    };
  }, []);

  // Leaving with unsaved changes asks first: the settings area with the global pages' edits, or
  // the open camera with its panel's edits (choosing another camera, another section).
  const openCamera =
    sectionId === 'cameras' && sub !== '' ? cameraHref(decodeURIComponent(sub)) : null;
  const guard = useRef<NavigationGuard>({ allow: () => true, dirty: () => false });
  useEffect(() => {
    guard.current = {
      allow: (to) => {
        const letGo = letKeyGo.current === to;
        letKeyGo.current = null;
        if (keyHeld && !letGo && !to.startsWith(`${areaHref('settings')}/api`)) {
          setLeaving({ to, what: 'key' });
          return false;
        }
        if (cameraDirty > 0 && openCamera !== null && to !== openCamera) {
          setLeaving({ to, what: 'camera' });
          return false;
        }
        // The camera table's changes live with the Intelligence page: leaving it loses them.
        if (tableDirty > 0 && !to.startsWith(`${areaHref('settings')}/${section?.id ?? ''}`)) {
          setLeaving({ to, what: 'table' });
          return false;
        }
        if (usersDirty && !to.startsWith(`${areaHref('settings')}/users`)) {
          setLeaving({ to, what: 'users' });
          return false;
        }
        if (globalDirty > 0 && !to.startsWith(areaHref('settings'))) {
          setLeaving({ to, what: 'global' });
          return false;
        }
        return true;
      },
      dirty: () => keyHeld || cameraDirty > 0 || globalDirty > 0 || usersDirty || tableDirty > 0,
    };
  });
  useEffect(() => {
    setNavigationGuard({
      allow: (to) => guard.current.allow(to),
      dirty: () => guard.current.dirty(),
    });
    return () => {
      setNavigationGuard(null);
    };
  }, []);

  const names = useMemo(
    () => new Map((devices ?? []).map((device) => [device.id, device.name])),
    [devices],
  );
  const storageTab: StorageTabId = sub === 'retention' ? 'retention' : 'storage';
  // Intelligence's tabs: an address with no tab, or one not listed, opens the first. The address is
  // not rewritten: the modules list comes late, and a module's tab is listed once it has.
  const intelligence = useMemo(
    () => intelligenceTabs(modules, { admin: isAdmin }),
    [modules, isAdmin],
  );
  const intelligenceTab =
    intelligence.find((tab) => tab.value === decodeURIComponent(sub)) ?? intelligence[0];
  // A module's old address, `#/settings/modules/<id>`, is its tab now: replaced, so Back skips it.
  const oldModule = sectionId === 'modules' && sub !== '' ? decodeURIComponent(sub) : null;
  useEffect(() => {
    if (oldModule !== null) window.location.replace(intelligenceTabHref(oldModule));
  }, [oldModule]);
  // Settings is an admin's (the shell opens Preferences for anyone else): every page but these two
  // waits on the server-wide settings.
  const needsGlobal = !['cameras', 'users'].includes(section?.id ?? '');
  const shownPaths = searching
    ? Array.from(pathsOf(search.hits, modules))
    : sectionPaths(section?.id === 'storage' ? storageTab : (section?.id ?? ''), modules);
  const cameraName = names.get(decodeURIComponent(sub)) ?? 'this camera';
  // Intelligence draws its own Save bar, which saves its camera layers too; a search shows the area's.
  const ownBar = section?.id === 'intelligence' && !searching;

  function content() {
    const waits = (searching || needsGlobal) && global.settings === null;
    // A key nobody has yet lives in its section alone, so the section stays while the settings are read again.
    if (waits && !keyHeld) return <ScopeLoading scope={global} />;
    return (
      <>
        {waits && <ScopeLoading scope={global} />}
        {searching && !waits && (
          <SearchResults
            text={query}
            search={search}
            scope={global}
            health={health}
            cameras={devices ?? undefined}
            onJump={jump}
            onOpen={(href) => {
              navigate(href);
              // On the page the search began on the path does not change, so it closes here.
              if (searchAddress(where, '') === href) setQuery('');
            }}
            onQuery={(next) => {
              changeQuery(next);
              searchField.current?.focus();
            }}
            onLeaveTop={() => {
              searchField.current?.focus();
            }}
          />
        )}
        {/*
         * While searching the page goes, its rows being in the results, except an open camera's
         * panel, the Intelligence page (its camera layers' edits) and a key that nobody has yet: hidden,
         * not closed, so their unsaved edits and the key stay. The wrapper keeps them in place.
         */}
        <div hidden={searching || waits} className={styles.page}>
          {(!searching ||
            section?.id === 'cameras' ||
            section?.id === 'users' ||
            section?.id === 'intelligence' ||
            keyHeld) &&
            page()}
        </div>
      </>
    );
  }

  /** The current section's page. */
  function page() {
    switch (section?.id) {
      case 'recording':
        return <RecordingSection scope={global} />;
      case 'events':
        return <EventsSection scope={global} />;
      case 'storage':
        return storageTab === 'retention' ? (
          <RetentionTab scope={global} health={health} idBase={tabsId} />
        ) : (
          <StorageTab scope={global} health={health} idBase={tabsId} />
        );
      case 'cameras':
        return (
          <CamerasSection
            devices={devices}
            openId={sub === '' ? null : decodeURIComponent(sub)}
            openTab={
              third === 'streams' ||
              third === 'settings' ||
              third === 'zones' ||
              third === 'notifications'
                ? third
                : undefined
            }
            // A module tab's Cameras that differ: `cameras/gate/settings/plates` lands on its block.
            openModule={
              third === 'settings' && fourth !== '' ? decodeURIComponent(fourth) : undefined
            }
            names={names}
            global={global}
            onSaved={loadHealth}
            onDirty={setCameraDirty}
          />
        );
      case 'time':
        return <TimeSection scope={global} />;
      case 'notifications':
        return <NotificationsSection scope={global} />;
      case 'modes':
        return (
          <ModesSection
            cards={
              <>
                <ModeAutotrackCard />
                <ModeFiltersCard />
              </>
            }
          />
        );
      case 'users':
        return (
          <Suspense fallback={<ScreenPending label={section.label} />}>
            <UsersSection onDirty={setUsersDirty} />
          </Suspense>
        );
      case 'api':
        return (
          <>
            {/* Beside the settings' form, not in it: the tokens' dialogs are forms of their own, which save no setting. */}
            <Suspense fallback={<ScreenPending label={section.label} />}>
              <ApiSection
                query={asks}
                devices={devices}
                devicesFailure={devicesFailure}
                onDevicesStale={readDevicesAgain}
                onDocked={setApiDocked}
                onKeyHeld={holdKey}
              />
            </Suspense>
            {/* Not among what comes later: a search that leads to a limit finds its row at once. */}
            <SectionForm scope={global} name="API">
              <ApiLimitsCard scope={global} />
            </SectionForm>
          </>
        );
      case 'network':
        return <NetworkSection scope={global} />;
      case 'modules':
        return <ModulesSection devices={devices} />;
      case 'system':
        return <SystemSection scope={global} names={names} health={health} />;
      case 'intelligence':
        return (
          <IntelligenceSection
            tab={intelligenceTab?.value ?? 'models'}
            family={
              intelligenceTab?.value === 'models' && third !== '' ? decodeURIComponent(third) : null
            }
            idBase={tabsId}
            scope={global}
            names={names}
            devices={devices}
            devicesFailure={devicesFailure}
            onDirty={setTableDirty}
            onSaved={onSaved}
            onCamerasKnown={setIntelligenceCameras}
            searching={searching}
          />
        );
      default:
        return <GeneralSection scope={global} />;
    }
  }

  return (
    <>
      <SettingsLayout
        phoneView={searching ? 'search' : sectionId === '' ? 'menu' : 'content'}
        backHref={areaHref('settings')}
        title={searching ? 'Search results' : section?.label}
        menu={
          <SettingsMenu
            label="Settings"
            search={
              <SearchField
                ref={searchField}
                label="Search settings"
                placeholder="Search settings"
                aria-keyshortcuts="Control+K Meta+K"
                value={query}
                onChange={(event) => {
                  changeQuery(event.target.value);
                }}
                onKeyDown={(event) => {
                  if (event.key === 'Escape' && query !== '') {
                    event.preventDefault();
                    changeQuery('');
                  } else if (event.key === 'ArrowDown' && searching) {
                    if (focusFirstResult()) event.preventDefault();
                  } else if (event.key === 'Enter' && searching && !event.nativeEvent.isComposing) {
                    event.preventDefault();
                    const first = search.hits[0];
                    if (first) jump(searchCardOf(first.card, modules), first.rows[0] ?? null);
                  }
                }}
              />
            }
            groups={groups.map((group) =>
              group.map((item) => ({ ...item, href: sectionHref(item.id) })),
            )}
            activeId={searching || (phone && sectionId === '') ? null : (section?.id ?? null)}
            footer={
              <>
                <span>Bullseye web app</span>
                {isAdmin && <a href={sectionHref('system')}>System health</a>}
              </>
            }
          />
        }
        tabs={
          section?.id === 'storage' && !searching ? (
            <Tabs
              label="Storage & Retention"
              idBase={tabsId}
              tabs={STORAGE_TABS}
              value={storageTab}
              onChange={(next) => {
                window.location.hash = `${sectionHref('storage')}/${next}`;
              }}
            />
          ) : section?.id === 'intelligence' && !searching && intelligenceTab ? (
            <Tabs
              label={section.label}
              idBase={tabsId}
              tabs={intelligence}
              value={intelligenceTab.value}
              onChange={(next) => {
                window.location.hash = intelligenceTabHref(next);
              }}
            />
          ) : undefined
        }
      >
        <div
          data-scope="global"
          // With a panel docked, the bar and its notice leave the panel's width free too.
          className={
            openCamera !== null && docks
              ? styles.dockedRoomCamera
              : apiDocked
                ? styles.dockedRoom
                : undefined
          }
        >
          {content()}
          {/* Intelligence draws its own bar: it saves its camera layers too. */}
          {global.settings !== null && !ownBar && (
            <SaveBar
              scope={global}
              names={names}
              places={settingPlaces(modules)}
              isHere={(path) => ownsPath(shownPaths, path)}
              rows={shownPaths.length > 0}
            />
          )}
        </div>
      </SettingsLayout>
      {leaving?.what === 'key' && (
        <ConfirmDialog
          title={t('accessTokens.leaveTitle')}
          cancelLabel={t('accessTokens.stay')}
          confirmLabel={t('accessTokens.leaveAnyway')}
          destructive
          onCancel={() => {
            setLeaving(null);
          }}
          onConfirm={() => {
            setLeaving(null);
            letKeyGo.current = leaving.to;
            navigate(leaving.to);
          }}
        >
          {t('accessTokens.onlyOnce')}
        </ConfirmDialog>
      )}
      {leaving && leaving.what !== 'key' && (
        <ConfirmDialog
          title={
            leaving.what === 'camera'
              ? `Discard changes to ${cameraName}?`
              : 'Discard unsaved changes?'
          }
          confirmLabel="Discard changes"
          destructive
          onCancel={() => {
            setLeaving(null);
          }}
          onConfirm={() => {
            const { to, what } = leaving;
            setLeaving(null);
            if (what === 'global' || what === 'table') global.discard();
            navigate(to, { force: true });
          }}
        >
          {leaving.what === 'camera'
            ? lostText(cameraDirty, 'to this camera')
            : leaving.what === 'users'
              ? 'The unsaved changes in the open user panel are lost.'
              : leaving.what === 'table'
                ? lostText(tableDirty + globalDirty, `on the ${section?.label ?? 'settings'} page`)
                : lostText(globalDirty, 'on the settings pages')}
        </ConfirmDialog>
      )}
      <Status className="sr-only">{said}</Status>
    </>
  );
}
