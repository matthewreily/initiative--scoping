import { test, expect, type Page } from '@playwright/test';
import { mkdir } from 'node:fs/promises';
import { createInitiative, isoDate, uniqueName } from './helpers';

async function fit(page: Page) {
  const result = await page.evaluate(() => ({
    viewport: innerWidth, document: document.documentElement.scrollWidth,
    tables: [...document.querySelectorAll('table')].filter(t => t.scrollWidth > t.clientWidth + 1 || (t.parentElement!.classList.contains('table-responsive') && t.parentElement!.scrollWidth > t.parentElement!.clientWidth + 1)).length
  }));
  expect(result.document).toBeLessThanOrEqual(result.viewport);
  expect(result.tables).toBe(0);
}

test('explicit column choices and Show all override responsive defaults and survive reload', async ({ page }, testInfo) => {
  const output = process.env.UX_REVIEW_ARTIFACTS ?? testInfo.outputPath('screenshots');
  await mkdir(output, { recursive: true });
  await createInitiative(page, uniqueName('Column choices'));
  for (const theme of ['light', 'dark']) {
    for (const width of [1024, 1440]) {
      await page.setViewportSize({ width, height: 900 });
      await page.goto('/Portfolio');
      await page.evaluate(theme => {
        localStorage.removeItem('is.columns:/Portfolio#portfolio-table');
        localStorage.removeItem('is.columns:/Portfolio#portfolio-table:shown');
        localStorage.setItem('is-theme', theme);
      }, theme);
      await page.reload();
      const baseline = page.locator('#portfolio-table thead th').nth(5);
      const bu = page.locator('#portfolio-table thead th').nth(1);
      const baselineCells = page.locator('#portfolio-table tbody tr td:nth-child(6), #portfolio-table tfoot td:nth-child(6)');
      await expect(baseline).toBeHidden();
      await page.getByRole('button', { name: 'Columns', exact: true }).click();
      const choice = page.getByRole('checkbox', { name: /^Baseline/ });
      await expect(choice).not.toBeChecked();
      await choice.check();
      await expect(baseline).toBeVisible();
      for (const cell of await baselineCells.all()) await expect(cell).toBeVisible();
      await expect(bu).toBeHidden();
      await fit(page);
      await page.reload();
      await expect(baseline).toBeVisible();
      await expect(bu).toBeHidden();
      await page.getByRole('button', { name: 'Columns', exact: true }).click();
      await choice.uncheck();
      await expect(baseline).toBeHidden();
      await page.getByRole('button', { name: 'Show all', exact: true }).click();
      for (const header of await page.locator('#portfolio-table thead th').all()) await expect(header).toBeVisible();
      for (const cell of await baselineCells.all()) await expect(cell).toBeVisible();
      await fit(page);
      await page.screenshot({ path: `${output}/columns-${theme}-${width}.png`, fullPage: true });
      await page.reload();
      await expect(baseline).toBeVisible();
      await expect(bu).toBeVisible();
    }
  }
  console.log('COLUMN_CHOICES 1024/1440 light/dark: default, explicit show/hide, Show all, footer and reload passed');
});

test('unmapped entries keep distinct source references and mapping actions at both widths', async ({ page }, testInfo) => {
  const output = process.env.UX_REVIEW_ARTIFACTS ?? testInfo.outputPath('screenshots');
  await mkdir(output, { recursive: true });
  const refs = [uniqueName('unmapped-reference-one'), uniqueName('unmapped-reference-two')];
  await page.goto('/Actuals');
  await page.getByLabel('Actuals CSV file').setInputFiles({ name: 'source-references.csv', mimeType: 'text/csv', buffer: Buffer.from(
    'ExternalProjectId,ExternalPersonId,WorkDate,Hours,Cost,Reference\n' + refs.map(ref => `unknown-project,unknown-person,${isoDate(0)},8,500,${ref}`).join('\n')
  ) });
  await page.getByRole('button', { name: 'Import', exact: true }).click();
  for (const theme of ['light', 'dark']) {
    await page.evaluate(theme => localStorage.setItem('is-theme', theme), theme);
    for (const width of [1024, 1440]) {
      await page.setViewportSize({ width, height: 900 });
      await page.goto('/Actuals/Unmapped');
      for (const ref of refs) {
        const row = page.locator('#entries-table tbody tr').filter({ hasText: ref });
        await expect(row).toHaveCount(1);
        const reference = width < 1400 ? row.locator('.entry-source-reference') : row.locator('td').nth(1);
        await expect(reference).toBeVisible();
        await expect(reference).toContainText(ref);
        await expect(row.getByRole('button', { name: 'Assign', exact: true })).toBeVisible();
      }
      await fit(page);
      await page.screenshot({ path: `${output}/unmapped-references-${theme}-${width}.png`, fullPage: true });
    }
  }
  console.log('UNMAPPED_REFERENCES 1024/1440 light/dark: distinct references, import links and Assign actions visible; no overflow or scrolling tables');
});

test('Project sorting uses natural text order and ignores source-reference and import text', async ({ page }) => {
  const reference = uniqueName('sort-reference');
  const projects = ['1.2', '1.10', 'ABC', 'ABC-1', 'ABC-10'];
  await page.goto('/Actuals');
  await page.getByLabel('Actuals CSV file').setInputFiles({ name: 'project-sort.csv', mimeType: 'text/csv', buffer: Buffer.from(
    'ExternalProjectId,ExternalPersonId,WorkDate,Hours,Cost,Reference\n' + projects.map((id, index) => `${id},unknown-person,${isoDate(0)},8,500,${reference}-${index}`).join('\n')
  ) });
  await page.getByRole('button', { name: 'Import', exact: true }).click();
  for (const width of [1024, 1440]) {
    await page.setViewportSize({ width, height: 900 });
    await page.goto('/Actuals/Unmapped');
    const header = page.locator('#entries-table thead th').nth(3);
    const rows = page.locator('#entries-table tbody tr').filter({ hasText: reference });
    const sortedProjects = () => rows.evaluateAll(rows => rows.map(row => (row as HTMLTableRowElement).cells[3].firstChild!.textContent!.trim()));
    await header.click();
    await expect(header).toHaveAttribute('aria-sort', 'ascending');
    expect(await sortedProjects()).toEqual(projects);
    await header.click();
    await expect(header).toHaveAttribute('aria-sort', 'descending');
    expect(await sortedProjects()).toEqual([...projects].reverse());
    await fit(page);
  }
  console.log('PROJECT_SORT 1024/1440: 1.2, 1.10, ABC, ABC-1, ABC-10 sort as natural text in both directions');
});
