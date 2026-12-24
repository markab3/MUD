// Playwright driver of the e2e run (see scripts/e2e/run.sh and specs/WEB_BLAZOR.md Appendix F). Not meant to be started by hand.
// Reads E2E_* variables from the environment (passwords included: they are never printed, logged or written to the report).
import { createRequire } from 'module';
import net from 'net';
import fs from 'fs';
import crypto from 'crypto';
import path from 'path';
import { execSync, execFileSync } from 'child_process';

const require = createRequire(process.env.E2E_NODE_MODULES.replace(/\/?$/, '/'));
const { chromium } = require('playwright');

const BASE = process.env.E2E_BASE;
const OUT = process.env.OUT;
const USER = process.env.E2E_USER, PW = process.env.E2E_PW;
const USER2 = process.env.E2E_USER2, PW2 = process.env.E2E_PW2;
const WEB_PORT = +process.env.E2E_WEB_PORT, PROXY_PORT = +process.env.E2E_PROXY_PORT;
const PHASES = (process.env.E2E_PHASES || 'main,disconnect,roles,coredown').split(',');
const VIEWPORTS = { desktop: { width: +(process.env.E2E_DESKTOP_W || 1280), height: +(process.env.E2E_DESKTOP_H || 800) }, phone360: { width: 360, height: 640 } };

fs.mkdirSync(OUT, { recursive: true });
const results = [];
// Real findings that are filed as backlog cards: reported as GAP (not a run failure) so the script stays repeatable.
const KNOWN_GAPS = {};
let shot = 0;
const sleep = ms => new Promise(r => setTimeout(r, ms));

// ---- reporting helpers --------------------------------------------------------------------------------------------
async function snap(page, vp, name) {
  const dir = path.join(OUT, vp);
  fs.mkdirSync(dir, { recursive: true });
  const file = path.join(dir, String(++shot).padStart(2, '0') + '-' + name.replace(/[^a-z0-9]+/gi, '-') + '.png');
  try { await page.screenshot({ path: file, fullPage: true }); } catch { /* page may be gone */ }
  return path.relative(OUT, file);
}
// No horizontal page scroll (WEB_BLAZOT 5.3 #3): reported as part of every step at every width.
async function overflow(page) {
  try { return await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth); } catch { return 0; }
}
async function step(vp, name, page, fn) {
  const t0 = Date.now();
  let status = 'PASS', note = '';
  try { note = (await fn()) || ''; } catch (e) { status = 'FAIL'; note = String(e.message || e).split('\n')[0].slice(0, 300); }
  const img = await snap(page, vp, name);
  const over = await overflow(page);
  if (vp === 'phone360' && over > 1) { note += ` [horizontal overflow ${over}px at 360px]`; if (status === 'PASS') status = 'WARN'; }
  if (status === 'FAIL' && KNOWN_GAPS[name]) { status = 'GAP'; note += ' [' + KNOWN_GAPS[name] + ']'; }
  results.push({ vp, name, status, note, img, ms: Date.now() - t0 });
  console.log(`${status.padEnd(4)} ${vp.padEnd(8)} ${name}${note ? ' - ' + note : ''}`);
}
const mainText = async page => (await page.locator('main').innerText()).replace(/\s+/g, ' ').trim();
// Inputs bind on change (blur): fill, then Tab.
async function setv(page, sel, val) { await page.fill(sel, val); await page.press(sel, 'Tab'); }
async function expectText(page, text, timeout = 8000) {
  await page.waitForFunction(t => document.body.innerText.includes(t), text, { timeout });
}
async function login(page, user, pw) {
  await page.goto(BASE + '/login');
  await page.fill('#login-name', user);
  await page.fill('#login-password', pw);
  await Promise.all([page.waitForURL('**/character', { timeout: 15000 }), page.click('button[type=submit]')]);
  await page.waitForSelector(`h1:has-text("${user}")`, { timeout: 15000 });   // the Character page's h1 is the name
}
async function logout(page) {
  // The menu is a drawer at every width; Log out is in it.
  await page.click('#mud-menu-button'); await page.waitForSelector('.mud-drawer-wrap.mud-open');
  await Promise.all([page.waitForURL('**/login', { timeout: 15000 }), page.locator('.mud-drawer button:has-text("Log out")').click()]);
}
async function open(page, url, sel) { await page.goto(BASE + url); await page.waitForSelector(sel, { timeout: 15000 }); }

// ---- main happy path ----------------------------------------------------------------------------------------------
async function mainPhase(browser, vp) {
  const tag = vp === 'desktop' ? 'dk' : 'ph';
  const ctx = await browser.newContext({ viewport: VIEWPORTS[vp] });
  const page = await ctx.newPage();
  const errors = [];
  page.on('pageerror', e => errors.push(String(e).slice(0, 200)));
  const roomKey = `e2eroom${tag}`, area = `e2earea${tag}`, full = `${area}.${roomKey}`;

  await step(vp, 'login', page, async () => { await login(page, USER, PW); });
  await step(vp, 'character page', page, async () => {
    await page.waitForSelector(`h1:has-text("${USER}")`, { timeout: 15000 });
    const t = await mainText(page);
    if (!t.includes('Role') || !t.includes('Short description')) throw new Error('character facts missing: ' + t.slice(0, 120));
  });
  await step(vp, 'creator: create room', page, async () => {
    // The Area is a native select of existing areas: make the area first, then create the room in it.
    await open(page, '/creator/areas/new', '#ar-id');
    await setv(page, '#ar-id', area); await setv(page, '#ar-name', `E2E area ${tag}`);
    await page.click('#ar-save'); await page.waitForURL('**/creator/areas', { timeout: 15000 });
    await open(page, '/creator', '#cr-key');
    await page.selectOption('#cr-area', area);
    await setv(page, '#cr-key', roomKey); await setv(page, '#cr-short', `E2E room ${tag}`);
    await setv(page, '#cr-long', 'A room made by the end to end run.');
    await setv(page, '#cr-x', '1'); await setv(page, '#cr-y', '1'); await setv(page, '#cr-z', '0');
    await page.click('#cr-save');
    // Creating returns to the world page of the area, with a Created line that links to the room.
    await page.waitForSelector('#map-created', { timeout: 15000 });
    await page.click('#map-created a:has-text("Edit room")');
    await page.waitForURL(`**/creator/rooms/${full}`, { timeout: 15000 });
    await page.waitForSelector('#re-short');
    return 'created ' + full;
  });
  await step(vp, 'room edit: save', page, async () => {
    await setv(page, '#re-short', `E2E room ${tag} edited`);
    await page.click('#re-save');
    await expectText(page, 'Saved.');   // saving returns to the world page of the room's area, with the notice
    await open(page, `/creator/rooms/${full}`, '#re-short');
    const v = await page.inputValue('#re-short');
    if (v !== `E2E room ${tag} edited`) throw new Error('value not persisted after reload: ' + v);
    return 'persisted across reload';
  });
  await step(vp, 'room edit: world clock fields', page, async () => {
    await open(page, `/creator/rooms/${full}`, '#re-night');
    await setv(page, '#re-night', 'Dark and quiet at night.'); await page.check('#re-outside'); await setv(page, '#re-light', '77');
    await setv(page, '#re-sunset', 'The sun sets e2e.'); await setv(page, '#re-sunrise', 'The sun rises e2e.');
    await page.click('#re-save'); await expectText(page, 'Saved.');
    await open(page, `/creator/rooms/${full}`, '#re-night');
    const v = [await page.inputValue('#re-night'), await page.isChecked('#re-outside'), await page.inputValue('#re-light'), await page.inputValue('#re-sunset'), await page.inputValue('#re-sunrise')];
    if (v.join('|') !== 'Dark and quiet at night.|true|77|The sun sets e2e.|The sun rises e2e.') throw new Error('not persisted: ' + v.join('|'));
  });
  await step(vp, 'room edit: shop and bank room types', page, async () => {
    await open(page, `/creator/rooms/${full}`, '#re-kind');
    await page.selectOption('#re-kind', 'shop'); await page.click('#re-shop-h'); await setv(page, '#re-sell', '130'); await setv(page, '#re-buy', '30');
    await page.click('#re-save'); await expectText(page, 'Saved.');
    await open(page, `/creator/rooms/${full}`, '#re-kind'); await page.click('#re-shop-h');
    if ((await page.inputValue('#re-kind')) !== 'shop' || (await page.inputValue('#re-sell')) !== '130') throw new Error('shop not persisted');
    await page.selectOption('#re-kind', 'bank'); await page.click('#re-save'); await expectText(page, 'Saved.');
    await open(page, `/creator/rooms/${full}`, '#re-kind'); await page.click('#re-bank-h');
    if ((await page.inputValue('#re-kind')) !== 'bank') throw new Error('bank not persisted'); await page.waitForSelector('#re-bank-vault');
  });
  const gen = 'default.x03y02';
  await step(vp, 'generated room: update', page, async () => {
    await open(page, `/creator/rooms/${gen}`, '#re-generated-h');
    await page.click('#re-generated-h');   // the section is closed at first
    await page.click('button:has-text("Update")');
    await expectText(page, 'Updated:', 15000);   // "Updated: N features updated, ..."
    return (await mainText(page)).slice(0, 160);
  });
  await step(vp, 'generated room: regen (confirm)', page, async () => {
    await page.locator('button:has-text("Regen")').first().click();
    await page.waitForSelector('[aria-label="Confirm regen"]');
    await snap(page, vp, 'regen-confirm');
    await page.locator('[aria-label="Confirm regen"] button:has-text("Regen")').click();
    await page.waitForSelector('[aria-label="Confirm regen"]', { state: 'detached', timeout: 15000 });
    await expectText(page, 'Regenerated:', 15000);   // "Regenerated: N room replaced, ..."
    return (await mainText(page)).slice(0, 160);
  });
  await step(vp, 'map view', page, async () => {
    await open(page, '/creator/world?area=default&z=0', 'svg');
    const n = await page.locator('svg a').count();
    if (n < 25) throw new Error(`only ${n} room links in the map`);
    return n + ' room links';
  });
  await step(vp, 'player list', page, async () => {
    await open(page, '/creator/players', 'h1:has-text("Players")');
    await page.waitForSelector(`text=${USER2} >> visible=true`, { timeout: 15000 });
    return 'rows listed';
  });
  await step(vp, 'player edit: save', page, async () => {
    await page.locator(`a[href="/creator/players/${USER2}"]:visible`).first().click();
    await page.waitForSelector('#pe-short');
    await setv(page, '#pe-long', `Edited by the e2e run (${tag}).`);
    await page.click('button:has-text("Save player")');
    await expectText(page, 'Saved.');
  });
  await step(vp, 'player edit: skills', page, async () => {
    await open(page, `/creator/players/${USER2}`, '#pe-skills'); await page.evaluate(() => { document.querySelector('#pe-skills').open = true; });
    const add = page.locator('[id^="pe-skill-"][id$="-add"]').first(); const key = (await add.getAttribute('id')).replace(/^pe-skill-|-add$/g, '');
    await add.click(); await setv(page, `#pe-skill-${key}-level`, '3');
    await page.click('button:has-text("Save player")'); await expectText(page, 'Saved.');
    await open(page, `/creator/players/${USER2}`, '#pe-skills'); await page.evaluate(() => { document.querySelector('#pe-skills').open = true; });
    if ((await page.inputValue(`#pe-skill-${key}-level`)) !== '3') throw new Error(`skill ${key} not persisted at level 3`);
  });
  await step(vp, 'modules page', page, async () => {
    await open(page, '/creator/modules', 'h1:has-text("Modules")');
    return (await mainText(page)).includes('No modules found') ? 'loads; no module executables in this run' : 'loads with modules';
  });
  // A terrain entry belongs to a terrain type of an area; saving returns to that area's terrain types list.
  const tid = `e2e-${tag}`, terr = 'default.forest';
  await step(vp, 'terrain: create', page, async () => {
    await open(page, '/creator/terrain/edit?kind=fragment&area=default&terrain=' + terr, '#te-id');
    await setv(page, '#te-id', tid);
    await setv(page, '#te-slot', 'ground'); await setv(page, '#te-text', 'Created by the e2e run.');
    await page.click('#te-save');
    await page.waitForURL('**/creator/terrain-types?area=default', { timeout: 15000 });
    await expectText(page, 'Saved.');
  });
  await step(vp, 'terrain: edit', page, async () => {
    await open(page, `/creator/terrain/edit?kind=fragment&id=${tid}`, '#te-text');
    await setv(page, '#te-text', 'Edited by the e2e run.');
    await page.click('#te-save');
    await page.waitForURL('**/creator/terrain-types?area=default', { timeout: 15000 });
    await expectText(page, 'Saved.');
    await open(page, `/creator/terrain/edit?kind=fragment&id=${tid}`, '#te-text');
    if ((await page.inputValue('#te-text')) !== 'Edited by the e2e run.') throw new Error('edit not persisted');
  });
  await step(vp, 'terrain: delete', page, async () => {
    await open(page, `/creator/terrain?area=default&terrain=${terr}&tab=fragment`, '#tl-fragments');
    const row = page.locator(`:is(tr, li):has-text("${tid}")`);   // the table row on a wide screen, the card under 600px
    await row.locator('button:has-text("Delete"):visible').click();
    await page.waitForSelector('[aria-label="Confirm delete"]');
    await page.locator('[aria-label="Confirm delete"] button:has-text("Delete")').click();
    await page.waitForFunction(i => !document.querySelector('#tl-fragments').innerText.includes(i), tid, { timeout: 15000 });
  });
  await step(vp, 'npc template: create', page, async () => {
    await open(page, `/creator/npcs/edit?area=${area}`, '#npc-local');
    await setv(page, '#npc-local', `e2enpc${tag}`); await setv(page, '#npc-short', 'an e2e guard'); await setv(page, '#npc-long', 'A guard made by the e2e run.');
    await page.click('#npc-save'); await page.waitForURL(`**/creator/npcs?area=${area}`, { timeout: 15000 });
    await expectText(page, 'NPC template created.');
  });
  await step(vp, 'item template: kinds', page, async () => {
    for (const kind of ['food', 'torch', 'weapon']) {   // a pouch or knapsack also needs a capacity
      await open(page, `/creator/items/edit?area=${area}`, '#it-kind'); await page.selectOption('#it-kind', kind);
      await setv(page, '#it-local', `e2e${kind}${tag}`); await setv(page, '#it-short', `an e2e ${kind}`); await setv(page, '#it-long', `A ${kind} made by the e2e run.`);
      await page.click('#it-save'); await page.waitForURL(`**/creator/items?area=${area}`, { timeout: 15000 }); await expectText(page, 'Item template created.');
    }
  });
  await step(vp, 'password change (and back)', page, async () => {
    const tmp = PW + 'x9';
    await open(page, '/account/password', '#pw-current');
    await setv(page, '#pw-current', PW); await setv(page, '#pw-new', tmp); await setv(page, '#pw-confirm', tmp);
    await page.click('button:has-text("Change password")');
    await page.waitForSelector('[role=status]', { timeout: 15000 });
    const msg = await page.locator('[role=status]').innerText();
    await setv(page, '#pw-current', tmp); await setv(page, '#pw-new', PW); await setv(page, '#pw-confirm', PW);
    await page.click('button:has-text("Change password")');
    await page.waitForFunction(() => document.querySelector('[role=status]'), null, { timeout: 15000 });
    return msg.slice(0, 80);
  });
  await step(vp, 'logout', page, async () => {
    await logout(page);
    const r = await page.goto(BASE + '/character');
    if (!/login/.test(page.url())) throw new Error('/character reachable after logout: ' + page.url());
  });
  if (errors.length) results.push({ vp, name: 'browser page errors', status: 'WARN', note: errors.slice(0, 3).join(' | '), img: '', ms: 0 });
  await ctx.close();
}

