import { test, expect } from '@playwright/test';
import { addPhase, applySize, createInitiative, isoDate, uniqueName } from './helpers';

test.describe('Initiative planning', () => {
  test('replacing customized allocations previews, cancels safely and requires confirmation', async ({ page }, testInfo) => {
    await page.setViewportSize({ width: 1024, height: 900 });
    const id = await createInitiative(page, uniqueName('E2E Sizing preview'));
    await applySize(page, 'M');
    const edits = () => page.locator('#allocations-table a[data-panel="Edit allocation"]');
    const original = await edits().evaluateAll(links => links.map(link => link.getAttribute('href')));
    await page.goto(original[0]!);
    await page.locator('#EstimatedHours').fill('123.5');
    await page.getByRole('button', { name: 'Save', exact: true }).click();
    await expect(page).toHaveURL(new RegExp('/Initiatives/Details/' + id));
    const preview = async () => {
      const form = page.locator('form[action*="/ApplySize"]').first();
      await form.locator('select[name="SizeKey"]').selectOption('L');
      await form.getByRole('button', { name: /apply/i }).click();
      await expect(page.getByRole('heading', { name: 'Preview Apply Size', exact: true })).toBeVisible();
    };
    await preview();
    await expect(page.getByRole('region', { name: 'Allocations to remove' })).toContainText('123.50');
    await expect(page.getByRole('region', { name: 'Allocations to create' }).locator('article')).toHaveCount(6);
    const fit = await page.evaluate(() => ({
      viewport: innerWidth, document: document.documentElement.scrollWidth,
      scrollingTables: [...document.querySelectorAll('table')].filter(t => t.scrollWidth > t.clientWidth).length
    }));
    console.log('APPLY_SIZE_PREVIEW_FIT', JSON.stringify(fit));
    expect(fit.document).toBeLessThanOrEqual(fit.viewport);
    expect(fit.scrollingTables).toBe(0);
    await page.screenshot({ path: testInfo.outputPath('apply-size-preview-1024.png'), fullPage: true });
    await page.getByRole('link', { name: 'Cancel', exact: true }).click();
    expect(await edits().evaluateAll(links => links.map(link => link.getAttribute('href')))).toEqual(original);
    await preview();
    await page.getByRole('button', { name: 'Confirm Apply Size', exact: true }).click();
    await expect(page).toHaveURL(new RegExp('/Initiatives/Details/' + id));
    const replacements = await edits().evaluateAll(links => links.map(link => link.getAttribute('href')));
    expect(replacements).toHaveLength(6);
    expect(replacements.every(href => !original.includes(href))).toBeTruthy();
  });

  test('create initiative, add a phase, apply size, forecast is priced and explainable', async ({ page }) => {
    const name = uniqueName('E2E Plan');
    const id = await createInitiative(page, name);

    await expect(page.locator('h1 .badge', { hasText: 'Draft' })).toBeVisible();

    await addPhase(page, 'Discovery', isoDate(0), isoDate(20));

    await applySize(page, 'M');
    const allocations = page.locator('#allocations-table tbody tr');
    await expect(allocations.first()).toBeVisible();
    expect(await allocations.count()).toBeGreaterThan(0);

    // forecast tile shows a currency total greater than zero and no unpriced warning
    await page.locator('#tab-costs').click();
    const forecastTile = page.getByText('Forecast cost').locator('..');
    await expect(forecastTile).toContainText(/\$[1-9][\d,]*/);
    await expect(page.getByText('Incomplete – unpriced lines')).toHaveCount(0);

    // "Why this number" drill-down lists every phase with its labor cost
    await page.getByRole('button', { name: 'Actions' }).click();
    await page.getByRole('link', { name: 'Why this number?' }).first().click();
    await expect(page).toHaveURL(new RegExp(`/Initiatives/Explain/${id}`));
    await expect(page.getByRole('heading', { name: /Forecast total \$/ })).toBeVisible();
    await expect(page.getByRole('heading', { name: /Phase 1/ })).toBeVisible();
  });

  test('initiative appears in the list, global search and portfolio', async ({ page }) => {
    const name = uniqueName('E2E Find');
    await createInitiative(page, name);

    await page.goto('/Initiatives');
    await expect(page.getByRole('link', { name }).first()).toBeVisible();

    await page.locator('#global-search').fill(name);
    await page.locator('#global-search').press('Enter');
    await expect(page.getByRole('link', { name }).first()).toBeVisible();

    await page.goto('/Portfolio');
    await expect(page.getByRole('link', { name }).first()).toBeVisible();
  });

  test('portfolio CSV export downloads a file with the initiative', async ({ page }) => {
    const name = uniqueName('E2E Export');
    await createInitiative(page, name);

    await page.goto('/Portfolio');
    await page.getByRole('button', { name: /export/i }).click();
    const downloadPromise = page.waitForEvent('download');
    await page.getByRole('link', { name: 'CSV', exact: true }).click();
    const download = await downloadPromise;
    expect(download.suggestedFilename()).toMatch(/\.csv$/i);

    const stream = await download.createReadStream();
    const chunks: Buffer[] = [];
    for await (const chunk of stream) chunks.push(Buffer.from(chunk));
    expect(Buffer.concat(chunks).toString('utf8')).toContain(name);
  });
});
