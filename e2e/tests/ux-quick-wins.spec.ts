import { test, expect } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';
import { createInitiative, uniqueName } from './helpers';

test('page-size links expose the current choice and People status dots are named images', async ({ page }) => {
  await createInitiative(page, uniqueName('Paging semantics'));
  for (const url of ['/Admin/People', '/Portfolio', '/Audit']) {
    await page.goto(url);
    const sizes = page.getByRole('group', { name: 'Rows per page' });
    await expect(sizes.locator('a[aria-current="true"]')).toHaveCount(1);
    await expect(sizes.locator('[aria-pressed]')).toHaveCount(0);
    await sizes.getByRole('link', { name: '50', exact: true }).click();
    await expect(page.getByRole('group', { name: 'Rows per page' }).locator('[aria-current="true"]')).toHaveText('50');
  }
  await page.goto('/Admin/People');
  expect(await page.locator('.status-dot').count()).toBeGreaterThan(0);
  for (const dot of await page.locator('.status-dot').all()) {
    await expect(dot).toHaveRole('img');
    await expect(dot).toHaveAccessibleName(/Active|Inactive/);
  }
});

for (const theme of ['light', 'dark']) {
  test('shared actions and green metrics have AA contrast in ' + theme + ' mode', async ({ page }) => {
    await page.goto('/');
    await page.evaluate(theme => {
      document.documentElement.setAttribute('data-bs-theme', theme);
      const probe = document.createElement('section');
      probe.id = 'contrast-probes';
      for (const kind of ['primary', 'secondary', 'success', 'danger', 'warning', 'info']) {
        const button = document.createElement('button');
        button.className = 'btn btn-outline-' + kind;
        button.textContent = kind;
        probe.append(button);
      }
      const secondary = document.createElement('button');
      secondary.className = 'btn btn-secondary';
      secondary.textContent = 'Secondary';
      const metric = document.createElement('span');
      metric.className = 'text-success';
      metric.textContent = 'Favorable variance';
      probe.append(secondary, metric);
      document.body.prepend(probe);
    }, theme);
    for (const state of ['normal', 'hover', 'focus', 'active']) {
      for (const button of await page.locator('#contrast-probes button').all()) {
        if (state === 'hover') await button.hover();
        if (state === 'focus') { await page.mouse.move(0, 0); await button.focus(); }
        if (state === 'active') await button.evaluate(el => el.classList.add('active'));
        const results = await new AxeBuilder({ page }).include('#contrast-probes').withRules(['color-contrast']).analyze();
        expect(results.violations, theme + ' actions ' + state).toEqual([]);
      }
    }
  });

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
