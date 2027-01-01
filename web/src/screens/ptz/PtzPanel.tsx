import { Bookmark, House, Pencil, Plus, Save, Trash2, X } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import {
  useCallback,
  useEffect,
  useId,
  useRef,
  useState,
  type CSSProperties,
  type SyntheticEvent,
} from 'react';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import { ApiError } from '../../api/client';
import {
  PROBLEM_PTZ_PRESET_IN_USE,
  type PtzAction,
  type PtzCapabilities,
  type PtzPreset,
  type PtzUse,
} from '../../api/types';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { Icon } from '../../components/Icon';
import { InfoTip } from '../../components/InfoTip';
import { Modal, ModalActions } from '../../components/Modal';
import { EmptyState } from '../../components/EmptyState';
import { SavingFields } from '../../components/SavingFields';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { Status } from '../../components/Status';
import { TextInput } from '../../components/TextInput';
import { describeError } from '../errors';
import { PtzDirections } from './PtzDirections';
import { readCachedPresets, writeCachedPresets } from './presetCache';
import { slotHolder, suggestSlot } from './presetSlots';
import styles from './ptz.module.css';
import { busyOf, type PtzControl } from './usePtz';

/** What an action came to, in the words for the person: what is true, never "done" for what was not seen. */
export function actionText(result: PtzAction, where: string): string {
  if (result.ok && result.verified) return `At ${where}`;
  if (result.note !== '') return result.note;
  return result.ok
    ? `Sent to the camera. This server could not see it arrive at ${where}.`
    : `The camera did not go to ${where}.`;
}

/**
 * What a move to a preset came to, said only when it failed: the camera refused it, or it was seen to stop elsewhere. An
 * arrival says nothing (the picture shows it), nor does a move with nothing to check it against (the preset lists no
 * position, or the camera reports none): never "arrival can't be confirmed".
 */
export function presetMoveText(result: PtzAction, preset: PtzPreset): string | null {
  if (!result.ok) return actionText(result, preset.name);
  const checked = result.position !== null && preset.position !== null;
  return !result.verified && checked ? actionText(result, preset.name) : null;
}

interface RenameQuestion {
  kind: 'rename';
  preset: PtzPreset;
}
/** `uses`: what uses the preset, once Bullseye has said so; confirming after that sends `force`. */
interface PresetQuestion {
  kind: 'delete' | 'rewrite';
  preset: PtzPreset;
  uses: PtzUse[] | null;
}
interface HomeQuestion {
  kind: 'home';
  uses: PtzUse[] | null;
}
type Dialog = RenameQuestion | PresetQuestion | HomeQuestion;

const KIND_WORDS: Record<PtzPreset['kind'], string> = {
  camera: 'Camera slot',
  position: 'Stored position',
};

/** Where a preset lives, and the camera's own name for it: the row's tooltip (the row shows the name only). */
function kindText(preset: PtzPreset): string {
  const named =
    preset.cameraName !== null && preset.cameraName !== preset.name
      ? `, the camera calls it “${preset.cameraName}”`
      : '';
  return `${KIND_WORDS[preset.kind]}${named}.`;
}

/** The widths of the rows that stand for the presets while they are read: names of different lengths. */
const SKELETON_ROWS = ['60%', '45%', '70%'] as const;

function inUse(error: unknown): PtzUse[] | null {
  if (!(error instanceof ApiError) || error.problem.type !== PROBLEM_PTZ_PRESET_IN_USE) return null;
  return error.problem.uses ?? [];
}

function UsesList({ uses }: { uses: PtzUse[] }) {
  return (
    <ul className={styles.ptzUses}>
      {uses.map((use) => (
        <li key={`${use.kind}:${use.description}`}>{use.description}</li>
      ))}
    </ul>
  );
}

