import test from 'node:test'
import assert from 'node:assert/strict'
import { existsSync, mkdirSync, mkdtempSync, readFileSync, renameSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { PassThrough } from 'node:stream'
import { json, text } from 'node:stream/consumers'
import { setImmediate } from 'node:timers/promises'
import { runInNewContext } from 'node:vm'
import { apply } from '../../src/SkinManager.Harness/host.js'

const pkg = JSON.parse(readFileSync(new URL('../../src/SkinManager.Harness/package.json', import.meta.url)))
const client = readFileSync(new URL('../../src/SkinManager.Harness/client.js', import.meta.url), 'utf8')

test('Host requires the local owner, restricts media to the current selection, and acknowledges applied revisions only', async t => {
  const root = mkdtempSync(join(tmpdir(), 'skinmanager-harness-'))
  const original = process.env.DSH_HOME
  process.env.DSH_HOME = root
  let route, dispose
  t.after(() => {
    dispose()
    if (original == null) delete process.env.DSH_HOME
    else process.env.DSH_HOME = original
    rmSync(root, { recursive: true })
  })
  apply({
    effect(fn) { dispose = fn() },
    webServer: { register(definition) { route = definition; return () => { route = undefined } } }
  })
  assert.equal(route.auth, 'required')
  function request(url, headers = {}, remoteAddress = '127.0.0.1', kind = 'owner') {
    const output = new PassThrough()
    output.setHeader = (name, value) => { output[name] = value }
    output.writeHead = (status, headers) => Object.assign(output, { status }, headers)
    route.handler({
      url: '/skinmanager/' + url, method: url === 'sync' ? 'POST' : 'GET', headers, socket: { remoteAddress }
    }, output, { principal: { kind } })
    return output
  }
  assert.equal(request('sync', {}, '192.0.2.5').status, 403)
  assert.equal(request('sync', {}, '::1', 'guest').status, 403)
  assert.equal(await json(request('sync')), null)

  const path = join(root, 'skinmanager')
  const manifest = join(path, 'current.json')
  const status = join(path, 'status.json')
  const file = 'a'.repeat(64) + '.webm'
  const image = { background: { image: file } }
  const scene = { home: image, conversation: {} }
  const skin = { schema: 1, skinId: 'test', revision: 'b'.repeat(32), styles: { light: scene, dark: scene } }
  mkdirSync(join(path, 'media'))
  writeFileSync(join(path, 'media', file), '0123456789')
  writeFileSync(manifest, JSON.stringify(skin))
  assert.deepEqual(await json(request('sync')), skin)
  assert.equal(request('media/../current.json').status, 404)
  const part = request('media/' + file, { range: 'bytes=3-6' })
  assert.equal(part.status, 206)
  assert.equal(part['Content-Type'], 'video/webm')
  assert.equal(part['Content-Range'], 'bytes 3-6/10')
  assert.equal(await text(part), '3456')
  assert.equal(await text(request('media/' + file, { range: 'bytes=-2' })), '89')
  assert.equal(request('media/' + file, { range: 'bytes=10-' }).status, 416)
  const stale = request('sync', { 'x-skinmanager-applied': 'empty' })
  assert.deepEqual(await json(stale), skin)
  assert(!existsSync(status))

  const ack = request('sync', { 'x-skinmanager-applied': skin.revision })
  const receipt = JSON.parse(readFileSync(status))
  assert.equal(receipt.revision, skin.revision)
  assert.equal(receipt.pid, process.pid)
  assert.equal(receipt.version, pkg.version)
  const restore = { schema: 1, revision: 'c'.repeat(32) }
  writeFileSync(manifest + '.tmp', JSON.stringify(restore))
  renameSync(manifest + '.tmp', manifest)
  assert.equal(await text(ack), '')
  assert.equal(ack.status, 204)
  assert.deepEqual(await json(request('sync')), restore)
  assert.equal(request('media/' + file).status, 404)
  image.background.image = '../other.png'
  writeFileSync(manifest, JSON.stringify(skin))
  assert.throws(() => request('sync'), /Invalid skin media/)
})

test('Client switches scene and mode without importing absent tokens from the other mode', async () => {
  const element = () => ({ style: {}, dataset: {}, setAttribute() {}, append() {}, replaceChildren() {}, remove() {} })
  let plugin, heroFrame, unmount, dispose, onThemeChange, overrides
  let active = { colorScheme: 'light' }
  const view = (accent, elevated) => ({ tokens: { 'color.accent': accent, 'color.surface.elevated': elevated }, components: {} })
  const styles = {
    light: { home: view('#abcdef', '#11223300'), conversation: view('#456789', '#eeeeee') },
    dark: { home: view('#abcbef', '#121212'), conversation: view('#456799', '#242424') }
  }
  const skin = { skinId: 'test', revision: 'd'.repeat(32), appearance: 'system', styles }
  runInNewContext(client, {
    window: {
      addEventListener() {},
      __ModuleLoader__: { load({ factory }) {
        plugin = factory(() => ({ useLayoutEffect(mount) { unmount?.(); unmount = mount() } }))
      } }
    },
    document: { createElement: element, head: element() },
    CSS: { supports: () => true }, AbortController,
    fetch: async (url, { headers, signal }) => {
      if (!headers['X-SkinManager-Applied']) return { ok: true, status: 200, headers: new Headers(), json: async () => skin }
      return new Promise((_, reject) => signal.addEventListener('abort', () => reject(signal.reason)))
    }
  })
  plugin.apply({
    get: () => undefined,
    slots: {
      inject(name, fn) {
        assert(['conversation.hero.frame', 'plugins.row.config', 'plugins.bundle.config'].includes(name))
        fn()
      },
      register(metadata, component) { if (metadata.name === 'conversation.hero.frame') heroFrame = component }
    },
    locale: { register: () => () => {} },
    theme: {
      getTheme: () => ({ active }),
      overrideTokens(id, tokens) {
        overrides = tokens
        return () => { overrides = undefined }
      }
    },
    on(name, fn) { assert.equal(name, 'theme/change'); onThemeChange = fn }, effect(fn) { dispose = fn() }
  })
  const accent = () => overrides['--dsw-alias-state-business-primary'][active.colorScheme]
  const menu = () => overrides['--dsw-menu-surface-fill']?.[active.colorScheme]
  await setImmediate()
  assert.equal(accent(), '#456789')
  assert.equal(menu(), 'rgb(from #eeeeee r g b / 1)')
  assert.equal(heroFrame({ hero: true, children: 'center' }), 'center')
  await setImmediate()
  assert.equal(accent(), '#abcdef')
  assert.equal(menu(), undefined)
  assert.equal(overrides['--dsw-alias-bg-layer-2'], undefined)
  active = { colorScheme: 'dark' }
  onThemeChange({ active })
  await setImmediate()
  assert.equal(accent(), '#abcbef')
  assert.equal(menu(), 'rgb(from #121212 r g b / 1)')
  active = { colorScheme: 'light' }
  onThemeChange({ active })
  await setImmediate()
  assert.equal(menu(), undefined, 'returning to light restores the host menu instead of borrowing dark')
  heroFrame({ hero: false })
  await setImmediate()
  assert.equal(accent(), '#456789')
  dispose()
  assert.equal(overrides, undefined)
})

test('Preview API renders offline, preserves the host background and reuses live panel styles', () => {
  assert.equal(pkg.skinManager.previewApi, 1)
  const styles = []
  let renders = 0, content
  const root = {
    dataset: {},
    set innerHTML(value) { renders++; content = value }
  }
  const document = {
    body: { dataset: {} },
    head: { append(...items) { styles.push(...items) } },
    documentElement: { dataset: {} },
    createElement(name) { assert.equal(name, 'style'); return {} },
    getElementById(id) { assert.equal(id, 'root'); return root }
  }
  const preview = { api: 1 }
  runInNewContext(client, { document, window: { __SKIN_MANAGER_PREVIEW__: preview }, CSS: { supports: () => true } })
  const style = {
    tokens: { 'color.accent': '#1973ef' }, background: { image: 'cover.png' }, panelOpacity: .6,
    components: { composer: { properties: { radius: 13, background: '#eeeeee', fillOpacity: .2 } } }
  }
  const options = { scene: 'home', appearance: 'light', sidebarVisible: true, language: 'zh', style }
  preview.render(options)
  assert.equal(document.body.dataset.skinPart, 'window')
  assert.match(content, /data-slot="sidebar"/)
  assert.match(content, /data-skin-part="home.hero"/)
  assert.match(content, /选择工作区/)
  assert.doesNotMatch(content, /(?:src|href)=/)
  const overrides = styles.at(-1)
  assert.match(overrides.textContent, /--dsw-alias-state-business-primary:#1973ef/)
  assert.match(overrides.textContent, /^:where\(.+\) \[data-conversation-content\]\[data-conversation-variant="main"\] \[data-composer-seat\] \[data-composer-card\]\{background-color:rgb\(from #eeeeee r g b \/ 0.6\)!important;border-radius:13px/m)
  preview.render({ ...options, appearance: 'dark', style: null })
  assert.equal(document.documentElement.dataset.theme, 'dark')
  assert.equal(overrides.textContent, '')
  assert.equal(renders, 1, 'theme changes preserve the selected component')
  preview.render({ ...options, language: 'en', scene: 'conversation', sidebarVisible: false })
  assert.equal(renders, 2)
  assert.equal(document.documentElement.lang, 'en')
  assert.doesNotMatch(content, /data-slot="sidebar"|data-skin-part="home.hero"/)
  for (const part of ['message.user', 'message.assistant', 'codeBlock', 'composer']) {
    assert(content.includes('data-skin-part="' + part + '"'))
  }
})
