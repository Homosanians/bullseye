import { useState } from 'react';
import { Checkbox } from '../components/Checkbox';
import { ConfirmAction } from '../components/ConfirmDialog';
import { RadioGroup } from '../components/Radio';
import { DoDont } from './DoDont';

type Choice = 'keep' | 'delete';

const CHOICES: readonly { value: Choice; label: string }[] = [
  { value: 'keep', label: 'Keep footage until space needs it' },
  { value: 'delete', label: 'Delete its footage too' },
];

function AskingRemove() {
  const [choice, setChoice] = useState<Choice>('keep');
  return (
    <ConfirmAction
      label="Remove camera"
      title="Remove Dune?"
      confirmLabel="Remove camera"
      destructive
      onConfirm={() => new Promise<void>((resolve) => window.setTimeout(resolve, 1200))}
    >
      <div style={{ display: 'grid', gap: 'var(--space-3)' }}>
        <p>Dune stops recording and leaves the list.</p>
        <RadioGroup label="Its footage" options={CHOICES} value={choice} onChange={setChoice} />
        <p>
          {choice === 'keep'
            ? 'Its footage is kept, and goes first when space is needed.'
            : 'Its recordings and event footage are deleted, but what open cases hold. This cannot be undone.'}
        </p>
      </div>
    </ConfirmAction>
  );
}

function CheckboxRemove() {
  return (
    <ConfirmAction
      label="Remove camera"
      title="Remove Dune?"
      confirmLabel="Remove camera"
      destructive
      onConfirm={() => new Promise<void>((resolve) => window.setTimeout(resolve, 1200))}
    >
      <Checkbox label="Also delete footage" defaultChecked />
    </ConfirmAction>
  );
}

/** patterns/devices.md, Remove camera asks about its footage. */
export function RemoveCameraFootageSpecimen() {
  return (
    <DoDont
      good={{
        example: <AskingRemove />,
        why: 'two stacked choices named "Its footage", keeping chosen and focused each time; deleting says it cannot be undone and that open cases keep theirs.',
      }}
      bad={{
        example: <CheckboxRemove />,
        why: 'a ticked "Also delete footage" box that one Enter confirms, with no word of what goes or what stays.',
      }}
    />
  );
}
