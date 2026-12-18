import AxeBuilder from '@axe-core/playwright';
import { expect, type Page } from '@playwright/test';

export const demoUser = { email: 'demo@ticketforge.local', password: 'Demo123!' };
export const adminUser = { email: 'admin@ticketforge.local', password: 'Admin123!' };

/** WCAG 2.0, 2.1 and 2.2 level A and AA rules. */
const wcagTags = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'];

export async function expectNoAxeViolations(page: Page): Promise<void> {
  const results = await new AxeBuilder({ page }).withTags(wcagTags).analyze();
  const summary = results.violations.map(v => ({
    id: v.id,
    impact: v.impact,
    help: v.help,
    targets: v.nodes.map(n => n.target.join(' ')).slice(0, 5),
  }));
  expect(summary, 'axe-core WCAG A/AA violations').toEqual([]);
}

/** Waits until the Blazor Server circuit is connected, so interactive components respond to input. */
export async function waitForInteractive(page: Page): Promise<void> {
  await page.waitForFunction(() => (window as unknown as { Blazor?: unknown }).Blazor !== undefined);
  // Seat buttons are rendered disabled during prerendering and enabled once the circuit is interactive.
  // (The "Hold selected seats" button can't be used for this: it is aria-disabled until a seat is chosen.)
  await expect(page.locator('#best-quantity')).toBeEnabled({ timeout: 15_000 });
}

export async function signIn(page: Page, user: { email: string; password: string }, returnUrl = '/'): Promise<void> {
  await page.goto(`/account/login?returnUrl=${encodeURIComponent(returnUrl)}`);
  await page.getByLabel('Email address').fill(user.email);
  await page.getByLabel('Password', { exact: true }).fill(user.password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
}

export async function firstEventPath(page: Page): Promise<string> {
  await page.goto('/');
  const href = await page.locator('.event-card__title a').first().getAttribute('href');
  expect(href).toBeTruthy();
  return `/${href!.replace(/^\//, '')}`;
}

/** Seat buttons that are free to select (no "unavailable"/"held for you" suffix in their accessible name). */
export function availableSeats(page: Page) {
  return page.locator('button.seat.seat--available');
}
