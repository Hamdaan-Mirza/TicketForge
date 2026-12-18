import { expect, test } from '@playwright/test';
import { adminUser, demoUser, expectNoAxeViolations, firstEventPath, signIn, waitForInteractive } from './helpers';

test.describe('anonymous pages have no WCAG A/AA violations', () => {
  for (const path of ['/', '/?q=jazz', '/?q=no-such-event', '/account/login', '/account/register', '/no/such/page']) {
    test(path, async ({ page }) => {
      await page.goto(path);
      await expect(page.locator('h1')).toBeVisible();
      await expectNoAxeViolations(page);
    });
  }

  test('event details', async ({ page }) => {
    await page.goto(await firstEventPath(page));
    await expect(page.getByRole('region', { name: 'Seat map' })).toBeVisible();
    await expectNoAxeViolations(page);
  });
});

test.describe('signed-in pages have no WCAG A/AA violations', () => {
  test('event details with a selection, a hold and the order confirmation', async ({ page }) => {
    const eventPath = await firstEventPath(page);
    await signIn(page, demoUser, eventPath);
    await waitForInteractive(page);

    await page.locator('button.seat.seat--available').first().click();
    await expect(page.getByTestId('selection-summary')).toContainText('1 seat selected');
    await expectNoAxeViolations(page);

    await page.getByRole('button', { name: 'Hold selected seats' }).click();
    await expect(page.getByRole('heading', { name: 'Your seats are held' })).toBeVisible();
    await expectNoAxeViolations(page);

    await page.getByRole('button', { name: 'Complete purchase' }).click();
    await expect(page.getByRole('heading', { level: 1, name: 'Booking confirmed' })).toBeVisible();
    await expectNoAxeViolations(page);

    await page.goto('/orders');
    await expect(page.locator('h1')).toBeVisible();
    await expectNoAxeViolations(page);
  });

  test('admin create event form, empty and with validation errors', async ({ page }) => {
    await signIn(page, adminUser, '/admin/events/new');
    await expect(page.getByRole('heading', { level: 1, name: 'Create an event' })).toBeVisible();
    await expectNoAxeViolations(page);

    await page.getByRole('button', { name: /create event/i }).click();
    await expect(page.locator('[aria-invalid="true"]').first()).toBeVisible();
    await expectNoAxeViolations(page);
  });
});

test('content reflows at 320 CSS pixels without horizontal scrolling (WCAG 1.4.10)', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 640 });
  for (const path of ['/', await firstEventPath(page), '/account/login']) {
    await page.goto(path);
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
    expect(overflow, `${path} overflows horizontally`).toBeLessThanOrEqual(0);
  }
});
