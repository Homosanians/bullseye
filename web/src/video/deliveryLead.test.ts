import { expect, test } from 'vitest';
import { DeliveryLead, LEAD_WINDOW_MS } from './deliveryLead';

test('nothing known yet means nothing behind', () => {
  expect(new DeliveryLead().behind(5, 10_000)).toBe(0);
});

test('frames that come in as they are made are never behind', () => {
  const lead = new DeliveryLead();
  for (let ms = 1000; ms <= 3000; ms += 40) lead.note(ms / 1000 - 0.1, ms);
  expect(lead.behind(2.9, 3000)).toBeCloseTo(0, 5);
});

test('the end of a burst after a gap is current, and a gap that is not made up for is behind', () => {
  const lead = new DeliveryLead();
  for (let ms = 1000; ms <= 2000; ms += 40) lead.note(ms / 1000 - 0.1, ms);
  // Four seconds of nothing, then four seconds of frames at once: the newest is current.
  lead.note(2.0 - 0.1 + 4, 6000);
  expect(lead.behind(5.9, 6000)).toBeCloseTo(0, 5);
  // Frames that came in three seconds late stay three seconds behind.
  const late = new DeliveryLead();
  for (let ms = 1000; ms <= 2000; ms += 40) late.note(ms / 1000 - 0.1, ms);
  late.note(2.0 - 0.1 + 1, 6000);
  expect(late.behind(2.9, 6000)).toBeCloseTo(3, 5);
});

test('a shift of time zero moves what was noted, so that a prompt delivery after it is still not behind', () => {
  const lead = new DeliveryLead();
  for (let ms = 1000; ms <= 2000; ms += 40) lead.note(ms / 1000 - 0.1, ms);
  lead.rebase(3);
  // Frames that are 3 s later on the stream's own time, and as prompt as before.
  lead.note(2.0 - 0.1 + 0.04 - 3, 2040);
  expect(lead.behind(2.0 - 0.1 + 0.04 - 3, 2040)).toBeCloseTo(0, 5);
});

test('a good delivery is forgotten after the window', () => {
  const lead = new DeliveryLead();
  lead.note(0.9, 1000);
  lead.note(0.9 + 1, 1000 + LEAD_WINDOW_MS + 1000);
  // Only the later sample is left: that is the best the connection did lately.
  expect(lead.behind(1.9, 1000 + LEAD_WINDOW_MS + 1000)).toBeCloseTo(0, 5);
});