// ---- a TCP proxy that can be severed --------------------------------------------------------------------------------
function makeProxy() {
  const sockets = new Set();
  let paused = false;
  const server = net.createServer(c => {
    if (paused) { c.destroy(); return; }
    const up = net.connect(WEB_PORT, '127.0.0.1');
    sockets.add(c); sockets.add(up);
    const done = () => { c.destroy(); up.destroy(); sockets.delete(c); sockets.delete(up); };
    c.on('error', done); up.on('error', done); c.on('close', done); up.on('close', done);
    c.pipe(up); up.pipe(c);
  });
  return {
    listen: () => new Promise(r => server.listen(PROXY_PORT, '127.0.0.1', r)),
    sever: () => { for (const s of sockets) s.destroy(); sockets.clear(); },
    pause: v => { paused = v; },
    close: () => { for (const s of sockets) s.destroy(); server.close(); },
  };
}

async function disconnectPhase(browser, vp) {
  const proxy = makeProxy(); await proxy.listen();
  const ctx = await browser.newContext({ viewport: VIEWPORTS[vp] });
  const page = await ctx.newPage();
  const url = p => `http://127.0.0.1:${PROXY_PORT}${p}`;
  const key = 'e2edisc' + (vp === 'desktop' ? 'dk' : 'ph'), area = key;
  await page.goto(url('/login'));
  await page.fill('#login-name', USER); await page.fill('#login-password', PW);
  await Promise.all([page.waitForURL('**/character'), page.click('button[type=submit]')]);
  // The room's area must exist (the Area field is a select of areas).
  await page.goto(url('/creator/areas/new')); await page.waitForSelector('#ar-id');
  await setv(page, '#ar-id', area); await setv(page, '#ar-name', 'E2E disconnect area');
  await Promise.all([page.waitForURL('**/creator/areas'), page.click('#ar-save')]);
  await page.goto(url('/creator')); await page.waitForSelector('#cr-key');
  await setv(page, '#cr-key', key); await setv(page, '#cr-short', 'Typed before the drop');
  await setv(page, '#cr-long', 'Long text typed before the drop.');
  // The server saves the draft to localStorage after it has handled each change event, so the text appearing there proves it arrived before the cut.
  await page.waitForFunction(() => Object.keys(localStorage).some(k => k.startsWith('draft:') && localStorage.getItem(k).includes('Long text typed before the drop.')), null, { timeout: 15000 });
  const vals = () => page.evaluate(() => ['#cr-key', '#cr-short', '#cr-long'].map(s => document.querySelector(s)?.value));
  const state = () => page.evaluate(() => document.getElementById('components-reconnect-modal')?.className || '');

  await step(vp, 'disconnect: banner shows and mutating buttons disabled', page, async () => {
    proxy.pause(true); proxy.sever();
    await page.waitForFunction(() => /components-reconnect-(show|failed|rejected)/.test(document.getElementById('components-reconnect-modal')?.className || ''), null, { timeout: 15000 });
    const disabled = await page.locator('button.mud-save').first().isDisabled();
    const visible = await page.locator('#components-reconnect-modal').isVisible();
    if (!visible) throw new Error('reconnect banner not visible, class=' + await state());
    if (!disabled) throw new Error('Create room button not disabled while reconnecting');
    return 'class=' + await state();
  });
  await step(vp, 'disconnect: reconnect keeps input', page, async () => {
    proxy.pause(false);
    // Blazor retries on its own schedule; press Retry if it gave up.
    const deadline = Date.now() + 40000;
    while (Date.now() < deadline) {
      const cls = await state();
      if (!/components-reconnect-(show|failed|rejected)/.test(cls)) break;
      if (/failed/.test(cls)) { await page.click('#mud-retry').catch(() => { }); }
      await sleep(1000);
    }
    const cls = await state();
    if (/rejected/.test(cls)) throw new Error('circuit was rejected (lost); input would be gone. class=' + cls);
    if (/components-reconnect-(show|failed)/.test(cls)) throw new Error('did not reconnect: ' + cls);
    const v = await vals();
    if (v[0] !== key || v[1] !== 'Typed before the drop' || !v[2].startsWith('Long text')) throw new Error('input lost: ' + JSON.stringify(v));
    if (await page.locator('button.mud-save').first().isDisabled()) throw new Error('Create room still disabled after reconnect');
    return 'same circuit resumed, all three fields intact';
  });
  await step(vp, 'disconnect: save works after reconnect', page, async () => {
    await page.selectOption('#cr-area', area);
    await page.click('#cr-save');
    await page.waitForSelector('#map-created', { timeout: 15000 });
    await expectText(page, `Created ${area}.${key}`);
  });
  await ctx.close(); proxy.close();
}

// ---- role lowered mid-circuit ---------------------------------------------------------------------------------------
async function rolesPhase(browser, vp) {
  const ctxA = await browser.newContext({ viewport: VIEWPORTS[vp] });
  const ctxB = await browser.newContext({ viewport: VIEWPORTS[vp] });
  const admin = await ctxA.newPage(), victim = await ctxB.newPage();
  await login(victim, USER2, PW2);
  // The player pages are admin-only now: the creator-level pages stand in (Modules for the menu, a room editor for the core call).
  await open(victim, '/creator/modules', 'h1:has-text("Modules")');
  await step(vp, 'roles: creator sees creator navigation', victim, async () => {
    if (!(await victim.locator('nav a[href="/creator/world"]').count())) throw new Error('no World link for a creator');
  });
  await login(admin, USER, PW);
  await step(vp, 'roles: admin lowers the creator to player', admin, async () => {
    await open(admin, `/creator/players/${USER2}`, '#pe-role');
    await admin.selectOption('#pe-role', 'Player');
    await admin.click('button:has-text("Save player")');
    await expectText(admin, 'Saved.');
  });
  await step(vp, 'roles: stale circuit call is refused by core', victim, async () => {
    await victim.evaluate(() => window.Blazor.navigateTo('/creator/rooms/default.hall'));   // inside the old circuit
    await victim.waitForFunction(() => document.body.innerText.length > 0, null, { timeout: 5000 });
    await sleep(1500);
    const editable = await victim.locator('#re-short').count();
    if (editable) throw new Error('a lowered role could still open the room editor before revalidation');
    return (await mainText(victim)).slice(0, 140);
  });
  await step(vp, 'roles: within one revalidation interval creator UI is gone', victim, async () => {
    await victim.waitForFunction(() => !document.querySelector('nav a[href="/creator/world"]'), null, { timeout: 60000 });
    return (await mainText(victim)).slice(0, 140);
  });
  await step(vp, 'roles: creator pages now refused after navigation', victim, async () => {
    // Core ended the old session when the role changed; a fresh login as the now plain player must not reach creator pages.
    await login(victim, USER2, PW2);
    await victim.goto(BASE + '/creator/modules'); await sleep(2500);
    const t = await mainText(victim);
    if (/No modules found|Requests are queued/.test(t)) throw new Error('modules page still served to a player');
    return t.slice(0, 140);
  });
  // put the account back for later runs
  await open(admin, `/creator/players/${USER2}`, '#pe-role').catch(() => { });
  await ctxA.close(); await ctxB.close();
}

