import type { i18n } from 'i18next';
import { useTranslation } from 'react-i18next';
import { SMART_SEARCH_TEXT_MAX, type FilterCondition, type SmartSearchWord } from '../../api/types';
import { Button } from '../../components/Button';
import { SegmentedControl, type SegmentedOption } from '../../components/SegmentedControl';
import { Select } from '../../components/Select';
import { SettingGroup, SettingNote, SettingRow, segmentedKind } from '../../components/SettingRow';
import { Skeleton } from '../../components/Skeleton';
import { TextInput } from '../../components/TextInput';
import { ToggleChip } from '../../components/ToggleChip';
import type { ConditionCardProps, ConditionSpec, ConditionWords } from '../conditions';
import { knownStrong, useVocabulary } from './vocabulary';
import {
  attributeName,
  capital,
  leastNumber,
  valueName,
  wordsOf,
  type SmartSearchT,
} from './words';
import styles from './smart_search.module.css';

/*
 * Smart search's two filter conditions in the filter editor (1g D14, Task 14), found by file
 * (`modules/conditions.ts`): each its own card in What, offered by "Add condition" while the module
 * is on. How sure is a word, Good or Strong, never a number (D13); Strong asks the probability the
 * box says (`attributeStrong`). A least confidence saved as another number (through the API) is
 * kept and shown as it is until Good or Strong is picked. Saved by the editor's one Save.
 */

type Attribute = Extract<FilterCondition, { kind: 'attribute' }>;
type Describes = Extract<FilterCondition, { kind: 'describes' }>;

/** The attribute a new Appearance starts on: the first the box reads on a person. */
const FIRST_ATTRIBUTE = 'upper_color';

/** A third, read-only state beside Good and Strong: a number saved elsewhere, kept. */
const KEPT = 'kept' as const;
type Strength = SmartSearchWord | typeof KEPT;

/** Good or Strong, side by side: how sure Smart search must be; a number saved elsewhere as a third, locked. */
function StrengthRow({
  t,
  value,
  kept,
  strongReady = true,
  writable,
  error,
  onChange,
}: {
  t: SmartSearchT;
  value: Strength;
  /** The number saved elsewhere, in words ("At least 0.6"), while it is the value. */
  kept?: string;
  /** Strong can be picked: the box has said what it asks. */
  strongReady?: boolean;
  writable: boolean;
  error?: string;
  onChange: (next: SmartSearchWord) => void;
}) {
  const options: SegmentedOption<Strength>[] = [
    { value: 'good', label: t('conditions.good'), disabled: !writable },
    { value: 'strong', label: t('conditions.strong'), disabled: !writable || !strongReady },
    ...(value === KEPT && kept !== undefined ? [{ value: KEPT, label: kept, disabled: true }] : []),
  ];
  return (
    <SettingRow
      {...segmentedKind(options, value)}
      label={t('conditions.atLeast')}
      labelFor="group"
      info={t('conditions.atLeastInfo')}
      error={error}
    >
      {(ids) => (
        <SegmentedControl<Strength>
          label={t('conditions.atLeast')}
          invalid={ids.invalid}
          describedBy={ids.describedBy}
          options={options}
          value={value}
          onChange={(next) => {
            if (next !== KEPT) onChange(next);
          }}
        />
      )}
    </SettingRow>
  );
}

