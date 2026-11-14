import { useCallback, useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import type { PtzCapabilities } from '../../api/types';
import { Button } from '../../components/Button';
import { SettingGroup, SettingRow } from '../../components/SettingRow';
import { PtzCapabilityList, PtzSelfTestDialog } from '../ptz/PtzSelfTest';
import ptzStyles from '../ptz/ptz.module.css';
import { navigate } from '../../navigation';
import { calibrateHref } from '../liveAddress';
import { PtzAxisAdvanced, PtzControlRows, ReturnHomeSetting } from './sections';
import { AutotrackGroup } from './AutotrackSettings';
import { formatDateTime } from '../../time/boxTime';
import type { SettingsScope } from './useSettingsScope';

/** When the self-test last ran, in the person's own clock. */
const testedText = (caps: PtzCapabilities) =>
  caps.tested && caps.testedAt !== null
    ? `Tested ${formatDateTime(caps.testedAt)}.`
    : 'Not tested yet.';

/** The (i) of the calibration row. */
export const CALIBRATE_INFO =
  'Measures how much of the pan and tilt range the picture spans, in the camera’s Live picture: the camera turns a little, and you click where the middle of the picture went, once for left and right and once for up and down. The Absolute move mode uses the result, and so does Auto once both are measured. Calibrate at the tilt you usually watch at.';

/**
 * The PTZ section of a camera's Settings: what the camera does (the capability record, as the box tested it), the
 * self-test, and the camera's own return-home time; then its Autotrack group (1k Task 9). A camera without PTZ, or a user who may not control it, sees
 * nothing here.
 */
export function PtzSettings({ deviceId, scope }: { deviceId: string; scope: SettingsScope }) {
  const api = useApi();
  const [caps, setCaps] = useState<PtzCapabilities | null>(null);
  const [testing, setTesting] = useState(false);

  const read = useCallback(() => {
    api.getPtzCapabilities(deviceId).then(setCaps, () => {
      setCaps(null);
    });
  }, [api, deviceId]);
  useEffect(() => {
    read();
  }, [read]);

  if (caps === null || !caps.hasPtz) return null;
  return (
    <>
      <SettingGroup title="PTZ">
        <div className={ptzStyles.ptzRecord}>
          <p className={ptzStyles.ptzHint}>{testedText(caps)}</p>
          <PtzCapabilityList caps={caps} />
          {caps.offer.selfTest && (
            <Button
              onClick={() => {
                setTesting(true);
              }}
            >
              Run PTZ self-test…
            </Button>
          )}
        </div>
        <ReturnHomeSetting scope={scope} layer="camera" />
        <PtzControlRows
          scope={scope}
          layer="camera"
          moveModes={caps.moveModes}
          calibrate={
            // A row like the others: its words behind the (i), the button as its control.
            <SettingRow label="Calibration" info={CALIBRATE_INFO} labelFor="group">
              <Button
                onClick={() => {
                  navigate(calibrateHref(deviceId));
                }}
              >
                Calibrate click to move…
              </Button>
            </SettingRow>
          }
        />
        <PtzAxisAdvanced scope={scope} layer="camera" />
        {testing && (
          <PtzSelfTestDialog
            deviceId={deviceId}
            onClose={() => {
              setTesting(false);
            }}
            onDone={(result) => {
              setCaps(result.capabilities);
            }}
          />
        )}
      </SettingGroup>
      <AutotrackGroup
        deviceId={deviceId}
        scope={scope}
        caps={caps}
        onResponse={(response) => {
          setCaps({ ...caps, response });
        }}
      />
    </>
  );
}
