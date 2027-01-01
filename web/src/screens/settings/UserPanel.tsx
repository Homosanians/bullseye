import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import {
  PROBLEM_CANNOT_DELETE_YOURSELF,
  PROBLEM_LAST_ADMIN,
  PROBLEM_VALIDATION,
  type AccessLevel,
  type CameraScopeModel,
  type FeatureLevel,
  type Invite,
  type NewUserRequest,
  type UpdateUserRequest,
  type UserSummary,
} from '../../api/types';
import { ActionLinks } from '../../components/ActionLinks';
import { Button } from '../../components/Button';
import { ConfirmAction, ConfirmDialog } from '../../components/ConfirmDialog';
import { Modal, ModalActions } from '../../components/Modal';
import { NameChip } from '../../components/NameChip';
import { SavingFields } from '../../components/SavingFields';
import { SegmentedControl } from '../../components/SegmentedControl';
import { SidePanel } from '../../components/SidePanel';
import { TextInput } from '../../components/TextInput';
import { describeError } from '../errors';
import { ErrorAlert } from '../ErrorAlert';
import { featureDefault } from '../../api/featureAccess';
import { FeaturesField, useUserFeatures } from './FeaturesField';
import { useMadeTokens } from './madeTokens';
import { LEVEL_HELP, LEVEL_LABEL, PermissionTree, PRESETS } from './PermissionTree';
import { ScopeField } from './ScopeField';
import {
  heldBy,
  sameRights,
  touchRights,
  withoutPutBack,
  type PanelChanges,
  type PanelFields,
} from './userRights';
import styles from './users.module.css';

export const LAST_ADMIN_TEXT = 'There must be at least one active admin.';
const ALL: CameraScopeModel = { kind: 'allExcept', cameras: [] };
const NONE: CameraScopeModel = { kind: 'noneExcept', cameras: [] };

const LEVELS = (['full', 'viewOnly', 'liveOnly', 'custom'] as const).map((level) => ({
  value: level,
  label: LEVEL_LABEL[level],
}));

interface Failures {
  name?: string;
  email?: string;
  password?: string;
  permissions?: string;
  /** Not about one field: shown in an alert. */
  general?: string;
}

/** Puts a refusal where it belongs. Nothing in it comes from what was typed. */
function failuresOf(error: unknown): Failures {
  if (error instanceof ApiError) {
    if (error.problem.type === PROBLEM_LAST_ADMIN) return { general: LAST_ADMIN_TEXT };
    if (error.problem.type === PROBLEM_CANNOT_DELETE_YOURSELF) {
      return { general: 'You cannot delete your own account.' };
    }
    if (error.problem.type === PROBLEM_VALIDATION) {
      const found: Failures = {};
      for (const item of error.problem.errors ?? []) {
        if (item.path === 'name') found.name ??= item.message;
        else if (item.path === 'email') found.email ??= item.message;
        else if (item.path === 'permissions') found.permissions ??= item.message;
        else if (item.path === 'password' || item.path === 'newPassword') {
          found.password ??= item.message;
        } else found.general ??= item.message;
      }
      return found.name || found.email || found.password || found.permissions || found.general
        ? found
        : { general: error.problem.title };
    }
  }
  const message = describeError(error);
  return { general: [message.title, message.detail].filter(Boolean).join('. ') };
}

export interface UserPanelProps {
  /** The person to edit; null makes a new one. */
  user: UserSummary | null;
  /** Every camera, by id and name. */
  cameras: ReadonlyMap<string, string>;
  /** Over the page (phones); docked beside it otherwise. */
  modal: boolean;
  /** What is changed in it already as it opens (`onMade`). */
  starts?: PanelChanges | undefined;
  onClose: () => void;
  /** The user as the box now holds them (after a save, a disable, an enable). */
  onChanged: (user: UserSummary) => void;
  onDeleted: (userId: string) => void;
  /** An invite was made: the page shows its link once. */
  onInvite: (invite: Invite, userName: string, email: string | null) => void;
  /**
   * The new user is made, and the panel was changed meanwhile: what was not sent, for the panel of the
   * user who is there now.
   */
  onMade: (user: UserSummary, unsent: PanelChanges) => void;
  /** The server refused something after this panel was gone: the page says it, whole. */
  onRefusedLate: (words: string) => void;
  /** Whether the panel holds unsaved changes, for the page's guard. */
  onDirty: (dirty: boolean) => void;
}