// ---- core stopped mid-session ---------------------------------------------------------------------------------------
async function coreDownPhase(browser, vp) {
  const ctx = await browser.newContext({ viewport: VIEWPORTS[vp] });
  const page = await ctx.newPage();
  await login(page, USER, PW);
  await open(page, '/creator/players', 'h1:has-text("Players")');
  execSync(process.env.E2E_CORE_STOP, { stdio: 'inherit' });
  await step(vp, 'core down: an action shows the fixed unreachable sentence', page, async () => {
    await page.fill('#pl-q', 'ee');   // the filter applies as you type, which asks core
    await expectText(page, 'The game is not reachable right now', 15000);
  });
  await step(vp, 'core down: shared core-down banner on an idle page', page, async () => {
    // WEB_BLAZOR 3.1 / 7.2 promise a shell banner while core is unavailable. Look on a page that made no call.
    // Navigate INSIDE the circuit: a full page load while core is down is an anonymous request by design (cookie kept).
    // The Change password page makes no call to core (the Character page does, and would show its own sentence).
    await page.evaluate(() => window.Blazor.navigateTo('/account/password')); await page.waitForSelector('#pw-current'); await sleep(35000);
    const t = await page.evaluate(() => document.body.innerText);
    if (!/not reachable/i.test(t)) throw new Error('no core-down banner on an idle signed-in page (only per-action sentences exist)');
  });
  await step(vp, 'core down: user is not signed out while core is away', page, async () => {
    await sleep(2000);
    if (/login/.test(page.url())) throw new Error('signed out while core was down');
    await page.waitForSelector(`#pw-current`);
    await page.waitForSelector(`a.mud-username:has-text("${USER}")`);
  });
  execSync(process.env.E2E_CORE_START, { stdio: 'inherit' });
  await step(vp, 'core restarted: state observed after the revalidation window', page, async () => {
    // Observation, not a claim that the session ends: wait past one 30 s revalidation, then report where the page is.
    await sleep(40000);
    const path = new URL(page.url()).pathname;
    const text = await page.evaluate(() => document.body.innerText);
    if (path === '/login') return 'session ended: now at /login';
    if (await page.locator(`a.mud-username:has-text("${USER}")`).count()) return 'still signed in at ' + path + ' (session not ended)';
    throw new Error('unexpected state at ' + path + ': ' + text.slice(0, 80));
  });
  await ctx.close();
}

// ---- map with and without mobile.css (stale stylesheet simulation) -----------------------------------------------
async function mapCssPhase(browser, vp) {
  const ctx = await browser.newContext({ viewport: VIEWPORTS[vp] });
  const page = await ctx.newPage();
  await step(vp, 'login', page, async () => {
    await page.goto(BASE + '/login');
    await page.fill('#login-name', USER);
    await page.fill('#login-password', PW);
    await Promise.all([page.waitForURL('**/character', { timeout: 15000 }), page.click('button[type=submit]')]);
  });
  const measure = () => page.evaluate(() => {
    const first = document.querySelector('a.mud-room')?.getAttribute('data-room');
    const arrows = [...document.querySelectorAll(`[data-room-of="${first}"]`)];
    const rect = document.querySelector(`a[data-room="${first}"] rect`).getBoundingClientRect();
    const out = arrows.map(a => {
      const t = a.querySelector('text'), c = a.querySelector('circle');
      const tb = t.getBoundingClientRect();
      return { dir: a.getAttribute('data-arrow'), glyph: t.textContent, textFill: getComputedStyle(t).fill, textSize: getComputedStyle(t).fontSize,
        hitFill: c ? getComputedStyle(c).fill : null, hitR: c ? c.getBoundingClientRect().width / 2 : null,
        cx: Math.round(tb.x + tb.width / 2 - rect.x), cy: Math.round(tb.y + tb.height / 2 - rect.y),
        inside: tb.x >= rect.x && tb.right <= rect.right && tb.y >= rect.y && tb.bottom <= rect.bottom };
    });
    return { room: first, box: [Math.round(rect.width), Math.round(rect.height)], arrows: out };
  });
  // 'old' = the markup of the release before the fallback attributes (what the owner's phone got with a stale stylesheet): the
  // attributes are stripped in the page, and the stylesheet is empty.
  for (const variant of ['styled', 'no-css', 'old-markup-no-css']) {
    const blocked = variant !== 'styled';
    const name = 'map-' + variant;
    await step(vp, name, page, async () => {
      if (blocked && variant === 'no-css' || variant === 'old-markup-no-css') await page.route('**/css/mobile.css*', r => r.fulfill({ status: 200, contentType: 'text/css', body: '' }));
      await open(page, '/creator/world?area=default&z=0', 'svg a.mud-room');
      await page.waitForTimeout(800);
      if (variant === 'old-markup-no-css') {
        await page.evaluate(() => {
          document.querySelectorAll('.mud-arrow-hit').forEach(c => { c.removeAttribute('fill'); c.removeAttribute('stroke'); });
          document.querySelectorAll('.mud-arrow text').forEach(t => { t.removeAttribute('fill'); t.removeAttribute('font-weight'); });
          document.querySelectorAll('.mud-arrow').forEach(g => g.removeAttribute('style'));
        });
      }
      // Zoom the view box onto the first room and its arrows so they are legible.
      await page.evaluate(() => {
        const r = document.querySelector('a.mud-room rect'); const svg = document.querySelector('.mud-map svg');
        const x = +r.getAttribute('x'), y = +r.getAttribute('y'), w = +r.getAttribute('width'), h = +r.getAttribute('height');
        svg.setAttribute('viewBox', `${x - 40} ${y - 40} ${w + 80} ${h + 80}`);
      });
      await page.waitForTimeout(300);
      const m = await measure();
      fs.writeFileSync(path.join(OUT, `${name}-${vp}.json`), JSON.stringify(m, null, 1));
      await page.locator('.mud-map').screenshot({ path: path.join(OUT, `${name}-${vp}-map.png`) });
      await page.screenshot({ path: path.join(OUT, `${name}-${vp}-page.png`) });
      return `${m.arrows.length} arrows; hit fills ${[...new Set(m.arrows.map(a => a.hitFill))].join(' / ')}; glyph fills ${[...new Set(m.arrows.map(a => a.textFill))].join(' / ')}`;
    });
    if (blocked) await page.unroute('**/css/mobile.css*');
  }
  await ctx.close();
}

