import { useTranslation } from 'react-i18next';
import { TabPanel, Tabs } from '../../components/Tabs';
import { navigate } from '../../navigation';
import type { ScreenProps } from '../../screens/areas';
import { FaceLists } from './FaceLists';
import { FacePeople } from './FacePeople';
import { FaceSightings } from './FaceSightings';
import { UnknownFaces } from './UnknownFaces';
import styles from './faces.module.css';

const TABS = ['people', 'lists', 'sightings', 'unknown'] as const;
type Tab = (typeof TABS)[number];

const ID_BASE = 'faces';

/** The tab an address asks for: `#/faces/lists`, `#/faces/sightings`, `#/faces/unknown`, else the people. */
const tabOf = (path: string): Tab => {
  const asked = path.split('?')[0]?.split('/')[0];
  return TABS.find((tab) => tab === asked) ?? 'people';
};

/**
 * `#/faces` (1h Tasks 7 and 12): the faces module's screen, for faces viewers, drawn only once the
 * module is available and on (`screens.ts`). People and their samples, the face lists, the recent
 * sightings and the unknown faces grouped by likeness. Managers see the changes.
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
          { value: 'sightings', label: t('faces.sightingsTab') },
          { value: 'unknown', label: t('faces.unknownTab') },
        ]}
        onChange={(next) => {
          navigate(next === 'people' ? '#/faces' : `#/faces/${next}`);
        }}
      />
      <TabPanel idBase={ID_BASE} value={tab} className={styles.panel}>
        {tab === 'people' && <FacePeople />}
        {tab === 'lists' && <FaceLists />}
        {tab === 'sightings' && <FaceSightings />}
        {tab === 'unknown' && <UnknownFaces />}
      </TabPanel>
    </div>
  );
}
