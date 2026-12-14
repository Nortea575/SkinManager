import {copyFileSync, mkdirSync, readdirSync} from 'node:fs';
import {dirname, join} from 'node:path';

// Run in the build intermediate directory after npm ci. Ship runtime files and notices only.
const runtime = join(process.cwd(), 'runtime');
const modules = join(process.cwd(), 'node_modules');
const files = {
  'webwallgl': ['webwallgl.mjs'],
  '@webwallgl/editor': ['webwallgl-editor.mjs'],
  'mediabunny': ['dist/bundles/mediabunny.min.mjs'],
  'playwright-core': ['NOTICE', 'ThirdPartyNotices.txt', 'index.js', 'browsers.json',
    ...readdirSync(join(modules, 'playwright-core/lib')).filter(p => p.endsWith('.js') ||
      p.endsWith('.LICENSE') || p.endsWith('.wasm')).map(p => 'lib/' + p)],
  'pngjs': readdirSync(join(modules, 'pngjs/lib')).filter(p => p.endsWith('.js')).map(p => 'lib/' + p)
};
for (const [pkg, names] of Object.entries(files)) {
  for (const name of ['package.json', 'LICENSE', ...names]) {
    const dest = join(runtime, 'node_modules', pkg, name);
    mkdirSync(dirname(dest), {recursive: true});
    copyFileSync(join(modules, pkg, name), dest);
  }
}
