import { useCallback, useEffect, useState } from 'react';
import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { UpdateOffer, UpdateResult, Updates } from '../../api/types';
import { publishUpdates } from '../../api/updatesFeed';
import { Button } from '../../components/Button';
import { Callout, type CalloutTone } from '../../components/Callout';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { CopyButton } from '../../components/CopyButton';
import { LONG_DURATION_UNITS } from '../../components/DurationField';
import { LoadFailure } from '../../components/LoadFailure';
import type { SaveFailure } from '../../components/saveFailure';
import { SettingGroup } from '../../components/SettingRow';
import { KeyValueList, type KeyValueItem } from '../../components/SidePanel';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { describeError } from '../errors';
import { formatLastEvent } from '../format';
import {
  ChoiceSetting,
  ClockSetting,
  current,
  DurationSetting,
  NumberSetting,
  OnOffSetting,
} from './fields';
import styles from './updates.module.css';
import type { SettingsScope } from './useSettingsScope';

/** The settings the Updates card edits: the version check, its channel and how often it asks. Global only. */
export const UPDATES_PATHS = [
  'updates.check',
  'updates.channel',
  'updates.check_interval',
  'updates.auto',
  'updates.window',
  'updates.min_age_days',
] as const;

/** The version check asks from once an hour to once a week (`SettingCatalog`). */
export const UPDATES_INTERVAL_MIN = 3600;
export const UPDATES_INTERVAL_MAX = 7 * 86_400;

/** While the updater works, the card reads `GET updates` this often, so its button frees itself when the update ends. */
const BUSY_READ_MS = 5000;

const RESULT_TONE: Record<UpdateResult['state'], CalloutTone> = {
  updated: 'info',
  'rolled-back': 'warning',
  interrupted: 'info',
  failed: 'danger',
  refused: 'warning',
};

/** Why the release offered is installed by hand, in a sentence. */
function manualWords(t: TFunction, reason: NonNullable<UpdateOffer['manualReason']>): string {
  switch (reason) {
    case 'breaking':
      return t('updates.manualBreaking');
    case 'compose':
      return t('updates.manualCompose');
    case 'min-upgrade-from':
      return t('updates.manualMinUpgradeFrom');
    case 'updater-absent':
      return t('updates.manualUpdaterAbsent');
  }
}

/** `GET updates` for the card: read when it opens, every 5 s while the updater works, and kept through a failed read. */
function useUpdates() {
  const api = useApi();
  const [state, setState] = useState<{ updates: Updates; at: number } | null>(null);
  const [failure, setFailure] = useState<{ error: unknown } | null>(null);
  const [attempt, setAttempt] = useState(0);
  const take = useCallback((updates: Updates) => {
    setState({ updates, at: Date.now() });
    setFailure(null);
    publishUpdates(updates);
  }, []);
  useEffect(() => {
    let live = true;
    api.getUpdates().then(
      (updates) => {
        if (live) take(updates);
      },
      (error: unknown) => {
        if (live) setFailure({ error });
      },
    );
    return () => {
      live = false;
    };
  }, [api, attempt, take]);
  const busy = state?.updates.updater === 'busy';
  useEffect(() => {
    if (!busy) return;
    const timer = setInterval(() => {
      // Bullseye restarts during an update: a read that fails keeps what the card shows.
      api.getUpdates().then(take, () => undefined);
    }, BUSY_READ_MS);
    return () => {
      clearInterval(timer);
    };
  }, [api, busy, take]);
  return {
    state,
    failure,
    take,
    retry: () => {
      setAttempt((count) => count + 1);
    },
  };
}

/** How the last update ended, in a sentence; null versions read as "the new release" / "the earlier release". */
function ResultCallout({ result }: { result: UpdateResult }) {
  const { t } = useTranslation('core');
  const to = result.to ?? t('updates.theNewRelease');
  const from = result.from ?? t('updates.theEarlierRelease');
  const words =
    result.state === 'updated'
      ? t('updates.updated', { from, to })
      : result.state === 'rolled-back'
        ? t('updates.rolledBack', { from, to })
        : result.state === 'interrupted'
          ? t('updates.interrupted', { to })
          : result.state === 'failed'
            ? t('updates.failed', { from, to })
            : t('updates.refused', { to });
  const said = result.automatic ? `${t('updates.automaticLead')} ${words}` : words;
  return (
    <Callout tone={RESULT_TONE[result.state]}>
      <span data-testid="update-result">{result.error ? `${said} ${result.error}` : said}</span>
    </Callout>
  );
}

