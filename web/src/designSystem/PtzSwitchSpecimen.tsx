import { ArrowDown, ArrowLeft, ArrowRight, ArrowUp, Target } from 'lucide-react';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Icon } from '../components/Icon';
import { CompactRows, SettingGroup, SettingNote, SettingRow } from '../components/SettingRow';
import { Switch } from '../components/Switch';
import type { PtzCapabilities } from '../api/types';
import { PtzCapabilityList } from '../screens/ptz/PtzSelfTest';
import { DoDont } from './DoDont';

/*
 * PTZ controls switched off on the design-system page: a fixed camera that says it has PTZ, its PTZ card down to the
 * switch and one line; beside the counter-example, a pad and Pick a target on a camera that can't move. Then the self-test of such a
 * camera, which took every move and showed nothing: moving not confirmed and diagonal not checked, beside "passed" for both.
 */

/** A fixed camera that announces PTZ, as its self-test left it: it took the moves, tells no position, and its picture was not available. */
const NOT_SEEN: PtzCapabilities = {
  hasPtz: true,
  tested: true,
  testedAt: '2026-12-08T10:00:00Z',
  canMove: false,
  moveUnchecked: true,
  notSeenToMove: true,
  canReportPosition: false,
  canAbsolute: false,
  canSavePreset: false,
  canRemovePreset: false,
  canMoveDiagonally: true,
  homeWorks: false,
  reasons: {
    canMove:
      'Bullseye could not confirm that it moved: the camera does not report where it points, and its picture was not available (turn on detection for the camera and test again).',
    canMoveDiagonally: 'Not checked, because the camera was not seen to move.',
    canReportPosition: 'The camera does not tell where it points.',
  },
} as unknown as PtzCapabilities;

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

/** The self-test of a camera nothing was seen to turn: a move counts only where its position or its picture changed. */
export function PtzNotSeenSpecimen() {
  return (
    <DoDont
      good={{
        example: <PtzCapabilityList caps={NOT_SEEN} />,
        why: 'moving not checked, saying it could not be confirmed and how to check it; diagonal not checked, as it was never tried. Live offers nothing that turns the camera.',
      }}
      bad={{
        example: (
          <ul>
            <li>Moves when told to: passed</li>
            <li>Moves diagonally: passed</li>
          </ul>
        ),
        why: 'passed for a move the camera only answered: nothing changed in its position or its picture, and a diagonal that was never tried.',
      }}
    />
  );
}