/** What the panel shows of a user, or of a new one. */
const fieldsOf = (user: UserSummary | null): PanelFields => ({
  name: user?.name ?? '',
  email: user?.email ?? '',
  level: user?.level ?? 'viewOnly',
  permissions: user?.permissions ?? PRESETS.viewOnly,
  viewScope: user?.viewScope ?? ALL,
  editScope: user?.editScope ?? NONE,
  features: user?.features ?? {},
});

/** Whether the component is still on the page, for an answer that comes late. */
function useMounted() {
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);
  return mounted;
}

/** Asks for the new password of another user, in a dialog; the field is read once and emptied. */
function SetPasswordDialog({
  user,
  onClose,
  onRefusedLate,
}: {
  user: UserSummary;
  onClose: () => void;
  /** Refused after this dialog was closed: somebody may be about to pass the password on. */
  onRefusedLate: (words: string) => void;
}) {
  const api = useApi();
  const { t } = useTranslation('core');
  const mounted = useMounted();
  const field = useRef<HTMLInputElement>(null);
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<string | undefined>();
  const [done, setDone] = useState(false);

  function send() {
    const typed = field.current?.value ?? '';
    if (typed === '') {
      setError('Enter a password.');
      return;
    }
    if (field.current) field.current.value = '';
    setPending(true);
    setError(undefined);
    api.setUserPassword(user.id, typed).then(
      () => {
        setDone(true);
      },
      (failure: unknown) => {
        setPending(false);
        const found = failuresOf(failure);
        const reason = found.password ?? found.general;
        setError(reason);
        if (!mounted.current) {
          onRefusedLate(
            t('usersList.passwordNotSet', { name: user.name, reason: reason ?? '' }).trim(),
          );
        }
      },
    );
  }

  return (
    <Modal
      title={
        <>
          Set a password for <NameChip name={user.name} />
        </>
      }
      onClose={onClose}
    >
      {done ? (
        <>
          <p role="status">
            The password is set. <NameChip name={user.name} /> must choose a new one the first time
            they sign in.
          </p>
          <ModalActions>
            <Button variant="primary" block onClick={onClose}>
              Done
            </Button>
          </ModalActions>
        </>
      ) : (
        <form
          onSubmit={(event) => {
            event.preventDefault();
            send();
          }}
          noValidate
        >
          <p>
            They must change this password when they first sign in with it. Pass it on in person,
            not in a message.
          </p>
          <SavingFields busy={pending}>
            <TextInput
              ref={field}
              label="New password"
              name="new-password"
              type="password"
              autoComplete="new-password"
              error={error}
            />
          </SavingFields>
          <ModalActions>
            <Button block onClick={onClose} disabled={pending}>
              Cancel
            </Button>
            <Button variant="primary" type="submit" block busy={pending}>
              Set password
            </Button>
          </ModalActions>
        </form>
      )}
    </Modal>
  );
}

/**
 * One person's side panel: name, e-mail, what they may do (a level, or the permission tree for
 * Custom), which cameras they may watch and change, and the actions that act at once. A new person
 * is made with an invite (a link, sent by e-mail too when the box can) or with a first password.
 * The panel's state lives as long as the panel: give it `key={user?.id ?? 'new'}`.
 */
