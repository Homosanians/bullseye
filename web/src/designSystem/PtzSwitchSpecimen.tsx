import { ArrowDown, ArrowLeft, ArrowRight, ArrowUp, Target } from 'lucide-react';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Icon } from '../components/Icon';
import { CompactRows, SettingGroup, SettingNote, SettingRow } from '../components/SettingRow';
import { Switch } from '../components/Switch';
import { DoDont } from './DoDont';

/*
 * PTZ controls switched off on the design-system page: a fixed camera that says it has PTZ, its PTZ card down to the
 * switch and one line; beside the counter-example, a pad and Pick a target on a camera that can't move.
 */

function SwitchedOff() {
  const { t } = useTranslation('core');
  const [on, setOn] = useState(false);
  return (
    <CompactRows value>
      <SettingGroup title={t('ptzSwitch.row')}>
        <SettingRow label={t('ptzSwitch.label')} info={t('ptzSwitch.info')} labelFor="group">
          <Switch label={t('ptzSwitch.label')} hideLabel checked={on} onChange={setOn} />
        </SettingRow>
        {!on && <SettingNote>{t('ptzSwitch.off')}</SettingNote>}
      </SettingGroup>
    </CompactRows>
  );
}

export function PtzSwitchSpecimen() {
  return (
    <DoDont
      good={{
        example: <SwitchedOff />,
        why: 'the switch first in the PTZ card, and one line in place of the PTZ and Autotrack cards while it is off: Live draws no PTZ controls, and the zones never pause.',
      }}
      bad={{
        example: (
          <CompactRows value>
            <SettingGroup title="Parking">
              <p>
                <Icon icon={ArrowUp} /> <Icon icon={ArrowDown} /> <Icon icon={ArrowLeft} />{' '}
                <Icon icon={ArrowRight} /> <Icon icon={Target} />
              </p>
            </SettingGroup>
          </CompactRows>
        ),
        why: 'PTZ controls on a camera that can’t move: a pad and Pick a target whose moves nothing answers, and zones that pause as away while the camera never turns.',
      }}
    />
  );
}
