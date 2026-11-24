import { KeyRound } from 'lucide-react';
import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import type { ModeToken, ModeTokenCreated } from '../../api/types';
import { MODE_TOKEN_NAME_MAX } from '../../api/types';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { CellStack } from '../../components/CellStack';
import { ConfirmAction } from '../../components/ConfirmDialog';
import { CopyButton } from '../../components/CopyButton';
import { EmptyState } from '../../components/EmptyState';
import { Modal, ModalActions } from '../../components/Modal';
import { useSaveFailures } from '../../components/saveFailure';
import { SettingGroup } from '../../components/SettingRow';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { Table, type TableColumn } from '../../components/Table';
import { TextInput } from '../../components/TextInput';
import { formatClock, formatDate } from '../../time/boxTime';
import { describeError } from '../errors';
import styles from './settings.module.css';

const CREATE_FAILURE = 'modes.tokenCreate';
const revokeFailure = (id: string) => `modes.tokenRevoke.${id}`;

/** The body of a switch to Away that holds until it is switched again: what a presence automation sends. */
const SWITCH_BODY = JSON.stringify({ mode: 'away', hold: 'indefinite' });

/**
 * New token: the name the "Mode changed" log will name the token by, Home Assistant to start
 * with. Create is busy while Bullseye answers; a refused name is said under the field, any other
 * refusal on the button (README rule 23). On success the dialog closes and the secret is shown.
 */
