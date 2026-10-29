import { useCallback, useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import type { PtzCapabilities } from '../../api/types';
import { Button } from '../../components/Button';
import { InfoTip } from '../../components/InfoTip';
import { SettingGroup } from '../../components/SettingRow';
import { PtzCapabilityList, PtzSelfTestDialog } from '../ptz/PtzSelfTest';
import ptzStyles from '../ptz/ptz.module.css';
import { navigate } from '../../navigation';
import { calibrateHref } from '../liveAddress';
import { PtzControlRows, ReturnHomeSetting } from './sections';
import { formatDateTime } from '../../time/boxTime';
import type { SettingsScope } from './useSettingsScope';

/** When the self-test last ran, in the person's own clock. */
const testedText = (caps: PtzCapabilities) =>
  caps.tested && caps.testedAt !== null
    ? `Tested ${formatDateTime(caps.testedAt)}.`
    : 'Not tested yet.';

/** Under "Calibrate click to move…". */
export const CALIBRATE_HINT =
  'Measures how much of the pan and tilt range the picture spans. The Absolute move mode uses these values. Calibrate at the tilt you usually watch at.';

/**
 * The PTZ section of a camera's Settings: what the camera does (the capability record, as the box tested it), the
 * self-test, and the camera's own return-home time. A camera without PTZ, or a user who may not control it, sees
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
          // It measures what the Absolute move mode aims with: offered only where the camera has that mode.
          caps.moveModes?.includes('absolute') === true && (
            <div className={ptzStyles.ptzCalibrate}>
              <Button
                onClick={() => {
                  navigate(calibrateHref(deviceId));
                }}
              >
                Calibrate click to move…
              </Button>
              <InfoTip about="Calibrate click to move" placement="bottom" align="start">
                {CALIBRATE_HINT}
              </InfoTip>
            </div>
          )
        }
      />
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
  );
}
