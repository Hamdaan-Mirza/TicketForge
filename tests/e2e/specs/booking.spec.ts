import { expect, test } from '@playwright/test';
import { availableSeats, demoUser, firstEventPath, signIn, waitForInteractive } from './helpers';

test('anonymous visitors are asked to sign in and come back to the event afterwards', async ({ page }) => {
  const eventPath = await firstEventPath(page);
  await page.goto(eventPath);
  await page.getByRole('link', { name: 'Sign in to hold seats' }).click();
  await page.getByLabel('Email address').fill(demoUser.email);
  await page.getByLabel('Password', { exact: true }).fill(demoUser.password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page).toHaveURL(new RegExp(`${eventPath}$`));
});

test('a seat can be chosen, held and bought using only the keyboard', async ({ page }) => {
  const eventPath = await firstEventPath(page);
  await signIn(page, demoUser, eventPath);
  await waitForInteractive(page);

  const seat = availableSeats(page).first();
  const label = (await seat.getAttribute('aria-label'))!;
  await seat.focus();
  await page.keyboard.press('Space');
  await expect(page.getByRole('button', { name: label, exact: true })).toHaveAttribute('aria-pressed', 'true');
  await expect(page.getByTestId('selection-summary')).toContainText('1 seat selected');

  await page.getByRole('button', { name: 'Hold selected seats' }).focus();
  await page.keyboard.press('Enter');
  const heldHeading = page.getByRole('heading', { name: 'Your seats are held' });
  await expect(heldHeading).toBeFocused(); // focus moves to the new content (WCAG 2.4.3)
  await expect(page.getByRole('timer')).toBeVisible();

  await page.getByRole('button', { name: 'Complete purchase' }).focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: 'Booking confirmed' })).toBeFocused();
  await expect(page.getByRole('table', { name: 'Tickets' })).toContainText(/TF-[0-9A-Z]{4}-[0-9A-Z]{4}-[0-9A-Z]{2}/);
});

test('best-available picks adjacent seats and a hold can be extended and released', async ({ page }) => {
  const eventPath = await firstEventPath(page);
  await signIn(page, demoUser, eventPath);
  await waitForInteractive(page);

  await page.getByLabel('Number of seats').selectOption('3');
  await page.getByRole('button', { name: 'Find and hold best seats' }).click();
  await expect(page.getByRole('heading', { name: 'Your seats are held' })).toBeVisible();
  await expect(page.getByRole('table', { name: 'Seats held for you' }).locator('tbody tr')).toHaveCount(3);

  await page.getByRole('button', { name: 'Extend hold' }).click();
  await expect(page.getByTestId('picker-status')).toContainText(/extended/i);

  await page.getByRole('button', { name: 'Release seats' }).click();
  await expect(page.getByRole('heading', { name: 'Your selection' })).toBeVisible();
  await expect(page.getByTestId('picker-status')).toContainText(/released/i);
});

test('seats bought by someone else turn unavailable live, without reloading', async ({ page, browser }) => {
  const eventPath = await firstEventPath(page);
  await signIn(page, demoUser, eventPath);
  await waitForInteractive(page);

  const watcher = await browser.newPage();
  await watcher.goto(eventPath);
  await watcher.waitForFunction(() => (window as unknown as { Blazor?: unknown }).Blazor !== undefined);

  const seat = availableSeats(page).first();
  const label = (await seat.getAttribute('aria-label'))!;
  await seat.click();
  await page.getByRole('button', { name: 'Hold selected seats' }).click();
  await expect(page.getByRole('heading', { name: 'Your seats are held' })).toBeVisible();

  await expect(watcher.getByRole('button', { name: `${label}, unavailable`, exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Release seats' }).click();
  await expect(watcher.getByRole('button', { name: label, exact: true })).toBeVisible();
  await watcher.close();
});
