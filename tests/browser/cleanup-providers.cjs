// Run from a Linux checkout with "node tests/browser/cleanup-providers.cjs".
// Only newly created in-memory media directories can receive destructive requests.
const assert = require('node:assert/strict');
const { once } = require('node:events');
const { randomUUID } = require('node:crypto');
const { execFileSync, spawn } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { makeMedia, withLab, until } = require('./cleanup-lab.cjs');

const root = path.resolve(__dirname, '../..');
const web = path.join(root, 'src/DavidHome.Lensarr');
const frontend = path.join(web, 'Frontend');
const output = path.join(root, 'artifacts/cleanup-smoke');

function publish(directory) {
  if (!fs.existsSync(path.join(frontend, 'node_modules/@playwright/test'))) {
    execFileSync('npm', ['ci'], { cwd: frontend, stdio: 'inherit' });
  }
  if (process.env.LENSARR_WEB_TEST_PUBLISH_PATH) return path.resolve(process.env.LENSARR_WEB_TEST_PUBLISH_PATH);
  execFileSync('npm', ['run', 'build'], { cwd: frontend, stdio: 'inherit' });
  const app = path.join(directory, 'publish');
  execFileSync('dotnet', ['publish', web, '-c', 'Release', '-o', app, '-p:RestoreLockedMode=true', '-p:UseAppHost=false'], { cwd: root, stdio: 'inherit' });
  return app;
}

async function withApp(app, data, run) {
  // Do not inherit deployment overrides for the listener, storage, proxies or credentials.
  const env = {
    PATH: process.env.PATH, HOME: data, DOTNET_ROOT: process.env.DOTNET_ROOT,
    ASPNETCORE_ENVIRONMENT: 'Production', DOTNET_ENVIRONMENT: 'Production',
    ASPNETCORE_URLS: 'http://127.0.0.1:0', Reporting__DataPath: data, Reporting__DemoMode: 'false',
    'Logging__LogLevel__Microsoft.Hosting.Lifetime': 'Information',
    // Keep optional Plex account enrichment offline.
    HTTPS_PROXY: 'http://127.0.0.1:1', https_proxy: 'http://127.0.0.1:1',
    NO_PROXY: 'localhost,127.0.0.1', no_proxy: 'localhost,127.0.0.1',
  };
  const child = spawn('dotnet', ['DavidHome.Lensarr.dll'], { env, cwd: app, stdio: ['ignore', 'pipe', 'pipe'] });
  const exited = once(child, 'exit');
  let address;
  child.stdout.on('data', data => {
    address ||= String(data).match(/Now listening on: (http:\/\/127\.0\.0\.1:\d+)/)?.[1];
  });
  child.stderr.resume();
  try {
    const base = await until(async () => {
      assert.equal(child.exitCode, null, 'Lensarr stopped unexpectedly');
      if (address && (await fetch(address + '/ready')).ok) return address;
    }, 'local Lensarr readiness');
    await run(base);
  } finally {
    child.kill();
    const timeout = setTimeout(() => child.kill('SIGKILL'), 15000);
    await exited;
    clearTimeout(timeout);
  }
}

async function setup(page, base, lab, expect) {
  const api = async (method, path, data, csrf) => {
    const result = await page.request.fetch(base + '/api/v1/' + path, {
      method, data, headers: csrf ? { 'X-CSRF-TOKEN': csrf } : {},
    });
    assert.ok(result.ok(), method + ' ' + path + ' returned ' + result.status());
    if (result.headers()['content-type']?.includes('json')) return result.json();
  };
  const fresh = await api('GET', 'auth/session');
  assert.ok(fresh.setupRequired && !fresh.demo);
  await page.goto(base);
  await page.getByLabel('Username', { exact: true }).fill('admin');
  await page.getByLabel('Password', { exact: true }).fill('Fixture-' + randomUUID());
  await page.getByRole('button', { name: 'Create workspace', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'A clearer view of your library' })).toBeVisible();
  const session = await api('GET', 'auth/session');
  assert.ok(session.authenticated && !session.demo);
  await api('PUT', 'connections/lab', {
    kind: lab.kind, name: 'Temporary fixture', baseUrl: lab.relay.baseUrl, secret: lab.provider.key,
    enabled: true, deletionEnabled: true, libraryIds: [], storageRoots: [], unmonitorBeforeDelete: false,
    importPlaybackReporting: false,
  }, session.csrf);
  await api('POST', 'sync/lab', {}, session.csrf);
  const connection = await until(async () => {
    const status = await api('GET', 'status');
    const [server] = await api('GET', 'connections');
    if (server.error) throw new Error('Synthetic import failed. Check the provider relay.');
    if (!status.syncRunning && !status.syncQueued && server.lastSuccessfulSync) return server;
  }, 'first import');
  lab.relay.imported();
  lab.relay.verify();
  await page.getByRole('link', { name: /Library cleanup/ }).click();
  await page.getByRole('checkbox', { name: 'Include never-played titles' }).check();
  await page.getByRole('button', { name: 'Refresh preview', exact: true }).click();
  return { api, imported: connection.lastSuccessfulSync };
}

