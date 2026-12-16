import test from 'node:test'
import assert from 'node:assert/strict'
import { getEventListeners } from 'node:events'
import { readFileSync } from 'node:fs'
import { setImmediate } from 'node:timers/promises'
import { runInNewContext } from 'node:vm'

const client = readFileSync(new URL('../../src/SkinManager.Harness/client.js', import.meta.url), 'utf8')
const file = (character, extension) => `${character.repeat(64)}.${extension}`
const view = (image, accent, audio) => ({
  tokens: { 'color.accent': accent }, components: {},
  background: { image, audio, color: accent, overlayColor: '#010203', overlayOpacity: 0.5 }
})
const skin = (revision, light, dark = light, overrides) => ({
  schema: 1, skinId: 'test', revision: revision.repeat(32), appearance: 'system', volume: 0.7,
  styles: { light, dark }, ...overrides
})

function harness(t, initial) {
  const created = []
  class Element extends EventTarget {
    constructor(tag) {
      super()
      this.tagName = tag.toUpperCase()
      this.style = {}
      this.dataset = {}
      this.children = []
      this.paused = true
      this.currentTime = 0
      this.loads = this.plays = 0
      created.push(this)
    }
    get isConnected() { return this.parent?.isConnected ?? false }
    setAttribute() {}
    removeAttribute(name) { delete this[name] }
    prepend(node) { this.insertBefore(node, this.children[0]) }
    append(node) { this.insertBefore(node) }
    insertBefore(node, before) {
      node.remove()
      this.children.splice(before ? this.children.indexOf(before) : this.children.length, 0, node)
      node.parent = this
    }
    remove() {
      if (!this.parent) return
      this.parent.children.splice(this.parent.children.indexOf(this), 1)
      this.parent = undefined
    }
    emit(event) { this.dispatchEvent(new Event(event)) }
    load() { this.loads++; this.currentTime = 0 }
    pause() { this.paused = true }
    async play() { this.plays++; this.paused = false }
  }

  let plugin, heroFrame, unmount, dispose, onTheme, tokens, focused = true
  let preference = 'system', system = 'light', selection = initial, pending, offline = false
  const themes = ['light', 'dark'].map(id => ({ id, colorScheme: id }))
  const active = () => themes.find(entry => entry.id === (preference === 'system' ? system : preference))
  const theme = {
    getTheme: () => ({ active: active(), preference, themes }),
    setTheme(id) { preference = id; onTheme({ active: active() }) },
    register(entry) { themes.push(entry); return () => themes.splice(themes.indexOf(entry), 1) },
    overrideTokens(_, next) { tokens = next; return () => { if (tokens === next) tokens = undefined } }
  }
  const window = new EventTarget()
  window.matchMedia = () => ({ matches: system === 'dark' })
  window.__ModuleLoader__ = { load({ factory }) {
    plugin = factory(() => ({ useLayoutEffect(mount) { unmount?.(); unmount = mount() } }))
  } }
  const document = Object.assign(new EventTarget(), {
    body: new Element('body'), head: new Element('head'), hidden: false, hasFocus: () => focused,
    createElement: tag => new Element(tag)
  })
  for (const root of [document.body, document.head]) Object.defineProperty(root, 'isConnected', { value: true })

  let now = 0, timerId = 0, stopped = false
  const timers = new Map(), requests = [], errors = []
  const responseHeaders = new Headers()
  runInNewContext(client, {
    window, document, CSS: { supports: () => true }, AbortController,
    navigator: { userActivation: { hasBeenActive: true } },
    console: { error(...args) { errors.push(args) } },
    setTimeout(fn, ms) { timers.set(++timerId, { fn, at: now + ms }); return timerId },
    clearTimeout(id) { timers.delete(id) },
    async fetch(url, { method, cache, headers, signal }) {
      assert.equal(url, '/skinmanager/sync')
      assert.equal(method, 'POST')
      assert.equal(cache, 'no-store')
      const receipt = headers['X-SkinManager-Applied']
      requests.push(receipt)
      if (offline) throw new TypeError('Network connection lost')
      if (receipt !== (selection?.revision ?? 'empty')) return { ok: true, status: 200, headers: responseHeaders, json: async () => selection }
      return new Promise((resolve, reject) => {
        const abort = () => { pending = undefined; reject(signal.reason) }
        signal.addEventListener('abort', abort, { once: true })
        pending = () => {
          pending = undefined
          signal.removeEventListener('abort', abort)
          resolve({ ok: true, status: 204, headers: responseHeaders })
        }
      })
    }
  })
  plugin.apply({
    get: () => undefined,
    slots: { inject(_, fn) { fn() }, register({ name }, component) { if (name === 'conversation.hero.frame') heroFrame = component } },
    locale: { register: () => () => {} },
    theme, on(_, fn) { onTheme = fn }, effect(fn) { dispose = fn() }
  })
  const stop = () => { if (!stopped) { stopped = true; dispose() } }
  t.after(stop)
  return {
    document, window, created, errors, requests, timers, stop,
    async tick(ms = 250) {
      await setImmediate()
      now += ms
      for (const [id, { fn, at }] of timers) if (at <= now) { timers.delete(id); fn() }
      await setImmediate()
    },
    switchScene(hero) { heroFrame({ hero }) },
    switchSystem(mode) { system = mode; if (preference === 'system') onTheme({ active: active() }) },
    write(next) { selection = next; pending?.() },
    disconnect(value) { offline = value; pending?.() },
    focus(value) { focused = value; window.dispatchEvent(new Event(value ? 'focus' : 'blur')) },
    hide(value) { document.hidden = value; document.dispatchEvent(new Event('visibilitychange')) },
    media(name) { return created.find(node => node.src === '/skinmanager/media/' + name) },
    get layer() { return document.body.children.find(node => node.id === 'skinmanager-wallpaper') },
    get accent() { return tokens?.['--dsw-alias-state-business-primary']?.[active().colorScheme] },
    get preference() { return preference },
    get longPoll() { return Boolean(pending) }
  }
}