/** How the last automatic attempt ended, in a few words for its row: "Rolled back from 0.2.0". */
function automaticWords(t: TFunction, result: UpdateResult): string {
  const to = result.to ?? t('updates.theNewRelease');
  switch (result.state) {
    case 'updated':
      return t('updates.autoUpdated', { to });
    case 'rolled-back':
      return t('updates.autoRolledBack', { to });
    case 'interrupted':
      return t('updates.autoInterrupted', { to });
    case 'failed':
      return t('updates.autoFailed', { to });
    case 'refused':
      return t('updates.autoRefused', { to });
  }
}

/** The steps to update by hand, as the server wrote them, ready to copy; a long line wraps in its box, never widening the page. */
function ManualSteps({ steps }: { steps: string }) {
  const { t } = useTranslation('core');
  return (
    <div className={styles.manual}>
      <div className={styles.manualHead}>
        <span className={styles.manualTitle}>{t('updates.manualSteps')}</span>
        <CopyButton text={steps} label={t('updates.copySteps')} />
      </div>
      <pre className={styles.steps}>
        <code>{steps}</code>
      </pre>
    </div>
  );
}

function releaseItem(
  t: TFunction,
  updates: Updates,
  offered: UpdateOffer | null,
): KeyValueItem | null {
  if (offered !== null) {
    return {
      key: 'newest',
      label: t('updates.newest'),
      value: (
        <span className={styles.release}>
          <span>{offered.version}</span>
          <a href={offered.notes} target="_blank" rel="noreferrer">
            {t('updates.releaseNotes')}
          </a>
        </span>
      ),
      detail:
        offered.oneClick || offered.manualReason === null
          ? undefined
          : manualWords(t, offered.manualReason),
    };
  }
  if (updates.lastCheckResult === 'ok') {
    return { key: 'newest', label: t('updates.newest'), value: t('updates.upToDate') };
  }
  return null;
}

/**
 * Settings › System › Updates (patterns/system.md, Updates): the running version,
 * the last check with Check now, the release offered with its notes on GitHub, then Update now
 * (asked first; busy on the button while the updater works) or the steps by hand, how the last
 * update ended, and the version check's own settings. A development build says so, with no button.
 * Admins only, as the System section is.
 */