function AppearanceCard({ condition, onChange, action, writable, error }: ConditionCardProps) {
  const { t, i18n } = useTranslation('smart_search');
  const vocabulary = useVocabulary();
  if (condition.kind !== 'attribute') return null;
  const loading = vocabulary.items === null && !vocabulary.failed;
  const entries = vocabulary.items ?? [];
  const entry = entries.find((one) => one.attribute === condition.attribute);
  // Values the box no longer lists (or before it is read) are still the condition's: shown by their words.
  const values = entry?.values ?? condition.values.map((value) => ({ value, word: '' }));
  const options = entries.map((one) => ({
    value: one.attribute,
    label: attributeName(t, one.attribute) ?? one.word,
  }));
  const put = (next: Partial<Attribute>) => {
    onChange({ ...condition, ...next });
  };
  const toggle = (value: string) => {
    put({
      values: condition.values.includes(value)
        ? condition.values.filter((one) => one !== value)
        : [...condition.values, value],
    });
  };
  const least = condition.minConfidence;
  const strong = vocabulary.attributeStrong;
  const strength: Strength =
    least === undefined ? 'good' : strong !== null && least === strong ? 'strong' : KEPT;
  const errorAt = (field: string) => (error?.field === field ? error.message : undefined);
  const valuesError =
    error !== undefined && error.field !== 'attribute' && error.field !== 'minConfidence'
      ? error.message
      : undefined;
  return (
    <SettingGroup
      title={t('conditions.appearance')}
      info={t('conditions.appearanceInfo')}
      action={action}
    >
      <SettingRow
        kind="choice"
        summary={
          options.find((option) => option.value === condition.attribute)?.label ??
          attributeName(t, condition.attribute) ??
          t('conditions.appearance')
        }
        label={t('conditions.attribute')}
        error={errorAt('attribute')}
      >
        {(ids) =>
          // While the box is read: the control's skeleton, no words (rule 24), never a code.
          loading ? (
            <Skeleton shape="block" width={160} height={32} />
          ) : (
            <Select
              id={ids.controlId}
              label={t('conditions.attribute')}
              hideLabel
              options={options}
              // An attribute the box does not list: its words, never its code.
              placeholder={attributeName(t, condition.attribute) ?? t('conditions.appearance')}
              disabled={!writable}
              invalid={ids.invalid}
              describedBy={ids.describedBy}
              value={condition.attribute}
              onChange={(event) => {
                // Another attribute's values are its own: the picks start again.
                put({ attribute: event.target.value, values: [] });
              }}
            />
          )
        }
      </SettingRow>
      <SettingRow
        kind="block"
        label={t('conditions.values')}
        labelFor="group"
        error={valuesError}
        note={condition.values.length === 0 && !loading ? t('conditions.anyValue') : undefined}
      >
        {(ids) =>
          loading ? (
            <Skeleton shape="round" width={240} height={32} />
          ) : (
            <div
              className={styles.chips}
              role="group"
              aria-labelledby={ids.labelId}
              aria-describedby={ids.describedBy}
            >
              {values.map((one) => {
                const words = valueName(t, condition.attribute, one.value) ?? one.word;
                return words === '' ? null : (
                  <ToggleChip
                    key={one.value}
                    pressed={condition.values.includes(one.value)}
                    disabled={!writable}
                    onPress={() => {
                      toggle(one.value);
                    }}
                  >
                    {capital(words, i18n.language)}
                  </ToggleChip>
                );
              })}
            </div>
          )
        }
      </SettingRow>
      <StrengthRow
        t={t}
        writable={writable}
        value={strength}
        strongReady={strong !== null}
        kept={
          least === undefined
            ? undefined
            : t('conditions.least', { least: leastNumber(least, i18n.language) })
        }
        error={errorAt('minConfidence')}
        onChange={(word) => {
          const next: Attribute = { ...condition };
          // Good is the module's own minimum: the condition then asks nothing more.
          if (word === 'strong' && strong !== null) next.minConfidence = strong;
          else delete next.minConfidence;
          onChange(next);
        }}
      />
      {vocabulary.failed && (
        <SettingNote>
          {t('conditions.vocabularyFailed')}{' '}
          <Button variant="link" onClick={vocabulary.retry}>
            {t('conditions.tryAgain')}
          </Button>
        </SettingNote>
      )}
    </SettingGroup>
  );
}

function DescribesCard({ condition, onChange, action, writable, error }: ConditionCardProps) {
  const { t } = useTranslation('smart_search');
  if (condition.kind !== 'describes') return null;
  const put = (next: Partial<Describes>) => {
    onChange({ ...condition, ...next });
  };
  return (
    <SettingGroup
      title={t('conditions.describes')}
      info={t('conditions.describesInfo')}
      action={action}
    >
      {/* The field names itself (its own hidden label), so the row's label is not a second name. */}
      <SettingRow
        kind="block"
        label={t('conditions.sentence')}
        labelFor="group"
        error={error !== undefined && error.field !== 'strength' ? error.message : undefined}
      >
        {(ids) => (
          <TextInput
            id={ids.controlId}
            label={t('conditions.sentence')}
            hideLabel
            className={styles.sentence}
            placeholder={t('conditions.sentenceHint')}
            maxLength={SMART_SEARCH_TEXT_MAX}
            disabled={!writable}
            invalid={ids.invalid}
            aria-describedby={ids.describedBy}
            value={condition.text}
            onChange={(event) => {
              put({ text: event.target.value });
            }}
          />
        )}
      </SettingRow>
      <StrengthRow
        t={t}
        writable={writable}
        value={condition.strength}
        error={error?.field === 'strength' ? error.message : undefined}
        onChange={(strength) => {
          put({ strength });
        }}
      />
    </SettingGroup>
  );
}

export const CONDITIONS: Readonly<Record<string, ConditionSpec>> = {
  attribute: {
    Card: AppearanceCard,
    create: () => ({ kind: 'attribute', attribute: FIRST_ATTRIBUTE, values: [] }),
  },
  describes: {
    Card: DescribesCard,
    create: () => ({ kind: 'describes', text: '', strength: 'good' }),
  },
};

/** The words of the two kinds, in the page's language (`modules/conditions.ts`). */
export function conditionWords(instance: i18n): Readonly<Record<string, ConditionWords>> {
  return wordsOf(instance.getFixedT(null, 'smart_search'), instance.language, knownStrong);
}
