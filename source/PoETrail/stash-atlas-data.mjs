import { mkdtemp, readFile, rm, rmdir, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { setTimeout as pause } from 'node:timers/promises';
import { pathToFileURL } from 'node:url';

const merchant = '상인의 탭';
const batchSize = 5;
const batchInterval = 14_000;
const itemPath = '/api/poe/stash/items-batch';

const isObject = (value) => value !== null && typeof value === 'object' && !Array.isArray(value);
const isText = (value) => typeof value === 'string' && value.trim().length > 0;

function listTabs(source, parent = '') {
  if (!Array.isArray(source)) throw new Error('스태시 아틀라스의 보관함 탭 목록을 확인할 수 없습니다.');
  return source.flatMap((entry) => {
    if (!isObject(entry) || !isText(entry.name)) throw new Error('보관함 탭 이름을 확인할 수 없습니다.');
    const path = parent + entry.name.trim();
    if (entry.type === 'Folder') return listTabs(entry.children ?? [], `${path} / `);
    if (!isText(entry.id)) throw new Error('보관함 탭 ID를 확인할 수 없습니다.');
    return [{ id: entry.id.trim(), path, type: entry.type }];
  });
}

function retryWaitSeconds(retryAfter) {
  const seconds = /^\d+$/u.test(String(retryAfter ?? ''))
    ? Number(retryAfter) : Math.ceil((Date.parse(retryAfter) - Date.now()) / 1000);
  return Number.isSafeInteger(seconds) && seconds >= 0 ? Math.max(1, seconds) : 60;
}

const isLimited = ({ status }) => Number(status) === 429 || ['rateLimited', 'deferred'].includes(status);

function readObservedTabs(batch, payload, observedAt) {
  if (!isObject(payload) || !Array.isArray(payload.items) || !Array.isArray(payload.failed_tabs ?? [])) return null;
  const byId = new Map(batch.map((entry) => [entry.id, { ...entry, items: [], observedAt }]));
  const failed = payload.failed_tabs ?? [];
  const failedIds = failed.map((entry) => entry?.stashTabId ?? entry?.stashId);
  if (failedIds.some((id) => !byId.has(id)) || payload.items.some((item) => !byId.has(item?.stashTabId))) return null;
  for (const id of failedIds) byId.delete(id);
  for (const item of payload.items) byId.get(item.stashTabId)?.items.push(item);
  const deferred = failed.filter(isLimited);
  return { tabs: [...byId.values()], deferred };
}

function replaceAliases(listed, observed, saved, inventoryId) {
  const existing = new Map(saved.items.map(({ id, tab }) => [id, tab]));
  const matches = new Map();
  const count = new Map();
  for (const tab of observed) {
    const names = new Set();
    for (const item of tab.items) {
      if (!isText(item.id)) continue;
      const name = existing.get(inventoryId(tab.id, { id: item.id.trim() }));
      if (isText(name)) names.add(name);
    }
    if (names.size !== 1) continue;
    const [name] = names;
    if (name === merchant) continue;
    matches.set(tab.id, name);
    count.set(name, (count.get(name) ?? 0) + 1);
  }

  const paths = new Map([...matches].filter(([, name]) => count.get(name) === 1));
  const used = new Set([merchant, ...paths.values()]);
  for (const { id, path } of listed) {
    if (paths.has(id)) continue;
    let unique = path;
    for (let number = 2; used.has(unique); number++) unique = `${path} (${number})`;
    used.add(unique);
    paths.set(id, unique);
  }
  return observed.map((tab) => ({ ...tab, path: paths.get(tab.id) }));
}

async function saveObserved(importer, savedFile, input, dryRun, signal) {
  signal.throwIfAborted();
  if (typeof importer.importStashSnapshot === 'function') {
    return importer.importStashSnapshot({ input, savedFile, dryRun });
  }
  const directory = await mkdtemp(join(tmpdir(), 'poe-stash-sync-'));
  const inputFile = join(directory, 'observations.json');
  try {
    await writeFile(inputFile, JSON.stringify(input), { encoding: 'utf8', flag: 'wx', mode: 0o600 });
    signal.throwIfAborted();
    return await importer.importStashFile({ inputFile, savedFile, dryRun });
  } finally {
    await rm(inputFile, { force: true });
    await rmdir(directory);
  }
}

export async function synchronizeStash({ browser, reportDir, signal = new AbortController().signal, onStatus, dryRun = false }) {
  signal.throwIfAborted();
  const report = resolve(reportDir, 'report');
  const savedFile = join(report, 'stash-inventory.json');
  const saved = await readFile(savedFile, 'utf8').then(JSON.parse).catch(() => null);
  if (!isObject(saved) || !isText(saved.league) || !Array.isArray(saved.items)) {
    throw new Error('PoE 웹의 기존 보관함 저장본을 확인할 수 없습니다.');
  }
  const league = /\(([^()]+)\)\s*$/u.exec(saved.league)?.[1]?.trim() || saved.league.trim();
  const [importer, { inventoryId }] = await Promise.all([
    import(pathToFileURL(join(report, 'import-stash.mjs')).href),
    import(pathToFileURL(join(report, 'stash-snapshot.mjs')).href),
  ]);
  if (typeof importer.importStashSnapshot !== 'function' && typeof importer.importStashFile !== 'function') {
    throw new Error('PoE 웹 보고서에서 보관함 가져오기 프로그램을 찾을 수 없습니다.');
  }

  let askedForLogin = false;
  async function read(path) {
    signal.throwIfAborted();
    const response = await browser.readJson(path, signal);
    if (![401, 403].includes(response.status) || askedForLogin || !browser.authorize) return response;
    askedForLogin = true;
    onStatus?.('브라우저에서 스태시 아틀라스 계정 연결을 완료해 주세요.');
    await browser.authorize(signal);
    signal.throwIfAborted();
    return browser.readJson(path, signal);
  }

  onStatus?.('스태시 아틀라스의 보관함 탭을 확인하는 중입니다.');
  const listing = await read(`/api/poe/stash/tabs?${new URLSearchParams({ league })}`);
  if (listing.status === 401 || listing.status === 403) throw new Error('스태시 아틀라스 계정 연결을 확인할 수 없습니다.');
  if (listing.status === 429) {
    throw new Error(`보관함 목록의 요청 한도에 도달했습니다. 약 ${retryWaitSeconds(listing.retryAfter)}초 뒤 다시 시도해 주세요.`);
  }
  if (listing.status !== 200) throw new Error('스태시 아틀라스의 보관함 탭을 불러오지 못했습니다.');
  const listed = listTabs(listing.payload?.stashes);
  if (listed.length !== new Set(listed.map(({ id }) => id)).size) throw new Error('보관함 탭 목록에 중복 ID가 있습니다.');
  const tabs = listed.filter(({ path, type }) => type !== 'TradeStash' && path.split(' / ').at(-1) !== merchant);
  if (!tabs.length) throw new Error('동기화할 개인 보관함 탭이 없습니다.');

  const observed = [];
  let pending = tabs;
  let consecutiveLimits = 0;
  let notice = '';
  while (pending.length) {
    const batch = pending.slice(0, batchSize);
    const offset = tabs.length - pending.length;
    const params = new URLSearchParams({ league, stashIds: batch.map(({ id }) => id).join(',') });
    onStatus?.(`보관함 탭 ${offset + 1}–${offset + batch.length}/${tabs.length}개를 읽는 중입니다.`);
    const response = await read(`${itemPath}?${params}`).catch((error) => {
      signal.throwIfAborted();
      if (error?.name === 'AbortError') throw error;
      return { status: null };
    });
    if (response.status === 401 || response.status === 403) {
      notice = '계정 연결이 끊겨 남은 탭은 확인하지 못했습니다.';
      break;
    }
    const result = response.status === 200 && readObservedTabs(batch, response.payload, new Date().toISOString());
    if (result) observed.push(...result.tabs);
    const deferred = result ? result.deferred : [];
    if (response.status === 429 || deferred.length) {
      const retryTabs = response.status === 429 ? batch : batch.filter(({ id }) =>
        deferred.some((entry) => (entry.stashTabId ?? entry.stashId) === id));
      pending = [...retryTabs, ...pending.slice(batchSize)];
      consecutiveLimits = retryTabs.length === batch.length ? consecutiveLimits + 1 : 0;
      if (consecutiveLimits >= 3) {
        notice = '요청 한도가 계속 적용되어 남은 탭은 확인하지 못했습니다.';
        break;
      }
      const delays = [response.retryAfter, ...deferred.map((entry) => entry.retryAfter ?? entry.retry_after)]
        .filter((value) => value != null && value !== '').map(retryWaitSeconds);
      const wait = delays.length ? Math.max(...delays) : 60;
      if (wait > 600) {
        notice = `요청 한도입니다. 남은 탭은 약 ${wait}초 뒤 다시 읽을 수 있습니다.`;
        break;
      }
      onStatus?.(`스태시 아틀라스 요청 한도입니다. 약 ${wait}초 뒤 미확인 탭부터 계속 읽습니다.`);
      await pause(wait * 1000, undefined, { signal });
    } else {
      consecutiveLimits = 0;
      pending = pending.slice(batchSize);
      if (pending.length) await pause(batchInterval, undefined, { signal });
    }
  }

  if (!observed.length) throw new Error(notice || '보관함 탭의 품목을 확인하지 못했습니다.');
  const input = { league, observedAt: new Date().toISOString(), tabs: replaceAliases(tabs, observed, saved, inventoryId) };
  onStatus?.('읽은 보관함 탭을 PoE 웹 저장본과 대조하는 중입니다.');
  const result = await saveObserved(importer, savedFile, input, dryRun, signal);
  const unread = tabs.length - observed.length;
  const skipped = result.skipped + listed.length - tabs.length;
  return `${dryRun ? '보관함 동기화 확인' : '보관함 갱신'} · 탭 ${result.tabs}개 · 확인 품목 ${result.items}개 · 목록 ${result.total}개`
    + `${skipped ? ` · 건너뛴 탭 ${skipped}개` : ''}${unread ? ` · 미확인 탭 ${unread}개` : ''}${notice ? ` · ${notice}` : ''}`;
}
