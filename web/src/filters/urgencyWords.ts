import type { TFunction } from 'i18next';
import { NOTICE_LEVELS, type DeliverySettings, type NoticeLevel } from '../api/types';

/*
 * One urgency scale: the filter carries the urgency (Normal, Important, Critical, set
 * by an administrator for everyone), and each person may nudge it one level for themselves. Each
 * level is said with one line of what it does with the viewer's own channels (their table in
 * Settings, Notifications), so the choice is never abstract.
 */

/** The filter's urgency moved by a nudge, within normal and critical. */
export function nudged(urgency: NoticeLevel, nudge: number): NoticeLevel {
  const at = Math.min(2, Math.max(0, NOTICE_LEVELS.indexOf(urgency) + nudge));
  return NOTICE_LEVELS[at] ?? 'normal';
}

/** Normal, Important, Critical. */
export function levelName(t: TFunction, level: NoticeLevel): string {
  if (level === 'critical') return t('filters.notify.level.critical');
  if (level === 'important') return t('filters.notify.level.important');
  return t('filters.notify.level.normal');
}

/** A channel's name: the known ones from the catalog, one added later by its own name. */
export function channelName(t: TFunction, channel: string): string {
  if (channel === 'push') return t('filters.notify.channel.push');
  if (channel === 'email') return t('filters.notify.channel.email');
  return channel.charAt(0).toUpperCase() + channel.slice(1);
}

/**
 * "Critical: Push, E-mail, even in quiet hours and a pause": what the level does with the viewer's
 * channels. Null until their settings are read (the line is left out, never a placeholder).
 */
export function levelLine(
  t: TFunction,
  level: NoticeLevel,
  delivery: DeliverySettings | null,
  /** A critical filter's guarantee kept below critical: the level's channels, critical's timing. */
  guaranteed = false,
): string | null {
  if (delivery === null) return null;
  const name = levelName(t, level);
  const channels = delivery.channels[level];
  if (channels.length === 0 && !guaranteed) return t('urgency.line.none', { level: name });
  const words = (channels.length === 0 ? delivery.channels.critical : channels)
    .map((one) => channelName(t, one))
    .join(', ');
  if (level === 'critical' || guaranteed)
    return t('urgency.line.critical', { level: name, channels: words });

  if (level === 'important') return t('urgency.line.important', { level: name, channels: words });
  return t('urgency.line.normal', { level: name, channels: words });
}

/**
 * The "For me" choices: as the filter, one level louder, one quieter; a nudge of two the
 * migration kept is offered only while it is the current one, so it is never rewritten unasked.
 */
export function nudgeOptions(t: TFunction, current: number, quieter = true) {
  return [
    ...(current <= -2 ? [{ value: '-2', label: t('urgency.quieterTwo') }] : []),
    // An administrator's mandatory subscription is never quieter than the filter (owner to confirm), unless it is already.
    ...(quieter || current < 0 ? [{ value: '-1', label: t('urgency.quieter') }] : []),
    { value: '0', label: t('urgency.follows') },
    { value: '1', label: t('urgency.louder') },
    ...(current >= 2 ? [{ value: '2', label: t('urgency.louderTwo') }] : []),
  ];
}
