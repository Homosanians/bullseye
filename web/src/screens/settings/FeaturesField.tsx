import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { CASES_FEATURE } from '../../api/featureAccess';
import type { AccessLevel, FeatureLevel, UserFeature } from '../../api/types';
import { SegmentedControl } from '../../components/SegmentedControl';
import { moduleFeatureWords, type FeatureWords } from '../../modules/userAccess';
import { isModuleOn, useModules } from '../../modules/useModules';
import styles from './users.module.css';

/*
 * The Features group of a user's panel (permissions layer 1; design-system rule "Features in the
 * user panel"): one SegmentedControl per feature, No access, View or Manage, with a line that says
 * what the chosen level lets them do. The features are the box's (`GET users/features`): the
 * core's cases, and each module's while it is on. An admin manages every feature: the group says
 * so instead of offering choices.
 */

/** The features the panel offers: the box's, a module's only while it is on. Empty until read. */
export function useUserFeatures(): readonly UserFeature[] {
  const api = useApi();
  const modules = useModules();
  const [features, setFeatures] = useState<readonly UserFeature[]>([]);
  useEffect(() => {
    let alive = true;
    api.listUserFeatures().then(
      (listed) => {
        if (alive) setFeatures(listed);
      },
      // A box from before levels has no list: the panel offers none, and every user keeps the rights
      // their preset gave them.
      () => undefined,
    );
    return () => {
      alive = false;
    };
  }, [api]);
  return features.filter(
    (feature) => feature.module === null || isModuleOn(modules, feature.module),
  );
}

export interface FeaturesFieldProps {
  features: readonly UserFeature[];
  /** The level in the panel: Full is an admin, who manages every feature. */
  level: AccessLevel;
  /** The chosen level of each feature, by id. */
  value: Readonly<Record<string, FeatureLevel>>;
  onChange: (feature: string, level: FeatureLevel) => void;
}

export function FeaturesField({ features, level, value, onChange }: FeaturesFieldProps) {
  const { t } = useTranslation();
  if (features.length === 0) return null;

  const wordsOf = (feature: UserFeature): FeatureWords =>
    feature.id === CASES_FEATURE && feature.module === null
      ? {
          name: t('userFeatures.cases.name'),
          view: t('userFeatures.cases.view'),
          manage: t('userFeatures.cases.manage'),
        }
      : ((feature.module === null ? null : moduleFeatureWords(feature.module, t)) ?? {
          name: feature.name,
          view: feature.view,
          manage: feature.manage,
        });
  const options = [
    { value: 'none' as const, label: t('userFeatures.none') },
    { value: 'view' as const, label: t('userFeatures.view') },
    { value: 'manage' as const, label: t('userFeatures.manage') },
  ];

  return (
    <div className={styles.group} role="group" aria-label={t('userFeatures.heading')}>
      <span className={styles.fieldLabel}>{t('userFeatures.heading')}</span>
      {level === 'full' ? (
        <p className={styles.hint}>{t('userFeatures.admin')}</p>
      ) : (
        <>
          <p className={styles.hint}>{t('userFeatures.help')}</p>
          {features.map((feature) => {
            const words = wordsOf(feature);
            const chosen = value[feature.id] ?? 'none';
            return (
              <div key={feature.id} className={styles.feature}>
                <span className={styles.featureName}>{words.name}</span>
                <SegmentedControl
                  label={words.name}
                  options={options}
                  value={chosen}
                  fill
                  className={styles.touchSeg}
                  onChange={(next) => {
                    onChange(feature.id, next);
                  }}
                />
                <p className={styles.featureHelp}>
                  {chosen === 'none'
                    ? t('userFeatures.noneHelp')
                    : chosen === 'view'
                      ? words.view
                      : words.manage}
                </p>
              </div>
            );
          })}
        </>
      )}
    </div>
  );
}
