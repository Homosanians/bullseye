import { useCallback, useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import type { Settings, SettingSource } from '../../api/types';
import { Button } from '../../components/Button';
import { Collapsible } from '../../components/Collapsible';
import { Group, Groups } from '../../components/Grouping';
import { useSaveFailures } from '../../components/saveFailure';
import { SavingFields } from '../../components/SavingFields';
import { Status } from '../../components/Status';
import { Switch } from '../../components/Switch';
import { describeError } from '../errors';
import styles from './ptz.module.css';
import type { PtzControl } from './usePtz';

/** The three settings that make a camera's controls go the way they say, in the order the panel shows them. */
export const AXIS_SETTINGS = [
  {
    path: 'ptz.swap_axes',
    label: 'Swap up/down with left/right',
    hint: 'Turn this on when Up moves the camera sideways.',
  },
  {
    path: 'ptz.invert_pan',
    label: 'Invert left and right',
    hint: 'Turn this on when Right moves it left.',
  },
  {
    path: 'ptz.invert_tilt',
    label: 'Invert up and down',
    hint: 'Turn this on when Up moves it down.',
  },
] as const;

type AxisPath = (typeof AXIS_SETTINGS)[number]['path'];

interface Axis {
  value: boolean;
  source: SettingSource;
}

type Axes = Record<AxisPath, Axis>;

function read(settings: Settings): Axes {
  const entry = (path: AxisPath): Axis => {
    const found = settings.values.find((candidate) => candidate.path === path);
    return { value: found?.value === true, source: found?.source ?? 'default' };
  };
  return {
    'ptz.swap_axes': entry('ptz.swap_axes'),
    'ptz.invert_pan': entry('ptz.invert_pan'),
    'ptz.invert_tilt': entry('ptz.invert_tilt'),
  };
}

/** What the test asked, so that the words that follow say which button was pressed. */
const TESTS = [
  {
    name: 'Up',
    request: { tilt: 1 },
    goes: 'up',
    fix: 'If it went down, turn on “Invert up and down”. If it went left or right, turn on “Swap up/down with left/right”.',
  },
  {
    name: 'Right',
    request: { pan: 1 },
    goes: 'right',
    fix: 'If it went left, turn on “Invert left and right”. If it went up or down, turn on “Swap up/down with left/right”.',
  },
] as const;

/**
 * "Controls go the wrong way?": the three switches that swap or invert the camera's axes, saved for this camera at once and
 * applied by the box (so every screen agrees), and a short live test: press Up, see whether the camera went up. The words under the
 * test say which switch fits what was seen. Nothing here is a rule about a make or a model: it is the person's setting for the camera.
 */
export function PtzDirections({ control }: { control: PtzControl }) {
  const api = useApi();
  const { deviceId, offer, blocked } = control;
  const [axes, setAxes] = useState<Axes | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [pending, setPending] = useState(false);
  const failures = useSaveFailures();

  const load = useCallback(() => {
    api.getCameraSettings(deviceId).then(
      (settings) => {
        setAxes(read(settings));
      },
      () => {
        setAxes(null);
      },
    );
  }, [api, deviceId]);
  useEffect(() => {
    load();
  }, [load]);

  const change = (path: AxisPath, value: boolean | 'global') => {
    if (pending) return;
    setPending(true);
    setMessage(null);
    const request = value === 'global' ? { inherit: [path] } : { values: { [path]: value } };
    api.updateCameraSettings(deviceId, request).then(
      (settings) => {
        setPending(false);
        setAxes(read(settings));
        failures.succeed(path);
      },
      (error: unknown) => {
        // The switch keeps its old value and says why (README rule 23), never a line.
        setPending(false);
        const text = describeError(error);
        failures.fail(
          path,
          AXIS_SETTINGS.find((setting) => setting.path === path)?.label ?? path,
          text.detail ? `${text.title}. ${text.detail}` : text.title,
        );
      },
    );
  };

  const test = (which: (typeof TESTS)[number]) => {
    if (pending || blocked) return;
    setMessage(null);
    api.nudgePtz(deviceId, which.request).then(
      () => {
        setMessage(`Sent “${which.name}”. Did the camera go ${which.goes}? ${which.fix}`);
      },
      (error: unknown) => {
        control.fail(error);
      },
    );
  };

  if (axes === null) return null;
  return (
    <Collapsible title="Controls go the wrong way?" className={styles.ptzDirections}>
      {/* Groups: the tests with what they are for, each switch with its note, then the result. */}
      <Groups>
        <Group>
          <p className={styles.ptzHint}>
            Some cameras turn the wrong way. Press a test button, watch the camera, and turn on the
            switch that fits. This is saved for this camera only.
          </p>
          <div className={styles.ptzDirectionTests} role="group" aria-label="Test the directions">
            {TESTS.map((which) => (
              <Button
                key={which.name}
                disabled={blocked || pending || !offer?.nudge}
                onClick={() => {
                  test(which);
                }}
              >
                Test: press {which.name}
              </Button>
            ))}
          </div>
        </Group>
        <SavingFields busy={pending}>
          <ul className={styles.ptzAxisList}>
            {AXIS_SETTINGS.map((setting) => {
              const axis = axes[setting.path];
              return (
                <li key={setting.path} className={styles.ptzAxisRow}>
                  <Switch
                    label={setting.label}
                    checked={axis.value}
                    saveFailure={failures.of(setting.path)}
                    onChange={(next) => {
                      change(setting.path, next);
                    }}
                  />
                  <span className={styles.ptzHint}>{setting.hint}</span>
                  {axis.source === 'camera' && (
                    <Button
                      variant="link"
                      aria-label={`Use the global value for ${setting.label}`}
                      onClick={() => {
                        change(setting.path, 'global');
                      }}
                    >
                      Use the global value
                    </Button>
                  )}
                </li>
              );
            })}
          </ul>
        </SavingFields>
        <Status className={styles.ptzResult}>{message}</Status>
        {failures.announcer}
      </Groups>
    </Collapsible>
  );
}
