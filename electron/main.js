const { app, BrowserWindow, ipcMain, Menu, nativeImage, screen, Tray } = require('electron');
const { spawn } = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');
const readline = require('node:readline');
const { pathToFileURL } = require('node:url');

const defaults = Object.freeze({
  theme: 'liquid-clear',
  motionPreset: 'silky',
  showBadge: true,
  launchAtStartup: false,
  enabled: true,
});
const themes = new Set(['liquid-clear', 'prism-frost', 'aurora-glass', 'obsidian-glass']);
const motions = new Set(['silky', 'snappy', 'bouncy']);
const nativeSources = new Set(['uia', 'mouse', 'caret', 'cursor']);
const preload = path.join(__dirname, 'preload.js');
const rendererPages = new WeakMap();

let settings = defaults;
let settingsFile;
let studio;
let overlay;
let overlayBounds;
let overlayLoaded = false;
let pendingCopy;
let tray;
let sensor;
let sensorReady = false;
let restartSensor;
let eventId = 0;
let quitting = false;

function loginItemOptions() {
  if (app.isPackaged) {
    return { args: ['--background'] };
  }
  return {
    path: process.execPath,
    args: [app.getAppPath(), '--background'],
  };
}

function getSystemStartupEnabled() {
  try {
    return Boolean(app.getLoginItemSettings(loginItemOptions()).openAtLogin);
  } catch {
    return false;
  }
}

function applySystemStartup(enabled) {
  try {
    app.setLoginItemSettings({
      ...loginItemOptions(),
      openAtLogin: Boolean(enabled),
    });
  } catch (error) {
    console.error('Could not update Windows startup setting:', error.message);
  }
}

function validatedSettings(partial, current) {
  const next = { ...current };
  if (!partial || typeof partial !== 'object') return next;

  if (themes.has(partial.theme)) next.theme = partial.theme;
  if (motions.has(partial.motionPreset)) next.motionPreset = partial.motionPreset;
  for (const key of ['showBadge', 'launchAtStartup', 'enabled']) {
    if (typeof partial[key] === 'boolean') next[key] = partial[key];
  }
  return next;
}

function loadSettings() {
  const startupFromOs = getSystemStartupEnabled();
  try {
    settings = validatedSettings(JSON.parse(fs.readFileSync(settingsFile, 'utf8')), defaults);
    settings = { ...settings, launchAtStartup: startupFromOs };
    return false;
  } catch (error) {
    if (error.code !== 'ENOENT') console.error('Could not load GlassCopy settings:', error.message);
    settings = { ...defaults, launchAtStartup: startupFromOs };
    return true;
  }
}

function writeSettings(next) {
  const temporary = settingsFile + '.tmp';
  try {
    fs.mkdirSync(path.dirname(settingsFile), { recursive: true });
    fs.writeFileSync(temporary, JSON.stringify(next, null, 2) + '\n', 'utf8');
    fs.renameSync(temporary, settingsFile);
  } catch (error) {
    try { fs.rmSync(temporary, { force: true }); } catch { /* Preserve the original error. */ }
    throw error;
  }
}

function setSettings(partial) {
  const next = validatedSettings(partial, settings);
  if (Object.keys(defaults).every(key => next[key] === settings[key])) return settings;

  const startupChanged = next.launchAtStartup !== settings.launchAtStartup;
  if (startupChanged) {
    applySystemStartup(next.launchAtStartup);
    next.launchAtStartup = getSystemStartupEnabled();
  }

  const enabledChanged = next.enabled !== settings.enabled;
  writeSettings(next);
  settings = next;
  if (!settings.enabled && pendingCopy?.source !== 'demo') pendingCopy = undefined;
  if (enabledChanged) {
    if (settings.enabled) startSensor();
    else stopSensor();
  }
  for (const window of [studio, overlay]) {
    if (window && !window.isDestroyed() && !window.webContents.isLoadingMainFrame()) {
      window.webContents.send('glass-copy:settings-change', settings);
    }
  }
  refreshTrayMenu();
  return settings;
}

