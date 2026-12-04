import { spawn } from 'node:child_process';
import { appendFileSync, existsSync } from 'node:fs';
import { readFile, rm, writeFile } from 'node:fs/promises';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';
import { officialPage } from './stash-official-page.mjs';
import { synchronizeOfficialStash } from './stash-official.mjs';
import { uploadHostedStash, waitForImportState } from './stash-hosted.mjs';

const folder = dirname(fileURLToPath(import.meta.url));
const events = join(folder, 'ego-events.jsonl');
const confirmation = join(folder, 'ego-confirmation.txt');
const cancelFile = join(folder, 'ego-cancel');
const kakaoLogin = 'https://poe.kakaogames.com/login';
const kakaoAccount = 'https://poe.kakaogames.com/my-account';
const siteImport = 'https://poe.pineai.dev/account/import';
const loginTimeout = 600_000;

const readText = (path) => readFile(path, 'utf8').catch((error) => {
  if (error.code === 'ENOENT') return '';
  throw error;
});

export async function runEgoStashWorker({ executable, reportDir, bindingFile, signal, onStatus, dryRun, confirmAccount }) {
  // Ego CLI emits script output at the end. Relay progress and the initial account confirmation as they happen.
  const args = JSON.stringify({ reportDir, bindingFile, dryRun });
  const script = `await (await import(${JSON.stringify(import.meta.url)})).syncThroughEgo(taskSpace, ${args})`;
  const child = spawn(executable, ['nodejs', '-e', script], { stdio:['ignore', 'ignore', 'pipe'], windowsHide:true });
  let diagnostic = '';
  child.stderr.on('data', (chunk) => {
    diagnostic = (diagnostic + chunk.toString('utf8')).slice(-2048);
  });
  let finished = false;
  const stopped = new Promise((resolve) => {
    child.once('close', resolve);
    child.once('error', resolve);
  }).then(() => { finished = true; });
  let offset = 0;
  try {
    while (true) {
      signal.throwIfAborted();
      const exited = finished;
      const content = await readText(events);
      const end = content.lastIndexOf('\n') + 1;
      if (end > offset) {
        const records = content.slice(offset, end).trimEnd().split('\n');
        offset = end;
        for (const line of records) {
          const { kind, message } = JSON.parse(line);
          if (kind === 'status') onStatus(message);
          if (kind === 'confirm') {
            await writeFile(confirmation, await confirmAccount(message) ? 'yes' : 'no', 'utf8');
          }
          if (kind === 'error') throw new Error(message);
          if (kind === 'result') {
            await stopped;
            return message;
          }
        }
      }
      if (exited) {
        const code = /\bEGO_[A-Z_]+\b/u.exec(diagnostic)?.[0];
        throw new Error('Ego 브라우저에서 보관함 작업을 실행하지 못했습니다.' + (code ? ' (' + code + ')' : ''));
      }
      await delay(500, undefined, { signal });
    }
  } finally {
    if (!finished) {
      await writeFile(cancelFile, '', 'utf8');
      await Promise.race([stopped, delay(5_000, undefined, { ref:false })]);
      if (!finished) child.kill();
      await stopped;
    }
  }
}