/** A name to type: Save and Rename share it. */
function NameDialog({
  title,
  confirmLabel,
  initial,
  hint,
  onSubmit,
  onCancel,
}: {
  title: string;
  confirmLabel: string;
  initial: string;
  hint?: string;
  onSubmit: (name: string) => Promise<string | null>;
  onCancel: () => void;
}) {
  const [name, setName] = useState(initial);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const trimmed = name.trim();
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (trimmed === '' || busy) return;
    setBusy(true);
    setError(null);
    void onSubmit(trimmed).then((problem) => {
      setBusy(false);
      setError(problem);
    });
  };
  return (
    <Modal title={title} onClose={onCancel} compact>
      <form onSubmit={submit} className={styles.ptzDialogForm}>
        <SavingFields busy={busy}>
          <TextInput
            label="Name"
            value={name}
            maxLength={80}
            autoComplete="off"
            onChange={(event) => {
              setName(event.target.value);
            }}
          />
        </SavingFields>
        {hint && <p className={styles.ptzHint}>{hint}</p>}
        {error !== null && (
          <p role="alert" className={styles.ptzDialogError}>
            {error}
          </p>
        )}
        <ModalActions>
          <Button block onClick={onCancel}>
            Cancel
          </Button>
          {/* Off with no name or the name as it was, busy while saving (README rule 23). */}
          <Button
            block
            variant="primary"
            type="submit"
            disabled={trimmed === '' || trimmed === initial.trim()}
            busy={busy}
          >
            {confirmLabel}
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}

/** "Preset N" for the smallest N that no preset of the camera is called already. */
export function defaultPresetName(presets: readonly PtzPreset[]): string {
  const taken = new Set(presets.map((preset) => preset.name.trim().toLowerCase()));
  let number = 1;
  while (taken.has(`preset ${String(number)}`)) number += 1;
  return `Preset ${String(number)}`;
}

/** Why saving is not offered, in words for the person. */
function whyNoSaving(caps: PtzCapabilities): string {
  if (!caps.tested) {
    return 'Adding and deleting presets is off until this camera has passed the PTZ test. Run it in the camera’s settings.';
  }
  const reason = caps.reasons.canSavePreset;
  return reason
    ? `This camera does not take new presets. ${reason}`
    : 'This camera does not take new presets.';
}

/** Why a preset of the camera cannot be deleted, in words for the person. */
export function whyNoDeleting(caps: PtzCapabilities | null): string {
  // Only a known no gets here: a PTZ test that measured it, or (untested) the model's profile. An unknown is asked.
  const reason = caps?.reasons.canRemovePreset;
  if (caps !== null && !caps.tested) {
    return reason ?? 'This camera model can’t remove presets from the camera.';
  }
  return reason
    ? `The PTZ test found that this camera does not allow deleting its presets. ${reason}`
    : 'The PTZ test found that this camera does not allow deleting its presets.';
}

/** The name of a preset to add, in the list itself: the current position is saved under it. */
export const NAME_TAKEN = 'A preset with this name already exists';

/** The Slot field's (i): that the number filled in is only the first free one, and what an empty slot does. */
export const SLOT_EMPTY_HINT = 'Leave empty to let the camera pick a slot.';
const SLOT_SUGGESTED_HINT = 'The first free slot is filled in.';
/** An empty Slot field says what will happen in the field itself. */
const SLOT_EMPTY_PLACEHOLDER = 'Camera picks';

/** Why a slot cannot be used: the camera lists a preset in it already. */
export function slotTakenText(slot: string, name: string): string {
  return `Slot ${slot} already holds “${name}”. Use Rewrite on it.`;
}

/**
 * The form to add a preset, inline above the list. A camera that keeps presets in its own slots asks the slot first, then the
 * name (slot first, like most NVRs); the slot is only a suggestion until Save.
 */
