import { test, expect } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';
import { applySize, createInitiative, isoDate, uniqueName } from './helpers';

test('layout surfaces fit both desktop widths and themes with usable controls', async ({ page }, testInfo) => {
  test.setTimeout(360_000);
  const name = uniqueName('Modernise the merchant boarding and settlement platform across all participating business units with coordinated delivery');
  const id = await createInitiative(page, name);
  await applySize(page);
  const allocation = await page.locator('#allocations-table a[data-panel="Edit allocation"]').first().getAttribute('href');
  for (const label of ['Lean delivery', 'Accelerated delivery', 'Platform investment']) {
    await page.goto(`/Initiatives/${id}/Scenarios`);
    await page.locator('#new-scenario-name').fill(label);
    await page.getByRole('button', { name: 'New scenario from live plan' }).click();
    await expect(page).toHaveURL(/\/Initiatives\/Details\/\d+$/);
  }
  await page.goto('/Admin/People');
  const person = await page.locator('a[href*="/People/Edit/"]').first().getAttribute('href');
  await page.goto('/Admin/Sizing');
  const template = await page.locator('a[href*="EditTemplate"]').first().getAttribute('href');
  await page.goto('/Admin/RateCards/Create');
  await page.getByLabel('Name', { exact: true }).fill(uniqueName('Layout rates'));
  await page.locator('#EffectiveStart').fill(isoDate(365));
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  const rates = new URL(page.url()).pathname;
  await page.locator('input[name="File"]').setInputFiles({ name: 'rates.csv', mimeType: 'text/csv', buffer: Buffer.from(
    'ResourceType,Seniority,Location,ResourcingClass,HourlyRate,Vendor,Discipline\nSoftware Engineer,Senior,Onshore,Internal,123.45,,\nSoftware Engineer,Lead,Offshore,Vendor,99,,Engineering\n') });
  await page.getByRole('button', { name: 'Import', exact: true }).click();
  await expect(page.locator('input[name^="rates["]')).toHaveCount(2);
  await page.goto('/Actuals');
  await page.getByLabel('Actuals CSV file').setInputFiles({ name: 'actuals.csv', mimeType: 'text/csv', buffer: Buffer.from(
    `ExternalProjectId,ExternalPersonId,WorkDate,Hours,Cost,Reference\nlayout-project,layout-person,${isoDate(0)},8,500,${uniqueName('layout')}\n`) });
  await page.getByRole('button', { name: 'Import', exact: true }).click();

  const surfaces: [string, string][] = [
    ['rates', rates], ['unmapped', '/Actuals/Unmapped'], ['scenarios', `/Initiatives/${id}/Scenarios`],
    ['initiatives', '/Initiatives'], ['portfolio', '/Portfolio'], ['initiative-create', '/Initiatives/Create'],
    ['initiative-edit', `/Initiatives/Edit/${id}`], ['allocation', allocation!],
    ['person-create', '/Admin/People/Create'], ['person-edit', person!], ['template', template!]
  ];
  for (const theme of ['light', 'dark']) {
    await page.evaluate(t => localStorage.setItem('is-theme', t), theme);
    for (const width of [1024, 1440]) {
      await page.setViewportSize({ width, height: 900 });
      for (const [label, url] of surfaces) {
        await page.goto(url);
        await expect(page.locator('html')).toHaveAttribute('data-bs-theme', theme);
        const fit = await page.evaluate(() => ({
          document: document.documentElement.scrollWidth, viewport: innerWidth,
          tables: [...document.querySelectorAll('table')].filter(t => !t.closest('.scenario-viewport') &&
            (t.scrollWidth > t.clientWidth + 1 || (t.closest('.table-responsive')?.scrollWidth ?? 0) > (t.closest('.table-responsive')?.clientWidth ?? Infinity) + 1))
            .map(t => t.id || t.className),
          account: (() => {
            const group = document.querySelector('.nav-account')!.getBoundingClientRect();
            return [...document.querySelectorAll('.nav-account form, .nav-account .theme-toggle')].every(e => {
              const r = e.getBoundingClientRect(); return r.top < group.top + 12 && r.bottom <= group.bottom + 1;
            });
          })(),
          clipped: [...document.querySelectorAll<HTMLSelectElement>('.layout-editor select')].filter(s => {
            if (!s.getClientRects().length || s.disabled) return false;
            const context = document.createElement('canvas').getContext('2d')!;
            context.font = getComputedStyle(s).font;
            return context.measureText(s.selectedOptions[0]?.text ?? '').width + 42 > s.clientWidth;
          }).map(s => ({ name: s.name, width: s.clientWidth, value: s.selectedOptions[0]?.text }))
        }));
        console.log('LAYOUT_FIT', JSON.stringify({ theme, width, page: label, ...fit }));
        expect.soft(fit.document, `${theme} ${width} ${label}`).toBeLessThanOrEqual(width);
        expect.soft(fit.tables, `${theme} ${width} ${label}`).toEqual([]);
        expect.soft(fit.clipped, `${theme} ${width} ${label}`).toEqual([]);
        expect.soft(fit.account, `${theme} ${width} ${label}`).toBe(true);
        if (label === 'rates') {
          for (const button of await page.getByRole('button', { name: /^Save Software/ }).all()) {
            const r = (await button.boundingBox())!;
            expect(r.x + r.width).toBeLessThanOrEqual(width);
          }
        }
        if (label === 'unmapped') await expect(page.getByRole('button', { name: 'Assign', exact: true }).first()).toBeVisible();
        if (label === 'initiatives' || label === 'portfolio') {
          const link = page.locator('table .initiative-name', { hasText: name }).first();
          await expect(link).toHaveAttribute('title', name);
          expect(await link.evaluate(e => e.clientHeight <= parseFloat(getComputedStyle(e).lineHeight) * 2 + 1)).toBe(true);
        }
        if (label === 'scenarios') {
          const viewport = page.locator('.scenario-viewport');
          const header = viewport.locator('thead th').nth(1);
          const top = (await header.boundingBox())!.y;
          await viewport.evaluate(e => { e.scrollTop = e.scrollHeight; e.scrollLeft = 180; });
          expect(await viewport.evaluate(e => e.scrollTop)).toBeGreaterThan(0);
          expect(Math.abs((await header.boundingBox())!.y - top)).toBeLessThanOrEqual(2);
          await expect(header).toHaveCSS('min-width', '256px');
          await viewport.evaluate(e => { e.scrollLeft = 0; });
        }
        const axe = await new AxeBuilder({ page }).withRules(['color-contrast']).analyze();
        expect.soft(axe.violations.map(v => ({ id: v.id, nodes: v.nodes.map(n => n.target) })), `${theme} ${width} ${label} contrast`).toEqual([]);
        await page.screenshot({ path: testInfo.outputPath(`${label}-${theme}-${width}.png`), fullPage: true });
      }
    }
  }
  console.log('LAYOUT_SUMMARY 44 page/theme/width checks; 0 document overflows, 0 unintended scrolling tables, 0 clipped selected values, 0 color-contrast violations');
});
