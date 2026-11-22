import { createContext, useContext, useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { CameraClock } from '../../api/types';
import { Button, useConfirmation } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { CompactRows } from '../../components/SettingRow';
import { Status } from '../../components/Status';
import { KeyValueList, type KeyValueItem } from '../../components/SidePanel';
import { formatDateTime } from '../../time/boxTime';
import { Problem } from '../AdoptModal';
import { describeError, type ErrorMessage } from '../errors';
import { ChoiceSetting } from '../settings/fields';
import timeStyles from '../settings/time.module.css';
import { CLOCK_SYNC_CHOICES } from '../settings/TimeSection';
import { CLOCK_RESETS_HINT, clockAmount, clockIsNotSet, clockNotSet } from './clockWords';
import type { SettingsScope } from '../settings/useSettingsScope';

/**
 * The camera layer of the settings, as the camera's panel holds it: the card offers the mode
 * override through it, so the override is saved with the panel's one save bar.
 */
export const CameraSettingsContext = createContext<SettingsScope | null>(null);

const seconds = (ms: number) => `${(Math.abs(ms) / 1000).toFixed(1)} s`;

/**
 * What the clock is, in words: "In sync (+0.3 s)", "12.4 s ahead of the server", "3 hours behind
 * the server", "Not set (it reads 1 January 1970)", "Clock unknown". Never a raw count of seconds.
 */
export function clockText(clock: CameraClock): string {
  if (clock.offsetMs === null) return 'Clock unknown';
  if (clock.state === 'in-sync') {
    return `In sync (${clock.offsetMs < 0 ? '-' : '+'}${seconds(clock.offsetMs)})`;
  }
  if (clockIsNotSet(clock.offsetMs)) {
    const words = clockNotSet(clock.offsetMs, clock.measuredAt);
    return words.charAt(0).toUpperCase() + words.slice(1);
  }
  const amount =
    Math.abs(clock.offsetMs) < 120_000 ? seconds(clock.offsetMs) : clockAmount(clock.offsetMs);
  return `${amount} ${clock.offsetMs >= 0 ? 'ahead of' : 'behind'} the server`;
}

const MODE_TEXT: Record<CameraClock['mode'], string> = {
  box: 'Following the server',
  ntp: 'From the NTP server',
  off: 'Not managed',
};

/** The camera's clock in its panel's Overview: the offset, the warning, Sync now and the mode. */
export function CameraClockCard({ cameraId }: { cameraId: string }) {
  const api = useApi();
  const canEdit = usePermissions().has('editDeviceSettings');
  const scope = useContext(CameraSettingsContext);
  const [clock, setClock] = useState<CameraClock | null>(null);
  const [failure, setFailure] = useState<ErrorMessage | null>(null);
  const [loadFailed, setLoadFailed] = useState(false);
  const [syncing, setSyncing] = useState(false);
  const [done, setDone] = useState<string | null>(null);
  const [syncFailed, setSyncFailed] = useState(false);
  // A sync that took is shown on its button and only said; one that did not stays in sight.
  const synced = useConfirmation();
  const saves = scope?.savedCount ?? 0;

  useEffect(() => {
    let live = true;
    api.getCameraClock(cameraId).then(
      (answer) => {
        if (live) {
          setClock(answer);
          setLoadFailed(false);
        }
      },
      () => {
        if (live) setLoadFailed(true);
      },
    );
    return () => {
      live = false;
    };
    // A saved mode override changes what the box does with the camera's clock.
  }, [api, cameraId, saves]);

  if (clock === null) {
    return (
      <section aria-label="Clock" className={timeStyles.clockCard}>
        <Status>{loadFailed ? 'The clock of this camera could not be read.' : ''}</Status>
      </section>
    );
  }

  const own = scope?.stored('clock.sync')?.source === 'camera';
  const items: KeyValueItem[] = [
    { key: 'offset', label: 'Clock', value: clockText(clock) },
    {
      key: 'measured',
      label: 'Measured',
      value: clock.measuredAt
        ? formatDateTime(clock.measuredAt, { seconds: true })
        : 'Not measured yet',
    },
    { key: 'mode', label: 'Mode', value: `${MODE_TEXT[clock.mode]}${own ? ' (this camera)' : ''}` },
  ];

  function sync() {
    setSyncing(true);
    setFailure(null);
    setDone(null);
    setSyncFailed(false);
    api.syncCameraClock(cameraId).then(
      (answer) => {
        setClock(answer);
        setSyncing(false);
        if (answer.state === 'in-sync') {
          setDone('The camera clock was set.');
          synced.confirm('Synced');
        } else {
          setDone('The camera did not take the time.');
          setSyncFailed(true);
        }
      },
      (error: unknown) => {
        setSyncing(false);
        setFailure(describeError(error));
      },
    );
  }

  const notSet = clock.offsetMs !== null && clockIsNotSet(clock.offsetMs);
  // Said once, for a clock that is not set or a Sync now that did not take.
  const hint = notSet || syncFailed;
  // How far out the clock is, in plain units, or that it is not set: never a raw count of seconds.
  const howFar =
    clock.offsetMs === null
      ? ''
      : notSet
        ? clockNotSet(clock.offsetMs, clock.measuredAt)
        : `${clockAmount(clock.offsetMs)} off`;

  return (
    <section aria-label="Clock" className={timeStyles.clockCard}>
      {clock.state === 'drifting' && clock.offsetMs !== null && (
        <Callout tone="warning">
          This camera&rsquo;s clock is {howFar}. Events from it may sit in the wrong place.
        </Callout>
      )}
      {clock.state === 'refused' && (
        <Callout tone="warning">
          The camera refused to be set.{' '}
          {clock.problem ?? 'Events from it may sit in the wrong place.'}
        </Callout>
      )}
      {hint && <p>{CLOCK_RESETS_HINT}</p>}
      <KeyValueList items={items} />
      {clock.zoneTakenAs === 'fixed-offset' && (
        <p>
          This camera took a fixed offset, so a daylight-saving change can leave it an hour out
          until the next hourly sync.
        </p>
      )}
      {canEdit && clock.mode !== 'off' && (
        <div className={timeStyles.clockActions}>
          <Button disabled={syncing} confirmed={synced.confirmed} onClick={sync}>
            Sync now
          </Button>
        </div>
      )}
      <Status className={clock.state === 'in-sync' ? 'sr-only' : undefined}>{done ?? ''}</Status>
      {failure && <Problem message={failure} />}
      {scope !== null && canEdit && (
        <CompactRows value>
          <ChoiceSetting
            scope={scope}
            layer="camera"
            path="clock.sync"
            label="Clock mode"
            info="How the server keeps this camera's clock right. Follows the global setting unless set here."
            look="radios"
            choices={CLOCK_SYNC_CHOICES}
          />
        </CompactRows>
      )}
    </section>
  );
}
