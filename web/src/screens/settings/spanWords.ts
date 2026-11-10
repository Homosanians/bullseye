import type { TFunction } from 'i18next';

/** Seconds as a span in its largest units: "45 s", "10 min", "1 h 5 min" (1f Task 19). */
export function spanWords(t: TFunction<'core'>, seconds: number): string {
  const whole = Math.max(0, Math.round(seconds));
  if (whole < 60) return t('tier2.seconds', { count: whole });
  const minutes = Math.round(whole / 60);
  if (minutes < 60) return t('tier2.minutes', { count: minutes });
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  return rest === 0
    ? t('tier2.hours', { count: hours })
    : t('tier2.hoursMinutes', { hours, minutes: rest });
}