export function UpdatesCard({ scope }: { scope: SettingsScope }) {
  const { t } = useTranslation('core');
  const api = useApi();
  const { state, failure, take, retry } = useUpdates();
  const [checking, setChecking] = useState(false);
  const [checkFailure, setCheckFailure] = useState<string | null>(null);
  const [asking, setAsking] = useState(false);
  const [installing, setInstalling] = useState(false);
  const [installFailure, setInstallFailure] = useState<string | null>(null);

  const failureOf = (reason: string | null, clear: () => void): SaveFailure | null =>
    reason === null ? null : { reason, onEnd: clear };

  // Automatic updates install through the updater, and only what the version check offers: they sit under Check for updates, and
  // without the updater they cannot be turned on, the row saying why. Once on, they stay changeable (an admin can always turn them
  // off), and the window shows under them. A development build has none. Until the updater's state is known, Install waits, with
  // nothing said: the reason would be a guess.
  const updaterAbsent = state?.updates.updater === 'absent';
  const autoInstall = current(scope, 'updates.auto') === 'install';
  // Staging installs its newest build without waiting, so there is no wait to set.
  const waits = current(scope, 'updates.channel') !== 'staging';
  const auto =
    state !== null && state.updates.note !== null ? null : (
      <ChoiceSetting
        scope={scope}
        layer="global"
        path="updates.auto"
        label={t('updates.auto')}
        choices={[
          { value: 'off', label: t('updates.autoOff') },
          { value: 'notify', label: t('updates.autoNotify') },
          {
            value: 'install',
            label: t('updates.autoInstall'),
            disabled: (state === null || updaterAbsent) && !autoInstall,
          },
        ]}
        note={updaterAbsent ? t('updates.autoNeedsUpdater') : undefined}
      >
        {autoInstall && (
          <>
            <ClockSetting
              scope={scope}
              layer="global"
              path="updates.window"
              label={t('updates.window')}
            />
            {waits && (
              <NumberSetting
                scope={scope}
                layer="global"
                path="updates.min_age_days"
                label={t('updates.minAge')}
                unit={t('updates.minAgeUnit')}
                min={0}
                max={30}
              />
            )}
          </>
        )}
      </ChoiceSetting>
    );

  // Drawn before and after the updater's state is in, at another place in the card: the key keeps them the same controls, so a
  // field in use keeps the focus and what was typed.
  const settings = (
    <OnOffSetting
      key="settings"
      scope={scope}
      layer="global"
      path="updates.check"
      label={t('updates.check')}
    >
      <ChoiceSetting
        scope={scope}
        layer="global"
        path="updates.channel"
        label={t('updates.channel')}
        choices={[
          { value: 'stable', label: t('updates.channelStable') },
          { value: 'staging', label: t('updates.channelStaging') },
        ]}
      />
      <DurationSetting
        scope={scope}
        layer="global"
        path="updates.check_interval"
        label={t('updates.interval')}
        min={UPDATES_INTERVAL_MIN}
        max={UPDATES_INTERVAL_MAX}
        units={LONG_DURATION_UNITS}
      />
      {auto}
    </OnOffSetting>
  );

  if (state === null) {
    return (
      <SettingGroup title={t('updates.title')} info={t('updates.info')}>
        {failure !== null ? (
          <LoadFailure error={failure.error} onRetry={retry} inline>
            <p role="alert">
              {t('updates.loadFailed')} {describeError(failure.error).title}.
            </p>
          </LoadFailure>
        ) : (
          <SkeletonGroup label={t('updates.title')}>
            <Skeleton height={72} />
          </SkeletonGroup>
        )}
        {settings}
      </SettingGroup>
    );
  }

  const { updates, at } = state;
  const development = updates.note !== null;
  const offered = development ? null : updates.available;
  const busy = updates.updater === 'busy';
  const result = updates.lastResult;
  // An update stopped before the switch may be asked again: Try again takes Update now's place.
  const again =
    result?.state === 'interrupted' && offered !== null && result.to === offered.version;

  const items: KeyValueItem[] = [
    { key: 'running', label: t('updates.running'), value: updates.running },
  ];
  if (!development) {
    items.push({
      key: 'lastCheck',
      label: t('updates.lastCheck'),
      value: !updates.check
        ? t('updates.checkOff')
        : updates.lastCheck === null
          ? t('updates.notYet')
          : formatLastEvent(updates.lastCheck, at),
      detail:
        updates.lastCheckResult === 'failed'
          ? t('updates.checkFailed')
          : updates.lastCheckResult === 'no-info'
            ? t('updates.noInfo')
            : undefined,
    });
    const release = releaseItem(t, updates, offered);
    if (release !== null) items.push(release);
    const automatic = updates.lastAutomatic;
    if (automatic !== null) {
      items.push({
        key: 'lastAutomatic',
        label: t('updates.lastAutomatic'),
        value: automaticWords(t, automatic),
        detail: automatic.at === null ? undefined : formatLastEvent(automatic.at, at),
      });
    }
  }

  const check = async () => {
    setChecking(true);
    try {
      take(await api.checkForUpdates());
    } catch (error) {
      setCheckFailure(describeError(error).title);
    } finally {
      setChecking(false);
    }
  };

  const install = async (version: string) => {
    setInstalling(true);
    try {
      take(await api.installUpdate(version));
      setAsking(false);
    } catch (error) {
      setInstallFailure(describeError(error).title);
    } finally {
      setInstalling(false);
    }
  };

  const footer = development ? undefined : (
    <>
      {offered?.oneClick && (
        <Button
          variant="primary"
          busy={busy}
          disabled={busy}
          onClick={() => {
            setInstallFailure(null);
            setAsking(true);
          }}
        >
          {again && !busy ? t('updates.tryAgain') : t('updates.updateNow')}
        </Button>
      )}
      <Button
        busy={checking}
        disabled={!updates.check}
        title={updates.check ? undefined : t('updates.checkOffReason')}
        saveFailure={failureOf(checkFailure, () => {
          setCheckFailure(null);
        })}
        onClick={() => void check()}
      >
        {t('updates.checkNow')}
      </Button>
    </>
  );

  return (
    <SettingGroup title={t('updates.title')} info={t('updates.info')} footer={footer}>
      <KeyValueList items={items} />
      {development && <Callout>{t('updates.development')}</Callout>}
      {result !== null && !development && <ResultCallout result={result} />}
      {offered !== null && !offered.oneClick && updates.manualSteps !== null && (
        <ManualSteps steps={updates.manualSteps} />
      )}
      {settings}
      {asking && offered !== null && (
        <ConfirmDialog
          title={t('updates.confirmTitle', { version: offered.version })}
          confirmLabel={t('updates.updateNow')}
          busy={installing}
          saveFailure={failureOf(installFailure, () => {
            setInstallFailure(null);
          })}
          onConfirm={() => void install(offered.version)}
          onCancel={() => {
            setAsking(false);
          }}
        >
          {t('updates.confirmBody', {
            version: offered.version,
            running: updates.running.split('+')[0] ?? updates.running,
          })}
        </ConfirmDialog>
      )}
    </SettingGroup>
  );
}
