import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { setImmediate as nextTurn } from 'node:timers/promises'
import { runInNewContext } from 'node:vm'

const source = readFileSync(new URL('../../src/SkinManager.Harness/client.js', import.meta.url), 'utf8')
const owner = '@example/dashboard'
const panel = owner + ':overview'
const entry = (key, module) => ({ options: { key }, module })
const scene = {
  tokens: { 'color.surface.elevated': '#abc', 'color.border.default': '#def', 'material.fillOpacity': .7 },
  components: { content: { properties: { borderWidth: 2 } } }
}
const variant = { home: scene, conversation: scene }
const skin = { skinId: 'skin', revision: 'skin-rev', appearance: 'system', styles: { light: variant, dark: variant } }

function harness(t, { mode, hasLayout = true, hasRegistry = true } = {}) {
  let plugin, dispose, waiting, active = panel, currentMode = mode, manifest = skin
  let started = false
  let winners = [entry(panel, owner)]
  const mounted = new Set(), errors = []
  const layoutListeners = new Set(), slotListeners = new Set()
  const subscribe = set => fn => { set.add(fn); return () => set.delete(fn) }
  const layout = { panelInfo: { getSnapshot: () => ({ activePanelId: active }), subscribe: subscribe(layoutListeners) } }
  const slots = { inject(_key, register) { register() }, register() { return () => {} } }
  if (hasRegistry) Object.assign(slots, {
    entriesOfSlot(key) { assert.equal(key, 'main'); return winners },
    subscribe(key, listener) { assert.equal(key, 'main'); return subscribe(slotListeners)(listener) }
  })
  function createElement(tag) {
    const node = Object.assign(new EventTarget(), {
      tagName: tag.toUpperCase(), style: {}, dataset: {},
      setAttribute() {}, removeAttribute() {}, append() {}, insertBefore() {}, load() {}, pause() {},
      remove() { mounted.delete(this) }
    })
    return Object.defineProperties(node, {
      isConnected: { get() { return mounted.has(this) } },
      src: { set() { queueMicrotask(() => this.dispatchEvent(new Event(tag === 'img' ? 'load' : 'loadeddata'))) } }
    })
  }

  runInNewContext(source, {
    window: Object.assign(new EventTarget(), { __ModuleLoader__: { load({ factory }) { plugin = factory(() => ({})) } } }),
    // No DOM reading APIs exist in this harness: only add/remove SkinManager's style nodes.
    document: Object.assign(new EventTarget(), { createElement, head: { append(node) { mounted.add(node) } },
      body: { prepend(node) { mounted.add(node) } }, hidden: true }),
    CSS: { supports: () => true }, AbortController,
    setTimeout(fn, delay) { return delay === 250 ? [true, setImmediate(fn)] : [false, setTimeout(fn, delay)] },
    clearTimeout([immediate, timer]) { if (immediate) clearImmediate(timer); else clearTimeout(timer) },
    console: { error: (...args) => errors.push(args) },
    async fetch(url, { signal }) {
      const respond = (status, payload = manifest) => ({ ok: true, status, json: async () => payload,
        headers: new Headers(currentMode == null ? {} : { 'X-SkinManager-Style-Third-Party-Panels': currentMode }) })
      if (url !== '/skinmanager/sync') throw Error(`Unexpected request ${url}`)
      if (!started) { started = true; return respond(200) }
      return new Promise((resolve, reject) => {
        const abort = () => { waiting = undefined; reject(signal.reason) }
        signal.addEventListener('abort', abort, { once: true })
        waiting = status => {
          waiting = undefined
          signal.removeEventListener('abort', abort)
          resolve(respond(status))
        }
      })
    }
  })
  plugin.apply({
    get(key) { if (key === 'configForms') return; assert.equal(key, 'layout'); return hasLayout ? layout : undefined },
    slots, theme: { getTheme: () => ({ active: { colorScheme: 'light' }, preference: 'system' }),
      overrideTokens: () => () => {} },
    locale: { register: () => () => {} }, on() {}, effect(fn) {
      const cleanup = fn()
      if (typeof cleanup === 'function') dispose = cleanup
    }
  })
  t.after(() => { dispose?.(); assert.deepEqual(errors, []) })

  return {
    get css() { return [...mounted].find(node => node.dataset.skinmanagerThirdPartyPanels === '')?.textContent },
    get listeners() { return [layoutListeners.size, slotListeners.size] },
    select(key) { active = key; for (const fn of layoutListeners) fn() },
    register(...entries) { winners = entries; for (const fn of slotListeners) fn() },
    async sync(nextMode, status = 204, selection = skin) {
      currentMode = nextMode
      manifest = selection
      await nextTurn()
      assert.equal(typeof waiting, 'function')
      waiting(status)
      await nextTurn()
    },
    stop() { dispose(); dispose = undefined }
  }
}

