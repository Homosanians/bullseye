import { useTranslation } from 'react-i18next';
import { TabPanel, Tabs } from '../../components/Tabs';
import { navigate } from '../../navigation';
import type { ScreenProps } from '../../screens/areas';
import { FaceLists } from './FaceLists';
import { FacePeople } from './FacePeople';
import styles from './faces.module.css';

type Tab = 'people' | 'lists';

const ID_BASE = 'faces';

/** The tab an address asks for: `#/faces/lists`, else the people. */
const tabOf = (path: string): Tab =>
  path.split('?')[0]?.split('/')[0] === 'lists' ? 'lists' : 'people';

/**
 * `#/faces` (1h Task 7): the faces module's screen, for administrators, drawn only once the module
 * is available and on (`screens.ts`). People and their samples, and the face lists. Recent
 * sightings and unknown faces join it with Task 12.
 */
export function Faces({ path }: ScreenProps) {
  const { t } = useTranslation('core');
  const tab = tabOf(path);
  return (
    <div className={styles.page}>
      <Tabs
        label={t('faces.tabs')}
        idBase={ID_BASE}
        value={tab}
        tabs={[
          { value: 'people', label: t('faces.peopleTab') },
          { value: 'lists', label: t('faces.listsTab') },
        ]}
        onChange={(next) => {
          navigate(next === 'people' ? '#/faces' : `#/faces/${next}`);
        }}
      />
      <TabPanel idBase={ID_BASE} value={tab} className={styles.panel}>
        {tab === 'people' ? <FacePeople /> : <FaceLists />}
      </TabPanel>
    </div>
  );
}
