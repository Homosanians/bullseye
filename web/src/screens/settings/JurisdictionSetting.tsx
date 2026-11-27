import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { SETTING_DEFAULTS } from '../../api/settingDefaults';
import type { PrivacyPresets } from '../../api/types';
import { SettingNote } from '../../components/SettingRow';
import { ChoiceSetting, choiceText, current, type Choice } from './fields';
import { PRESET_LABELS, presetChanges, presetWords } from './jurisdiction';
import type { SettingsScope } from './useSettingsScope';

const PATH = 'privacy.jurisdiction';

/**
 * Settings › General, the jurisdiction preset (1h D12, Task 14): No preset, then each preset the box
 * lists, one per line, each marked Unverified until a qualified person has checked it, its (i) what
 * it suggests and why. Under it, once another preset is chosen, what Save will change: only the
 * values still at their starting value (`presetChanges`). The presets' notice (not legal advice, the
 * owner's responsibility) is said with them. A preset suggests and warns, it never locks: a save
 * beyond it asks first in the save bar (`beyondPreset`).
 */
export function JurisdictionSetting({ scope }: { scope: SettingsScope }) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [presets, setPresets] = useState<PrivacyPresets | null>(null);
  useEffect(() => {
    let live = true;
    api.getPrivacyPresets().then(
      (read) => {
        if (live) setPresets(read);
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api]);
  const stored = scope.stored(PATH);
  if (!stored) return null;
  const list = presets?.presets ?? [];
  const saved = choiceText(stored.value) || 'none';
  const chosen = choiceText(current(scope, PATH)) || 'none';
  const find = (id: string) => list.find((preset) => preset.id === id);
  const choices: Choice[] = [
    { value: 'none', label: t('jurisdiction.none') },
    ...list.map((preset) => ({
      value: preset.id,
      label: preset.name,
      ...(preset.verified ? {} : { badge: t('jurisdiction.unverified') }),
      info: (
        <>
          {preset.summary}{' '}
          {preset.values
            .map(
              (one) =>
                `${PRESET_LABELS[one.path] ?? one.path}: ${presetWords(one.path, one.value)}. ${one.reason}`,
            )
            .join(' ')}
        </>
      ),
    })),
    // A preset the box no longer lists keeps its place until another is chosen.
    ...(saved !== 'none' && presets !== null && !find(saved)
      ? [{ value: saved, label: saved }]
      : []),
  ];
  const changes =
    chosen === saved
      ? []
      : presetChanges(
          find(saved),
          find(chosen),
          (path) => scope.stored(path)?.value,
          (path) => SETTING_DEFAULTS[path],
          (path) => scope.changed([path]).length > 0,
        );
  return (
    <>
      <ChoiceSetting
        scope={scope}
        layer="global"
        path={PATH}
        label={t('jurisdiction.label')}
        info={t('jurisdiction.info')}
        look="radios"
        choices={choices}
        note={
          changes.length === 0
            ? undefined
            : changes.map((change) => (
                <span key={change.path}>
                  {t('jurisdiction.change', {
                    setting: PRESET_LABELS[change.path] ?? change.path,
                    from: presetWords(change.path, change.from),
                    to: presetWords(change.path, change.to),
                  })}
                </span>
              ))
        }
      />
      {presets !== null && <SettingNote>{presets.notice}</SettingNote>}
    </>
  );
}
