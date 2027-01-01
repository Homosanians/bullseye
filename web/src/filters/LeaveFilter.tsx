import { useTranslation } from 'react-i18next';
import { Button } from '../components/Button';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { Modal, ModalActions } from '../components/Modal';
import { useOpeningPress } from '../components/openingPress';
import styles from './filters.module.css';

/**
 * "Leave the filter?": another page was asked for while the filter has changes. Save and continue is
 * its main button where the changes can be saved, so that nothing a person made is lost on the way;
 * where they cannot, it is the plain question. Keep editing is first and takes the focus.
 */
export function LeaveFilter({
  words,
  saving,
  onSave,
  onDiscard,
  onStay,
}: {
  /** Where the way leads, and what becomes of the changes. */
  words: string;
  saving: boolean;
  /** Saves, then goes on; null where the changes cannot be saved. */
  onSave: (() => void) | null;
  onDiscard: () => void;
  onStay: () => void;
}) {
  const { t } = useTranslation('core');
  const isOpeningPress = useOpeningPress();
  if (onSave === null) {
    return (
      <ConfirmDialog
        title={t('filters.leave.title')}
        confirmLabel={t('filters.leave.discard')}
        cancelLabel={t('filters.leave.stay')}
        destructive
        onCancel={onStay}
        onConfirm={onDiscard}
      >
        {words}
      </ConfirmDialog>
    );
  }
  return (
    <Modal title={t('filters.leave.title')} onClose={onStay} compact>
      <p className={styles.leaveWords}>{words}</p>
      <ModalActions>
        <Button block onClick={onStay}>
          {t('filters.leave.stay')}
        </Button>
        <Button
          block
          disabled={saving}
          onClick={(event) => {
            if (!isOpeningPress(event)) onDiscard();
          }}
        >
          {t('filters.leave.discard')}
        </Button>
        <Button
          variant="primary"
          block
          busy={saving}
          onClick={(event) => {
            if (!isOpeningPress(event)) onSave();
          }}
        >
          {t('filters.leave.save')}
        </Button>
      </ModalActions>
    </Modal>
  );
}
