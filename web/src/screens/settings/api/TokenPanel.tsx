import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../../api/context';
import type { AccessToken } from '../../../api/types';
import { ActionLinks } from '../../../components/ActionLinks';
import { Button } from '../../../components/Button';
import buttonStyles from '../../../components/Button.module.css';
import { Callout } from '../../../components/Callout';
import { ConfirmAction } from '../../../components/ConfirmDialog';
import { cx } from '../../../components/cx';
import { useSaveFailures } from '../../../components/saveFailure';
import { Groups } from '../../../components/Grouping';
import { KeyValueList, SidePanel } from '../../../components/SidePanel';
import { formatDate } from '../../../time/boxTime';
import { areaHref } from '../../areas';
import { describeError } from '../../errors';
import settingsStyles from '../settings.module.css';
import styles from './api.module.css';
import { ExtendDialog } from './ExtendDialog';
import { camerasWhole, dayWords, lastUsedWhole, rightsWhole, rightWords } from './tokenWords';

const REVOKE_FAILURE = 'revoke';

/** One token, whole: what it may do, until when, what it was last refused, and what can be done with it. */
export function TokenPanel({
  token,
  now,
  cameras,
  docks,
  onClose,
  onChanged,
  onReplace,
  onRevoked,
}: {
  token: AccessToken;
  now: number;
  /** The cameras' names, by id. */
  cameras: ReadonlyMap<string, string>;
  /** Beside the list; over it otherwise. */
  docks: boolean;
  onClose: () => void;
  onChanged: (token: AccessToken) => void;
  onReplace: () => void;
  onRevoked: (id: string) => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const failures = useSaveFailures();
  const [extending, setExtending] = useState(false);
  const link = cx(buttonStyles.button, buttonStyles.link, styles.link);

  return (
    <SidePanel title={token.name} mode={docks ? 'docked' : 'modal'} onClose={onClose}>
      <Groups>
        {!token.makerActive && (
          <Callout tone="warning">
            {t('accessTokens.makerDisabled', { name: token.createdBy })}{' '}
            <a href={`${areaHref('settings')}/users`} className={settingsStyles.link}>
              {t('accessTokens.users')}
            </a>
          </Callout>
        )}
        <div className={styles.withLinks}>
          <KeyValueList
            items={[
              { key: 'may', label: t('accessTokens.itMay'), value: rightsWhole(t, token.rights) },
              {
                key: 'cameras',
                label: t('accessTokens.cameras'),
                value: camerasWhole(t, token, cameras),
              },
              {
                key: 'expires',
                label: t('accessTokens.expires'),
                value: token.expires === null ? t('accessTokens.never') : formatDate(token.expires),
              },
              {
                key: 'used',
                label: t('accessTokens.lastUsed'),
                value: lastUsedWhole(t, token.lastUsed, now),
              },
              // Only when there is one: a line that says "none" makes a reader look for a fault.
              ...(token.refused === null
                ? []
                : [
                    {
                      key: 'refused',
                      label: t('accessTokens.refused'),
                      value: t('accessTokens.refusedWhen', {
                        right: rightWords(t, token.refused.right),
                        day: dayWords(t, token.refused.at, now),
                      }),
                      detail: t('accessTokens.refusedRepair'),
                    },
                  ]),
              {
                key: 'made',
                label: t('accessTokens.made'),
                value: t('accessTokens.madeBy', {
                  date: formatDate(token.created),
                  name: token.createdBy,
                }),
              },
            ]}
          />
          <ActionLinks label={token.name} className={styles.underRow}>
            {token.expires !== null && (
              <Button
                variant="link"
                className={styles.link}
                aria-haspopup="dialog"
                onClick={() => {
                  setExtending(true);
                }}
              >
                {t('accessTokens.extend')}
              </Button>
            )}
            <Button
              variant="link"
              className={styles.link}
              aria-haspopup="dialog"
              onClick={onReplace}
            >
              {t('accessTokens.replace')}
            </Button>
            <a
              className={link}
              href={`${areaHref('logs')}/audit?user=${encodeURIComponent(token.id)}`}
            >
              {t('accessTokens.activity')}
            </a>
            <ConfirmAction
              label={t('accessTokens.revoke')}
              title={t('accessTokens.revokeTitle', { name: token.name })}
              confirmLabel={t('accessTokens.revoke')}
              destructive
              className={styles.link}
              saveFailure={failures.of(REVOKE_FAILURE)}
              onConfirm={() =>
                api.revokeAccessToken(token.id).then(
                  () => {
                    onRevoked(token.id);
                  },
                  (error: unknown) => {
                    const said = describeError(error);
                    failures.fail(
                      REVOKE_FAILURE,
                      t('accessTokens.revoke'),
                      said.detail ?? said.title,
                    );
                  },
                )
              }
            >
              {t('accessTokens.revokeBody')}
            </ConfirmAction>
          </ActionLinks>
          {failures.announcer}
        </div>
      </Groups>
      {extending && (
        <ExtendDialog
          token={token}
          now={now}
          onClose={() => {
            setExtending(false);
          }}
          onExtended={(changed) => {
            setExtending(false);
            onChanged(changed);
          }}
        />
      )}
    </SidePanel>
  );
}
