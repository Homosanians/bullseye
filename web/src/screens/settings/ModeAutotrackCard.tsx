import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { MODE_IDS, type ModeId, type ModeSettingValues } from '../../api/types';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { changedSince } from '../../components/changedSince';
import { useSaveFailures } from '../../components/saveFailure';
import { SegmentedControl } from '../../components/SegmentedControl';
import { SettingGroup, SettingRow } from '../../components/SettingRow';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { describeError } from '../errors';
import { useModeValues } from '../useModeValues';

/** A mode's choice for automatic autotrack: as without a mode (nothing set), or on or off. */
export type AutotrackChoice = 'usual' | 'off' | 'on';

const PATH = 'autotrack.enabled';
const FAILURE = 'modes.autotrack';

/** The choice a mode's stored values make. */
export function choiceOf(values: ModeSettingValues | undefined): AutotrackChoice {
  const value = values?.[PATH];
  return value === undefined ? 'usual' : value ? 'on' : 'off';
}

/** The mode's values with the choice in place of its `autotrack.enabled`; As usual leaves it out. */
export function withChoice(
  values: ModeSettingValues | undefined,
  choice: AutotrackChoice,
): ModeSettingValues {
  const others = Object.fromEntries(
    Object.entries(values ?? {}).filter(([path]) => path !== PATH),
  ) as ModeSettingValues;
  return choice === 'usual' ? others : { ...others, [PATH]: choice === 'on' };
}

/**
 * Settings › Modes, "Automatic autotrack" (2026-11-23, card 2): one row per mode, As
 * usual, Off or On. Only automatic follows (a filter's, Everything's) read it; a click on a
 * picture follows in every mode, and every other screen shows the stored values. Its Save is its
 * own, as the schedule's: off until an edit, busy while Bullseye answers, a refusal its ring.
 */
export function ModeAutotrackCard() {
  const { t } = useTranslation('core');
  const api = useApi();
  const { values, failed, refresh, apply } = useModeValues();
  const failures = useSaveFailures();
  const [edited, setEdited] = useState<Partial<Record<ModeId, AutotrackChoice>>>({});
  const [saving, setSaving] = useState(false);
  const title = t('modes.autotrackTitle');

  if (values === null) {
    return (
      <SettingGroup title={title} info={t('modes.autotrackInfo')}>
        {failed ? (
          <Callout
            tone="danger"
            action={
              <Button variant="link" onClick={refresh}>
                {t('modes.tryAgain')}
              </Button>
            }
          >
            {t('modes.autotrackUnread')}
          </Callout>
        ) : (
          <SkeletonGroup label={title}>
            <Skeleton shape="line" width="60%" />
            <Skeleton shape="line" width="60%" />
          </SkeletonGroup>
        )}
      </SettingGroup>
    );
  }

  const saved = (mode: ModeId) => choiceOf(values[mode]);
  const current = (mode: ModeId) => edited[mode] ?? saved(mode);
  const changed = MODE_IDS.filter((mode) => current(mode) !== saved(mode));
  const dirty = changed.length > 0;

  const save = () => {
    if (!dirty || saving) return;
    setSaving(true);
    Promise.all(
      changed.map((mode) =>
        api.saveModeSettings(mode, withChoice(values[mode], current(mode))).then((view) => {
          apply(view);
          return view;
        }),
      ),
    ).then(
      () => {
        // A choice made meanwhile is still to be saved.
        setEdited((now) => changedSince(now, edited, {}));
        setSaving(false);
        failures.succeed(FAILURE);
      },
      (error: unknown) => {
        const said = describeError(error);
        setSaving(false);
        failures.fail(FAILURE, t('modes.autotrackNotSaved'), said.detail ?? said.title);
      },
    );
  };

  const options = [
    { value: 'usual' as const, label: t('modes.asUsual') },
    { value: 'off' as const, label: t('modes.off') },
    { value: 'on' as const, label: t('modes.on') },
  ];

  return (
    <SettingGroup
      title={title}
      info={t('modes.autotrackInfo')}
      footer={
        <>
          <Button
            variant="primary"
            disabled={!dirty}
            busy={saving}
            saveFailure={failures.of(FAILURE)}
            onClick={save}
          >
            {t('modes.save')}
          </Button>
          {dirty && !saving && (
            <Button
              variant="link"
              onClick={() => {
                setEdited({});
                failures.succeed(FAILURE);
              }}
            >
              {t('modes.discard')}
            </Button>
          )}
          {failures.announcer}
        </>
      }
    >
      {MODE_IDS.map((mode) => {
        const name = mode === 'away' ? t('modes.away') : t('modes.home');
        return (
          <SettingRow
            kind="choice"
            summary={options.find((option) => option.value === current(mode))?.label ?? ''}
            key={mode}
            label={name}
            labelFor="group"
          >
            {(ids) => (
              <SegmentedControl
                label={t('modes.autotrackIn', { mode: name })}
                options={options}
                value={current(mode)}
                invalid={failures.of(FAILURE) !== null && changed.includes(mode)}
                describedBy={ids.describedBy}
                onChange={(choice) => {
                  setEdited((before) => ({ ...before, [mode]: choice }));
                }}
              />
            )}
          </SettingRow>
        );
      })}
    </SettingGroup>
  );
}
