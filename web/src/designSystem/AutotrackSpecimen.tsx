import { useEffect, useState } from 'react';
import { createApiClient, type ApiClient } from '../api/client';
import { ApiContext, useApi } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { settingDefault } from '../api/settingDefaults';
import type { PtzCapabilities } from '../api/types';
import { Button } from '../components/Button';
import { RadioGroup } from '../components/Radio';
import { CompactRows, SettingGroup, SettingNote, SettingRow } from '../components/SettingRow';
import { Switch } from '../components/Switch';
import { AUTOTRACK_CAMERA_PATHS, AutotrackGroup } from '../screens/settings/AutotrackSettings';
import { useSettingsScope } from '../screens/settings/useSettingsScope';
import { DoDont } from './DoDont';

/*
 * A PTZ camera's Autotrack group (1k Task 9) on the design-system page: the real group on a mock box, its Yard camera with autotrack
 * on and nothing done yet, beside the counter-example.
 */

const CAMERA = 'yard';

/** The mock box with autotrack switched on for the camera. */
async function demoBox() {
  const api = createApiClient({ fetch: createMockControlPlane().fetch });
  await api.updateCameraSettings(CAMERA, { values: { 'autotrack.enabled': true } });
  return api;
}

function Specimen() {
  const api = useApi();
  const [caps, setCaps] = useState<PtzCapabilities | null>(null);
  const global = useSettingsScope({
    layer: 'global',
    load: () => api.getSettings(),
    update: (request) => api.updateSettings(request),
    ownPaths: [],
    inheritedValue: settingDefault,
  });
  const camera = useSettingsScope({
    layer: 'camera',
    load: () => api.getCameraSettings(CAMERA),
    update: (request) => api.updateCameraSettings(CAMERA, request),
    ownPaths: [...AUTOTRACK_CAMERA_PATHS],
    inheritedValue: (path) => global.stored(path)?.value,
  });
  useEffect(() => {
    void api.getPtzCapabilities(CAMERA).then(setCaps);
  }, [api]);
  if (caps === null || camera.settings === null) return null;
  return (
    // Compact rows, as in the camera's side panel; the two side by side would squeeze its controls.
    <DoDont
      good={{
        example: (
          <CompactRows value>
            <AutotrackGroup
              deviceId={CAMERA}
              scope={camera}
              caps={caps}
              onResponse={(response) => {
                setCaps({ ...caps, response });
              }}
            />
          </CompactRows>
        ),
        why: 'its own card under PTZ: what the camera still needs in one warning, each need a link to its fix (the Detection row, the calibration, the Measure button); Measure asks first, then is busy on the button until the figures; Continuous offered only once measured; Follow automatically a picker of the filters that cover the camera, its rule written on the filter at once, with a link to make one; Zoom to keep the size a plain switch, off by default, shown only because this camera can zoom for a follow; the dead zone and the pause under Advanced.',
      }}
      bad={{
        example: (
          <CompactRows value>
            <SettingGroup title="Autotrack">
              <SettingRow label="Autotrack" labelFor="group">
                <Switch label="Autotrack" hideLabel checked onChange={() => undefined} />
              </SettingRow>
              <SettingNote>
                Needs: detection on, view shares measured, response measured.
              </SettingNote>
              <SettingRow label="Response" labelFor="group">
                <Button>Measure response</Button>
              </SettingRow>
              <SettingRow label="Always follow" labelFor="group">
                <Switch label="Always follow" hideLabel checked onChange={() => undefined} />
              </SettingRow>
              <SettingRow label="Auto zoom" labelFor="group">
                <Switch label="Auto zoom" hideLabel checked onChange={() => undefined} />
              </SettingRow>
              <SettingRow label="Move mode" labelFor="group" wide>
                <RadioGroup
                  label="Move mode"
                  value="continuous"
                  onChange={() => undefined}
                  options={[
                    { value: 'auto', label: 'Auto' },
                    { value: 'steps', label: 'Steps' },
                    { value: 'continuous', label: 'Continuous' },
                  ]}
                />
              </SettingRow>
            </SettingGroup>
          </CompactRows>
        ),
        why: 'needs as a line with no way to fix them, Measure moving the camera on one click, Continuous offered before any measurement found it works, and an Always follow switch with no filter behind it (no zone, no types: it would follow a passing car), and an Auto zoom switch, on, on a camera that cannot zoom for a follow, so it does nothing and says nothing.',
      }}
    />
  );
}

export function AutotrackSpecimen() {
  const [api, setApi] = useState<ApiClient | null>(null);
  useEffect(() => {
    let current = true;
    void demoBox().then((made) => {
      if (current) setApi(made);
    });
    return () => {
      current = false;
    };
  }, []);
  if (api === null) return null;
  return (
    <ApiContext value={api}>
      <Specimen />
    </ApiContext>
  );
}