function loadPage(window, page) {
  let url;
  const rawDev = !app.isPackaged ? process.env.VITE_DEV_SERVER_URL : undefined;
  if (rawDev) {
    try {
      const parsed = new URL(page, rawDev.endsWith('/') ? rawDev : rawDev + '/');
      if (parsed.protocol === 'http:' && (parsed.hostname === 'localhost' || parsed.hostname === '127.0.0.1')) {
        url = parsed.href;
      }
    } catch { /* Fall back to local dist file. */ }
  }
  const filename = path.join(app.getAppPath(), 'dist', page);
  window.webContents.setWindowOpenHandler(() => ({ action: 'deny' }));
  window.webContents.on('will-navigate', event => event.preventDefault());
  rendererPages.set(window.webContents, url || pathToFileURL(filename).href);
  const loaded = url ? window.loadURL(url) : window.loadFile(filename);
  loaded.catch(error => {
    if (!quitting && !window.isDestroyed()) console.error('Could not load ' + page + ':', error.message);
  });
}

function virtualDesktopBounds() {
  const displays = screen.getAllDisplays();
  const x = Math.min(...displays.map(display => display.bounds.x));
  const y = Math.min(...displays.map(display => display.bounds.y));
  const right = Math.max(...displays.map(({ bounds }) => bounds.x + bounds.width));
  const bottom = Math.max(...displays.map(({ bounds }) => bounds.y + bounds.height));
  return { x, y, width: right - x, height: bottom - y };
}

function createOverlay() {
  overlayBounds = virtualDesktopBounds();
  overlayLoaded = false;
  const window = new BrowserWindow({
    ...overlayBounds,
    show: false,
    transparent: true,
    frame: false,
    hasShadow: false,
    skipTaskbar: true,
    focusable: false,
    resizable: false,
    movable: false,
    thickFrame: false,
    fullscreenable: false,
    webPreferences: { preload, contextIsolation: true, sandbox: true, backgroundThrottling: false },
  });
  overlay = window;
  window.setIgnoreMouseEvents(true, { forward: false });
  window.setAlwaysOnTop(true, 'screen-saver');
  window.setVisibleOnAllWorkspaces(true);
  window.webContents.on('did-start-loading', () => { overlayLoaded = false; });
  window.webContents.on('did-finish-load', () => {
    window.showInactive();
    // Windows may constrain the initial bounds to the work area.
    window.setBounds(overlayBounds);
    overlayLoaded = true;
    if (pendingCopy) {
      const copy = pendingCopy;
      pendingCopy = undefined;
      dispatchCopy(copy);
    }
  });
  window.on('closed', () => {
    overlay = undefined;
    overlayLoaded = false;
  });
  loadPage(window, 'overlay.html');
}

function resizeOverlay() {
  if (!overlay || overlay.isDestroyed()) {
    createOverlay();
    return;
  }
  overlayBounds = virtualDesktopBounds();
  overlay.setBounds(overlayBounds);
}

function createStudio() {
  const window = new BrowserWindow({
    width: 820,
    height: 530,
    minWidth: 740,
    minHeight: 490,
    show: false,
    frame: false,
    transparent: false,
    backgroundColor: '#090c12',
    webPreferences: { preload, contextIsolation: true, sandbox: true },
  });
  window.on('close', event => {
    if (quitting) return;
    event.preventDefault();
    window.hide();
  });
  window.on('closed', () => { studio = undefined; });
  loadPage(window, 'settings.html');
  return window;
}

function showStudio() {
  if (!studio || studio.isDestroyed()) studio = createStudio();
  if (studio.isMinimized()) studio.restore();
  studio.show();
  studio.focus();
}

function isPoint(point) {
  return point && Number.isFinite(point.x) && Number.isFinite(point.y);
}

function isRect(rect) {
  return isPoint(rect) && Number.isFinite(rect.w) && Number.isFinite(rect.h)
    && rect.w > 0 && rect.h > 0 && Number.isFinite(rect.x + rect.w) && Number.isFinite(rect.y + rect.h);
}

function toLocalPoint(point) {
  return { x: point.x - overlayBounds.x, y: point.y - overlayBounds.y };
}

function toLocalRect(rect, physical) {
  if (!physical) return { ...toLocalPoint(rect), w: rect.w, h: rect.h };
  const x = Math.floor(rect.x);
  const y = Math.floor(rect.y);
  // Select the conversion display from the selection itself.
  const dip = screen.screenToDipRect(null, {
    x,
    y,
    width: Math.ceil(rect.x + rect.w) - x,
    height: Math.ceil(rect.y + rect.h) - y,
  });
  return { ...toLocalPoint(dip), w: Math.max(1, dip.width), h: Math.max(1, dip.height) };
}

function dispatchCopy(copy) {
  if (!overlay || !overlayLoaded) {
    pendingCopy = copy;
    return;
  }

  const physical = copy.source !== 'demo';
  const cursor = physical
    ? screen.screenToDipPoint({ x: Math.round(copy.cursor.x), y: Math.round(copy.cursor.y) })
    : copy.cursor;
  overlay.webContents.send('glass-copy:copy-event', {
    ...copy,
    id: ++eventId,
    rects: copy.rects.map(rect => toLocalRect(rect, physical)),
    cursor: toLocalPoint(cursor),
  });
}