async function review(page, item, lab, expect) {
  const btn = (parent, name) => parent.getByRole('button', { name, exact: true });
  const dialog = page.getByRole('dialog');
  lab.relay.select(item.id, item.parentId);
  const view = page.getByRole('combobox', { name: 'Cleanup view' });
  const mode = item.parentId ? 'episodes' : 'grouped';
  if (await view.inputValue() !== mode) await view.selectOption(mode);
  const row = item.parentId
    ? page.locator('cleanup-candidates [data-scope$="~tv~1:2"]')
    : page.locator('cleanup-candidates .tv-browser-row').filter({ hasText: item.title });
  await row.getByRole('checkbox').check();
  const draft = page.waitForResponse(response =>
    response.request().method() === 'POST' && response.url().endsWith('/cleanup/batches') && response.ok());
  await btn(page, 'Create draft').click();
  const { id } = await (await draft).json();
  const plan = page.locator('[aria-labelledby="plan-' + id + '"]');
  await btn(plan, 'Prepare notices').click();
  await dialog.getByLabel('Wait after notices (days)', { exact: true }).fill('0');
  await btn(dialog, 'Prepare notices').click();
  await expect(plan).toContainText('No recipients were captured');
  await btn(plan, 'Confirm external notices').click();
  await dialog.getByLabel('Type NOTICES SENT to confirm', { exact: true }).fill('NOTICES SENT');
  await btn(dialog, 'Confirm').click();
  const reviewStarted = performance.now();
  await btn(plan, 'Review deletion').click();
  const confirm = btn(dialog, 'Delete all eligible titles');
  await expect(dialog.getByText('Current', { exact: true })).toBeVisible();
  const reviewMs = Math.round(performance.now() - reviewStarted);
  await expect(confirm).toBeDisabled();
  await dialog.getByRole('button', { name: /^Review details for / }).click();
  await dialog.getByRole('button', { name: /^Review 1 file path/ }).click();
  await expect(dialog.locator('.tv-file-address').first()).toContainText(item.path);
  await expect(dialog.locator('.cleanup-review-row-meta')).toContainText(/1 unique file · .+ (KB|MB)/);
  const input = dialog.getByLabel('Type DELETE MEDIA to confirm', { exact: true });
  await input.fill('DELETE');
  await expect(confirm).toBeDisabled();
  await input.fill('DELETE MEDIA');
  await expect(confirm).toBeEnabled();
  assert.equal(lab.relay.log.filter(entry => entry.startsWith('DELETE ')).length, 0);
  return { id, plan, confirm, reviewMs };
}