// ---- world rename, Areas menu section, area pages (card worldnav) -----------------------------------------------------
async function worldNavPhase(browser, vp) {
  const ctx = await browser.newContext({ viewport: VIEWPORTS[vp] });
  const page = await ctx.newPage();
  const shotsDir = path.join(OUT, 'worldnav');
  fs.mkdirSync(shotsDir, { recursive: true });
  const shotTo = async name => { await page.screenshot({ path: path.join(shotsDir, `${vp}-${name}.png`) }); };
  const openMenu = async () => { await page.click('#mud-menu-button'); await page.waitForSelector('.mud-drawer-wrap.mud-open'); await page.waitForTimeout(400); };
  // Own login (the shared login helper also waits for the Character page's h1).
  await step(vp, 'worldnav: login', page, async () => {
    await page.goto(BASE + '/login'); await page.fill('#login-name', USER); await page.fill('#login-password', PW);
    await Promise.all([page.waitForURL('**/character', { timeout: 15000 }), page.click('button[type=submit]')]);
  });
  await step(vp, 'worldnav: old /creator/map redirects to /creator/world, query kept', page, async () => {
    await page.goto(BASE + '/creator/map?area=temple&z=0');
    await page.waitForURL('**/creator/world?area=temple&z=0', { timeout: 15000 });
    await page.waitForSelector('h1:has-text("World")', { timeout: 20000 });
    if ((await page.locator('h1').first().innerText()).trim() !== 'World') throw new Error('h1 is not World');
    return page.url().replace(BASE, '');
  });
  await step(vp, 'worldnav: new area page with the pinned Save bar', page, async () => {
    await open(page, '/creator/areas/new', '#ar-id');
    const bar = await page.locator('.mud-pinbar').boundingBox();
    const vh = page.viewportSize().height;
    if (!bar || Math.abs(bar.y + bar.height - vh) > 2) throw new Error('save bar not pinned to the bottom: ' + JSON.stringify(bar));
    await shotTo('new-area');
    return 'bar bottom ' + Math.round(bar.y + bar.height) + ' of ' + vh;
  });
  // Create 9 areas through the page (so the menu has 10 with default): the plus of the menu leads here.
  for (let i = 1; i <= 9; i++) {
    await step(vp, `worldnav: create area wn${i}`, page, async () => {
      await open(page, '/creator/areas/new', '#ar-id');
      await setv(page, '#ar-id', `wn${vp === 'desktop' ? 'd' : 'p'}${i}`); await setv(page, '#ar-name', `World nav area ${i} with a rather long display name`);
      await page.click('#ar-save');
      await page.waitForURL('**/creator/areas', { timeout: 15000 });
      await expectText(page, 'Area created.');
    });
  }
  await step(vp, 'worldnav: drawer collapsed (all areas closed, plus visible)', page, async () => {
    await open(page, '/creator', '#cr-key');
    await openMenu();
    const heads = await page.$$eval('.mud-nav-heading', els => els.map(e => e.innerText.trim()));
    if (heads.join(',') !== 'Player,Creator,Areas,Admin' && heads.join(',') !== 'PLAYER,CREATOR,AREAS,ADMIN') throw new Error('headings: ' + heads.join(','));
    const open_ = await page.$$eval('.mud-drawer button[aria-expanded], .mud-nav-arrow, .mud-nav-arealinks', e => e.length);
    if (open_ !== 0) throw new Error('disclosure markup left in the drawer: ' + open_);
    const plus = await page.locator('#mud-nav-newarea').boundingBox();
    if (plus.width < 44 || plus.height < 44) throw new Error('plus target ' + plus.width + 'x' + plus.height);
    await shotTo('drawer-collapsed');
    return heads.join(',') + '; plus ' + Math.round(plus.width) + 'x' + Math.round(plus.height);
  });
  await step(vp, 'worldnav: each area is a plain link (44px, no overflow, the drawer scrolls inside itself)', page, async () => {
    const links = await page.$$eval('.mud-nav-arealink', els => els.map(a => ({ href: a.getAttribute('href'), h: a.getBoundingClientRect().height, tag: a.tagName })));
    if (links.length < 10) throw new Error('area links: ' + links.length);
    if (links.some(l => l.tag !== 'A' || !l.href.startsWith('/creator/areas/edit?id='))) throw new Error('bad area link: ' + JSON.stringify(links.find(l => l.tag !== 'A' || !l.href.startsWith('/creator/areas/edit?id='))));
    if (links.some(l => l.h < 43.5)) throw new Error('target under 44px: ' + Math.min(...links.map(l => l.h)));
    const over = await page.evaluate(() => { const d = document.querySelector('.mud-drawer'); return d.scrollWidth - d.clientWidth; });
    if (over > 1) throw new Error('drawer overflows horizontally by ' + over);
    const scrolls = await page.evaluate(() => { const d = document.querySelector('.mud-drawer'); return getComputedStyle(d).overflowY + ' ' + (d.scrollHeight > d.clientHeight); });
    await shotTo('drawer-area-links');
    return links.length + ' links; drawer overflowY/scrollable ' + scrolls;
  });
  await step(vp, 'worldnav: Tab trap cycles inside the drawer', page, async () => {
    for (let i = 0; i < 60; i++) { await page.keyboard.press('Tab'); }
    const inside = await page.evaluate(() => document.getElementById('mud-menu').contains(document.activeElement));
    if (!inside) throw new Error('focus escaped the drawer');
    return 'ok';
  });
  await step(vp, 'worldnav: an area link opens its edit page, closes the drawer and is marked current', page, async () => {
    const first = page.locator('.mud-nav-arealink').nth(2);
    const href = await first.getAttribute('href');
    await first.click();
    await page.waitForURL('**' + href, { timeout: 15000 });
    await page.waitForSelector('#ar-g-items');
    if (await page.locator('.mud-drawer-wrap.mud-open').count()) throw new Error('drawer stayed open');
    await openMenu();
    const cur = await page.$$eval('.mud-drawer a.mud-nav-arealink[aria-current="page"]', e => e.map(a => a.getAttribute('href')));
    if (cur.join() !== href) throw new Error('current: ' + cur.join() + ' expected ' + href);
    await shotTo('drawer-current-area');
    await page.keyboard.press('Escape');
    return 'current link marked: ' + href;
  });
  await step(vp, 'worldnav: edit area page groups collapsed, then one open', page, async () => {
    await open(page, '/creator/areas/edit?id=default', '#ar-g-items');
    const titles = await page.$$eval('details[id^="ar-g-"] > summary', els => els.map(s => s.innerText.replace(/\s+/g, ' ').trim()));
    if (titles.length !== 5) throw new Error('groups: ' + titles.join('|'));
    const openCount = await page.$$eval('details[id^="ar-g-"][open]', e => e.length);
    if (openCount !== 0) throw new Error('groups open by default: ' + openCount);
    const arrows = await page.$$eval('details[id^="ar-g-"] > summary', els => els.map(s => { const a = getComputedStyle(s, '::before'); const r = s.getBoundingClientRect(); const t = s.querySelector('.mud-itemgroup-title').getBoundingClientRect(); return a.content !== 'none' && t.left > r.left && Math.abs((t.top + t.height / 2) - (r.top + r.height / 2)) < 8; }));
    if (arrows.some(x => !x)) throw new Error('arrow not left of the label on its line: ' + arrows.join());
    await shotTo('area-edit-collapsed');
    await page.click('#ar-g-items > summary');
    await page.waitForTimeout(200);
    const btns = await page.$$eval('#ar-g-items .mud-btn-block', els => els.map(b => ({ t: b.innerText.trim(), w: b.getBoundingClientRect().width, h: b.getBoundingClientRect().height })));
    const body = await page.evaluate(() => document.querySelector('#ar-g-items .mud-section-body').getBoundingClientRect().width);
    if (btns.length !== 2 || btns.some(b => b.w < body - 30 || b.h < 43.5)) throw new Error('buttons: ' + JSON.stringify(btns) + ' body ' + body);
    const over = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
    if (over > 0) throw new Error('horizontal scroll ' + over);
    await shotTo('area-edit-one-open');
    return titles.join(' / ') + '; ' + btns.map(b => b.t).join(', ');
  });
  await step(vp, 'worldnav: a new item template saves back to the area list with the notice', page, async () => {
    await open(page, '/creator/items/edit?area=default', '#it-form');
    await setv(page, '#it-local', 'e2e_loaf' + (vp === 'desktop' ? 'd' : 'p'));
    await setv(page, '#it-short', 'a loaf of bread'); await setv(page, '#it-long', 'A crusty loaf.');
    // Equipment section: closed at first, then weight hint, hands, wearable and slots.
    if (await page.$eval('#it-equipment', d => d.open)) { throw new Error('the Equipment section should start closed'); }
    await page.click('#it-equipment > summary');
    await setv(page, '#it-weight', '350');
    await expectText(page, '= 2 lb 3 oz');
    await page.selectOption('#it-hands', '1');
    await page.check('#it-wearable');
    await page.waitForSelector('#it-slots');
    await setv(page, '#it-slots', 'torso armor\narms');
    await shotTo('item-equipment-open');
    await page.click('#it-save');
    await page.waitForURL('**/creator/items?area=default', { timeout: 15000 });
    await expectText(page, 'Item template created.');
    await page.click('details[data-area="default"] > summary');
    await expectText(page, 'Weight 2 lb 3 oz; one-handed; worn on torso armor, arms');
    await shotTo('item-saved-returns-to-list');
    return 'on the list: ' + page.url().replace(BASE, '');
  });
  await step(vp, 'worldnav: terrain types list, items, npcs, seed maps pages', page, async () => {
    const at = async (url, sel) => { try { await open(page, url, sel); } catch (e) { throw new Error(url + ' waiting for ' + sel + ': ' + String(e.message).split('\n')[0]); } };
    await at('/creator/terrain-types?area=default', '#tt-new');
    await shotTo('terrain-types');
    await at('/creator/items?area=default', '#it-new');
    await expectText(page, 'Area:');
    await at('/creator/npcs?area=default', '#npc-notice');
    await at('/creator/seed-maps?area=default', '#area-line');   // was #sm-notice, which only exists after a save or delete since the seed map pages replaced the stub
    await shotTo('seed-maps');
    await at('/creator/terrain-types?area=nope', '#area-unknown');
    return 'ok';
  });
  await step(vp, 'worldnav: edit area page', page, async () => {
    await open(page, `/creator/areas/edit?id=wn${vp === 'desktop' ? 'd' : 'p'}1`, '#ar-name');
    await setv(page, '#ar-desc', 'edited by the e2e run');
    await page.click('#ar-save');
    await page.waitForURL('**/creator/areas', { timeout: 15000 });
    await expectText(page, 'Area saved.');
    return 'saved, back on the hub';
  });
  await ctx.close();
}

// ---- live filters: typing in the box changes what is listed (card behaviorspage2) -----------------------------------------
async function filtersPhase(browser, vp) {
  const ctx = await browser.newContext({ viewport: VIEWPORTS[vp] });
  const page = await ctx.newPage();
  const shotsDir = path.join(OUT, 'filters');
  fs.mkdirSync(shotsDir, { recursive: true });
  const slug = s => s.replace(/\W+/g, '-');
  page.on('console', m => { if (m.type() === 'error' || m.type() === 'warning') console.log('  [console ' + m.type() + '] ' + m.text().slice(0, 200)); });
  page.on('pageerror', e => console.log('  [pageerror] ' + String(e.message).slice(0, 200)));
  const shotTo = async name => { await page.screenshot({ path: path.join(shotsDir, `${vp}-${name}.png`), fullPage: true }); };
  await step(vp, 'filters: login', page, async () => {
    await page.goto(BASE + '/login'); await page.fill('#login-name', USER); await page.fill('#login-password', PW);
    await Promise.all([page.waitForURL('**/character', { timeout: 15000 }), page.click('button[type=submit]')]);
  });
  const visibleRows = rowSel => page.locator(rowSel).evaluateAll(els => els.filter(e => e.offsetParent !== null).length);
  const statusOf = inputSel => page.locator(inputSel + '-status [role=status]').innerText().then(t => t.trim());
  // Types like a user (real key events), waits past the debounce, reads the live-region count and the visible row count.
  const countOf = t => { const m = /^(\d+)/.exec(t); return m ? +m[1] : -1; };
  const typeAndRead = async (inputSel, statusSel, text, rowSel) => {
    await page.click(inputSel); await page.fill(inputSel, ''); await page.type(inputSel, text, { delay: 40 });
    await page.waitForTimeout(1200);
    return { status: await statusOf(statusSel), rows: await visibleRows(rowSel) };
  };
  // The filter must change what is listed: the live-region count follows the typed text (no match -> 0; a matching text -> 1 or more, at most the unfiltered count).
  // statusSel is the filter whose live region carries the count (terrain: the tag box).
  const check = async (name, url, inputSel, statusSel, rowSel, text) => {
    await step(vp, 'filters: ' + name, page, async () => {
      await open(page, url, inputSel);
      await page.waitForTimeout(800);
      const before = { status: await statusOf(statusSel), rows: await visibleRows(rowSel) };
      const none = await typeAndRead(inputSel, statusSel, 'zzzqqxx', rowSel);
      await shotTo(slug(name) + '-nomatch');
      if (none.status === before.status && none.rows === before.rows) throw new Error(`nothing changed (before ${JSON.stringify(before)}, after ${JSON.stringify(none)})`);
      if (countOf(none.status) !== 0) throw new Error(`no-match text shows "${none.status}"`);
      let note = `before "${before.status}" (${before.rows} visible rows); no match -> "${none.status}" (${none.rows} rows)`;
      if (text) {
        const some = await typeAndRead(inputSel, statusSel, text, rowSel);
        await shotTo(slug(name) + '-match');
        if (countOf(some.status) < 1 || countOf(some.status) > countOf(before.status)) throw new Error(`"${text}" shows "${some.status}" (before "${before.status}")`);
        note += `; "${text}" -> "${some.status}" (${some.rows} rows)`;
      }
      return note;
    });
  };
  // Arrow rule: the arrow (summary::before) is first in a row, so the label starts to its right on the first line; a count stays at the right end.
  const arrowCheck = async (label, sel, titleSel, countSel) => {
    const m = await page.locator(sel).first().evaluate((det, a) => {
      const s = det.querySelector(':scope > summary'), cs = getComputedStyle(s), t = s.querySelector(a.t).getBoundingClientRect(), r = s.getBoundingClientRect();
      const c = a.c ? s.querySelector(a.c).getBoundingClientRect() : null;
      return { display: cs.display, dir: cs.flexDirection, pad: parseFloat(cs.paddingLeft), titleLeft: t.left - r.left, titleTop: t.top - r.top, countRight: c ? r.right - c.right : null, countLeft: c ? c.left - r.left : null };
    }, { t: titleSel, c: countSel });
    if (m.display !== 'flex' || m.dir !== 'row') throw new Error(label + ': summary is ' + m.display + ' ' + m.dir);
    if (m.titleLeft < m.pad + 8) throw new Error(label + ': the label starts at ' + Math.round(m.titleLeft) + 'px, not after the left arrow');
    if (m.titleTop > 30) throw new Error(label + ': the label is not on the first line (' + Math.round(m.titleTop) + 'px down)');
    if (m.countRight !== null && (m.countRight > m.pad + 2 || m.countLeft < m.titleLeft)) throw new Error(label + ': the count is not at the right end');
    return `${label}: label ${Math.round(m.titleLeft)}px from the left, ${Math.round(m.titleTop)}px from the top` + (m.countRight !== null ? `, count ${Math.round(m.countRight)}px from the right` : '');
  };
  await step(vp, 'arrows: behaviors page (group + entry summaries) and the screenshots', page, async () => {
    await open(page, '/creator/behaviors', '#bh-filter');
    await page.waitForTimeout(500);
    const notes = [await arrowCheck('group', 'details.mud-bh-group', '.mud-itemgroup-title', '.mud-itemgroup-count'), await arrowCheck('entry', 'details.mud-bh', '.mud-bh-title', null)];
    await shotTo('behaviors-groups');
    await page.locator('details.mud-bh summary').nth(2).click();
    await page.waitForTimeout(300);
    await shotTo('behaviors-expanded-with-path');
    const file = (await page.locator('details.mud-bh[open] .mud-bh-file').first().innerText()).trim();
    if (!/MUD\.Core\/Components\/\w+\.cs/.test(file)) throw new Error('no file path in the expanded entry: ' + file);
    const groupsText = await page.locator('details.mud-bh-group > summary .mud-itemgroup-title').allInnerTexts();
    return notes.join('; ') + '; ' + file.replace(/\s+/g, ' ') + '; groups: ' + groupsText.map(t => t.replace(/\s+/g, ' ').trim()).join(' | ');
  });
  await step(vp, 'arrows: item template list group', page, async () => {
    await open(page, '/creator/items', '#it-filter');
    await page.waitForTimeout(500);
    const note = await arrowCheck('item group', 'details.mud-itemgroup', '.mud-itemgroup-title', '.mud-itemgroup-count');
    await page.locator('details.mud-itemgroup summary').first().click();
    await page.waitForTimeout(300);
    await shotTo('item-templates-group');
    return note;
  });
  await check('behaviors', '/creator/behaviors', '#bh-filter', '#bh-filter', '.mud-bh', 'secret');
  await check('players', '/creator/players', '#pl-q', '#pl-q', '.mud-table tbody tr', 'eeto');
  await check('item templates', '/creator/items', '#it-filter', '#it-filter', '.mud-itemgroup', '');
  await check('terrain', '/creator/terrain', '#tl-text', '#tl-tag', '.mud-table tbody tr', 'a');
  await ctx.close();
}