test('only the latest scene, scheme, and manifest commit; a pending revision receives no receipt', async t => {
  const a = file('a', 'png'), b = file('b', 'png'), c = file('c', 'png'), d = file('d', 'png')
  const light = { conversation: view(a, '#aaaaaa'), home: view(b, '#bbbbbb') }
  const dark = { conversation: light.conversation, home: view(c, '#cccccc') }
  const env = harness(t, skin('a', light, dark))
  await setImmediate()
  const old = env.media(a)
  old.emit('load')
  await env.tick()
  assert.deepEqual(env.requests, [undefined, 'a'.repeat(32)])
  assert(env.longPoll)
  assert.equal(env.accent, '#aaaaaa')

  env.switchScene(true)
  const abandonedHome = env.media(b)
  assert(!abandonedHome.isConnected)
  env.switchSystem('dark')
  const abandonedDark = env.media(c)
  assert.equal(abandonedHome.src, undefined)
  const next = view(d, '#dddddd')
  env.write(skin('d', { home: next, conversation: next }, undefined, { appearance: 'light' }))
  await setImmediate()
  assert.equal(abandonedDark.src, undefined)
  abandonedHome.emit('error')
  abandonedDark.emit('load')
  assert(old.isConnected)
  assert.equal(env.accent, '#aaaaaa')
  assert.equal(env.preference, 'system')
  const lastRequest = env.requests.length
  await env.tick(249)
  assert.equal(env.requests.length, lastRequest, 'pending revisions are probed at a bounded rate')
  await env.tick(1)
  assert.equal(env.requests.at(-1), undefined)
  assert(!env.requests.includes('d'.repeat(32)))
  const newest = env.media(d)
  newest.emit('load')
  await env.tick()
  assert(newest.isConnected)
  assert(!old.isConnected)
  assert.equal(env.accent, '#dddddd')
  assert.equal(env.preference, '@ancimen/skinmanager-harness/light')
  assert.equal(env.requests.at(-1), 'd'.repeat(32))
  assert(env.longPoll)
  assert.deepEqual(env.errors, [])
})

