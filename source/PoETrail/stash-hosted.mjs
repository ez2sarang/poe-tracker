import { createHash } from 'node:crypto';
import { mkdtemp, readFile, rm, rmdir, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { setTimeout as pause } from 'node:timers/promises';

const ownerPattern = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/iu;
const text = (value, length) => typeof value === 'string' ? value.normalize('NFC').trim().slice(0, length) : '';
const secureIcon = (value) => typeof value === 'string' && /^https:\/\/web\.poecdn\.com\//iu.test(value)
  ? value : undefined;

export function hostedStashManifest(snapshot, binding) {
  const ownerId = binding?.ownerId;
  if (typeof ownerId !== 'string' || !ownerPattern.test(ownerId)) {
    throw new Error('운영 사이트 보관함에 연결된 계정을 확인할 수 없습니다.');
  }
  const observedAt = Date.parse(snapshot?.observedAt);
  if (!Number.isFinite(observedAt) || !Array.isArray(snapshot.items) || !Array.isArray(snapshot.coverage?.tabs)) {
    throw new Error('사이트로 보낼 로컬 보관함 저장본을 확인할 수 없습니다.');
  }
  if (!/^[0-9a-f]{64}$/u.test(binding.officialAccountKey)
      || binding.officialAccountKey !== snapshot.coverage.officialAccountKey) {
    throw new Error('운영 사이트에 연결한 카카오 PoE 계정과 현재 보관함이 일치하지 않습니다.');
  }
  const items = snapshot.items.map((item) => {
    const id = createHash('sha256').update(ownerId + ':' + item.id).digest('hex').slice(0, 24);
    const iconPath = binding.icons?.[id];
    const ownedPath = typeof iconPath === 'string' && iconPath.startsWith(ownerId + '/00000000-0000-0000-0000-000000000000/')
      && /^[0-9a-f]{64}\.(?:png|webp)$/iu.test(iconPath.split('/').at(-1));
    return {
      id, name:text(item.name,200), base:text(item.base,200), rarity:text(item.rarity,60),
      tab:text(item.tab,140), details:text(item.details,16000), status:text(item.status,100),
      iconPath:ownedPath ? iconPath : undefined, iconUrl:secureIcon(item.iconUrl),
      priceChaos:Number.isFinite(item.priceChaos) && item.priceChaos >= 0 ? item.priceChaos : null,
    };
  });
  return {
    ownerId, assets:[], data:{ documents:[], revisions:[], markets:[], stash:{
      observed_at:new Date(observedAt).toISOString(), league:text(snapshot.league,120), items,
      coverage:{ complete:snapshot.coverage.complete === true, knownTabCount:snapshot.coverage.knownTabCount,
        observedTabs:snapshot.coverage.observedTabs,
        tabs:snapshot.coverage.tabs.map((entry) => ({ name:text(entry.name,140), status:text(entry.status,80) })) },
    } },
  };
}

export function hostedImportPage(action) {
  if (location.origin !== 'https://poe.pineai.dev') return null;
  if (location.pathname === '/login') {
    return action === 'status' && document.querySelector('#login-title') ? { needsLogin:true } : null;
  }
  if (location.pathname !== '/account/import') return null;
  const file = document.querySelector('input[name="manifest"]');
  const submit = file?.form?.querySelector('button[type="submit"]');
  if (action === 'submit') {
    if (!submit || submit.disabled || file.files?.length !== 1) return false;
    file.form.requestSubmit(submit);
    return true;
  }
  const result = document.querySelector('[data-import-complete="true"]');
  const panel = document.querySelector('.work-panel');
  const problem = panel?.querySelector('[role="alert"]')?.textContent?.trim();
  const needsLogin = document.readyState === 'complete' && [...document.querySelectorAll('button,a')]
    .some((element) => element.getClientRects().length && element.textContent.trim() === '로그인');
  return { ready:Boolean(submit && !submit.disabled), needsLogin, problem,
    result:result ? Number(/보관함 스냅샷\s*(\d+)개/u.exec(result.textContent)?.[1]) : undefined,
    denied:panel?.textContent.includes('운영자 계정에서 이관할 수 있습니다.') };
}

export async function waitForImportState(browser, signal, done, timeout) {
  const end = Date.now() + timeout;
  do {
    signal.throwIfAborted();
    const state = await browser.evaluatePage(hostedImportPage, ['status'], signal);
    if (state?.problem) throw new Error(state.problem);
    if (state?.denied) throw new Error('운영 사이트에서 보관함을 저장할 수 있는 계정으로 로그인해 주세요.');
    if (done(state)) return state;
    await pause(350, undefined, { signal });
  } while (Date.now() < end);
  return null;
}

export async function openHostedStashSession({ openReader, openLogin, waitForLogin, signal }) {
  let browser = await openReader();
  const state = (target) => waitForImportState(target, signal,
    (result) => result?.ready || result?.needsLogin, 18_000);
  try {
    const initial = await state(browser);
    if (initial?.ready) return browser;
    if (!initial?.needsLogin) throw new Error('운영 사이트의 보관함 저장 화면을 열지 못했습니다.');
    await browser.close();
    browser = undefined;
    const login = await openLogin();
    if (!await waitForLogin()) throw new Error('운영 사이트 로그인을 취소했습니다.');
    await login.waitForClose();
    browser = await openReader();
    if (!(await state(browser))?.ready) throw new Error('운영 사이트 로그인이 확인되지 않았습니다.');
    return browser;
  } catch (error) {
    await browser?.close().catch(() => {});
    throw error;
  }
}

export async function uploadHostedStash({ browser, reportDir, binding, signal, onStatus }) {
  const snapshot = JSON.parse(await readFile(resolve(reportDir, 'report', 'stash-inventory.json'), 'utf8'));
  const manifest = hostedStashManifest(snapshot, binding);
  const dir = await mkdtemp(join(tmpdir(), 'poe-stash-upload-'));
  const file = join(dir, 'stash.json');
  try {
    await writeFile(file, JSON.stringify(manifest), { encoding:'utf8', flag:'wx', mode:0o600 });
    signal.throwIfAborted();
    onStatus?.('poe.pineai.dev의 내 보관함을 갱신하는 중입니다.');
    await browser.setHostedManifest(file, signal);
    if (!await browser.evaluatePage(hostedImportPage, ['submit'], signal)) {
      throw new Error('운영 사이트에서 보관함 전송을 시작하지 못했습니다.');
    }
    const done = await waitForImportState(browser, signal, (state) => Number.isInteger(state?.result), 60_000);
    if (!done) throw new Error('운영 사이트의 보관함 저장 결과를 확인하지 못했습니다.');
    return done.result === 1 ? '운영 사이트 반영 완료' : '운영 사이트에 같거나 더 최근 저장본이 있습니다.';
  } finally {
    await browser.close?.().catch(() => {});
    await rm(file, { force:true }).catch(() => {});
    await rmdir(dir).catch(() => {});
  }
}
