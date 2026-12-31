import { Check, Clock } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../../api/context';
import type { AccessToken, AccessTokenCreated } from '../../../api/types';
import { Button } from '../../../components/Button';
import { ConfirmDialog } from '../../../components/ConfirmDialog';
import { CopyButton } from '../../../components/CopyButton';
import { FactList, FactRow } from '../../../components/FactRow';
import { Group, Groups } from '../../../components/Grouping';
import { Modal, ModalActions } from '../../../components/Modal';
import { Status } from '../../../components/Status';
import styles from './api.module.css';

const ASK_EVERY_MS = 2000;

/** Whether the token has been used, asked while the dialog is open and until it was. */
function useFirstUse(id: string, onUsed: (tokens: AccessToken[]) => void): boolean {
  const api = useApi();
  const [used, setUsed] = useState(false);
  const report = useRef(onUsed);
  useEffect(() => {
    report.current = onUsed;
  });
  useEffect(() => {
    if (used) return;
    let timer: ReturnType<typeof setTimeout>;
    let open = true;
    // Each question waits for the last one's answer, so that a slow server is not asked twice at once; one that fails is no
    // answer, and the next is asked all the same.
    const wait = () => {
      timer = setTimeout(() => {
        api.listAccessTokens().then(
          (tokens) => {
            if (!open) return;
            if (tokens.some((token) => token.id === id && token.lastUsed !== null)) {
              setUsed(true);
              report.current(tokens);
            } else wait();
          },
          () => {
            if (open) wait();
          },
        );
      }, ASK_EVERY_MS);
    };
    wait();
    return () => {
      open = false;
      clearTimeout(timer);
    };
  }, [api, id, used]);
  return used;
}

/**
 * The key, once. Closing the dialog drops the only copy there is: Bullseye keeps only what it needs to know the key again, so
 * nobody can be shown it a second time. So until it is safe, copied or in use, every way of closing asks first. The command to try it with names the key and does not hold it, for a command is
 * passed on and kept in a shell's history.
 */
export function TokenKeyDialog({
  created,
  address,
  safe,
  onCopied,
  onUsed,
  onClose,
}: {
  created: AccessTokenCreated;
  /** Where programs call. */
  address: string;
  /** Somebody has the key: it was copied, or its program has called. */
  safe: boolean;
  onCopied: () => void;
  /** The tokens as they were read when it was first used. */
  onUsed: (tokens: AccessToken[]) => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('core');
  const key = useRef<HTMLElement>(null);
  const line = useRef<HTMLElement>(null);
  const used = useFirstUse(created.token.id, onUsed);
  const [asking, setAsking] = useState(false);
  const close = () => {
    if (safe) onClose();
    else setAsking(true);
  };
  // A command, the same in every language.
  const command = `curl -H "Authorization: Bearer TOKEN" ${address}/me`;
  return (
    <>
      <Modal title={t('accessTokens.keyTitle', { name: created.token.name })} onClose={close}>
        <Groups>
          <Group>
            <p className={styles.lead}>{t('accessTokens.keyOnce')}</p>
            <code ref={key} className={styles.key} translate="no">
              {created.key}
            </code>
            <div>
              <CopyButton
                variant="primary"
                text={created.key}
                target={key}
                aria-label={t('accessTokens.copyKey')}
                onCopied={onCopied}
              />
            </div>
          </Group>
          <Group label={t('accessTokens.tryIt')}>
            <div className={styles.line}>
              <code ref={line} className={styles.code} translate="no">
                {command}
              </code>
              <CopyButton text={command} target={line} aria-label={t('accessTokens.copyCommand')} />
            </div>
          </Group>
          <FactList label={t('accessTokens.firstUse')}>
            {used ? (
              <FactRow
                icon={Check}
                tone="success"
                mark={t('accessTokens.worksMark')}
                label={t('accessTokens.works')}
                value={t('accessTokens.usedNow')}
              />
            ) : (
              <FactRow
                icon={Clock}
                tone="muted"
                mark={t('accessTokens.waitingMark')}
                label={t('accessTokens.waiting')}
                value=""
              />
            )}
          </FactList>
        </Groups>
        <Status className="sr-only">{used ? t('accessTokens.works') : null}</Status>
        <ModalActions>
          <Button block onClick={close}>
            {t('accessTokens.done')}
          </Button>
        </ModalActions>
      </Modal>
      {asking && !safe && (
        <ConfirmDialog
          title={t('accessTokens.closeTitle')}
          cancelLabel={t('accessTokens.keepOpen')}
          confirmLabel={t('accessTokens.closeAnyway')}
          destructive
          onCancel={() => {
            setAsking(false);
          }}
          onConfirm={onClose}
        >
          {t('accessTokens.onlyOnce')}
        </ConfirmDialog>
      )}
    </>
  );
}
