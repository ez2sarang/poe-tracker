import { spawn } from 'node:child_process';
import { access, lstat, mkdir, readFile, realpath } from 'node:fs/promises';
import { homedir } from 'node:os';
import { delimiter, isAbsolute, join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';

const origin = 'https://exile.kr';
const atlasPage = `${origin}/poe1/stash-atlas`;
const tabsPath = '/api/poe/stash/tabs';
const itemsPath = '/api/poe/stash/items-batch';
const activeProfiles = new Set();

async function findBrowser() {
  let candidates;
  if (process.platform === 'win32') {
    const roots = [process.env['ProgramFiles(x86)'], process.env.ProgramFiles, process.env.LOCALAPPDATA].filter(Boolean);
    candidates = ['Google/Chrome/Application/chrome.exe', 'Microsoft/Edge/Application/msedge.exe']
      .flatMap((app) => roots.map((root) => join(root, app)));
  } else if (process.platform === 'darwin') {
    candidates = ['/Applications', join(homedir(), 'Applications')].flatMap((root) =>
      ['Microsoft Edge', 'Google Chrome'].map((app) => join(root, `${app}.app`, 'Contents', 'MacOS', app)));
  } else {
    candidates = ['microsoft-edge', 'microsoft-edge-stable', 'google-chrome', 'google-chrome-stable', 'chromium']
      .flatMap((app) => (process.env.PATH ?? '').split(delimiter).filter(isAbsolute).map((root) => join(root, app)));
  }
  for (const candidate of candidates) {
    if (await access(candidate).then(() => true, () => false)) return candidate;
  }
  throw new Error('스태시 아틀라스 연동에 사용할 Edge 또는 Chrome을 찾지 못했습니다.');
}

async function localEndpoint(profileDir) {
  const path = join(profileDir, 'DevToolsActivePort');
  try {
    const info = await lstat(path);
    if (!info.isFile() || info.size > 128) throw new Error('연동 브라우저의 로컬 연결 파일이 올바르지 않습니다.');
    const value = await readFile(path, 'utf8');
    const match = /^(\d{1,5})\r?\n(\/devtools\/browser\/[\da-f]{8}(?:-[\da-f]{4}){3}-[\da-f]{12})\r?\n?$/i.exec(value);
    if (match && Number(match[1]) > 0 && Number(match[1]) <= 65_535) return `ws://127.0.0.1:${match[1]}${match[2]}`;
  } catch (error) {
    if (error.code !== 'ENOENT') throw error;
  }
}

function connect(endpoint, signal) {
  signal.throwIfAborted();
  const socket = new WebSocket(endpoint);
  const pending = new Map();
  let sequence = 0;
  let failure;

  function disconnect() {
    failure ??= new Error('스태시 아틀라스 연동 브라우저와 연결이 끊겼습니다.');
    for (const finish of pending.values()) finish(failure);
  }

  socket.addEventListener('error', disconnect);
  socket.addEventListener('close', disconnect);
  socket.addEventListener('message', ({ data }) => {
    try {
      const { id, error, result } = JSON.parse(data);
      pending.get(id)?.(error ? new Error(error.message) : null, result);
    } catch {
      disconnect();
    }
  });
  const closed = new Promise((resolve) => socket.addEventListener('close', resolve, { once: true }));
  const ready = new Promise((resolve, reject) => {
    function finish(error) {
      signal.removeEventListener('abort', abort);
      socket.removeEventListener('open', open);
      socket.removeEventListener('error', failed);
      socket.removeEventListener('close', failed);
      if (error) reject(error);
      else resolve();
    }
    const open = () => finish();
    const failed = () => finish(failure);
    const abort = () => {
      finish(signal.reason);
      socket.close();
    };
    socket.addEventListener('open', open, { once: true });
    socket.addEventListener('error', failed, { once: true });
    socket.addEventListener('close', failed, { once: true });
    signal.addEventListener('abort', abort, { once: true });
  });

  async function send(method, params, sessionId, requestSignal, timeout = 10_000) {
    requestSignal?.throwIfAborted();
    if (failure || socket.readyState !== WebSocket.OPEN) throw failure ?? new Error('연동 브라우저 연결이 준비되지 않았습니다.');
    const id = ++sequence;
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => finish(new Error('연동 브라우저가 응답하지 않았습니다.')), timeout);
      const abort = () => finish(requestSignal.reason);
      function finish(error, result) {
        if (!pending.delete(id)) return;
        clearTimeout(timer);
        requestSignal?.removeEventListener('abort', abort);
        if (error) reject(error);
        else resolve(result);
      }
      pending.set(id, finish);
      requestSignal?.addEventListener('abort', abort, { once: true });
      try { socket.send(JSON.stringify({ id, method, params, sessionId })); }
      catch (error) { finish(error); }
    });
  }

  return { socket, ready, send, closed };
}

