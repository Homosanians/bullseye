import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from './Button';
import { Modal, ModalActions } from './Modal';
import { useSaveFailures } from './saveFailure';
import { Select } from './Select';
import { TextInput } from './TextInput';
import styles from './AddToListDialog.module.css';
import { SavingFields } from './SavingFields';

const NEW_LIST = '\u0000new';

/** A list it may go on, by id and name. */
export interface ListChoice {
  id: string;
  name: string;
}

export interface AddToListDialogProps {
  /** What goes on the list, in words: a plate's text, a person's name. */
  subject: string;
  /** The lists there are; the first is chosen, else a new one. */
  lists: readonly ListChoice[];
  /**
   * Makes the new list by its name and gives it back. Once made it is one of the dialog's lists and
   * chosen, so a second try after a refused Add puts the subject on it, never making another. A
   * refused name is thrown as `ListNameRefused` and said under its field; any other refusal as an
   * Error, its message marked on Add.
   */
  onCreateList: (name: string) => Promise<ListChoice>;
  /**
   * Puts the subject on the list. The dialog stays open, its Add busy, until it settles; a refusal
   * is thrown as an Error and its message marked on Add.
   */
  onAdd: (listId: string) => Promise<void>;
  onClose: () => void;
}

/** A refusal of the new list's name, said under its field. */
export class ListNameRefused extends Error {}

/**
 * "Add to list" from anything a module reads (a plate, later a face): the lists there
 * are, or a new one by name, in one short dialog. Add is busy while the box answers and the dialog
 * closes on success; a refusal of the name is said under it, any other marked on Add (README rule
 * 23), never a line of its own. Shared by the modules
 * with lists, so each draws the same.
 */
export function AddToListDialog({
  subject,
  lists,
  onCreateList,
  onAdd,
  onClose,
}: AddToListDialogProps) {
  const { t } = useTranslation('core');
  const [made, setMade] = useState<readonly ListChoice[]>([]);
  const shown = [...lists, ...made.filter((one) => !lists.some((list) => list.id === one.id))];
  const [choice, setChoice] = useState(() => lists[0]?.id ?? NEW_LIST);
  const [name, setName] = useState('');
  const [nameError, setNameError] = useState<string | null>(null);
  const failures = useSaveFailures();
  const [busy, setBusy] = useState(false);
  const making = choice === NEW_LIST;

  async function add() {
    if (busy) return;
    if (making && name.trim() === '') {
      setNameError(t('addToList.nameIt'));
      return;
    }
    setNameError(null);
    failures.succeed('add');
    setBusy(true);
    let listId = choice;
    try {
      if (making) {
        const list = await onCreateList(name.trim());
        // Kept and chosen from here on: a refused Add must not make a second list on the next try.
        setMade((was) => [...was, list]);
        setChoice(list.id);
        listId = list.id;
      }
      await onAdd(listId);
    } catch (refused) {
      setBusy(false);
      const reason = refused instanceof Error ? refused.message : String(refused);
      if (refused instanceof ListNameRefused) setNameError(reason);
      else failures.fail('add', t('addToList.add'), reason);
    }
  }

  return (
    <Modal title={t('addToList.title', { subject })} onClose={onClose} compact>
      <form
        className={styles.form}
        aria-label={t('addToList.title', { subject })}
        onSubmit={(event) => {
          event.preventDefault();
          void add();
        }}
      >
        <SavingFields busy={busy}>
          <Select
            label={t('addToList.list')}
            options={[
              ...shown.map((list) => ({ value: list.id, label: list.name })),
              { value: NEW_LIST, label: t('addToList.newList') },
            ]}
            value={choice}
            onChange={(event) => {
              setChoice(event.target.value);
              failures.succeed('add');
            }}
          />
          {making && (
            <TextInput
              label={t('addToList.newName')}
              value={name}
              maxLength={64}
              error={nameError ?? undefined}
              onChange={(event) => {
                setName(event.target.value);
              }}
            />
          )}
        </SavingFields>
        {failures.announcer}
        <ModalActions>
          <Button block onClick={onClose}>
            {t('addToList.cancel')}
          </Button>
          <Button
            block
            variant="primary"
            type="submit"
            busy={busy}
            saveFailure={failures.of('add')}
          >
            {t('addToList.add')}
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}