function NewTokenDialog({
  onClose,
  onCreated,
}: {
  onClose: () => void;
  onCreated: (created: ModeTokenCreated) => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const failures = useSaveFailures();
  const [name, setName] = useState<string>(t('modes.tokenNameDefault'));
  const [nameError, setNameError] = useState<string | undefined>(undefined);
  const [creating, setCreating] = useState(false);

  const create = () => {
    if (creating) return;
    setCreating(true);
    setNameError(undefined);
    failures.succeed(CREATE_FAILURE);
    api.createModeToken(name.trim()).then(
      (created) => {
        setCreating(false);
        onCreated(created);
      },
      (error: unknown) => {
        setCreating(false);
        const atName =
          error instanceof ApiError
            ? error.problem.errors?.find((entry) => entry.path === 'name')
            : undefined;
        if (atName) {
          setNameError(atName.message);
          return;
        }
        const said = describeError(error);
        failures.fail(CREATE_FAILURE, t('modes.newToken'), said.detail ?? said.title);
      },
    );
  };

  return (
    <Modal title={t('modes.newToken')} onClose={onClose}>
      <form
        onSubmit={(event) => {
          event.preventDefault();
          create();
        }}
      >
        <TextInput
          label={t('modes.tokenName')}
          value={name}
          maxLength={MODE_TOKEN_NAME_MAX}
          error={nameError}
          onChange={(event) => {
            setName(event.target.value);
            setNameError(undefined);
          }}
        />
        <p className={styles.modeTokenHint}>{t('modes.tokenNameHint')}</p>
        <ModalActions>
          <Button onClick={onClose}>{t('modes.cancel')}</Button>
          <Button
            type="submit"
            variant="primary"
            busy={creating}
            disabled={name.trim().length === 0}
            saveFailure={failures.of(CREATE_FAILURE)}
          >
            {t('modes.create')}
          </Button>
        </ModalActions>
        {failures.announcer}
      </form>
    </Modal>
  );
}

/**
 * The secret, once. It is held in this dialog's state only: closing the dialog drops it, and
 * Bullseye keeps only its hash, so it cannot be shown again (a new token makes a new secret).
 */
export function TokenShownDialog({
  created,
  origin,
  onClose,
}: {
  created: ModeTokenCreated;
  origin: string;
  onClose: () => void;
}) {
  const { t } = useTranslation('core');
  const field = useRef<HTMLInputElement>(null);
  const api = `${origin}/api/v1`;
  // Addresses and methods, the same in every language.
  const calls = {
    read: `GET ${api}/modes`,
    switch: `PUT ${api}/modes/active`,
    back: `DELETE ${api}/modes/active`,
  };
  return (
    <Modal title={t('modes.tokenShownTitle', { name: created.token.name })} onClose={onClose}>
      <p>{t('modes.tokenShownOnce')}</p>
      <TextInput
        ref={field}
        label={t('modes.tokenField')}
        value={created.secret}
        readOnly
        className={styles.modeTokenSecret}
        onFocus={(event) => {
          event.target.select();
        }}
      />
      <div className={styles.modeTokenActions}>
        <CopyButton
          variant="primary"
          text={created.secret}
          target={field}
          aria-label={t('modes.copyToken')}
        />
      </div>
      <p>{t('modes.tokenCalls')}</p>
      <dl className={styles.modeTokenCalls}>
        <dt>{t('modes.callRead')}</dt>
        <dd>
          <code className={styles.modeTokenCall}>{calls.read}</code>
        </dd>
        <dt>{t('modes.callSwitch')}</dt>
        <dd>
          <code className={styles.modeTokenCall}>{calls.switch}</code>
          <code className={styles.modeTokenCall}>{SWITCH_BODY}</code>
        </dd>
        <dt>{t('modes.callBack')}</dt>
        <dd>
          <code className={styles.modeTokenCall}>{calls.back}</code>
        </dd>
      </dl>
      <p className={styles.modeTokenHint}>{t('modes.tokenHeader')}</p>
      <ModalActions>
        <Button block onClick={onClose}>
          {t('modes.done')}
        </Button>
      </ModalActions>
    </Modal>
  );
}

/**
 * Settings › Modes, "Switch from Home Assistant" (spec 2026-11-23, card 4; modes plan Task 6): the
 * admins' mode tokens, a `Table` of Name (with when it was made) and Last used, each with Revoke (asks first), and
 * New token. A token may only read the mode and switch it; its secret is shown once, at creation.
 */
export function ModeTokensCard({ origin = window.location.origin }: { origin?: string }) {
  const { t } = useTranslation('core');
  const api = useApi();
  const failures = useSaveFailures();
  const [tokens, setTokens] = useState<ModeToken[] | null>(null);
  const [failed, setFailed] = useState(false);
  const [creating, setCreating] = useState(false);
  const [shown, setShown] = useState<ModeTokenCreated | null>(null);
  const title = t('modes.tokensTitle');

  /** Reads the tokens; their answer lands only while this read is the current one. */
  const read = useCallback(
    (current: () => boolean) => {
      api.listModeTokens().then(
        (listed) => {
          if (current()) setTokens(listed);
        },
        () => {
          if (current()) setFailed(true);
        },
      );
    },
    [api],
  );

  useEffect(() => {
    let live = true;
    read(() => live);
    return () => {
      live = false;
    };
  }, [read]);

  const load = () => {
    setFailed(false);
    read(() => true);
  };

  const columns: TableColumn<ModeToken>[] = [
    {
      key: 'name',
      header: t('modes.tokenName'),
      render: (token) => (
        <CellStack
          whole
          wholeDetail
          value={token.name}
          detail={t('modes.tokenMadeOn', {
            date: formatDate(token.created),
            name: token.createdBy,
          })}
        />
      ),
    },
    {
      key: 'used',
      header: t('modes.tokenLastUsed'),
      render: (token) =>
        token.lastUsed === null ? (
          t('modes.tokenNeverUsed')
        ) : (
          <CellStack value={formatDate(token.lastUsed)} detail={formatClock(token.lastUsed)} />
        ),
    },
    {
      key: 'revoke',
      header: t('modes.revoke'),
      hideHeader: true,
      width: 72,
      render: (token) => (
        <ConfirmAction
          label={t('modes.revoke')}
          title={t('modes.revokeTitle', { name: token.name })}
          confirmLabel={t('modes.revoke')}
          destructive
          saveFailure={failures.of(revokeFailure(token.id))}
          onConfirm={() =>
            api.revokeModeToken(token.id).then(
              () => {
                failures.succeed(revokeFailure(token.id));
                setTokens((all) => all?.filter((each) => each.id !== token.id) ?? null);
              },
              (error: unknown) => {
                const said = describeError(error);
                failures.fail(
                  revokeFailure(token.id),
                  t('modes.revoke'),
                  said.detail ?? said.title,
                );
              },
            )
          }
        >
          {t('modes.revokeBody', { name: token.name })}
        </ConfirmAction>
      ),
    },
  ];

  return (
    <SettingGroup
      title={title}
      info={t('modes.tokensInfo')}
      footer={
        tokens !== null && (
          <>
            <Button
              variant="secondary"
              aria-haspopup="dialog"
              onClick={() => {
                setCreating(true);
              }}
            >
              {t('modes.newToken')}
            </Button>
            {failures.announcer}
          </>
        )
      }
    >
      {failed ? (
        <Callout
          tone="danger"
          action={
            <Button variant="link" onClick={load}>
              {t('modes.tryAgain')}
            </Button>
          }
        >
          {t('modes.tokensUnread')}
        </Callout>
      ) : tokens === null ? (
        <SkeletonGroup label={title}>
          <Skeleton shape="line" width="60%" />
        </SkeletonGroup>
      ) : tokens.length === 0 ? (
        <EmptyState icon={KeyRound} detail={t('modes.tokensNoneDetail')}>
          {t('modes.tokensNone')}
        </EmptyState>
      ) : (
        <Table label={title} columns={columns} rows={tokens} rowKey={(token) => token.id} />
      )}
      {creating && (
        <NewTokenDialog
          onClose={() => {
            setCreating(false);
          }}
          onCreated={(created) => {
            setCreating(false);
            setTokens((all) => [...(all ?? []), created.token]);
            setShown(created);
          }}
        />
      )}
      {shown !== null && (
        <TokenShownDialog
          created={shown}
          origin={origin}
          onClose={() => {
            setShown(null);
          }}
        />
      )}
    </SettingGroup>
  );
}
