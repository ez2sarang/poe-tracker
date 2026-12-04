import { createHash, randomUUID } from 'node:crypto';
import { open, readFile, rename, rm } from 'node:fs/promises';
import { resolve } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { officialPage } from './stash-official-page.mjs';

const merchant = '상인의 탭';
const layouts = { NormalStash:'grid', PremiumStash:'grid', QuadStash:'quadStash', CurrencyStash:'currencyStash' };
const supportedLayouts = new Set(Object.values(layouts));
const norm = (value) => String(value ?? '').normalize('NFKC').replace(/\s+/gu, ' ').trim().toLowerCase();
const leagueKey = (value) => norm(/\(([^()]*)\)\s*$/u.exec(value)?.[1] ?? value);
const detailLines = (item) => (Array.isArray(item.details) ? item.details : String(item.details ?? '').split('\n'))
  .map(norm).filter((line) => line && !/^(?:희귀도|기본 유형)\s*:/u.test(line)).sort();
const itemName = (item) => [norm(item.name), norm(item.base || item.name)];
const fingerprint = (item, kind) => JSON.stringify(kind === 'currencyStash' ? itemName(item) : [...itemName(item), detailLines(item)]);
const position = ({ column, row }) => column && row ? [column, row].join(',') : '';

function tabNames(names, previous) {
  const existing = previous.coverage.tabs.map(({ name }) => name);
  const seen = new Map();
  return names.map((name, index) => {
    const count = seen.get(name) ?? 0;
    seen.set(name, count + 1);
    const total = names.filter((label) => label === name).length;
    if (total === 1) return { index, name, path:name };
    const candidates = [name, ...['첫 번째', '두 번째', '세 번째',
      ...Array.from({ length:total }, (_, i) => i + 1)].map((suffix) => name + ' (' + suffix + ')')];
    const matches = candidates.filter((label) => existing.includes(label));
    return { index, name, path:matches[count] ?? name + ' (' + (count + 1) + ')',
      ambiguous:matches.length > 0 && matches.length !== total };
  });
}

async function waitFor(read, signal, predicate, timeout = Infinity, onSlowResponse) {
  const end = Date.now() + timeout;
  let slow = false;
  do {
    signal.throwIfAborted();
    let result;
    try {
      result = await read();
      slow = false;
    } catch (error) {
      signal.throwIfAborted();
      if (error?.code !== 'ETIMEDOUT') throw error;
      if (!slow) onSlowResponse?.();
      slow = true;
    }
    signal.throwIfAborted();
    if (predicate(result)) return result;
    await delay(300, undefined, { signal });
  } while (Date.now() < end);
  return null;
}

export async function openOfficialStashSession({ openReader, signal, onStatus }) {
  const browser = await openReader();
  try {
    onStatus?.('카카오 PoE 창에서 로그인을 완료하면 자동으로 보관함을 읽습니다.');
    await waitFor(() => browser.checkOfficialLogin(officialPage, signal), signal, (status) => status?.signedIn, Infinity, () => {
      onStatus?.('카카오 PoE 창의 응답을 기다리고 있습니다. 로그인이 필요하면 열린 창에서 진행해 주세요.');
    });
    signal.throwIfAborted();
    await browser.navigateToOfficialAccount(signal);
    return browser;
  } catch (error) {
    await browser.close().catch(() => {});
    throw error;
  }
}

