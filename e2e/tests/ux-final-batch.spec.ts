import { test,expect,type Page } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';
import axe from 'axe-core';
import { mkdir } from 'node:fs/promises';
import { applySize,createInitiative,uniqueName } from './helpers';

test('personal Home, catalog filters, no-actuals states and readable audit fit both desktop widths and themes',async ({ page,browser },testInfo) => {
  test.setTimeout(300_000);
  page.setDefaultTimeout(10_000);
  const output=process.env.UX_FINAL_ARTIFACTS??testInfo.outputPath('screenshots');
  await mkdir(output,{ recursive: true });
  const contributorURL=process.env.E2E_CONTRIBUTOR_URL;
  test.skip(!contributorURL,'Requires a contributor dev-auth instance sharing the throwaway database');
  const contributor=await browser.newContext({ baseURL: contributorURL,storageState: { cookies: [],origins: [{ origin: contributorURL!,localStorage: ['welcome','details'].map(t => ({ name: `is-tour-seen:${t}`,value: '1' })) }] } });
  const work=await contributor.newPage();
  work.setDefaultTimeout(10_000);
  const rules=axe.getRules().map(r => r.ruleId).filter(id => ['color-contrast','label','select-name','button-name'].includes(id)||id.startsWith('aria-'));
  let scans=0;
  let id=Number(process.env.UX_FINAL_RESUME_ID??0);
  const name=process.env.UX_FINAL_RESUME_NAME??uniqueName('Contributor recent planning');
  async function scan(target: Page,name: string,path: string,expanded=false) {
    for(const theme of ['light','dark']) {
      for(const width of [1024,1440]) {
        await target.setViewportSize({ width,height: 900 });
        await target.goto(path);
        await target.evaluate(theme => { localStorage.setItem('is-theme',theme); document.documentElement.setAttribute('data-bs-theme',theme); },theme);
        if(expanded) await target.locator('main details').first().locator('summary').click();
        await target.evaluate(async () => { await Promise.all(document.getAnimations().filter(a => a.effect?.getTiming().iterations!==Infinity).map(a => a.finished.catch(() => { }))); });
        const fit=await target.evaluate(() => ({ viewport: innerWidth,document: document.documentElement.scrollWidth,tables: [...document.querySelectorAll('table')].filter(t => t.scrollWidth>t.clientWidth+1||(t.parentElement!.classList.contains('table-responsive')&&t.parentElement!.scrollWidth>t.parentElement!.clientWidth+1)).map(t => t.className) }));
        expect(fit.document,`${name} ${theme} ${width}`).toBeLessThanOrEqual(fit.viewport);
        expect(fit.tables,`${name} ${theme} ${width}`).toEqual([]);
        const axe=await new AxeBuilder({ page: target }).withRules(rules).analyze();
        expect(axe.violations,`${name} ${theme} ${width}: `+JSON.stringify(axe.violations.map(v => ({ id: v.id,nodes: v.nodes.map(n => n.target) })))).toEqual([]);
        await target.screenshot({ path: `${output}/${name}-${theme}-${width}.png`,fullPage: true });
        if(width===1024) await target.screenshot({ path: `${output}/${name}-${theme}-viewport.png` });
        console.log(`FINAL_UX_CHECK ${name} ${theme} ${width}: fit and axe passed`);
        scans++;
      }
    }
  }
  if(process.env.UX_FINAL_RESUME_STAGE!=='zero') {
    if(!id) {
      await scan(work,'home-empty','/');
      await expect(work.getByText('No initiatives yet',{ exact: true })).toBeVisible();
      await expect(work.getByRole('link',{ name: 'Create initiative',exact: true })).toBeVisible();
      id=await createInitiative(work,name);
      await applySize(work,'S');
      await scan(work,'home-work','/');
      await expect(work.getByText(name,{ exact: true })).toBeVisible();
      await expect(work.getByRole('link',{ name: /Continue planning/ })).toBeVisible();
      await work.getByRole('link',{ name: 'View all my initiatives' }).click();
      await expect(work).toHaveURL(/mine=true/);
      await expect(work.locator('input[name="mine"]')).toHaveValue('true');
      await expect(work.locator('tbody')).toContainText(name);
      await scan(work,'my-initiatives','/Initiatives?mine=true');
      await scan(page,'home-admin','/');
      await expect(page.getByText('My initiatives',{ exact: true })).toHaveCount(0);
      const token=async (path: string) => {
        const html=await (await page.request.get(path)).text();
        return html.match(/name="__RequestVerificationToken"[^>]*value="([^"]+)"/)![1];
      };
      const tag=uniqueName('UX Catalog Café');
      for(const catalog of ['Platforms','Applications','Pods']) {
        const url=`/Admin/${catalog}/Create`;
        const csrf=await token(url);
        await page.goto(url);
        const businessUnit=catalog==='Pods'? await page.locator('#BusinessUnitId option').nth(1).getAttribute('value'):'';
        for(let n=0;n<28;n++) {
          const response=await page.request.post(url,{ form: { __RequestVerificationToken: csrf,Name: `${tag} ${n.toString().padStart(2,'0')}`,IsActive: String(n!==27),...(businessUnit? { BusinessUnitId: businessUnit }:{}) } });
          expect(response.ok()).toBeTruthy();
        }
        const search=encodeURIComponent(tag.toUpperCase().normalize('NFD'));
        const path=`/Admin/${catalog}?search=${search}`;
        await scan(page,catalog.toLowerCase(),path);
        await expect(page.getByRole('status').filter({ hasText: '27 matching values' })).toBeVisible();
        await page.getByRole('link',{ name: 'Next page',exact: true }).click();
        await expect(page.getByRole('heading',{ name: `${tag} 26`,exact: true })).toBeVisible();
        await expect(page.getByRole('group',{ name: 'Rows per page' }).locator('[aria-current="true"]')).toHaveText('25');
        await scan(page,`${catalog.toLowerCase()}-inactive`,path+'&state=inactive');
        await expect(page.getByRole('heading',{ name: `${tag} 27`,exact: true })).toBeVisible();
        await scan(page,`${catalog.toLowerCase()}-empty`,path+'-missing');
        await expect(page.getByText('No values match these filters.')).toBeVisible();
      }
      await work.goto(`/Initiatives/Details/${id}`);
      await work.goto(`/Initiatives/Edit/${id}`);
      await work.getByLabel('Name',{ exact: true }).fill(name+' updated');
      await work.getByRole('button',{ name: 'Save',exact: true }).click();
      await work.getByRole('button',{ name: 'Request activation',exact: true }).click();
    }
    // Contributors request activation; the admin approves through the normal queue.
    await page.goto('/Approvals');
    const request=page.locator('tr').filter({ hasText: name });
    await request.getByRole('button',{ name: 'Approve & activate',exact: true }).click();
    await scan(page,'actuals-none',`/Initiatives/${id}/Actuals`);
    await expect(page.getByText('No actuals recorded',{ exact: true })).toBeVisible();
    await expect(page.getByText('Projected variance (EAC − baseline)',{ exact: true })).toHaveCount(0);
    await scan(page,'portfolio-none','/Portfolio');
    const row=page.locator('#portfolio-table tbody tr').filter({ hasText: name });
    await expect(row).toContainText('No actuals recorded');
  }
  const row=page.locator('#portfolio-table tbody tr').filter({ hasText: name });
  await page.goto(`/Initiatives/${id}/Actuals`);
  await page.locator('#hours').fill('1');
  await page.locator('#cost').fill('0');
  await page.locator('#reason').fill('Recorded zero for coverage');
  await page.getByRole('button',{ name: 'Add adjustment',exact: true }).click();
  await expect(page.locator('[data-flash]')).toContainText('Adjustment recorded');
  await expect(page.getByText('No actuals recorded',{ exact: true })).toHaveCount(0);
  await expect(page.getByText('Projected variance (EAC − baseline)',{ exact: true })).toBeVisible();
  await scan(page,'actuals-zero',`/Initiatives/${id}/Actuals`);
  await scan(page,'portfolio-zero','/Portfolio');
  await expect(row).not.toContainText('No actuals recorded');
  const audit=`/Audit?entity=Initiative&entityId=${id}&act=Update`;
  await scan(page,'audit',audit);
  await expect(page.locator('main details[open]')).toHaveCount(0);
  await scan(page,'audit-raw',audit,true);
  console.log(`FINAL_UX_SUMMARY ${scans} page/state/theme/width checks; 0 document overflows, 0 scrolling tables, 0 contrast/label/aria violations`);
  await contributor.close();
});
