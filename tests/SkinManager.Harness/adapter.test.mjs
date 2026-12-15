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
  assert.equal(receipt.version, '1.0.0')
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

test('Client switches scenes through the hero frame slot and removes overrides on disposal', async () => {
  const client = readFileSync(new URL('../../src/SkinManager.Harness/client.js', import.meta.url), 'utf8')
  const element = () => ({ style: {}, dataset: {}, setAttribute() {}, append() {}, replaceChildren() {}, remove() {} })
  let plugin, heroFrame, unmount, dispose, accent
  const view = value => ({ tokens: { 'color.accent': value }, components: {} })
  const scheme = { home: view('#abcdef'), conversation: view('#456789') }
  const skin = { skinId: 'test', revision: 'd'.repeat(32), appearance: 'system', styles: { light: scheme, dark: scheme } }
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
      if (!headers['X-SkinManager-Applied']) return { ok: true, json: async () => skin }
      return new Promise((_, reject) => signal.addEventListener('abort', () => reject(signal.reason)))
    }
  })
  plugin.apply({
    slots: {
      inject(name, fn) { assert.equal(name, 'conversation.hero.frame'); fn() },
      register(metadata, component) { heroFrame = component }
    },
    theme: {
      getTheme: () => ({ active: { colorScheme: 'light' } }),
      overrideTokens(id, tokens) {
        accent = tokens['--dsw-alias-state-business-primary'].light
        return () => { accent = undefined }
      }
    },
    on() {}, effect(fn) { dispose = fn() }
  })
  await setImmediate()
  assert.equal(accent, '#456789')
  assert.equal(heroFrame({ hero: true, children: 'center' }), 'center')
  await setImmediate()
  assert.equal(accent, '#abcdef')
  heroFrame({ hero: false })
  await setImmediate()
  assert.equal(accent, '#456789')
  dispose()
  assert.equal(accent, undefined)
})
