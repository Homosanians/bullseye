import type { Ref } from 'react';
import { ErrorBlock } from '../components/ErrorBlock';
import type { ErrorMessage } from './errors';

/** An error's own message as a block: what failed, why, and what to try. */
export function Problem({
  id,
  message,
  ref,
}: {
  id?: string;
  message: ErrorMessage;
  /** For a step that moves the focus to the explanation. */
  ref?: Ref<HTMLDivElement>;
}) {
  return (
    <ErrorBlock
      id={id}
      ref={ref}
      title={message.title}
      detail={message.detail}
      hints={message.hints ?? []}
    />
  );
}
