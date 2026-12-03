import { test, expect, type Page } from '@playwright/test';
import { uniqueName } from './helpers';

async function createPerson(page: Page, name: string) {
  await page.goto('/Admin/People/Create');
  await page.locator('#DisplayName').fill(name);
  await page.locator('#ResourceTypeId').selectOption({ index: 1 });
  await page.locator('#BusinessUnitId').selectOption({ index: 1 });
  await page.locator('#ResourcingClassId').selectOption({ label: 'Internal' });
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page).toHaveURL(/\/Admin\/People(\?|$)/);
}

test('active pod coverage filters combine with search and roster fits at 1024px', async ({ page }) => {
  await page.setViewportSize({ width: 1024, height: 900 });
  const key = uniqueName('Coverage');
  const names = ['No pod', 'Inactive only', 'Under', 'Exactly full', 'Over'].map(label => `${key} ${label}`);
  for (const name of names) await createPerson(page, name);
  for (const [index, active, members] of [
    [0, false, [[1, 100]]],
    [1, true, [[2, 37.5], [3, 50], [4, 60]]],
    [2, true, [[3, 50], [4, 50]]]
  ] as const) {
    await page.goto('/Admin/Pods/Create');
    await page.locator('#Name').fill(`${key} pod ${index}`);
    await page.locator('#BusinessUnitId').selectOption({ index: 1 });
    await page.locator('#IsActive').setChecked(active);
    for (const [person, percent] of members) {
      const row = page.locator('[data-filter-name]', { hasText: names[person] });
      await row.getByRole('checkbox').check();
      await row.getByRole('spinbutton').fill(String(percent));
    }
    await page.getByRole('button', { name: 'Save', exact: true }).click();
    await expect(page).toHaveURL(/\/Admin\/Pods(\?|$)/);
  }
  await page.goto('/Admin/People');
  await page.getByRole('textbox', { name: 'Search people', exact: true }).fill(key);
  const coverage = page.getByLabel('Pod coverage', { exact: true });
  const rows = page.locator('.people-table tbody tr');
  for (const [value, expected] of [['all', [0, 1, 2, 3, 4]], ['none', [0, 1]], ['under', [0, 1, 2]], ['over', [4]]] as const) {
    await coverage.selectOption(value);
    await page.getByRole('button', { name: 'Search', exact: true }).click();
    await expect(coverage).toHaveValue(value);
    await expect(page.getByRole('textbox', { name: 'Search people', exact: true })).toHaveValue(key);
    await expect(page.locator('[data-people-count]')).toContainText(`${expected.length} matching people`);
    await expect(rows).toHaveCount(expected.length);
    for (const index of expected) {
      const row = rows.filter({ hasText: names[index] });
      await expect(row).toBeVisible();
      await expect(row).toContainText(['0%', '0%', '37.5%', '100%', '110%'][index]);
    }
    if (value === 'all') {
      const fit = await page.locator('main > .row > .col-lg-10').evaluate(el => ({
        clientWidth: el.clientWidth, scrollWidth: el.scrollWidth,
        documentWidth: document.documentElement.scrollWidth, viewport: window.innerWidth
      }));
      console.log('PEOPLE_POD_COVERAGE_FIT 1024', JSON.stringify(fit));
      expect(fit.scrollWidth).toBeLessThanOrEqual(fit.clientWidth);
      expect(fit.documentWidth).toBeLessThanOrEqual(fit.viewport);
    }
  }
  await page.getByRole('group', { name: 'Rows per page' }).getByRole('link', { name: '25', exact: true }).click();
  await expect(page).toHaveURL(/podCoverage=over/);
  await expect(coverage).toHaveValue('over');
  await expect(rows).toHaveCount(1);
  await page.reload();
  await expect(coverage).toHaveValue('over');
  await expect(rows.filter({ hasText: names[4] })).toBeVisible();
  await page.getByRole('textbox', { name: 'Search people', exact: true }).fill('no-match-' + key);
  await page.getByRole('button', { name: 'Search', exact: true }).click();
  await expect(page.locator('[data-people-count]')).toContainText('0 matching people');
  await expect(page.getByText('No people match the selected filters.')).toBeVisible();
});
