import { Home, Target } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { Badge } from '../components/Badge';
import { Icon } from '../components/Icon';
import { CompactRows, SettingGroup, SettingNote, SettingRow } from '../components/SettingRow';
import { Switch } from '../components/Switch';
import { DoDont } from './DoDont';

/*
 * A PTZ camera with no way home on the design-system page (`noWayHome`: it can't say where it points and its own home did not pass the test):
 * its PTZ card says where its home is set, in place of the return home row, and its Autotrack card is one line; beside the counter-example,
 * the experimental switch it had before 2026-12-06.
 */
export function NoWayHomeSpecimen() {
  const { t } = useTranslation('core');
  return (
    <DoDont
      good={{
        example: (
          <CompactRows value>
            <SettingGroup title="PTZ">
              <SettingNote>{t('ptzHome.noWayHome')}</SettingNote>
            </SettingGroup>
            <SettingGroup title={t('autotrackSettings.title')}>
              <SettingNote>{t('autotrackSettings.noWayHome')}</SettingNote>
            </SettingGroup>
          </CompactRows>
        ),
        why: 'one line where the return home row was, saying where the camera’s home is set; one line for the whole Autotrack card, no switch and no other row; Live has no Home button and no Pick a target for it, and its presets and moves stay.',
      }}
      bad={{
        example: (
          <CompactRows value>
            <SettingGroup title="Autotrack">
              <SettingRow
                label="Autotrack"
                labelFor="group"
                badge={<Badge tone="warning">Experimental</Badge>}
              >
                <Switch label="Autotrack" hideLabel checked onChange={() => undefined} />
              </SettingRow>
            </SettingGroup>
            <p>
              <Icon icon={Home} /> <Icon icon={Target} />
            </p>
          </CompactRows>
        ),
        why: 'an Experimental switch that follows a camera Bullseye can’t bring back, and a Home button or Pick a target offered on it, which leave it where Bullseye can’t see.',
      }}
    />
  );
}
