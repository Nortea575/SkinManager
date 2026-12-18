(digest, size) => new Promise((resolve, reject) => {
  'use strict';
  const key = Symbol.for('ancimen.skinmanager.claude.pick');
  const host = document.createElement('div');
  host.id = 'sm-claude-pick-v1';
  host.style.cssText = 'position:fixed;right:20px;top:64px;z-index:2147483646;max-width:calc(100vw - 40px)';
  const shadow = host.attachShadow({ mode: 'closed' });
  const card = document.createElement('div');
  card.style.cssText = 'border-radius:14px;background:#242421;color:#fff;border:1px solid #7776;padding:16px;box-shadow:0 6px 32px #0004;font:14px/1.55 system-ui';
  const zh = (document.documentElement.lang || navigator.language).startsWith('zh');
  const name = `SM-${digest.slice(0, 12)}.json`;
  const title = document.createElement('strong');
  title.textContent = 'SkinManager  ·  ' + name;
  const info = document.createElement('div');
  info.style.cssText = 'margin:6px 0 12px;color:#ddd;max-width:320px';
  info.setAttribute('role', 'status');
  info.textContent = zh ? '仅选择你为此皮肤导出的媒体文件。核验通过后，媒体会进入 Claude 页面。' : 'Choose only the media file exported for this skin. Verified media will enter this Claude page.';
  const input = document.createElement('input');
  input.type = 'file';
  input.accept = '.json';
  const button = document.createElement('button');
  button.textContent = zh ? '选择媒体文件' : 'Choose media file';
  button.style.cssText = 'background:#fff;color:#222;border:none;border-radius:7px;padding:7px 12px;cursor:pointer';
  const cancel = document.createElement('button');
  cancel.style.cssText = button.style.cssText + ';background:transparent;color:#eee;margin-left:6px';
  cancel.textContent = zh ? '取消' : 'Cancel';
  function close() {
    host.remove();
    window.navigation?.removeEventListener('currententrychange', abort);
    clearTimeout(timeout);
    if (document[key] === abort) delete document[key];
  }
  function abort() {
    close();
    reject(new DOMException('SkinManager: cancelled', 'AbortError'));
  }
  button.onclick = () => input.click();
  cancel.onclick = abort;
  input.onchange = async () => {
    const file = input.files[0];
    if (!file) return;
    input.value = '';
    button.disabled = true;
    try {
      if (file.size !== size) throw new Error('Size mismatch');
      const bytes = await file.arrayBuffer();
      const hash = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes));
      if (Array.from(hash, n => n.toString(16).padStart(2, '0')).join('') !== digest)
        throw new Error('Digest mismatch');
      const media = JSON.parse(new TextDecoder().decode(bytes));
      close();
      resolve(media);
    } catch (error) {
      info.textContent = zh ? '文件不匹配或读取失败，请重新选择对应的媒体文件。' : 'Cannot verify this file. Choose the matching media file.';
      button.disabled = false;
    }
  };
  const timeout = setTimeout(abort, 120000);
  document[key] = abort;
  window.navigation?.addEventListener('currententrychange', abort);
  card.append(title, info, button, cancel);
  shadow.append(card);
  document.body.append(host);
})