test('defaults off; enabling styles only the confirmed central host container', async t => {
  const env = harness(t)
  await nextTurn()
  assert.equal(env.css, undefined)
  assert.deepEqual(env.listeners, [0, 0])
  await env.sync('true')
  assert.equal(env.css,
    '#root [data-slot="root"]:not([data-slot="root"] [data-slot="root"]) > ' +
    ':is([class$="_frame"],[class*="_frame "]):has(> [data-shell-overlay]) > ' +
    ':is([class$="_centerCol"],[class*="_centerCol "]) > :is([class$="_mainPanel"],[class*="_mainPanel "])' +
    '[data-global-panel="true"]:has(> [data-slot="main"][data-plugin="@example/dashboard"])' +
    '{background-color:rgb(from #abc r g b / 0.7);box-shadow:inset 0 0 0 2px #def}')
  assert.deepEqual(env.listeners, [1, 1])
  await env.sync('false')
  assert.equal(env.css, undefined)
  assert.deepEqual(env.listeners, [0, 0])
})

test('native pages, unknown owners, and spoofed keys remain unstyled', async t => {
  const env = harness(t, { mode: 'true' })
  await nextTurn()
  assert.match(env.css, /@example\/dashboard/)
  const skipped = [
    [null, owner], ['conversation', owner], ['plugins', owner], ['settings', owner], ['login', owner],
    ['authorization', owner], ['schedules', owner], ['@deepoex/desktop:overview', '@deepoex/desktop'],
    ['@deepoex/desktop:bridge', '@deepoex/desktop'],
    ['@deepseek-ai/dsh-ui-web:settings', '@deepseek-ai/dsh-ui-web'], ['@unknown/plugin', '@unknown/plugin'],
    ['@other/plugin:overview', owner], [panel, undefined], [panel, '@example/impostor']
  ]
  for (const name of ['login', 'sign-in', 'auth', 'oauth', 'permissions', 'settings', 'config', 'bridge', 'settings-profile', 'auth-reset', 'remote-connection']) {
    skipped.push([owner + ':' + name, owner])
  }
  for (const [key, module] of skipped) {
    env.register(entry(key, module))
    env.select(key)
    assert.equal(env.css, undefined, String(key) + ' / ' + module)
  }
  env.register(entry(panel, owner))
  env.select(panel)
  assert.match(env.css, /@example\/dashboard/)
  env.register()
  assert.equal(env.css, undefined, 'unloading/abdicating the winner removes extra CSS')
  env.register(entry(panel, owner))
  env.select(null)
  assert.equal(env.css, undefined, 'navigating away removes extra CSS')
  env.select(panel)
  assert.match(env.css, /@example\/dashboard/)
  env.stop()
  assert.equal(env.css, undefined)
  assert.deepEqual(env.listeners, [0, 0])
})

test('missing layout or registry methods fail closed, and Native clears active styles', async t => {
  const noLayout = harness(t, { mode: 'true', hasLayout: false })
  const noRegistry = harness(t, { mode: 'true', hasRegistry: false })
  const env = harness(t, { mode: 'true' })
  await nextTurn()
  for (const item of [noLayout, noRegistry]) {
    assert.equal(item.css, undefined)
    assert.deepEqual(item.listeners, [0, 0])
  }
  assert.match(env.css, /@example\/dashboard/)
  await env.sync('true', 200, { skinId: null, revision: 'native' })
  assert.equal(env.css, undefined)
  assert.deepEqual(env.listeners, [0, 0])
})

test('only bridged images gain scoped fit, focus, opacity, and overlay', async t => {
  const env = harness(t, { mode: 'true' })
  const collage = 'a'.repeat(64) + '.jpeg'
  const video = 'b'.repeat(64) + '.mp4'
  const withBackground = (image, opacity, revision) => {
    const conversation = { ...scene, background: { image, color: '#345', fit: 'contain', focusX: .25, focusY: .75,
      opacity, overlayColor: 'rgba(60,70,80,.5)', overlayOpacity: .4 } }
    const style = { ...variant, conversation }
    return { ...skin, revision, styles: { light: style, dark: style } }
  }
  await env.sync('true', 200, withBackground(collage, .25, 'image'))
  assert.match(env.css, /background-color:rgb\(from #345 r g b \/ 0\.7\)/)
  assert.ok(env.css.includes('background-image:linear-gradient(color-mix(in srgb,rgba(60,70,80,.5) 40%,transparent),' +
    'color-mix(in srgb,rgba(60,70,80,.5) 40%,transparent)),' +
    `-webkit-cross-fade(url("/skinmanager/media/${collage}"),image(transparent),75%);` +
    'background-size:100% 100%,contain;background-repeat:no-repeat;background-position:center,25% 75%'))
  await env.sync('true', 200, withBackground(collage, 0, 'invisible'))
  assert.doesNotMatch(env.css, /url\(/, 'zero image alpha does not request a third-party wallpaper')
  for (const [file, revision] of [[video, 'video'], ['https://example.test/a.png', 'remote'], ['../secret.png', 'traversal']]) {
    await env.sync('true', 200, withBackground(file, .25, revision))
    assert.match(env.css, /background-color:rgb\(from #345 r g b \/ 0\.7\)/)
    assert.doesNotMatch(env.css, /background-image|url\(/)
  }
})
