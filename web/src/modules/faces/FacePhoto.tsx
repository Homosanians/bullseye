import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { FacePhotoCheck } from '../../api/types';
import { Button } from '../../components/Button';
import { Modal, ModalActions } from '../../components/Modal';
import { useSaveFailures } from '../../components/saveFailure';
import { SavingFields } from '../../components/SavingFields';
import { fieldRefusal, reasonOf } from './parts';
import { photoPixels } from './photoPixels';
import pageStyles from './facesPage.module.css';
import styles from './faces.module.css';

/**
 * Picks a photo and shows the face Bullseye found in it before anything is saved: Choose a
 * photo (a `Button` over a hidden file input) is busy while the browser decodes the photo and
 * Bullseye reads its pixels; then the face is shown as the square crop that would be kept, with
 * Choose another photo. A photo Bullseye refuses (no face, two faces, a face too small or blurred)
 * says why under the button, as a refused field does, and nothing is held. Only the pixels go to
 * Bullseye, never the file or its metadata.
 */
export function FacePhotoPicker({
  checked,
  onChecked,
}: {
  checked: FacePhotoCheck | null;
  onChecked: (check: FacePhotoCheck | null) => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const input = useRef<HTMLInputElement>(null);
  const [busy, setBusy] = useState(false);
  const [refusal, setRefusal] = useState<string | null>(null);

  async function read(file: File) {
    setBusy(true);
    setRefusal(null);
    onChecked(null);
    try {
      onChecked(await api.checkFacePhoto(await photoPixels(file)));
    } catch (refused) {
      setRefusal(fieldRefusal(refused, 'photo') ?? reasonOf(refused));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className={styles.photo}>
      <input
        ref={input}
        type="file"
        accept="image/*"
        hidden
        onChange={(event) => {
          const file = event.target.files?.[0];
          event.target.value = '';
          if (file) void read(file);
        }}
      />
      {checked !== null && (
        <img className={pageStyles.photoFace} src={checked.crop} alt={t('faces.photoFace')} />
      )}
      <span className={styles.photoSide}>
        <Button busy={busy} onClick={() => input.current?.click()}>
          {checked === null ? t('faces.choosePhoto') : t('faces.otherPhoto')}
        </Button>
        {refusal !== null ? (
          <span className={pageStyles.photoRefused} role="alert">
            {refusal}
          </span>
        ) : (
          <span className={styles.meta}>{t('faces.photoHint')}</span>
        )}
      </span>
    </div>
  );
}

/**
 * Upload a photo on a person's card: a compact dialog with the photo picker, then Save,
 * disabled until a face is shown, busy on itself, which adds that face to the person's samples
 * (the 20-sample cap applies) and closes the dialog; a refusal is marked on Save.
 */
export function FacePhotoDialog({
  person,
  onDone,
  onClose,
}: {
  person: { id: string; name: string };
  onDone: () => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [checked, setChecked] = useState<FacePhotoCheck | null>(null);
  const [busy, setBusy] = useState(false);
  const failures = useSaveFailures();
  const title = t('faces.uploadPhotoOf', { name: person.name });

  async function save() {
    if (busy || checked === null) return;
    failures.succeed('save');
    setBusy(true);
    try {
      await api.enrolFacePhoto({ token: checked.token, identityId: person.id });
      onDone();
    } catch (refused) {
      setBusy(false);
      failures.fail('save', t('faces.save'), fieldRefusal(refused, 'photo') ?? reasonOf(refused));
    }
  }

  return (
    <Modal title={title} onClose={onClose} compact>
      <form
        className={styles.form}
        aria-label={title}
        onSubmit={(event) => {
          event.preventDefault();
          void save();
        }}
      >
        <SavingFields busy={busy}>
          <FacePhotoPicker checked={checked} onChecked={setChecked} />
        </SavingFields>
        {failures.announcer}
        <ModalActions>
          <Button block onClick={onClose}>
            {t('faces.cancel')}
          </Button>
          <Button
            block
            variant="primary"
            type="submit"
            disabled={checked === null}
            busy={busy}
            saveFailure={failures.of('save')}
          >
            {t('faces.save')}
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}
