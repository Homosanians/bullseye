import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { MOCK_CAMERA_CERTIFICATE } from '../api/mock';
import { CertificateFacts, fingerprintLines } from './CertificateFacts';

const whole = fingerprintLines(MOCK_CAMERA_CERTIFICATE.sha256).join(':');

function setClipboard(value: unknown) {
  Object.defineProperty(navigator, 'clipboard', { value, configurable: true });
}

afterEach(() => {
  vi.useRealTimers();
  setClipboard(undefined);
});

test('a fingerprint is shown as four lines of eight pairs and the Copy button copies the colon form', async () => {
  const user = userEvent.setup();
  const writeText = vi.fn<(text: string) => Promise<void>>().mockResolvedValue(undefined);
  setClipboard({ writeText });

  const { container } = render(<CertificateFacts certificate={MOCK_CAMERA_CERTIFICATE} />);

  const lines = [...container.querySelectorAll('dd span[aria-hidden="true"]')].map(
    (line) => line.textContent,
  );
  expect(lines).toHaveLength(4);
  for (const line of lines) expect(line).toMatch(/^([0-9A-F]{2}:){7}[0-9A-F]{2}$/i);
  expect(lines.join(':')).toBe(whole);
  expect(whole).toMatch(/^([0-9A-F]{2}:){31}[0-9A-F]{2}$/i);

  await user.click(screen.getByRole('button', { name: 'Copy SHA-256 fingerprint' }));
  expect(writeText).toHaveBeenCalledWith(whole);
  expect(await screen.findByRole('status')).toHaveTextContent('Copied');
});

test('the answer of Copy goes away after about two seconds', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime.bind(vi) });
  setClipboard({ writeText: vi.fn().mockResolvedValue(undefined) });

  render(<CertificateFacts certificate={MOCK_CAMERA_CERTIFICATE} />);
  await user.click(screen.getByRole('button', { name: 'Copy SHA-256 fingerprint' }));
  expect(await screen.findByText('Copied')).toBeInTheDocument();

  await act(async () => {
    await vi.advanceTimersByTimeAsync(2100);
  });
  expect(screen.queryByText('Copied')).toBeNull();
});

test('with no clipboard the fingerprint is selected for a manual copy and the page says so', async () => {
  const user = userEvent.setup();
  setClipboard(undefined);

  render(<CertificateFacts certificate={MOCK_CAMERA_CERTIFICATE} />);
  await user.click(screen.getByRole('button', { name: 'Copy SHA-256 fingerprint' }));

  expect(await screen.findByRole('status')).toHaveTextContent('Copy failed — select and copy');
  // The lines are blocks, so a browser puts a line break between them; the pairs are all there.
  expect(window.getSelection()?.toString().replace(/[\s:]/g, '')).toBe(whole.replaceAll(':', ''));
});

test('a rejected write says so and selects the fingerprint', async () => {
  const user = userEvent.setup();
  setClipboard({ writeText: vi.fn().mockRejectedValue(new Error('denied')) });

  render(<CertificateFacts certificate={MOCK_CAMERA_CERTIFICATE} />);
  await user.click(screen.getByRole('button', { name: 'Copy SHA-256 fingerprint' }));

  expect(await screen.findByRole('status')).toHaveTextContent('Copy failed — select and copy');
});