// ---- vertical rhythm (WEB_BLAZOR.md "Website UI guidelines": 20px between top-level blocks) --------------------------------------
// For every page in E2E_SPACING_PAGES (JSON [[name, url], ...]): the top-level blocks of <main> (a <form> only groups fields, so it is looked
// through), in document order, and the measured distance from each block to the next (getBoundingClientRect). E2E_CSS_FILE serves that
// stylesheet instead of the published one, so one running site gives the "before" and "after" tables. Writes spacing-<viewport>.json to OUT
// and fails when a block that is not a heading or a status line sits closer or farther than 20px above a section.
async function spacingPhase(browser, vp) {
  const ctx = await browser.newContext({ viewport: VIEWPORTS[vp] });
  const page = await ctx.newPage();
  if (process.env.E2E_CSS_FILE) {
    const css = fs.readFileSync(process.env.E2E_CSS_FILE, 'utf8');
    await page.route('**/css/mobile.css*', r => r.fulfill({ status: 200, contentType: 'text/css', body: css }));
  }
  const shotsDir = path.join(OUT, 'spacing'); fs.mkdirSync(shotsDir, { recursive: true });
  await step(vp, 'spacing: login', page, async () => {
    await page.goto(BASE + '/login'); await page.fill('#login-name', USER); await page.fill('#login-password', PW);
    await Promise.all([page.waitForURL('**/character', { timeout: 15000 }), page.click('button[type=submit]')]);
  });
  const pages = JSON.parse(process.env.E2E_SPACING_PAGES || '[]');
  const report = [];
  for (const [name, url] of pages) {
    await step(vp, 'spacing: ' + name, page, async () => {
      await page.goto(BASE + url);
      await page.waitForSelector('main h1', { timeout: 15000 });
      await page.waitForFunction(() => !document.querySelector('main .mud-loading'), null, { timeout: 15000 }).catch(() => { });
      await page.waitForTimeout(2500);
      const gaps = await page.evaluate(() => {
        const label = e => e.tagName.toLowerCase() + (e.id ? '#' + e.id : '') + [...e.classList].map(c => '.' + c).join('');
        const blocks = [];
        const walk = el => { for (const c of el.children) { if (c.tagName === 'FORM' || c.classList.contains('mud-login')) { walk(c); } else { blocks.push(c); } } };
        walk(document.querySelector('main'));
        const shown = blocks.filter(e => { const r = e.getBoundingClientRect(); const cs = getComputedStyle(e); return r.height > 0 && cs.position !== 'fixed'; });
        const rows = [];
        for (let i = 1; i < shown.length; i++) {
          const a = shown[i - 1], b = shown[i];
          rows.push({ prev: label(a), next: label(b), gap: Math.round((b.getBoundingClientRect().top - a.getBoundingClientRect().bottom) * 10) / 10 });
        }
        return rows;
      });
      report.push({ name, url, gaps });
      await page.screenshot({ path: path.join(shotsDir, `${vp}-${name.replace(/\W+/g, '-')}.png`), fullPage: true });
      // Exceptions: after a heading; the groups of one list (.mud-itemgroup) are 8px apart.
      const bad = gaps.filter(g => (/\.mud-section\b/.test(g.next) || /\.mud-section\b/.test(g.prev)) && !/^h1/.test(g.prev) && !(/\.mud-itemgroup/.test(g.prev) && /\.mud-itemgroup/.test(g.next)) && !/^div\.mud-pinbar-space/.test(g.next) && g.gap !== 20);
      if (bad.length) throw new Error('not 20px above a section: ' + bad.map(g => `${g.prev} -> ${g.next} = ${g.gap}px`).join('; '));
      return gaps.length + ' gaps';
    });
  }
  fs.writeFileSync(path.join(OUT, `spacing-${vp}.json`), JSON.stringify(report, null, 1));
  await ctx.close();
}

// ---- theme screenshots (restyle series) -----------------------------------------------------------------------------------------
// E2E_SHOT_PAGES = JSON [[name, url, selectorToClick?, detailsToOpen?], ...]; E2E_SHOT_CSS = comma list label=file (empty file = the published css),
// each file served in place of mobile.css, so one running site gives the before and the after set. Writes OUT/shots/<label>-<viewport>-<name>.png
// (full page); step() records horizontal overflow at 360px.
async function shotsPhase(browser, vp) {
  const pages = JSON.parse(process.env.E2E_SHOT_PAGES || '[]');
  const sets = (process.env.E2E_SHOT_CSS || '=').split(',').map(x => x.split('='));
  const dir = path.join(OUT, 'shots'); fs.mkdirSync(dir, { recursive: true });
  for (const [label, file] of sets) {
    const ctx = await browser.newContext({ viewport: VIEWPORTS[vp] });
    const page = await ctx.newPage();
    if (file) { const css = fs.readFileSync(file, 'utf8'); await page.route('**/css/mobile.css*', r => r.fulfill({ status: 200, contentType: 'text/css', body: css })); }
    await step(vp, 'shots ' + label + ': login', page, async () => {
      await page.goto(BASE + '/login'); await page.fill('#login-name', USER); await page.fill('#login-password', PW);
      await Promise.all([page.waitForURL('**/character', { timeout: 15000 }), page.click('button[type=submit]')]);
    });
    for (const [name, url, click, openSel] of pages) {
      await step(vp, `shots ${label}: ${name}`, page, async () => {
        await page.goto(BASE + url);
        await page.waitForSelector('main h1', { timeout: 15000 });
        await page.waitForTimeout(2000);
        if (openSel) { await page.locator(openSel).first().evaluate(d => { d.open = true; }); await page.waitForTimeout(200); }
        if (click) { await page.locator(click).first().click(); await page.waitForTimeout(600); }
        await page.screenshot({ path: path.join(dir, `${label}-${vp}-${name.replace(/\W+/g, '-')}.png`), fullPage: true });
        return 'ok';
      });
    }
    await ctx.close();
  }
}

