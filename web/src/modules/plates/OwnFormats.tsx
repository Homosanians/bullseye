import { Plus, X } from 'lucide-react';
import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';
import { ActionLinks } from '../../components/ActionLinks';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { EmptyState } from '../../components/EmptyState';
import { Icon } from '../../components/Icon';
import { InfoTip } from '../../components/InfoTip';
import { Modal, ModalActions } from '../../components/Modal';
import { Select } from '../../components/Select';
import { SettingRow } from '../../components/SettingRow';
import { TextInput } from '../../components/TextInput';
import { KIND_ICONS } from '../../events/EventGlyph';
import { caption, current } from '../../screens/settings/fields';
import type { SettingsScope } from '../../screens/settings/useSettingsScope';
import {
  LIMITS,
  SCRIPTS,
  hasProblems,
  newId,
  ownFormatsOf,
  problemsOf,
  rankedAfterSave,
  unreadable,
  wireOf,
  type FormatProblems,
  type OwnFormat,
} from './formatRules';
import readStyles from './plateReads.module.css';
import styles from './plates.module.css';

const FORMATS_PATH = 'plates.formats';

const scriptKey = (script: string) =>
  script === 'cyrillic' || script === 'greek' || script === 'kana' ? script : 'other';

function scriptWord(t: TFunction, script: string): string {
  switch (script) {
    case 'latin':
      return t('plates.script.latin');
    case 'cyrillic':
      return t('plates.script.cyrillic');
    case 'greek':
      return t('plates.script.greek');
    case 'kana':
      return t('plates.script.kana');
    default:
      return t('plates.script.other');
  }
}

/** A mask's or a region's problem in words. */
function maskWords(
  t: TFunction,
  problem: NonNullable<FormatProblems['mask']> | undefined,
): string | undefined {
  if (!problem) return undefined;
  const character = problem.character ?? '';
  switch (problem.problem) {
    case 'long':
      return t('plates.own.problem.long');
    case 'question':
      return t('plates.own.problem.question');
    case 'noSet':
      return t('plates.own.problem.noSet', { character });
    case 'character':
      return t('plates.own.problem.character', { character });
    case 'nothing':
      return t('plates.own.problem.nothing');
    case 'positions':
      return t('plates.own.problem.positions');
    case 'optional':
      return t('plates.own.problem.optional');
  }
}

/** The next set name not taken: L first (letters), then A, B, … */
const nextSetName = (taken: readonly string[]) =>
  Array.from('LABCDEFGHIJKMNOPQRSTUVWXYZ').find((name) => !taken.includes(name)) ?? 'Z';

/**
 * One own format, written in a short dialog: its
 * name, its country if any, the script its letters are in, its sets of letters typed in that
 * script, its mask and its region's. What is wrong is said under its field as it is typed; the
 * dialog only edits the page's draft, so Done closes it at once and the page's Save bar saves.
 */
