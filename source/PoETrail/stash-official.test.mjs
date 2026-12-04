import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdtemp, mkdir, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { chooseOfficialBrowser } from './stash-atlas-browser.mjs';
import { hostedStashManifest, openHostedStashSession, uploadHostedStash } from './stash-hosted.mjs';
import { mergeOfficialStash, openOfficialStashSession, readOfficialStash, synchronizeOfficialStash } from './stash-official.mjs';

const name = 'L0';
const observedAt = '2026-11-30T00:00:00.000Z';
const ring = { name:'황옥 반지', base:'황옥 반지', column:1, row:1, details:'번개 저항 +25%' };
const baseline = {
  league:'움브라의 마녀단 (Covens)',
  coverage:{ knownTabCount:3, tabs:[{ name }, { name:'map' }, { name:'상인의 탭' }] },
  items:[
    { ...ring, id:'atlas-original', tab:name, priceChaos:9, status:'eligible' },
    { id:'unknown', tab:name, name:'미확인 기록', column:2, row:1 },
    { id:'map-before', tab:'map', name:'지도' },
    { id:'listed', tab:'상인의 탭', status:'listed' },
  ],
};

test('only confirmed rows update and matching market data stays attached', () => {
  const { snapshot, updated, items } = mergeOfficialStash(baseline, [
    { path:name, items:[ring, { name:'금 반지', details:'', column:3, row:1 }], observedAt },
    { path:'상인의 탭', items:[ring], observedAt },
    { path:'map', items:[], observedAt },
  ]);
  assert.equal(updated, 1);
  assert.equal(items, 2);
  assert.equal(snapshot.items.find(({ id }) => id === 'atlas-original')?.priceChaos, 9);
  assert.ok(snapshot.items.some(({ id }) => id === 'map-before'));
  assert.ok(snapshot.items.some(({ id }) => id === 'listed'));
  assert.ok(snapshot.items.some(({ id }) => id === 'unknown'));
  assert.equal(snapshot.coverage.tabs.find((entry) => entry.name === name).status, 'partial');
  const again = mergeOfficialStash(snapshot, [{ path:name, items:[ring], observedAt }]);
  assert.equal(again.snapshot.items.length, snapshot.items.length);
});

test('updated items in an occupied slot do not inherit an outdated price', () => {
  const { snapshot } = mergeOfficialStash(baseline, [
    { path:name, items:[{ ...ring, details:'번개 저항 +31%' }], observedAt },
  ]);
  assert.equal(snapshot.items.find(({ tab, column }) => tab === name && column === 1).priceChaos, null);
  assert.equal(snapshot.items.filter(({ tab, column }) => tab === name && column === 1).length, 1);
});

test('a moved duplicate cannot take pricing from a confirmed grid position', () => {
  const previous = { ...baseline, items:[
    { ...ring, id:'first', tab:name, priceChaos:10 },
    { ...ring, column:2, id:'second', tab:name, priceChaos:20 },
  ] };
  const { snapshot } = mergeOfficialStash(previous, [
    { path:name, items:[{ ...ring, column:3 }, ring], observedAt },
  ]);
  assert.equal(snapshot.items.find(({ column }) => column === 1)?.priceChaos, 10);
  assert.equal(snapshot.items.find(({ column }) => column === 3)?.priceChaos, 20);
});

test('the production sync updates the report only after a verified tab read', async () => {
  const reportDir = await mkdtemp(join(tmpdir(), 'poe-official-stash-test-'));
  const report = join(reportDir, 'report');
  const path = join(report, 'stash-inventory.json');
  await mkdir(report);
  await writeFile(path, JSON.stringify(baseline));
  const evaluatePage = async (_operation, [action]) => {
    if (action === 'login-status') return { signedIn:true, accountPage:true, visiblePage:true };
    if (action === 'status') return { signedIn:true, manager:true, stash:true, account:'/account/view-profile/example-0001', character:'Example', league:'Covens', tabs:[name] };
    if (action === 'current') return { kind:'quadStash', count:1, pending:0 };
    if (action === 'items') return [ring];
    return true;
  };
  const signal = AbortSignal.timeout(10_000);
  try {
    const args = { browser:{ evaluatePage }, reportDir, signal, confirmAccount:() => true };
    await assert.rejects(synchronizeOfficialStash({ ...args, confirmAccount:() => false }), /연결을 취소/u);
    await synchronizeOfficialStash({ ...args, dryRun:true });
    assert.deepEqual(JSON.parse(await readFile(path, 'utf8')), baseline);
    const result = await synchronizeOfficialStash(args);
    assert.match(result, /탭 1\/1개 · 품목 1개/u);
    const saved = JSON.parse(await readFile(path, 'utf8'));
    assert.equal(saved.items.find(({ id }) => id === 'atlas-original')?.priceChaos, 9);
    assert.ok(saved.items.some(({ id }) => id === 'listed'));
    const notSameLeague = async (fn, data) => {
      const value = await evaluatePage(fn, data);
      return data[0] === 'status' ? { ...value, league:'Standard' } : value;
    };
    await assert.rejects(synchronizeOfficialStash({ ...args, browser:{ evaluatePage:notSameLeague } }), /리그의 캐릭터/u);
    assert.deepEqual(JSON.parse(await readFile(path, 'utf8')), saved);
    const differentAccount = async (fn, data) => {
      const value = await evaluatePage(fn, data);
      return data[0] === 'status' ? { ...value, account:'/account/view-profile/example-0002' } : value;
    };
    await assert.rejects(synchronizeOfficialStash({ ...args, browser:{ evaluatePage:differentAccount } }), /계정으로 로그인/u);
    assert.deepEqual(JSON.parse(await readFile(path, 'utf8')), saved);
  } finally {
    await rm(reportDir, { recursive:true, force:true });
  }
});