function AddPresetForm({
  initial,
  presets,
  slots,
  initialSlot,
  hint,
  onSubmit,
  onCancel,
}: {
  initial: string;
  presets: readonly PtzPreset[];
  /** The camera keeps the preset in one of its slots: the Slot field is shown. */
  slots: boolean;
  initialSlot: string;
  hint: string;
  onSubmit: (name: string, slot: string | null) => Promise<string | null>;
  onCancel: () => void;
}) {
  const [name, setName] = useState(initial);
  const [slot, setSlot] = useState(initialSlot);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const slotField = useRef<HTMLInputElement>(null);
  const nameField = useRef<HTMLInputElement>(null);
  const numeric = presets.every((preset) => preset.token === null || /^\d+$/.test(preset.token));
  useEffect(() => {
    const first = slotField.current ?? nameField.current;
    first?.focus();
    first?.select();
  }, []);
  const trimmed = name.trim();
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (trimmed === '' || busy) return;
    if (presets.some((taken) => taken.name.trim().toLowerCase() === trimmed.toLowerCase())) {
      setError(NAME_TAKEN);
      return;
    }
    const wanted = slots ? slot.trim() : null;
    const holder = wanted === null ? undefined : slotHolder(presets, wanted);
    if (wanted !== null && holder !== undefined) {
      setError(slotTakenText(wanted, holder.name));
      return;
    }
    setBusy(true);
    setError(null);
    void onSubmit(trimmed, wanted).then((problem) => {
      setBusy(false);
      setError(problem);
    });
  };
  return (
    // eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions -- Escape from the field or a button inside closes the form
    <form
      onSubmit={submit}
      onKeyDown={(event) => {
        if (event.key === 'Escape') {
          // Closes the form only: the camera view must stay.
          event.preventDefault();
          event.stopPropagation();
          onCancel();
        }
      }}
      className={styles.ptzAddForm}
      aria-label="Add preset"
    >
      {/* Slot first, then the name, on one line: the slot is a short value. Their explanations are (i) tips. */}
      <SavingFields busy={busy}>
        <div className={styles.ptzAddFields}>
          {slots && (
            <TextInput
              label="Slot"
              className={styles.ptzAddSlot}
              ref={slotField}
              value={slot}
              maxLength={64}
              autoComplete="off"
              placeholder={SLOT_EMPTY_PLACEHOLDER}
              inputMode={numeric ? 'numeric' : undefined}
              labelAfter={
                <InfoTip about="Slot" align="start">
                  {initialSlot !== '' && <p>{SLOT_SUGGESTED_HINT}</p>}
                  <p>{SLOT_EMPTY_HINT}</p>
                </InfoTip>
              }
              onChange={(event) => {
                setSlot(event.target.value);
                setError(null);
              }}
            />
          )}
          <TextInput
            label="Name"
            className={styles.ptzAddName}
            ref={nameField}
            value={name}
            maxLength={80}
            autoComplete="off"
            labelAfter={
              <InfoTip about="Name" align="start">
                {hint}
              </InfoTip>
            }
            onChange={(event) => {
              setName(event.target.value);
              setError(null);
            }}
          />
        </div>
      </SavingFields>
      {error !== null && (
        <p role="alert" className={styles.ptzDialogError}>
          {error}
        </p>
      )}
      <div className={styles.ptzAddButtons}>
        <Button onClick={onCancel}>Cancel</Button>
        <Button variant="primary" type="submit" disabled={trimmed === ''} busy={busy}>
          Save
        </Button>
      </div>
    </form>
  );
}

/**
 * The presets of the camera, read from it each time this is shown (never trusted from a cache): go to one,
 * save the current position, rename, delete and set home (going home is the button in the middle of the pad).
 * Every move says what was seen.
 */