export function UserPanel({
  user,
  cameras,
  modal,
  starts,
  onClose,
  onChanged,
  onDeleted,
  onInvite,
  onMade,
  onRefusedLate,
  onDirty,
}: UserPanelProps) {
  const { t } = useTranslation('core');
  const api = useApi();
  const madeTokens = useMadeTokens(user);
  /** Asked before an administrator is made less than one. */
  const [lowering, setLowering] = useState(false);
  const own = fieldsOf(user);
  // Only what was changed here; the rest shows, and stays, as the server last said it. Somebody else
  // may change the same user meanwhile.
  const [draft, setDraft] = useState<PanelChanges>(starts ?? {});
  const { name, email, level, permissions, viewScope, editScope } = { ...own, ...draft };
  const [how, setHow] = useState<'invite' | 'password'>('invite');
  const password = useRef<HTMLInputElement>(null);
  const [failures, setFailures] = useState<Failures>({});
  const [pending, setPending] = useState(false);
  const [settingPassword, setSettingPassword] = useState(false);
  const touched = Object.keys(draft).length > 0;
  // As it is now, for an answer that comes after another choice was made.
  const drafted = useRef(draft);
  const tellDirty = useRef(onDirty);
  useEffect(() => {
    drafted.current = draft;
    tellDirty.current = onDirty;
  });
  useEffect(() => {
    tellDirty.current(touched);
  }, [touched]);
  const mounted = useMounted();
  /** Counts the saves, and each question cancelled: a save that only reads yet then sends nothing. */
  const attempt = useRef(0);
  /** Counts the changes made here: what is changed while a save runs is not in what it sends. */
  const edits = useRef(0);
  // The user as they were when the first of the rights was changed here: what those changes mean.
  const [builtOn, setBuiltOn] = useState<UserSummary | null>(
    touchRights(starts ?? {}) ? user : null,
  );
  /** How often the choices of rights were dropped: the camera fields start anew with each. */
  const [dropped, setDropped] = useState(0);
  // Permissions layer 1: the features the box offers. Once a level is picked here, every feature
  // shows (and is saved as) that level's default, but those picked after it.
  const features = useUserFeatures();
  const featuresFromPreset = draft.level !== undefined;

  const held = heldBy(level, permissions);
  const featureLevels: Record<string, FeatureLevel> = Object.fromEntries(
    features.map((feature) => [
      feature.id,
      draft.features?.[feature.id] ??
        (featuresFromPreset ? undefined : user?.features?.[feature.id]) ??
        featureDefault(feature, level, held),
    ]),
  );
  const mayEdit = held.includes('editDeviceSettings');
  const change = (fields: PanelChanges) => {
    edits.current += 1;
    const next = withoutPutBack(own, { ...draft, ...fields });
    setDraft(next);
    setBuiltOn((was) => (touchRights(next) ? (was ?? user) : null));
  };

  /** What the panel shows and the server, as it just answered, does not hold: all of it changed here. */
  function unsentAfter(answered: UserSummary): PanelChanges {
    // Also what was sent and then put back to what it was: that is no longer in the draft.
    const mine = user === null ? own : { ...draft, ...drafted.current };
    const shown = { ...own, ...drafted.current };
    return withoutPutBack(
      fieldsOf(answered),
      Object.fromEntries(
        (Object.keys(mine) as (keyof PanelFields)[]).map((field) => [field, shown[field]]),
      ),
    );
  }

  /** Somebody else changed the rights: they show as they are, and only what is not a right stays changed. */
  function showRightsNow(now: UserSummary) {
    onChanged(now);
    setDraft(({ name: typedName, email: typedEmail }) => ({
      ...(typedName === undefined ? {} : { name: typedName }),
      ...(typedEmail === undefined ? {} : { email: typedEmail }),
    }));
    setBuiltOn(null);
    setDropped((was) => was + 1);
    setFailures({ general: t('usersList.rightsChanged', { name: now.name }) });
  }

  function chooseLevel(next: AccessLevel) {
    // A preset shows what it holds; Custom starts from what the person has now. The features follow
    // the level, as the box will hold them.
    change({
      level: next,
      permissions: next === 'custom' ? permissions : PRESETS[next],
      features: {},
    });
  }

  async function act(run: () => Promise<void>) {
    setPending(true);
    setFailures({});
    try {
      await run();
    } catch (error) {
      const found = failuresOf(error);
      setFailures(found);
      if (!mounted.current) {
        const reason = Object.values(found).join(' ');
        onRefusedLate(
          user === null
            ? t('usersList.notAdded', { name: name.trim(), reason })
            : t('usersList.notChanged', { name: user.name, reason }),
        );
      }
    } finally {
      setPending(false);
    }
  }

  /** Disables or enables them, at once. A panel that holds something unsaved stays open with it. */
  function setDisabled(id: string, next: boolean) {
    return act(async () => {
      onChanged(await api.updateUser(id, { disabled: next }));
      if (Object.keys(drafted.current).length === 0) onClose();
    });
  }

  /** Settles once the server has answered, or at once where there is nothing to send yet. */
  async function save(agreed = false): Promise<void> {
    // Save is busy, not disabled, while it runs (README rule 23); Enter in a field comes here too.
    if (pending || (user !== null && !touched)) return;
    if (name.trim() === '') {
      setFailures({ name: 'Enter a name.' });
      return;
    }
    if (level === 'custom' && permissions.length === 0) {
      setFailures({ permissions: 'Choose at least one permission.' });
      return;
    }
    const typedPassword = password.current?.value ?? '';
    if (user === null && how === 'password' && typedPassword === '') {
      setFailures({ password: 'Enter a first password.' });
      return;
    }
    const fields = {
      name: name.trim(),
      email: email.trim() === '' ? null : email.trim(),
    };
    const access = { level, ...(level === 'custom' ? { permissions: [...permissions] } : {}) };
    // A level picked here: every feature follows it but those picked after it (null clears a level
    // chosen before). Else only the levels picked here change.
    const picked = draft.features ?? {};
    const pickedFeatures: Record<string, FeatureLevel | null> =
      level === 'full'
        ? {}
        : featuresFromPreset && user !== null
          ? Object.fromEntries(features.map((feature) => [feature.id, picked[feature.id] ?? null]))
          : picked;
    const withFeatures = Object.keys(pickedFeatures).length > 0 ? { features: pickedFeatures } : {};
    const sent = edits.current;
    await act(async () => {
      if (user === null) {
        const request: NewUserRequest = {
          ...fields,
          ...access,
          ...(level === 'full' ? {} : { features: picked }),
          viewScope: level === 'full' ? ALL : viewScope,
          ...(level !== 'full' && mayEdit ? { editScope } : {}),
          ...(how === 'password' ? { password: typedPassword } : {}),
        };
        if (password.current) password.current.value = '';
        const created = await api.createUser(request);
        onChanged(created.user);
        if (created.invite) onInvite(created.invite, created.user.name, created.user.email);
        if (edits.current === sent) onClose();
        else onMade(created.user, unsentAfter(created.user));
      } else {
        let before = user;
        if (builtOn !== null) {
          // Somebody else may have changed the rights since the list was read: what was chosen here
          // was chosen for the ones shown, and would undo theirs unseen.
          attempt.current += 1;
          const mine = attempt.current;
          const now = (await api.listUsers()).find((each) => each.id === user.id);
          if (attempt.current !== mine || edits.current !== sent || !mounted.current) return;
          if (now !== undefined && !sameRights(now, builtOn)) {
            showRightsNow(now);
            return;
          }
          if (!agreed && now?.level === 'full' && level !== 'full') {
            setLowering(true);
            return;
          }
          before = now ?? user;
        }
        // An administrator has no cameras of their own: one who is lowered gets those shown here.
        const lowered = before.level === 'full' && level !== 'full';
        const couldEdit = heldBy(before.level, before.permissions).includes('editDeviceSettings');
        const request: UpdateUserRequest = {
          ...(draft.name === undefined || fields.name === user.name ? {} : { name: fields.name }),
          ...(draft.email === undefined || fields.email === user.email
            ? {}
            : { email: fields.email }),
          // Permissions are the custom level's: the server takes them with it.
          ...(draft.level === undefined && draft.permissions === undefined ? {} : access),
          ...(level !== 'full' && (lowered || draft.viewScope !== undefined) ? { viewScope } : {}),
          ...(level !== 'full' &&
          mayEdit &&
          (lowered || !couldEdit || draft.editScope !== undefined)
            ? { editScope }
            : {}),
          ...withFeatures,
        };
        // A space after the name is a change to look at, and none to send.
        const saved =
          Object.keys(request).length > 0 ? await api.updateUser(user.id, request) : null;
        if (saved !== null) onChanged(saved);
        if (saved === null || edits.current === sent) {
          onClose();
          return;
        }
        // Changed since it was sent: that stays here, built on what the server holds now.
        const unsent = unsentAfter(saved);
        setDraft(unsent);
        setBuiltOn(touchRights(unsent) ? saved : null);
      }
    });
  }

  const isNew = user === null;
  const invited = user?.status === 'invited';
  const disabled = user?.status === 'disabled';
  // Disable and Enable take each other's place: the focus that was on the one goes to the other.
  const stateLink = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    if (document.activeElement === document.body) stateLink.current?.focus();
  }, [disabled]);

  return (
    <>
      <SidePanel
        title={isNew ? 'Add user' : user.name}
        mode={modal ? 'modal' : 'docked'}
        dirty={touched}
        onClose={onClose}
        footer={
          <div className={styles.footer}>
            {/* eslint-disable-next-line bullseye/saving-fields -- What was changed since stays in the panel: unsentAfter. */}
            <Button variant="text" onClick={onClose} disabled={pending}>
              Cancel
            </Button>
            <Button
              variant="primary"
              onClick={() => void save()}
              disabled={!isNew && !touched}
              busy={pending}
            >
              {isNew ? (how === 'invite' ? 'Add and invite' : 'Add user') : 'Save'}
            </Button>
          </div>
        }
      >
        <form
          className={styles.form}
          aria-label={isNew ? 'New user' : `User ${user.name}`}
          onSubmit={(event) => {
            event.preventDefault();
            void save();
          }}
          noValidate
        >
          <TextInput
            label="Name"
            name="name"
            autoComplete="off"
            value={name}
            error={failures.name}
            onChange={(event) => {
              change({ name: event.target.value });
            }}
          />
          <TextInput
            label="E-mail (optional)"
            name="email"
            type="email"
            autoComplete="off"
            value={email}
            error={failures.email}
            onChange={(event) => {
              change({ email: event.target.value });
            }}
          />
          <div className={styles.group} role="group" aria-label="Level">
            <span className={styles.fieldLabel}>Level</span>
            <SegmentedControl
              label="Level"
              options={LEVELS}
              value={level}
              fill
              className={styles.touchSeg}
              onChange={chooseLevel}
            />
            <p className={styles.levelHelp}>{LEVEL_HELP[level]}</p>
          </div>
          {level === 'custom' && (
            <div className={styles.group}>
              <span className={styles.fieldLabel}>Permissions</span>
              <PermissionTree
                value={permissions}
                onChange={(next) => {
                  change({ permissions: next });
                }}
              />
              {failures.permissions && (
                <p role="alert" className={styles.danger}>
                  {failures.permissions}
                </p>
              )}
            </div>
          )}
          <FeaturesField
            features={features}
            level={level}
            value={featureLevels}
            onChange={(feature, next) => {
              change({ features: { ...draft.features, [feature]: next } });
            }}
          />
          {level !== 'full' && (
            <ScopeField
              // The field keeps its own All, All except or Only: another scope from the server starts it anew.
              key={`view-${level}-${String(dropped)}-${JSON.stringify(user?.viewScope)}`}
              label="Cameras they may watch"
              value={viewScope}
              onChange={(next) => {
                change({ viewScope: next });
              }}
              cameras={cameras}
              emptyOnlyNote="No camera is chosen, so they will see nothing."
            />
          )}
          {level !== 'full' && mayEdit && (
            <ScopeField
              key={`edit-${String(dropped)}-${JSON.stringify(user?.editScope)}`}
              label="Cameras they may change"
              value={editScope}
              onChange={(next) => {
                change({ editScope: next });
              }}
              cameras={cameras}
              emptyOnlyNote="No camera is chosen, so they can change none."
            />
          )}
          {isNew && (
            <div className={styles.group} role="group" aria-label="First sign-in">
              <span className={styles.fieldLabel}>First sign-in</span>
              <SavingFields busy={pending}>
                <SegmentedControl
                  label="First sign-in"
                  options={[
                    { value: 'invite', label: 'Send an invite' },
                    { value: 'password', label: 'Set a first password' },
                  ]}
                  value={how}
                  fill
                  className={styles.touchSeg}
                  onChange={setHow}
                />
                {how === 'invite' ? (
                  <p className={styles.levelHelp}>
                    You get a link to pass on. If the server can send e-mail and you gave an
                    address, it is sent too. The link works once, until the time shown after you add
                    them.
                  </p>
                ) : (
                  <>
                    <TextInput
                      ref={password}
                      label="First password"
                      name="first-password"
                      type="password"
                      autoComplete="new-password"
                      error={failures.password}
                    />
                    <p className={styles.levelHelp}>
                      They must change it the first time they sign in.
                    </p>
                  </>
                )}
              </SavingFields>
            </div>
          )}
          <ErrorAlert>{failures.general ?? null}</ErrorAlert>
          {!isNew && (
            <ActionLinks label="Actions" className={styles.actions}>
              {!user.isYou && (invited || user.status === 'active') && (
                <ConfirmAction
                  label={invited ? 'Resend invite' : 'Send reset link'}
                  title={invited ? 'Send a new invite' : 'Send an invite to reset the password'}
                  confirmLabel="Send invite"
                  onConfirm={() =>
                    act(async () => {
                      const invite = await api.reinviteUser(user.id);
                      onInvite(invite, user.name, user.email);
                    })
                  }
                >
                  {invited
                    ? 'The link they were sent stops working. A new link is made.'
                    : 'This works as a password reset. They are signed out everywhere, and cannot sign in until they choose a new password with the new link.'}
                </ConfirmAction>
              )}
              {!user.isYou && (
                <Button
                  variant="link"
                  aria-haspopup="dialog"
                  onClick={() => {
                    setSettingPassword(true);
                  }}
                >
                  Set password
                </Button>
              )}
              {disabled ? (
                <Button
                  ref={stateLink}
                  variant="link"
                  disabled={pending}
                  onClick={() => {
                    void setDisabled(user.id, false);
                  }}
                >
                  Enable
                </Button>
              ) : (
                <ConfirmAction
                  ref={stateLink}
                  label="Disable"
                  confirmLabel="Disable"
                  onConfirm={() => setDisabled(user.id, true)}
                >
                  {user.name} cannot sign in until you enable them again.
                  {madeTokens.paused !== null && ` ${madeTokens.paused}`}
                </ConfirmAction>
              )}
              {!user.isYou && (
                <ConfirmAction
                  label="Delete"
                  title={`Delete ${user.name}?`}
                  confirmLabel="Delete"
                  destructive
                  onConfirm={() =>
                    act(async () => {
                      await api.deleteUser(user.id);
                      onDeleted(user.id);
                      onClose();
                    })
                  }
                >
                  {user.name} is removed and can no longer sign in. This cannot be undone.
                  {madeTokens.ended !== null && ` ${madeTokens.ended}`}
                </ConfirmAction>
              )}
            </ActionLinks>
          )}
        </form>
      </SidePanel>
      {lowering && user && (
        <ConfirmDialog
          title={t('accessTokens.lowerTitle', { name: user.name })}
          confirmLabel={t('accessTokens.lowerSave')}
          destructive
          busy={pending}
          onCancel={() => {
            attempt.current += 1;
            setLowering(false);
          }}
          // A refusal may be about a field of the panel: the question goes, and the panel says it.
          onConfirm={() =>
            void save(true).finally(() => {
              setLowering(false);
            })
          }
        >
          {t('accessTokens.lowerBody', { name: user.name })}
          {madeTokens.ended !== null && ` ${madeTokens.ended}`}
        </ConfirmDialog>
      )}
      {settingPassword && user && (
        <SetPasswordDialog
          user={user}
          onClose={() => {
            setSettingPassword(false);
          }}
          onRefusedLate={onRefusedLate}
        />
      )}
    </>
  );
}
