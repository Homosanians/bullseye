import { House, Pencil, Plus, Trash2, X } from 'lucide-react';
import { useCallback, useEffect, useId, useRef, useState, type SyntheticEvent } from 'react';
import { useApi } from '../../api/context';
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
import { Modal, ModalActions } from '../../components/Modal';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { Status } from '../../components/Status';
import { TextInput } from '../../components/TextInput';
import { describeError } from '../errors';
import { PtzDirections } from './PtzDirections';
import { readCachedPresets, writeCachedPresets } from './presetCache';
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

type Dialog =
  | { kind: 'rename'; preset: PtzPreset }
  | { kind: 'delete'; preset: PtzPreset; uses: PtzUse[] | null }
  | { kind: 'home'; uses: PtzUse[] | null };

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
        <TextInput
          label="Name"
          value={name}
          maxLength={80}
          autoComplete="off"
          onChange={(event) => {
            setName(event.target.value);
          }}
        />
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
          <Button block variant="primary" type="submit" disabled={trimmed === '' || busy}>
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

function AddPresetForm({
  initial,
  existing,
  hint,
  onSubmit,
  onCancel,
}: {
  initial: string;
  existing: readonly string[];
  hint: string;
  onSubmit: (name: string) => Promise<string | null>;
  onCancel: () => void;
}) {
  const [name, setName] = useState(initial);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const field = useRef<HTMLInputElement>(null);
  useEffect(() => {
    field.current?.focus();
    field.current?.select();
  }, []);
  const trimmed = name.trim();
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (trimmed === '' || busy) return;
    if (existing.some((taken) => taken.trim().toLowerCase() === trimmed.toLowerCase())) {
      setError(NAME_TAKEN);
      return;
    }
    setBusy(true);
    setError(null);
    void onSubmit(trimmed).then((problem) => {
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
      <TextInput
        label="Preset name"
        ref={field}
        value={name}
        maxLength={80}
        autoComplete="off"
        onChange={(event) => {
          setName(event.target.value);
          setError(null);
        }}
      />
      <p className={styles.ptzHint}>{hint}</p>
      {error !== null && (
        <p role="alert" className={styles.ptzDialogError}>
          {error}
        </p>
      )}
      <div className={styles.ptzAddButtons}>
        <Button onClick={onCancel}>Cancel</Button>
        <Button variant="primary" type="submit" disabled={trimmed === '' || busy}>
          Save
        </Button>
      </div>
    </form>
  );
}

/**
 * The presets of the camera, read from it each time this is shown (spec: never trusted from a cache): go to one,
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
  const { deviceId, offer, blocked } = control;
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
  const [dialog, setDialog] = useState<Dialog | null>(null);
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

  /** Runs a move and says what came of it. */
  const move = (run: () => Promise<PtzAction>, where: string) => {
    if (pending || blocked) return;
    setPending(true);
    run().then(
      (result) => {
        setPending(false);
        setMessage(actionText(result, where));
      },
      (error: unknown) => {
        setPending(false);
        if (busyOf(error) !== null) setMessage(null);
        fail(error);
      },
    );
  };

  const errorText = (error: unknown) => {
    const text = describeError(error);
    return text.detail ? `${text.title}. ${text.detail}` : text.title;
  };

  const save = async (name: string): Promise<string | null> => {
    try {
      const result = await api.savePtzPreset(deviceId, name);
      if (!result.ok) return result.note || 'The camera did not save the preset.';
      setAdding(false);
      focusAfter.current = { key: result.preset?.key ?? null };
      setMessage(
        result.verified
          ? `Saved “${name}”.${result.note ? ` ${result.note}` : ''}`
          : result.note || `Sent “${name}” to the camera. This server could not see it saved.`,
      );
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

  const rename = async (preset: PtzPreset, name: string): Promise<string | null> => {
    try {
      const answer = await api.renamePtzPreset(deviceId, preset.key, name);
      setPresets(answer.presets);
      setDialog(null);
      setMessage(`Renamed to “${name}”. The camera keeps its own name.`);
      return null;
    } catch (error) {
      return errorText(error);
    }
  };

  const remove = async (preset: PtzPreset, force: boolean) => {
    if (working.current) return;
    working.current = true;
    setPending(true);
    try {
      const answer = await api.deletePtzPreset(deviceId, preset.key, force);
      setDialog(null);
      setMessage(answer.result.note !== '' ? answer.result.note : `Deleted “${preset.name}”.`);
      read();
      // Deleting the home Bullseye keeps takes the Home button away.
      control.reload();
    } catch (error) {
      const uses = inUse(error);
      if (uses !== null && !force) {
        // Something uses it: the person sees what, and decides. Only then is `force` sent.
        setDialog({ kind: 'delete', preset, uses });
      } else {
        setDialog(null);
        setMessage(null);
        fail(error);
      }
    }
    working.current = false;
    setPending(false);
  };

  const setHome = async (force: boolean) => {
    if (working.current) return;
    working.current = true;
    setPending(true);
    try {
      const result = await api.setPtzHome(deviceId, force);
      setDialog(null);
      setMessage(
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
        setDialog({ kind: 'home', uses });
      } else {
        setDialog(null);
        setMessage(null);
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

  const canAdd = offer?.savePreset === true && !adding;
  const startAdding = () => {
    setMessage(null);
    focusAfter.current = null;
    setAdding(true);
  };
  const homeSettable = control.caps?.home.settable === true;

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
        <Status className={styles.ptzPresetsResult}>{message}</Status>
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
            hint={
              offer?.saveStorage === 'camera'
                ? 'This camera keeps the preset in one of its own slots. It may keep its own name for it; Bullseye shows yours.'
                : 'The position is kept in Bullseye. The camera is not written to.'
            }
            onSubmit={save}
            existing={(presets ?? []).map((preset) => preset.name)}
            onCancel={() => {
              focusAfter.current = { key: null };
              setAdding(false);
            }}
          />
        )}
        {control.caps !== null && !offer?.savePreset && (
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
          <SkeletonGroup label="Reading presets…">
            {SKELETON_ROWS.map((width) => (
              <div key={width} className={styles.ptzPresetSkeleton}>
                <Skeleton width={width} />
              </div>
            ))}
          </SkeletonGroup>
        )}
        {presets !== null && presets.length === 0 && (
          <p className={styles.ptzEmpty}>This camera has no presets yet.</p>
        )}
        {presets !== null && presets.length > 0 && (
          <ul id={listId} className={styles.ptzPresetList} aria-label="Presets">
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
                    move(() => api.goToPtzPreset(deviceId, preset.key), preset.name);
                  }}
                >
                  <span className={styles.ptzPresetName}>{preset.name}</span>
                </button>
                {preset.isHome && <Badge variant="subtle">Home</Badge>}
                {preset.missing && <Badge variant="subtle">Missing</Badge>}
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
              </li>
            ))}
          </ul>
        )}

        {presets?.some(cameraKeeps) === true && (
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
            onSubmit={(name) => rename(dialog.preset, name)}
            onCancel={closeDialog}
          />
        )}
        {dialog?.kind === 'delete' && (
          <ConfirmDialog
            title={dialog.uses === null ? 'Delete preset' : 'This preset is in use'}
            confirmLabel={dialog.uses === null ? 'Delete' : 'Delete anyway'}
            destructive
            onCancel={closeDialog}
            onConfirm={() => {
              void remove(dialog.preset, dialog.uses !== null);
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
        {dialog?.kind === 'home' && (
          <ConfirmDialog
            title={dialog.uses === null ? 'Set home here' : 'Home is in use'}
            confirmLabel={dialog.uses === null ? 'Set home' : 'Replace anyway'}
            destructive={dialog.uses !== null}
            onCancel={closeDialog}
            onConfirm={() => {
              void setHome(dialog.uses !== null);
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
