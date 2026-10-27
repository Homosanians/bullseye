import { useCallback, useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import type { PtzCapabilities } from '../../api/types';
import { Button } from '../../components/Button';
import { SettingGroup } from '../../components/SettingRow';
import { PtzCapabilityList, PtzSelfTestDialog } from '../ptz/PtzSelfTest';
import ptzStyles from '../ptz/ptz.module.css';
import { PtzControlRows, ReturnHomeSetting } from './sections';
import { formatDateTime } from '../../time/boxTime';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

/** When the self-test last ran, in the person's own clock. */
const testedText = (caps: PtzCapabilities) =>
  caps.tested && caps.testedAt !== null
    ? `Tested ${formatDateTime(caps.testedAt)}.`
    : 'Not tested yet.';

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
    <SettingGroup title="PTZ" className={styles.panelSection}>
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
      <PtzControlRows scope={scope} layer="camera" moveModes={caps.moveModes} />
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
