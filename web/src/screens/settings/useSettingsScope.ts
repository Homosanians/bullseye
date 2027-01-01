import { useCallback, useEffect, useRef, useState } from 'react';
import { ApiError } from '../../api/client';
import { settingsSaved } from '../../modules/useModules';
import {
  PROBLEM_SETTINGS_CHANGED,
  PROBLEM_SETTINGS_UNREADABLE,
  PROBLEM_BEYOND_PRESET,
  PROBLEM_VALIDATION,
  type FieldError,
  type SettingData,
  type SettingValue,
  type Settings,
  type UpdateSettingsRequest,
} from '../../api/types';
import { describeError } from '../errors';

/** What one field holds while it is edited: the text as typed, and what it means on the wire. */
export interface Draft {
  /** The text of a number field, kept as typed. Absent for a choice or a switch. */
  text?: string;
  /** The value it would save; null means "unset here" for an optional setting. */
  wire: SettingData | null;
  /** False while the text is not a number yet: the section cannot be saved. */
  complete: boolean;
  /** Return the setting to inheriting when saved (it leaves this layer), instead of `wire`. */
  inherit?: boolean;
  /** Why it is not complete, for the Save bar to say on its disabled Save (a held retention grid's problem). */
  reason?: string;
  /**
   * A module's switch turned on without its models: the bytes its card says saving downloads
   * (`ModuleSwitch`). Saving this edit agrees to that download and to no other size; discarding or
   * changing it takes that back.
   */
  downloads?: number;
}

/** A change that was refused with a question: sent again as it was once that is answered. */
export interface Retry extends Pick<UpdateSettingsRequest, 'values' | 'inherit'> {
  /** The edits as they stood when it was sent: one changed since is not what is being confirmed. */
  edits: Readonly<Record<string, Draft>>;
}

/** What the alert region says. Never holds a value the user typed. */
export type Notice =
  | { kind: 'failure'; text: string }
  /** The save was refused because the stored layer has parts that cannot be read. */
  | { kind: 'unreadable'; retry: Retry }
  | { kind: 'changed' }
  /**
   * The save keeps something longer than the chosen jurisdiction preset suggests: nothing
   * was saved; `entries` say what the preset suggests, each also at its row.
   */
  | {
      kind: 'beyondPreset';
      retry: Retry;
      entries: FieldError[];
    }
  /** Refusals that belong to no field of this layer: another camera's, or a setting not shown. */
  | { kind: 'refused'; entries: FieldError[] };

export interface SettingsScope {
  /** Null while loading, and after a failed load. */
  settings: Settings | null;
  /** The setting as the server lists it for this scope; undefined when it is not listed here. */
  stored: (path: string) => SettingValue | undefined;
  draft: Readonly<Record<string, Draft>>;
  setDraft: (path: string, draft: Draft) => void;
  /** Drops the edits of these paths (all when omitted). */
  discard: (paths?: readonly string[]) => void;
  /** Drops the edit of one setting; the layer's refusals and notice stay, but a question about that edit goes. */
  forget: (path: string) => void;
  /** The refusal at each field of this scope, by the setting's path (a list's entries folded in). */
  errors: Readonly<Record<string, string>>;
  /** The same refusals with the server's own paths: `events.counted[1]`, `events.counted[0].source`. */
  errorEntries: readonly FieldError[];
  notice: Notice | null;
  /** True when the notice needs a decision, so its first button takes the focus. */
  focusNotice: boolean;
  pending: boolean;
  /** Counts the saves that succeeded; a toast shows when it moves. */
  savedCount: number;
  /** The paths (all edited ones when omitted) whose draft differs from what is stored. */
  changed: (paths?: readonly string[]) => string[];
  /** Whether every edited field (among these) holds a usable value. */
  complete: (paths?: readonly string[]) => boolean;
  /** Saves every edited setting of the layer (or those among these paths), with the revision. */
  save: (paths?: readonly string[]) => void;
  /**
   * Returns a setting to inheriting, as an edit saved with the rest: the field shows the value
   * it will inherit (the default, or the global value on a camera) until Save.
   */
  reset: (path: string) => void;
  /** What the setting inherits when it is not set in this layer; undefined when not known. */
  inherited: (path: string) => SettingData | null | undefined;
  /**
   * On a camera, whether this value is the one the camera would inherit anyway, with the global
   * layer not being edited for this setting: such a value is no override.
   */
  followsInherited: (path: string, wire: SettingData | null) => boolean;
  /** A setting to take the focus once its row is in the page (a link from the save bar). */
  focusRequest: string | null;
  requestFocus: (path: string | null) => void;
  /** Sends the refused change again, letting the save drop the unreadable parts. */
  discardUnreadable: () => void;
  /** Sends the change refused as beyond the jurisdiction preset again, confirmed (audited with both values). */
  confirmBeyondPreset: () => void;
  /** Closes the notice without doing anything. */
  dismissNotice: () => void;
  /** Throws away every edit and loads the scope again. */
  reload: () => void;
  /**
   * Reads the layer again and keeps every edit: for a value written elsewhere at once (a camera's Follow automatically on
   * Everything), so the next Save goes on from the layer's new revision.
   */
  refresh: () => void;
  /** True once after a reload has loaded: the form then moves the focus to its first field. */
  takeFocusAfterLoad: () => boolean;
}

