import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { access, lstat, mkdir, readFile, realpath } from 'node:fs/promises';
import { homedir } from 'node:os';
import { basename, delimiter, isAbsolute, join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';

const origin = 'https://exile.kr';
const officialOrigin = 'https://poe.kakaogames.com';
const officialLogin = officialOrigin + '/login';
const officialAccount = officialOrigin + '/my-account';
const hostedOrigin = 'https://poe.pineai.dev';
const hostedImport = hostedOrigin + '/account/import';
const hostedLogin = hostedOrigin + '/login';
const atlasPage = `${origin}/poe1/stash-atlas`;
const tabsPath = '/api/poe/stash/tabs';
const itemsPath = '/api/poe/stash/items-batch';
const activeProfiles = new Set();

async function findBrowser() {
  let candidates;
  if (process.platform === 'win32') {
    const roots = [process.env['ProgramFiles(x86)'], process.env.ProgramFiles, process.env.LOCALAPPDATA].filter(Boolean);
    candidates = ['Google/Chrome/Application/chrome.exe', 'Microsoft/Edge/Application/msedge.exe',
      'BraveSoftware/Brave-Browser/Application/brave.exe']
      .flatMap((app) => roots.map((root) => join(root, app)));
  } else if (process.platform === 'darwin') {
    candidates = ['/Applications', join(homedir(), 'Applications')].flatMap((root) =>
      ['Microsoft Edge', 'Google Chrome', 'Brave Browser'].map((app) => join(root, `${app}.app`, 'Contents', 'MacOS', app)));
  } else {
    candidates = ['microsoft-edge', 'microsoft-edge-stable', 'google-chrome', 'google-chrome-stable', 'chromium', 'brave', 'brave-browser']
      .flatMap((app) => (process.env.PATH ?? '').split(delimiter).filter(isAbsolute).map((root) => join(root, app)));
  }
  for (const candidate of candidates) {
    if (await access(candidate).then(() => true, () => false)) return candidate;
  }
  throw new Error('보관함 동기화에 사용할 Brave, Edge 또는 Chrome을 찾지 못했습니다.');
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
    failure ??= new Error('보관함 동기화 브라우저와 연결이 끊겼습니다.');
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
      const timer = setTimeout(() => finish(Object.assign(
        new Error('연동 브라우저가 응답하지 않았습니다.'), { code:'ETIMEDOUT' },
      )), timeout);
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

export async function chooseOfficialBrowser({ profileDir, preferred }) {
  const canUseDefault = typeof preferred === 'string' && isAbsolute(preferred) &&
    /^(chrome|msedge|brave)\.exe$/iu.test(basename(preferred)) && await access(preferred).then(() => true, () => false);
  const executable = canUseDefault ? preferred : await findBrowser();
  const filename = basename(executable).toLowerCase();
  const family = filename.startsWith('brave') ? 'brave' : /^(?:msedge|microsoft[ -]edge)/u.test(filename) ? 'edge' : 'chrome';
  const names = { brave:'Brave', edge:'Microsoft Edge', chrome:'Chrome' };
  const selectedProfile = family === 'chrome' ? profileDir : profileDir + '-' + family;
  return { executable, name:names[family], profileDir:selectedProfile };
}

export async function launchOfficialLoginBrowser({ profileDir, executable, signal, hosted = false }) {
  signal.throwIfAborted();
  await mkdir(profileDir, { recursive:true, mode:0o700 });
  const profilePath = await realpath(profileDir);
  signal.throwIfAborted();
  // Authentication takes place in a normal, user-controlled Chrome or Edge window.
  const browser = spawn(executable, [
    '--user-data-dir=' + profilePath, '--no-first-run', '--no-default-browser-check',
    '--disable-background-mode', '--new-window', hosted ? hostedLogin : officialLogin,
  ], { stdio:'ignore' });
  await once(browser, 'spawn');
  browser.unref();
  return {
    async waitForClose() {
      const deadline = AbortSignal.timeout(6_000);
      if (browser.exitCode === null && browser.signalCode === null) {
        try {
          await once(browser, 'exit', { signal:AbortSignal.any([signal, deadline]) });
        } catch (error) {
          signal.throwIfAborted();
          if (deadline.aborted) throw new Error('로그인 창을 닫은 뒤 보관함 동기화를 다시 눌러 주세요.');
          throw error;
        }
      }
      // A Windows launcher may exit before the main browser process; allow
      // its profile to finish shutting down after the user closes the window.
      await delay(750, undefined, { signal });
    },
  };
}

export async function openStashBrowser({ profileDir, signal, onStatus, official = false, hosted = false, executable }) {
  const startPage = hosted ? hostedImport : official ? officialLogin : atlasPage;
  const expectedOrigin = hosted ? hostedOrigin : official ? officialOrigin : origin;
  const isAllowedPage = hosted ? (url) => url === hostedImport || url === hostedLogin
    : official ? (url) => url.startsWith(officialOrigin + '/') : isAtlasPage;
  signal?.throwIfAborted();
  if (typeof profileDir !== 'string' || !isAbsolute(profileDir)) {
    throw new Error('보관함 동기화 프로필 경로를 확인해 주세요.');
  }
  if (typeof WebSocket !== 'function') throw new Error('보관함 동기화에는 Node.js 22 이상이 필요합니다.');
  const browserExecutable = executable ?? await findBrowser();
  await mkdir(profileDir, { recursive: true, mode: 0o700 });
  const profilePath = await realpath(profileDir);
  const profileKey = process.platform === 'win32' ? profilePath.toLowerCase() : profilePath;
  const previousEndpoint = await localEndpoint(profilePath);
  signal?.throwIfAborted();
  if (activeProfiles.has(profileKey)) throw new Error('보관함 동기화가 이미 실행 중입니다.');
  activeProfiles.add(profileKey);

  let browser;
  let launchError;
  let launcherClosed;
  let connection;
  const sessions = new Map();
  let officialTargetId;
  let lastTabsPath;
  let closing;

  async function connectOwnedBrowser(requestSignal) {
    while (true) {
      requestSignal.throwIfAborted();
      if (launchError || browser.signalCode || (browser.exitCode !== null && browser.exitCode !== 0)) {
        throw new Error('보관함 동기화 브라우저를 시작하지 못했습니다.');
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

  async function allowedTargets(requestSignal) {
    const { targetInfos } = await connection.send('Target.getTargets', undefined, undefined, requestSignal);
    return targetInfos.filter(({ type, url }) => type === 'page' && isAllowedPage(url));
  }

  async function targetForAtlas(requestSignal) {
    const targets = await allowedTargets(requestSignal);
    return officialTargetId ? targets.find(({ targetId }) => targetId === officialTargetId) : targets[0];
  }

  async function sessionFor(targetId, requestSignal) {
    if (!sessions.has(targetId)) {
      const { sessionId } = await connection.send('Target.attachToTarget', { targetId, flatten: true }, undefined, requestSignal);
      sessions.set(targetId, sessionId);
    }
    return sessions.get(targetId);
  }

  async function atlasLoaded(requestSignal) {
    const target = await targetForAtlas(requestSignal);
    if (!target) return false;
    const sessionId = await sessionFor(target.targetId, requestSignal);
    const { frameTree: { frame } } = await connection.send('Page.getFrameTree', undefined, sessionId, requestSignal);
    return isAllowedPage(frame.url) && frame.securityOrigin === expectedOrigin;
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

  async function evaluateTarget(target, operation, args, requestSignal) {
    try {
      const sessionId = await sessionFor(target.targetId, requestSignal);
      const evaluated = await connection.send('Runtime.evaluate', {
        expression: '(' + operation.toString() + ')(...' + JSON.stringify(args) + ')',
        returnByValue: true,
      }, sessionId, requestSignal);
      if (evaluated.exceptionDetails) throw new Error(hosted
        ? '운영 사이트의 보관함 저장 화면을 읽지 못했습니다.' : '카카오 PoE 공식 화면을 읽지 못했습니다.');
      return evaluated.result.value;
    } catch (error) {
      if (/context was destroyed|find context|target .*closed|no target with given id|no session with given id/i.test(error.message)) {
        sessions.delete(target.targetId);
        return null;
      }
      throw error;
    }
  }

  async function evaluatePage(operation, args, requestSignal = signal) {
    const target = await targetForAtlas(requestSignal);
    return target ? evaluateTarget(target, operation, args, requestSignal) : null;
  }

  async function checkOfficialLogin(operation, requestSignal = signal) {
    let delayed;
    for (const target of await allowedTargets(requestSignal)) {
      try {
        const status = await evaluateTarget(target, operation, ['login-status'], requestSignal);
        if (status?.signedIn) {
          officialTargetId = target.targetId;
          return status;
        }
      } catch (error) {
        if (error?.code !== 'ETIMEDOUT') throw error;
        delayed = error;
      }
    }
    if (delayed) throw delayed;
    return null;
  }

  async function navigateToOfficialAccount(requestSignal = signal) {
    const target = await targetForAtlas(requestSignal);
    if (!target) throw new Error('로그인이 확인된 카카오 PoE 탭을 찾지 못했습니다.');
    const sessionId = await sessionFor(target.targetId, requestSignal);
    if (!/^\/my-account\/?$/u.test(new URL(target.url).pathname)) {
      const { errorText } = await connection.send('Page.navigate', { url:officialAccount }, sessionId, requestSignal);
      if (errorText && errorText !== 'net::ERR_ABORTED') throw new Error('카카오 PoE 계정 화면을 열지 못했습니다.');
    }
    await connection.send('Page.bringToFront', undefined, sessionId, requestSignal);
  }

  async function setHostedManifest(file, requestSignal = signal) {
    if (!hosted || !isAbsolute(file)) throw new Error('운영 사이트로 보낼 보관함 파일을 확인해 주세요.');
    const target = await targetForAtlas(requestSignal);
    if (!target) throw new Error('운영 사이트의 보관함 저장 화면을 찾을 수 없습니다.');
    const sessionId = await sessionFor(target.targetId, requestSignal);
    const { frameTree: { frame } } = await connection.send('Page.getFrameTree', undefined, sessionId, requestSignal);
    if (frame.url !== hostedImport || frame.securityOrigin !== hostedOrigin) throw new Error('운영 사이트 주소가 바뀌었습니다.');
    const { root } = await connection.send('DOM.getDocument', { depth:0 }, sessionId, requestSignal);
    const { nodeId } = await connection.send('DOM.querySelector', {
      nodeId:root.nodeId, selector:'input[name="manifest"][type="file"]',
    }, sessionId, requestSignal);
    if (!nodeId) throw new Error('운영 사이트에서 보관함 전송 입력을 찾지 못했습니다.');
    await connection.send('DOM.setFileInputFiles', { nodeId, files:[file] }, sessionId, requestSignal);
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
            sessions.delete(target.targetId);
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
    onStatus?.(hosted ? 'poe.pineai.dev의 보관함 저장 화면을 여는 중입니다.'
      : official ? '카카오 PoE 공식 웹을 여는 중입니다.' : '스태시 아틀라스 연동 브라우저를 여는 중입니다.');
    const deadline = AbortSignal.timeout(30_000);
    const wait = signal ? AbortSignal.any([signal, deadline]) : deadline;
    wait.throwIfAborted();
    browser = spawn(browserExecutable, [
      `--user-data-dir=${profilePath}`, '--remote-debugging-port=0', '--remote-debugging-address=127.0.0.1',
      '--no-first-run', '--no-default-browser-check', '--disable-background-mode', '--new-window', startPage,
    ], { stdio: 'ignore' });
    browser.once('error', (error) => { launchError = error; });
    launcherClosed = new Promise((resolve) => browser.once('close', resolve));
    await connectOwnedBrowser(wait);
    // Kakao's first page can already have redirected to its sign-in provider.
    // Wait for the official origin again in openOfficialStashSession.
    if (official && !hosted) return { evaluatePage, checkOfficialLogin, navigateToOfficialAccount, close };
    while (!await atlasLoaded(wait)) await delay(200, undefined, { signal: wait });
    if (hosted) return { evaluatePage, setHostedManifest, close };
    return { readJson, authorize, close };
  } catch (error) {
    await close();
    if (!signal?.aborted && (error.name === 'TimeoutError' || error.cause?.name === 'TimeoutError')) {
      throw new Error(official || hosted
        ? '동기화 전용 브라우저 창을 모두 닫고 보관함 동기화를 다시 눌러 주세요.'
        : '보관함 동기화 창을 열지 못했습니다. 기존 연동 창을 닫고 다시 시도해 주세요.');
    }
    throw error;
  }
}
