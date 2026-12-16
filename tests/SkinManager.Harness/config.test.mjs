import assert from 'node:assert/strict'
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { PassThrough } from 'node:stream'
import { json } from 'node:stream/consumers'
import test from 'node:test'
import { setImmediate } from 'node:timers/promises'
import { runInNewContext } from 'node:vm'
import { apply, Config } from '../../src/SkinManager.Harness/host.js'

const client = readFileSync(new URL('../../src/SkinManager.Harness/client.js', import.meta.url), 'utf8')
const panelHeader = 'x-skinmanager-style-third-party-panels'
const pluginId = '@ancimen/skinmanager-harness'
const field = 'styleThirdPartyPanels'
const style = { tokens: { 'color.accent': '#123456', 'color.surface.elevated': '#e7e7e7' }, components: {} }
const scenes = { home: style, conversation: style }
const skin = { skinId: 'selected', schema: 1, revision: 'd'.repeat(32), appearance: 'system', styles: { light: scenes, dark: scenes } }

test('DSH native Config declares a volatile boolean defaulting to false', { skip: !Config }, () => {
  assert.equal(Config.dict[field].type, 'boolean')
  assert.equal(Config.dict[field].meta.volatile, true)
  assert.equal(Config({})[field].get(), false)
  assert.equal(Config({ [field]: true })[field].get(), true)
  assert.throws(() => Config({ [field]: 'true' }))
})

test('Host wakes the same acknowledged revision on volatile Config changes without changing the skin', { timeout: 2000 }, async t => {
  const home = mkdtempSync(join(tmpdir(), 'skinmanager-config-'))
  const previousHome = process.env.DSH_HOME
  process.env.DSH_HOME = home
  let route, wake, dispose
  t.after(() => {
    dispose?.()
    if (previousHome === undefined) delete process.env.DSH_HOME
    else process.env.DSH_HOME = previousHome
    rmSync(home, { recursive: true })
  })
  let enabled = false
  apply({
    effect(fn) { dispose = fn() },
    on(event, listener) {
      assert.equal(event, 'loader/volatile-update')
      wake = listener
      return () => { wake = undefined }
    },
    webServer: { register(definition) { route = definition; return () => { route = undefined } } }
  }, { [field]: { get: () => enabled } })
  const path = join(home, 'skinmanager')
  const manifest = join(path, 'current.json')
  const receipt = join(path, 'status.json')
  writeFileSync(manifest, JSON.stringify(skin))
  // Let the watcher observe the initial file before verifying the volatile wake path.
  await setImmediate()

  function request(headers = {}, kind = 'owner') {
    const output = new PassThrough()
    output.setHeader = (name, value) => { output[name] = value }
    output.writeHead = status => { output.status = status; return output }
    route.handler({ url: '/skinmanager/sync', method: 'POST', headers, socket: { remoteAddress: '::1' } }, output, {
      principal: { kind }
    })
    return output
  }
  assert.equal(route.auth, 'required')
  const forbidden = request({}, 'guest')
  assert.equal(forbidden.status, 403)
  assert.equal(forbidden[panelHeader], undefined)
  const read = request()
  assert.equal(read[panelHeader], 'false')
  assert.deepEqual(await json(read), skin)
  assert(!existsSync(receipt))

  const acknowledge = { 'x-skinmanager-applied': skin.revision, [panelHeader]: 'false' }
  const pending = request(acknowledge)
  assert.equal(pending.status, undefined)
  enabled = true
  wake([[field]])
  assert.equal(pending.status, 204)
  assert.equal(pending[panelHeader], 'true')
  assert.equal(request(acknowledge).status, 204, 'a stale configuration cursor catches up without waiting for heartbeat')
  assert.equal(JSON.parse(readFileSync(receipt)).revision, skin.revision)
  assert.deepEqual(JSON.parse(readFileSync(manifest)), skin)
})