test('the reader waits for the visible account and the stash button before opening the stash', async () => {
  const steps = [];
  let loginReads = 0;
  let statusReads = 0;
  const evaluatePage = async (_operation, [action]) => {
    steps.push(action);
    if (action === 'login-status') return { signedIn:true, accountPage:true, visiblePage:++loginReads > 1 };
    if (action === 'status') {
      statusReads++;
      const opened = steps.includes('stash');
      return { manager:true, character:'Example', stash:opened, stashButton:statusReads > 1,
        account:'/account/view-profile/example-0001', league:'Covens', tabs:opened ? [name] : [] };
    }
    if (action === 'current') return { kind:'quadStash', count:1 };
    if (action === 'items') return [ring];
    return true;
  };
  const result = await readOfficialStash({ evaluatePage, previous:baseline,
    signal:AbortSignal.timeout(8_000), confirmAccount:() => true });
  assert.equal(result.tabs.length, 1);
  assert.deepEqual(steps.slice(0, 7), ['login-status', 'login-status', 'open', 'status', 'status', 'stash', 'status']);
  assert.equal(steps.filter((step) => step === 'stash').length, 1);
});

test('a signed-in session opens the official account in the same browser', async () => {
  const steps = [];
  const browser = {
    checkOfficialLogin:async () => ({ signedIn:true }),
    navigateToOfficialAccount:async () => steps.push('account'),
  };
  const opened = await openOfficialStashSession({
    openReader:async () => {
      steps.push('reader');
      return browser;
    },
    signal:AbortSignal.timeout(2_000),
  });
  assert.equal(opened, browser);
  assert.deepEqual(steps, ['reader', 'account']);
});

test('a slow login keeps its window open and continues when authentication returns', async () => {
  const steps = [];
  const statuses = [null, { signedIn:false }, { signedIn:true }];
  let timedOut = false;
  const progress = [];
  const browser = {
    checkOfficialLogin:async () => {
      if (!timedOut) {
        timedOut = true;
        throw Object.assign(new Error('browser is loading'), { code:'ETIMEDOUT' });
      }
      return statuses.shift();
    },
    navigateToOfficialAccount:async () => steps.push('account'),
    close:async () => assert.fail('closed the window during login'),
  };
  const opened = await openOfficialStashSession({
    openReader:async () => {
      steps.push('reader');
      return browser;
    },
    signal:AbortSignal.timeout(4_000),
    onStatus:(message) => progress.push(message),
  });
  assert.equal(opened, browser);
  assert.deepEqual(steps, ['reader', 'account']);
  assert.ok(progress.some((message) => message.includes('응답을 기다리고')));
});

test('canceling during login closes the single sync browser without reading a stash', async () => {
  const steps = [];
  const controller = new AbortController();
  let attempts = 0;
  const browser = {
    checkOfficialLogin:async () => {
      if (++attempts === 2) controller.abort(new Error('동기화를 취소했습니다.'));
      return null;
    },
    navigateToOfficialAccount:async () => assert.fail('opened the account before sign-in'),
    close:async () => steps.push('close'),
  };
  await assert.rejects(openOfficialStashSession({
    openReader:async () => { steps.push('reader'); return browser; }, signal:controller.signal,
  }), /동기화를 취소/u);
  assert.deepEqual(steps, ['reader', 'close']);
});

test('the reader waits through a provider redirect before opening the account', async () => {
  const steps = [];
  const statuses = [null, { signedIn:false }, { signedIn:true }];
  const browser = {
    checkOfficialLogin:async () => statuses.shift(),
    navigateToOfficialAccount:async () => {
      assert.equal(statuses.length, 0);
      steps.push('account');
    },
    close:async () => assert.fail('closed the window during login'),
  };
  const opened = await openOfficialStashSession({
    openReader:async () => {
      steps.push('reader');
      return browser;
    },
    signal:AbortSignal.timeout(2_000),
  });
  assert.equal(opened, browser);
  assert.deepEqual(steps, ['reader', 'account']);
});

