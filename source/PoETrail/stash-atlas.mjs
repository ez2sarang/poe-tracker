import { once } from 'node:events';
import { isAbsolute } from 'node:path';
import { readFile } from 'node:fs/promises';
import { createInterface } from 'node:readline';
import { chooseOfficialBrowser, launchOfficialLoginBrowser, openStashBrowser } from './stash-atlas-browser.mjs';
import { synchronizeStash } from './stash-atlas-data.mjs';
import { openOfficialStashSession, synchronizeOfficialStash } from './stash-official.mjs';
import { openHostedStashSession, uploadHostedStash } from './stash-hosted.mjs';
import { runEgoStashWorker } from './stash-ego.mjs';

const [reportDir, profileDir, ...options] = process.argv.slice(2);
const official = options.includes('--official');
const dryRun = options.includes('--dry-run');
const controller = new AbortController();
const canceled = () => controller.abort();
const write = (kind, message) => process.stdout.write(`${JSON.stringify({ kind, message })}\n`);
const onStatus = (message) => write('status', message);
let browser;

process.stdin.once('end', canceled);
const input = createInterface({ input:process.stdin });
async function ask(kind, message) {
  const answer = once(input, 'line', { signal:controller.signal });
  write(kind, message);
  return (await answer)[0].trim() === 'yes';
}
try {
  if (Number(process.versions.node.split('.')[0]) < 22) {
    throw new Error('보관함 동기화에는 Node.js 22 이상이 필요합니다.');
  }
  if (!reportDir || !profileDir || !isAbsolute(reportDir) || !isAbsolute(profileDir)) {
    throw new Error('보관함 보고서 또는 연결 프로필 위치를 확인해 주세요.');
  }
  const signal = controller.signal;
  const egoIndex = options.indexOf('--ego');
  const bindingIndex = options.indexOf('--hosted-binding');
  const bindingFile = bindingIndex >= 0 ? options[bindingIndex + 1] : undefined;
  if (official && egoIndex >= 0) {
    const message = await runEgoStashWorker({ executable:options[egoIndex + 1], reportDir, bindingFile,
      signal, onStatus, dryRun, confirmAccount:(account) => ask('confirm', account) });
    write('result', message);
  } else {
    await syncInDedicatedBrowser(signal, bindingFile);
  }
} catch (error) {
  if (controller.signal.aborted) {
    write('error', '보관함 동기화를 취소했습니다.');
  } else {
    write('error', error instanceof Error ? error.message : '보관함을 동기화하지 못했습니다.');
  }
  process.exitCode = 1;
} finally {
  await browser?.close().catch(() => {});
  input.close();
  process.stdin.removeListener('end', canceled);
  process.stdin.pause();
}

async function syncInDedicatedBrowser(signal, bindingFile) {
  const browserOption = options.indexOf('--browser');
  const selected = official ? await chooseOfficialBrowser({
    profileDir, preferred:browserOption >= 0 ? options[browserOption + 1] : undefined,
  }) : { profileDir };
  const openReader = () => openStashBrowser({ ...selected, signal, onStatus, official });
  browser = official ? await openOfficialStashSession({
    openReader, signal, onStatus,
  }) : await openReader();
  const synchronize = official ? synchronizeOfficialStash : synchronizeStash;
  const message = await synchronize({ browser, reportDir, signal, onStatus, dryRun,
    confirmAccount:dryRun ? undefined : (account) => ask('confirm', account) });
  if (official && !dryRun && bindingFile) {
    await browser.close();
    browser = undefined;
    try {
      const binding = JSON.parse(await readFile(bindingFile, 'utf8'));
      const siteBrowser = { ...selected, profileDir:selected.profileDir + '-site' };
      browser = await openHostedStashSession({
        openReader:() => openStashBrowser({ ...siteBrowser, signal, onStatus, hosted:true }),
        openLogin:() => launchOfficialLoginBrowser({ ...siteBrowser, signal, hosted:true }),
        waitForLogin:() => ask('login', selected.name + '에서 poe.pineai.dev 운영 계정으로 로그인하세요. '
          + '로그인이 끝나면 동기화 전용 창을 닫고 여기서 확인을 누르세요.'),
        signal,
      });
      const uploaded = await uploadHostedStash({ browser, reportDir, binding, signal, onStatus });
      write('result', uploaded + ' · ' + message);
    } catch (error) {
      if (signal.aborted) throw error;
      throw new Error('로컬 갱신 완료 · 운영 사이트 저장 실패: ' + error.message, { cause:error });
    }
  } else {
    write('result', official && !dryRun ? '로컬 저장 완료 · 운영 사이트 미연결 · ' + message : message);
  }
}
