import { expect, test } from '@playwright/test';
import { demoUser } from './helpers';

test('the skip link is the first tab stop and moves focus to the main content', async ({ page }) => {
  await page.goto('/');
  await page.keyboard.press('Tab');
  const skip = page.getByRole('link', { name: /skip to main content/i });
  await expect(skip).toBeFocused();
  await expect(skip).toBeVisible(); // visible when focused (WCAG 2.4.7)
  await page.keyboard.press('Enter');
  await expect(page.locator('main')).toBeFocused();
});

test('after navigating within the app, focus moves to the new page heading', async ({ page }) => {
  await page.goto('/');
  await page.getByRole('banner').getByRole('link', { name: 'Sign in', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeFocused();
});

test('a failed sign-in moves focus to the error summary', async ({ page }) => {
  await page.goto('/account/login');
  await page.getByLabel('Email address').fill(demoUser.email);
  await page.getByLabel('Password', { exact: true }).fill('wrong-password');
  await page.getByRole('button', { name: 'Sign in' }).click();
  const summary = page.getByRole('alert').filter({ hasText: 'There is a problem' });
  await expect(summary).toBeFocused();
  await expect(summary).toContainText(/invalid email or password/i);
});
