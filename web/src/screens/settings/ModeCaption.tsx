import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import type { ModeSettingPath } from '../../api/types';
import { useModeValues, type ModeValues } from '../useModeValues';

/** Where the modes' values are edited: Settings › Modes. */
export const MODES_HREF = '#/settings/modes';

type Word = 'on' | 'off';

/** What each mode sets the setting to; null for a mode that leaves it as without a mode. */
export function modeWords(
  values: ModeValues | null,
  path: ModeSettingPath,
): { home: Word | null; away: Word | null } {
  const word = (mode: string): Word | null => {
    const value = values?.[mode]?.[path];
    return value === undefined ? null : value ? 'on' : 'off';
  };
  return { home: word('home'), away: word('away') };
}

/**
 * The line a mode's value gets on the setting's own row (modes spec 2026-11-23, "A mode value on a
 * setting's own row"): "Home: off, Away: on." and a link, "Set in Modes", where it is edited. A
 * mode value changes what Bullseye does at a time the page cannot show, so it is never left to
 * guess. Null when no mode sets the value, and for a reader who may not read the modes (not an
 * admin). Only the line: the row's own value stays the stored one.
 */
export function useModeCaption(path: ModeSettingPath): ReactNode {
  const { t } = useTranslation('core');
  const { values } = useModeValues();
  const { home, away } = modeWords(values, path);
  if (home === null && away === null) return null;
  const said =
    home !== null && away !== null
      ? t('modes.captionBoth', { home, away })
      : home !== null
        ? t('modes.captionHome', { home })
        : t('modes.captionAway', { away: away ?? 'off' });
  return (
    <>
      {said} <a href={MODES_HREF}>{t('modes.captionLink')}</a>
    </>
  );
}

/** `useModeCaption` as an element, for a place that takes one; nothing when no mode sets the value. */
export function ModeCaption({ path }: { path: ModeSettingPath }) {
  return <>{useModeCaption(path)}</>;
}
