import { Crosshair, Target, TriangleAlert } from 'lucide-react';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { createApiClient, type ApiClient } from '../api/client';
import { ApiContext, useApi } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { PtzCapabilities } from '../api/types';
import { Badge } from '../components/Badge';
import { Callout } from '../components/Callout';
import { Icon } from '../components/Icon';
import { CompactRows, SettingGroup, SettingNote, SettingRow } from '../components/SettingRow';
import { ClickToMoveRow } from '../screens/settings/PtzSettings';
import { DoDont } from './DoDont';

/*
 * Click to move's fallback on the design-system page: the mock box's Gantry, whose steps do not turn it and which
 * is clicked by short timed turns, and its Dune, which nothing turns: the real PTZ row with Try steps again, and Autotrack's one
 * need with no fix; beside the counter-example.
 */

function Specimen() {
  const { t } = useTranslation('core');
  const api = useApi();
  const [caps, setCaps] = useState<PtzCapabilities | null>(null);
  useEffect(() => {
    void api.getPtzCapabilities('gantry').then(setCaps);
  }, [api]);
  if (caps === null) return null;
  return (
    <DoDont
      good={{
        example: (
          <CompactRows value>
            <SettingGroup title="PTZ">
              <ClickToMoveRow deviceId="gantry" caps={caps} onCaps={setCaps} />
            </SettingGroup>
            <SettingGroup title={t('autotrackSettings.title')}>
              <SettingNote>{t('autotrackSettings.pulsesNote')}</SettingNote>
              <Callout tone="warning">{t('autotrackSettings.cannotTurn')}</Callout>
            </SettingGroup>
            <p>
              <Icon icon={Crosshair} /> {t('ptzSteps.clickToMoveApprox')}
            </p>
          </CompactRows>
        ),
        why: 'how a click turns the camera, as Bullseye saw it, with Try steps again busy on its button; Click to move kept and called approximate in its own name and hint; a camera nothing turns says so as the one need, with no fix, and its Pick a target is not drawn.',
      }}
      bad={{
        example: (
          <CompactRows value>
            <SettingGroup title="PTZ">
              <SettingRow label="Click to move" labelFor="group">
                <Badge tone="warning">Approximate</Badge>
              </SettingRow>
            </SettingGroup>
            <SettingGroup title="Autotrack">
              <Callout tone="warning">
                2 things are left to do before this camera follows well.
              </Callout>
            </SettingGroup>
            <p>
              <Icon icon={Crosshair} /> <Icon icon={Target} /> <Icon icon={TriangleAlert} />
            </p>
          </CompactRows>
        ),
        why: 'a badge with no why and no way back to the steps, the switch’s usual needs on a camera that cannot turn at all, and Pick a target offered beside a warning sign on the picture.',
      }}
    />
  );
}

export function PtzStepsSpecimen() {
  const [api] = useState<ApiClient>(() =>
    createApiClient({ fetch: createMockControlPlane().fetch }),
  );
  return (
    <ApiContext value={api}>
      <Specimen />
    </ApiContext>
  );
}