// ---- sweep (restyle series, card 4) ----------------------------------------------------------------------------------------------
// Walks every page, the drawer, the banners and the error pages at the viewport given, in two modes: 'normal' and 'forced' (prefers-contrast: more and
// prefers-reduced-motion: reduce emulated). Per page: screenshots (OUT/sweep/<mode>-<vp>-<name>[-closed].png), then checks: no horizontal scroll, nothing
// leaving its panel, loud section bars no taller than 60px, gems never over the label or count, the last control not under the pinned bar, 44px controls,
// a visible focus indicator on one control of each type. Findings are thrown as the step note, so the report lists them (FAIL).
// E2E_SWEEP_ONLY = comma list of page names, E2E_SWEEP_MODES = comma list (default normal,forced). E2E_DESKTOP_W/H set the desktop viewport (1024x768 for the series).
const SWEEP_PAGES = [
  ['character', '/character'], ['password', '/account/password'], ['players', '/creator/players'], ['player-edit', '/creator/players/eetolowered'],
  ['areas', '/creator/areas'], ['area-new', '/creator/areas/new'], ['area-edit', '/creator/areas/edit?id=default'], ['items', '/creator/items'], ['item-edit', '/creator/items/edit?area=default'],
  ['npcs', '/creator/npcs'], ['terrain-types', '/creator/terrain-types'], ['terrain', '/creator/terrain'], ['terrain-edit', '/creator/terrain/edit?kind=fragment'],
  ['seed-maps', '/creator/seed-maps'], ['seed-map-edit', '/creator/seed-maps/edit'], ['world', '/creator/world?area=default&z=0'], ['create-room', '/creator'],
  ['room-edit', '@room'], ['modules', '/creator/modules'], ['behaviors', '/creator/behaviors'], ['update', '/admin/update'], ['usage', '/admin/usage'],
  ['not-found', '/no/such/page'], ['access-denied', '/access-denied'],
];
async function sweepChecks(page) {
  return await page.evaluate(() => {
    const out = [];
    const label = e => e.tagName.toLowerCase() + (e.id ? '#' + e.id : '') + [...e.classList].slice(0, 2).map(c => '.' + c).join('');
    const W = document.documentElement.clientWidth;
    if (document.documentElement.scrollWidth > W + 1) out.push(`horizontal scroll ${document.documentElement.scrollWidth - W}px`);
    for (const panel of document.querySelectorAll('main .mud-collapse, main .mud-row-card, main .mud-character, main li.mud-phase, main .mud-cardlist li, main .mud-refs li')) {
      const pr = panel.getBoundingClientRect(); if (pr.width === 0) continue;
      for (const c of panel.querySelectorAll('*')) {
        if (c.closest('svg, pre, .mud-example, .mud-updatelog, .mud-modlog-lines, .mud-gridpreview, .mud-paintgrid, .mud-mapyaml, .mud-map, .mud-table-wrap')) continue;
        if (c.closest('details:not([open]) > :not(summary)')) continue;
        const r = c.getBoundingClientRect(); if (r.width === 0 || r.height === 0) continue;
        if (r.right > pr.right + 1 || r.left < pr.left - 1) { out.push(`${label(c)} leaves ${label(panel)}`); break; }
      }
    }
    for (const s of document.querySelectorAll('main details.mud-collapse > summary')) {
      const quiet = s.matches('.mud-collapse .mud-collapse > summary, .mud-module > summary, .mud-bh > summary, .mud-config > summary');
      const r = s.getBoundingClientRect(); if (r.width === 0) continue;
      if (!quiet && r.height > 60) out.push(`bar ${label(s.parentElement)} is ${Math.round(r.height)}px tall`);
      if (!quiet) {
        const gems = [[r.left - 8, r.top - 8], [r.right - 8, r.top - 8], [r.left - 8, r.bottom - 8], [r.right - 8, r.bottom - 8]];   // the gems stand 8px out of the bar (img/bar.svg), 16px square
        for (const k of s.querySelectorAll('*')) {
          const kr = k.getBoundingClientRect(); if (kr.width === 0 || !k.textContent.trim()) continue;
          for (const [gx, gy] of gems) { if (kr.left < gx + 16 && kr.right > gx && kr.top < gy + 16 && kr.bottom > gy) { out.push(`gem overlaps ${label(k)} in ${label(s.parentElement)}`); break; } }
        }
      }
    }
    for (const e of document.querySelectorAll('main *')) {
      const cs = getComputedStyle(e);
      if (cs.textOverflow === 'ellipsis' || e.closest('svg, .mud-map, .mud-usage-bar, .mud-table-wrap')) continue;
      if (cs.overflowX === 'hidden' && e.scrollWidth > e.clientWidth + 1) out.push(`clipped text in ${label(e)}`);
    }
    const bar = document.querySelector('.mud-pinbar');
    if (bar) {
      // At the end of the page the bar covers the last bar-height pixels of the document: the last control must end above them (document coordinates, no scrolling needed).
      const covered = document.documentElement.scrollHeight - bar.getBoundingClientRect().height;
      const vis = [...document.querySelectorAll('main :is(a,button,input,select,textarea,summary)')].filter(e => e.getBoundingClientRect().width > 0 && !e.closest('.mud-pinbar'));
      const last = vis[vis.length - 1];
      const lastBottom = last ? last.getBoundingClientRect().bottom + scrollY : 0;
      if (last && lastBottom > covered + 1) out.push(`pinned bar hides ${label(last)} (bottom ${Math.round(lastBottom)} bar covers from ${Math.round(covered)})`);
    }
    for (const e of document.querySelectorAll('main :is(.mud-btn, input:not([type=checkbox]):not([type=radio]), select, summary)')) {
      const r = e.getBoundingClientRect(); if (r.width === 0 || e.closest('details:not([open]) > :not(summary)')) continue;
      if (r.height < 43.5) out.push(`${label(e)} is ${Math.round(r.height)}px tall`);
    }
    // Computed contrast of every visible text node against the first opaque background colour up its ancestors (a gradient or texture sits over a
    // background-color that is its darkest / fallback colour, so the textured cases are measured by the stylesheet test at both extremes). 4.5:1, 3:1 from 24px (or 18.66px bold).
    const lin = v => { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); };
    const parse = s => { const m = s.match(/rgba?\(([^)]+)\)/); if (!m) return null; const p = m[1].split(/[ ,\/]+/).filter(Boolean).map(Number); return { r: p[0], g: p[1], b: p[2], a: p.length > 3 ? p[3] : 1 }; };
    const L = c => 0.2126 * lin(c.r) + 0.7152 * lin(c.g) + 0.0722 * lin(c.b);
    // An element (or an ancestor up to the first opaque colour) painted by a gradient image has no single background to measure: those pairs (bars, primary
    // buttons, the stone) are measured at both ends of the gradient by the stylesheet test (SweepContrastTests), so they are skipped here (null).
    // A gradient over a transparent background-color has no single colour: null (skipped). Over an opaque background-color the colour is used (the dark end of a bar).
    const bgOf = e => { for (let n = e; n; n = n.parentElement) { const s = getComputedStyle(n); const c = parse(s.backgroundColor); if (/gradient/.test(s.backgroundImage) && !(c && c.a > 0.9)) return null; if (c && c.a > 0.9) return c; } return { r: 255, g: 255, b: 255, a: 1 }; };
    const seen = new Set();
    const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    for (let t = walker.nextNode(); t; t = walker.nextNode()) {
      const e = t.parentElement; if (!e || !t.textContent.trim() || seen.has(e) || e.closest('svg, script, style, [hidden], .mud-sr, .mud-skip')) continue;
      seen.add(e);
      const r = e.getBoundingClientRect(); if (r.width === 0 || r.height === 0) continue;
      const cs = getComputedStyle(e); if (cs.visibility === 'hidden' || cs.opacity === '0' || e.closest('[disabled]')) continue;
      const fg = parse(cs.color), bg = bgOf(e); if (!fg || !bg) continue;
      const a = L(fg), b = L(bg); const ratio = (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05);
      const px = parseFloat(cs.fontSize), large = px >= 24 || (px >= 18.66 && parseInt(cs.fontWeight) >= 700);
      if (ratio < (large ? 3 : 4.5)) out.push(`contrast ${ratio.toFixed(2)} (${cs.color} on rgb(${bg.r} ${bg.g} ${bg.b})) in ${label(e)} "${t.textContent.trim().slice(0, 20)}"`);
    }
    return [...new Set(out)];
  });
}
// One control of each type, focused by keyboard (Tab into it, so :focus-visible applies): the outline or the box-shadow must change.
async function focusChecks(page) {
  const res = [];
  const kinds = { link: 'main a[href]:not(.mud-btn)', button: 'main .mud-btn:not([disabled]), main button:not([disabled])', input: 'main input:not([type=checkbox]):not([type=radio]):not([type=hidden]):not([disabled])', select: 'main select:not([disabled])', textarea: 'main textarea:not([disabled])', summary: 'main summary', checkbox: 'main input[type=checkbox]:not([disabled])' };
  for (const [kind, sel] of Object.entries(kinds)) {
    const h = await page.$(sel); if (!h || !(await h.isVisible())) continue;
    const before = await h.evaluate(e => { const c = getComputedStyle(e); return c.outlineStyle + c.outlineWidth + c.boxShadow; });
    await h.focus(); await page.keyboard.press('Shift+Tab'); await page.keyboard.press('Tab');
    const after = await h.evaluate(e => { const c = getComputedStyle(e); return { s: c.outlineStyle + c.outlineWidth + c.boxShadow, ring: (c.outlineStyle !== 'none' && parseFloat(c.outlineWidth) > 0) || /rgb/.test(c.boxShadow), focused: document.activeElement === e, vis: e.matches(':focus-visible') }; });
    if (after.focused && after.vis && (!after.ring || after.s === before)) res.push(`no focus ring on ${kind}`);
  }
  return res;
}
async function sweepPhase(browser, vp) {
  const dir = path.join(OUT, 'sweep'); fs.mkdirSync(dir, { recursive: true });
  const only = process.env.E2E_SWEEP_ONLY ? process.env.E2E_SWEEP_ONLY.split(',') : null;
  const modes = (process.env.E2E_SWEEP_MODES || 'normal,forced').split(',');
  for (const mode of modes) {
    const ctx = await browser.newContext({ viewport: VIEWPORTS[vp], ...(mode === 'forced' ? { reducedMotion: 'reduce', contrast: 'more' } : {}) });
    const page = await ctx.newPage();
    if (process.env.E2E_CSS_FILE) { const css = fs.readFileSync(process.env.E2E_CSS_FILE, 'utf8'); await page.route('**/css/mobile.css*', r => r.fulfill({ status: 200, contentType: 'text/css', body: css })); }
    const shotName = n => path.join(dir, `${mode}-${vp}-${n}.png`);
    await step(vp, `sweep ${mode}: login (signed out)`, page, async () => {
      await page.goto(BASE + '/login'); await page.waitForSelector('#login-name');
      await page.screenshot({ path: shotName('login'), fullPage: true });
      const f = [...await sweepChecks(page), ...await focusChecks(page)]; if (f.length) throw new Error(f.join('; ')); return 'ok';
    });
    await step(vp, `sweep ${mode}: sign in`, page, async () => {
      await page.fill('#login-name', USER); await page.fill('#login-password', PW);
      await Promise.all([page.waitForURL('**/character', { timeout: 15000 }), page.click('button[type=submit]')]);
    });
    let roomUrl = null;
    for (const [name, url0] of SWEEP_PAGES) {
      if (only && !only.includes(name)) continue;
      await step(vp, `sweep ${mode}: ${name}`, page, async () => {
        let url = url0;
        if (url === '@room') {
          if (!roomUrl) { await page.goto(BASE + '/creator/world?area=default&z=0'); await page.waitForSelector('svg a.mud-room', { timeout: 15000 }); roomUrl = await page.$eval('svg a.mud-room', a => a.getAttribute('href')); }
          url = roomUrl.replace('/creator/map', '/creator/rooms');
        }
        await page.goto(BASE + url);
        await page.waitForSelector('main h1, main p, main svg', { timeout: 15000 }).catch(() => { });
        await page.waitForFunction(() => !document.querySelector('main .mud-loading'), null, { timeout: 15000 }).catch(() => { });
        await page.waitForTimeout(1500);
        await page.screenshot({ path: shotName(name + '-closed'), fullPage: true });
        await page.evaluate(() => document.querySelectorAll('main details').forEach(d => { d.open = true; }));
        await page.waitForTimeout(300);
        await page.screenshot({ path: shotName(name), fullPage: true });
        const f = [...await sweepChecks(page), ...await focusChecks(page)];
        if (f.length) throw new Error(f.join('; '));
        return 'ok';
      });
    }
    await step(vp, `sweep ${mode}: drawer`, page, async () => {
      await page.goto(BASE + '/creator/areas'); await page.waitForSelector('main h1'); await page.waitForTimeout(800);
      await page.locator('.mud-menu-button').click(); await page.waitForTimeout(500);
      await page.screenshot({ path: shotName('drawer'), fullPage: false });
      const f = await page.evaluate(() => { const d = document.querySelector('.mud-drawer'); const r = d.getBoundingClientRect(); const o = []; if (d.scrollWidth > d.clientWidth + 1) o.push('drawer scrolls sideways'); for (const a of d.querySelectorAll('a,button')) { const b = a.getBoundingClientRect(); if (b.width && b.right > r.right + 1) o.push('drawer item sticks out: ' + a.textContent.trim().slice(0, 30)); } return o; });
      await page.locator('.mud-menu-button').click();
      if (f.length) throw new Error(f.join('; ')); return 'ok';
    });
    await step(vp, `sweep ${mode}: banners`, page, async () => {
      await page.goto(BASE + '/creator/areas'); await page.waitForSelector('main h1'); await page.waitForTimeout(800);
      await page.evaluate(() => {
        const b = document.createElement('div'); b.className = 'mud-updatebanner'; b.innerHTML = '<span class="mud-updatebanner-text">Updating: building the website with a rather long phase name Ünïcödé</span><a class="mud-updatebanner-link" href="/admin/update">Details</a>';
        document.querySelector('.mud-page').insertBefore(b, document.querySelector('main'));
        const r = document.createElement('div'); r.className = 'mud-reconnect components-reconnect-show'; r.innerHTML = '<p class="mud-reconnect-show">Reconnecting to the server…</p>'; document.body.appendChild(r);
      });
      await page.screenshot({ path: shotName('banners'), fullPage: false });
      const over = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
      if (over > 1) throw new Error('banner causes horizontal scroll ' + over + 'px'); return 'ok';
    });
    await ctx.close();
  }
}

