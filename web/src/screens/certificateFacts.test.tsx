import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { MOCK_CAMERA_CERTIFICATE } from '../api/mock';
import { CertificateFacts, fingerprintLines } from './CertificateFacts';

test('a fingerprint is shown as four lines of eight pairs and the Copy button copies the colon form', async () => {
  const user = userEvent.setup();
  const writeText = vi.fn<(text: string) => Promise<void>>().mockResolvedValue(undefined);
  Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });

  const { container } = render(<CertificateFacts certificate={MOCK_CAMERA_CERTIFICATE} />);

  const lines = [...container.querySelectorAll('dd span[aria-hidden="true"]')].map(
    (line) => line.textContent,
  );
  expect(lines).toHaveLength(4);
  for (const line of lines) expect(line).toMatch(/^([0-9A-F]{2}:){7}[0-9A-F]{2}$/i);

  const whole = fingerprintLines(MOCK_CAMERA_CERTIFICATE.sha256).join(':');
  expect(lines.join(':')).toBe(whole);
  expect(whole).toMatch(/^([0-9A-F]{2}:){31}[0-9A-F]{2}$/i);

  await user.click(screen.getByRole('button', { name: 'Copy SHA-256 fingerprint' }));
  expect(writeText).toHaveBeenCalledWith(whole);
});