export async function syncThroughEgo(openTask, { reportDir, bindingFile, dryRun }) {
  const controller = new AbortController();
  const { signal } = controller;
  const watchCancel = setInterval(() => {
    if (existsSync(cancelFile)) controller.abort();
  }, 400);
  const write = (kind, message) => appendFileSync(events, JSON.stringify({ kind, message }) + '\n', 'utf8');
  const onStatus = (message) => write('status', message);
  let task;
  let userHasControl = false;

  try {
    onStatus('Ego 브라우저에서 카카오 PoE 로그인 상태를 확인합니다.');
    task = await openTask('PoE Tracker 보관함 동기화');
    const page = task.page('p1');
    const navigate = async (url) => {
      signal.throwIfAborted();
      await page.goto(url, { timeout:20_000 });
      await page.cdp('Page.bringToFront');
    };
    const browser = {
      evaluatePage:async (fn, args, requestSignal = signal) => {
        requestSignal.throwIfAborted();
        return page.evaluate('(' + fn.toString() + ')(...' + JSON.stringify(args) + ')');
      },
      setHostedManifest:async (file) => {
        signal.throwIfAborted();
        if (!await page.evaluate((url) => location.href === url, siteImport)) {
          throw new Error('운영 사이트의 보관함 저장 주소가 바뀌었습니다.');
        }
        await page.setInputFiles('loc=css:input[name="manifest"][type="file"]', [file]);
      },
    };
    const login = async (site) => {
      onStatus('Ego의 ' + site + ' 창에서 로그인한 뒤 브라우저 제어를 반환해 주세요.');
      signal.throwIfAborted();
      await task.handOff();
      userHasControl = true;
      await Promise.race([
        task.waitForControl({ interval:1_000, timeout:loginTimeout }),
        delay(loginTimeout, undefined, { signal, ref:false }).then(() => {
          throw new Error(site + ' 로그인 대기 시간이 지났습니다.');
        }),
      ]);
      userHasControl = false;
      signal.throwIfAborted();
    };
    const confirmAccount = async (account) => {
      write('confirm', account);
      while (true) {
        signal.throwIfAborted();
        const answer = await readText(confirmation);
        if (answer === 'yes' || answer === 'no') {
          await rm(confirmation);
          return answer === 'yes';
        }
        await delay(500, undefined, { signal });
      }
    };
    const kakaoStatus = async () => {
      signal.throwIfAborted();
      await page.waitForFunction(`(() => {
        const status = (${officialPage.toString()})('login-status');
        return status?.signedIn || status?.needsLogin;
      })()`, undefined, { timeout:15_000, polling:400 });
      return browser.evaluatePage(officialPage, ['login-status']);
    };
    await navigate(kakaoAccount);
    let status = await kakaoStatus();
    if (!status?.signedIn) {
      await navigate(kakaoLogin);
      status = await kakaoStatus();
      if (!status?.signedIn) {
        await login('카카오 PoE');
        await navigate(kakaoAccount);
        status = await kakaoStatus();
      }
      if (!status?.signedIn) throw new Error('Ego 브라우저에서 카카오 PoE 로그인이 확인되지 않았습니다.');
    }
    if (!status.accountPage) await navigate(kakaoAccount);
    const saved = await synchronizeOfficialStash({ browser, reportDir, signal, onStatus, dryRun,
      confirmAccount:dryRun ? undefined : confirmAccount });
    let result = dryRun ? saved : '로컬 저장 완료 · 운영 사이트 미연결 · ' + saved;

    if (!dryRun && bindingFile) {
      try {
        const binding = JSON.parse(await readFile(bindingFile, 'utf8'));
        await navigate(siteImport);
        const ready = () => waitForImportState(browser, signal,
          (state) => state?.ready || state?.needsLogin, 18_000);
        let state = await ready();
        if (state?.needsLogin && !state.ready) {
          await login('poe.pineai.dev');
          await navigate(siteImport);
          state = await ready();
        }
        if (!state?.ready) throw new Error('운영 사이트의 보관함 저장 화면을 열지 못했습니다.');
        result = await uploadHostedStash({ browser, reportDir, binding, signal, onStatus }) + ' · ' + saved;
      } catch (error) {
        signal.throwIfAborted();
        throw new Error('로컬 갱신 완료 · 운영 사이트 저장 실패: ' + error.message);
      }
    }
    await task.finish({ keep:[] });
    task = undefined;
    signal.throwIfAborted();
    write('result', result);
  } catch (error) {
    if (!signal.aborted) write('error', error.message);
  } finally {
    clearInterval(watchCancel);
    if (!userHasControl) await task?.finish({ keep:[] }).catch(() => {});
  }
}