export interface ScopeOptions {
  /** The layer this scope edits: a value is "own" when its source is this layer. */
  layer: 'global' | 'camera';
  load: () => Promise<Settings>;
  update: (request: UpdateSettingsRequest) => Promise<Settings>;
  /** Called after each successful save (to read health again). */
  onSaved?: () => void;
  /** The settings this layer's rows edit: a refusal of one of them is shown at its row. */
  ownPaths: readonly string[];
  /** What a setting inherits when it leaves this layer (built-in default, global value). */
  inheritedValue: (path: string) => SettingData | null | undefined;
  /** False while the layer this one inherits from has an unsaved edit of the setting. */
  inheritedSettled?: (path: string) => boolean;
  /**
   * True while the layer this one inherits from holds a real change of the setting that is saved
   * in the same save as this layer (a page's one Save bar over both). A layer saved alone (a camera
   * panel) leaves it out.
   */
  inheritedChanging?: (path: string) => boolean;
}

const same = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b);

/**
 * A path a layer's rows edit: one of `ownPaths`, or a path under an entry that ends in `*`, as
 * `events.record.*` stands for every path of the event-recording family.
 */
export function ownsPath(ownPaths: readonly string[], path: string): boolean {
  return ownPaths.some((own) =>
    own.endsWith('*') ? path.startsWith(own.slice(0, -1)) : own === path,
  );
}

/** The setting a refusal's path is about: `events.counted[1].kind` is `events.counted`'s. */
export const settingOf = (path: string) => path.replace(/\[\d+\].*$/, '');

/**
 * The state of one settings layer (the global one, or one camera's): what the server sent, the
 * edits, the refusals and the notice. One per layer for the whole screen, so every section saves
 * with the layer's current revision. Only what changed is sent, with
 * the revision; a stale revision and an unreadable layer each come back as a notice with an
 * explicit choice; a refusal of a field of this layer is shown at the field (and takes the focus);
 * the rest are listed, with the camera's name.
 */
