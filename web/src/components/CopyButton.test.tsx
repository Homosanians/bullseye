import { act, fireEvent, render, screen } from '@testing-library/react';
import { useRef } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { CONFIRMATION_MS } from './Button';
import { CopyButton } from './CopyButton';
import { NameChip } from './NameChip';

function setClipboard(value: unknown) {
  Object.defineProperty(navigator, 'clipboard', { value, configurable: true });
}

function setExecCommand(value: unknown) {
  Object.defineProperty(document, 'execCommand', { value, configurable: true, writable: true });
}

afterEach(() => {
  vi.useRealTimers();
  setClipboard(undefined);
  setExecCommand(undefined);
});

function LinkCopy() {
  const field = useRef<HTMLInputElement>(null);
  return (
    <>
      <input ref={field} aria-label="Link" readOnly value="https://192.0.2.10/#/invite/x" />
      <CopyButton text="https://192.0.2.10/#/invite/x" target={field} aria-label="Copy link" />
    </>
  );
}

/** The face that shows: the one neither transparent nor hidden. */
function shownFace(button: HTMLElement): string {
  const cell = button.querySelector('[class*="copyFaces"]');
  const faces = Array.from(cell?.children ?? []) as HTMLElement[];
  return faces
    .filter((face) => !/copyRestHidden|copyHidden/.test(face.className))
    .map((face) => face.textContent)
    .join('');
}

async function press(button: HTMLElement) {
  await act(async () => {
    fireEvent.click(button);
    await Promise.resolve();
  });
}

test('copies, shows a check and "Copied" in the button and says it, then comes back', async () => {
  vi.useFakeTimers();
  const writeText = vi.fn<(text: string) => Promise<void>>().mockResolvedValue(undefined);
  setClipboard({ writeText });
  render(<LinkCopy />);
  const button = screen.getByRole('button', { name: 'Copy link' });
  expect(shownFace(button)).toBe('Copy');

  await press(button);
  expect(writeText).toHaveBeenCalledWith('https://192.0.2.10/#/invite/x');
  expect(shownFace(button)).toBe('Copied');
  expect(button.querySelector('svg')).not.toBeNull();
  expect(screen.getByRole('status')).toHaveTextContent('Copied');
  // The name stays the same while the face changes.
  expect(button).toHaveAccessibleName('Copy link');

  await act(async () => {
    await vi.advanceTimersByTimeAsync(CONFIRMATION_MS - 100);
  });
  expect(shownFace(button)).toBe('Copied');
  await act(async () => {
    await vi.advanceTimersByTimeAsync(200);
  });
  expect(shownFace(button)).toBe('Copy');
  expect(screen.getByRole('status')).toHaveTextContent('');
});

test('both faces share one cell, so the button keeps its width', () => {
  render(<LinkCopy />);
  const button = screen.getByRole('button', { name: 'Copy link' });
  const cell = button.firstElementChild as HTMLElement;
  expect(cell.className).toMatch(/copyFaces/);
  // The rest face and the "Copied" face are both drawn at rest; only one is visible.
  expect(cell.children).toHaveLength(2);
  expect(cell.textContent).toBe('CopyCopied');
});

test('with no clipboard it selects the field and copies through the browser', async () => {
  setClipboard(undefined);
  const exec = vi.fn(() => true);
  setExecCommand(exec);
  render(<LinkCopy />);
  const button = screen.getByRole('button', { name: 'Copy link' });

  await press(button);
  expect(exec).toHaveBeenCalledWith('copy');
  expect(screen.getByRole('textbox', { name: 'Link' })).toHaveFocus();
  expect(shownFace(button)).toBe('Copied');
});

test('when the browser will not copy either, the field stays selected and the button says "Select and copy"', async () => {
  setClipboard({ writeText: vi.fn().mockRejectedValue(new Error('denied')) });
  setExecCommand(vi.fn(() => false));
  render(<LinkCopy />);
  const button = screen.getByRole('button', { name: 'Copy link' });

  await press(button);
  const field = screen.getByRole<HTMLInputElement>('textbox', { name: 'Link' });
  expect(field).toHaveFocus();
  expect(field.selectionEnd).toBe(field.value.length);
  expect(shownFace(button)).toBe('Select and copy');
  expect(screen.getByRole('status')).toHaveTextContent('Select and copy');
});

test('the live region is mounted empty, before anything is copied', () => {
  render(<LinkCopy />);
  expect(screen.getByRole('status')).toBeEmptyDOMElement();
});

test('an icon button turns its icon into a check, with the same name', async () => {
  setClipboard({ writeText: vi.fn().mockResolvedValue(undefined) });
  render(<CopyButton icon variant="text" text="AB:CD" aria-label="Copy fingerprint" />);
  const button = screen.getByRole('button', { name: 'Copy fingerprint' });
  expect(button).toHaveAttribute('title', 'Copy');

  await press(button);
  expect(button.textContent).toBe('');
  expect(button.querySelector('[class*="copyShown"] svg')).not.toBeNull();
  expect(screen.getByRole('status')).toHaveTextContent('Copied');
});

test('a name chip copies the name and keeps it as its name, so its sentence reads whole', async () => {
  vi.useFakeTimers();
  const writeText = vi.fn<(text: string) => Promise<void>>().mockResolvedValue(undefined);
  setClipboard({ writeText });
  render(
    <h2>
      Set a password for <NameChip name="Ann Lee" />
    </h2>,
  );
  expect(screen.getByRole('heading')).toHaveAccessibleName('Set a password for Ann Lee');
  const chip = screen.getByRole('button', { name: 'Ann Lee' });
  expect(chip.className).toMatch(/nameChip/);
  expect(chip).toHaveAttribute('title', 'Copy');

  await press(chip);
  expect(writeText).toHaveBeenCalledWith('Ann Lee');
  expect(shownFace(chip)).toBe('Copied');
  expect(chip).toHaveAccessibleName('Ann Lee');
  expect(screen.getByRole('status')).toHaveTextContent('Copied');

  await act(async () => {
    await vi.advanceTimersByTimeAsync(CONFIRMATION_MS + 100);
  });
  expect(shownFace(chip)).toBe('Ann Lee');
});

test('a name chip with no clipboard selects the name', async () => {
  setClipboard(undefined);
  setExecCommand(vi.fn(() => false));
  render(
    <p>
      Pass this link on to <NameChip name="Ann Lee" />.
    </p>,
  );
  await press(screen.getByRole('button', { name: 'Ann Lee' }));
  expect(window.getSelection()?.toString()).toBe('Ann Lee');
  expect(screen.getByRole('status')).toHaveTextContent('Select and copy');
});