export function PtzPresets({
  control,
  head,
}: {
  control: PtzControl;
  /** The docked panel's head (title, Add preset, close). A sheet has its own title and close: Add preset leads its body. */
  head?: { id: string; onClose: () => void };
}) {
  const api = useApi();
  const { t } = useTranslation('core');
  const { deviceId, offer, blocked } = control;
  /** Saving, renaming, rewriting and deleting presets and setting home change the camera's setup: edit rights only. */
  const mayEdit = usePermissions().has('editDeviceSettings');
  const [presets, setPresetsState] = useState<PtzPreset[] | null>(() =>
    readCachedPresets(control.deviceId),
  );
  /** Shows a list and keeps it for the next open. */
  const setPresets = useCallback(
    (next: PtzPreset[]) => {
      setPresetsState(next);
      writeCachedPresets(control.deviceId, next);
    },
    [control.deviceId],
  );
  const [loadError, setLoadError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  /** The message is a save that took: read out only. */
  const [quiet, setQuiet] = useState(false);
  const say = (text: string | null) => {
    setQuiet(false);
    setMessage(text);
  };
  const [dialog, setDialog] = useState<Dialog | null>(null);
  // As it is now, for an answer that comes after another question was opened.
  const openNow = useRef(dialog);
  useEffect(() => {
    openNow.current = dialog;
  });
  /** Closes the question that was answered; one opened since stays. */
  const answered = (own: Dialog) => {
    setDialog((now) => (now === own ? null : now));
  };
  /**
   * Something uses it: the person sees what, and decides. Only then is `force` sent. Where the
   * question was cancelled, or another one opened since, it is only said.
   */
  const askAgain = (own: Dialog, next: Dialog, words: string) => {
    if (openNow.current === own) setDialog(next);
    else say(words);
  };
  const [adding, setAdding] = useState(false);
  const addButton = useRef<HTMLButtonElement>(null);
  /** Where focus goes once the form has closed: the new row (by key), or the Add preset button. */
  const focusAfter = useRef<{ key: string | null } | null>(null);
  const [pending, setPending] = useState(false);
  /** True while a delete or a Set as home is on its way: a second click does nothing. */
  const working = useRef(false);
  const fail = control.fail;

  const read = useCallback(() => {
    api.listPtzPresets(deviceId).then(
      (answer) => {
        setPresets(answer.presets);
        setLoadError(null);
      },
      (error: unknown) => {
        const text = describeError(error);
        setLoadError(`${text.title}${text.detail ? `. ${text.detail}` : ''}`);
      },
    );
  }, [api, deviceId, setPresets]);
  useEffect(() => {
    read();
  }, [read]);

  /** Goes to a preset, and says something only when the move failed. */
  const move = (preset: PtzPreset) => {
    if (pending || blocked) return;
    setPending(true);
    api.goToPtzPreset(deviceId, preset.key).then(
      (result) => {
        setPending(false);
        say(presetMoveText(result, preset));
        // A camera with no way home is position unknown once moved: Live says so with the capabilities read again.
        if (control.caps?.noWayHome === true) control.reload();
      },
      (error: unknown) => {
        setPending(false);
        if (busyOf(error) !== null) say(null);
        fail(error);
      },
    );
  };

  /**
   * A save that took: the list shows it, so it is only read out (README rule 23); a note of the
   * camera's own (where it keeps the preset) stays in sight.
   */
  const quietly = (said: string, note: string) => {
    setQuiet(!note);
    setMessage(note || said);
  };

  const errorText = (error: unknown) => {
    const text = describeError(error);
    return text.detail ? `${text.title}. ${text.detail}` : text.title;
  };

  const save = async (name: string, slot: string | null): Promise<string | null> => {
    try {
      // A slot only for a camera that keeps the preset in one; '' lets the camera pick.
      const result =
        slot === null
          ? await api.savePtzPreset(deviceId, name)
          : await api.savePtzPreset(deviceId, name, slot);
      if (!result.ok) return result.note || 'The camera did not save the preset.';
      setAdding(false);
      focusAfter.current = { key: result.preset?.key ?? null };
      // The slot said is the one the server read back from the camera, never the one typed.
      const token = result.preset?.token ?? null;
      const where = token !== null ? ` in slot ${token}` : '';
      if (result.verified) quietly(`Saved “${name}”${where}.`, result.note);
      else say(result.note || `Sent “${name}” to the camera. This server could not see it saved.`);
      read();
      return null;
    } catch (error) {
      if (busyOf(error) !== null) {
        setAdding(false);
        fail(error);
        return null;
      }
      return errorText(error);
    }
  };

  const rewrite = async (own: PresetQuestion) => {
    if (working.current) return;
    const { preset } = own;
    const force = own.uses !== null;
    working.current = true;
    setPending(true);
    try {
      const { result } = await api.rewritePtzPreset(deviceId, preset.key, force);
      answered(own);
      if (result.ok && result.verified)
        quietly(`Saved this view over “${preset.name}”.`, result.note);
      else
        say(
          !result.ok
            ? result.note || `The camera did not save this view over “${preset.name}”.`
            : result.note ||
                `Sent to the camera. This server could not see “${preset.name}” saved.`,
        );
      read();
    } catch (error) {
      const uses = inUse(error);
      if (uses !== null && !force) {
        askAgain(own, { ...own, uses }, t('ptzPresets.inUse', { name: preset.name }));
      } else {
        answered(own);
        say(null);
        fail(error);
      }
    }
    working.current = false;
    setPending(false);
  };

  const rename = async (own: RenameQuestion, name: string): Promise<string | null> => {
    try {
      const answer = await api.renamePtzPreset(deviceId, own.preset.key, name);
      setPresets(answer.presets);
      answered(own);
      quietly(`Renamed to “${name}”. The camera keeps its own name.`, '');
      return null;
    } catch (error) {
      return errorText(error);
    }
  };

  const remove = async (own: PresetQuestion) => {
    if (working.current) return;
    const { preset } = own;
    const force = own.uses !== null;
    working.current = true;
    setPending(true);
    try {
      const answer = await api.deletePtzPreset(deviceId, preset.key, force);
      answered(own);
      say(answer.result.note !== '' ? answer.result.note : `Deleted “${preset.name}”.`);
      read();
      // Deleting the home Bullseye keeps takes the Home button away.
      control.reload();
    } catch (error) {
      const uses = inUse(error);
      if (uses !== null && !force) {
        askAgain(own, { ...own, uses }, t('ptzPresets.inUse', { name: preset.name }));
      } else {
        answered(own);
        say(null);
        fail(error);
      }
    }
    working.current = false;
    setPending(false);
  };

  const setHome = async (own: HomeQuestion) => {
    if (working.current) return;
    const force = own.uses !== null;
    working.current = true;
    setPending(true);
    try {
      const result = await api.setPtzHome(deviceId, force);
      answered(own);
      say(
        result.ok && result.verified
          ? `Home is set here.${result.note ? ` ${result.note}` : ''}`
          : result.note || 'Sent to the camera. This server could not see home change.',
      );
      read();
      // The first home Bullseye keeps brings the Home button.
      control.reload();
    } catch (error) {
      const uses = inUse(error);
      if (uses !== null && !force) {
        askAgain(own, { ...own, uses }, t('ptzPresets.homeInUse'));
      } else {
        answered(own);
        say(null);
        fail(error);
      }
    }
    working.current = false;
    setPending(false);
  };

  useEffect(() => {
    const wanted = focusAfter.current;
    if (adding || wanted === null) return;
    if (wanted.key === null) {
      addButton.current?.focus();
      focusAfter.current = null;
      return;
    }
    const row = document.querySelector<HTMLElement>(
      `[data-preset-key="${CSS.escape(wanted.key)}"]`,
    );
    if (row !== null) {
      row.focus();
      focusAfter.current = null;
    }
  }, [adding, presets]);

  const listId = useId();
  const noDeleteId = `${listId}-no-delete`;
  /** A preset of the camera's own, which it still lists, goes only if the camera takes the removal. */
  const cameraKeeps = (preset: PtzPreset) =>
    preset.kind === 'camera' && !preset.missing && offer?.removePreset !== true;
  const closeDialog = () => {
    setDialog(null);
  };
  /** New presets go into the camera's own slots: the form asks the slot first. */
  const inSlots = offer?.saveStorage === 'camera';
  /** Rewrite is offered where saving is, for a preset the camera still has; home is set with its own button. */
  const rewritable = (preset: PtzPreset) =>
    mayEdit && offer?.savePreset === true && !preset.missing && preset.key !== 'pos:home';
  /** The slot column is as wide as the longest slot (capped), so the names line up; none when no preset has a slot. */
  const slotWidth = Math.min(
    10,
    Math.max(0, ...(presets ?? []).map((preset) => preset.token?.length ?? 0)),
  );

  const canAdd = mayEdit && offer?.savePreset === true && !adding;
  const startAdding = () => {
    say(null);
    focusAfter.current = null;
    setAdding(true);
  };
  const homeSettable = mayEdit && control.caps?.home.settable === true;

  return (
    <>
      {head !== undefined && (
        <div className={styles.ptzPanelHead}>
          <h3 id={head.id} className={styles.ptzPanelTitle}>
            Presets
          </h3>
          {canAdd && (
            <Button
              ref={addButton}
              variant="primary"
              icon
              aria-label="Add preset"
              title="Add preset: saves where the camera points now"
              disabled={blocked || pending}
              onClick={startAdding}
            >
              <Icon icon={Plus} size="sm" />
            </Button>
          )}
          <Button
            variant="text"
            icon
            aria-label="Close presets"
            title="Close presets"
            onClick={head.onClose}
          >
            <Icon icon={X} size="sm" />
          </Button>
        </div>
      )}
      <div className={styles.ptzPresets}>
        <Status className={quiet ? 'sr-only' : styles.ptzPresetsResult}>{message}</Status>
        {head === undefined && canAdd && (
          <div className={styles.ptzPresetsBar}>
            <Button
              ref={addButton}
              variant="primary"
              disabled={blocked || pending}
              onClick={startAdding}
            >
              <Icon icon={Plus} size="sm" /> Add preset
            </Button>
          </div>
        )}
        {adding && (
          <AddPresetForm
            initial={defaultPresetName(presets ?? [])}
            presets={presets ?? []}
            slots={inSlots}
            initialSlot={
              inSlots
                ? suggestSlot(
                    (presets ?? []).flatMap((preset) =>
                      preset.token !== null && !preset.missing ? [preset.token] : [],
                    ),
                    control.caps?.node?.maxPresets ?? 0,
                  )
                : ''
            }
            hint={
              inSlots
                ? 'The preset goes into one of the camera’s own slots. The camera may keep its own name for it; Bullseye shows yours.'
                : 'The position is kept in Bullseye. The camera is not written to.'
            }
            onSubmit={save}
            onCancel={() => {
              focusAfter.current = { key: null };
              setAdding(false);
            }}
          />
        )}
        {mayEdit && control.caps !== null && !offer?.savePreset && (
          <p className={styles.ptzHint}>{whyNoSaving(control.caps)}</p>
        )}
        {loadError !== null && (
          <p role="alert" className={styles.ptzDialogError}>
            The presets could not be read. {loadError}{' '}
            <Button variant="link" onClick={read}>
              Try again
            </Button>
          </p>
        )}
        {presets === null && loadError === null && (
          <SkeletonGroup label="Presets">
            {SKELETON_ROWS.map((width) => (
              <div key={width} className={styles.ptzPresetSkeleton}>
                <Skeleton width={width} />
              </div>
            ))}
          </SkeletonGroup>
        )}
        {presets !== null && presets.length === 0 && (
          <EmptyState icon={Bookmark}>No presets yet</EmptyState>
        )}
        {presets !== null && presets.length > 0 && (
          <ul
            id={listId}
            className={styles.ptzPresetList}
            aria-label="Presets"
            style={
              slotWidth > 0
                ? ({ '--ptz-slot-width': `${String(slotWidth)}ch` } as CSSProperties)
                : undefined
            }
          >
            {presets.map((preset) => (
              <li key={preset.key} className={styles.ptzPresetRow}>
                <button
                  type="button"
                  className={styles.ptzPresetGo}
                  data-preset-key={preset.key}
                  disabled={blocked || pending || preset.missing}
                  title={
                    preset.missing
                      ? 'The camera no longer has this preset'
                      : `Go to ${preset.name}. ${kindText(preset)}`
                  }
                  onClick={() => {
                    move(preset);
                  }}
                >
                  {/* The slot leads the row; a position has none. Read out with the kind, after the name. */}
                  {slotWidth > 0 && (
                    <span className={styles.ptzPresetSlot} aria-hidden="true">
                      {preset.token ?? ''}
                    </span>
                  )}
                  <span className={styles.ptzPresetName} data-preset-name="">
                    {preset.name}
                  </span>
                  <span className="sr-only">
                    , {KIND_WORDS[preset.kind]}
                    {preset.token !== null ? ` ${preset.token}` : ''}
                  </span>
                </button>
                {preset.isHome && <Badge variant="subtle">Home</Badge>}
                {preset.missing && <Badge variant="subtle">Missing</Badge>}
                {mayEdit && (
                  <div
                    role="group"
                    aria-label={`Actions for ${preset.name}`}
                    className={styles.ptzPresetTools}
                  >
                    <Button
                      variant="text"
                      icon
                      aria-label={`Rename ${preset.name}`}
                      title={`Rename ${preset.name}`}
                      onClick={() => {
                        setDialog({ kind: 'rename', preset });
                      }}
                    >
                      <Icon icon={Pencil} size="sm" />
                    </Button>
                    {rewritable(preset) && (
                      <Button
                        variant="text"
                        icon
                        aria-label={`Rewrite ${preset.name}`}
                        title={`Rewrite ${preset.name}: save where the camera points now over it`}
                        disabled={blocked || pending}
                        onClick={() => {
                          setDialog({ kind: 'rewrite', preset, uses: null });
                        }}
                      >
                        <Icon icon={Save} size="sm" />
                      </Button>
                    )}
                    <Button
                      variant="text"
                      icon
                      aria-label={`Delete preset ${preset.name}`}
                      title={
                        cameraKeeps(preset)
                          ? whyNoDeleting(control.caps)
                          : `Delete preset ${preset.name}`
                      }
                      // Off, not gone, and still focusable: its reason is the line under the list.
                      aria-disabled={cameraKeeps(preset) || undefined}
                      aria-describedby={cameraKeeps(preset) ? noDeleteId : undefined}
                      className={cameraKeeps(preset) ? styles.ptzDeleteOff : undefined}
                      disabled={blocked || pending}
                      onClick={() => {
                        if (cameraKeeps(preset)) return;
                        setDialog({ kind: 'delete', preset, uses: null });
                      }}
                    >
                      <Icon icon={Trash2} size="sm" />
                    </Button>
                  </div>
                )}
              </li>
            ))}
          </ul>
        )}

        {mayEdit && presets?.some(cameraKeeps) === true && (
          <p id={noDeleteId} className={styles.ptzHint}>
            {whyNoDeleting(control.caps)}
          </p>
        )}

        <div className={styles.ptzPresetsFoot}>
          {homeSettable && (
            <button
              type="button"
              className={styles.ptzPresetCommand}
              disabled={blocked || pending}
              onClick={(event) => {
                event.stopPropagation();
                setDialog({ kind: 'home', uses: null });
              }}
            >
              <Icon icon={House} size="sm" />
              <span className={styles.ptzPresetName}>Set the current position as home</span>
            </button>
          )}
          <PtzDirections control={control} />
        </div>

        {dialog?.kind === 'rename' && (
          <NameDialog
            title="Rename preset"
            confirmLabel="Rename"
            initial={dialog.preset.name}
            hint="The name lives in Bullseye. The camera is not written to."
            onSubmit={(name) => rename(dialog, name)}
            onCancel={closeDialog}
          />
        )}
        {dialog?.kind === 'delete' && (
          <ConfirmDialog
            title={dialog.uses === null ? 'Delete preset' : 'This preset is in use'}
            confirmLabel={dialog.uses === null ? 'Delete' : 'Delete anyway'}
            destructive
            busy={pending}
            onCancel={closeDialog}
            onConfirm={() => {
              void remove(dialog);
            }}
          >
            {dialog.uses === null ? (
              <p>
                Delete “{dialog.preset.name}”?{' '}
                {dialog.preset.kind === 'camera' ? 'It is removed from the camera too.' : ''}
              </p>
            ) : (
              <>
                <p>“{dialog.preset.name}” is used by:</p>
                <UsesList uses={dialog.uses} />
                <p>Deleting it changes what they do.</p>
              </>
            )}
          </ConfirmDialog>
        )}
        {dialog?.kind === 'rewrite' && (
          <ConfirmDialog
            title={dialog.uses === null ? 'Rewrite preset' : 'This preset is in use'}
            confirmLabel={dialog.uses === null ? 'Rewrite' : 'Rewrite anyway'}
            destructive={dialog.uses !== null}
            busy={pending}
            onCancel={closeDialog}
            onConfirm={() => {
              void rewrite(dialog);
            }}
          >
            {dialog.uses === null ? (
              <p>
                Save the current view over “{dialog.preset.name}”
                {dialog.preset.token !== null ? ` (slot ${dialog.preset.token})` : ''}? Its old view
                is replaced.
              </p>
            ) : (
              <>
                <p>“{dialog.preset.name}” is used by:</p>
                <UsesList uses={dialog.uses} />
                <p>Rewriting it changes where they go.</p>
              </>
            )}
          </ConfirmDialog>
        )}
        {dialog?.kind === 'home' && (
          <ConfirmDialog
            title={dialog.uses === null ? 'Set home here' : 'Home is in use'}
            confirmLabel={dialog.uses === null ? 'Set home' : 'Replace anyway'}
            destructive={dialog.uses !== null}
            busy={pending}
            onCancel={closeDialog}
            onConfirm={() => {
              void setHome(dialog);
            }}
          >
            {dialog.uses === null ? (
              <p>The camera’s home becomes where it points now.</p>
            ) : (
              <>
                <p>The current home is used by:</p>
                <UsesList uses={dialog.uses} />
                <p>Replacing it changes what they do.</p>
              </>
            )}
          </ConfirmDialog>
        )}
      </div>
    </>
  );
}

/**
 * The presets beside the picture (desktop): a docked panel as tall as its content, its head the title, Add preset
 * and close; what does not fit scrolls under the head.
 */
export function PtzPanel({ control, onClose }: { control: PtzControl; onClose: () => void }) {
  const heading = useId();
  return (
    <aside className={styles.ptzPanel} aria-labelledby={heading} data-testid="ptz-panel">
      <PtzPresets control={control} head={{ id: heading, onClose }} />
    </aside>
  );
}
