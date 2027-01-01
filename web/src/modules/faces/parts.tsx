import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';
import { ApiError } from '../../api/client';
import type {
  FaceConfidenceWord,
  FaceMethod,
  FaceSampleCheck,
  FaceSighting,
  FaceUnclearReason,
} from '../../api/types';
import { formatPercent } from '../../screens/format';
import { Button } from '../../components/Button';
import { Modal, ModalActions } from '../../components/Modal';
import { useSaveFailures } from '../../components/saveFailure';
import { SavingFields } from '../../components/SavingFields';
import { TextInput } from '../../components/TextInput';
import { describeError } from '../../screens/errors';
import { StillImage } from '../../search/StillImage';
import styles from './faces.module.css';

/*
 * What the Faces screen's tabs share: Bullseye's refusals in its words, a
 * face's picture, the words of a face's claim, and the dialog that asks a name.
 */

const methodWord = (method: FaceMethod, t: TFunction) =>
  method === 'face' ? t('faces.methodFace') : t('faces.methodCropsBody');

const confidenceWord = (word: FaceConfidenceWord, t: TFunction) =>
  word === 'high' ? t('faces.wordHigh') : t('faces.wordLikely');

/**
 * Why a face may not become a sample, in a short line ("Too small: 70 px, needs 80"), from
 * Bullseye's own rule (`sighting.sample`); null when it may. Wherever an add or Identify leads to
 * enrolment, this line stands in for the action Bullseye would refuse.
 */
export function sampleRefusalWords(check: FaceSampleCheck, t: TFunction): string | null {
  switch (check.reason) {
    case null:
      return null;
    case 'too_small':
      return t('faces.notSampleTooSmall', {
        size: check.sizePx ?? 0,
        needed: check.neededPx,
      });
    case 'marked_small':
      return t('faces.notSampleMarkedSmall');
    case 'low_quality':
      return t('faces.notSampleLowQuality');
    default:
      return t('faces.notSampleNoFace');
  }
}

/**
 * Why a face of "Too small or unclear" cannot be a sample, short: "Too small:
 * 70 px, needs 80", "Turned away", "Face unclear".
 */
export function unfitWords(
  sighting: Pick<FaceSighting, 'sample' | 'unclear'>,
  t: TFunction,
): string {
  switch (sighting.sample.reason) {
    case 'too_small':
      return t('faces.notSampleTooSmall', {
        size: sighting.sample.sizePx ?? 0,
        needed: sighting.sample.neededPx,
      });
    case 'marked_small':
      return t('faces.whyMarkedSmall');
    case 'low_quality':
      return sighting.unclear === 'turned'
        ? t('faces.whyTurned')
        : sighting.unclear === 'blurred'
          ? t('faces.whyBlurred')
          : t('faces.unclear');
    default:
      return t('faces.notSampleNoFace');
  }
}

/** What a face says of who it is, in words: the name it gives, or none, and how. */
export interface FaceClaimWords {
  /** The person it names, or null: an unknown or unclear face. */
  name: string | null;
  /**
   * Who it is in the name's place: the name, "Face unclear" for a face under the recognition
   * floor, or "Unknown".
   */
  who: string;
  /** Whether the face is too unclear to recognise: it is never offered to identify. */
  unclear: boolean;
  /** How the name was made and how sure: "face 82%, likely". Null when it names no one. */
  claim: string | null;
  /** A middle-tier suggestion, never a name: "Might be Person A, face crops + body 47%". */
  suggestion: string | null;
}

/**
 * A face's claim in words (every identity claim shows its method and
 * confidence). It names a person only with the score and the word that named them, so a crop that
 * only linked a track (a small face, a body link) is never drawn as a named match; a suggestion is
 * its own words, never the name. Shared by every place a face is shown.
 */
export function faceClaimWords(
  sighting: Pick<
    FaceSighting,
    'identity' | 'method' | 'confidence' | 'word' | 'suggestion' | 'unclear'
  >,
  t: TFunction,
  language: string,
): FaceClaimWords {
  const method = methodWord(sighting.method, t);
  // Bullseye names no one on an unclear face; a name that comes with one anyway is not drawn.
  const unclear = sighting.unclear !== null;
  const named =
    !unclear &&
    sighting.identity !== null &&
    sighting.confidence !== null &&
    sighting.word !== null;
  const name = named ? (sighting.identity?.name ?? null) : null;
  return {
    name,
    who:
      name ??
      (sighting.unclear === 'gone'
        ? t('faces.gone')
        : unclear
          ? t('faces.unclear')
          : t('faces.unknown')),
    unclear,
    claim:
      named && sighting.confidence !== null && sighting.word !== null
        ? t('faces.claim', {
            method,
            percent: formatPercent(sighting.confidence, language),
            word: confidenceWord(sighting.word, t),
          })
        : null,
    suggestion:
      !named && !unclear && sighting.suggestion !== null
        ? t('faces.suggestion', {
            name: sighting.suggestion.identity.name,
            method,
            percent: formatPercent(sighting.suggestion.confidence, language),
          })
        : null,
  };
}

const unclearWord = (reason: FaceUnclearReason, t: TFunction) => {
  switch (reason) {
    case 'small':
      return t('faces.unclearSmall');
    case 'blurred':
      return t('faces.unclearBlurred');
    case 'turned':
      return t('faces.unclearTurned');
    case 'unsure':
      return t('faces.unclearUnsure');
    default:
      return t('faces.unclearLowQuality');
  }
};

/**
 * A face's quality for its details (to calibrate the recognition floor): the
 * number with two decimals, "0.42", and for an unclear face why, "0.06, too unclear to recognise:
 * turned away". Never on a list row.
 */
export function faceQualityWords(
  sighting: Pick<FaceSighting, 'quality' | 'unclear'>,
  t: TFunction,
  language: string,
): string {
  if (sighting.quality === null) return t('faces.qualityGone');
  const quality = new Intl.NumberFormat(language, {
    minimumFractionDigits: 2,
    maximumFractionDigits: 2,
  }).format(sighting.quality);
  return sighting.unclear === null
    ? t('faces.qualityClear', { quality })
    : t('faces.qualityUnclear', { quality, reason: unclearWord(sighting.unclear, t) });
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
 * A name asked in a short dialog, for a new person (a photo under the name, `children`) or a new
 * list. Its button is busy while Bullseye answers and the dialog closes on success; a refused name
 * is said under it, any other refusal marked on the button (README rule 23).
 */
export function NameDialog({
  title,
  initial = '',
  action,
  placeholder,
  suggestions = [],
  children,
  onSave,
  onClose,
}: {
  title: string;
  initial?: string;
  action: string;
  placeholder?: string;
  suggestions?: readonly string[];
  children?: ReactNode;
  /** Saves the name; the caller closes the dialog once it resolves. */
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
        <SavingFields busy={busy}>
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
        </SavingFields>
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