export async function readOfficialStash({ evaluatePage, previous, signal, onStatus, confirmAccount }) {
  const read = (action, expected) => evaluatePage(officialPage, [action, expected], signal);
  onStatus?.('카카오 PoE에서 캐릭터와 보관함 정보를 읽는 중입니다.');
  const accountPage = await waitFor(() => read('login-status'), signal, (status) => status?.signedIn && status?.accountPage, 30_000);
  if (!accountPage) {
    throw new Error('카카오 PoE에서 로그인된 계정 화면을 확인하지 못했습니다.');
  }
  if (!accountPage.visiblePage) {
    onStatus?.('카카오 PoE 계정 창을 화면 앞으로 가져오면 보관함을 계속 읽습니다.');
    await waitFor(() => read('login-status'), signal, (status) =>
      status?.signedIn && status?.accountPage && status?.visiblePage);
  }
  await read('open');
  const character = await waitFor(() => read('status'), signal, (status) => status?.manager && status?.character
    && (status.stashButton || (status.stash && status.tabs?.length)), 30_000);
  if (!character) {
    throw new Error('카카오 PoE에서 캐릭터 정보를 불러오지 못했습니다.');
  }
  if (!(character.stash && character.tabs?.length) && !await read('stash')) {
    throw new Error('카카오 PoE에서 보관함 열기 버튼을 사용할 수 없습니다.');
  }
  const current = await waitFor(() => read('status'), signal, (status) => status?.stash && status.tabs?.length, 30_000);
  if (!current) throw new Error('카카오 PoE에서 개인 보관함 탭 목록을 불러오지 못했습니다.');
  if (!current.account) throw new Error('로그인된 카카오 PoE 계정을 확인하지 못했습니다.');
  const accountKey = createHash('sha256').update(current.account).digest('hex');
  if (previous.coverage.officialAccountKey && previous.coverage.officialAccountKey !== accountKey) {
    throw new Error('저장본과 연결된 카카오 PoE 계정으로 로그인한 뒤 다시 동기화해 주세요.');
  }
  if (leagueKey(current.league ?? '') !== leagueKey(previous.league)) {
    throw new Error('카카오 PoE에서 ' + previous.league + ' 리그의 캐릭터를 선택한 뒤 다시 동기화해 주세요.');
  }

  if (!previous.coverage.officialAccountKey && !await confirmAccount(current.accountLabel)) {
    throw new Error('카카오 PoE 계정 연결을 취소했습니다. 기존 목록을 보존했습니다.');
  }

  const entries = tabNames(current.tabs, previous);
  const tabs = [];
  for (const tab of entries) {
    signal.throwIfAborted();
    const { index, name, path } = tab;
    const type = current.tabTypes?.[index];
    if (!name || path === merchant || tab.ambiguous || (type && !Object.hasOwn(layouts, type))) continue;
    onStatus?.('카카오 PoE 보관함 ' + (index + 1) + '/' + entries.length + ' · ' + path);
    const expected = { index, name, account:current.account, league:current.league, character:current.character };
    if (!await read('select', expected)) break;
    // Highlighting the tab precedes the completion of the page's load.
    await delay(2_250, undefined, { signal });
    const shown = await waitFor(() => read('current', expected), signal,
      (area) => area !== null && area !== undefined, 3_500);
    if (!shown) break;
    if (!shown.count || !supportedLayouts.has(shown.kind) || (type && shown.kind !== layouts[type])) continue;
    const items = [];
    for (let offset = 0; offset < shown.count; offset += 30) {
      const batch = await read('items', { ...expected, offset });
      if (!Array.isArray(batch) || batch.length !== Math.min(30, shown.count - offset) || batch.some((item) => !item)) break;
      items.push(...batch);
    }
    const after = await read('current', expected);
    const locations = items.map(position).filter(Boolean);
    if (!after || after.kind !== shown.kind || after.count !== shown.count) break;
    if (items.length === shown.count && locations.length === new Set(locations).size) {
      tabs.push({ path, observedAt:new Date().toISOString(), items, kind:shown.kind,
        complete:shown.kind === 'grid' || shown.kind === 'quadStash' });
    }
  }
  return { tabs, requested:entries.length, accountKey };
}