test('media nodes and playback position survive style/volume revisions, and visibility only pauses playback', async t => {
  const v = file('a', 'webm'), a = file('b', 'm4a')
  const original = view(v, '#abcdef', a)
  const env = harness(t, skin('a', { conversation: original }))
  await setImmediate()
  const video = env.media(v), audio = env.media(a)
  video.emit('loadeddata')
  audio.emit('loadedmetadata')
  await env.tick()
  assert(video.isConnected && audio.isConnected)
  assert(video.muted && !audio.muted)
  video.currentTime = 0.5
  audio.currentTime = 17
  const edited = { ...original, background: { ...original.background, opacity: 0.3 } }
  env.write(skin('b', { conversation: edited }, undefined, { volume: 0.2 }))
  await setImmediate()
  assert.equal(env.media(v), video)
  assert.equal(env.media(a), audio)
  assert.equal(video.style.opacity, 0.3)
  assert.equal(video.volume, 0.2)
  assert.equal(audio.volume, 0.2)
  assert.deepEqual([video.currentTime, audio.currentTime, video.plays, audio.plays], [0.5, 17, 1, 1])
  assert(!video.loads && !audio.loads)
  assert.equal(env.created.filter(node => ['VIDEO', 'AUDIO'].includes(node.tagName)).length, 2)
  env.focus(false)
  assert(video.muted && audio.muted && !video.paused && !audio.paused)
  env.hide(true)
  assert(video.paused && audio.paused)
  env.focus(true)
  assert(video.paused && audio.paused)
  env.hide(false)
  assert(!video.paused && !audio.paused && video.muted && !audio.muted)
  assert.deepEqual([video.currentTime, audio.currentTime], [0.5, 17])
  assert.equal(getEventListeners(env.window, 'click').length, 1)
  assert.equal(getEventListeners(env.document, 'visibilitychange').length, 1)
  env.stop()
  assert.equal(env.layer, undefined)
  assert(!video.src && !audio.src && video.paused && audio.paused)
  assert.equal(getEventListeners(env.window, 'click').length, 0)
  assert.equal(getEventListeners(env.document, 'visibilitychange').length, 0)
  assert.equal(getEventListeners(video, 'error').length, 0)
  assert.equal(getEventListeners(audio, 'error').length, 0)
  assert.equal(env.timers.size, 0)
  assert(!env.longPoll)
})

test('a slow or failed separate soundtrack never blocks the picture or unmutes the video', async t => {
  const v = file('a', 'mp4'), x = file('b', 'm4a'), y = file('c', 'm4a')
  const env = harness(t, skin('a', { conversation: view(v, '#123456', x) }))
  await setImmediate()
  const video = env.media(v), broken = env.media(x)
  video.emit('loadeddata')
  await env.tick()
  assert(video.isConnected && !video.paused && video.muted)
  assert(broken.isConnected && broken.paused && broken.muted)
  assert.equal(env.accent, '#123456')
  assert.equal(env.requests.at(-1), 'a'.repeat(32))
  broken.emit('error')
  assert(!broken.isConnected && !broken.src)
  assert(video.isConnected && !video.paused && video.muted)
  assert.equal(env.accent, '#123456')
  env.write(skin('b', { conversation: view(v, '#654321', y) }))
  await setImmediate()
  const audio = env.media(y)
  audio.emit('loadedmetadata')
  await env.tick()
  assert(audio.isConnected && !audio.muted && video.muted)
  audio.emit('error')
  env.focus(false)
  env.focus(true)
  assert(video.isConnected && !video.paused && video.muted)
  assert(!audio.isConnected && !audio.src)
  assert.equal(env.accent, '#654321')
  assert.equal(env.requests.at(-1), 'b'.repeat(32))
  assert.equal(env.errors.length, 2)
})

