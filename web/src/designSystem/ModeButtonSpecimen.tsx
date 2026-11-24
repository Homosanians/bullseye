import { DoorOpen, House } from 'lucide-react';
import { useState } from 'react';
import type { ModesView, WeekSchedule } from '../api/types';
import { Button } from '../components/Button';
import { ErrorBlock } from '../components/ErrorBlock';
import { Icon } from '../components/Icon';
import { SettingGroup } from '../components/SettingRow';
import { WeekScheduleField } from '../components/WeekScheduleField';
import { ModeButtonPending, ModeButtonView, ModePanel } from '../components/ModeButton';
import { StatusDot } from '../components/StatusDot';
import settingsStyles from '../screens/settings/settings.module.css';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/*
 * Home and Away (modes plan, Task 2) on the design-system page: the top bar's mode button and its
 * popup, drawn from a made-up answer with no server; beside it, the mode drawn as a status.
 */

const SIX_PM = (() => {
  const at = new Date();
  at.setHours(18, 0, 0, 0);
  return at.toISOString();
})();

const AWAY: ModesView = {
  active: { mode: 'away', reason: 'manual_until', until: SIX_PM },
  modes: [
    { id: 'home', builtIn: true },
    { id: 'away', builtIn: true },
  ],
  schedule: null,
  manual: {
    mode: 'away',
    setAt: new Date().toISOString(),
    hold: 'schedule',
    by: { kind: 'user', id: 'anna', name: 'Anna' },
  },
  nextChange: SIX_PM,
};

const nothing = () => Promise.resolve();

export function ModeButtonSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <div className={styles.stack}>
            <div className={styles.row}>
              <ModeButtonView
                view={AWAY}
                phone={false}
                canSwitch
                onSwitch={nothing}
                onBack={nothing}
              />
              <ModeButtonView view={AWAY} phone canSwitch onSwitch={nothing} onBack={nothing} />
              <ModeButtonPending phone={false} reason={null} />
              <ModeButtonPending
                phone={false}
                reason="The mode could not be read: Bullseye is starting or the network is down."
              />
            </div>
            <div className={styles.panel}>
              <ModePanel view={AWAY} canSwitch onSwitch={nothing} onBack={nothing} />
            </div>
          </div>
        ),
        why: 'a borderless button before the health indicator, the icon and "Away mode" (the icon alone on a phone, named "Mode: Away"); its box held by skeletons until the answer, disabled with the reason if it fails; its popup says why, offers Home | Away, how long, and the switch busy until Bullseye answers, a refusal marked on that button.',
      }}
      bad={{
        example: (
          <div className={styles.stack}>
            <div className={styles.row}>
              <span>Home</span>
              <span>
                <Icon icon={House} size="sm" /> Home
              </span>
              <span>
                <StatusDot tone="warning" /> Mode · Away
              </span>
              <button type="button">
                <Icon icon={DoorOpen} size="sm" /> Flip
              </button>
            </div>
            <ErrorBlock title="The mode was not switched" detail="Bullseye did not answer." />
          </div>
        ),
        why: 'the bare name beside a site called Home ("Home … Home"); the mode as a coloured badge or dot; a one-tap flip with no hold choice; "Mode · Away"; a refusal as a block of text and a Try again instead of on its button.',
      }}
    />
  );
}

/** Weekdays 08:00 to 18:00 painted: Away while at work. */
const WORK_WEEK: WeekSchedule = Array.from({ length: 7 }, (_, day) =>
  day < 5 ? `${'0'.repeat(8)}${'1'.repeat(10)}${'0'.repeat(6)}` : '0'.repeat(24),
);

function ScheduleCard() {
  const [week, setWeek] = useState(WORK_WEEK);
  const edited = week.join() !== WORK_WEEK.join();
  return (
    <SettingGroup
      title="Schedule"
      info="Bullseye is in Away during the painted hours and in Home during the rest."
      footer={
        <>
          <Button variant="primary" disabled={!edited}>
            Save
          </Button>
          {edited && (
            <Button
              variant="link"
              onClick={() => {
                setWeek(WORK_WEEK);
              }}
            >
              Discard
            </Button>
          )}
        </>
      }
    >
      <p className={settingsStyles.modeCaption}>
        <span>Painted hours are Away</span>
        <span className={settingsStyles.modeZone}>On the server&rsquo;s clock, Europe/Berlin</span>
      </p>
      <WeekScheduleField value={week} onChange={setWeek} />
    </SettingGroup>
  );
}

export function ModeScheduleSpecimen() {
  return (
    <DoDont
      stacked
      good={{
        example: <ScheduleCard />,
        why: 'one week grid, painted hours Away and the rest Home, captioned so, on the server’s clock with its zone named; the card’s own Save, off until an edit and busy while Bullseye answers.',
      }}
      bad={{
        example: (
          <SettingGroup title="Schedule">
            <p>Home · Away · Night</p>
            <WeekScheduleField value={WORK_WEEK} onChange={() => undefined} />
            <p>Saved</p>
          </SettingGroup>
        ),
        why: 'a third mode for the night (night is a time: a filter’s time condition), a grid that saves as each hour is painted (each save can change the mode and logs it), and "Saved" as status text.',
      }}
    />
  );
}
