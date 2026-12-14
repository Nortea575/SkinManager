import {once} from 'node:events';
import {createRequire} from 'node:module';
import {join} from 'node:path';
import {inspectSandbox, isolate, launch, origin, preflight, readProject, runtimeFiles} from './sandbox.mjs';

if (!process.permission || process.permission.has('net') || process.permission.has('fs.read') || process.permission.has('fs.write'))
  throw new Error('A restricted Node host is required');
const require = createRequire(import.meta.url);
const {chromium} = require('playwright-core');
const {PNG} = require('pngjs');
const [directory, browserPath, options] = process.argv.slice(2);
const {width, height, warmupMs, startSeconds, durationSeconds, fps} = JSON.parse(options);
const runtime = runtimeFiles(join(import.meta.dirname, 'node_modules'));
const files = readProject(directory);
const project = JSON.parse(files.get('project.json').toString().replace(/^\uFEFF/, ''));
const entry = (project.file || 'scene.json').replaceAll('\\', '/').toLowerCase();
const type = project.type?.toLowerCase() ?? (entry.endsWith('.json') ? 'scene' : '');
if (!['scene', 'web'].includes(type)) throw new Error('Expected a Scene or Web project');
const site = type === 'web';
if (!site && entry.endsWith('.pkg') && entry !== 'scene.pkg')
  files.set('scene.pkg', files.get(entry));
if (site) {
  if (!files.has(entry)) throw new Error('Missing local HTML entry');
  // With the pinned 3.2.0 library the host must supply the WE bridge for a site URL.
  runtime.set('/ww.mjs', runtime.get('/ww.mjs').toString() +
    '\nexport {rewriteHtml,shimSource,buildSeedScript,projectPropertiesToWire};');
}

async function mount(page) {
  if (site) {
    files.set('', await page.evaluate(async ({html, base, project, fps}) => {
      const {rewriteHtml, shimSource, buildSeedScript, projectPropertiesToWire} = await import('/ww.mjs');
      return rewriteHtml(html, shimSource, {baseHref:location.origin + '/project/' + base,
        seedScript:buildSeedScript(projectPropertiesToWire(project), fps, 0)});
    }, {html:files.get(entry).toString(), base:entry.slice(0, entry.lastIndexOf('/') + 1), project, fps}));
  }
  await page.evaluate(async ({origin, site, fps}) => {
    const WW = await import('/ww.mjs');
    const source = WW.httpSource(origin + '/project');
    if (site) source.webEntry = async () => ({url:location.origin + '/project/'});
    const silence = new Float32Array(64);
    window.warnings = new Set();
    const diagnostic = (msg, level) => {
      if (level !== 'info' && window.warnings.size < 20) window.warnings.add(String(msg).slice(0, 220));
    };
    const player = await WW.mount(document.querySelector('#view'), {
      source, fit:'contain', fps, volume:0, scripts:true, webSandbox:'strict', localAssets:'off',
      autoQuality:false, renderDpr:1, bake:false, mountTimeoutMs:30000,
      audio:{snapshot:()=>({left:silence,right:silence})}, media:WW.createMediaSource({hasMedia:false,state:0}),
      onDiagnostic:diagnostic, onError:e=>diagnostic(e.message, 'error')
    });
    if (!site) {
      player.pause();
      const {editorOf} = await import('/editor.mjs');
      window.editor = editorOf(player);
      await editor.seek(0);
    }
  }, {origin, site, fps});
}

async function capture(page) {
  const offset = warmupMs / 1000 + startSeconds;
  if (site) await page.waitForTimeout(offset * 1000);
  else {
    await page.evaluate(async ({offset, fps}) => {
      const n = Math.floor(offset * fps);
      if (n) await editor.step(n, fps);
      if (offset - n / fps > 1e-7) await editor.seek(offset);
    }, {offset, fps});
  }
  const start = performance.now();
  const count = Math.max(1, Math.ceil(durationSeconds * fps));
  for (let i = 0; i < count; i++) {
    let time = i / fps;
    if (i && site) {
      const due = start + 1000 * time;
      if (due > performance.now()) await page.waitForTimeout(due - performance.now());
      time = (performance.now() - start) / 1000;
      if (time >= durationSeconds) break;
    } else if (!site) {
      const current = await page.evaluate(async ({step, fps}) => {
        if (step) await editor.step(1, fps);
        return editor.time;
      }, {step:i > 0, fps});
      if (Math.abs(current - offset - time) > .001) throw new Error('Scene clock drift');
    }
    // One image at a time. Await pipe backpressure before advancing the scene.
    const frame = PNG.sync.read(await page.screenshot({type:'png', timeout:10000}));
    if (frame.width !== width || frame.height !== height) throw new Error('Unexpected viewport');
    const data = frame.data;
    for (let p = 0; p < data.length; p += 4) {
      const red = data[p]; data[p] = data[p+2]; data[p+2] = red;
    }
    const header = Buffer.alloc(8);
    header.writeDoubleLE(time);
    process.stdout.write(header);
    if (!process.stdout.write(data)) await once(process.stdout, 'drain');
  }
}

async function diagnostics(page, trace) {
  const report = await page.evaluate(() => {
    const effects = [];
    for (const [i, layer] of (window.__sceneLayers ?? []).entries()) {
      for (const fx of layer.effects ?? []) {
        if (fx.layerMaterial || !fx.visible) continue;
        if (!fx.materialPasses?.length || fx.materialPasses.some(p => !(p.shader || p.copyCommand || p.swapCommand)))
          effects.push([i, fx.file].join(' '));
      }
    }
    return {effects:effects.slice(0, 5), scripts:window.editor?.getScriptIssues().length ?? 0,
      skipped:window.editor?.getSkippedScripts() ?? 0, warnings:[...window.warnings].slice(0, 4)};
  });
  report.errors = trace.errors.concat(trace.warnings.filter(w => w.includes('ERROR Error:'))).slice(0, 3);
  report.blocked = trace.denied.length;
  if (site) report.missing = [...new Set(trace.missing)].slice(0, 4);
  if (trace.runtimeAssets) throw new Error('Rejected external Wallpaper Engine assets');
  process.stderr.write('SM-WEB ' + JSON.stringify(report) + '\n');
}

const browser = await launch(chromium, browserPath);
// Closing the private stdin pipe also cancels a renderer blocked by output backpressure.
const cancel = async () => {
  await browser.close();
  process.exit(130);
};
process.stdin.once('end', cancel).resume();
try {
  await inspectSandbox(browser);
  await preflight(browser, runtime);
  const trace = {};
  const page = await isolate(browser, runtime, files, trace, width, height, site);
  await mount(page);
  await capture(page);
  await diagnostics(page, trace);
} catch (error) {
  console.error(error.message.slice(0, 800));
  process.exitCode = 1;
} finally {
  process.stdin.off('end', cancel).pause();
  await browser.close();
}
