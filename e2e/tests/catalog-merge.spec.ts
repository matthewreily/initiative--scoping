import { test, expect, type Page, type TestInfo } from '@playwright/test';
import path from 'node:path';
import { uniqueName, isoDate } from './helpers';

async function fit(page: Page, name: string, testInfo: TestInfo, screenshot = false) {
  const bounds = await page.locator('main').evaluate(el => ({
    client: el.clientWidth, scroll: el.scrollWidth,
    document: document.documentElement.scrollWidth, viewport: innerWidth,
    scrollingTables: Array.from(el.querySelectorAll('table')).filter(t => t.scrollWidth > t.clientWidth).length
  }));
  console.log('CATALOG_MERGE_FIT', name, JSON.stringify(bounds));
  expect(bounds.scroll).toBeLessThanOrEqual(bounds.client);
  expect(bounds.document).toBeLessThanOrEqual(bounds.viewport);
  expect(bounds.scrollingTables).toBe(0);
  if (screenshot) await page.screenshot({
    path: process.env.CATALOG_MERGE_ARTIFACTS
      ? path.join(process.env.CATALOG_MERGE_ARTIFACTS, name + '-1024.png')
      : testInfo.outputPath(name + '-1024.png'),
    fullPage: true
  });
}

test('every catalog has a responsive merge picker with seeded class protections', async ({ page }, testInfo) => {
  await page.setViewportSize({ width: 1024, height: 900 });
  for (const catalog of ['Seniorities', 'ResourceTypes', 'ResourcingClasses', 'BusinessUnits',
    'Vendors', 'Disciplines', 'Platforms', 'Applications', 'Locations']) {
    await page.goto('/Admin/' + catalog);
    await page.getByRole('link', { name: 'Merge', exact: true }).click();
    await expect(page.getByRole('heading', { name: /^Merge / })).toBeVisible();
    await fit(page, catalog, testInfo);
    if (catalog === 'ResourcingClasses') {
      await expect(page.locator('[data-merge-source][value="1"]')).toBeDisabled();
      await expect(page.locator('[data-merge-source][value="2"]')).toBeDisabled();
    }
  }
});

test('merge preview resolves a rate conflict, keeps filtered sources, and deactivates rather than deletes', async ({ page }, testInfo) => {
  await page.setViewportSize({ width: 1024, height: 900 });
  const source = uniqueName('Merge source seniority with a descriptive career level');
  const target = uniqueName('Merge target seniority with a descriptive career level');
  const inactive = uniqueName('Merge inactive seniority');
  for (const name of [source, target, inactive]) {
    await page.goto('/Admin/Seniorities/Create');
    await page.getByLabel('Name', { exact: true }).fill(name);
    if (name === inactive) await page.getByLabel('Active', { exact: true }).uncheck();
    await page.getByRole('button', { name: 'Save', exact: true }).click();
    await expect(page).toHaveURL(/\/Admin\/Seniorities$/);
  }
  await page.goto('/Admin/RateCards/Create');
  await page.getByLabel('Name', { exact: true }).fill(uniqueName('Merge conflict rates'));
  await page.locator('#EffectiveStart').fill(isoDate(0));
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page).toHaveURL(/\/Admin\/RateCards\/Details\/\d+/);
  const card = page.url();
  for (const [seniority, rate] of [[source, '120'], [target, '220']]) {
    const form = page.locator('form[action*="AddEntry"]');
    await form.locator('[name="ResourceTypeId"]').selectOption({ index: 0 });
    await form.locator('[name="SeniorityId"]').selectOption({ label: seniority });
    await form.locator('[name="ResourcingClassId"]').selectOption({ label: 'Internal' });
    await form.locator('[name="Location"]').fill('Merge office');
    await form.locator('[name="HourlyRate"]').fill(rate);
    await form.getByRole('button', { name: 'Add entry', exact: true }).click();
    await expect(page).toHaveURL(card);
  }
  await page.goto('/Admin/CatalogMerge?catalog=Seniorities');
  await expect(page.locator('#merge-target option', { hasText: inactive })).toHaveCount(0);
  await page.getByLabel('Filter source values').fill(source);
  await page.getByLabel(source, { exact: true }).check();
  const sourceId = await page.getByLabel(source, { exact: true }).getAttribute('value');
  await expect(page.locator('#merge-target option[value="' + sourceId + '"]')).toBeDisabled();
  const targetId = (await page.getByLabel('Value to keep', { exact: true }).selectOption({ label: target }))[0];
  await expect(page.locator('[data-merge-source][value="' + targetId + '"]')).toBeDisabled();
  await fit(page, 'selection', testInfo, true);
  await page.getByLabel('Filter source values').fill('does-not-match-any-source');
  await page.getByRole('button', { name: 'Preview merge', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Preview merge: Seniority levels' })).toBeVisible();
  await expect(page.getByRole('radio', { name: /220\.00/ })).toBeChecked();
  await expect(page.locator('#merge-rate-repointed')).toHaveText('0');
  await page.getByRole('radio', { name: /120\.00/ }).check();
  await expect(page.locator('#merge-rate-repointed')).toHaveText('1');
  await fit(page, 'preview-rates', testInfo, true);
  await page.getByRole('button', { name: 'Confirm merge', exact: true }).click();
  await expect(page).toHaveURL(/\/Admin\/Seniorities$/);
  await expect(page.locator('tr', { hasText: source })).toContainText('Inactive');
  await expect(page.locator('tr', { hasText: target })).toContainText('Active');
  await page.goto(card);
  await expect(page.locator('#entries-form tbody tr')).toHaveCount(1);
  await expect(page.locator('#entries-form tbody tr')).toContainText(target);
  expect(Number(await page.locator('#entries-form input[name^="rates["]').inputValue())).toBe(120);
});

test('locations accept a new target and show live usage without horizontal scrolling', async ({ page }, testInfo) => {
  await page.setViewportSize({ width: 1024, height: 900 });
  await page.goto('/Admin/CatalogMerge?catalog=Locations');
  const source = await page.locator('[data-merge-location-source]').first().getAttribute('value');
  const target = uniqueName('New merge location');
  await page.getByLabel('Location to keep (existing or new)', { exact: true }).fill(target);
  await page.locator('[data-merge-location-source]').first().check();
  await page.getByRole('button', { name: 'Preview merge', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Preview merge: Locations' })).toBeVisible();
  await fit(page, 'preview-locations', testInfo, true);
  await page.getByRole('button', { name: 'Confirm merge', exact: true }).click();
  await expect(page).toHaveURL(/\/Admin\/Locations$/);
  await expect(page.getByRole('heading', { name: target, exact: true })).toBeVisible();
  await expect(page.getByRole('heading', { name: source!, exact: true })).toHaveCount(0);
  await fit(page, 'locations', testInfo, true);
});