// ---- pinned Save bar at both address-bar states (card t_6dff3192) ---------------------------------------------------------------
// Mobile emulation 360 wide, visible height 560 (address bar shown) and 640 (hidden) through CDP. For each page and height it measures with
// getBoundingClientRect: the gap from the Save button's bottom edge to the bottom of the fixed-position box, the bar's height, the spacer's height, whether the
// last content block is clear of the bar, and the 100vh height. E2E_PINBAR_PAGES = JSON [[name,url],...]; E2E_CSS_FILE serves a stylesheet in place of
// mobile.css; E2E_PINBAR_LABEL names the run (before/after). Writes OUT/pinbar-<label>.json and OUT/pinbar/<label>-<name>-<height>.png.
async function pinbarPhase(browser) {
  const label = process.env.E2E_PINBAR_LABEL || 'run';
  const pages = JSON.parse(process.env.E2E_PINBAR_PAGES || '[["area-edit","/creator/areas/edit?id=default"],["item-edit","/creator/items/edit?area=default"]]');
  const dir = path.join(OUT, 'pinbar'); fs.mkdirSync(dir, { recursive: true });
  const ctx = await browser.newContext({ viewport: { width: 360, height: 640 }, isMobile: true, hasTouch: true, deviceScaleFactor: 2 });
  const page = await ctx.newPage();
  if (process.env.E2E_CSS_FILE) { const css = fs.readFileSync(process.env.E2E_CSS_FILE, 'utf8'); await page.route('**/css/mobile.css*', r => r.fulfill({ status: 200, contentType: 'text/css', body: css })); }
  const cdp = await ctx.newCDPSession(page);
  const rows = [];
  await step('phone360', 'pinbar: login', page, async () => {
    await page.goto(BASE + '/login'); await page.fill('#login-name', USER); await page.fill('#login-password', PW);
    await Promise.all([page.waitForURL('**/character', { timeout: 15000 }), page.click('button[type=submit]')]);
  });
  for (const [name, url] of pages) {
    await step('phone360', 'pinbar: ' + name, page, async () => {
      await page.goto(BASE + url);
      await page.waitForSelector('.mud-pinbar', { timeout: 15000 });
      await page.waitForTimeout(1500);
      await page.evaluate(() => document.querySelectorAll('details.mud-section').forEach(d => { d.open = true; }));
      const notes = [];
      for (const h of [560, 640, 560]) {
        await cdp.send('Emulation.setDeviceMetricsOverride', { width: 360, height: h, deviceScaleFactor: 2, mobile: true });
        await page.waitForTimeout(300);
        for (const where of ['top', 'bottom']) {
          await page.evaluate(w => window.scrollTo({ top: w === 'top' ? 0 : document.documentElement.scrollHeight, behavior: 'instant' }), where);
          await page.waitForTimeout(700);
          const m = await page.evaluate(() => {
            const r = e => e.getBoundingClientRect();
            const bar = document.querySelector('.mud-pinbar'), sp = document.querySelector('.mud-pinbar-space'), btn = bar.querySelector('button');
            const main = document.querySelector('main');
            const kids = [...main.querySelectorAll(':scope > *, :scope > form > *')].filter(e => !e.classList.contains('mud-pinbar') && !e.classList.contains('mud-pinbar-space') && r(e).height > 0);
            const last = kids[kids.length - 1];
            const probe = document.createElement('div'); probe.style.cssText = 'position:fixed;left:0;bottom:0;width:1px;height:0'; document.body.appendChild(probe);
            const fixedBottom = r(probe).bottom; probe.remove();
            const vh = document.createElement('div'); vh.style.cssText = 'position:absolute;height:100vh;width:1px'; document.body.appendChild(vh);
            const vh100 = r(vh).height; vh.remove();
            const dv = document.createElement('div'); dv.style.cssText = 'position:absolute;height:100dvh;width:1px'; document.body.appendChild(dv);
            const dvh100 = r(dv).height; dv.remove();
            const round = x => Math.round(x * 10) / 10;
            return { innerH: window.innerHeight, fixedBottom, vh100, dvh100, btnGap: round(fixedBottom - r(btn).bottom), barH: round(r(bar).height), barTop: round(r(bar).top), spacerH: round(r(sp).height),
              pinbarVar: getComputedStyle(document.documentElement).getPropertyValue('--mud-pinbar-h').trim(), barPadBottom: getComputedStyle(bar).paddingBottom,
              lastBottom: last ? round(r(last).bottom) : null, lastClear: last ? r(last).bottom <= r(bar).top + 0.5 : null, pageH: round(r(document.querySelector('.mud-page')).height), scrollH: document.documentElement.scrollHeight, scrollY: Math.round(window.scrollY) };
          });
          rows.push({ page: name, height: h, at: where, ...m });
          if (where === 'bottom') await page.screenshot({ path: path.join(dir, `${label}-${name}-${h}.png`), fullPage: false });
          notes.push(`${h}/${where}: btnGap=${m.btnGap} barH=${m.barH} spacer=${m.spacerH} lastClear=${m.lastClear}`);
        }
      }
      await cdp.send('Emulation.clearDeviceMetricsOverride');
      return notes.slice(0, 4).join(' | ');
    });
  }
  fs.writeFileSync(path.join(OUT, `pinbar-${label}.json`), JSON.stringify(rows, null, 1));
  await ctx.close();
}

// ---- seams (card t_817a30bc): pinned bar see-through, Panel corner patches, Stone header centre shade ------------------------------
// At 360x640 and 1024x768, device scale 3 (so the crops are 3x): logs in, then for Area edit (every section open, scrolled mid-page), Modules, the Style guide's
// confirm dialog and the header, writes viewport shots plus crops to OUT/seams/<label>/: corner-*.png (an open section's top-left corner), header-*.png (the whole
// bar), header-centre-*.png (the centre piece and its two joins), pinbar-bottom-*.png and pinbar-strip-*.png (the area under the pinned bar). It MEASURES the strip
// under the bar (the lowest 8px of the viewport: the bar's bottom padding): the elements 3px above the viewport bottom, and whether the strip's pixels change while the page scrolls (they must not: nothing may show through),
// at 0 and at a 34px safe-area inset (env(safe-area-inset-bottom) is replaced in the served css). E2E_SEAMS_LABEL names the run (before/after); E2E_CSS_FILE serves a
// stylesheet in place of mobile.css. Writes OUT/seams/<label>/seams.json.
async function seamsPhase(browser) {
  const label = process.env.E2E_SEAMS_LABEL || 'run';
  const dir = path.join(OUT, 'seams', label); fs.mkdirSync(dir, { recursive: true });
  const sizes = { 360: { width: 360, height: 640 }, 1024: { width: 1024, height: 768 } };
  const report = [];
  const sha = b => crypto.createHash('sha1').update(b).digest('hex').slice(0, 10);
  for (const inset of [0, 34]) {
    for (const [w, viewport] of Object.entries(sizes)) {
      const tag = `${w}${inset ? '-inset' : ''}`;
      const ctx = await browser.newContext({ viewport, deviceScaleFactor: 3, isMobile: +w < 600, hasTouch: +w < 600 });
      const page = await ctx.newPage();
      await page.route('**/css/mobile.css*', async r => {
        let css = process.env.E2E_CSS_FILE ? fs.readFileSync(process.env.E2E_CSS_FILE, 'utf8') : await (await r.fetch()).text();
        if (inset) css = css.replaceAll('env(safe-area-inset-bottom)', inset + 'px');
        await r.fulfill({ status: 200, contentType: 'text/css', body: css });
      });
      await step('seams' + w, `seams ${label} ${tag}: login`, page, async () => {
        await page.goto(BASE + '/login'); await page.fill('#login-name', USER); await page.fill('#login-password', PW);
        await Promise.all([page.waitForURL('**/character', { timeout: 15000 }), page.click('button[type=submit]')]);
      });
      await step('seams' + w, `seams ${label} ${tag}: area edit`, page, async () => {
        await page.goto(BASE + '/creator/areas/edit?id=default'); await page.waitForSelector('.mud-pinbar', { timeout: 15000 }); await page.waitForTimeout(1500);
        await page.evaluate(() => document.querySelectorAll('main details').forEach(d => { d.open = true; }));
        await page.waitForTimeout(300);
        const max = await page.evaluate(() => document.documentElement.scrollHeight - innerHeight);
        const geo = await page.evaluate(() => { const b = document.querySelector('.mud-pinbar').getBoundingClientRect(); return { l: b.left, r: b.right, top: b.top, bottom: b.bottom, vh: innerHeight }; });
        const frameH = 8;
        const stripClip = { x: Math.round(geo.l + 4), y: Math.floor(geo.vh - frameH), width: Math.round(geo.r - geo.l - 8), height: Math.ceil(frameH) };   // the lowest 8px of the viewport: the bar's bottom padding
        const hashes = []; const under = [];
        const stops = [0, 0.15, 0.3, 0.45, 0.6, 0.75, 0.9, 1].map(f => Math.round(max * f));
        for (const y of stops) {
          await page.evaluate(v => window.scrollTo({ top: v, behavior: 'instant' }), y); await page.waitForTimeout(250);
          if (stripClip.height > 0) { const buf = await page.screenshot({ clip: stripClip }); hashes.push(sha(buf)); }
          under.push(await page.evaluate(g => document.elementsFromPoint(g.l + 40, g.vh - 3).slice(0, 4).map(e => e.tagName.toLowerCase() + '.' + [...e.classList].join('.')), geo));
        }
        await page.evaluate(v => window.scrollTo({ top: v, behavior: 'instant' }), stops[3]); await page.waitForTimeout(300);
        await page.screenshot({ path: path.join(dir, `area-edit-${tag}.png`) });
        const pr = await page.evaluate(() => { const b = document.querySelector('.mud-pinbar').getBoundingClientRect(); return { top: b.top, bottom: b.bottom, vh: innerHeight }; });
        const y0 = Math.max(0, pr.bottom - 40), y1 = pr.vh;
        await page.screenshot({ path: path.join(dir, `pinbar-bottom-${tag}.png`), clip: { x: 0, y: y0, width: viewport.width, height: y1 - y0 } });
        const body = page.locator('.mud-collapse > .mud-section-body').first();
        await body.scrollIntoViewIfNeeded(); await page.waitForTimeout(200);
        const bb = await body.boundingBox();
        await page.screenshot({ path: path.join(dir, `corner-${tag}.png`), clip: { x: Math.max(0, bb.x - 4), y: Math.max(0, bb.y - 4), width: 64, height: 64 } });
        report.push({ tag, scrollMax: max, pinbar: pr, stripClip, stripVariants: new Set(hashes).size, stripConstant: new Set(hashes).size === 1, elementsUnderBottomEdgeAtStops: under });
        return `strip ${hashes.length ? (new Set(hashes).size === 1 ? 'constant' : 'CHANGES with scroll (' + new Set(hashes).size + ' variants)') : 'none'}`;
      });
      if (!inset) {
        await step('seams' + w, `seams ${label} ${tag}: modules`, page, async () => {
          await page.goto(BASE + '/creator/modules'); await page.waitForSelector('main h1'); await page.waitForTimeout(1500);
          await page.evaluate(() => { const d = document.querySelector('main details'); if (d) d.open = true; });
          await page.screenshot({ path: path.join(dir, `modules-${tag}.png`) });
        });
        await step('seams' + w, `seams ${label} ${tag}: confirm dialog`, page, async () => {
          await page.goto(BASE + '/admin/style-guide'); await page.waitForSelector('[aria-label="Confirm dialog sample"]'); await page.waitForTimeout(800);
          const c = page.locator('[aria-label="Confirm dialog sample"]'); await c.scrollIntoViewIfNeeded(); await page.waitForTimeout(200);
          await page.screenshot({ path: path.join(dir, `confirm-${tag}.png`) });
          const bb = await c.boundingBox();
          await page.screenshot({ path: path.join(dir, `confirm-crop-${tag}.png`), clip: { x: Math.max(0, bb.x - 4), y: Math.max(0, bb.y - 4), width: Math.min(viewport.width - Math.max(0, bb.x - 4), bb.width + 8), height: Math.min(bb.height + 8, 220) } });
        });
        await step('seams' + w, `seams ${label} ${tag}: header`, page, async () => {
          await page.goto(BASE + '/character'); await page.waitForSelector('.mud-topbar'); await page.waitForTimeout(800);
          const tb = await page.locator('.mud-topbar').boundingBox();
          await page.screenshot({ path: path.join(dir, `header-${tag}.png`), clip: { x: 0, y: 0, width: viewport.width, height: Math.ceil(tb.height + 24) } });
          const cx = viewport.width / 2;
          await page.screenshot({ path: path.join(dir, `header-centre-${tag}.png`), clip: { x: Math.round(cx - 60), y: 0, width: 120, height: Math.ceil(tb.height + 24) } });
        });
      }
      await ctx.close();
    }
  }
  fs.writeFileSync(path.join(dir, 'seams.json'), JSON.stringify(report, null, 1));
}

