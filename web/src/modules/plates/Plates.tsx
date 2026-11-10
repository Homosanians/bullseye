import { useTranslation } from 'react-i18next';
import { usePermissions } from '../../api/permissions';
import { TabPanel, Tabs } from '../../components/Tabs';
import { navigate } from '../../navigation';
import type { ScreenProps } from '../../screens/areas';
import { PlateLists } from './PlateLists';
import { PlateReads } from './PlateReads';
import { PlateVehicles } from './PlateVehicles';
import styles from './plates.module.css';

type Tab = 'reads' | 'lists' | 'vehicles';

const ID_BASE = 'plates';

/** The tab an address asks for: `#/plates/lists`, `#/plates/vehicles`, else the reads. */
function tabOf(path: string): Tab {
  const first = path.split('?')[0]?.split('/')[0] ?? '';
  return first === 'lists' || first === 'vehicles' ? first : 'reads';
}

/**
 * `#/plates` (1f Task 17): the licence plates module's screen, there only while plates are on.
 * Recent reads for everyone who may play back (the box gives each the reads of their own cameras);
 * the lists and the known vehicles, which hold every plate on them, for administrators, who alone
 * change them (1f Task 13).
 */
export function Plates({ path }: ScreenProps) {
  const { t } = useTranslation('core');
  const { isAdmin } = usePermissions();
  const asked = tabOf(path);
  const tab: Tab = isAdmin ? asked : 'reads';

  return (
    <div className={styles.page}>
      {isAdmin && (
        <Tabs
          label={t('plates.tabs')}
          idBase={ID_BASE}
          value={tab}
          tabs={[
            { value: 'reads', label: t('plates.readsTab') },
            { value: 'lists', label: t('plates.listsTab') },
            { value: 'vehicles', label: t('plates.vehiclesTab') },
          ]}
          onChange={(next) => {
            navigate(next === 'reads' ? '#/plates' : `#/plates/${next}`);
          }}
        />
      )}
      {isAdmin ? (
        <TabPanel idBase={ID_BASE} value={tab} className={styles.panel}>
          {tab === 'reads' && <PlateReads />}
          {tab === 'lists' && <PlateLists />}
          {tab === 'vehicles' && <PlateVehicles />}
        </TabPanel>
      ) : (
        <PlateReads />
      )}
    </div>
  );
}
