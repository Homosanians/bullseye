import { Fragment } from 'react';
import { useTranslation } from 'react-i18next';
import { settingDefault } from '../../api/settingDefaults';
import type { SettingData } from '../../api/types';
import { current } from './fields';
import type { GridStrategy } from './retentionGrid';
import type { SettingsScope } from './useSettingsScope';

export const EVENT_LOG_DAYS_PATH = 'logs.event_days';

/** The System page, where Keep events for is (as `MODES_HREF`: the areas, imported here, would make a cycle through the pages). */
const SYSTEM_HREF = '#/settings/system';

/** The event log's days as the scope has them: its own value, else what it inherits, else the built-in one. */
export function eventLogDays(scope: SettingsScope): number | null {
  const value: SettingData | null | undefined =
    scope.stored(EVENT_LOG_DAYS_PATH)?.value ??
    scope.inherited(EVENT_LOG_DAYS_PATH) ??
    settingDefault(EVENT_LOG_DAYS_PATH);
  return typeof value === 'number' ? value : null;
}

/**
 * The cap on event footage kept by the share: no longer than the event log keeps the event, since its
 * row is what protects the footage. One line for an (i): "Keep events for" links to that setting on System, with the live
 * days beside it.
 */
export function EventLogCap({ days }: { days: number }) {
  const { t } = useTranslation('core');
  const mark = '\u0000';
  const parts = t('retentionGrid.eventLogCap', { link: mark, days }).split(mark);
  return (
    // A live line (data-live): it says the days as set now, so the settings search indexes the (i) without it.
    <p data-live="">
      {parts.map((part, i) => (
        <Fragment key={i}>
          {i > 0 && <a href={SYSTEM_HREF}>{t('retentionGrid.eventLogCapLink')}</a>}
          {part}
        </Fragment>
      ))}
    </p>
  );
}

/**
 * The event log's days where they cap event footage As space allows: under Automatic with no age limit, the share has no age
 * of its own, so a counted event's row, which protects its footage, lives as long as the event log keeps it (owner,
 * 2026-11-29). Under Fixed days the days bound it, and with an age limit that limit does; then null, and no line is drawn.
 */
export function eventLogCapDays(scope: SettingsScope, strategy: GridStrategy): number | null {
  return strategy === 'space' && current(scope, 'retention.max_days') === null
    ? eventLogDays(scope)
    : null;
}