// ---- shade and frame (card t_d6414b83): before/after sheets, and the middle of each element against its ends -----------------
// At 360x640 and 1024x768 (device scale 1 for the page shots, 3 for the element crops): logs in, then writes OUT/shade/<label>/ page shots of Usage, Area edit (scrolled, pinned
// bar), Modules and the style guide, and 3x crops of a header, a Section bar, a teal button, a long teal button and a red button (E2E_SHADE_LABEL names the run: before/after).
// It MEASURES each element: the mean colour of the vertical middle band at the left end, the centre and the right end, in the element's own pixels (no text: the sampled band is the strip
// between the text and the edge, found from the element's box), so the middle can be compared with the ends in numbers. Writes shade.json.
async function shadePhase(browser) {
  const label = process.env.E2E_SHADE_LABEL || 'run';
  const dir = path.join(OUT, 'shade', label); fs.mkdirSync(dir, { recursive: true });
  const sizes = { 360: { width: 360, height: 640 }, 1024: { width: 1024, height: 768 } };
  const report = [];
  for (const [w, viewport] of Object.entries(sizes)) {
    const ctx = await browser.newContext({ viewport, deviceScaleFactor: 3, isMobile: +w < 600, hasTouch: +w < 600 });
    const page = await ctx.newPage();
    await step('shade' + w, `shade ${label} ${w}: login`, page, async () => {
      await page.goto(BASE + '/login'); await page.fill('#login-name', USER); await page.fill('#login-password', PW);
      await Promise.all([page.waitForURL('**/character', { timeout: 15000 }), page.click('button[type=submit]')]);
    });
    const shot = async (name, url, prep) => step('shade' + w, `shade ${label} ${w}: ${name}`, page, async () => {
      await page.goto(BASE + url); await page.waitForSelector('.mud-topbar', { timeout: 15000 }); await page.waitForTimeout(1500);
      if (prep) await prep();
      await page.screenshot({ path: path.join(dir, `${name}-${w}.png`) });
    });
    await shot('usage', '/admin/usage');
    await shot('area-edit', '/creator/areas/edit?id=default', async () => {
      await page.waitForSelector('.mud-pinbar', { timeout: 15000 });
      await page.evaluate(() => document.querySelectorAll('main details').forEach(d => { d.open = true; }));
      await page.waitForTimeout(300);
      const max = await page.evaluate(() => document.documentElement.scrollHeight - innerHeight);
      await page.evaluate(v => window.scrollTo({ top: v, behavior: 'instant' }), Math.round(max * 0.45)); await page.waitForTimeout(300);
    });
    await shot('modules', '/creator/modules', async () => { await page.evaluate(() => { const d = document.querySelector('main details'); if (d) d.open = true; }); });
    await step('shade' + w, `shade ${label} ${w}: style guide`, page, async () => {
      await page.goto(BASE + '/admin/style-guide'); await page.waitForSelector('.mud-sg-header', { timeout: 15000 }); await page.waitForTimeout(1200);
      await page.screenshot({ path: path.join(dir, `style-guide-${w}.png`) });
      await page.screenshot({ path: path.join(dir, `style-guide-full-${w}.png`), fullPage: true });
      const targets = {
        'header': '.mud-sg-header',
        'section-bar': '.mud-sg-bar > summary',
        'teal-button': '#sg-group-buttons .mud-btn-primary:not(.mud-btn-block)',
        'long-teal-button': '#sg-group-buttons .mud-btn-primary.mud-btn-block',
        'red-button': '#sg-group-buttons .mud-btn-danger',
        'silver-button': '#sg-group-buttons .mud-btn-silver',
      };
      for (const [key, sel] of Object.entries(targets)) {
        const el = page.locator(sel).first(); await el.scrollIntoViewIfNeeded(); await page.waitForTimeout(150);
        const bb = await el.boundingBox();
        const clip = { x: Math.max(0, bb.x - 4), y: Math.max(0, bb.y - 4), width: Math.min(viewport.width - Math.max(0, bb.x - 4), bb.width + 8), height: bb.height + 8 };
        const buf = await page.screenshot({ clip, path: path.join(dir, `crop-${key}-${w}.png`) });
        // sample: three columns of the 3x PNG (left end = 10% of the width, centre = 50%, right end = 90%), rows 8%..22% of the height (above the text)
        const px = await page.evaluate(async ([b64, fx, fy0, fy1]) => {
          const img = new Image(); img.src = 'data:image/png;base64,' + b64; await img.decode();
          const c = document.createElement('canvas'); c.width = img.width; c.height = img.height; const g = c.getContext('2d'); g.drawImage(img, 0, 0);
          return fx.map(f => { const d = g.getImageData(Math.round(img.width * f) - 6, Math.round(img.height * fy0), 12, Math.max(1, Math.round(img.height * (fy1 - fy0))) ).data; let r = 0, gg = 0, b = 0, n = 0; for (let i = 0; i < d.length; i += 4) { r += d[i]; gg += d[i + 1]; b += d[i + 2]; n++; } return [r / n, gg / n, b / n].map(v => Math.round(v * 10) / 10); });
        }, [buf.toString('base64'), [0.10, 0.5, 0.90], 0.26, 0.36]);
        report.push({ w, key, box: [Math.round(bb.width), Math.round(bb.height)], leftEnd: px[0], centre: px[1], rightEnd: px[2] });
      }
      return 'crops written';
    });
    await ctx.close();
  }
  fs.writeFileSync(path.join(dir, 'shade.json'), JSON.stringify(report, null, 1));
}

// ---- NPC templates through the website, the Admin gRPC wire and the real Mongo (NT-20) -------------------------------
// Reads the stored document with the mongo shell (E2E_MONGO_PORT and E2E_DBNAME come from run.sh); the template lives in the default area.
function storedNpc(id) {
  const shell = ['mongosh', 'mongo'].find(b => { try { execFileSync(b, ['--version'], { stdio: 'ignore' }); return true; } catch { return false; } });
  const out = execFileSync(shell, ['--port', process.env.E2E_MONGO_PORT, '--quiet', process.env.E2E_DBNAME, '--eval', `var d = db.npc_template.findOne({_id: ${JSON.stringify(id)}}); print(d ? JSON.stringify({short: d.short, version: d.version, maxHealth: d.maxHealth, stance: d.stance}) : 'null')`], { encoding: 'utf8' });
  return JSON.parse(out.trim().split('\n').pop());
}
async function npcPhase(browser, vp) {
  const tag = vp === 'desktop' ? 'dk' : 'ph', id = `default.e2enpc${tag}`;
  const ctx = await browser.newContext({ viewport: VIEWPORTS[vp] });
  const page = await ctx.newPage();
  await step(vp, 'npc: login', page, async () => { await login(page, USER, PW); });
  await step(vp, 'npc: list shows the imported default templates', page, async () => {
    await open(page, '/creator/npcs', '#npc-count');
    const html = await page.content();
    for (const want of ['default.dire_wolf', 'default.giant_rat', 'default.goblin_scout']) if (!html.includes(want)) throw new Error('missing ' + want);
    return await page.locator('#npc-count').innerText();
  });
  await step(vp, 'npc: create a template, stored in Mongo', page, async () => {
    await open(page, '/creator/npcs/edit?area=default', '#npc-short');
    await page.fill('#npc-local', `e2enpc${tag}`);
    await page.fill('#npc-short', `an e2e rat ${tag}`); await page.fill('#npc-long', 'A rat made by the browser.');
    await page.click('#npc-stats-section > summary'); await page.fill('#npc-maxhealth', '321'); await page.selectOption('#npc-stance', 'parry');
    await page.click('#npc-save'); await expectText(page, 'NPC template created.');
    const stored = storedNpc(id);
    if (!stored || stored.short !== `an e2e rat ${tag}` || stored.maxHealth !== 321 || stored.version !== 1 || stored.stance !== 'parry') throw new Error('stored: ' + JSON.stringify(stored));
    return JSON.stringify(stored);
  });
  await step(vp, 'npc: edit it, version 2 in Mongo and on the page after a reload', page, async () => {
    await open(page, `/creator/npcs/edit?id=${encodeURIComponent(id)}`, '#npc-short');
    await page.fill('#npc-short', `a bigger e2e rat ${tag}`);
    await page.click('#npc-save'); await expectText(page, 'NPC template saved.');
    const stored = storedNpc(id);
    if (stored.version !== 2 || stored.short !== `a bigger e2e rat ${tag}`) throw new Error('stored: ' + JSON.stringify(stored));
    await open(page, `/creator/npcs/edit?id=${encodeURIComponent(id)}`, '#npc-short');
    if ((await page.inputValue('#npc-short')) !== `a bigger e2e rat ${tag}`) throw new Error('page shows an old value after reload');
    return JSON.stringify(stored);
  });
  await step(vp, 'npc: a short that is too long is refused and nothing is stored', page, async () => {
    await open(page, `/creator/npcs/edit?id=${encodeURIComponent(id)}`, '#npc-short');
    await page.evaluate(() => { document.querySelector('#npc-short').removeAttribute('maxlength'); });
    await page.fill('#npc-short', 'x'.repeat(150));
    await page.click('#npc-save');
    await page.waitForSelector('[role=alert], .mud-error', { timeout: 8000 });
    const stored = storedNpc(id);
    if (stored.version !== 2) throw new Error('version changed to ' + stored.version);
    return 'refused; stored version still 2';
  });
  await ctx.close();
}

// ---- run ------------------------------------------------------------------------------------------------------------
const browser = await chromium.launch();
try {
  if (PHASES.includes('main')) for (const vp of Object.keys(VIEWPORTS)) await mainPhase(browser, vp);
  if (PHASES.includes('disconnect')) for (const vp of Object.keys(VIEWPORTS)) await disconnectPhase(browser, vp);
  if (PHASES.includes('worldnav')) for (const vp of Object.keys(VIEWPORTS)) await worldNavPhase(browser, vp);
  if (PHASES.includes('filters')) for (const vp of Object.keys(VIEWPORTS)) await filtersPhase(browser, vp);
  if (PHASES.includes('spacing')) for (const vp of Object.keys(VIEWPORTS)) await spacingPhase(browser, vp);
  if (PHASES.includes('shots')) for (const vp of Object.keys(VIEWPORTS)) await shotsPhase(browser, vp);
  if (PHASES.includes('sweep')) for (const vp of Object.keys(VIEWPORTS)) await sweepPhase(browser, vp);
  if (PHASES.includes('pinbar')) await pinbarPhase(browser);
  if (PHASES.includes('seams')) await seamsPhase(browser);
  if (PHASES.includes('shade')) await shadePhase(browser);
  if (PHASES.includes('mapcss')) await mapCssPhase(browser, 'phone360');
  if (PHASES.includes('roles')) await rolesPhase(browser, 'desktop');
  if (PHASES.includes('npcs')) for (const vp of Object.keys(VIEWPORTS)) await npcPhase(browser, vp);
  if (PHASES.includes('coredown')) await coreDownPhase(browser, 'desktop');
} finally {
  await browser.close();
  const lines = ['# e2e report', '', 'Generated ' + new Date().toISOString(), '', '| Viewport | Step | Result | Note | Screenshot |', '|---|---|---|---|---|'];
  for (const r of results) lines.push(`| ${r.vp} | ${r.name} | ${r.status} | ${(r.note || '').replace(/\|/g, '/')} | ${r.img} |`);
  const bad = results.filter(r => r.status === 'FAIL').length;
  lines.push('', `${results.length} steps, ${bad} failed.`);
  fs.writeFileSync(path.join(OUT, 'report.md'), lines.join('\n') + '\n');
  process.exitCode = bad ? 1 : 0;
}
