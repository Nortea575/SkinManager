(async () => {
  'use strict';
  if (window !== window.top || location.origin !== 'https://claude.ai')
    throw new Error('SkinManager: select the top-level Claude chat page.');

  const data = __SM_DATA__;
  const theme = __SM_THEME__;
  const key = Symbol.for('ancimen.skinmanager.claude.v1');
  const media = matchMedia('(prefers-color-scheme: dark)');
  const root = document.documentElement;
  function current() {
    const path = location.pathname;
    const scene = /^\/(?:new\/?)?$/.test(path) ? 'home' : /^\/chat\/[\w-]+\/?$/.test(path) ? 'chat' : null;
    if (!scene || document.querySelector('dialog[open],[aria-modal="true"]:not([aria-hidden="true"]),[role="alertdialog"],input[type="password"]')) return null;
    // A generic <main> alone can also be a sign-in or account screen.
    if (!document.querySelector('[data-testid="chat-input"],.ProseMirror[contenteditable="true"],main [role="textbox"][contenteditable="true"],[data-testid="user-message"],[data-testid="assistant-message"]')) return null;
    let mode = data.appearance;
    if (mode === 'system') {
      const client = root.dataset.mode ?? root.dataset.theme;
      mode = client === 'dark' || client === 'light' ? client :
        root.classList.contains('dark') || media.matches && !root.classList.contains('light') ? 'dark' : 'light';
    }
    return data[mode][scene];
  }
  if (!current()) throw new Error('SkinManager: open a conversation or new chat, then close any dialog.');

  // A new request supersedes pending decodes, not the currently visible skin.
  const request = { active: document[key]?.active };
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
    #sm-claude-wallpaper-v1 > *{position:absolute;inset:0;width:100%;height:100%;pointer-events:none}`;
  const scenes = new Map();
  let shown;
  let timer;
  function unmount() {
    sheet.remove();
    layer.remove();
    shown = null;
  }
  function stop() {
    clearInterval(timer);
    window.navigation?.removeEventListener('currententrychange', update);
    unmount();
  }
  function paint(style) {
    const { css, image, bg } = scenes.get(style);
    sheet.textContent = css;
    overlay.style.opacity = bg.overlayOpacity ?? 1;
    if (image) {
      image.style.objectFit = bg.fit === 'contain' ? 'contain' : 'cover';
      image.style.objectPosition = `${(bg.focusX ?? .5) * 100}% ${(bg.focusY ?? .5) * 100}%`;
      image.style.opacity = bg.opacity ?? 1;
      layer.replaceChildren(image, overlay);
    } else layer.replaceChildren(overlay);
    if (!sheet.isConnected) document.head.append(sheet);
    if (!sheet.sheet?.cssRules.length) throw new Error('SkinManager: stylesheet unavailable.');
    if (!layer.isConnected) document.body.prepend(layer);
    shown = style;
  }
  function update() {
    const next = current();
    if (next === shown && (!next || sheet.isConnected && layer.isConnected)) return;
    if (!next) return unmount();
    try { paint(next); }
    catch (error) {
      stop();
      if (document[key]?.active === stop) delete document[key].active;
      throw error;
    }
  }
  try {
    const images = data.images.map(src => {
      if (typeof src !== 'string' || !/^data:image\/(?:png|jpeg);base64,[A-Za-z0-9+/]+={0,2}$/.test(src))
        throw new Error('SkinManager: only embedded PNG and JPEG images are supported.');
      const image = new Image();
      image.alt = '';
      image.src = src;
      return image;
    });
    for (const variant of [data.light, data.dark]) {
      for (const style of [variant.home, variant.chat]) {
        const bg = style.background ?? {};
        if (bg.image != null && (!Number.isInteger(bg.image) || !images[bg.image]))
          throw new Error('SkinManager: missing wallpaper.');
        scenes.set(style, { css: layout + theme(style), bg, image: images[bg.image] });
      }
    }
    await Promise.all(images.map(image => image.decode()));
    if (document[key] !== request) return 'SkinManager: superseded';
    const selected = current();
    if (!selected) throw new Error('SkinManager: chat page is no longer active.');
    paint(selected);
    request.active?.();
    request.active = stop;
    window.navigation?.addEventListener('currententrychange', update);
    timer = setInterval(update, 400);
    return 'SkinManager: applied';
  } catch (error) {
    stop();
    if (document[key] === request && !request.active) delete document[key];
    throw error;
  }
})()
