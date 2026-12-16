import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { runInNewContext } from 'node:vm'

const client = readFileSync(new URL('../../src/SkinManager.Harness/client.js', import.meta.url), 'utf8')
const composer = '[data-conversation-content][data-conversation-variant="main"] [data-composer-seat] [data-composer-card]'
const backgroundOf = (css, selector) => css.split('\n').find(line => line.includes(selector + '{'))
  ?.match(/(?:\{|;)background-color:([^;!}]+)/)?.[1]

function preview() {
  const root = { dataset: {} }
  const styles = []
  const document = {
    body: { dataset: {} }, documentElement: { dataset: {} },
    createElement: () => ({}), getElementById: () => root,
    head: { append(...items) { styles.push(...items) } }
  }
  const api = { api: 1 }
  runInNewContext(client, { document, window: { __SKIN_MANAGER_PREVIEW__: api }, CSS: { supports: () => true } })
  return (style, scene = 'conversation') => {
    api.render({ scene, appearance: 'dark', sidebarVisible: true, language: 'en', style })
    return { css: styles.at(-1).textContent, layout: styles[0].textContent, content: root.innerHTML }
  }
}

test('workspace effects are fenced to the main conversation and leave overlay behavior intact', () => {
  const render = preview()
  const { css, content } = render({
    tokens: {}, background: { image: 'test.png' }, panelOpacity: .6,
    components: { 'button.primary': { properties: { color: '#abc' } } }
  })
  assert.match(css, /\[data-conversation-content\]\[data-conversation-variant="main"\]/)
  assert.match(css, /:not\(:has\([^\n]+ > \[data-global-panel\]\)\)/)
  assert.match(css, /body:not\(:where\(body:has\([^\n]+\) > #skinmanager-wallpaper\{display:none\}/)
  assert.match(css, /\[data-content-phase="active"\] \[data-composer-seat\]\{background-image:none!important\}/)
  assert.doesNotMatch(css, /mask-image|backdrop-filter|background:transparent|^#root[,{]|\[data-shell-overlay\]\s*\{/m)
  assert.match(css, /\[data-chat-flow\] \[data-clock\].*\[data-composer-dock\]:not\(:empty\).*0\.92/)
  assert.match(css, /\[data-composer-card\] > .* button.*\{color:#abc!important\}/)
  assert.match(content, /data-message-bubble/)
  assert.match(content, /data-chat-flow-kind="assistant"/)
  assert.match(content, /class="md-code-block".*data-code-block-content/s)
})

test('panel opacity inherits user override, then state, then component, then global', () => {
  const render = preview()
  const style = (properties, hover, panelOpacity) => ({
    tokens: { 'material.fillOpacity': .31 }, panelOpacity,
    components: { composer: { properties: { background: '#123', ...properties }, states: { hover } } }
  })
  const assertPaint = (properties, hover, user, base, state, stateColor = '#456') => {
    const { css } = render(style(properties, hover, user), 'home')
    assert.equal(backgroundOf(css, composer), `rgb(from #123 r g b / ${base})`)
    assert.equal(backgroundOf(css, composer + ':hover'), `rgb(from ${stateColor} r g b / ${state})`)
  }
  assertPaint({}, { background: '#456' }, undefined, .31, .31)
  assertPaint({ fillOpacity: .47 }, { background: '#456' }, undefined, .47, .47)
  assertPaint({ fillOpacity: .47 }, { background: '#456', fillOpacity: .58 }, undefined, .47, .58)
  assertPaint({ fillOpacity: .47 }, { background: '#456', fillOpacity: .58 }, 0, 0, 0)
  assertPaint({ fillOpacity: .47 }, { fillOpacity: .58 }, undefined, .47, .58, '#123')
  const { css } = render(style({}, { color: '#ccc' }))
  assert.equal(backgroundOf(css, composer + ':hover'), undefined, 'a text-only state does not repaint its face')
})

test('assistant and fenced code use the intended surfaces rather than selecting all pre elements', () => {
  const { css } = preview()({
    tokens: { 'material.fillOpacity': .25, 'color.surface.assistantMessage': '#abc' },
    components: { 'message.assistant': { states: { hover: { fillOpacity: .42 } } } }
  })
  assert.match(css, /\[data-chat-flow-kind="assistant"\],\[data-chat-flow-kind="assistant-step"\].*rgb\(from #abc r g b \/ 0\.25\)/)
  assert.match(css, /\):hover\{background-color:rgb\(from #abc r g b \/ 0\.42\)/)
  assert.match(css, /\.md-code-block:has\(> \[data-code-block-content\]\).*rgb\(from var\(--dsw-alias-markdown-code-block\) r g b \/ 0\.25\)/)
  assert.doesNotMatch(css, /\[data-chat-flow\] pre/)
})

test('dialog and menu remain solid with rgba colors; explicit none retains the native solid fill', () => {
  const render = preview()
  const { css } = render({
    tokens: { 'color.surface.elevated': 'rgba(24,36,48,.25)', 'material.fillOpacity': .2 }, panelOpacity: 0,
    components: { dialog: { properties: { background: 'none', fillOpacity: 0 }, states: {
      focused: { background: 'rgba(10,20,30,.35)', fillOpacity: .4 }
    } } }
  })
  assert.match(css, /--dsw-menu-surface-fill:rgb\(from rgba\(24,36,48,\.25\) r g b \/ 1\)/)
  assert.match(css, /\[data-menu-material="translucent"\]\{--dsw-menu-surface-fill:rgb\(from var\(--dsw-alias-bg-layer-2\) r g b \/ 1\)/)
  const dialog = '[role="dialog"]:is([aria-modal="true"],[popover]):not([data-shortcut-modal="sidebar"])'
  assert.equal(backgroundOf(css, dialog), 'rgb(from var(--dsw-alias-bg-layer-2) r g b / 1)')
  assert.equal(backgroundOf(css, dialog + ':focus-within'), 'rgb(from rgba(10,20,30,.35) r g b / 1)')
  for (const transparent of ['none', '#1230', '#11223300', 'rgba(0,0,0,.0)']) {
    const { css } = render({
      tokens: { 'color.surface.elevated': transparent },
      components: { dialog: { properties: { background: transparent } } }
    })
    assert.doesNotMatch(css, /--dsw-(?:alias-bg-layer-2|alias-bg-overlay|menu-surface-fill):/)
    assert.equal(backgroundOf(css, dialog), 'rgb(from var(--dsw-alias-bg-layer-2) r g b / 1)')
  }
})

test('resting workspace rows do not erase host selection, hover, keyboard focus or disabled state', () => {
  const { css } = preview()({
    tokens: { 'color.border.focus': '#abc' },
    components: { projectList: { properties: { background: '#123' }, states: { selected: { background: '#456' } } } }
  })
  const resting = css.split('\n').find(line => line.endsWith('{background-color:#123!important}'))
  assert.match(resting, /\[data-slot="sidebar.workspaces"\] \[role="treeitem"\]:not\(:where\(\[role="dialog"\]/)
  assert.match(resting, /aria-selected="true".*:hover.*:focus-within.*:active.*:disabled/)
  assert.match(css, /\[role="treeitem"\].*:is\(\[aria-selected="true"\][^)]*\)\{background-color:#456!important\}/)
  assert.match(css, /\[data-composer-card\]:has\(\[data-composer-input\]:focus-within\)\{outline:1px solid var\(--dsw-focus-ring-color\)/)
  assert.doesNotMatch(css, /outline:none/)
})

test('sidebar token alpha paints only on the workspace column', () => {
  const { css } = preview()({ tokens: { 'color.surface.sidebar': '#11223380' }, components: {} })
  assert.match(css, /--dsw-specific-sidebar-fill:#11223380/)
  assert.match(css, /_sidebarCol[^\n]*\[data-slot="sidebar"\] > .*_root[^\n]*\{background-color:transparent!important\}/)
  assert.match(css, /_sidebarCol[^\n]*\[data-sidebar-scrollport\] \+ .*_scrollFade[^\n]*\{background-image:none!important\}/)
})

test('wallpaper adds compact hero contrast without painting the hero panel or hiding control states', () => {
  const { css } = preview()({ tokens: {}, components: {}, background: { image: 'test.png' } }, 'home')
  assert.match(css, /\[data-content-phase="hero"\] \[data-composer-seat\] [^\n]+_headline[^\n]+\{width:fit-content;.*background-color:rgb\(from var\(--dsw-alias-bg-layer-2\) r g b \/ 0\.86\)/)
  assert.match(css, /_heroWorkspaceRow[^\n]+:not\(:where\(:hover,:active,\[aria-expanded="true"\],\[aria-pressed="true"\]\)\)\{background-color:/)
  assert.doesNotMatch(css, /\[data-content-phase="hero"\]\{background-color:/)
})

test('Native and an empty skin emit no overrides after an active skin', () => {
  const render = preview()
  assert.notEqual(render({ tokens: { 'color.surface.input': '#abc' }, components: {} }).css, '')
  const native = render(null)
  assert.equal(native.css, '')
  assert.match(native.layout, /\[data-composer-card\]:has\(\[data-composer-input\]:focus-visible\)\s*\{\s*outline: 1px solid/)
  assert.equal(render({ tokens: {}, components: {} }).css, '')
})
