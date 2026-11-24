import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { Button } from '../../components/Button';
import { Modal, ModalActions } from '../../components/Modal';
import { useSaveFailures } from '../../components/saveFailure';
import { TextInput } from '../../components/TextInput';
import { describeError } from '../../screens/errors';
import { StillImage } from '../../search/StillImage';
import styles from './faces.module.css';

/*
 * What the People and Lists tabs share (1h Task 7): Bullseye's refusals in its words, a face's
 * picture, and the dialog that asks a name.
 */

/** What Bullseye said of one field, or null: a refused name is said under its field. */
export function fieldRefusal(error: unknown, path: string): string | null {
  if (!(error instanceof ApiError)) return null;
  return error.problem.errors?.find((one) => one.path === path)?.message ?? null;
}

/** Why Bullseye refused, in its words: marked on the button that asked (README rule 23). */
export const reasonOf = (error: unknown): string => describeError(error).title;

/**
 * A face's aligned picture: a cut-out of a frame, square, in a `StillImage` slot with no time chip
 * (its moment is not what it says). `who` names it for a screen reader.
 */
export function FacePicture({
  url,
  who,
  when,
  className,
}: {
  url: string | null;
  who: string;
  when: string;
  className?: string;
}) {
  return (
    <StillImage
      cameraName={who}
      time={when}
      timeChip={false}
      aspect="1 / 1"
      className={className}
      {...(url === null ? {} : { still: { url, atMs: 0 } })}
    />
  );
}

/**
 * A name asked in a short dialog, for a new person or list or a new name. Its button is busy while
 * Bullseye answers and the dialog closes on success; a refused name is said under it, any other
 * refusal marked on the button (README rule 23).
 */
export function NameDialog({
  title,
  initial = '',
  action,
  placeholder,
  suggestions = [],
  onSave,
  onClose,
}: {
  title: string;
  initial?: string;
  action: string;
  placeholder?: string;
  suggestions?: readonly string[];
  onSave: (name: string) => Promise<void>;
  onClose: () => void;
}) {
  const { t } = useTranslation('core');
  const [name, setName] = useState(initial);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const failures = useSaveFailures();

  async function save() {
    if (busy) return;
    if (name.trim() === '') {
      setError(t('faces.nameIt'));
      return;
    }
    setError(null);
    failures.succeed('save');
    setBusy(true);
    try {
      await onSave(name.trim());
    } catch (refused) {
      setBusy(false);
      const field = fieldRefusal(refused, 'name');
      if (field !== null) setError(field);
      else failures.fail('save', action, reasonOf(refused));
    }
  }

  return (
    <Modal title={title} onClose={onClose} compact>
      <form
        className={styles.form}
        aria-label={title}
        onSubmit={(event) => {
          event.preventDefault();
          void save();
        }}
      >
        <TextInput
          label={t('faces.name')}
          value={name}
          maxLength={64}
          placeholder={placeholder}
          error={error ?? undefined}
          onChange={(event) => {
            setName(event.target.value);
          }}
        />
        {suggestions.length > 0 && (
          <div className={styles.suggestions} role="group" aria-label={t('faces.suggestions')}>
            <span className={styles.meta}>{t('faces.suggestions')}</span>
            {suggestions.map((suggestion) => (
              <Button
                key={suggestion}
                variant="link"
                onClick={() => {
                  setName(suggestion);
                  setError(null);
                }}
              >
                {suggestion}
              </Button>
            ))}
          </div>
        )}
        {failures.announcer}
        <ModalActions>
          <Button block onClick={onClose}>
            {t('faces.cancel')}
          </Button>
          <Button
            block
            variant="primary"
            type="submit"
            busy={busy}
            saveFailure={failures.of('save')}
          >
            {action}
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}
