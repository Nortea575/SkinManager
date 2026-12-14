import {readFileSync, lstatSync, readdirSync} from 'node:fs';
import {join, extname} from 'node:path';
import assert from 'node:assert/strict';

const host = 'https://render.invalid';
export const origin = 'https://project.invalid';
const csp = [
  "default-src 'none'", "object-src 'none'", "form-action 'none'",
  `frame-src blob: ${host}/project/`, "worker-src blob:",
  `script-src ${host} ${origin} blob: 'unsafe-inline' 'unsafe-eval'`,
  `style-src 'unsafe-inline' ${origin} ${host}/project/ blob:`,
  `connect-src ${origin} ${host}/project/ blob: data:`,
  ...['img','font','media'].map(kind => `${kind}-src ${origin} ${host}/project/ blob: data:`)
].join('; ');
const mime = {
  html:'text/html; charset=utf-8', htm:'text/html; charset=utf-8', json:'application/json',
  js:'text/javascript', mjs:'text/javascript', css:'text/css', svg:'image/svg+xml',
  png:'image/png', gif:'image/gif', jpg:'image/jpeg', jpeg:'image/jpeg', webp:'image/webp',
  webm:'video/webm', mp4:'video/mp4', mp3:'audio/mpeg', wav:'audio/wav', ogg:'audio/ogg',
  ttf:'font/ttf', otf:'font/otf', woff:'font/woff', woff2:'font/woff2', wasm:'application/wasm'
};

// The browser only sees a per-project snapshot. A URL never becomes a filesystem path.
export function readProject(root) {
  const files = new Map();
  let bytes = 0;
  function walk(relative) {
    const path = join(root, relative);
    const stat = lstatSync(path);
    if (stat.isSymbolicLink()) throw new Error('Linked entry in staged input');
    if (stat.isDirectory()) {
      for (const child of readdirSync(path)) walk(relative ? relative+'/'+child : child);
    } else if (stat.isFile()) {
      const key = relative.toLowerCase();
      if (key.endsWith('/project.json') || files.has(key)) throw new Error('Ambiguous project entry');
      bytes += stat.size;
      if (bytes > 512 * 1024 * 1024) throw new Error('WebWallGL input exceeds 512 MiB');
      files.set(key, readFileSync(path));
    }
  }
  walk('');
  return files;
}

export async function launch(chromium, executablePath) {
  return chromium.launch({
    executablePath, headless:true, chromiumSandbox:true,
    args:['--enable-features=RendererAppContainer,NetworkServiceSandbox',
      '--host-resolver-rules=MAP * ~NOTFOUND','--disable-background-networking',
      '--disable-quic','--force-webrtc-ip-handling-policy=disable_non_proxied_udp',
      '--disable-sync','--mute-audio']
  });
}

export async function inspectSandbox(browser) {
  const context = await browser.newContext({offline:true});
  try {
    const page = await context.newPage();
    // chrome://sandbox takes a static snapshot. New processes only appear after reload.
    // Never combine checks from different snapshots or load a project before they pass.
    const failures = [];
    for (let attempt = 0; attempt < 3; attempt++) {
      let rows;
      try {
        if (attempt === 0) await page.goto('chrome://sandbox', {timeout:5000});
        else {
          await page.waitForTimeout(200 * attempt);
          await page.reload({timeout:5000});
        }
        const snapshot = await page.waitForFunction(() => {
          const entries = document.body.innerText.split('\n').filter(x => /^\d+\s/.test(x));
          return entries.length > 0 && entries;
        }, null, {timeout:1500});
        rows = await snapshot.jsonValue();
      } catch (error) {
        if (error.name !== 'TimeoutError') throw error;
        failures.push('process table timeout');
        continue;
      }
      const renderers = rows.filter(x => x.includes('Renderer'));
      const network = rows.filter(x => x.includes('Network Service'));
      const missing = [];
      if (!renderers.length) missing.push('Renderer row');
      for (const flag of ['Lockdown', 'S-1-16-0', 'S-1-15-2-'])
        if (renderers.some(x => !x.includes(flag))) missing.push('Renderer ' + flag);
      if (!network.length) missing.push('Network Service row');
      else if (!network.some(x => x.includes('S-1-15-2-'))) missing.push('Network Service S-1-15-2-');
      if (!missing.length) return {version:browser.version(), appContainer:true, networkSandbox:true};
      failures.push('missing ' + missing.join(', '));
    }
    throw new Error('Windows browser isolation not active (' + browser.version() + '): ' + failures.join(' | '));
  } finally { await context.close(); }
}

export function runtimeFiles(modules) {
  return new Map([
    ['/', `<!doctype html><meta charset="utf-8"><style>body{margin:0;overflow:hidden;background:#161616}
       #view{width:100vw;height:100vh}</style><div id="view"></div>
       <script type="importmap">{"imports":{"mediabunny":"/media.mjs","webwallgl":"/ww.mjs"}}</script>`],
    ['/editor.mjs',readFileSync(join(modules,'@webwallgl/editor/webwallgl-editor.mjs'))],
    ['/ww.mjs',readFileSync(join(modules,'webwallgl/webwallgl.mjs'))],
    ['/media.mjs',readFileSync(join(modules,'mediabunny/dist/bundles/mediabunny.min.mjs'))]
  ]);
}