function isAtlasPage(url) {
  return url === atlasPage || url.startsWith(`${atlasPage}?`) || url.startsWith(`${atlasPage}#`);
}

async function fetchFromAtlas(path, expectedPage) {
  if (location.origin + location.pathname !== expectedPage) return null;
  const response = await fetch(path, {
    method: 'GET',
    credentials: 'same-origin',
    redirect: 'error',
    headers: { Accept: 'application/json' },
    signal: AbortSignal.timeout(25_000),
  });
  const payload = await response.json().catch(() => null);
  return { status: response.status, payload, retryAfter: response.headers.get('retry-after') };
}

export async function openStashBrowser({ profileDir, signal, onStatus }) {
  signal?.throwIfAborted();
  if (typeof profileDir !== 'string' || !isAbsolute(profileDir)) {
    throw new Error('스태시 아틀라스 연동 프로필 경로를 확인해 주세요.');
  }
  if (typeof WebSocket !== 'function') throw new Error('스태시 아틀라스 연동에는 Node.js 22 이상이 필요합니다.');
  const executable = await findBrowser();
  await mkdir(profileDir, { recursive: true, mode: 0o700 });
  const profilePath = await realpath(profileDir);
  const profileKey = process.platform === 'win32' ? profilePath.toLowerCase() : profilePath;
  const previousEndpoint = await localEndpoint(profilePath);
  signal?.throwIfAborted();
  if (activeProfiles.has(profileKey)) throw new Error('스태시 아틀라스 연동이 이미 실행 중입니다.');
  activeProfiles.add(profileKey);

  let browser;
  let launchError;
  let launcherClosed;
  let connection;
  let attached;
  let lastTabsPath;
  let closing;

  async function connectOwnedBrowser(requestSignal) {
    while (true) {
      requestSignal.throwIfAborted();
      if (launchError || browser.signalCode || (browser.exitCode !== null && browser.exitCode !== 0)) {
        throw new Error('스태시 아틀라스 연동 브라우저를 시작하지 못했습니다.');
      }
      // On Windows the launcher can exit normally after starting a standard-user browser.
      const endpoint = await localEndpoint(profilePath);
      if (endpoint && endpoint !== previousEndpoint) {
        connection = connect(endpoint, requestSignal);
        await connection.ready;
        return;
      }
      await delay(200, undefined, { signal: requestSignal });
    }
  }

  async function targetForAtlas(requestSignal) {
    const { targetInfos } = await connection.send('Target.getTargets', undefined, undefined, requestSignal);
    return targetInfos.find(({ type, url }) => type === 'page' && isAtlasPage(url));
  }

  async function sessionFor(targetId, requestSignal) {
    if (attached?.targetId !== targetId) {
      const { sessionId } = await connection.send('Target.attachToTarget', { targetId, flatten: true }, undefined, requestSignal);
      attached = { targetId, sessionId };
    }
    return attached.sessionId;
  }

  async function atlasLoaded(requestSignal) {
    const target = await targetForAtlas(requestSignal);
    if (!target) return false;
    const sessionId = await sessionFor(target.targetId, requestSignal);
    const { frameTree: { frame } } = await connection.send('Page.getFrameTree', undefined, sessionId, requestSignal);
    return isAtlasPage(frame.url) && frame.securityOrigin === origin;
  }

  async function fetchInTarget(target, path, requestSignal) {
    const sessionId = await sessionFor(target.targetId, requestSignal);
    const { result, exceptionDetails } = await connection.send('Runtime.evaluate', {
      expression: `(${fetchFromAtlas})(${JSON.stringify(path)}, ${JSON.stringify(atlasPage)})`,
      awaitPromise: true,
      returnByValue: true,
    }, sessionId, requestSignal, 30_000);
    if (exceptionDetails) throw new Error('스태시 아틀라스에 보관함 조회를 요청하지 못했습니다.');
    return result.value;
  }

  async function readJson(path, requestSignal = signal) {
    if (typeof path !== 'string' || ![tabsPath, itemsPath].includes(path.split('?')[0])) {
      throw new Error('지원하지 않는 스태시 아틀라스 조회 경로입니다.');
    }
    const url = new URL(path, origin);
    if (url.origin !== origin || url.hash) throw new Error('지원하지 않는 스태시 아틀라스 조회 경로입니다.');
    if (url.pathname === tabsPath) lastTabsPath = url.pathname + url.search;
    const target = await targetForAtlas(requestSignal);
    const response = target && await fetchInTarget(target, url.pathname + url.search, requestSignal);
    if (!response) throw new Error('연동 브라우저에서 스태시 아틀라스 화면을 열어 주세요.');
    return response;
  }

  async function authorize(requestSignal = signal) {
    if (!lastTabsPath) throw new Error('로그인 전에 보관함 목록 조회를 먼저 시작해 주세요.');
    requestSignal?.throwIfAborted();
    const deadline = AbortSignal.timeout(5 * 60_000);
    const wait = requestSignal ? AbortSignal.any([requestSignal, deadline]) : deadline;
    onStatus?.('연동 브라우저에서 카카오게임즈 또는 GGG 계정으로 로그인해 주세요.');

    try {
      const initialTarget = await targetForAtlas(wait);
      if (initialTarget) {
        const sessionId = await sessionFor(initialTarget.targetId, wait);
        await connection.send('Page.bringToFront', undefined, sessionId, wait);
      }
      while (true) {
        await delay(6_000, undefined, { signal: wait });
        const target = await targetForAtlas(wait);
        if (!target) continue;
        let response;
        try {
          response = await fetchInTarget(target, lastTabsPath, wait);
        } catch (error) {
          if (/context was destroyed|target navigated or closed|no session with given id/i.test(error.message)) {
            attached = undefined;
            continue;
          }
          throw error;
        }
        if (!response || response.status === 401 || response.status === 403) continue;
        if (response.status === 200) return;
        throw new Error(`로그인 확인 중 스태시 아틀라스에서 HTTP ${response.status} 응답을 받았습니다.`);
      }
    } catch (error) {
      if (deadline.aborted && !requestSignal?.aborted) throw new Error('5분 안에 스태시 아틀라스 로그인이 완료되지 않았습니다.');
      throw error;
    }
  }

  function close() {
    closing ??= (async () => {
      try {
        if (browser && connection?.socket.readyState !== WebSocket.OPEN) {
          await connectOwnedBrowser(AbortSignal.timeout(2_500)).catch(() => {});
        }
        if (connection) {
          await connection.send('Browser.close', undefined, undefined, undefined, 1_500).catch(() => {});
          await Promise.race([connection.closed, delay(1_500, undefined, { ref: false })]);
          connection.socket.close();
        }
        if (launcherClosed) await Promise.race([launcherClosed, delay(1_500, undefined, { ref: false })]);
        if (browser?.exitCode === null && browser.signalCode === null) browser.kill();
      } finally {
        activeProfiles.delete(profileKey);
      }
    })();
    return closing;
  }

  try {
    onStatus?.('스태시 아틀라스 연동 브라우저를 여는 중입니다.');
    const deadline = AbortSignal.timeout(30_000);
    const wait = signal ? AbortSignal.any([signal, deadline]) : deadline;
    wait.throwIfAborted();
    browser = spawn(executable, [
      `--user-data-dir=${profilePath}`, '--remote-debugging-port=0', '--remote-debugging-address=127.0.0.1',
      '--no-first-run', '--no-default-browser-check', '--disable-background-mode', '--new-window', atlasPage,
    ], { stdio: 'ignore' });
    browser.once('error', (error) => { launchError = error; });
    launcherClosed = new Promise((resolve) => browser.once('close', resolve));
    await connectOwnedBrowser(wait);
    while (!await atlasLoaded(wait)) await delay(200, undefined, { signal: wait });
    return { readJson, authorize, close };
  } catch (error) {
    await close();
    if (!signal?.aborted && (error.name === 'TimeoutError' || error.cause?.name === 'TimeoutError')) {
      throw new Error('스태시 아틀라스 연동 창을 열지 못했습니다. 기존 연동 창을 닫고 다시 시도해 주세요.');
    }
    throw error;
  }
}
