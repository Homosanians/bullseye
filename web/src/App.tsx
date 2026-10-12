import { useEffect, useSyncExternalStore } from 'react';
import styles from './App.module.css';
import { IconRail, type RailItem } from './components/IconRail';
import { TopBar } from './components/TopBar';
import { AREAS, DEFAULT_AREA_ID, areaHref, type Area } from './screens/areas';
import { Devices } from './screens/Devices';
import { Gallery } from './screens/Gallery';
import { Placeholder } from './screens/Placeholder';

function subscribeToHash(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

/** The first segment of the hash route: `#/devices` gives `devices`. */
function useRouteId(): string {
  const hash = useSyncExternalStore(subscribeToHash, () => window.location.hash);
  return hash.replace(/^#\/?/, '').split('/')[0] ?? '';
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

/** The app shell: top bar, icon rail and the current area. */
export function App() {
  const routeId = useRouteId();
  // The component gallery is a development page: it has a route but no rail entry.
  const gallery = routeId === 'gallery';
  const area =
    AREAS.find((candidate) => candidate.id === routeId) ??
    AREAS.find((candidate) => candidate.id === DEFAULT_AREA_ID);
  const title = gallery ? 'Components' : (area?.label ?? '');

  useEffect(() => {
    document.title = `${title} · Bullseye`;
  }, [title]);

  return (
    <div className={styles.shell}>
      <TopBar siteName="Home" userName="Admin" className={styles.topbar} />
      <IconRail
        items={MAIN_ITEMS}
        footerItems={FOOTER_ITEMS}
        activeId={gallery ? null : (area?.id ?? null)}
      />
      <main className={styles.main}>
        <h1 className="sr-only">{title}</h1>
        {gallery ? (
          <Gallery />
        ) : area?.id === 'devices' ? (
          <Devices />
        ) : (
          area && <Placeholder area={area} />
        )}
      </main>
    </div>
  );
}
