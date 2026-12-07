import { TriangleAlert } from 'lucide-react';
import { useCallback, useEffect, useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useConnectionState, useReconnected } from '../api/connection';
import { useApi } from '../api/context';
import type { Health } from '../api/types';
import { Icon } from '../components/Icon';
import { StatusDot, type StatusTone } from '../components/StatusDot';
import { useModules } from '../modules/useModules';
import styles from './screens.module.css';
import { healthLabel } from './healthLabels';
import { useDismiss } from './useDismiss';

const TONE: Record<Health['status'], StatusTone> = {
  ok: 'success',
  warning: 'warning',
  error: 'danger',
};

const gigabytes = (bytes: number) => `${Math.round(bytes / 1e9)} GB`;

/** The words beside the dot: none when all is well, its short label for one problem, a count for more. */
function shortReason(health: Health | null, names: ReadonlyMap<string, string>): string {
  if (health === null) return 'unknown';
  // An info alert is worth knowing and is no problem: it is in the details and not in the top bar.
  const problems = health.alerts.filter((alert) => alert.severity !== 'info');
  const [first, ...more] = problems;
  if (first === undefined) return 'all good';
  // A camera that stopped sending is named, or counted when they are many. Same words as the Devices page's states.
  for (const [kind, word] of [
    ['camera-offline', 'offline'],
    ['camera-reconnecting', 'reconnecting'],
  ] as const) {
    const same = problems.filter((alert) => alert.kind === kind);
    if (same.length === problems.length) {
      const name = same.length === 1 && same[0]?.cameraId ? names.get(same[0].cameraId) : undefined;
      if (name !== undefined) return `${name}: ${word}`;
      return `${same.length} camera${same.length === 1 ? '' : 's'} ${word}`;
    }
  }
  return more.length === 0 ? healthLabel(first.kind) : `${more.length + 1} problems`;
}

/**
 * The top bar's health indicator, quiet while all is well: one green dot. When something needs
 * attention the dot is amber (red for an error) with the reason beside it, and a click opens the
 * details: every problem and how full the recordings are. It asks the server every quarter
 * minute; a failed call shows "unknown" and is asked again.
 */
export function HealthIndicator({ pollMs = 15_000 }: { pollMs?: number }) {
  const api = useApi();
  const panelId = useId();
  const [health, setHealth] = useState<Health | null>(null);
  const [names, setNames] = useState<ReadonlyMap<string, string>>(new Map());
  const [open, setOpen] = useState(false);
  const root = useRef<HTMLDivElement>(null);
  const trigger = useRef<HTMLButtonElement>(null);
  const { t } = useTranslation('core');
  const { reachable } = useConnectionState();
  // An AI module's problem names its module by id, as a camera's names its camera: titled with its name.
  const modules = useModules();
  // The box answers again: read at once rather than at the next quarter minute.
  const [reconnects, setReconnects] = useState(0);
  useReconnected(() => {
    setReconnects((count) => count + 1);
  });

  useEffect(() => {
    let current = true;
    const read = () => {
      api.getHealth().then(
        (answer) => {
          if (current) setHealth(answer);
        },
        () => {
          if (current) setHealth(null);
        },
      );
    };
    read();
    const timer = setInterval(read, pollMs);
    return () => {
      current = false;
      clearInterval(timer);
    };
  }, [api, pollMs, reconnects]);

  // An alert names its camera by id; the details show the name the user gave it.
  // The top bar names a camera that dropped too, without the panel open. The names are read again
  // with every answer that needs them: a camera renamed while its alert stays up (here, in another
  // tab or on a phone) is called by its new name at the next quarter minute. The names read before
  // stay on screen until the new ones come.
  const needsNames =
    health?.alerts.some(
      (alert) =>
        alert.cameraId !== null &&
        (open || alert.kind === 'camera-offline' || alert.kind === 'camera-reconnecting'),
    ) ?? false;
  useEffect(() => {
    if (!needsNames) return;
    let current = true;
    api.listDevices().then(
      (devices) => {
        if (current) setNames(new Map(devices.map((device) => [device.id, device.name])));
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api, needsNames, health]);

  const close = useCallback((byKeyboard: boolean) => {
    setOpen(false);
    if (byKeyboard) trigger.current?.focus();
  }, []);
  useDismiss(open, root, close);

  const storage = health?.storage ?? null;
  // While Bullseye restarts the health is not "unknown": the app is reconnecting. From 600 px
  // up these words are the only ones on screen (ConnectionBar shows its strip on a phone only).
  const reason = !reachable ? t('connection.health') : shortReason(health, names);
  const quiet =
    reachable && health !== null && health.alerts.every((alert) => alert.severity === 'info');
  // Muted while reconnecting: not a problem of the box to act on, and never red (Connection rule).
  const tone = !reachable ? 'neutral' : health === null ? 'warning' : TONE[health.status];

  return (
    <div ref={root} className={styles.health}>
      <button
        ref={trigger}
        type="button"
        className={styles.healthButton}
        aria-label={`System health: ${reason}`}
        aria-expanded={open}
        aria-controls={open ? panelId : undefined}
        onClick={() => {
          setOpen((was) => !was);
        }}
      >
        <StatusDot tone={tone} />
        {!quiet && (
          <>
            {/* On a phone the words give way to this icon; the popover says the rest. */}
            <span className={styles.healthIcon} data-tone={tone}>
              <Icon icon={TriangleAlert} size="sm" />
            </span>
            {/* Words past 240 px (a very long camera name) are cut: the whole reason is the tooltip. */}
            <span className={styles.healthReason} data-tone={tone} title={reason}>
              {reason}
            </span>
          </>
        )}
      </button>
      {open && (
        <section id={panelId} aria-label="System health" className={styles.popup}>
          {health === null && <p>The health of the server could not be read.</p>}
          {health !== null && health.alerts.length === 0 && <p>Everything is working.</p>}
          {health !== null && health.alerts.length > 0 && (
            <ul className={styles.healthList}>
              {health.alerts.map((alert) => {
                const camera = alert.cameraId === null ? undefined : names.get(alert.cameraId);
                const module = modules.find((each) => each.id === alert.moduleId)?.name;
                const of = camera ?? module;
                return (
                  <li
                    key={`${alert.kind}/${alert.cameraId ?? ''}/${alert.moduleId ?? ''}/${alert.message}`}
                  >
                    <span>
                      {of === undefined
                        ? healthLabel(alert.kind)
                        : `${of}: ${healthLabel(alert.kind)}`}
                    </span>
                    <span className={styles.healthDetail}>{alert.message}</span>
                  </li>
                );
              })}
            </ul>
          )}
          {storage && (
            <>
              <p className={styles.healthFact}>
                {gigabytes(storage.usedBytes)} of {gigabytes(storage.limitBytes)} used
                {storage.limitedByFreeSpace ? ' (limited by free space)' : ''}
              </p>
              {storage.strategy === 'days' && storage.reachDays !== null && (
                <p className={styles.healthFact}>
                  {storage.reachDays >= storage.totalDays
                    ? `${storage.totalDays} days fit.`
                    : `About ${Math.round(storage.reachDays)} days fit; ${storage.totalDays} are asked for.`}
                </p>
              )}
            </>
          )}
        </section>
      )}
    </div>
  );
}