export async function isolate(browser, runtime, files, trace, width, height, site=false) {
  const context = await browser.newContext({
    viewport:{width,height}, deviceScaleFactor:1, offline:true, acceptDownloads:false,
    serviceWorkers:'block', permissions:[], locale:'zh-CN', timezoneId:'Asia/Shanghai'
  });
  trace.missing = []; trace.denied = []; trace.runtimeAssets = 0;
  trace.errors = []; trace.warnings = [];
  await context.routeWebSocket('**/*', ws => {
    if (trace.denied.length < 100) trace.denied.push('WebSocket');
    return ws.close();
  });
  await context.route('**/*', async route => {
    const request = route.request();
    const url = new URL(request.url());
    let name;
    try { name = decodeURIComponent(url.pathname); }
    catch { return route.abort('blockedbyclient'); }
    if (name.startsWith('/api/local-assets')) trace.runtimeAssets++;
    const local = (url.origin === origin || (site && url.origin===host)) && name.startsWith('/project/');
    const shell = url.origin === host && runtime.has(name);
    const frame = site && url.origin===host && name==='/project/' && request.isNavigationRequest() && request.frame().parentFrame();
    if ((!local && !shell) || request.method() !== 'GET' || (request.isNavigationRequest() && !(shell && name==='/') && !frame)) {
      if (trace.denied.length < 100) trace.denied.push(url.protocol+' '+request.resourceType());
      return route.abort('blockedbyclient');
    }
    const key = local ? name.slice('/project/'.length).toLowerCase() : name;
    const body = local ? files.get(key) : runtime.get(key);
    if (local && body === undefined && trace.missing.length < 100) trace.missing.push(key.slice(0,200));
    const contentType = frame || (shell && key==='/') ? mime.html : mime[extname(key).slice(1)] || 'application/octet-stream';
    return route.fulfill({
      status:body===undefined ? 404 : 200, body:body ?? '', contentType,
      headers:{'access-control-allow-origin':'*','cache-control':'no-store',
        'content-security-policy':csp, 'referrer-policy':'no-referrer',
        'permissions-policy':'camera=(), microphone=(), geolocation=(), display-capture=(), usb=(), serial=(), payment=()'}
    });
  });
  const page = await context.newPage();
  context.on('page', p => { if (p!==page) void p.close(); });
  page.on('pageerror', e => { if (trace.errors.length<50) trace.errors.push(e.message.slice(0,500)); });
  page.on('console', msg => {
    if (['warning','error'].includes(msg.type()) && trace.warnings.length<80) trace.warnings.push(msg.text().slice(0,400));
  });
  await page.goto(host+'/');
  return page;
}

export async function preflight(browser, runtime) {
  const trace = {};
  const page = await isolate(browser, runtime, new Map([['proof.txt','OK']]), trace, 320,180);
  try {
    const result = await page.evaluate(async origin => {
      const check = async url => {
        try { return (await (await fetch(url)).text()) === 'OK' ? 'OK' : 'unexpected'; }
        catch { return 'blocked'; }
      };
      const frame = document.createElement('iframe');
      frame.setAttribute('sandbox','allow-scripts');
      const answer = new Promise(resolve => window.addEventListener('message', event => {
        if (event.source===frame.contentWindow && event.origin==='null') resolve(event.data);
      }));
      frame.src = URL.createObjectURL(new Blob([`<script>
        let isolated=false; try{void parent.document;}catch{isolated=true}
        parent.postMessage({isolated, popup:!window.open('about:blank')},'*');
        </script>`],{type:'text/html'}));
      document.body.appendChild(frame);
      const gl = document.createElement('canvas').getContext('webgl2');
      const renderer = gl?.getParameter(gl.getExtension('WEBGL_debug_renderer_info').UNMASKED_RENDERER_WEBGL);
      return {offline:!navigator.onLine, renderer, allowed:await check(origin+'/project/proof.txt'),
        outside:await check(origin+'/project/../proof.txt'), file:await check('file:///outside-probe.txt'),
        remote:await check('https://outside.invalid/proof.txt'), loopback:await check('http://127.0.0.1:49153/'),
        engineApi:await check('/api/local-assets/proof.txt'),
        iframe:await Promise.race([answer,new Promise(r=>setTimeout(()=>r(null),3000))])};
    },origin);
    assert.ok(result.offline && result.renderer && result.iframe?.isolated && result.iframe.popup);
    assert.equal(result.allowed,'OK');
    for (const key of ['outside','file','remote','loopback','engineApi']) assert.equal(result[key],'blocked',key);
    return result;
  } finally { await page.context().close(); }
}
