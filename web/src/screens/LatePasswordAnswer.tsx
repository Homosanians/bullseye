import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import { Toast, ToastCorner, ToastRow } from '../components/Toast';
import type { LatePasswordAnswer } from './ChangePassword';

/** What a late answer says: what became of the password, and why or what to do. */
export function latePasswordWords(
  t: TFunction,
  answer: LatePasswordAnswer,
): { title: string; reason: string | null } {
  switch (answer.kind) {
    case 'changed':
      return { title: t('ownPassword.changed'), reason: null };
    case 'notChanged':
      return { title: t('ownPassword.notChanged'), reason: answer.reason };
    case 'unknown':
      return { title: t('ownPassword.unknown'), reason: t('ownPassword.unknownReason') };
  }
}

/**
 * The answer to a change of the signed-in user's own password that came after its dialog was closed.
 * It stands on whatever page they are on, and until they dismiss it: they believe it was cancelled,
 * and the next sign-in depends on it.
 */
export function LatePasswordToast({
  answer,
  onDismiss,
}: {
  answer: LatePasswordAnswer | null;
  onDismiss: () => void;
}) {
  const { t } = useTranslation('core');
  const words = answer === null ? null : latePasswordWords(t, answer);
  return (
    <ToastCorner>
      {words !== null && (
        <Toast title={words.title} onDismiss={onDismiss}>
          {words.reason !== null && <ToastRow whole>{words.reason}</ToastRow>}
        </Toast>
      )}
    </ToastCorner>
  );
}
