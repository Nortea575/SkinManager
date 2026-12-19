(async () => {
  'use strict';
  if (window !== window.top || location.origin !== 'https://claude.ai')
    throw new Error('SkinManager: select the top-level Claude chat page.');

  const theme = __SM_THEME__;
  const key = Symbol.for('ancimen.skinmanager.claude.v1');
  const pickKey = Symbol.for('ancimen.skinmanager.claude.pick');
  const root = document.documentElement;
  const media = matchMedia('(prefers-color-scheme: dark)');
  const zh = (document.documentElement.lang || navigator.language || '').toLowerCase().startsWith('zh');
  const T = (cn, en) => zh ? cn : en;
  const DB_NAME = 'ancimen-skinmanager-claude';
  const BUNDLE_STORE = 'bundles';
  const META_STORE = 'meta';
  const LAST = 'ancimen.skinmanager.claude.last.v1';
  const MAX_BUNDLE_BYTES = 96 * 1024 * 1024;
  const WEB_POLICY = '<meta http-equiv="Content-Security-Policy" content="default-src \'none\'; style-src \'unsafe-inline\'; base-uri \'none\'; form-action \'none\'">';

  function route() {
    const path = location.pathname;
    const scene = /^\/(?:new\/?)?$/.test(path) ? 'home' : /^\/chat\/[\w-]+\/?$/.test(path) ? 'chat' : null;
    if (!scene || document.querySelector('dialog[open],[aria-modal="true"]:not([aria-hidden="true"]),[role="alertdialog"],input[type="password"]')) return null;
    if (!document.querySelector('[data-testid="chat-input"],.ProseMirror[contenteditable="true"],main [role="textbox"][contenteditable="true"],[data-testid="user-message"],[data-testid="assistant-message"]')) return null;
    return scene;
  }

  // A background launch can reach DevTools before the chat input has mounted.
  if (document.hidden && !route() && /^\/(?:new\/?|chat\/[\w-]+\/?)?$/.test(location.pathname)) {
    const until = Date.now() + 12000;
    while (document.hidden && !route() && Date.now() < until) {
      if (document.querySelector('dialog[open],[aria-modal="true"]:not([aria-hidden="true"]),[role="alertdialog"],input[type="password"]')) break;
      await new Promise(resolve => setTimeout(resolve, 200));
    }
  }
  if (!route()) throw new Error('SkinManager: open a conversation or new chat, then close any dialog.');
  const previous = document[key];
  if (previous?.protocol === 'v14' && previous.open) { previous.open(); return 'SkinManager: ready'; }
  document[pickKey]?.();
  previous?.cancel?.();
  let legacyStop = previous?.active;
  if (previous?.open) { legacyStop?.(); legacyStop = null; }
  document.querySelector('[data-sm-claude-restored="v14"]')?.remove();
  const session = hex(crypto.getRandomValues(new Uint8Array(8)));

  const err = (cn, en) => new Error(T(cn, en));

  // Local-only recent-package cache. Failure is non-fatal: file selection still works.
  let dbPromise = null;
  function openDb() {
    if (dbPromise) return dbPromise;
    dbPromise = new Promise((resolve, reject) => {
      if (!('indexedDB' in window)) { reject(new Error('IndexedDB unavailable')); return; }
      const request = indexedDB.open(DB_NAME, 2);
      request.onupgradeneeded = () => {
        const db = request.result;
        if (!db.objectStoreNames.contains(BUNDLE_STORE)) db.createObjectStore(BUNDLE_STORE, { keyPath: 'digest' });
        if (!db.objectStoreNames.contains(META_STORE)) db.createObjectStore(META_STORE, { keyPath: 'digest' });
      };
      request.onsuccess = () => {
        const db = request.result;
        db.onversionchange = () => { db.close(); dbPromise = null; };
        resolve(db);
      };
      request.onerror = () => reject(request.error || new Error('IndexedDB unavailable'));
      request.onblocked = () => reject(new Error('IndexedDB blocked'));
    });
    dbPromise.catch(() => { dbPromise = null; });
    return dbPromise;
  }
  async function idbGetBundle(digest) {
    const db = await openDb();
    return await new Promise((resolve, reject) => {
      const request = db.transaction(BUNDLE_STORE, 'readonly').objectStore(BUNDLE_STORE).get(digest);
      request.onsuccess = () => resolve(request.result || null);
      request.onerror = () => reject(request.error);
    });
  }
  async function listMeta() {
    const db = await openDb();
    return await new Promise((resolve, reject) => {
      const request = db.transaction(META_STORE, 'readonly').objectStore(META_STORE).getAll();
      request.onsuccess = () => resolve(request.result || []);
      request.onerror = () => reject(request.error);
    });
  }
  async function rememberBundle(digest, name, text) {
    const db = await openDb();
    await new Promise((resolve, reject) => {
      const transaction = db.transaction([BUNDLE_STORE, META_STORE], 'readwrite');
      if (text !== null) transaction.objectStore(BUNDLE_STORE).put({ digest, text });
      transaction.objectStore(META_STORE).put({ digest, name, usedAt: Date.now() });
      transaction.oncomplete = () => resolve();
      transaction.onerror = () => reject(transaction.error);
      transaction.onabort = () => reject(transaction.error || new Error('IndexedDB aborted'));
    });
    const records = await listMeta();
    records.sort((a, b) => (b.usedAt || 0) - (a.usedAt || 0));
    const old = records.slice(5);
    if (old.length) {
      await new Promise(resolve => {
        const transaction = db.transaction([BUNDLE_STORE, META_STORE], 'readwrite');
        const bundles = transaction.objectStore(BUNDLE_STORE);
        const meta = transaction.objectStore(META_STORE);
        for (const record of old) {
          bundles.delete(record.digest);
          meta.delete(record.digest);
        }
        transaction.oncomplete = transaction.onerror = transaction.onabort = () => resolve();
      });
    }
    return true;
  }

  function hex(bytes) {
    return Array.from(bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes), value => value.toString(16).padStart(2, '0')).join('');
  }
  function validateData(data) {
    if (!data || typeof data !== 'object' || Array.isArray(data)) throw err('皮肤数据无效。', 'Invalid skin data.');
    if (!['system', 'light', 'dark'].includes(data.appearance) || !Number.isFinite(data.volume) || data.volume < 0 || data.volume > 1 ||
        !Array.isArray(data.images) || data.images.length > 64) throw err('皮肤数据无效。', 'Invalid skin data.');
    for (const source of data.images) {
      if (typeof source !== 'string' ||
          !/^data:(image\/(?:png|jpeg)|video\/(?:mp4|webm)|audio\/mp4);base64,[A-Za-z0-9+/]+={0,2}$/.test(source))
        throw err('皮肤数据包含不受支持的媒体。', 'The skin data contains unsupported media.');
    }
    for (const variant of [data.light, data.dark]) {
      for (const scene of ['home', 'chat']) {
        const style = variant?.[scene];
        if (!style || typeof style !== 'object' || Array.isArray(style)) throw err('皮肤数据缺少场景样式。', 'The skin data is missing a scene style.');
      }
    }
    if (data.web != null && (typeof data.web !== 'string' || data.web.length > 600 * 1024))
      throw err('网页背景数据无效。', 'Invalid web background data.');
  }
  function wrapWeb(html) {
    // Our policy is always the first head element and therefore applies before any bundle-provided markup.
    return '<!doctype html><html><head>' + WEB_POLICY +
      '<style>html,body{margin:0;width:100%;height:100%;overflow:hidden}</style></head><body>' + html + '</body></html>';
  }
  async function parseBundle(text) {
    if (typeof text !== 'string' || text.length > MAX_BUNDLE_BYTES * 1.5) throw err('皮肤数据包过大。', 'The skin package is too large.');
    let envelope;
    try { envelope = JSON.parse(text); } catch { throw err('皮肤数据包不是有效的 JSON。', 'The skin package is not valid JSON.'); }
    if (!envelope || envelope.kind !== 'skinmanager-claude-skin' || envelope.formatVersion !== 1)
      throw err('皮肤数据包格式不受支持。', 'Unsupported skin package format.');
    if (typeof envelope.sha256 !== 'string' || !/^[a-f0-9]{64}$/.test(envelope.sha256) || typeof envelope.payloadBase64 !== 'string' ||
        envelope.payloadBase64.length > MAX_BUNDLE_BYTES * 2 || !/^[A-Za-z0-9+/]+={0,2}$/.test(envelope.payloadBase64))
      throw err('皮肤数据包缺少有效的校验信息。', 'The skin package is missing valid integrity information.');
    let raw;
    try {
      const binary = atob(envelope.payloadBase64);
      raw = new Uint8Array(binary.length);
      for (let i = 0; i < binary.length; i++) raw[i] = binary.charCodeAt(i);
    } catch { throw err('皮肤数据包编码无效。', 'The skin package encoding is invalid.'); }
    const digest = hex(await crypto.subtle.digest('SHA-256', raw));
    if (digest !== envelope.sha256) throw err('皮肤数据包校验失败，文件可能已损坏或被修改。', 'Skin package verification failed; the file may be damaged or changed.');
    let data;
    try { data = JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(raw)); }
    catch { throw err('皮肤数据无效。', 'Invalid skin data.'); }
    validateData(data);
    if (data.web == null) data.web = null;
    return { data, digest, name: typeof envelope.name === 'string' && envelope.name.trim() ? envelope.name.trim().slice(0, 120) : 'SkinManager' };
  }

  async function startRuntime(data, signal, onFailure) {
    if (signal?.aborted) throw new DOMException('Aborted', 'AbortError');
    const sheet = document.createElement('style');
    const layer = document.createElement('div');
    const overlay = document.createElement('div');
    sheet.id = 'sm-claude-style-v1';
    layer.id = 'sm-claude-wallpaper-v1';
    layer.setAttribute('aria-hidden', 'true');
    const layout = `
      body:has(> #sm-claude-wallpaper-v1){isolation:isolate}
      #sm-claude-wallpaper-v1{position:fixed;inset:0;z-index:-1;pointer-events:none;overflow:hidden}
      #sm-claude-wallpaper-v1 > *{position:absolute;inset:0;width:100%;height:100%;pointer-events:none;border:0}
      #sm-claude-wallpaper-v1 > canvas{filter:none!important;mix-blend-mode:normal!important;box-shadow:none!important}`;
    const scenes = new Map();
    const tracks = new Set();
    const blobUrls = new Set();
    const abort = new AbortController();
    const relay = () => stop();
    signal?.addEventListener('abort', relay, { once: true });
    let shown, timer, current, volume = 0, playback = 0, stopped = false;
    let canvas, context, cancelFrames;

    // Keep the decoder outside the page. Present its pixels through an sRGB
    // surface so the client cannot apply video-layer enhancements to the image.
    function drawVideo(video) {
      const width = video.videoWidth, height = video.videoHeight;
      if (!canvas) {
        canvas = document.createElement('canvas');
        context = canvas.getContext('2d', { colorSpace: 'srgb' });
        if (!context) throw err('无法创建视频画布。', 'Could not create the video canvas.');
      }
      if (width && height && video.readyState >= 2) {
        if (canvas.width !== width || canvas.height !== height) {
          canvas.width = width;
          canvas.height = height;
        }
        // Replace the previous frame, including transparent WebM pixels.
        context.globalCompositeOperation = 'copy';
        context.drawImage(video, 0, 0, width, height);
      }
      return canvas;
    }
    function releaseCanvas() {
      if (!canvas) return;
      canvas.width = canvas.height = 0;
      canvas = context = null;
    }
    function animate(video) {
      if (cancelFrames) return;
      let handle, lastTime = -1, lastDraw = performance.now();
      let byFrame = typeof video.requestVideoFrameCallback === 'function' &&
        typeof video.cancelVideoFrameCallback === 'function';
      const active = () => cancelFrames === cancel && !stopped && shown?.video === video && !document.hidden;
      function next() {
        if (!active()) return;
        try {
          if (byFrame || video.currentTime !== lastTime) {
            drawVideo(video);
            lastTime = video.currentTime;
            lastDraw = performance.now();
          }
          if (byFrame) {
            try { handle = video.requestVideoFrameCallback(next); return; }
            catch { byFrame = false; }
          }
          handle = requestAnimationFrame(next);
        } catch (error) {
          stop();
          onFailure?.(error);
        }
      }
      // Some engines expose the callback but never submit detached video frames.
      function checkProgress() {
        if (!active() || !byFrame || video.paused || performance.now() - lastDraw < 750) return;
        video.cancelVideoFrameCallback(handle);
        byFrame = false;
        next();
      }
      function cancel() {
        video.removeEventListener('timeupdate', checkProgress);
        if (handle == null) return;
        if (byFrame) video.cancelVideoFrameCallback(handle);
        else cancelAnimationFrame(handle);
      }
      cancelFrames = cancel;
      if (byFrame) video.addEventListener('timeupdate', checkProgress);
      next();
    }

    function pause() {
      playback++;
      cancelFrames?.();
      cancelFrames = null;
      shown?.video?.pause();
      shown?.audio?.pause();
    }
    function unmount() {
      pause();
      sheet.remove();
      layer.remove();
      releaseCanvas();
      shown = null;
    }
    function stop() {
      if (stopped) return;
      stopped = true;
      clearInterval(timer);
      abort.abort();
      signal?.removeEventListener('abort', relay);
      unmount();
      for (const track of tracks) {
        track.removeAttribute('src');
        track.load();
      }
      tracks.clear();
      for (const url of blobUrls) URL.revokeObjectURL(url);
      blobUrls.clear();
      scenes.clear();
      layer.replaceChildren();
    }
    function mediaUrl(src) {
      if (!src.startsWith('data:')) return src;
      const comma = src.indexOf(',');
      const meta = src.slice(5, comma).split(';');
      if (comma < 0 || meta[1] !== 'base64') throw new Error('SkinManager: unsupported embedded media.');
      const bytes = Uint8Array.from(atob(src.slice(comma + 1)), c => c.charCodeAt(0));
      const url = URL.createObjectURL(new Blob([bytes], { type: meta[0] }));
      blobUrls.add(url);
      return url;
    }
    function loadTrack(type, src) {
      const track = document.createElement(type);
      tracks.add(track);
      track.preload = 'auto';
      track.muted = track.defaultMuted = track.loop = true;
      track.disableRemotePlayback = true;
      if (type === 'video') track.playsInline = track.disablePictureInPicture = true;
      let url;
      try { url = mediaUrl(src); }
      catch (error) { return { track, ready: Promise.reject(error) }; }
      const ready = new Promise((resolve, reject) => {
        const timeout = setTimeout(fail, 15000);
        function fail() {
          clearTimeout(timeout);
          reject(new Error(`SkinManager: could not load embedded ${type}.`));
        }
        track.onloadeddata = () => { clearTimeout(timeout); resolve(); };
        track.onerror = fail;
        abort.signal.addEventListener('abort', fail, { once: true });
        track.src = url;
      }).finally(() => { track.onerror = track.onloadeddata = null; });
      return { track, ready };
    }
    async function play() {
      if (!shown?.video || document.hidden) return;
      const { video, audio } = shown;
      const epoch = ++playback;
      const audible = audio ?? video;
      video.muted = !!audio || volume === 0;
      audible.muted = volume === 0;
      audible.volume = volume;
      if (audio) audio.currentTime = video.currentTime;
      try {
        await Promise.all([video.play(), volume && audio ? audio.play() : null]);
      } catch (error) {
        if (epoch !== playback) return;
        if (!volume || error.name !== 'NotAllowedError') throw error;
        audio?.pause();
        audible.muted = true;
        console.warn('SkinManager: playback with sound was blocked. Playing muted. / 有声播放受限，已切换为静音。');
        await video.play();
      }
      if (epoch === playback && !stopped && !document.hidden) animate(video);
    }
    function syncVisibility() {
      if (document.hidden) pause();
      else play().catch(error => { if (!abort.signal.aborted && error.name !== 'AbortError') console.warn(error); });
    }
    function paint(next) {
      const { css, image, video, audio, frame, bg } = next;
      pause();
      sheet.textContent = css;
      overlay.style.opacity = bg.overlayOpacity ?? 1;
      if (!video) releaseCanvas();
      const visual = frame ?? (video ? drawVideo(video) : image);
      if (visual) {
        visual.style.objectFit = bg.fit === 'contain' ? 'contain' : 'cover';
        visual.style.objectPosition = `${(bg.focusX ?? .5) * 100}% ${(bg.focusY ?? .5) * 100}%`;
        visual.style.opacity = bg.opacity ?? 1;
      }
      layer.replaceChildren(...[visual, audio, overlay].filter(Boolean));
      if (!sheet.isConnected) document.head.append(sheet);
      if (!sheet.sheet?.cssRules.length) throw new Error('SkinManager: stylesheet unavailable.');
      if (!layer.isConnected) document.body.prepend(layer);
      shown = next;
    }
    function update() {
      if (stopped) return;
      const next = current();
      if (next === shown && (!next || sheet.isConnected && layer.isConnected)) return;
      if (!next) return unmount();
      try { paint(next); syncVisibility(); }
      catch (error) { stop(); onFailure?.(error); }
    }

    try {
      volume = Number.isFinite(data.volume) ? Math.max(0, Math.min(1, data.volume)) : 0;
      current = () => {
        const scene = route();
        if (!scene) return null;
        let mode = data.appearance;
        if (mode === 'system') {
          const client = root.dataset.mode ?? root.dataset.theme;
          mode = client === 'dark' || client === 'light' ? client :
            root.classList.contains('dark') || media.matches && !root.classList.contains('light') ? 'dark' : 'light';
        }
        return scenes.get(data[mode][scene]);
      };
      let frame;
      if (data.web != null) {
        frame = document.createElement('iframe');
        frame.setAttribute('sandbox', '');
        frame.referrerPolicy = 'no-referrer';
        frame.tabIndex = -1;
        frame.inert = true;
        frame.srcdoc = wrapWeb(data.web);
      }
      const assets = frame ? [] : data.images.map(src => {
        const match = /^data:(image\/(?:png|jpeg)|video\/(?:mp4|webm)|audio\/mp4);base64,/.exec(src);
        if (!match) throw new Error('SkinManager: unsupported embedded media.');
        const type = match[1].split('/')[0];
        if (type === 'image') {
          const image = new Image();
          image.alt = '';
          image.src = src;
          return { image };
        }
        return { type, src };
      });
      for (const variant of [data.light, data.dark]) {
        for (const style of [variant.home, variant.chat]) {
          const bg = style.background ?? {};
          if (!frame && bg.image != null && (!Number.isInteger(bg.image) || !assets[bg.image] || assets[bg.image].type === 'audio'))
            throw new Error('SkinManager: missing wallpaper.');
          if (!frame && bg.audio != null && (assets[bg.image]?.type !== 'video' || !Number.isInteger(bg.audio) || assets[bg.audio]?.type !== 'audio'))
            throw new Error('SkinManager: invalid video soundtrack.');
          scenes.set(style, { css: layout + theme(style), bg, frame });
        }
      }
      await Promise.all(assets.map(asset => {
        if (asset.image) {
          const image = asset.image;
          if (!document.hidden || typeof createImageBitmap !== 'function') return image.decode();
          const loaded = image.complete ? Promise.resolve() : new Promise((resolve, reject) => {
            const options = { once: true, signal: abort.signal };
            image.addEventListener('load', resolve, options);
            image.addEventListener('error', () => reject(new DOMException('Image load failed', 'EncodingError')), options);
            abort.signal.addEventListener('abort', () => reject(new DOMException('Aborted', 'AbortError')), { once: true });
          });
          return loaded.then(async () => {
            if (abort.signal.aborted) throw new DOMException('Aborted', 'AbortError');
            if (!image.naturalWidth || !image.naturalHeight) throw new DOMException('Invalid image', 'EncodingError');
            const bitmap = await createImageBitmap(image);
            bitmap.close();
          });
        }
        const { track, ready } = loadTrack(asset.type, asset.src);
        asset[asset.type] = track;
        return ready;
      }));
      if (stopped || signal?.aborted) throw new DOMException('Aborted', 'AbortError');
      for (const scene of scenes.values()) {
        const visual = assets[scene.bg.image];
        scene.image = visual?.image;
        scene.video = visual?.video;
        scene.audio = assets[scene.bg.audio]?.audio;
      }
      const selected = current();
      if (!selected) throw new Error('SkinManager: chat page is no longer active.');
      paint(selected);
      document.addEventListener('visibilitychange', syncVisibility, { signal: abort.signal });
      await play();
      if (stopped || signal?.aborted) throw new DOMException('Aborted', 'AbortError');
      window.navigation?.addEventListener('currententrychange', update, { signal: abort.signal });
      timer = setInterval(update, 400);
      return { stop };
    } catch (error) {
      stop();
      throw error;
    }
  }

  let operation = 0;
  let pendingAbort = null;
  let runtimeEntry = null;
  let busy = true;
  let booted = false;
  let sequence = 0;
  let panelOpen = false;
  let recent = [];
  let notice = { text: T('正在准备加载器…', 'Preparing the loader…'), error: false };
  let state = null;
  let disposed = false;

  const host = document.createElement('div');
  host.id = 'sm-claude-loader-v1';
  host.style.cssText = 'position:fixed;right:14px;bottom:18px;z-index:2147483645;';
  host.setAttribute('data-collapsed', '');
  const shadow = host.attachShadow({ mode: 'open' });
  shadow.addEventListener('focusin', event => {
    if (!panelOpen) event.target.blur();
  });
  const uiStyle = document.createElement('style');
  uiStyle.textContent = `
    :host{all:initial}
    :host([data-collapsed]){opacity:0!important;pointer-events:none!important;user-select:none!important}
    :host([data-collapsed]) *{pointer-events:none!important}
    :host([data-collapsed]) :is(h2,p,.status,.recent-title){display:none}
    *{box-sizing:border-box}
    .wrap{display:flex;flex-direction:column;align-items:flex-end;gap:8px;font:13px/1.45 ui-sans-serif,system-ui,sans-serif;color:#f3f2ee}
    .panel{width:min(340px,calc(100vw - 32px));padding:14px 14px 12px;border-radius:14px;border:1px solid #ffffff2e;background:#20201e;color:#f3f2ee;box-shadow:0 8px 36px #0006}
    h2{margin:0 0 4px;font-size:14px;font-weight:650;letter-spacing:.01em}
    p{margin:6px 0 0;color:#d2d1cc;font-size:12px;line-height:1.5}
    button{appearance:none;font:inherit;cursor:pointer;border:1px solid #ffffff2a;border-radius:8px;background:#ffffff12;color:#fff;padding:6px 10px}
    button:hover{background:#ffffff22}
    button.primary{background:#f0eee8;border-color:#f0eee8;color:#1c1c1a;font-weight:600}
    button:disabled{opacity:.45;cursor:default}
    .actions{display:flex;gap:8px;margin-top:10px}
    .status{min-height:18px;margin:8px 0 0;color:#ddd;font-size:12px;white-space:pre-wrap;overflow-wrap:anywhere}
    .status[data-error="true"]{color:#ffb8aa}
    .recent-title{margin-top:10px;color:#bdbdbb;font-size:11px;letter-spacing:.03em}
    .recent{display:flex;flex-wrap:wrap;gap:6px;margin-top:5px}
    .recent button{max-width:100%;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-size:12px;padding:4px 8px}
    .bar{display:flex;align-items:center;gap:6px;padding:5px 6px 5px 10px;border:1px solid #ffffff2e;border-radius:999px;background:#20201e;color:#f3f2ee;box-shadow:0 4px 20px #0005;font-size:12px}
    .bar .brand{font-weight:650;letter-spacing:.01em;color:#ddd;margin-right:2px}
    .bar button{font-size:12px;padding:4px 8px;border-radius:999px}
    [hidden]{display:none!important}`;
  const wrap = document.createElement('div');
  wrap.className = 'wrap';
  const panel = document.createElement('section');
  panel.id = 'sm-claude-loader-panel';
  panel.className = 'panel';
  const heading = document.createElement('h2');
  heading.textContent = 'SkinManager · 1.5.1';
  const summary = document.createElement('p');
  summary.id = 'sm-claude-loader-summary';
  const actions = document.createElement('div');
  actions.className = 'actions';
  const choose = document.createElement('button');
  choose.type = 'button';
  choose.id = 'sm-claude-loader-choose';
  choose.className = 'primary';
  choose.textContent = T('选择皮肤数据包', 'Choose skin package');
  actions.append(choose);
  const status = document.createElement('div');
  status.id = 'sm-claude-loader-status';
  status.className = 'status';
  status.setAttribute('role', 'status');
  status.setAttribute('aria-live', 'polite');
  const recentTitle = document.createElement('div');
  recentTitle.className = 'recent-title';
  recentTitle.textContent = T('最近使用', 'Recent');
  const recentBox = document.createElement('div');
  recentBox.id = 'sm-claude-loader-recent';
  recentBox.className = 'recent';
  const localNote = document.createElement('p');
  localNote.textContent = T('可直接在 SkinManager 中切换皮肤。页面重载后，重新运行 SM-Load 可恢复上次皮肤。恢复原生后会保留最近记录，停止自动恢复。',
    'Switch skins directly in SkinManager. After a page reload, run SM-Load again to resume your last skin. Restore original keeps recent skins and stops automatic restoration.');
  const file = document.createElement('input');
  file.type = 'file';
  file.id = 'sm-claude-loader-file';
  file.accept = '.smjson,application/json';
  file.hidden = true;
  panel.append(heading, summary, actions, status, recentTitle, recentBox, localNote, file);
  const bar = document.createElement('div');
  bar.className = 'bar';
  const brand = document.createElement('span');
  brand.className = 'brand';
  const change = document.createElement('button');
  change.type = 'button';
  change.id = 'sm-claude-loader-change';
  const restore = document.createElement('button');
  restore.type = 'button';
  restore.id = 'sm-claude-loader-restore';
  bar.append(brand, change, restore);
  wrap.append(panel, bar);
  shadow.append(uiStyle, wrap);
  document.body.append(host);

  // Create the node with a complete ID before attaching it. Chromium can cache
  // AutomationId for existing nodes even after an in-place ID change.
  function receipt(phase) {
    const node = document.createElement('span');
    node.id = `sm-claude-receipt-v14-${session}-${sequence}-${phase}-${runtimeEntry?.digest || 'none'}`;
    node.setAttribute('role', 'group');
    node.setAttribute('aria-label', 'SkinManager');
    node.textContent = 'SkinManager';
    return node;
  }
  function render() {
    if (disposed) return;
    host.dataset.busy = busy ? 'true' : 'false';
    host.dataset.applied = runtimeEntry?.digest || '';
    host.dataset.booted = booted ? 'true' : 'false';
    host.dataset.sequence = String(sequence);
    brand.replaceChildren(receipt(!booted ? 'boot' : busy ? 'busy' : notice?.error ? 'failed' : 'ready'));
    change.textContent = panelOpen ? T('收起', 'Hide') : T('更换皮肤', 'Change skin');
    restore.textContent = runtimeEntry ? T('恢复原生', 'Restore original') : T('退出', 'Exit');
    choose.disabled = !booted || busy;
    summary.textContent = runtimeEntry
      ? T(`当前皮肤：${runtimeEntry.name}`, `Current skin: ${runtimeEntry.name}`)
      : T('选择一个 .smjson 皮肤数据包开始。', 'Choose a .smjson skin package to begin.');
    status.hidden = !notice?.text;
    status.dataset.error = notice?.error ? 'true' : 'false';
    status.textContent = notice?.text || '';
    recentTitle.hidden = recentBox.hidden = recent.length === 0;
    recentBox.replaceChildren();
    for (const record of recent.slice(0, 5)) {
      const item = document.createElement('button');
      item.type = 'button';
      item.dataset.digest = record.digest;
      item.id = 'sm-recent-' + record.digest;
      item.textContent = record.name || record.digest.slice(0, 12);
      item.title = record.name || record.digest;
      item.disabled = !booted || busy;
      item.addEventListener('click', async () => {
        if (!booted || busy || disposed) return;
        if (runtimeEntry?.digest === record.digest) { complete(); return; }
        const ticket = operation;
        busy = true;
        notice = { text: T('正在读取皮肤数据包…', 'Reading the skin package…'), error: false };
        render();
        try {
          const bundle = await idbGetBundle(record.digest);
          if (disposed || ticket !== operation) return;
          if (!bundle?.text) throw err('找不到缓存的皮肤数据包。', 'The cached skin package was not found.');
          await applyText(bundle.text, record.digest);
        } catch (error) {
          if (disposed || ticket !== operation) return;
          fail(T('无法读取缓存的皮肤数据包：', 'Could not read the cached skin package: ') + String(error?.message || error));
        }
      });
      recentBox.append(item);
    }
    // Keep the receipt, picker and recent buttons accessible to the desktop adapter.
    // Collapsed controls accept neither pointer hits nor keyboard tab navigation.
    for (const button of shadow.querySelectorAll('button')) button.tabIndex = panelOpen ? 0 : -1;
    if (!panelOpen) shadow.activeElement?.blur();
    host.toggleAttribute('data-collapsed', !panelOpen);
  }
  function complete() {
    busy = false;
    panelOpen = false;
    sequence++;
    notice = { text: '', error: false };
    render();
  }
  function fail(text) {
    busy = false;
    panelOpen = true;
    sequence++;
    notice = { text, error: true };
    render();
  }
  function syncChrome() {
    const allowed = !!route();
    host.style.display = allowed ? '' : 'none';
    if (allowed && host.parentNode !== document.body) document.body.append(host);
  }
  function readLast() {
    try { return localStorage.getItem(LAST); } catch { return null; }
  }
  async function refreshRecent() {
    try {
      recent = (await listMeta())
        .filter(record => record && typeof record.digest === 'string' && /^[a-f0-9]{64}$/.test(record.digest) && typeof record.name === 'string')
        .sort((a, b) => (b.usedAt || 0) - (a.usedAt || 0)).slice(0, 5);
    }
    catch { recent = recent || []; }
    render();
  }

  async function applyText(text, cachedDigest = null) {
    if (disposed) return false;
    const op = ++operation;
    pendingAbort?.abort();
    const controller = new AbortController();
    pendingAbort = controller;
    busy = true;
    notice = { text: T('正在校验皮肤数据包…', 'Verifying the skin package…'), error: false };
    render();
    try {
      const parsed = await parseBundle(text);
      if (disposed || op !== operation) return false;
      if (cachedDigest && cachedDigest !== parsed.digest)
        throw err('缓存的皮肤数据包与记录不一致。', 'Cached package does not match the selected skin.');
      if (runtimeEntry?.digest === parsed.digest) {
        pendingAbort = null;
        complete();
        return true;
      }
      notice = { text: T('正在加载皮肤…', 'Loading the skin…'), error: false };
      render();
      let entry = null;
      const handle = await startRuntime(parsed.data, controller.signal, error => {
        if (runtimeEntry !== entry) return;
        runtimeEntry = null;
        if (!busy || op === operation) fail(T('皮肤运行时出错：', 'Skin runtime error: ') + String(error?.message || error));
        else render();
      });
      if (disposed || op !== operation || controller.signal.aborted) { handle.stop(); return false; }
      entry = { handle, digest: parsed.digest, name: parsed.name, data: parsed.data };
      const old = runtimeEntry;
      runtimeEntry = entry;
      legacyStop?.();
      legacyStop = null;
      old?.handle?.stop();
      if (pendingAbort === controller) pendingAbort = null;
      try {
        await rememberBundle(parsed.digest, parsed.name, cachedDigest ? null : text);
        if (disposed || op !== operation || runtimeEntry !== entry) return false;
        localStorage.setItem(LAST, parsed.digest);
      } catch {
        if (op === operation && !disposed) {
          try { localStorage.removeItem(LAST); } catch { }
        }
      }
      if (disposed || op !== operation || runtimeEntry !== entry) return false;
      await refreshRecent();
      if (disposed || op !== operation || runtimeEntry !== entry) return false;
      complete();
      return true;
    } catch (error) {
      if (disposed || op !== operation) return false;
      if (pendingAbort === controller) pendingAbort = null;
      fail(T('无法加载皮肤数据包：', 'Could not load the skin package: ') + String(error?.message || error));
      return false;
    }
  }

  async function selectFile(selected) {
    if (!booted || busy || disposed) return;
    if (!/\.smjson$/i.test(selected.name || '')) {
      fail(T('请选择 .smjson 皮肤数据包。', 'Choose a .smjson skin package.'));
      return;
    }
    if (selected.size > MAX_BUNDLE_BYTES) {
      fail(T('皮肤数据包超过 96 MiB。', 'The skin package exceeds 96 MiB.'));
      return;
    }
    const ticket = operation;
    busy = true;
    notice = { text: T(`正在读取 ${selected.name}…`, `Reading ${selected.name}…`), error: false };
    render();
    let text;
    try { text = await selected.text(); }
    catch (error) {
      if (disposed || ticket !== operation) return;
      fail(T('无法读取皮肤数据包：', 'Could not read the skin package: ') + String(error?.message || error));
      return;
    }
    if (disposed || ticket !== operation) return;
    await applyText(text);
  }

  function shutdown() {
    if (disposed) return;
    disposed = true;
    operation++;
    pendingAbort?.abort();
    pendingAbort = null;
    clearInterval(uiTimer);
    runtimeEntry?.handle?.stop();
    runtimeEntry = null;
    legacyStop?.();
    legacyStop = null;
    host.remove();
    try { localStorage.removeItem(LAST); } catch { }
    dbPromise?.then(db => db.close(), () => {});
    sequence++;
    const restored = receipt('restored');
    restored.dataset.smClaudeRestored = 'v14';
    restored.style.cssText = 'position:fixed;left:0;top:0;width:1px;height:1px;overflow:hidden;opacity:0;pointer-events:none;user-select:none';
    document.body.append(restored);
    if (document[key] === state) delete document[key];
    state = null;
  }

  state = {
    protocol: 'v14',
    open() {
      panelOpen = true;
      syncChrome();
      render();
      refreshRecent().catch(() => { });
    },
    cancel() {
      operation++;
      pendingAbort?.abort();
      pendingAbort = null;
    },
    active: shutdown
  };
  document[key] = state;

  file.addEventListener('change', () => {
    const selected = file.files?.[0];
    file.value = '';
    if (selected) selectFile(selected);
  });
  choose.addEventListener('click', () => file.click());
  change.addEventListener('click', () => { panelOpen = !panelOpen; render(); });
  restore.addEventListener('click', shutdown);
  const uiTimer = setInterval(syncChrome, 400);

  (async () => {
    const bootTicket = operation;
    try {
      render();
      syncChrome();
      await refreshRecent();
      if (disposed || bootTicket !== operation) return;
      const last = readLast();
      if (last) {
        let record = null;
        try { record = await idbGetBundle(last); } catch { }
        if (disposed || bootTicket !== operation) return;
        if (record?.text) await applyText(record.text, last);
      }
      if (disposed) return;
      if (!runtimeEntry && !notice?.error)
        notice = { text: T('选择一个 .smjson 皮肤数据包开始。', 'Choose a .smjson skin package to begin.'), error: false };
      if (!runtimeEntry) panelOpen = true;
    } catch (error) {
      if (disposed) return;
      fail(T('加载器初始化失败：', 'Loader initialization failed: ') + String(error?.message || error));
    } finally {
      if (!disposed) {
        busy = false;
        booted = true;
        render();
      }
    }
  })();
  return 'SkinManager: ready';
})()