export function mergeOfficialStash(previous, tabs) {
  const coverage = new Map(previous.coverage.tabs.map((tab) => [tab.name, tab]));
  const previousRows = new Map();
  for (const item of previous.items) {
    if (!previousRows.has(item.tab)) previousRows.set(item.tab, []);
    previousRows.get(item.tab).push(item);
  }
  const replacements = new Map();
  let readCount = 0;
  for (const { path, items, observedAt, complete, kind } of tabs) {
    if (path === merchant || !items.length || Date.parse(coverage.get(path)?.observedAt) > Date.parse(observedAt)) continue;
    const before = previousRows.get(path) ?? [];
    const byPosition = new Map(before.filter(position).map((item) => [position(item), item]));
    const keyFor = (item) => fingerprint(item, kind);
    const byFingerprint = new Map();
    for (const item of before) {
      const key = keyFor(item);
      if (!byFingerprint.has(key)) byFingerprint.set(key, []);
      byFingerprint.get(key).push(item);
    }
    const exact = items.map((item) => {
      const atPoint = byPosition.get(position(item));
      return atPoint && keyFor(atPoint) === keyFor(item) ? atPoint : null;
    });
    const used = new Set(exact.filter(Boolean).map(({ id }) => id));
    const unmatched = new Map();
    for (const [index, item] of items.entries()) {
      if (!exact[index]) {
        const key = keyFor(item);
        unmatched.set(key, (unmatched.get(key) ?? 0) + 1);
      }
    }
    const counters = new Map();
    const nowRows = items.map((item, index) => {
      const point = position(item);
      const key = keyFor(item);
      const occurrence = (counters.get(key) ?? 0) + 1;
      counters.set(key, occurrence);
      const matches = (byFingerprint.get(key) ?? []).filter(({ id }) => !used.has(id));
      const same = exact[index] ?? (matches.length === 1 && unmatched.get(key) === 1 ? matches[0] : null);
      if (same) used.add(same.id);
      const id = same?.id ?? 'web-' + createHash('sha256')
        .update(JSON.stringify([path, point || occurrence, key])).digest('hex').slice(0, 24);
      return { ...same, ...item, tab:path, id, priceChaos:same?.priceChaos ?? null,
        status:same?.status ?? (/^(?:미확인|계정 귀속|캐릭터 귀속)$/mu.test(item.details) ? 'hold' : 'unpriced') };
    });
    const readPositions = new Set(nowRows.map(position).filter(Boolean));
    const unread = complete ? [] : before.filter((item) => !used.has(item.id) && !readPositions.has(position(item)));
    const merged = [...nowRows, ...unread];
    replacements.set(path, merged);
    readCount += nowRows.length;
    coverage.set(path, { name:path, status:unread.length ? 'partial' : 'complete', count:merged.length, observedAt,
      ...(unread.length ? { note:'웹에서 일치하는 품목을 확인하지 못한 기존 기록을 보존했습니다.' } : {}) });
  }
  const observedAt = [previous.observedAt, ...[...replacements.keys()].map((path) => coverage.get(path).observedAt)]
    .filter((value) => Number.isFinite(Date.parse(value))).sort().at(-1);
  const statuses = [...coverage.values()];
  const knownTabCount = Math.max(previous.coverage.knownTabCount ?? 0, statuses.length);
  return { snapshot: { ...previous, observedAt,
    coverage:{ ...previous.coverage, tabs:statuses, knownTabCount, complete:knownTabCount === statuses.length
      && statuses.every(({ status }) => status === 'complete'),
      observedTabs:[...new Set([...(previous.coverage.observedTabs ?? []), ...replacements.keys()])] },
    items:[...previous.items.filter(({ tab }) => !replacements.has(tab)), ...[...replacements.values()].flat()] },
    updated:replacements.size, items:readCount };
}

export async function synchronizeOfficialStash({ browser, reportDir, signal, onStatus, dryRun = false, confirmAccount }) {
  const path = resolve(reportDir, 'report', 'stash-inventory.json');
  const saved = await readFile(path);
  const previous = JSON.parse(saved.toString('utf8'));
  if (typeof previous.league !== 'string' || !Array.isArray(previous.items) || !Array.isArray(previous.coverage?.tabs)) {
    throw new Error('PoE 웹의 기존 보관함 저장본을 확인할 수 없습니다.');
  }
  const { tabs, requested, accountKey } = await readOfficialStash({ evaluatePage:browser.evaluatePage, previous, signal,
    onStatus, confirmAccount:confirmAccount ?? (() => dryRun) });
  if (!tabs.length) throw new Error('품목을 읽은 보관함 탭이 없습니다. 기존 목록을 보존했습니다.');
  const { snapshot, updated, items } = mergeOfficialStash(previous, tabs);
  if (!updated) throw new Error('기존 저장본에 더 최근의 보관함 기록이 있습니다.');
  snapshot.coverage.officialAccountKey = accountKey;
  if (!dryRun) {
    const lockPath = path + '.import.lock';
    const temporary = path + '.import-' + randomUUID() + '.tmp';
    signal.throwIfAborted();
    const lock = await open(lockPath, 'wx').catch((error) => {
      if (error.code === 'EEXIST') throw new Error('다른 보관함 동기화가 진행 중입니다.');
      throw error;
    });
    try {
      const file = await open(temporary, 'wx');
      try { await file.writeFile(JSON.stringify(snapshot, null, 2) + '\n', 'utf8'); }
      finally { await file.close(); }
      signal.throwIfAborted();
      if (!saved.equals(await readFile(path))) throw new Error('동기화 중 기존 목록이 바뀌었습니다. 다시 시도해 주세요.');
      signal.throwIfAborted();
      await rename(temporary, path);
    } finally {
      try { await rm(temporary, { force:true }); }
      finally {
        await lock.close();
        await rm(lockPath, { force:true });
      }
    }
  }
  return (dryRun ? '카카오 PoE 읽기 확인' : '카카오 PoE 보관함 갱신') + ' · 탭 ' + updated + '/' + requested + '개 · 품목 ' + items + '개'
    + (updated < requested ? ' · 미갱신 ' + (requested - updated) + '개' : '');
}
