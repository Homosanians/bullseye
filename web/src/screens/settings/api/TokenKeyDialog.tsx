import { Ban, Check, Clock } from 'lucide-react';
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
import { SettingNote } from '../../../components/SettingRow';
import { Status } from '../../../components/Status';
import settingsStyles from '../settings.module.css';
import styles from './api.module.css';
import { CERTIFICATE_DOCS_URL } from './docs';
import { dayWords, rightWords } from './tokenWords';

const ASK_EVERY_MS = 2000;

/**
 * What became of the token since: whether it has been used, and what its program was refused last. Asked while the dialog is open
 * and until it was used; a program that was refused may still ask for what it may have.
 */
function useFirstUse(
  id: string,
  onSeen: (tokens: AccessToken[]) => void,
): { used: boolean; refused: AccessToken['refused'] } {
  const api = useApi();
  const [used, setUsed] = useState(false);
  const [refused, setRefused] = useState<AccessToken['refused']>(null);
  const report = useRef(onSeen);
  useEffect(() => {
    report.current = onSeen;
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
            const token = tokens.find((each) => each.id === id);
            if (token !== undefined && (token.lastUsed !== null || token.refused !== null)) {
              setRefused(token.refused);
              report.current(tokens);
            }
            if (token !== undefined && token.lastUsed !== null) setUsed(true);
            else wait();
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
  return { used, refused };
}

/**
 * The key, once. Closing the dialog drops the only copy there is: Bullseye keeps only what it needs to know the key again, so
 * nobody can be shown it a second time. So until it is safe, copied or in use, every way of closing asks first. The command to try it with names the key and does not hold it, for a command is
 * passed on and kept in a shell's history.
 */
export function TokenKeyDialog({
  created,
  address,
  now,
  safe,
  onCopied,
  onSeen,
  onClose,
}: {
  created: AccessTokenCreated;
  /** Where programs call. */
  address: string;
  now: number;
  /** Somebody has the key: it is on the clipboard, or its program has called. */
  safe: boolean;
  /** The key is on the clipboard; false when the command took its place there. */
  onCopied: (key: boolean) => void;
  /** The tokens as they were read when its program had called, let in or refused. */
  onSeen: (tokens: AccessToken[]) => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('core');
  const key = useRef<HTMLElement>(null);
  const line = useRef<HTMLElement>(null);
  const { used, refused } = useFirstUse(created.token.id, onSeen);
  const refusal =
    refused === null
      ? null
      : t('accessTokens.refusedWhen', {
          right: rightWords(t, refused.right),
          day: dayWords(t, refused.at, now),
        });
  const [asking, setAsking] = useState(false);
  // Answered: it must not stand there again when the key is off the clipboard later.
  if (asking && safe) setAsking(false);
  const close = () => {
    if (safe) onClose();
    else setAsking(true);
  };
  // A command, the same in every language. In Windows PowerShell plain `curl` is another program, which takes none of this.
  const command = `${/Windows/.test(navigator.userAgent) ? 'curl.exe' : 'curl'} -H "Authorization: Bearer TOKEN" ${address}/me`;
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
                onCopied={() => {
                  onCopied(true);
                }}
              />
            </div>
          </Group>
          <Group label={t('accessTokens.tryIt')}>
            <div className={styles.line}>
              <code ref={line} className={styles.code} translate="no">
                {command}
              </code>
              <CopyButton
                text={command}
                target={line}
                aria-label={t('accessTokens.copyCommand')}
                onCopied={() => {
                  onCopied(false);
                }}
              />
            </div>
            {address.startsWith('https:') && (
              <SettingNote>
                {t('accessTokens.certificate')}{' '}
                <a
                  className={settingsStyles.link}
                  href={CERTIFICATE_DOCS_URL}
                  target="_blank"
                  rel="noreferrer"
                >
                  {t('accessTokens.certificateHow')}
                </a>
              </SettingNote>
            )}
          </Group>
          <FactList label={t('accessTokens.firstUse')}>
            {refusal !== null && (
              <FactRow
                icon={Ban}
                tone="warning"
                mark={t('accessTokens.refused')}
                label={t('accessTokens.refused')}
                value={refusal}
              />
            )}
            {used ? (
              <FactRow
                icon={Check}
                tone="success"
                mark={t('accessTokens.worksMark')}
                label={t('accessTokens.works')}
                value={t('accessTokens.usedNow')}
              />
            ) : refusal !== null ? null : (
              <FactRow
                icon={Clock}
                tone="muted"
                mark={t('accessTokens.waitingMark')}
                label={t('accessTokens.waiting')}
                value=""
              />
            )}
          </FactList>
          {refusal !== null && <SettingNote>{t('accessTokens.refusedRepair')}</SettingNote>}
        </Groups>
        <Status className="sr-only">
          {used
            ? t('accessTokens.works')
            : refusal !== null
              ? `${t('accessTokens.refused')}: ${refusal}`
              : null}
        </Status>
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