function centeredDemoRect() {
  const display = studio?.isVisible() && !studio.isMinimized()
    ? screen.getDisplayMatching(studio.getBounds())
    : screen.getDisplayNearestPoint(screen.getCursorScreenPoint());
  const area = display.workArea;
  const w = Math.min(320, area.width);
  const h = Math.min(36, area.height);
  return { x: Math.round(area.x + (area.width - w) / 2), y: Math.round(area.y + (area.height - h) / 2), w, h };
}

function triggerDemo(payload) {
  const rects = Array.isArray(payload?.rects) ? payload.rects.filter(isRect).slice(0, 48) : [];
  if (rects.length === 0) rects.push(centeredDemoRect());
  const last = rects[rects.length - 1];
  const cursor = isPoint(payload?.cursor) ? payload.cursor : { x: last.x + last.w, y: last.y + last.h / 2 };
  const text = typeof payload?.text === 'string' ? payload.text : 'GlassCopy preview';
  let end = Math.min(160, text.length);
  if (end < text.length && /[\uD800-\uDBFF]/.test(text[end - 1])) end--;
  dispatchCopy({
    type: 'copy',
    timestamp: Date.now(),
    source: 'demo',
    text: text.slice(0, end),
    charCount: text.length,
    rects,
    cursor,
  });
}

function createTrayImage() {
  const size = 32;
  const pixels = Buffer.alloc(size * size * 4);
  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      const dx = Math.max(8 - x, x - 23, 0);
      const dy = Math.max(8 - y, y - 23, 0);
      const alpha = Math.min(1, Math.max(0, 7.5 - Math.hypot(dx, dy)));
      const inside = x >= 7 && x <= 24 && y >= 10 && y <= 21;
      const rim = inside && (x <= 8 || x >= 23 || y === 10 || y === 21);
      const sheen = inside && x - y >= 1 && x - y <= 4;
      const [r, g, b] = rim ? [206, 239, 255]
        : sheen ? [93, 167, 223] : inside ? [48, 98, 150] : [18, 31, 52];
      const offset = (y * size + x) * 4;
      pixels[offset] = Math.round(b * alpha);
      pixels[offset + 1] = Math.round(g * alpha);
      pixels[offset + 2] = Math.round(r * alpha);
      pixels[offset + 3] = Math.round(255 * alpha);
    }
  }
  const png = nativeImage.createFromBitmap(pixels, { width: size, height: size }).toPNG();
  return nativeImage.createFromBuffer(png);
}

function refreshTrayMenu() {
  if (!tray) return;
  tray.setContextMenu(Menu.buildFromTemplate([
    { label: '打开 GlassCopy', click: showStudio },
    { label: settings.enabled ? '暂停监听' : '恢复监听', click: () => {
      try {
        setSettings({ enabled: !settings.enabled });
      } catch (error) {
        console.error('Could not save GlassCopy settings:', error.message);
      }
    } },
    { label: '开机自启动', type: 'checkbox', checked: settings.launchAtStartup, click: item => {
      try {
        setSettings({ launchAtStartup: item.checked });
      } catch (error) {
        console.error('Could not update startup setting:', error.message);
      }
    } },
    { label: '预览特效', click: () => triggerDemo() },
    { type: 'separator' },
    { label: '退出', click: () => app.quit() },
  ]));
}

function sendSensorConfig() {
  if (sensorReady && sensor?.stdin.writable) {
    sensor.stdin.write(JSON.stringify({ type: 'config', anyCopy: false }) + '\n');
  }
}

function handleSensorLine(line) {
  let message;
  try {
    message = JSON.parse(line);
  } catch {
    return;
  }
  if (message?.type === 'ready') {
    sensorReady = true;
    sendSensorConfig();
    return;
  }
  if (message?.type === 'dismiss') {
    if (overlay && overlayLoaded && !overlay.isDestroyed()) {
      overlay.webContents.send('glass-copy:dismiss');
    }
    return;
  }
  if (!settings.enabled || message?.type !== 'copy' || !nativeSources.has(message.source)
    || !Array.isArray(message.rects) || !isPoint(message.cursor)) return;
  dispatchCopy({ ...message, rects: message.rects.filter(isRect).slice(0, 48) });
}

