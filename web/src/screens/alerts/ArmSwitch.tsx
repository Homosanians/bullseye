import { useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { ArmedState } from '../../api/types';
import { cx } from '../../components/cx';
import { InfoTip } from '../../components/InfoTip';
import { Switch } from '../../components/Switch';
import styles from './alerts.module.css';

/** The switch's (i): what Disarmed changes, and who may switch it. */
export const ARMED_INFO =
  'Disarmed, the alert rules set to push only while armed are quiet: they send nothing. Every alert still goes in the feed.';
const LOCKED_INFO = 'Switched by anyone who may watch a camera live.';

/**
 * Armed or Disarmed, in the top bar and in the phone's More: one switch for the
 * box. Anyone who may watch a camera live switches it; the weekly schedule is an administrator's
 * (on the Rules tab). Read once when shown; a refused switch goes back. `wide`: the label at the
 * start and the switch at the end of the line, as More's rows have it.
 */
export function ArmSwitch({
  className,
  wide = false,
  bare = false,
  tipless = false,
}: {
  className?: string;
  wide?: boolean;
  /** In a setting row, which names it and holds its (i): the switch alone. */
  bare?: boolean;
  /** The switch alone, its name a tooltip, where the room is short (a tablet's top bar, as the rail's names); More and the Rules tab keep its words and (i). */
  tipless?: boolean;
}) {
  const api = useApi();
  const { has } = usePermissions();
  const [state, setState] = useState<ArmedState | null>(null);
  const [saving, setSaving] = useState(false);

  useEffect(() => {
    let live = true;
    api.getArmed().then(
      (answer) => {
        if (live) setState(answer);
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api]);

  const may = has('live');
  if (state === null) return null;
  return (
    <span className={cx(styles.armSwitch, className)} data-testid="arm-switch">
      <Switch
        label="Armed"
        hideLabel={bare || tipless}
        title={tipless ? 'Armed' : undefined}
        labelPlacement={wide ? 'start' : 'end'}
        checked={state.armed}
        disabled={!may || saving}
        onChange={(armed) => {
          const was = state;
          setState({ ...state, armed });
          setSaving(true);
          api.putArmed({ armed }).then(
            (answer) => {
              setState(answer);
              setSaving(false);
            },
            () => {
              setState(was);
              setSaving(false);
            },
          );
        }}
        after={
          bare || tipless ? undefined : (
            <InfoTip about="Armed" placement="bottom">
              {may ? ARMED_INFO : `${ARMED_INFO} ${LOCKED_INFO}`}
            </InfoTip>
          )
        }
      />
    </span>
  );
}