async function exercise(browser, base, lab, expect) {
  const page = await browser.newPage({ viewport: { width: 1440, height: 1000 }, reducedMotion: 'reduce' });
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  try {
    const { api, imported } = await setup(page, base, lab, expect);
    const [watched, selected, denied] = lab.movies;
    const cases = [watched, selected];
    if (lab.provider.episode) cases.push(lab.provider.episode);
    cases.push(denied);
    let remaining = lab.files();
    for (const item of cases) {
      const screenshot = lab.kind + (item.parentId ? '-episode' : item === denied ? '-denied' : '');
      const { id, plan, confirm, reviewMs } = await review(page, item, lab, expect);
      const retain = item === watched;
      if (retain) {
        // The review is already open. Only a live preflight can catch this new activity.
        await lab.provider.watched(item.id);
      } else {
        await page.screenshot({ path: path.join(output, screenshot + '-review.png'), fullPage: true });
        if (item === denied) lab.denyWrite(item);
        lab.relay.allowDelete();
      }
      const submitted = page.waitForResponse(response => response.url().endsWith('/' + id + '/execute'));
      const executionStarted = performance.now();
      await confirm.click();
      assert.ok((await submitted).ok(), 'The final confirmation was rejected');
      const result = await until(async () => (await api('GET', 'cleanup/batches?activity=history')).items.find(item => item.id === id), 'recorded cleanup result');
      const executionMs = Math.round(performance.now() - executionStarted);
      lab.relay.verify();
      assert.equal(result.targets.length, 1);
      const target = result.targets[0];
      const expected = retain ? 'skipped' : item === denied ? 'uncertain' : 'deleted';
      assert.equal(target.status, expected, target.result);
      if (retain) assert.match(target.result, /inactivity window/i);
      if (item === denied) {
        assert.equal(target.executionFailure.phase, 'File deletion');
        assert.ok(target.executionFailure.httpStatus >= 400);
        console.log(lab.kind, 'refused deletion in a read-only folder. HTTP', target.executionFailure.httpStatus);
      }
      assert.deepEqual(lab.relay.log.filter(entry => entry.startsWith('DELETE ')), retain ? [] : ['DELETE ' + lab.provider.deletion(item.id)]);
      if (expected === 'deleted') remaining = remaining.filter(file => file !== item.path);
      await until(() => lab.files().length === remaining.length, 'provider file removal', 15);
      assert.deepEqual(lab.files(), remaining);
      assert.equal((await api('GET', 'connections'))[0].lastSuccessfulSync, imported);
      await page.getByRole('button', { name: /^History/ }).first().click();
      await expect(plan).toBeVisible();
      await expect(plan.locator('.cleanup-plan-title')).toHaveText(target.title);
      await expect(plan.locator('.cleanup-plan-meta').first()).toContainText('1 title ·');
      if (item === denied) await expect(plan).toContainText('Verification required');
      if (expected !== 'deleted') await expect(plan.locator('.cleanup-plan-issue')).toHaveText(target.result);
      else await expect(plan.locator('.cleanup-plan-issue')).toHaveCount(0);
      console.log(lab.kind, item.title, target.status, lab.relay.log.length, 'provider requests after import. No library scan.',
        reviewMs, 'ms from notices confirmation to current review,', executionMs, 'ms from confirmation to history.');
      if (!retain) await page.screenshot({ path: path.join(output, screenshot + '-history.png'), fullPage: true });
      if (item !== cases.at(-1)) {
        await page.getByRole('button', { name: 'Cleanup candidates', exact: true }).click();
      }
    }
    assert.deepEqual(errors, []);
    fs.rmSync(path.join(output, lab.kind + '-failure.png'), { force: true });
  } catch (error) {
    await page.screenshot({ path: path.join(output, lab.kind + '-failure.png'), fullPage: true });
    lab.relay.verify();
    throw error;
  } finally {
    await page.close();
  }
}

async function main() {
  const directory = fs.mkdtempSync(path.join(os.tmpdir(), 'lensarr-smoke-'));
  try {
    fs.mkdirSync(output, { recursive: true });
    const app = publish(directory);
    const media = makeMedia(directory);
    const { chromium, expect } = require(path.join(frontend, 'node_modules/@playwright/test'));
    const chrome = process.env.LENSARR_CHROME_PATH || ['/usr/bin/google-chrome', '/usr/bin/chromium'].find(p => fs.existsSync(p));
    const browser = await chromium.launch({ executablePath: chrome, headless: true });
    try {
      for (const kind of ['jellyfin', 'plex']) {
        await withLab(kind, media, lab => withApp(app, path.join(directory, kind),
          base => exercise(browser, base, lab, expect.configure({ timeout: 20000 }))));
      }
    } finally {
      await browser.close();
    }
  } finally {
    fs.rmSync(directory, { recursive: true, force: true });
  }
}

main().catch(error => {
  console.error(error);
  process.exitCode = 1;
});
