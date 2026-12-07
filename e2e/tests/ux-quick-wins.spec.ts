import { test, expect } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';

for (const theme of ['light', 'dark']) {
  test('Help has AA contrast in every state in ' + theme + ' mode', async ({ page }) => {
    await page.setViewportSize({ width: 1024, height: 900 });
    await page.goto('/');
    await page.evaluate(theme => document.documentElement.setAttribute('data-bs-theme', theme), theme);
    const help = page.getByRole('button', { name: 'Help', exact: true });
    for (const state of ['normal', 'hover', 'focus', 'expanded']) {
      if (state === 'hover') await help.hover();
      if (state === 'focus') { await page.mouse.move(0, 0); await help.focus(); }
      if (state === 'expanded') await help.click();
      const results = await new AxeBuilder({ page }).include('#help-menu').withRules(['color-contrast']).analyze();
      expect(results.violations, theme + ' Help ' + state).toEqual([]);
    }
  });
}

test('sizing lines keep row-specific names after adding and removing lines', async ({ page }) => {
  await page.goto('/Admin/Sizing');
  await page.locator('a[href*="EditTemplate"]').first().click();
  const rows = page.locator('#lines tbody tr');
  const count = await rows.count();
  for (let i = 1; i <= count; i++) {
    await expect(page.getByRole('combobox', { name: 'Resource type for line ' + i, exact: true })).toBeVisible();
    await expect(page.getByRole('combobox', { name: 'Seniority for line ' + i, exact: true })).toBeVisible();
    await expect(page.getByRole('spinbutton', { name: 'Percent for line ' + i, exact: true })).toBeVisible();
  }
  await page.getByRole('button', { name: 'Add line', exact: true }).click();
  await expect(page.getByRole('textbox', { name: 'Phase for line ' + (count + 1), exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Remove line 1', exact: true }).click();
  await expect(rows).toHaveCount(count);
  await expect(page.getByRole('textbox', { name: 'Phase for line ' + count, exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Remove line ' + (count + 1), exact: true })).toHaveCount(0);
});

test('rate card controls identify the entry and CSV upload', async ({ page }) => {
  await page.goto('/Admin/RateCards');
  await page.locator('a[href*="/RateCards/Details/"]').first().click();
  await expect(page.getByLabel('Rate card CSV file', { exact: true })).toBeVisible();
  await expect(page.getByLabel('Resourcing class', { exact: true })).toBeVisible();
  const rates = page.locator('input[name^="rates["]');
  expect(await rates.count()).toBeGreaterThan(0);
  for (const rate of await rates.all()) await expect(rate).toHaveAttribute('aria-label', /Hourly rate for .+, entry \d+$/);
});
