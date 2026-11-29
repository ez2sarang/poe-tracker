import { isAbsolute } from 'node:path';
import { openStashBrowser } from './stash-atlas-browser.mjs';
import { synchronizeStash } from './stash-atlas-data.mjs';

const [reportDir, profileDir] = process.argv.slice(2);
const controller = new AbortController();
const canceled = () => controller.abort();
const write = (kind, message) => process.stdout.write(`${JSON.stringify({ kind, message })}\n`);
const onStatus = (message) => write('status', message);
let browser;

process.stdin.once('end', canceled);
process.stdin.resume();
try {
  if (Number(process.versions.node.split('.')[0]) < 22) {
    throw new Error('보관함 동기화에는 Node.js 22 이상이 필요합니다.');
  }
  if (!reportDir || !profileDir || !isAbsolute(reportDir) || !isAbsolute(profileDir)) {
    throw new Error('보관함 보고서 또는 연결 프로필 위치를 확인해 주세요.');
  }
  browser = await openStashBrowser({ profileDir, signal: controller.signal, onStatus });
  const message = await synchronizeStash({ browser, reportDir, signal: controller.signal, onStatus });
  write('result', message);
} catch (error) {
  if (controller.signal.aborted) {
    write('error', '보관함 동기화를 취소했습니다.');
  } else {
    write('error', error instanceof Error ? error.message : '보관함을 동기화하지 못했습니다.');
  }
  process.exitCode = 1;
} finally {
  await browser?.close().catch(() => {});
  process.stdin.removeListener('end', canceled);
  process.stdin.pause();
}