test('visual failure commits only the skin base; restore cancels staged resources even when returning to empty', async t => {
  const v = file('a', 'webm'), a = file('b', 'm4a'), i = file('c', 'png')
  const env = harness(t, null)
  await setImmediate()
  assert.deepEqual(env.requests, [undefined, 'empty'])
  env.write(skin('a', { conversation: view(v, '#123456', a) }))
  await setImmediate()
  const failed = env.media(v), unused = env.media(a)
  failed.emit('error')
  await env.tick()
  assert.equal(env.requests.at(-1), 'a'.repeat(32))
  assert.equal(env.layer.style.backgroundColor, '#123456')
  assert.equal(env.layer.children.length, 1)
  assert.equal(env.layer.children[0].style.visibility, 'hidden')
  assert.equal(env.accent, '#123456')
  assert(!unused.src)

  env.write(null)
  await setImmediate()
  assert.equal(env.requests.at(-1), 'empty')
  assert.equal(env.layer, undefined)
  assert.equal(env.accent, undefined)
  env.write(skin('b', { conversation: view(i, '#abcdef') }))
  await setImmediate()
  const pending = env.media(i)
  assert(pending)
  env.write(null)
  await env.tick()
  assert(!pending.src && !pending.isConnected)
  pending.emit('load')
  await setImmediate()
  assert.equal(env.layer, undefined)
  assert.equal(env.accent, undefined)
  assert.equal(env.requests.at(-1), 'empty')
  assert(!env.requests.includes('b'.repeat(32)))
  assert.equal(env.errors.length, 1)
})

test('same pending media keeps its original deadline and a timeout acknowledges the base color', async t => {
  const a = file('a', 'png')
  const selected = view(a, '#123456')
  const env = harness(t, skin('a', { conversation: selected }))
  await setImmediate()
  const stalled = env.media(a)
  await env.tick(4000)
  env.write(skin('b', { conversation: selected }, undefined, { volume: 0.5 }))
  await env.tick(250)
  assert.equal(env.media(a), stalled)
  assert.equal(env.layer, undefined)
  await env.tick(3750)
  await env.tick()
  assert.equal(env.layer.style.backgroundColor, '#123456')
  assert.equal(env.requests.at(-1), 'b'.repeat(32))
  assert(!stalled.src)
  assert(!env.requests.includes('a'.repeat(32)))
  assert.equal(env.errors.length, 1)
  assert.match(env.errors[0][0], /timed out/)
})

test('a transient sync interruption preserves the last committed wallpaper and palette', async t => {
  const a = file('a', 'png'), b = file('b', 'png')
  const first = skin('a', { conversation: view(a, '#123456') })
  const env = harness(t, first)
  await setImmediate()
  const old = env.media(a)
  old.emit('load')
  await env.tick()
  env.write(skin('b', { conversation: view(b, '#abcdef') }))
  await setImmediate()
  const pending = env.media(b)
  env.disconnect(true)
  await env.tick()
  assert(!pending.src)
  assert(old.isConnected)
  assert.equal(env.accent, '#123456')
  assert.equal(env.requests.at(-1), undefined)
  assert.equal(env.errors.length, 1)
  env.write(first)
  env.disconnect(false)
  await env.tick(3000)
  await env.tick()
  assert(old.isConnected)
  assert.equal(env.media(a), old)
  assert.equal(env.accent, '#123456')
  assert.equal(env.requests.at(-1), 'a'.repeat(32))
  assert(env.longPoll)
})

test('returning from a forced theme uses the current system scheme and disposal cancels preparation', async t => {
  const a = file('a', 'png'), b = file('b', 'png'), c = file('c', 'png')
  const forced = skin('a', { conversation: view(a, '#aaaaaa') }, undefined, { appearance: 'light' })
  const env = harness(t, forced)
  await setImmediate()
  const old = env.media(a)
  old.emit('load')
  await env.tick()
  assert.equal(env.preference, '@ancimen/skinmanager-harness/light')
  env.write(skin('b', { conversation: view(b, '#bbbbbb') }, { conversation: view(c, '#cccccc') }))
  await setImmediate()
  env.switchSystem('dark')
  env.media(b).emit('load')
  await setImmediate()
  const dark = env.media(c)
  assert(dark, 'prepare the now-current dark variant rather than commit a stale light variant')
  assert(old.isConnected)
  assert.equal(env.accent, '#aaaaaa')
  assert.equal(env.preference, '@ancimen/skinmanager-harness/light')
  env.stop()
  assert.equal(env.preference, 'system')
  assert.equal(env.layer, undefined)
  assert.equal(env.accent, undefined)
  assert(!old.src && !dark.src)
  dark.emit('load')
  await env.tick(9000)
  assert.equal(env.layer, undefined)
  assert(!env.requests.includes('b'.repeat(32)))
  assert.deepEqual(env.errors, [])
  assert.equal(env.timers.size, 0)
})
