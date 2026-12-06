import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../api/context';
import {
  NOTICE_LEVELS,
  type FilterCondition,
  type FilterConditions,
  type FilterRule,
  type NoticeLevel,
  type SavedFilter,
} from '../api/types';
import { Button } from '../components/Button';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select } from '../components/Select';
import { SettingGroup, SettingNote, SettingRow } from '../components/SettingRow';
import { useSaveFailures } from '../components/saveFailure';
import { Switch } from '../components/Switch';
import {
  SWITCH_OVER_DETAIL,
  SWITCH_OVER_WORDS,
  followRuleRefusalWords,
  isFilterInUse,
  refusalWords,
} from './problems';
import { forgetFollowRule } from '../screens/ptz/followRules';
import { useMyDelivery } from './SubscriptionForm';
import styles from './filters.module.css';
import { levelLine, levelName } from './urgencyWords';

const KEEP_INFO = "Footage of what this filter matches is kept longer (the event's own retention).";
const RULES_INFO = 'For everyone who reads this filter. Each change is saved at once and audited.';
/** The rules on, or off for everyone for a while (a choice saved at once). */
const OFF_FOR = [
  { value: 'on', label: 'On' },
  { value: '1', label: 'Off for 1 hour' },
  { value: '24', label: 'Off for 24 hours' },
  { value: '168', label: 'Off for 7 days' },
  { value: 'off', label: 'Off until turned on again' },
];

/** "Off for everyone until 6 Nov 2026, 18:00", "Off for everyone", or null while the rules act. */
export function rulesOffWords(rules: readonly FilterRule[], now = Date.now()): string | null {
  if (rules.length === 0 || rules.some((rule) => rule.on)) return null;
  const until = rules
    .map((rule) => (rule.offUntil === null ? null : Date.parse(rule.offUntil)))
    .filter((at): at is number => at !== null && at > now);
  if (until.length === 0) return 'Off for everyone';
  return `Off for everyone until ${new Date(Math.min(...until)).toLocaleString('en-GB', { dateStyle: 'medium', timeStyle: 'short' })}`;
}

/** One camera of the box, by its id and name. */
export interface RuleCamera {
  id: string;
  name: string;
}

/**
 * Whether a camera's events can pass the filter, as the box's `FilterConditions.Covers`: every camera condition lets
 * it through, and some OR group does when there are groups. Other conditions do not narrow the cameras.
 */
export function filterCovers(conditions: FilterConditions | null, cameraId: string): boolean {
  const passes = (group: readonly FilterCondition[]): boolean =>
    group.every((condition) =>
      condition.kind === 'camera'
        ? (condition.include.length === 0 || condition.include.includes(cameraId)) &&
          !condition.leaveOut.includes(cameraId)
        : condition.kind === 'any_of'
          ? condition.groups.some(passes)
          : true,
    );
  return conditions !== null && passes(conditions.all);
}

/** The camera a follow rule names; null for none. */
function followCameraOf(rule: FilterRule | undefined): string | null {
  const camera = rule?.params?.camera_id;
  return typeof camera === 'string' && camera !== '' ? camera : null;
}

/** The level an urgency rule holds; normal for none, or one this release cannot read. */
function urgencyOfRule(rule: FilterRule | undefined): NoticeLevel {
  const level = rule?.params?.level;
  return level === 'important' || level === 'critical' ? level : 'normal';
}

/**
 * The administrator's rules of a public filter, a card under
 * Then: Urgency (Normal | Important | Critical for everyone, normal is no rule, its
 * level said in one line with my own channels), Keep footage, one switch; and whether they act, or
 * are off for everyone for a while. Each saves at once (audited, for everyone): a refusal marks its
 * control (README rule 23). `onUrgency` is told each urgency the box took.
 */
/** Bullseye's reason, as it gives it, for no rule on a filter that asks for a face. */
export const FACE_RULES_WORDS =
  "A rule for everyone cannot act on a filter that asks for a person or an unknown face yet. Everyone the filter tells is still told; only those who may see the face get the person's name.";

