import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';
import { ApiError } from '../../api/client';
import type { FaceConfidenceWord, FaceMethod, FaceSighting } from '../../api/types';
import { formatPercent } from '../../screens/format';
import { Button } from '../../components/Button';
import { Modal, ModalActions } from '../../components/Modal';
import { useSaveFailures } from '../../components/saveFailure';
import { TextInput } from '../../components/TextInput';
import { describeError } from '../../screens/errors';
import { StillImage } from '../../search/StillImage';
import styles from './faces.module.css';

/*
 * What the Faces screen's tabs share (1h Tasks 7 and 12): Bullseye's refusals in its words, a
 * face's picture, the words of a face's claim, and the dialog that asks a name.
 */

const methodWord = (method: FaceMethod, t: TFunction) =>
  method === 'face' ? t('faces.methodFace') : t('faces.methodCropsBody');

const confidenceWord = (word: FaceConfidenceWord, t: TFunction) =>
  word === 'high' ? t('faces.wordHigh') : t('faces.wordLikely');

/** What a face says of who it is, in words: the name it gives, or none, and how. */
export interface FaceClaimWords {
  /** The person it names, or null: an unknown face. */
  name: string | null;
  /** How the name was made and how sure: "face 82%, likely". Null when it names no one. */
  claim: string | null;
  /** A middle-tier suggestion, never a name: "Might be Person A, face crops + body 47%". */
  suggestion: string | null;
}

/**
 * A face's claim in words (1h Global Constraints: every identity claim shows its method and
 * confidence). It names a person only with the score and the word that named them, so a crop that
 * only linked a track (a small face, a body link) is never drawn as a named match; a suggestion is
 * its own words, never the name. Shared by every place a face is shown.
 */
export function faceClaimWords(
  sighting: Pick<FaceSighting, 'identity' | 'method' | 'confidence' | 'word' | 'suggestion'>,
  t: TFunction,
  language: string,
): FaceClaimWords {
  const method = methodWord(sighting.method, t);
  const named =
    sighting.identity !== null && sighting.confidence !== null && sighting.word !== null;
  return {
    name: named ? (sighting.identity?.name ?? null) : null,
    claim:
      named && sighting.confidence !== null && sighting.word !== null
        ? t('faces.claim', {
            method,
            percent: formatPercent(sighting.confidence, language),
            word: confidenceWord(sighting.word, t),
          })
        : null,
    suggestion:
      !named && sighting.suggestion !== null
        ? t('faces.suggestion', {
            name: sighting.suggestion.identity.name,
            method,
            percent: formatPercent(sighting.suggestion.confidence, language),
          })
        : null,
  };
}

/** What Bullseye said of one field, or null: a refused name is said under its field. */
export function fieldRefusal(error: unknown, path: string): string | null {
  if (!(error instanceof ApiError)) return null;
  return error.problem.errors?.find((one) => one.path === path)?.message ?? null;
}

/**
 * Why Bullseye refused, in its words: marked on the button that asked (README rule 23). A 422's
 * field messages say why ("No face of this group is at least 80 pixels high..."); its title alone
 * ("The request cannot be used as it is") says nothing.
 */
export const reasonOf = (error: unknown): string => {
  const said =
    error instanceof ApiError
      ? (error.problem.errors ?? []).map((one) => one.message).filter((one) => one !== '')
      : [];
  return said.length > 0 ? said.join(' ') : describeError(error).title;
};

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
 * A name asked in a short dialog, for a new person or list or a new name, or for a group of
 * unknown faces with the lists it goes on (`children`, under the name). Its button is busy while
 * Bullseye answers and the dialog closes on success; a refused name is said under it, any other
 * refusal marked on the button (README rule 23). `onSave` answering `'ask'` keeps the dialog open
 * for a question its `children` ask, and `actions` then replace Cancel and the save button with
 * the answers, each busy and refused on itself.
 */
export function NameDialog({
  title,
  initial = '',
  action,
  placeholder,
  suggestions = [],
  children,
  actions,
  onSave,
  onClose,
}: {
  title: string;
  initial?: string;
  action: string;
  placeholder?: string;
  suggestions?: readonly string[];
  children?: ReactNode;
  actions?: ReactNode;
  /** Saves the name; resolving to `'ask'` keeps the dialog open for a question. */
  onSave: (name: string) => Promise<unknown>;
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
      if ((await onSave(name.trim())) === 'ask') setBusy(false);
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
          if (actions === undefined) void save();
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
        {children}
        {failures.announcer}
        <ModalActions>
          {actions ?? (
            <>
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
            </>
          )}
        </ModalActions>
      </form>
    </Modal>
  );
}