test('preferred Brave and Edge use independent browser profiles', async () => {
  const root = await mkdtemp(join(tmpdir(), 'poe-browser-selection-test-'));
  try {
    const profileDir = join(root, 'profile');
    for (const [file, family, name] of [['brave.exe', 'brave', 'Brave'], ['msedge.exe', 'edge', 'Microsoft Edge']]) {
      const preferred = join(root, file);
      await writeFile(preferred, '');
      const selected = await chooseOfficialBrowser({ profileDir, preferred });
      assert.equal(selected.executable, preferred);
      assert.equal(selected.name, name);
      assert.equal(selected.profileDir, profileDir + '-' + family);
    }
  } finally {
    await rm(root, { recursive:true, force:true });
  }
});

test('a fully observed grid replaces old rows while untouched tabs remain', () => {
  const { snapshot } = mergeOfficialStash(baseline, [
    { path:name, items:[ring], observedAt, complete:true, kind:'quadStash' },
  ]);
  assert.deepEqual(snapshot.items.map(({ id }) => id).sort(), ['atlas-original', 'listed', 'map-before']);
  assert.equal(snapshot.coverage.tabs.find((entry) => entry.name === name).status, 'complete');
});

test('changing the amount of a visible currency stack does not duplicate it', () => {
  const coin = { name:'카오스 오브', base:'카오스 오브' };
  const old = { ...coin, id:'atlas-coin', tab:'화폐', details:'수량: 3' };
  const prior = { ...baseline, items:[old] };
  const { snapshot } = mergeOfficialStash(prior,[{ path:'화폐', items:[{ ...coin, details:'수량: 20' }],
    observedAt, kind:'currencyStash', complete:false }]);
  assert.deepEqual(snapshot.items.map(({ id, details }) => [id, details]), [['atlas-coin', '수량: 20']]);
});

test('the hosted package preserves owned icons and omits unrelated content', () => {
  const officialAccountKey = 'a'.repeat(64);
  const coverage = { ...baseline.coverage, officialAccountKey };
  const snapshot = { ...baseline, observedAt, coverage, items:[{
    ...ring, id:'atlas-original', tab:name, iconUrl:'https://web.poecdn.com/image.png',
  }] };
  const ownerId = '645a6890-b2f8-4301-bed1-c725147949f3';
  const id = createHash('sha256').update(ownerId + ':' + 'atlas-original').digest('hex').slice(0,24);
  const iconPath = ownerId + '/00000000-0000-0000-0000-000000000000/' + 'f'.repeat(64) + '.png';
  const result = hostedStashManifest(snapshot, { ownerId, officialAccountKey, icons:{ [id]:iconPath } });
  assert.deepEqual(result.assets, []);
  assert.deepEqual(result.data.documents, []);
  assert.deepEqual(result.data.revisions, []);
  assert.deepEqual(result.data.markets, []);
  assert.equal(result.data.stash.observed_at, observedAt);
  assert.equal(result.data.stash.items[0].id, id);
  assert.equal(result.data.stash.items[0].iconPath, iconPath);
  assert.equal(result.data.stash.items[0].iconUrl, snapshot.items[0].iconUrl);
  assert.throws(() => hostedStashManifest(snapshot, { ownerId:'unconfigured' }), /연결된 계정/u);
  assert.throws(() => hostedStashManifest(snapshot, { ownerId, officialAccountKey:'b'.repeat(64) }), /일치하지 않습니다/u);
});

test('hosted upload uses the verified form and reports its save result', async () => {
  const reportDir = await mkdtemp(join(tmpdir(), 'poe-hosted-upload-test-'));
  const report = join(reportDir, 'report');
  await mkdir(report);
  const officialAccountKey = 'a'.repeat(64);
  const coverage = { ...baseline.coverage, officialAccountKey };
  await writeFile(join(report, 'stash-inventory.json'), JSON.stringify({ ...baseline, observedAt, coverage }));
  let file, submitted = false;
  const ownerId = '645a6890-b2f8-4301-bed1-c725147949f3';
  const signal = AbortSignal.timeout(4000);
  const browser = {
    setHostedManifest:async (selected) => {
      file = selected;
      const body = JSON.parse(await readFile(selected,'utf8'));
      assert.equal(body.data.stash.items.length,baseline.items.length);
      assert.equal(body.ownerId,ownerId);
    },
    evaluatePage:async (_action, [operation]) => {
      if (operation === 'submit') { assert.ok(file); submitted = true; return true; }
      return submitted ? { ready:true, result:1 } : { ready:true };
    },
  };
  try {
    const opened = await openHostedStashSession({
      openReader:async () => browser, openLogin:async () => assert.fail('reopened a signed-in site'), signal,
    });
    const result = await uploadHostedStash({ browser:opened, reportDir, binding:{ ownerId, officialAccountKey }, signal });
    assert.equal(result, '운영 사이트 반영 완료');
    await assert.rejects(readFile(file), { code:'ENOENT' });
  } finally {
    await rm(reportDir,{recursive:true,force:true});
  }
});
