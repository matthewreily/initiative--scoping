import { test, expect, type Page } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';
import { createInitiative, uniqueName, applySize } from './helpers';

async function settleTransitions(page: Page) {
  await page.evaluate(async () => {
    await Promise.all(document.getAnimations()
      .filter(animation => animation.effect?.getTiming().iterations !== Infinity)
      .map(animation => animation.finished.catch(() => {})));
  });
}

test('People CSV tools collapse without hiding import feedback', async ({ page }) => {
  await page.setViewportSize({ width: 1024, height: 900 });
  await page.goto('/Admin/People');
  const card = page.locator('#people-import');
  await expect(card).not.toHaveAttribute('open', '');
  await expect(page.getByLabel('People CSV file')).toBeHidden();
  expect((await page.locator('.people-table').boundingBox())!.y).toBeLessThan(600);
  await card.locator('summary').focus();
  await page.keyboard.press('Enter');
  await expect(page.getByLabel('People CSV file')).toBeVisible();
  const csv = 'DisplayName,ExternalIds,ResourceType,BusinessUnit,Seniority,Location,ResourcingClass\n' + uniqueName('CSV feedback') + ',csv-feedback-' + Date.now() + ',Software Engineer,Boarding,Senior,Onshore,Internal\n';
  await page.getByLabel('People CSV file').setInputFiles({ name: 'people.csv', mimeType: 'text/csv', buffer: Buffer.from(csv) });
  await card.getByRole('button', { name: 'Import', exact: true }).click();
  await expect(page.locator('[data-flash]')).toContainText('Import complete');
  await expect(page.locator('[data-flash]')).toBeVisible();
  await card.locator('summary').click();
  await page.getByLabel('People CSV file').setInputFiles({ name: 'invalid.csv', mimeType: 'text/csv', buffer: Buffer.from('WrongHeader\ninvalid\n') });
  await card.getByRole('button', { name: 'Import', exact: true }).click();
  await expect(page.locator('[data-flash]')).toBeVisible();
  await expect(page.locator('[data-flash]')).toHaveAttribute('role', 'alert');
  await expect(page.getByLabel('People CSV file')).toBeHidden();
  await expect(page.getByRole('textbox', { name: 'Search people' })).toBeVisible();
});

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
    test.setTimeout(120_000);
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
        await settleTransitions(page);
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
      await settleTransitions(page);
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

for (const theme of ['light', 'dark']) {
  test('affected pages pass targeted axe rules at 1024 in ' + theme + ' mode', async ({ page }, testInfo) => {
    test.setTimeout(180_000);
    await page.setViewportSize({ width: 1024, height: 900 });
    await page.goto('/');
    await page.evaluate(theme => localStorage.setItem('is-theme', theme), theme);
    const id = await createInitiative(page, uniqueName('Contrast coverage'));
    await applySize(page);
    async function scan(label: string) {
      await settleTransitions(page);
      const result = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze();
      const violations = result.violations.filter(v => ['color-contrast', 'label', 'select-name', 'button-name'].includes(v.id) || v.id.startsWith('aria-'));
      const summary = violations.map(v => ({ id: v.id, nodes: v.nodes.map(n => ({ target: n.target, summary: n.failureSummary })) }));
      console.log('UX_AXE', JSON.stringify({ theme, page: label, violations: summary }));
      expect(summary, theme + ' ' + label).toEqual([]);
    }
    for (const tab of ['Costs', 'Actuals']) {
      await page.getByRole('tab', { name: new RegExp(tab) }).click();
      await scan('Initiative ' + tab);
    }
    await page.goto('/Initiatives/' + id + '/Scenarios');
    await scan('Scenarios');
    for (const url of ['/Admin/People', '/Portfolio', '/Audit', '/Admin/BusinessUnits']) {
      await page.goto(url);
      await scan(url);
      if (url === '/Admin/People') {
        await page.screenshot({ path: testInfo.outputPath('people-' + theme + '-1024.png'), fullPage: true });
        await page.locator('#people-import summary').click();
        await scan('People import expanded');
      }
    }
    await page.goto('/Admin/Sizing');
    await page.locator('a[href*="EditTemplate"]').first().click();
    await scan('Sizing editor');
    await page.goto('/Admin/RateCards');
    await page.locator('a[href*="/RateCards/Details/"]').first().click();
    await scan('Rate card details');
    await page.getByRole('button', { name: 'Help', exact: true }).click();
    await scan('Header Help expanded');
    await page.screenshot({ path: testInfo.outputPath('header-' + theme + '-1024.png') });
  });
}
