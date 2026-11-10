import { TriangleAlert } from 'lucide-react';
import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test } from 'vitest';
import { InfoTip } from './InfoTip';

/** The tip, open or closed: the node changes when it opens (it moves to a portal). */
function tip() {
  return screen.getByRole('tooltip', { hidden: true });
}

test('hovering and then clicking pins the tip; a second click closes it', async () => {
  const user = userEvent.setup();
  render(<InfoTip about="Days">Text.</InfoTip>);
  const button = screen.getByRole('button', { name: 'More about Days' });

  await user.hover(button);
  expect(tip()).toHaveAttribute('data-open');
  await user.click(button);
  expect(tip()).toHaveAttribute('data-open');
  // Pinned: it stays when the pointer leaves.
  await user.unhover(button);
  await new Promise((resolve) => setTimeout(resolve, 300));
  expect(tip()).toHaveAttribute('data-open');

  await user.click(button);
  expect(tip()).not.toHaveAttribute('data-open');
});

test('the focus opens the tip and Escape closes it without reaching the page around it', async () => {
  const user = userEvent.setup();
  let escapes = 0;
  render(
    // eslint-disable-next-line jsx-a11y/no-static-element-interactions
    <div
      onKeyDown={(event) => {
        if (event.key === 'Escape') escapes += 1;
      }}
    >
      <InfoTip about="Days">Text.</InfoTip>
    </div>,
  );
  await user.tab();
  expect(screen.getByRole('button', { name: 'More about Days' })).toHaveFocus();
  expect(tip()).toHaveAttribute('data-open');

  await user.keyboard('{Escape}');
  expect(tip()).not.toHaveAttribute('data-open');
  expect(escapes).toBe(0);
  // A second Escape, with the tip closed, is the page's.
  await user.keyboard('{Escape}');
  expect(escapes).toBe(1);
});

test('the tip is the button description, closed and open, and may hold several paragraphs', async () => {
  const user = userEvent.setup();
  render(
    <InfoTip about="Days">
      <p>First.</p>
      <p>Second.</p>
    </InfoTip>,
  );
  const button = screen.getByRole('button', { name: 'More about Days' });
  expect(button).toHaveAccessibleDescription('First. Second.');
  expect(tip().querySelectorAll('p')).toHaveLength(2);

  await user.hover(button);
  expect(button).toHaveAccessibleDescription('First. Second.');
  expect(screen.getByRole('tooltip')).toHaveTextContent('First.Second.');
});

test('closed, the tip stays beside its button; open, it is drawn at the top of the page, out of a narrow clipping panel', async () => {
  const user = userEvent.setup();
  render(
    <div data-testid="panel" style={{ width: 120, overflow: 'hidden', transform: 'scale(1)' }}>
      <InfoTip about="Days" placement="bottom" align="start">
        Text.
      </InfoTip>
    </div>,
  );
  const panel = screen.getByTestId('panel');
  expect(panel).toContainElement(tip());

  await user.hover(screen.getByRole('button', { name: 'More about Days' }));
  const open = tip();
  expect(open).toHaveAttribute('data-open');
  expect(panel).not.toContainElement(open);
  expect(document.body).toContainElement(open);
  // Placed against the screen, not its parent.
  expect(open.parentElement).toHaveStyle({ position: 'fixed' });
  // One tip at a time: the closed one is gone while it is open.
  expect(screen.getAllByRole('tooltip', { hidden: true })).toHaveLength(1);

  await user.unhover(screen.getByRole('button', { name: 'More about Days' }));
  await new Promise((resolve) => setTimeout(resolve, 300));
  expect(panel).toContainElement(tip());
  expect(tip()).not.toHaveAttribute('data-open');
});

test('Escape and a press elsewhere close a pinned tip; a press on the tip keeps it', async () => {
  const user = userEvent.setup();
  render(
    <>
      <InfoTip about="Days">Text.</InfoTip>
      <button type="button">Elsewhere</button>
    </>,
  );
  const button = screen.getByRole('button', { name: 'More about Days' });

  await user.hover(button);
  await user.click(button);
  await user.keyboard('{Escape}');
  expect(tip()).not.toHaveAttribute('data-open');

  await user.click(button);
  expect(tip()).toHaveAttribute('data-open');
  // A press on the open tip (to select its text) keeps it: it is in a portal, not outside.
  await user.pointer({ keys: '[MouseLeft]', target: tip() });
  expect(tip()).toHaveAttribute('data-open');

  await user.click(screen.getByRole('button', { name: 'Elsewhere' }));
  await new Promise((resolve) => setTimeout(resolve, 300));
  expect(tip()).not.toHaveAttribute('data-open');
});

test('a tap toggles the tip on a touch screen', async () => {
  const user = userEvent.setup();
  render(<InfoTip about="Days">Text.</InfoTip>);
  const button = screen.getByRole('button', { name: 'More about Days' });

  await user.pointer({ keys: '[TouchA]', target: button });
  expect(tip()).toHaveAttribute('data-open');
  act(() => {
    button.blur();
  });
  await user.pointer({ keys: '[TouchA]', target: button });
  expect(tip()).toHaveAttribute('data-open');
  await user.pointer({ keys: '[TouchA]', target: button });
  expect(tip()).not.toHaveAttribute('data-open');
});

test('a badge shows its glyph and words, or the glyph alone, under the button name given', () => {
  const { rerender } = render(
    <InfoTip about="x" buttonLabel="Alert on Gate" badge={{ icon: TriangleAlert, text: 'Alert' }}>
      Text.
    </InfoTip>,
  );
  expect(screen.getByRole('button', { name: 'Alert on Gate' })).toHaveTextContent('Alert');
  rerender(
    <InfoTip
      about="x"
      buttonLabel="Alert on Gate"
      badge={{ icon: TriangleAlert, text: 'Alert', compact: true }}
    >
      Text.
    </InfoTip>,
  );
  const compact = screen.getByRole('button', { name: 'Alert on Gate' });
  expect(compact).not.toHaveTextContent('Alert');
});

test('an area draws no mark: its button is named by buttonLabel and the tip is its description', async () => {
  const user = userEvent.setup();
  const { rerender } = render(
    <InfoTip area about="Package" buttonLabel="Package 0.71">
      A label this camera does not look for
    </InfoTip>,
  );
  const area = screen.getByRole('button', { name: 'Package 0.71' });
  expect(area).toBeEmptyDOMElement();
  expect(area.querySelector('svg')).toBeNull();
  expect(area).toHaveAccessibleDescription('A label this camera does not look for');
  await user.hover(area);
  expect(tip()).toHaveAttribute('data-open');

  // Without `area`, the (i) is still drawn.
  rerender(<InfoTip about="Package">A label this camera does not look for</InfoTip>);
  const mark = screen.getByRole('button', { name: 'More about Package' });
  expect(mark.querySelector('svg')).not.toBeNull();
});
