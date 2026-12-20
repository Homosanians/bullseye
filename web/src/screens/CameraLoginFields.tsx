import { useId, type ChangeEvent, type RefObject } from 'react';
import { TextInput } from '../components/TextInput';
import adoptStyles from './adopt.module.css';

/*
 * Free text typed for a machine, not prose and not a login for this site: the browser
 * must not correct it, capitalise it, or offer to save or fill it.
 */
export const MACHINE_TEXT = {
  spellCheck: false,
  autoCapitalize: 'none',
  autoCorrect: 'off',
} as const;

/** Said under a password field that was emptied: nothing keeps the password for another try. */
export function PasswordGone({ id }: { id: string }) {
  return (
    <p id={id} className={`${adoptStyles.wizardHint} ${adoptStyles.textSm}`}>
      The password is not kept. Type it again.
    </p>
  );
}

/** What the stream and login fields hold while typed. The password is never in it. */
export interface StreamLoginDraft {
  mainAddress: string;
  subAddress: string;
  username: string;
}

/** The fields the server can refuse, in the order the form shows them. */
export const STREAM_LOGIN_FIELDS = ['mainAddress', 'subAddress', 'username'] as const;
export type StreamLoginField = (typeof STREAM_LOGIN_FIELDS)[number];

export interface StreamLoginFieldsProps {
  value: StreamLoginDraft;
  onChange: (field: StreamLoginField, text: string) => void;
  /** The server's refusal at each field. */
  errors: Partial<Record<StreamLoginField, string>>;
  /** The inputs, for the form to move the focus to a refused one. */
  mainInput: RefObject<HTMLInputElement | null>;
  subInput: RefObject<HTMLInputElement | null>;
  userInput: RefObject<HTMLInputElement | null>;
  /**
   * The password lives in its input only: the form reads it through this when it sends, and
   * empties it after; it is never kept in state.
   */
  password: RefObject<HTMLInputElement | null>;
  /** True when the password field was emptied by a send: the form says so under it. */
  passwordGone: boolean;
  /** Typing a password again takes the "not kept" line away. */
  onPasswordInput: () => void;
  /** Called when an address field is left: the form takes a login typed into the link out of it. */
  onAddressDone?: (field: 'mainAddress' | 'subAddress') => void;
}

/**
 * A camera's stream addresses and login, as the wizard asks for a camera added by address and as
 * "Replace login" asks again: the addresses (a login typed into one is taken out by the form), the user name and the
 * password apart. The names and autocomplete values keep a password manager from filling in the
 * user's own login or saving the camera's as the login of this site.
 */
export function StreamLoginFields({
  value,
  onChange,
  errors,
  mainInput,
  subInput,
  userInput,
  password,
  passwordGone,
  onPasswordInput,
  onAddressDone,
}: StreamLoginFieldsProps) {
  const emptiedId = useId();
  const set = (field: StreamLoginField) => (event: ChangeEvent<HTMLInputElement>) => {
    onChange(field, event.target.value);
  };
  return (
    <>
      <TextInput
        ref={mainInput}
        label="Main stream address"
        name="camera-main-address"
        placeholder="rtsp://…"
        {...MACHINE_TEXT}
        autoComplete="off"
        value={value.mainAddress}
        error={errors.mainAddress}
        onChange={set('mainAddress')}
        onBlur={() => onAddressDone?.('mainAddress')}
      />
      <TextInput
        ref={subInput}
        label="Sub stream address (optional)"
        name="camera-sub-address"
        placeholder="rtsp://…"
        {...MACHINE_TEXT}
        autoComplete="off"
        value={value.subAddress}
        error={errors.subAddress}
        onChange={set('subAddress')}
        onBlur={() => onAddressDone?.('subAddress')}
      />
      <TextInput
        ref={userInput}
        label="Camera username (optional)"
        name="camera-user"
        {...MACHINE_TEXT}
        autoComplete="off"
        value={value.username}
        error={errors.username}
        onChange={set('username')}
      />
      <TextInput
        ref={password}
        label="Camera password (optional)"
        name="camera-password"
        type="password"
        {...MACHINE_TEXT}
        autoComplete="new-password"
        aria-describedby={passwordGone ? emptiedId : undefined}
        onChange={onPasswordInput}
      />
      {passwordGone && <PasswordGone id={emptiedId} />}
    </>
  );
}
