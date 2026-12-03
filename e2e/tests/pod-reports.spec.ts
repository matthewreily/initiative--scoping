import { test, expect } from '@playwright/test';
import { uniqueName } from './helpers';

test('condensed pod report filters, carries filter into downloads, and fits at 1024px', async ({ page }, testInfo) => {
  await page.setViewportSize({ width: 1024, height: 900 });
  const name = uniqueName('Report pod with a long descriptive name');
  await page.goto('/Admin/Pods/Create');
  await page.locator('#Name').fill(name);
  await page.locator('#BusinessUnitId').selectOption({ index: 1 });
  const bu = (await page.locator('#BusinessUnitId option:checked').textContent())!.trim();
  await page.locator('[name="PersonIds"]').first().check();
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page).toHaveURL(/\/Admin\/Pods(\?|$)/);
  await page.goto('/Pods');
  const filter = page.getByRole('searchbox', { name: 'Filter pods by name or business unit' });
  await filter.fill(name.toUpperCase());
  await filter.press('Enter');
  await page.getByRole('link', { name: 'Condensed report', exact: true }).click();
  await expect(filter).toHaveValue(name.toUpperCase());
  const card = page.locator('section.card', { hasText: name });
  await expect(card).toBeVisible();
  await expect(card).toContainText('Active members: 1');
  await expect(card.getByRole('heading', { name: 'By resource type', exact: true })).toBeVisible();
  await expect(card.getByRole('heading', { name: 'By resourcing class', exact: true })).toBeVisible();
  await expect(card.locator('li.badge')).toHaveCount(2);
  const download = page.getByRole('link', { name: 'Download PDF', exact: true });
  const pdfUrl = new URL((await download.getAttribute('href'))!, page.url());
  expect(pdfUrl.pathname).toBe('/Pods/ReportPdf');
  expect(pdfUrl.searchParams.get('filter')).toBe(name.toUpperCase());
  const fit = await page.locator('main').evaluate(el => ({
    clientWidth: el.clientWidth, scrollWidth: el.scrollWidth,
    documentWidth: document.documentElement.scrollWidth, viewport: innerWidth
  }));
  console.log('POD_REPORT_FIT 1024', JSON.stringify(fit));
  expect(fit.scrollWidth).toBeLessThanOrEqual(fit.clientWidth);
  expect(fit.documentWidth).toBeLessThanOrEqual(fit.viewport);
  await page.screenshot({ path: testInfo.outputPath('pod-report-1024.png'), fullPage: true });
  await filter.fill('missing-report-pod');
  await filter.press('Enter');
  await expect(page.getByText('No pods match the filter.', { exact: true })).toBeVisible();
  await filter.fill(bu.toUpperCase());
  await filter.press('Enter');
  await expect(card).toBeVisible();
  await page.getByRole('link', { name: 'Pods directory', exact: true }).click();
  await expect(filter).toHaveValue(bu.toUpperCase());
  await expect(card).toBeVisible();
});