/** Whether conditions hold a person or an unknown face, in an any-of too. */
export function holdsFace(all: readonly FilterCondition[]): boolean {
  return all.some((condition) =>
    condition.kind === 'identity_match' || condition.kind === 'unknown_face'
      ? true
      : condition.kind === 'any_of' && condition.groups.some((group) => holdsFace(group)),
  );
}

export function FilterRules({
  filter,
  cameras = [],
  onUrgency,
}: {
  filter: SavedFilter;
  /** The box's cameras: those the filter covers and that turn are offered to follow with. */
  cameras?: readonly RuleCamera[];
  onUrgency?: (urgency: NoticeLevel) => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const delivery = useMyDelivery(true);
  const [rules, setRules] = useState<readonly FilterRule[] | null>(null);
  const [inUse, setInUse] = useState(false);
  const [busy, setBusy] = useState(false);
  const refusals = useSaveFailures();
  // The PTZ cameras the filter covers, by their capabilities; null until read.
  const [ptzIds, setPtzIds] = useState<ReadonlySet<string> | null>(null);
  const covered = cameras.filter((camera) => filterCovers(filter.conditions, camera.id));
  const coveredKey = covered.map((camera) => camera.id).join('\n');

  useEffect(() => {
    let live = true;
    const ids = coveredKey === '' ? [] : coveredKey.split('\n');
    void Promise.all(
      ids.map((id) =>
        // A camera that turns and may follow: one with autotrack off, or with no way home, is not offered (the box would refuse it).
        Promise.all([api.getPtzCapabilities(id), api.getCameraSettings(id)]).then(
          ([caps, settings]) =>
            caps.hasPtz &&
            caps.noWayHome !== true &&
            settings.values.find((one) => one.path === 'autotrack.enabled')?.value === true
              ? id
              : null,
          () => null,
        ),
      ),
    ).then((found) => {
      if (live) setPtzIds(new Set(found.filter((id): id is string => id !== null)));
    });
    return () => {
      live = false;
    };
  }, [api, coveredKey]);
  const ptzCameras = ptzIds === null ? null : covered.filter((camera) => ptzIds.has(camera.id));

  useEffect(() => {
    let live = true;
    api.listFilterRules(filter.id).then(
      (list) => {
        if (live) setRules(list);
      },
      () => {
        if (live) setRules([]);
      },
    );
    return () => {
      live = false;
    };
  }, [api, filter.id]);

  const run = useCallback(
    async (
      key: string,
      label: string,
      write: () => Promise<void>,
      words: (failure: unknown) => string = refusalWords,
    ) => {
      setBusy(true);
      try {
        await write();
        setInUse(false);
        refusals.succeed(key);
        return true;
      } catch (failure) {
        if (isFilterInUse(failure)) setInUse(true);
        else refusals.fail(key, label, words(failure));
        return false;
      } finally {
        setBusy(false);
      }
    },
    [refusals],
  );

  if (rules === null) return null;
  const urgencyRule = rules.find((rule) => rule.kind === 'urgency');
  const keep = rules.find((rule) => rule.kind === 'keep_footage');
  const followRule = rules.find((rule) => rule.kind === 'ptz_autotrack');
  const followCamera = followCameraOf(followRule);
  /** Off is no rule; a camera is the one follow rule, made or moved to it. */
  const setFollow = (camera: string | null) => async () => {
    if (camera === null) {
      if (followRule) await remove(followRule)();
    } else if (followRule) {
      replace(
        await api.changeFilterRule(filter.id, followRule.id, {
          offUntil: followRule.offUntil,
          params: { camera_id: camera },
        }),
      );
    } else {
      const made = await api.addFilterRule(filter.id, {
        kind: 'ptz_autotrack',
        params: { camera_id: camera },
      });
      setRules((list) => [...(list ?? []), made]);
    }
    // Live's auto-follow status of the camera it left and the one it went to reads them again (followRules.ts).
    if (followCamera !== null) forgetFollowRule(followCamera);
    if (camera !== null) forgetFollowRule(camera);
  };
  const followOptions = [
    { value: '', label: t('filterFollow.off') },
    ...(ptzCameras ?? []).map((camera) => ({ value: camera.id, label: camera.name })),
  ];
  if (followCamera !== null && !followOptions.some((option) => option.value === followCamera)) {
    followOptions.push({
      value: followCamera,
      label: cameras.find((camera) => camera.id === followCamera)?.name ?? followCamera,
    });
  }
  const urgency = urgencyOfRule(urgencyRule);
  const off = rulesOffWords(rules);
  const offOptions =
    off === null
      ? OFF_FOR
      : [{ value: 'now', label: off.replace(' for everyone', '') }, ...OFF_FOR];
  const offValue = off === null ? 'on' : 'now';
  const replace = (kept: FilterRule) => {
    setRules((list) => (list ?? []).map((one) => (one.id === kept.id ? kept : one)));
    // A follow rule turned on or off: Live's auto-follow status of its camera reads it again (followRules.ts).
    const camera = kept.kind === 'ptz_autotrack' ? followCameraOf(kept) : null;
    if (camera !== null) forgetFollowRule(camera);
  };
  const addKeep = async () => {
    const made = await api.addFilterRule(filter.id, { kind: 'keep_footage' });
    setRules((list) => [...(list ?? []), made]);
  };
  /** Normal is no rule; Important or Critical is the one urgency rule, made or changed. */
  const setUrgency = (next: NoticeLevel) => async () => {
    if (next === 'normal') {
      if (urgencyRule) await remove(urgencyRule)();
    } else if (urgencyRule) {
      replace(
        await api.changeFilterRule(filter.id, urgencyRule.id, {
          offUntil: urgencyRule.offUntil,
          params: { level: next },
        }),
      );
    } else {
      const made = await api.addFilterRule(filter.id, { kind: 'urgency', params: { level: next } });
      setRules((list) => [...(list ?? []), made]);
    }
    onUrgency?.(next);
  };
  const remove = (rule: FilterRule) => async () => {
    await api.removeFilterRule(filter.id, rule.id);
    setRules((list) => (list ?? []).filter((one) => one.id !== rule.id));
  };
  /** Every rule on, or off for everyone with its end. */
  const turn = (on: boolean, offUntil: string | null) => async () => {
    for (const rule of rules) {
      replace(
        await api.changeFilterRule(
          filter.id,
          rule.id,
          on ? { on: true, offUntil: null } : { on: false, offUntil },
        ),
      );
    }
  };

  // A filter that asks for a person or an unknown face takes no rule for everyone:
  // Bullseye refuses one, so none is offered. One kept from before may only be turned off or
  // removed, each its own button, busy and refused on itself.
  if (holdsFace(filter.conditions?.all ?? [])) {
    const ruleName = (rule: FilterRule) =>
      rule.kind === 'urgency'
        ? t('urgency.label')
        : rule.kind === 'ptz_autotrack'
          ? t('filterFollow.label')
          : t('filterRules.keepFootage');
    return (
      <SettingGroup title={t('filterRules.forEveryone')} info={RULES_INFO}>
        <SettingNote>{FACE_RULES_WORDS}</SettingNote>
        {rules.map((rule) => (
          <SettingRow key={rule.id} label={ruleName(rule)}>
            <div className={styles.filtersActions}>
              {rule.on && (
                <Button
                  variant="link"
                  aria-label={t('filterRules.turnOffNamed', { rule: ruleName(rule) })}
                  disabled={busy}
                  saveFailure={refusals.of(`off-${rule.id}`)}
                  onClick={() => {
                    void run(`off-${rule.id}`, ruleName(rule), async () => {
                      replace(
                        await api.changeFilterRule(filter.id, rule.id, {
                          on: false,
                          offUntil: null,
                        }),
                      );
                    });
                  }}
                >
                  {t('filterRules.turnOff')}
                </Button>
              )}
              <Button
                variant="link"
                aria-label={t('filterRules.removeNamed', { rule: ruleName(rule) })}
                disabled={busy}
                saveFailure={refusals.of(`remove-${rule.id}`)}
                onClick={() => {
                  void run(`remove-${rule.id}`, ruleName(rule), remove(rule));
                }}
              >
                {t('filterRules.remove')}
              </Button>
            </div>
          </SettingRow>
        ))}
        {refusals.announcer}
      </SettingGroup>
    );
  }

  return (
    <SettingGroup title={t('filterRules.forEveryone')} info={RULES_INFO}>
      <SettingRow
        kind="choice"
        summary={levelName(t, urgency)}
        saveFailure={refusals.of('urgency')}
        label={t('urgency.label')}
        labelFor="group"
        info={t('urgency.info')}
        note={levelLine(t, urgency, delivery)}
      >
        {(ids) => (
          <SegmentedControl<NoticeLevel>
            label={t('urgency.label')}
            // Off while a rule is written: one press, one rule (no second rule on a double press).
            options={NOTICE_LEVELS.map((level) => ({
              value: level,
              label: levelName(t, level),
              disabled: busy,
            }))}
            value={urgency}
            saveFailure={refusals.of('urgency')}
            onChange={(next) => {
              void run('urgency', t('urgency.label'), setUrgency(next)).then((saved) => {
                if (saved) ids.closeSheet?.();
              });
            }}
          />
        )}
      </SettingRow>
      <SettingRow label="Keep footage" info={KEEP_INFO}>
        {(ids) => (
          <Switch
            id={ids.controlId}
            label="Keep footage"
            hideLabel
            checked={keep !== undefined}
            disabled={busy}
            saveFailure={refusals.of('keep')}
            onChange={(on) => {
              if (on) void run('keep', t('filterRules.keepFootage'), addKeep);
              else if (keep) void run('keep', t('filterRules.keepFootage'), remove(keep));
            }}
          />
        )}
      </SettingRow>
      {(followCamera !== null || (ptzCameras?.length ?? 0) > 0) && (
        <SettingRow
          kind="choice"
          summary={
            followOptions.find((option) => option.value === (followCamera ?? ''))?.label ?? ''
          }
          saveFailure={refusals.of('follow')}
          label={t('filterFollow.label')}
          info={t('filterFollow.info')}
        >
          {(ids) => (
            <Select
              id={ids.controlId}
              label={t('filterFollow.label')}
              hideLabel
              disabled={busy}
              saveFailure={refusals.of('follow')}
              options={followOptions}
              value={followCamera ?? ''}
              onChange={(event) => {
                const next = event.target.value === '' ? null : event.target.value;
                void run(
                  'follow',
                  t('filterFollow.label'),
                  setFollow(next),
                  followRuleRefusalWords,
                ).then((saved) => {
                  if (saved) ids.closeSheet?.();
                });
              }}
            />
          )}
        </SettingRow>
      )}
      {rules.length > 0 && (
        <SettingRow
          kind="choice"
          summary={offOptions.find((option) => option.value === offValue)?.label ?? ''}
          saveFailure={refusals.of('off')}
          label="Rules"
        >
          {(ids) => (
            <Select
              id={ids.controlId}
              label="Rules"
              hideLabel
              disabled={busy}
              saveFailure={refusals.of('off')}
              options={offOptions}
              value={offValue}
              onChange={(event) => {
                const choice = event.target.value;
                if (choice === 'now') return;
                void run(
                  'off',
                  'The rules',
                  choice === 'on'
                    ? turn(true, null)
                    : turn(
                        false,
                        choice === 'off'
                          ? null
                          : new Date(Date.now() + Number(choice) * 3_600_000).toISOString(),
                      ),
                ).then((saved) => {
                  if (saved) ids.closeSheet?.();
                });
              }}
            />
          )}
        </SettingRow>
      )}
      {inUse && (
        <SettingNote>
          <strong>{SWITCH_OVER_WORDS}.</strong> {SWITCH_OVER_DETAIL}
        </SettingNote>
      )}
      {refusals.announcer}
    </SettingGroup>
  );
}
