(async () => {
  'use strict';
  if (window !== window.top || location.origin !== 'https://claude.ai')
    throw new Error('SkinManager: select the top-level Claude chat page.');

  const theme = __SM_THEME__;
  const key = Symbol.for('ancimen.skinmanager.claude.v1');
  const media = matchMedia('(prefers-color-scheme: dark)');
  const root = document.documentElement;
  function route() {
    const path = location.pathname;
    const scene = /^\/(?:new\/?)?$/.test(path) ? 'home' : /^\/chat\/[\w-]+\/?$/.test(path) ? 'chat' : null;
    if (!scene || document.querySelector('dialog[open],[aria-modal="true"]:not([aria-hidden="true"]),[role="alertdialog"],input[type="password"]')) return null;
    if (!document.querySelector('[data-testid="chat-input"],.ProseMirror[contenteditable="true"],main [role="textbox"][contenteditable="true"],[data-testid="user-message"],[data-testid="assistant-message"]')) return null;
    return scene;
  }
  if (!route()) throw new Error('SkinManager: open a conversation or new chat, then close any dialog.');

  // Keep the last committed skin alive while a file is being selected or decoded.
  document[Symbol.for('ancimen.skinmanager.claude.pick')]?.();
  document[key]?.cancel?.();
  const request = { active: document[key]?.active, cancel: stop };
  document[key] = request;
  const sheet = document.createElement('style');
  const layer = document.createElement('div');
  const overlay = document.createElement('div');
  sheet.id = 'sm-claude-style-v1';
  layer.id = 'sm-claude-wallpaper-v1';
  layer.setAttribute('aria-hidden', 'true');
  const layout = `
    body:has(> #sm-claude-wallpaper-v1){isolation:isolate}
    #sm-claude-wallpaper-v1{position:fixed;inset:0;z-index:-1;pointer-events:none;overflow:hidden}
    #sm-claude-wallpaper-v1 > *{position:absolute;inset:0;width:100%;height:100%;pointer-events:none;border:0}`;
  const scenes = new Map();
  const tracks = new Set();
  const blobUrls = new Set();
  const abort = new AbortController();
  let shown, timer, current, volume = 0;
  let playback = 0;
  function pause() {
    playback++;
    shown?.video?.pause();
    shown?.audio?.pause();
  }
  function unmount() {
    pause();
    sheet.remove();
    layer.remove();
    shown = null;
  }
  function stop() {
    clearInterval(timer);
    abort.abort();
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
    const visual = frame ?? video ?? image;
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
    const next = current();
    if (next === shown && (!next || sheet.isConnected && layer.isConnected)) return;
    if (!next) return unmount();
    try { paint(next); syncVisibility(); }
    catch (error) {
      stop();
      if (document[key]?.active === stop) delete document[key].active;
      throw error;
    }
  }
  try {
    const data = __SM_DATA__;
    if (document[key] !== request) return 'SkinManager: superseded';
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
      // The generator emits a sanitized document with a restrictive CSP as its first head element.
      frame = document.createElement('iframe');
      frame.setAttribute('sandbox', '');
      frame.referrerPolicy = 'no-referrer';
      frame.tabIndex = -1;
      frame.inert = true;
      frame.srcdoc = data.web;
    }
    const assets = frame ? [] : data.images.map(src => {
      const match = typeof src === 'string' && /^data:(image\/(?:png|jpeg)|video\/(?:mp4|webm)|audio\/mp4);base64,[A-Za-z0-9+/]+={0,2}$/.exec(src);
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
      if (asset.image) return asset.image.decode();
      const { track, ready } = loadTrack(asset.type, asset.src);
      asset[asset.type] = track;
      return ready;
    }));
    if (document[key] !== request) return 'SkinManager: superseded';
    for (const scene of scenes.values()) {
      const visual = assets[scene.bg.image];
      scene.image = visual?.image;
      scene.video = visual?.video;
      scene.audio = assets[scene.bg.audio]?.audio;
    }
    const selected = current();
    if (!selected) throw new Error('SkinManager: chat page is no longer active.');
    paint(selected);
    await play();
    if (document[key] !== request) return 'SkinManager: superseded';
    request.active?.();
    request.active = stop;
    delete request.cancel;
    window.navigation?.addEventListener('currententrychange', update, { signal: abort.signal });
    document.addEventListener('visibilitychange', syncVisibility, { signal: abort.signal });
    timer = setInterval(update, 400);
    return 'SkinManager: applied';
  } catch (error) {
    stop();
    if (document[key] !== request) return 'SkinManager: superseded';
    delete request.cancel;
    if (!request.active) delete document[key];
    throw error;
  }
})()
