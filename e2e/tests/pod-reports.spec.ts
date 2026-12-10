import { test, expect } from '@playwright/test';
import { uniqueName } from './helpers';
import AxeBuilder from '@axe-core/playwright';
import axe from 'axe-core';
import { mkdir } from 'node:fs/promises';

test('condensed pod report filters, carries filter into downloads, and fits at 1024px', async ({ page }, testInfo) => {
  await page.setViewportSize({ width: 1024, height: 900 });
  const name = uniqueName('Report pod with a long descriptive name');
  await page.goto('/Admin/Pods/Create');
  await page.locator('#Name').fill(name);
  await page.locator('#BusinessUnitId').selectOption({ index: 1 });
  const bu = (await page.locator('#BusinessUnitId option:checked').textContent())!.trim();
  await page.locator('[name="PersonIds"]').first().check();
  await expect(page.getByLabel('Scrum master')).toHaveValue('');
  await page.getByLabel('Scrum master').selectOption({ index: 1 });
  const leader = (await page.locator('#ScrumMasterId option:checked').textContent())!.trim();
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
  await expect(card.locator('dt:has-text("Scrum master") + dd')).toHaveText(leader);
  await expect(card.locator('dt:has-text("Product manager") + dd')).toHaveText('None');
  await expect(card.locator('dt:has-text("Engineering leader") + dd')).toHaveText('None');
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

test('leadership is optional, retains inactive selections, clears, and fits accessible report pages in both themes and desktop widths', async ({ page }, testInfo) => {
  test.setTimeout(180_000);
  page.setDefaultTimeout(10_000);
  const output = process.env.POD_LEADERS_ARTIFACTS ?? testInfo.outputPath('screenshots');
  await mkdir(output, { recursive: true });
  const name = uniqueName('Leadership delivery pod');
  const person = uniqueName('Pod leadership person');
  await page.goto('/Admin/People/Create');
  await page.locator('#DisplayName').fill(person);
  await page.locator('#ResourceTypeId').selectOption({ index: 1 });
  await page.locator('#BusinessUnitId').selectOption({ index: 1 });
  await page.locator('#ResourcingClassId').selectOption({ label: 'Internal' });
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page).toHaveURL(/\/Admin\/People(\?|$)/);
  await page.goto('/Admin/Pods/Create');
  await page.getByLabel('Name', { exact: true }).fill(name);
  await page.locator('#BusinessUnitId').selectOption({ index: 1 });
  const roles = ['Scrum master', 'Product manager', 'Engineering leader'];
  const leaders: string[] = [];
  for (const [n, role] of roles.entries()) {
    const select = page.getByLabel(role, { exact: true });
    await expect(select).toHaveValue('');
    const options = await select.locator('option').allTextContents();
    expect(options[0]).toBe('None');
    expect(options.slice(1)).toEqual([...options.slice(1)].sort((a, b) => a.localeCompare(b)));
    if (n === 0) await select.selectOption({ label: person });
    else await select.selectOption({ index: n });
    leaders.push((await select.locator('option:checked').textContent())!.trim());
  }
  const personId = await page.getByLabel('Scrum master', { exact: true }).inputValue();
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page).toHaveURL(/\/Admin\/Pods(\?|$)/);
  await page.goto('/Admin/Pods?search=' + encodeURIComponent(name));
  const edit = (await page.locator('.card', { hasText: name }).getByRole('link', { name: 'Edit', exact: true }).getAttribute('href'))!;
  await page.goto(`/Admin/People/Edit/${personId}`);
  await page.locator('#IsActive').uncheck();
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page).toHaveURL(/\/Admin\/People(\?|$)/);
  await page.goto(edit);
  await expect(page.getByLabel('Scrum master', { exact: true }).locator('option:checked')).toHaveText(leaders[0] + ' (inactive)');
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page).toHaveURL(/\/Admin\/Pods(\?|$)/);
  const rules = axe.getRules().map(r => r.ruleId).filter(id => ['color-contrast', 'label', 'select-name', 'button-name'].includes(id) || id.startsWith('aria-'));
  let scans = 0;
  for (const [surface, url] of [['edit', edit], ['directory', '/Pods?filter=' + encodeURIComponent(name)], ['condensed', '/Pods/Report?filter=' + encodeURIComponent(name)]]) {
    for (const theme of ['light', 'dark']) {
      for (const width of [1024, 1440]) {
        await page.setViewportSize({ width, height: 900 });
        await page.goto(url);
        await page.evaluate(theme => { localStorage.setItem('is-theme', theme); document.documentElement.setAttribute('data-bs-theme', theme); }, theme);
        if (surface === 'edit') {
          await expect(page.getByLabel('Scrum master', { exact: true }).locator('option:checked')).toHaveText(leaders[0] + ' (inactive)');
        } else {
          const card = page.locator('section.card', { hasText: name });
          for (const [n, role] of roles.entries()) await expect(card.locator(`dt:has-text("${role}") + dd`)).toHaveText(leaders[n]);
        }
        await page.evaluate(async () => { await Promise.all(document.getAnimations().filter(a => a.effect?.getTiming().iterations !== Infinity).map(a => a.finished.catch(() => {}))); });
        const fit = await page.evaluate(() => ({ viewport: innerWidth, document: document.documentElement.scrollWidth, tables: [...document.querySelectorAll('table')].filter(t => t.scrollWidth > t.clientWidth + 1 || (t.parentElement!.classList.contains('table-responsive') && t.parentElement!.scrollWidth > t.parentElement!.clientWidth + 1)).length }));
        expect(fit.document).toBeLessThanOrEqual(fit.viewport);
        expect(fit.tables).toBe(0);
        const result = await new AxeBuilder({ page }).withRules(rules).analyze();
        expect(result.violations, JSON.stringify(result.violations)).toEqual([]);
        await page.screenshot({ path: `${output}/${surface}-${theme}-${width}.png`, fullPage: true });
        console.log(`POD_LEADERS_CHECK ${surface} ${theme} ${width}: no overflow, scrolling tables or targeted axe violations`);
        scans++;
      }
    }
  }
  await page.goto(edit);
  for (const role of roles) await page.getByLabel(role, { exact: true }).selectOption('');
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page).toHaveURL(/\/Admin\/Pods(\?|$)/);
  for (const url of ['/Pods', '/Pods/Report']) {
    await page.goto(url + '?filter=' + encodeURIComponent(name));
    const card = page.locator('section.card', { hasText: name });
    for (const role of roles) await expect(card.locator(`dt:has-text("${role}") + dd`)).toHaveText('None');
  }
  console.log(`POD_LEADERS_SUMMARY ${scans} page/theme/width checks: 0 overflows, 0 scrolling tables, 0 targeted axe violations; inactive save and clear passed`);
});