export function useSettingsScope({
  layer,
  load,
  update,
  onSaved,
  ownPaths,
  inheritedValue,
  inheritedSettled,
  inheritedChanging,
}: ScopeOptions): SettingsScope {
  const ownLayer = (value: SettingValue) => value.source === layer;
  const [settings, setSettings] = useState<Settings | null>(null);
  const [draft, setDraftState] = useState<Record<string, Draft>>({});
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [errorEntries, setErrorEntries] = useState<FieldError[]>([]);
  const [notice, setNotice] = useState<Notice | null>(null);
  const [focusNotice, setFocusNotice] = useState(false);
  const [pending, setPending] = useState(false);
  const [savedCount, setSavedCount] = useState(0);
  const [attempt, setAttempt] = useState(0);
  const [focusRequest, setFocusRequest] = useState<string | null>(null);
  const focusAfterLoad = useRef(false);
  const saved = useRef(onSaved);
  useEffect(() => {
    saved.current = onSaved;
  });

  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  useEffect(() => {
    let current = true;
    load().then(
      (answer) => {
        if (current) setSettings(answer);
      },
      (error: unknown) => {
        if (current) {
          setFocusNotice(true);
          setNotice({ kind: 'failure', text: describeError(error).title });
        }
      },
    );
    return () => {
      current = false;
    };
    // `load` is a new function each render; the attempt counter says when to load again.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [attempt]);

  const stored = useCallback(
    (path: string) => settings?.values.find((value) => value.path === path),
    [settings],
  );

  const followsInherited = (path: string, wire: SettingData | null) => {
    if (layer !== 'camera' || inheritedSettled?.(path) === false) return false;
    const inherited = inheritedValue(path);
    return inherited !== undefined && same(wire, inherited);
  };

  const changed = (paths: readonly string[] = Object.keys(draft)) =>
    paths.filter((path) => {
      const edit = draft[path];
      if (edit === undefined) return false;
      const was = stored(path);
      // Inheriting changes something only when the layer holds the setting now.
      if (edit.inherit) return was !== undefined && ownLayer(was);
      // A camera's own value, even one equal to the inherited value, touched back to that value
      // is saved as following it again: the row already says so.
      if (was !== undefined && ownLayer(was) && followsInherited(path, edit.wire)) return true;
      // A camera's own value over an inherited one is saved while the value it inherits changes in
      // the same save, even one equal to it now: it keeps the camera where it is (a module unticked
      // for one camera stays on for the others as it goes off globally).
      if (
        was !== undefined &&
        !ownLayer(was) &&
        layer === 'camera' &&
        inheritedChanging?.(path) === true
      ) {
        return true;
      }
      return !same(edit.wire, was?.value ?? null);
    });

  const complete = (paths: readonly string[] = Object.keys(draft)) =>
    paths.every((path) => draft[path]?.complete ?? true);

  function send(sending: Retry, confirm: { discard?: boolean; beyondPreset?: boolean } = {}) {
    if (settings === null) return;
    const { edits, ...change } = sending;
    const request: UpdateSettingsRequest = {
      ...change,
      revision: settings.revision,
      ...(confirm.discard ? { discardUnreadable: true } : {}),
      ...(confirm.beyondPreset ? { confirmBeyondPreset: true } : {}),
    };
    // A confirmation keeps its question, and its button waits on itself, until the answer comes.
    const confirming = confirm.discard === true || confirm.beyondPreset === true;
    // As the edits stand when Save is pressed, whatever page the answer finds.
    const downloads = new Map(
      Object.entries(change.values ?? {}).flatMap(([path, value]) => {
        const size = edits[path]?.downloads;
        return size !== undefined && value === true ? [[path, size] as const] : [];
      }),
    );
    setPending(true);
    if (!confirming) {
      setErrors({});
      setErrorEntries([]);
      setNotice(null);
    }
    update(request).then(
      (answer) => {
        const sent = new Set([...Object.keys(change.values ?? {}), ...(change.inherit ?? [])]);
        // A module's switch is a setting: its screens and settings come or go with the save.
        settingsSaved(sent, downloads);
        if (!mounted.current) return;
        setPending(false);
        if (confirming) {
          setErrors({});
          setErrorEntries([]);
          setNotice(null);
        }
        setSettings(answer);
        setDraftState((was) =>
          // One changed again since is still to be saved.
          Object.fromEntries(
            Object.entries(was).filter(([path, edit]) => !sent.has(path) || edit !== edits[path]),
          ),
        );
        setSavedCount((count) => count + 1);
        saved.current?.();
      },
      (error: unknown) => {
        if (!mounted.current) return;
        setPending(false);
        if (confirming) {
          setErrors({});
          setErrorEntries([]);
          setNotice(null);
        }
        if (!(error instanceof ApiError)) {
          setFocusNotice(true);
          setNotice({ kind: 'failure', text: describeError(error).title });
          return;
        }
        const { problem } = error;
        if (problem.type === PROBLEM_SETTINGS_UNREADABLE) {
          setFocusNotice(true);
          setNotice({ kind: 'unreadable', retry: sending });
        } else if (problem.type === PROBLEM_BEYOND_PRESET) {
          const entries = problem.errors ?? [];
          // Each at its row too, where this layer draws it.
          const own = entries.filter(
            (entry) => ownsPath(ownPaths, entry.path) && stored(entry.path) !== undefined,
          );
          setErrors(Object.fromEntries(own.map((entry) => [entry.path, entry.message])));
          setErrorEntries(own);
          setFocusNotice(true);
          setNotice({ kind: 'beyondPreset', retry: sending, entries });
        } else if (problem.type === PROBLEM_SETTINGS_CHANGED) {
          setFocusNotice(true);
          setNotice({ kind: 'changed' });
        } else if (problem.type === PROBLEM_VALIDATION && problem.errors) {
          // A field's own refusal: no camera, and a setting one of this layer's rows edits. An
          // entry of a list ("events.counted[1]", "events.counted[0].source") is its list's.
          const setting = (entry: FieldError) => settingOf(entry.path);
          const isOwn = (entry: FieldError) =>
            (entry.cameraId ?? null) === null &&
            ownsPath(ownPaths, setting(entry)) &&
            stored(setting(entry)) !== undefined;
          const own = problem.errors.filter(isOwn);
          const others = problem.errors.filter((entry) => !isOwn(entry));
          setErrors(Object.fromEntries(own.map((entry) => [setting(entry), entry.message])));
          setErrorEntries(own);
          setFocusNotice(own.length === 0);
          setNotice(others.length > 0 ? { kind: 'refused', entries: others } : null);
        } else {
          setFocusNotice(true);
          setNotice({ kind: 'failure', text: describeError(error).title });
        }
      },
    );
  }

  /**
   * A question about a change (beyond the preset, unreadable parts) goes once that change is edited:
   * it asks about a value the page no longer shows.
   */
  function dropQuestionAbout(path: string) {
    if (notice?.kind !== 'beyondPreset' && notice?.kind !== 'unreadable') return;
    const { retry } = notice;
    if (!Object.hasOwn(retry.values ?? {}, path) && !(retry.inherit ?? []).includes(path)) return;
    setNotice(null);
    if (notice.kind === 'beyondPreset') {
      const asked = new Set(notice.entries.map((entry) => entry.path));
      setErrors((was) =>
        Object.fromEntries(Object.entries(was).filter(([key]) => !asked.has(key))),
      );
      setErrorEntries((was) => was.filter((entry) => !asked.has(entry.path)));
    }
  }

  return {
    settings,
    stored,
    draft,
    setDraft: (path, next) => {
      setDraftState((was) => ({ ...was, [path]: next }));
      // The message was about the old value.
      setErrors((was) => Object.fromEntries(Object.entries(was).filter(([key]) => key !== path)));
      dropQuestionAbout(path);
    },
    forget: (path) => {
      setDraftState((was) => Object.fromEntries(Object.entries(was).filter(([p]) => p !== path)));
      // A question about the dropped value is moot: confirming it would send what is no longer asked.
      dropQuestionAbout(path);
    },
    discard: (paths) => {
      setDraftState((was) =>
        paths ? Object.fromEntries(Object.entries(was).filter(([p]) => !paths.includes(p))) : {},
      );
      setErrors({});
      setErrorEntries([]);
      // What was refused was the discarded edit; a decision about it is moot too.
      setNotice(null);
    },
    errors,
    errorEntries,
    notice,
    focusNotice,
    pending,
    savedCount,
    changed,
    complete,
    save: (paths) => {
      const edited = changed(paths);
      setFocusRequest(null);
      if (pending || edited.length === 0 || !complete(paths)) return;
      // A camera's own value taken back to the one it inherits is saved as following it again.
      const inherits = (path: string) =>
        draft[path]?.inherit === true || followsInherited(path, draft[path]?.wire ?? null);
      const inherit = edited.filter(inherits);
      const values = edited.filter((path) => !inherits(path));
      send({
        edits: draft,
        ...(values.length > 0
          ? { values: Object.fromEntries(values.map((path) => [path, draft[path]?.wire ?? null])) }
          : {}),
        ...(inherit.length > 0 ? { inherit } : {}),
      });
    },
    reset: (path) => {
      const value = inheritedValue(path);
      const wire = value === undefined ? (stored(path)?.value ?? null) : value;
      setDraftState((was) => ({
        ...was,
        [path]: {
          wire,
          complete: true,
          inherit: true,
          ...(typeof wire === 'number' ? { text: String(wire) } : {}),
        },
      }));
      setErrors((was) => Object.fromEntries(Object.entries(was).filter(([key]) => key !== path)));
      dropQuestionAbout(path);
    },
    inherited: inheritedValue,
    followsInherited,
    focusRequest,
    requestFocus: setFocusRequest,
    discardUnreadable: () => {
      if (notice?.kind === 'unreadable' && !pending) send(notice.retry, { discard: true });
    },
    confirmBeyondPreset: () => {
      if (notice?.kind === 'beyondPreset' && !pending) send(notice.retry, { beyondPreset: true });
    },
    dismissNotice: () => {
      setNotice(null);
    },
    reload: () => {
      setNotice(null);
      setDraftState({});
      setErrors({});
      setSettings(null);
      focusAfterLoad.current = true;
      setAttempt((was) => was + 1);
    },
    refresh: () => {
      load().then(
        (answer) => {
          if (mounted.current) setSettings(answer);
        },
        () => undefined,
      );
    },
    takeFocusAfterLoad: () => {
      const take = focusAfterLoad.current;
      focusAfterLoad.current = false;
      return take;
    },
  };
}
