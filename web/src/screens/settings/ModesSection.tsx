import { Info } from 'lucide-react';
import { useId, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { MODE_SCHEDULE_HOURS, type WeekSchedule } from '../../api/types';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { useSaveFailures } from '../../components/saveFailure';
import { SettingGroup, SettingNote } from '../../components/SettingRow';
import { Skeleton } from '../../components/Skeleton';
import { WeekScheduleField } from '../../components/WeekScheduleField';
import { useBoxFormat } from '../../time/boxTime';
import { areaHref } from '../areas';
import { describeError } from '../errors';
import { useModes } from '../useModes';
import styles from './settings.module.css';

const DAYS = 7;
const HOURS = 24;

/** The schedule (168 mode ids, Monday 00:00 first) as the grid: an hour painted is Away. No schedule is Home all week. */
export function scheduleToWeek(schedule: readonly string[] | null): WeekSchedule {
  return Array.from({ length: DAYS }, (_, day) =>
    Array.from({ length: HOURS }, (_, hour) =>
      schedule?.[day * HOURS + hour] === 'away' ? '1' : '0',
    ).join(''),
  );
}

/** The grid as the schedule to save: 168 ids, or null when no hour is painted (no schedule, Home all week). */
export function weekToSchedule(week: WeekSchedule): string[] | null {
  const hours = Array.from({ length: MODE_SCHEDULE_HOURS }, (_, at) =>
    week[Math.floor(at / HOURS)]?.[at % HOURS] === '1' ? 'away' : 'home',
  );
  return hours.includes('away') ? hours : null;
}

const SCHEDULE_FAILURE = 'modes.schedule';

/**
 * The Schedule card: one week of hours, painted hours Away and the rest Home, on the server's
 * clock. Its Save is its own (off until an edit, busy while Bullseye answers, a refusal its ring);
 * a schedule is saved whole, never as each hour is painted, since each save can change the mode.
 */
function ScheduleCard() {
  const { t } = useTranslation('core');
  const api = useApi();
  const { data, failed, refresh, apply } = useModes();
  const zone = useBoxFormat()?.zone;
  const failures = useSaveFailures();
  const [edited, setEdited] = useState<WeekSchedule | null>(null);
  const [saving, setSaving] = useState(false);
  const captionId = useId();

  if (data === null) {
    return (
      <SettingGroup title={t('modes.scheduleTitle')} info={t('modes.scheduleInfo')}>
        {failed ? (
          <Callout
            tone="danger"
            action={
              <Button variant="link" onClick={refresh}>
                {t('modes.tryAgain')}
              </Button>
            }
          >
            {t('modes.unknown')}
          </Callout>
        ) : (
          <Skeleton shape="block" width="100%" height={160} />
        )}
      </SettingGroup>
    );
  }

  const saved = scheduleToWeek(data.schedule);
  const week = edited ?? saved;
  const dirty = edited !== null && edited.join() !== saved.join();

  const save = () => {
    if (!dirty || saving) return;
    setSaving(true);
    api.saveModeSchedule(weekToSchedule(week)).then(
      (view) => {
        apply(view);
        // Hours painted meanwhile are still to be saved.
        setEdited((now) => (now === edited ? null : now));
        setSaving(false);
        failures.succeed(SCHEDULE_FAILURE);
      },
      (error: unknown) => {
        const said = describeError(error);
        setSaving(false);
        failures.fail(SCHEDULE_FAILURE, t('modes.scheduleNotSaved'), said.detail ?? said.title);
      },
    );
  };

  return (
    <SettingGroup
      title={t('modes.scheduleTitle')}
      info={t('modes.scheduleInfo')}
      footer={
        <>
          {/* eslint-disable-next-line bullseye/saving-fields -- Hours painted since stay, in save. */}
          <Button
            variant="primary"
            disabled={!dirty}
            busy={saving}
            saveFailure={failures.of(SCHEDULE_FAILURE)}
            onClick={save}
          >
            {t('modes.save')}
          </Button>
          {dirty && !saving && (
            <Button
              variant="link"
              onClick={() => {
                setEdited(null);
                failures.succeed(SCHEDULE_FAILURE);
              }}
            >
              {t('modes.discard')}
            </Button>
          )}
          {failures.announcer}
        </>
      }
    >
      <div className={styles.modeSchedule}>
        <p id={captionId} className={styles.modeCaption}>
          <span>{t('modes.scheduleCaption')}</span>
          {zone !== undefined && (
            <span className={styles.modeZone}>{t('modes.scheduleZone', { zone })}</span>
          )}
        </p>
        <WeekScheduleField
          value={week}
          describedBy={captionId}
          invalid={failures.of(SCHEDULE_FAILURE) !== null}
          onChange={(next) => {
            setEdited(next);
          }}
        />
      </div>
    </SettingGroup>
  );
}

/**
 * Settings › Modes (admins): Home and Away. The Schedule card, then `cards`: the slot later tasks
 * add their cards to (automatic autotrack, the filters that check the mode). Programs switch the mode too, with tokens that
 * are made where all of a program's are.
 */
export function ModesSection({ cards }: { cards?: ReactNode }) {
  const { t } = useTranslation('core');
  return (
    <>
      <ScheduleCard />
      {cards}
      <SettingNote icon={Info}>
        {t('modes.programs')}{' '}
        <a href={`${areaHref('settings')}/api`} className={styles.link}>
          {t('accessTokens.title')}
        </a>
      </SettingNote>
    </>
  );
}
