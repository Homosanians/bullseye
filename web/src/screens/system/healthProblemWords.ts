import type { TFunction } from 'i18next';
import type { EventSeverity } from '../../api/types';
import type { StatusTone } from '../../components/StatusDot';

const MINUTE_MS = 60_000;
const HOUR_MS = 60 * MINUTE_MS;
const DAY_MS = 24 * HOUR_MS;

/** A span in the screen's words: "40 s", "12 min", "1 h 37 min", "2 d 3 h". */
export function spanWords(t: TFunction, ms: number): string {
  const span = Math.max(0, ms);
  if (span < MINUTE_MS) return t('healthProblems.seconds', { count: Math.round(span / 1000) });
  if (span < HOUR_MS) return t('healthProblems.minutes', { count: Math.floor(span / MINUTE_MS) });
  if (span < DAY_MS) {
    const hours = Math.floor(span / HOUR_MS);
    const minutes = Math.floor((span % HOUR_MS) / MINUTE_MS);
    return minutes === 0
      ? t('healthProblems.hours', { count: hours })
      : t('healthProblems.hoursMinutes', { hours, minutes });
  }
  return t('healthProblems.daysHours', {
    days: Math.floor(span / DAY_MS),
    hours: Math.floor((span % DAY_MS) / HOUR_MS),
  });
}

/**
 * A health problem's drops and lost footage, joined by a comma: "3 drops, 12 min lost", "1 drop,
 * nothing lost". Null for an event that carries neither (not a camera health problem).
 */
export function costWords(
  t: TFunction,
  count: number | undefined,
  lostSeconds: number | undefined,
): string | null {
  if (count === undefined && lostSeconds === undefined) return null;
  const lost =
    lostSeconds !== undefined && lostSeconds > 0
      ? t('healthProblems.lost', { duration: spanWords(t, lostSeconds * 1000) })
      : t('healthProblems.nothingLost');
  return [t('healthProblems.drops', { count: count ?? 1 }), lost].join(', ');
}

/** The active row's second line: "For 40 min, 3 drops, 12 min lost". */
export function activeLine(
  t: TFunction,
  activeMs: number,
  count: number,
  lostSeconds: number,
  health: boolean,
): string {
  const since = t('healthProblems.activeFor', { duration: spanWords(t, activeMs) });
  if (!health) return since;
  return [since, costWords(t, count, lostSeconds)].join(', ');
}

/** The dot's colour for a severity: an error is danger, a warning a warning, info quiet. */
export function severityTone(severity: EventSeverity): StatusTone {
  return severity === 'error' ? 'danger' : severity === 'warning' ? 'warning' : 'info';
}

/** The severity in words, for people who cannot see the dot. */
export function severityWords(t: TFunction, severity: EventSeverity): string {
  return severity === 'error'
    ? t('healthProblems.severityError')
    : severity === 'warning'
      ? t('healthProblems.severityWarning')
      : t('healthProblems.severityInfo');
}