test('Client settings use the row form revision, and same-revision config responses update only the extra style', async t => {
  const installedStyles = new Set(), registrations = new Map(), effects = [], calls = [], errors = []
  const useStateValues = []
  let hook = 0, locale, plugin, pending, globalTokens
  const React = {
    createElement: (tag, props, ...children) => ({ tag, props, children }),
    useId: () => 'setting-hint',
    useState(initial) {
      const i = hook++
      if (!(i in useStateValues)) useStateValues[i] = initial
      return [useStateValues[i], value => { useStateValues[i] = value }]
    }
  }
  const responseHeaders = enabled => new Headers({ [panelHeader]: String(enabled) })
  const owner = '@example/panel', panelId = owner + ':custom'
  runInNewContext(client, {
    window: { __ModuleLoader__: { load({ factory }) { plugin = factory(() => React) } }, addEventListener() {} },
    document: {
      createElement: () => ({ style: {}, dataset: {}, setAttribute() {}, append() {},
        get isConnected() { return installedStyles.has(this) }, remove() { installedStyles.delete(this) } }),
      head: { append(node) { installedStyles.add(node) } }
    },
    CSS: { supports: () => true }, AbortController, setTimeout, clearTimeout,
    console: { error(...args) { errors.push(args) } },
    async fetch(url, { headers, signal }) {
      calls.push(headers)
      if (calls.length === 1) return { ok: true, status: 200, headers: responseHeaders(false), json: async () => skin }
      return new Promise((resolve, reject) => {
        const abort = () => reject(signal.reason)
        signal.addEventListener('abort', abort, { once: true })
        pending = enabled => {
          signal.removeEventListener('abort', abort)
          resolve({ ok: true, status: 204, headers: responseHeaders(enabled) })
        }
      })
    }
  })
  plugin.apply({
    get(name) {
      if (name === 'configForms') return { whileServed(namespaces, register) {
        assert.equal(namespaces.join(','), 'ancimen-skinmanager-harness')
        return register()
      } }
      assert.equal(name, 'layout')
      return { panelInfo: { getSnapshot: () => ({ activePanelId: panelId }), subscribe: () => () => {} } }
    },
    slots: {
      inject(_, register) { return register() },
      register(options, component) {
        registrations.set(options.name, { ...options, component })
        return () => { registrations.delete(options.name) }
      },
      entriesOfSlot: () => [{ options: { key: panelId }, module: owner }],
      subscribe: () => () => {}
    },
    locale: { register(name, dict) { locale = { name, dict }; return () => {} } },
    theme: {
      getTheme: () => ({ active: { colorScheme: 'light' } }),
      overrideTokens(_, tokens) { globalTokens = tokens; return () => { globalTokens = undefined } }
    },
    on() {}, effect(fn) { effects.push(fn()) }
  })
  t.after(() => { for (const cleanup of effects.reverse()) cleanup() })

  const row = registrations.get('plugins.row.config'), bundle = registrations.get('plugins.bundle.config')
  assert.equal(row.key, pluginId + '#ancimen-skinmanager-harness')
  assert.equal(bundle.key, pluginId)
  assert.equal(row.locale, locale.name)
  assert.match(locale.dict.zh.hint, /不更改插件权限.*全局主题色/)
  assert.match(locale.dict.en.hint, /not plugin permissions.*global theme colors/)
  const tEn = key => locale.dict.en[key]
  assert.match(bundle.component({ view: 'page', t: tEn }).children[0], /component list/)
  const writes = []
  const form = {
    state: { status: 'ready', writable: true, value: { [field]: false }, revision: 17 },
    async mutate(ops, revision) { writes.push({ ops, revision }); return true }
  }
  const renderRow = (model = form) => { hook = 0; return row.component({ view: 'page', form: model, t: tEn }) }
  const input = tree => tree.children[0].children[0]
  assert.equal(input(renderRow({ ...form, state: { ...form.state, writable: false } })).props.disabled, true)
  const original = renderRow()
  assert.equal(input(original).props.checked, false)
  const submit = { preventDefault() {} }
  await original.props.onSubmit(submit)
  assert.equal(writes.length, 0)
  input(original).props.onChange({ target: { checked: true } })
  form.state.revision = 18
  assert.equal(input(renderRow()).props.checked, true)
  await renderRow().props.onSubmit(submit)
  assert.deepEqual(JSON.parse(JSON.stringify(writes)), [{ ops: [{ op: 'set', path: [field], value: true }], revision: 17 }])

  const extraStyle = () => [...installedStyles].find(node => node.dataset.skinmanagerThirdPartyPanels === '')
  const accent = () => globalTokens['--dsw-alias-state-business-primary'].light
  await setImmediate()
  assert.equal(extraStyle(), undefined)
  assert.equal(accent(), '#123456')
  const initialGlobalTokens = globalTokens
  pending(true)
  await setImmediate()
  assert.match(extraStyle().textContent, /data-plugin="@example\/panel"/)
  assert.equal(calls.at(-1)[panelHeader], 'true')
  assert.equal(accent(), '#123456')
  assert.equal(globalTokens, initialGlobalTokens, 'enabling the panel style does not reorder global theme layers')
  pending(false)
  await setImmediate()
  assert.equal(extraStyle(), undefined)
  assert.equal(accent(), '#123456')
  assert.equal(globalTokens, initialGlobalTokens, 'disabling the panel style leaves the global theme layer mounted')
  assert.deepEqual(calls.slice(1).map(headers => headers['X-SkinManager-Applied']), Array(3).fill(skin.revision))
  assert.deepEqual(errors, [])
})