function stopSensor() {
  clearTimeout(restartSensor);
  restartSensor = undefined;
  const current = sensor;
  sensor = undefined;
  sensorReady = false;
  if (!current) return;
  try {
    if (current.stdin.writable) current.stdin.end('{"type":"quit"}\n');
  } catch { /* Ignore closed pipe. */ }
  setTimeout(() => {
    try { if (current.exitCode === null) current.kill(); } catch { /* Already exited. */ }
  }, 400);
}

function startSensor() {
  if (process.platform !== 'win32' || quitting || !settings.enabled || sensor) return;
  const appPath = app.getAppPath();
  const candidates = [path.join(appPath, 'native', 'CopySensor.exe')];
  if (app.isPackaged) {
    candidates.unshift(path.join(process.resourcesPath, 'native', 'CopySensor.exe'),
      path.join(appPath + '.unpacked', 'native', 'CopySensor.exe'));
  }
  const executable = candidates.find(candidate => fs.existsSync(candidate));
  if (!executable) {
    console.error('Could not find native/CopySensor.exe.');
    return;
  }

  const child = spawn(executable, [], { windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'] });
  sensor = child;
  sensorReady = false;
  let failedToStart = false;
  readline.createInterface({ input: child.stdout, crlfDelay: Infinity }).on('line', handleSensorLine);
  child.stderr.setEncoding('utf8');
  child.stderr.on('data', message => console.error(message.trimEnd()));
  child.stdin.on('error', error => {
    if (error.code !== 'EPIPE' && error.code !== 'ERR_STREAM_DESTROYED') {
      console.error('Could not send a command to CopySensor:', error.message);
    }
  });
  child.on('error', error => {
    failedToStart = true;
    console.error('Could not start CopySensor:', error.message);
  });
  child.once('close', () => {
    if (sensor === child) {
      sensor = undefined;
      sensorReady = false;
    }
    if (!quitting && settings.enabled && !failedToStart) restartSensor = setTimeout(startSensor, 1000);
  });
}

function isRenderer(event, window) {
  if (!window || window.isDestroyed() || event.sender !== window.webContents
    || event.senderFrame !== window.webContents.mainFrame) return false;
  return event.senderFrame.url === rendererPages.get(event.sender);
}

function registerIpc() {
  ipcMain.handle('glass-copy:get-settings', event => {
    if (!isRenderer(event, studio) && !isRenderer(event, overlay)) throw new Error('Unknown GlassCopy renderer.');
    return settings;
  });
  ipcMain.handle('glass-copy:update-settings', (event, partial) => {
    if (!isRenderer(event, studio)) throw new Error('Open GlassCopy Studio to update settings.');
    return setSettings(partial);
  });
  ipcMain.handle('glass-copy:trigger-demo', (event, payload) => {
    if (!isRenderer(event, studio)) throw new Error('Open GlassCopy Studio to preview an effect.');
    triggerDemo(payload);
  });
  ipcMain.on('glass-copy:minimize', event => {
    if (isRenderer(event, studio)) studio.minimize();
  });
  ipcMain.on('glass-copy:close', event => {
    if (isRenderer(event, studio)) studio.close();
  });
}

if (!app.requestSingleInstanceLock()) {
  app.quit();
} else {
  app.on('second-instance', () => {
    if (app.isReady() && !quitting) showStudio();
  });
  app.on('activate', () => {
    if (!quitting) showStudio();
  });
  app.on('window-all-closed', () => {
    // The tray owns the application lifecycle.
  });
  app.on('before-quit', () => {
    quitting = true;
    clearTimeout(restartSensor);
    if (sensor?.stdin.writable) sensor.stdin.end('{"type":"quit"}\n');
  });
  app.whenReady().then(() => {
    settingsFile = path.join(app.getPath('userData'), 'settings.json');
    const firstLaunch = loadSettings();
    if (firstLaunch) {
      try {
        writeSettings(settings);
      } catch (error) {
        console.error('Could not initialize GlassCopy settings:', error.message);
      }
    }
    registerIpc();
    createOverlay();
    studio = createStudio();
    tray = new Tray(createTrayImage());
    tray.setToolTip('GlassCopy');
    tray.on('click', showStudio);
    refreshTrayMenu();
    for (const event of ['display-added', 'display-removed', 'display-metrics-changed']) {
      screen.on(event, resizeOverlay);
    }
    if (!process.argv.includes('--background')) showStudio();
    startSensor();
  }).catch(error => {
    console.error('Could not start GlassCopy:', error.message);
    app.quit();
  });
}