function FormatDialog({
  initial,
  others,
  onDone,
  onClose,
}: {
  initial: OwnFormat | null;
  others: readonly OwnFormat[];
  onDone: (format: OwnFormat) => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('core');
  const [format, setFormat] = useState<OwnFormat>(
    initial ?? {
      id: '',
      name: '',
      script: 'latin',
      mask: '',
      sets: [{ name: 'L', characters: '' }],
    },
  );
  const [tried, setTried] = useState(false);
  const problems = problemsOf(format, others);
  const shown = tried ? problems : {};
  const change = (next: Partial<OwnFormat>) => {
    setFormat((was) => ({ ...was, ...next }));
  };
  const setProblem = (index: number) => {
    const problem = shown.set?.index === index ? shown.set.problem : undefined;
    return problem === 'name'
      ? t('plates.own.problem.setName')
      : problem === 'twice'
        ? t('plates.own.problem.setTwice')
        : problem === 'letters'
          ? t('plates.own.problem.setLetters')
          : undefined;
  };
  const missing = unreadable(format);

  function submit(event: SyntheticEvent) {
    event.preventDefault();
    setTried(true);
    if (hasProblems(problems)) return;
    const name = format.name.trim();
    const country = format.country?.trim().toUpperCase();
    const region = format.region?.trim();
    onDone({
      ...format,
      id:
        format.id ||
        newId(
          name,
          others.map((other) => other.id),
        ),
      name,
      ...(country ? { country } : { country: undefined }),
      ...(region ? { region } : { region: undefined }),
    });
  }

  return (
    <Modal
      title={initial ? t('plates.own.editTitle', { name: initial.name }) : t('plates.own.newTitle')}
      onClose={onClose}
    >
      <form className={styles.ownForm} noValidate onSubmit={submit}>
        <TextInput
          label={t('plates.own.name')}
          value={format.name}
          maxLength={LIMITS.name}
          placeholder={t('plates.own.nameHint')}
          error={
            shown.name === 'missing'
              ? t('plates.own.problem.nameMissing')
              : shown.name === 'taken'
                ? t('plates.own.problem.nameTaken')
                : undefined
          }
          onChange={(event) => {
            change({ name: event.target.value });
          }}
        />
        <div className={styles.ownPair}>
          <TextInput
            label={t('plates.own.country')}
            value={format.country ?? ''}
            maxLength={2}
            placeholder={t('plates.own.countryHint')}
            error={shown.country ? t('plates.own.problem.countryCode') : undefined}
            onChange={(event) => {
              change({ country: event.target.value.toUpperCase() });
            }}
          />
          <Select
            label={t('plates.own.script')}
            value={format.script}
            options={SCRIPTS.map((script) => ({ value: script, label: scriptWord(t, script) }))}
            onChange={(event) => {
              change({ script: event.target.value });
            }}
          />
        </div>
        <fieldset className={styles.ownSets}>
          <legend className={styles.ownLegend}>{t('plates.own.sets')}</legend>
          {format.sets.map((set, index) => (
            <div key={index} className={styles.ownSet}>
              <TextInput
                className={styles.ownSetName}
                label={t('plates.own.setName')}
                value={set.name}
                maxLength={1}
                onChange={(event) => {
                  const sets = [...format.sets];
                  sets[index] = { ...set, name: event.target.value.toUpperCase() };
                  change({ sets });
                }}
              />
              <TextInput
                label={t('plates.own.setLetters', { set: set.name || '?' })}
                value={set.characters}
                placeholder={t('plates.own.setLettersHint')}
                error={setProblem(index)}
                onChange={(event) => {
                  const sets = [...format.sets];
                  sets[index] = { ...set, characters: event.target.value };
                  change({ sets });
                }}
                trailing={
                  format.sets.length > 1 && (
                    <Button
                      variant="text"
                      icon
                      aria-label={t('plates.own.removeSet', { set: set.name || '?' })}
                      onClick={() => {
                        change({ sets: format.sets.filter((_, at) => at !== index) });
                      }}
                    >
                      <Icon icon={X} size="sm" />
                    </Button>
                  )
                }
              />
            </div>
          ))}
          {shown.sets && <p className={styles.ownError}>{t('plates.own.problem.setsCount')}</p>}
          {format.sets.length < LIMITS.sets && (
            <Button
              variant="link"
              onClick={() => {
                change({
                  sets: [
                    ...format.sets,
                    { name: nextSetName(format.sets.map((set) => set.name)), characters: '' },
                  ],
                });
              }}
            >
              {t('plates.own.addSet')}
            </Button>
          )}
        </fieldset>
        <div className={styles.ownPair}>
          <TextInput
            label={t('plates.own.mask')}
            labelAfter={<InfoTip about={t('plates.own.mask')}>{t('plates.own.maskHelp')}</InfoTip>}
            value={format.mask}
            maxLength={LIMITS.mask}
            placeholder={t('plates.own.maskHint')}
            error={maskWords(t, shown.mask)}
            onChange={(event) => {
              change({ mask: event.target.value.toUpperCase() });
            }}
          />
          <TextInput
            label={t('plates.own.region')}
            value={format.region ?? ''}
            maxLength={LIMITS.mask}
            placeholder={t('plates.own.regionHint')}
            error={maskWords(t, shown.region)}
            onChange={(event) => {
              change({ region: event.target.value.toUpperCase() });
            }}
          />
        </div>
        {missing.length > 0 && (
          <p className={styles.ownNote}>
            {t('plates.own.needsReaderWhy', { letters: Array.from(missing).join(', ') })}
          </p>
        )}
        <ModalActions>
          <Button block onClick={onClose}>
            {t('plates.own.cancel')}
          </Button>
          <Button block variant="primary" type="submit">
            {initial ? t('plates.own.done') : t('plates.own.addIt')}
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}

/**
 * The plates module's own formats row (`plates.own_formats`, global only): the
 * admin's formats, each its name, its mask and a "Needs a … reader" badge when the reader cannot
 * give its letters, with Edit and Remove; "Add a format" opens the dialog. A format added joins
 * the plate formats list at its end, one removed leaves it; both are edits the page's Save bar saves.
 */
export function OwnFormatsRow({
  scope,
  layer,
  path,
  label,
}: {
  scope: SettingsScope;
  layer: 'global' | 'camera';
  path: string;
  label: string;
}) {
  const { t } = useTranslation('core');
  const [editing, setEditing] = useState<OwnFormat | 'new' | null>(null);
  const stored = scope.stored(path);
  if (!stored || layer !== 'global') return null;
  const formats = ownFormatsOf(current(scope, path));
  const ranked = (): string[] => {
    const value = current(scope, FORMATS_PATH);
    return Array.isArray(value) ? value.map(String) : [];
  };
  const write = (next: OwnFormat[]) => {
    scope.setDraft(path, { wire: next.map(wireOf), complete: true });
  };

  return (
    <>
      <SettingRow
        kind="block"
        label={label}
        labelFor="group"
        info={stored.description}
        path={path}
        error={scope.errors[path]}
        {...caption(scope, layer, path, label, (value) =>
          ownFormatsOf(value)
            .map((format) => format.name)
            .join(', '),
        )}
      >
        {(ids) => (
          <div
            role="group"
            aria-labelledby={ids.labelId}
            aria-describedby={ids.describedBy}
            className={styles.own}
          >
            {formats.length === 0 ? (
              <EmptyState compact icon={KIND_ICONS.plate}>
                {t('plates.own.none')}
              </EmptyState>
            ) : (
              <ul className={styles.ownList}>
                {formats.map((format) => {
                  const missing = unreadable(format);
                  return (
                    <li key={format.id} className={styles.ownItem}>
                      <span className={styles.what}>
                        <span>{format.name}</span>
                        <span className={readStyles.meta}>
                          {format.region
                            ? t('plates.own.lineRegion', {
                                mask: format.mask,
                                region: format.region,
                              })
                            : t('plates.own.line', { mask: format.mask })}
                        </span>
                      </span>
                      {missing.length > 0 && (
                        <Badge tone="warning">
                          {t('plates.own.needsReader', { script: scriptKey(format.script) })}
                        </Badge>
                      )}
                      <ActionLinks label={format.name} className={styles.ownLinks}>
                        <Button
                          variant="link"
                          aria-label={t('plates.own.editNamed', { name: format.name })}
                          onClick={() => {
                            setEditing(format);
                          }}
                        >
                          {t('plates.own.edit')}
                        </Button>
                        <Button
                          variant="link"
                          aria-label={t('plates.own.removeNamed', { name: format.name })}
                          onClick={() => {
                            write(formats.filter((other) => other.id !== format.id));
                            const list = ranked();
                            if (list.includes(format.id)) {
                              scope.setDraft(FORMATS_PATH, {
                                wire: list.filter((id) => id !== format.id),
                                complete: true,
                              });
                            }
                          }}
                        >
                          {t('plates.own.remove')}
                        </Button>
                      </ActionLinks>
                    </li>
                  );
                })}
              </ul>
            )}
            <Button
              variant="secondary"
              className={styles.ownAdd}
              disabled={formats.length >= LIMITS.formats}
              title={formats.length >= LIMITS.formats ? t('plates.own.limit') : undefined}
              onClick={() => {
                setEditing('new');
              }}
            >
              <Icon icon={Plus} size="sm" />
              {t('plates.own.add')}
            </Button>
          </div>
        )}
      </SettingRow>
      {editing !== null && (
        <FormatDialog
          initial={editing === 'new' ? null : editing}
          others={formats}
          onClose={() => {
            setEditing(null);
          }}
          onDone={(format) => {
            const isNew = editing === 'new';
            write(
              isNew
                ? [...formats, format]
                : formats.map((other) => (other.id === format.id ? format : other)),
            );
            const next = rankedAfterSave(ranked(), editing === 'new' ? null : editing, format);
            if (next !== null) scope.setDraft(FORMATS_PATH, { wire: next, complete: true });
            setEditing(null);
          }}
        />
      )}
    </>
  );
}
