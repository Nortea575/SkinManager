;(() => {
  const id = '@ancimen/skinmanager-harness'
  // Compatibility selectors for the shipped DSH layout, not public extension APIs.
  // Prefer its semantic data hooks; use module-class suffixes only for unmarked surfaces.
  const moduleClass = name => ':is([class$="_' + name + '"],[class*="_' + name + ' "])'
  const main = '[data-conversation-content][data-conversation-variant="main"]'
  const hero = main + '[data-content-phase="hero"]'
  const active = main + '[data-content-phase="active"]'
  const centerCol = moduleClass('centerCol')
  const shell = '#root ' + moduleClass('frame')
  const frame = shell + ':has(> [data-shell-overlay]):has(> ' + centerCol + ' ' + main + ')' +
    ':not(:has(> ' + centerCol + ' > [data-global-panel]))'
  const workspaceBody = 'body:has(' + shell + ' > ' + centerCol + ' ' + main + ')' +
    ':has(' + shell + ' > [data-shell-overlay])' +
    ':not(:has(' + shell + ' > ' + centerCol + ' > [data-global-panel]))'
  const content = ':where(' + frame + ') > ' + centerCol
  const center = ':where(' + content + ') '
  const sidebar = ':where(' + frame + ') > ' + moduleClass('sidebarCol')
  const conversationRoot = center + moduleClass('root') + '[data-phase]:has(' + main + ')'
  const flow = center + main + ' [data-chat-flow] '
  const composer = center + main + ' [data-composer-seat] '
  const card = composer + '[data-composer-card]'
  const outsideOverlay = ':not(:where([role="dialog"]:not([data-shortcut-modal="sidebar"]) *,[data-menu-material] *))'
  const parts = {
    window: workspaceBody,
    content,
    sidebar,
    header: conversationRoot + ' header:has(> [data-conversation-header-leading])',
    home: center + hero,
    'home.hero': center + hero + ' [data-composer-seat] ' + moduleClass('headline') + outsideOverlay,
    projectList: ':where(' + sidebar + ') [data-slot="sidebar.workspaces"] [role="treeitem"]' + outsideOverlay,
    conversation: center + active,
    'message.user': flow + '[data-message-bubble]' + outsideOverlay,
    'message.assistant': flow + ':is([data-chat-flow-kind="assistant"],[data-chat-flow-kind="assistant-step"]) ' +
      moduleClass('root') + ':has(> ' + moduleClass('body') + ')' + outsideOverlay,
    codeBlock: flow + '.md-code-block:has(> [data-code-block-content])' + outsideOverlay,
    composer: card,
    'composer.editor': card + ' [data-composer-input]' + outsideOverlay,
    'composer.toolbar': card + ' > ' + moduleClass('row'),
    'button.primary': card + ' > ' + moduleClass('row') + ' button' + moduleClass('primary') + outsideOverlay,
    'button.secondary': composer + 'button:is(' + moduleClass('ghost') + ',' + moduleClass('outline') + ')' + outsideOverlay,
    dialog: ':where(' + workspaceBody + ') [role="dialog"]:is([aria-modal="true"],[popover]):not([data-shortcut-modal="sidebar"])'
  }
  const states = {
    selected: ':is([aria-selected="true"],[aria-pressed="true"],[aria-current="page"],[data-selected="true"])',
    hover: ':hover', focused: ':focus-within', pressed: ':active', disabled: ':is(:disabled,[aria-disabled="true"])'
  }
  const aliases = {
    'color.surface.window': ['alias-bg-base'],
    'color.surface.sidebar': ['specific-sidebar-fill'],
    'color.surface.elevated': ['alias-bg-layer-1', 'alias-bg-layer-2', 'alias-bg-layer-3', 'alias-button-elevated-fill', 'alias-card-fill', 'menu-surface-fill'],
    'color.surface.input': ['specific-input-major'],
    'color.surface.userMessage': ['specific-bubble'],
    'color.surface.code': ['alias-markdown-code-block', 'alias-markdown-code-block-banner', 'alias-markdown-inline-code'],
    'color.text.primary': ['alias-label-primary', 'alias-label-primary-dimmed', 'alias-brand-text', 'alias-menu-icon'],
    'color.text.secondary': ['alias-label-secondary', 'alias-label-tertiary', 'alias-label-caption'],
    'color.text.disabled': ['alias-label-dimmed'],
    'color.accent': ['alias-brand-primary', 'alias-state-business-primary', 'alias-button-info-fill', 'alias-button-info-hover', 'alias-button-primary-fill', 'alias-button-primary-hover', 'alias-link'],
    'color.text.link': ['alias-link'],
    'color.border.default': ['alias-border-l1', 'alias-border-l2', 'alias-border-l3', 'alias-border-l4'],
    'color.border.focus': ['alias-border-selected', 'focus-ring-color'],
    'color.border.error': ['alias-state-error-primary']
  }
  const solidTokens = new Set(['alias-bg-layer-2', 'menu-surface-fill'])
  const surfaces = {
    window: 'alias-bg-base', content: 'alias-bg-base', sidebar: 'specific-sidebar-fill', header: 'alias-bg-base',
    composer: 'specific-input-major', 'message.user': 'specific-bubble', 'message.assistant': 'alias-bg-layer-1',
    codeBlock: 'alias-markdown-code-block', dialog: 'alias-bg-layer-2'
  }
  const materialDefaults = new Set(['sidebar', 'composer', 'message.user', 'codeBlock'])
  const nativeInteractive = new Set(['projectList', 'button.primary', 'button.secondary'])

  function color(raw) {
    if (raw === 'none') return 'transparent'
    const value = raw.trim()
    if (!/^(?:#[0-9a-f]{3,8}|rgba?\([\d\s,.]+\))$/i.test(value) || !CSS.supports('color', value)) {
      throw new Error('Invalid skin color')
    }
    if (/^#(?:[\da-f]{3}0|[\da-f]{6}00)$/i.test(value) ||
        /^rgba?\([^,]+,[^,]+,[^,]+,\s*(?:0+(?:\.0*)?|\.0+)\s*\)$/i.test(value)) return 'transparent'
    return value
  }

  function fill(value, opacity) {
    if (!value || opacity == null || value === 'transparent') return value
    return 'rgb(from ' + value + ' r g b / ' + Number(opacity) + ')'
  }

  function family(value) {
    return value.split(',').map(s => CSS.escape(s.trim().replace(/^['"]|['"]$/g, ''))).join(', ')
  }

  function palette(tokens) {
    const result = {}
    for (const [key, variables] of Object.entries(aliases)) {
      if (tokens[key] == null) continue
      const value = color(tokens[key])
      for (const name of variables) {
        if (name.endsWith('-hover') && value !== 'transparent') {
          result['--dsw-' + name] = 'color-mix(in srgb,' + value + ' 88%,var(--dsw-alias-label-primary))'
        } else if (!solidTokens.has(name)) result['--dsw-' + name] = value
        else if (value !== 'transparent') result['--dsw-' + name] = fill(value, 1)
      }
    }
    if (tokens['radius.control'] != null) result['--dsw-radius-md'] = Number(tokens['radius.control']) + 'px'
    if (tokens['radius.panel'] != null) result['--dsw-radius-panel'] = Number(tokens['radius.panel']) + 'px'
    if (tokens['font.family']) result['--dsh-font-family-text'] = family(tokens['font.family'])
    if (tokens['font.size.body'] != null) result['--dsh-content-font-size'] = Number(tokens['font.size.body']) + 'px'
    return result
  }

  function declarations(properties, layer) {
    const css = []
    const put = (key, value) => css.push(key + ':' + value + '!important')
    if (layer) put('background-color', layer)
    for (const [key, value] of Object.entries(properties)) {
      const name = key.replace(/[A-Z]/g, v => '-' + v.toLowerCase())
      if (key === 'color' || /^border(?:Top|Right|Bottom|Left)?Color$/.test(key)) put(name, color(value))
      else if (/^border(?:Top|Right|Bottom|Left)?Width$/.test(key)) {
        put(name, Number(value) + 'px')
        put(name.replace('width', 'style'), 'solid')
      } else if (key === 'fontFamily') put(name, family(value))
      else if (key === 'fontWeight' || key === 'lineHeight') put(name, Number(value))
      else if (key === 'radius') put('border-radius', Number(value) + 'px')
      else if (['padding', 'gap', 'fontSize'].includes(key)) put(name, Number(value) + 'px')
      else if (key === 'blur') put('backdrop-filter', 'blur(' + Number(value) + 'px)')
      else if (key === 'shadow') put('box-shadow', value === 'none' ? 'none' :
        [value.x, value.y, value.blur, value.spread].map(n => Number(n) + 'px').join(' ') + ' ' +
        fill(color(value.color), value.opacity))
    }
    return css.join(';')
  }

  function stylesheet({ tokens, components, panelOpacity, background }) {
    const rules = []
    const add = (selector, body) => { if (body) rules.push(selector + '{' + body + '}') }
    const globalOpacity = tokens['material.fillOpacity']
    if (background) {
      add(workspaceBody, 'isolation:isolate')
      add('body:not(:where(' + workspaceBody + ')) > #skinmanager-wallpaper', 'display:none')
      add(':where(' + workspaceBody + ') > #root,' + frame + ',' + content + ',' + conversationRoot,
        'background-color:transparent!important')
      // Remove the opaque dock gradient, not the containing block or overlay/mask behavior.
      add(center + active + ' [data-composer-seat]', 'background-image:none!important')
      add(parts['home.hero'], 'width:fit-content;max-width:100%;margin-inline:auto;padding-inline:12px;' +
        'border-radius:var(--dsw-radius-panel);background-color:' + fill('var(--dsw-alias-bg-layer-2)', .86))
      const heroChoices = center + hero + ' [data-composer-seat] ' + moduleClass('heroWorkspaceRow')
      add(':is(' + heroChoices + ' > button,' + heroChoices + ' > :is([data-slot="conversation.hero.agentPreset"],' + moduleClass('heroOptions') + ') button)' +
        outsideOverlay + ':not(:where(:hover,:active,[aria-expanded="true"],[aria-pressed="true"]))',
        'background-color:' + fill('var(--dsw-alias-bg-layer-2)', .92))
      add(flow + '[data-clock]' + outsideOverlay + ',' + composer + '[data-composer-dock]:not(:empty)' + outsideOverlay,
        'background-color:' + fill('var(--dsw-alias-bg-layer-2)', .92) + ';border-radius:var(--dsw-radius-md);padding-inline:6px;' +
        '--dsw-alias-label-tertiary:var(--dsw-alias-label-primary);--dsw-alias-label-caption:var(--dsw-alias-label-secondary)')
    }
    // Shared menu material has its own token; panel-opacity controls never touch its alpha.
    if (background || panelOpacity != null || globalOpacity != null) {
      add(':where(' + workspaceBody + ') [data-menu-material="translucent"]',
        '--dsw-menu-surface-fill:' + fill('var(--dsw-alias-bg-layer-2)', 1))
    }
    if (tokens['color.border.focus']) {
      add(card + ':has([data-composer-input]:focus-within)', 'outline:1px solid var(--dsw-focus-ring-color);outline-offset:2px')
    }
    for (const [part, selector] of Object.entries(parts)) {
      const component = components[part]
      const base = component?.properties ?? {}
      const tokenFace = part === 'message.assistant' ? tokens['color.surface.assistantMessage'] : undefined
      const surface = surfaces[part]
      const wallpaperWindow = background && part === 'window'
      const wallpaperAssistant = background && part === 'message.assistant'
      const fallback = tokenFace != null ? color(tokenFace) : surface && 'var(--dsw-' + surface + ')'
      const paint = values => {
        if (wallpaperWindow) return
        const face = values?.background ?? base.background
        const opacity = (surface ? panelOpacity : undefined) ?? values?.fillOpacity ?? base.fillOpacity ??
          (surface ? globalOpacity : undefined) ?? (wallpaperAssistant ? .88 : undefined)
        const layer = face != null ? color(face) : fallback
        if (part === 'dialog') return fill(layer === 'transparent' ? fallback : layer, 1)
        return fill(layer, opacity)
      }
      const hasBaseFill = base.background != null || base.fillOpacity != null || tokenFace != null || wallpaperAssistant ||
        (materialDefaults.has(part) && (panelOpacity != null || globalOpacity != null))
      const baseLayer = hasBaseFill ? paint() : undefined
      if (part === 'sidebar' && (baseLayer || tokens['color.surface.sidebar'] != null ||
        Object.values(component?.states ?? {}).some(values => values.background != null || values.fillOpacity != null))) {
        // Paint once on the column. Its own list fade uses the unmodified sidebar token.
        add(selector + ' [data-slot="sidebar"] > ' + moduleClass('root'), 'background-color:transparent!important')
        add(selector + ' [data-sidebar-scrollport] + ' + moduleClass('scrollFade'), 'background-image:none!important')
      }
      if (part === 'message.assistant' && baseLayer && baseLayer !== 'transparent') {
        add(selector, 'border-radius:var(--dsw-radius-panel);padding:8px 12px')
      }
      if (nativeInteractive.has(part)) {
        // A resting face must not erase the host's own hover, focus, or selected feedback.
        add(selector, declarations(base))
        if (baseLayer) add(selector + ':not(:where(' + Object.values(states).join(',') + '))', declarations({}, baseLayer))
      } else add(selector, declarations(base, baseLayer))
      for (const [state, pseudo] of Object.entries(states)) {
        const values = component?.states?.[state]
        if (!values) continue
        add(selector + pseudo, declarations(values, values.background != null || values.fillOpacity != null ? paint(values) : undefined))
      }
    }
    return rules.join('\n')
  }

  function thirdPartyPanelStyles(ctx) {
    const style = document.createElement('style')
    style.dataset.plugin = id
    style.dataset.skinmanagerThirdPartyPanels = ''
    let stop

    function clear() {
      stop?.()
      stop = undefined
      style.remove()
    }

    function show(skin) {
      clear()
      if (!skin) return
      // rc.3 observable and registry winner; older shells without this face stay unstyled.
      const panelInfo = ctx.get('layout')?.panelInfo
      const slots = ctx.slots
      if (!panelInfo || typeof slots.entriesOfSlot !== 'function' || typeof slots.subscribe !== 'function') return

      const { tokens, components, panelOpacity, background } = skin
      const content = components.content?.properties ?? {}
      const face = content.background ?? background?.color ?? tokens['color.surface.elevated'] ?? tokens['color.surface.window']
      const opacity = panelOpacity ?? content.fillOpacity ?? tokens['material.fillOpacity']
      const border = content.borderColor ?? tokens['color.border.default']
      let body = 'background-color:' + fill(face == null ? 'var(--dsw-alias-bg-layer-1)' : color(face), opacity) +
        ';box-shadow:inset 0 0 0 ' + Number(content.borderWidth ?? 1) + 'px ' +
        (border == null ? 'var(--dsw-alias-border-l1)' : color(border))
      const file = background?.image
      if (typeof file === 'string' && /^[a-f0-9]{64}\.(?:png|jpe?g|gif)$/.test(file)) {
        const alpha = Number(background.opacity ?? 1)
        const url = 'url("/skinmanager/media/' + file + '")'
        // Blink 150+ image(<color>) does not participate in cross-fade sizing.
        const image = alpha <= 0 ? 'none' : alpha >= 1 ? url :
          '-webkit-cross-fade(' + url + ',image(transparent),' + (100 - alpha * 100) + '%)'
        if (CSS.supports('background-image', image)) {
          const tintColor = background.overlayColor ? color(background.overlayColor) : 'transparent'
          const tint = tintColor === 'transparent' || background.overlayOpacity == null ? tintColor :
            'color-mix(in srgb,' + tintColor + ' ' + Number(background.overlayOpacity) * 100 + '%,transparent)'
          const position = Number(background.focusX ?? .5) * 100 + '% ' + Number(background.focusY ?? .5) * 100 + '%'
          body += ';background-image:linear-gradient(' + tint + ',' + tint + '),' + image +
            ';background-size:100% 100%,' + (background.fit === 'contain' ? 'contain' : 'cover') +
            ';background-repeat:no-repeat;background-position:center,' + position
        }
      }

      function updatePanel() {
        const { activePanelId } = panelInfo.getSnapshot()
        // An open main key alone does not establish origin. A package-qualified key
        // must match a winner returned by the registry and the rendered outlet's Loader module mark.
        const key = typeof activePanelId === 'string' && /^((?:@[a-z0-9][a-z0-9._-]*\/)?[a-z0-9][a-z0-9._-]*):([a-z0-9][a-z0-9._-]*)$/.exec(activePanelId)
        const owner = key && key[1]
        const reserved = key && /^(?:log-?in|sign-?in|auth(?:entication|orization)?|oauth|permissions?|settings?|config(?:uration)?|bridge|remote-(?:access|connection|permissions?)|plugins?)(?:[._-]|$)/.test(key[2])
        if (!owner || reserved || owner === id || owner.startsWith('@deepseek-ai/') || owner === '@deepoex/desktop' ||
            !slots.entriesOfSlot('main').some(entry => entry.options.key === activePanelId && entry.module === owner)) {
          style.remove()
          return
        }
        const rootSlot = '#root [data-slot="root"]:not([data-slot="root"] [data-slot="root"])'
        const selector = rootSlot + ' > ' + moduleClass('frame') + ':has(> [data-shell-overlay]) > ' + centerCol + ' > ' + moduleClass('mainPanel') +
          '[data-global-panel="true"]:has(> [data-slot="main"][data-plugin="' + owner + '"])'
        const css = selector + '{' + body + '}'
        if (style.textContent !== css) style.textContent = css
        if (!style.isConnected) document.head.append(style)
      }

      const stopLayout = panelInfo.subscribe(updatePanel)
      const stopSlots = slots.subscribe('main', updatePanel)
      stop = () => { stopSlots(); stopLayout() }
      updatePanel()
    }

    return { show, clear }
  }

  const preview = window.__SKIN_MANAGER_PREVIEW__
  if (preview?.api === 1) {
    preview.render = createPreview()
    return
  }

  window.__ModuleLoader__.load({ id, factory })

  function factory(require) {
    const React = require('react')
    function mediaLayer() {
      const layer = document.createElement('div')
      layer.id = 'skinmanager-wallpaper'
      layer.setAttribute('aria-hidden', 'true')
      layer.style.cssText = 'position:fixed;inset:0;z-index:-1;pointer-events:none;overflow:hidden'
      const overlay = document.createElement('div')
      overlay.style.cssText = 'position:absolute;inset:0;pointer-events:none'
      layer.append(overlay)
      let visual, sound, stagedVisual, stagedSound, events, volume = 0

      function playback() {
        const video = visual?.element?.tagName === 'VIDEO' ? visual.element : undefined
        const song = sound?.available ? sound.element : undefined
        if (!video) {
          events?.abort()
          events = undefined
          if (song) {
            song.muted = true
            song.pause()
          }
          return
        }
        if (!events) {
          events = new AbortController()
          const options = { capture: true, signal: events.signal }
          for (const name of ['focus', 'blur', 'click', 'keydown']) window.addEventListener(name, playback, options)
          document.addEventListener('visibilitychange', playback, options)
        }
        const audible = volume > 0 && document.hasFocus() && !document.hidden && navigator.userActivation.hasBeenActive
        video.volume = volume
        // A missing or broken separate soundtrack must never expose the video's own audio.
        video.muted = Boolean(sound) || !audible
        if (song) {
          song.volume = volume
          song.muted = !audible
        }
        for (const item of [video, song]) {
          if (!item) continue
          if (document.hidden) item.pause()
          else if (item.paused && (item !== song || audible)) item.play().catch(error => {
            if (error.name !== 'AbortError') console.error('SkinManager media', error)
          })
        }
      }

      function cancel() {
        stagedVisual?.release()
        stagedSound?.release()
        stagedVisual = stagedSound = undefined
      }

      function clear() {
        events?.abort()
        events = undefined
        cancel()
        visual?.release()
        sound?.release()
        visual = sound = undefined
        layer.remove()
      }

      function load(tag, file) {
        const element = document.createElement(tag)
        if (tag !== 'img') Object.assign(element, {
          muted: true, defaultMuted: true, loop: true, preload: 'auto', playsInline: true,
          disableRemotePlayback: true, disablePictureInPicture: true
        })
        const item = { file, element }
        const listeners = new AbortController()
        const options = { signal: listeners.signal }
        item.ready = new Promise(resolve => {
          function fail(reason) {
            console.error('SkinManager media ' + reason, file)
            item.release()
            if (item === visual) {
              overlay.style.visibility = 'hidden'
              playback()
            }
          }
          const timeout = setTimeout(() => fail('load timed out'), 8000)
          item.release = () => {
            const node = item.element
            if (!node) return
            item.element = undefined
            listeners.abort()
            clearTimeout(timeout)
            if (tag !== 'img') node.pause()
            node.removeAttribute('src')
            if (tag !== 'img') node.load()
            node.remove()
            resolve()
          }
          const ready = tag === 'img' ? 'load' : tag === 'video' ? 'loadeddata' : 'loadedmetadata'
          element.addEventListener(ready, () => {
            clearTimeout(timeout)
            item.available = true
            resolve()
            if (item === sound) playback()
          }, { ...options, once: true })
          element.addEventListener('error', () => fail('failed to load'), options)
        })
        element.src = '/skinmanager/media/' + file
        return item
      }

      function prepare(current, staged, file, tag) {
        if (staged && staged.file === file) return staged
        staged?.release()
        if (file) return current?.file === file ? current : load(tag, file)
      }

      async function show(background, level, signal, commit) {
        const { image: file, audio: track } = background
        const base = background.color ? color(background.color) : 'var(--dsw-alias-bg-base)'
        const tint = background.overlayColor ? color(background.overlayColor) : 'transparent'
        const nextVisual = prepare(visual, stagedVisual, file, /\.(mp4|webm)$/.test(file) ? 'video' : 'img')
        let nextSound = prepare(sound, stagedSound, track, 'audio')
        stagedVisual = nextVisual !== visual ? nextVisual : undefined
        stagedSound = nextSound !== sound ? nextSound : undefined
        if (stagedVisual) await stagedVisual.ready
        signal.throwIfAborted()
        if (!nextVisual?.element) {
          stagedSound?.release()
          nextSound = undefined
        }
        commit()
        // Keep the mounted resources in place when just placement, opacity, or volume changes.
        if (nextVisual !== visual) {
          visual?.release()
          visual = nextVisual
          if (visual?.element) layer.insertBefore(visual.element, overlay)
        }
        if (nextSound !== sound) {
          sound?.release()
          sound = nextSound
          if (sound?.element) layer.insertBefore(sound.element, overlay)
        }
        stagedVisual = stagedSound = undefined
        volume = level
        layer.style.backgroundColor = base
        if (visual?.element) Object.assign(visual.element.style, {
          position: 'absolute', inset: '0', width: '100%', height: '100%',
          objectFit: background.fit ?? 'cover',
          objectPosition: (background.focusX ?? 0.5) * 100 + '% ' + (background.focusY ?? 0.5) * 100 + '%',
          opacity: background.opacity ?? 1
        })
        overlay.style.visibility = visual && !visual.element ? 'hidden' : ''
        overlay.style.backgroundColor = tint
        overlay.style.opacity = background.overlayOpacity ?? 1
        if (!layer.isConnected) document.body.prepend(layer)
        playback()
      }

      return { show, clear, cancel }
    }

    function registerPanelConfiguration(ctx) {
      const locale = 'ancimenSkinManager'
      ctx.effect(() => ctx.locale.register(locale, {
        zh: {
          label: '将皮肤应用到兼容的第三方插件页面',
          hint: '请先在 SkinManager 中为 Harness 应用一款皮肤。此设置仅调整兼容页面的外观，不更改插件权限。关闭后会撤除额外页面样式；已有的全局主题色仍可能影响使用这些颜色的插件。',
          location: '如需将皮肤应用到兼容的第三方插件页面，请在下方组件列表中打开 SkinManager 的配置。',
          unavailable: '此配置当前不可编辑。', save: '保存', failed: '未能保存设置。请重试。'
        },
        en: {
          label: 'Apply the skin to compatible third-party plugin pages',
          hint: 'First apply a skin to Harness in SkinManager. This only changes the appearance of compatible pages, not plugin permissions. Turning it off removes the additional page styles. Plugins that use global theme colors may still inherit those colors.',
          location: 'To apply the skin to compatible third-party plugin pages, open the SkinManager configuration from the component list below.',
          unavailable: 'This setting is not currently editable.', save: 'Save', failed: 'The setting could not be saved. Try again.'
        }
      }))
      const h = React.createElement
      function PanelConfiguration({ view, form, t }) {
        const hintId = React.useId()
        const [draft, setDraft] = React.useState()
        const [saving, setSaving] = React.useState(false)
        const [failed, setFailed] = React.useState(false)
        if (view === 'summary') return t('label')
        const accepted = form?.state.value?.styleThirdPartyPanels === true
        const writable = form?.state.status === 'ready' && form.state.writable
        async function save(event) {
          event.preventDefault()
          if (!writable || saving || !draft || draft.value === accepted) return
          setSaving(true)
          setFailed(false)
          try {
            setFailed(!await form.mutate([{ op: 'set', path: ['styleThirdPartyPanels'], value: draft.value }], draft.revision))
          } catch (error) {
            console.error('SkinManager configuration', error)
            setFailed(true)
          } finally {
            setDraft(undefined)
            setSaving(false)
          }
        }
        return h('form', { onSubmit: save, 'aria-busy': saving },
          h('label', null, h('input', {
            type: 'checkbox', role: 'switch', 'aria-describedby': hintId,
            checked: draft?.value ?? accepted, disabled: !writable || saving,
            onChange: event => {
              setDraft({ value: event.target.checked, revision: form.state.revision })
              setFailed(false)
            }
          }), ' ', t('label')),
          h('p', { id: hintId }, t('hint')),
          writable ? h('button', { type: 'submit', disabled: saving || !draft || draft.value === accepted }, t('save'))
            : h('p', { role: 'status' }, t('unavailable')),
          failed ? h('p', { role: 'alert' }, t('failed')) : null)
      }
      ctx.slots.inject('plugins.row.config', () => ctx.slots.register({
        name: 'plugins.row.config', key: id + '#ancimen-skinmanager-harness', locale
      }, PanelConfiguration))
      // The bundle slot in rc.3 supplies no form. Only show the pointer while the Host serves the row.
      const forms = ctx.get('configForms')
      if (forms) ctx.effect(() => forms.whileServed(['ancimen-skinmanager-harness'], () =>
        ctx.slots.inject('plugins.bundle.config', () => ctx.slots.register({
          name: 'plugins.bundle.config', key: id, locale
        }, ({ t }) => h('p', null, t('location'))))))
    }

    return {
      inject: ['slots', 'theme', 'locale'],
      apply(ctx) {
        const style = document.createElement('style')
        style.dataset.plugin = id
        const media = mediaLayer()
        const thirdPartyPanels = thirdPartyPanelStyles(ctx)
        const theme = ctx.theme
        let latest, applied, update, disposeOverrides, disposeTheme, original, forced
        let styleThirdPartyPanels = false, appliedSceneStyle
        let scene = 'conversation'
        let updating = false
        let nativeScheme = theme.getTheme().active.colorScheme

        function originalTheme() {
          return theme.getTheme().themes.find(entry => entry.id === original)
        }

        function modeFor(appearance) {
          if (appearance) return appearance
          const { active, preference } = theme.getTheme()
          if (!forced || preference !== id + '/' + forced) return active.colorScheme
          return originalTheme()?.colorScheme ?? (window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light')
        }

        function selectScheme(scheme) {
          if (scheme !== forced) {
            if (forced) {
              if (theme.getTheme().preference === id + '/' + forced) theme.setTheme(originalTheme()?.id ?? 'system')
              disposeTheme()
            }
            forced = scheme
            if (scheme) disposeTheme = theme.register({ id: id + '/' + scheme, colorScheme: scheme, tokens: {} })
          }
          if (scheme && theme.getTheme().preference !== id + '/' + scheme) {
            original = theme.getTheme().preference
            theme.setTheme(id + '/' + scheme)
          }
          nativeScheme = theme.getTheme().active.colorScheme
        }

        function reset() {
          updating = true
          try {
            style.remove()
            media.clear()
            appliedSceneStyle = undefined
            thirdPartyPanels.clear()
            disposeOverrides?.()
            disposeOverrides = undefined
            selectScheme(undefined)
          } finally {
            updating = false
          }
        }

        async function render(skin, signal) {
          const revision = skin?.revision ?? 'empty'
          if (skin?.skinId == null) {
            reset()
            applied = revision
            return
          }
          const appearance = skin.appearance === 'system' ? undefined : skin.appearance
          const { light, dark } = skin.styles
          const mode = modeFor(appearance)
          const chosen = skin.styles[mode][scene]
          const css = stylesheet(chosen)
          const day = palette(light[scene].tokens), night = palette(dark[scene].tokens)
          const entries = {}
          // Missing tokens in the committed mode belong to DSH, even when the other mode supplies one.
          for (const [key, value] of Object.entries(mode === 'light' ? day : night)) {
            entries[key] = { light: day[key] ?? value, dark: night[key] ?? value }
          }
          const commit = () => {
            // A skin may stop forcing a scheme after the system scheme changed during media preparation.
            if (mode !== modeFor(appearance)) {
              refresh()
              signal.throwIfAborted()
            }
            updating = true
            try {
              selectScheme(appearance)
              if (Object.keys(entries).length) disposeOverrides = theme.overrideTokens(id, entries)
              else {
                disposeOverrides?.()
                disposeOverrides = undefined
              }
              style.textContent = css
              if (css && !style.isConnected) document.head.append(style)
              if (!css) style.remove()
              appliedSceneStyle = chosen
              thirdPartyPanels.show(styleThirdPartyPanels ? chosen : undefined)
            } finally {
              updating = false
            }
          }
          if (chosen.background) await media.show(chosen.background, skin.volume, signal, commit)
          else {
            commit()
            media.clear()
          }
          if (!signal.aborted) applied = revision
        }

        function refresh() {
          if (latest === undefined) return
          update?.abort()
          const { signal } = update = new AbortController()
          void render(latest, signal).catch(error => {
            if (signal.aborted) return
            console.error('SkinManager', error)
            latest = undefined
            if (applied === undefined) reset()
            else media.cancel()
          })
        }

        function wait(ms, signal) {
          return new Promise(resolve => {
            const timer = setTimeout(done, ms)
            function done() {
              clearTimeout(timer)
              signal.removeEventListener('abort', done)
              resolve()
            }
            signal.addEventListener('abort', done)
          })
        }

        async function sync(signal) {
          const panelHeader = 'x-skinmanager-style-third-party-panels'
          while (!signal.aborted) {
            try {
              // The Host treats the header as a receipt, not a long-poll cursor.
              const receipt = latest !== undefined && (latest?.revision ?? 'empty') === applied ? applied : undefined
              const response = await fetch('/skinmanager/sync', {
                method: 'POST', cache: 'no-store', signal,
                headers: receipt ? { 'X-SkinManager-Applied': receipt, [panelHeader]: String(styleThirdPartyPanels) } : {}
              })
              signal.throwIfAborted()
              if (!response.ok) {
                // A rejected or missing endpoint is different from an interrupted connection.
                if ([401, 403, 404].includes(response.status)) {
                  update?.abort()
                  applied = undefined
                  reset()
                }
                throw new Error('SkinManager sync failed (' + response.status + ')')
              }
              const nextPanels = response.headers.get(panelHeader) === 'true'
              if (nextPanels !== styleThirdPartyPanels) {
                styleThirdPartyPanels = nextPanels
                // Changing the panel setting must not re-register the global theme layer.
                thirdPartyPanels.show(nextPanels ? appliedSceneStyle : undefined)
              }
              if (response.status === 204) continue
              const skin = await response.json()
              signal.throwIfAborted()
              const revision = skin?.revision ?? 'empty'
              if (latest === undefined || revision !== (latest?.revision ?? 'empty')) {
                latest = skin
                refresh()
              }
              // Pending media must not prevent observing a newer revision or acknowledging a completed one.
              if (applied !== revision) await wait(latest === undefined ? 3000 : 250, signal)
            } catch (error) {
              if (signal.aborted) return
              console.error('SkinManager', error)
              update?.abort()
              latest = undefined
              media.cancel()
              await wait(3000, signal)
            }
          }
        }

        function HeroFrame({ hero, children }) {
          React.useLayoutEffect(() => {
            if (!hero) return
            scene = 'home'
            refresh()
            return () => {
              scene = 'conversation'
              refresh()
            }
          }, [hero])
          return children
        }

        ctx.slots.inject('conversation.hero.frame', () => ctx.slots.register({
          name: 'conversation.hero.frame', id: 'ancimen-skinmanager'
        }, HeroFrame))
        registerPanelConfiguration(ctx)
        ctx.on('theme/change', ({ active: next }) => {
          if (updating || (forced ? next.id === id + '/' + forced : next.colorScheme === nativeScheme)) return
          nativeScheme = next.colorScheme
          refresh()
        })
        ctx.effect(() => {
          const request = new AbortController()
          void sync(request.signal)
          return () => {
            request.abort()
            update?.abort()
            latest = applied = undefined
            reset()
          }
        })
      }
    }
  }

  function createPreview() {
    const root = document.getElementById('root') || document.body.appendChild(document.createElement('div'))
    root.id = 'root'
    document.body.dataset.skinPart = 'window'
    const layout = document.createElement('style')
    const overrides = document.createElement('style')
    layout.textContent = `
      :root {
        color-scheme: light;
        --dsw-alias-bg-base: light-dark(#fff, #17181b);
        --dsw-specific-sidebar-fill: light-dark(#f9fafb, #111215);
        --dsw-alias-bg-layer-1: light-dark(#f7f8fa, #202126);
        --dsw-alias-bg-layer-2: light-dark(#fff, #24262b);
        --dsw-specific-input-major: light-dark(#fff, #23252a);
        --dsw-specific-bubble: light-dark(#eef3fd, #293653);
        --dsw-alias-markdown-code-block: light-dark(#f6f7f9, #101114);
        --dsw-alias-label-primary: light-dark(#191c22, #ebedf2);
        --dsw-alias-label-secondary: light-dark(#636975, #aeb3bc);
        --dsw-alias-label-tertiary: var(--dsw-alias-label-secondary);
        --dsw-alias-label-dimmed: light-dark(#9ca1aa, #797e88);
        --dsw-alias-state-business-primary: light-dark(#4176e6, #75a3ff);
        --dsw-alias-border-l1: light-dark(#e4e5e9, #33353a);
        --hover: color-mix(in srgb, var(--dsw-alias-label-primary) 7%, transparent);
      }
      :root[data-theme="dark"] { color-scheme: dark }
      * { box-sizing: border-box }
      body {
        margin: 0; overflow: hidden; background: var(--dsw-alias-bg-base); color: var(--dsw-alias-label-primary);
        font: 14px/1.5 var(--dsh-font-family-text, "Segoe UI", "Microsoft YaHei UI", sans-serif);
      }
      #root { position: relative; z-index: 1; width: 100vw; height: 100vh }
      button {
        display: inline-flex; align-items: center; justify-content: center; gap: 6px;
        border: 0; background: transparent; color: inherit; font: inherit; padding: 0;
        border-radius: var(--dsw-radius-md, 8px);
      }
      button:hover, button[data-selected="true"] { background: var(--hover) }
      svg { flex: none; display: block }
      .sm_frame { display: flex; height: 100% }
      .sm_sidebarCol { flex: 0 0 280px; background: var(--dsw-specific-sidebar-fill); border-right: 1px solid var(--dsw-alias-border-l1) }
      [data-slot="sidebar"] { height: 100%; padding: 0 12px 8px; display: flex; flex-direction: column }
      .brand { display: flex; align-items: center; height: 66px; padding: 4px 0 0 4px; gap: 6px }
      .brand b { font: 600 21px "Segoe UI", sans-serif; letter-spacing: .35px; margin-top: -3px }
      .brand small {
        display: inline-flex; align-items: center; height: 14px; padding: 0 3px; margin-left: 2px;
        font: 600 10px "Segoe UI", sans-serif; letter-spacing: .38px;
        color: var(--dsw-alias-bg-base); background: var(--dsw-alias-label-primary); border-radius: 2px;
      }
      .brand button { margin-left: auto; width: 20px; height: 26px }
      .new-chat { height: 38px; border-radius: 10px; border: 1px solid var(--dsw-alias-border-l1); background: var(--dsw-alias-bg-layer-2) }
      .new-chat:hover { filter: brightness(.97) }
      nav { margin: 17px 0 10px }
      nav button, .more, [data-slot="sidebar.workspaces"] button {
        width: 100%; height: 34px; justify-content: flex-start; padding: 0 8px;
      }
      .workspaces { color: var(--dsw-alias-label-secondary); display: flex; align-items: center; gap: 16px; padding: 6px 4px 6px 7px }
      .workspaces span, .session span, .code-title span { margin-right: auto }
      .empty { display: grid; justify-items: center; margin: 82px auto 0; gap: 10px; color: var(--dsw-alias-label-secondary) }
      .more { margin-top: auto }
      [data-slot="sidebar.workspaces"] .session { padding-left: 29px; font-size: 13px }
      .session time { font-size: 12px; color: var(--dsw-alias-label-secondary) }
      .sm_centerCol { flex: 1; min-width: 0; display: flex; flex-direction: column }
      .conversation-layout { flex: 1; min-height: 0; display: flex; flex-direction: column }
      header { display: flex; align-items: center; height: 41px; gap: 12px; padding: 0 20px; font-weight: 500 }
      header > span { flex: 1 }
      [data-conversation-content] { flex: 1; min-height: 0; display: flex; flex-direction: column; align-items: center; padding-right: 6px }
      [data-composer-seat], [data-chat-flow] { width: min(712px, 100% - 64px) }
      [data-content-phase="hero"] { justify-content: center; padding-bottom: 32px }
      .sm_headline { display: flex; align-items: center; justify-content: center; gap: 9px; height: 34px; margin: 0 0 24px; font-size: 26px; font-weight: 400 }
      .sm_headline small {
        align-self: flex-start; margin: 2px 0 0 -2px; border-radius: 10px; line-height: 20px;
        background: var(--dsw-alias-border-l1); padding: 0 7px; font-size: 12px; font-weight: 400;
      }
      .choices { display: flex; gap: 15px; margin: 0 0 10px 9px }
      .choices button { gap: 4px; height: 24px; padding: 0 3px; font-size: 13px }
      [data-composer-card] {
        min-height: 118px; display: flex; flex-direction: column; padding: 8px; border-radius: 28px;
        background: var(--dsw-specific-input-major); border: 1px solid var(--dsw-alias-border-l1);
        box-shadow: 0 2px 8px #00000008;
      }
      [data-content-phase="hero"] [data-composer-card] { border-style: dashed !important; box-shadow: none }
      [data-composer-input] { flex: 1; padding: 6px 6px 14px; font-size: var(--dsh-content-font-size, 14px); outline: 0 }
      [data-composer-card]:has([data-composer-input]:focus-visible) {
        outline: 1px solid var(--dsw-focus-ring-color, var(--dsw-alias-state-business-primary)); outline-offset: 2px;
      }
      [data-composer-input] span { color: var(--dsw-alias-label-secondary) }
      .sm_row { display: flex; gap: 12px; align-items: center; color: var(--dsw-alias-label-secondary) }
      .attach, .sm_primary { width: 32px; height: 32px; background: var(--hover); border-radius: 50% }
      .sm_primary { background: var(--dsw-alias-state-business-primary); color: #fff; margin-left: auto }
      [data-content-phase="hero"] .sm_row { opacity: .55 }
      [data-content-phase="active"] [data-composer-seat] { margin: auto 0 24px; padding-top: 32px }
      [data-chat-flow] { padding-top: 40px; font-size: var(--dsh-content-font-size, 15px); line-height: 1.7; overflow: auto; scrollbar-width: none }
      .sm_userRow { display: flex; justify-content: flex-end; margin-bottom: 28px }
      .sm_bubble { max-width: 86%; padding: 10px 16px; background: var(--dsw-specific-bubble); border-radius: var(--dsw-radius-panel, 16px) }
      .answer { display: flex; gap: 12px; align-items: flex-start }
      .answer > svg { margin-top: 10px; color: var(--dsw-alias-state-business-primary) }
      .answer > .sm_root { flex: 1; min-width: 0; padding: 8px 14px; border-radius: var(--dsw-radius-panel, 12px) }
      pre { margin: 14px 0; padding: 12px 15px 15px; white-space: pre-wrap; font: 15px/1.75 Consolas, monospace;
        background: var(--dsw-alias-markdown-code-block); border-radius: var(--dsw-radius-md, 10px) }
      code { font: inherit }
      code b { color: var(--dsw-alias-state-business-primary) }
      .code-title, .actions { display: flex; align-items: center; gap: 16px; color: var(--dsw-alias-label-secondary); font: 12px/1.5 "Segoe UI", sans-serif }
      .code-title { margin-bottom: 10px; padding-bottom: 9px; border-bottom: 1px solid var(--dsw-alias-border-l1) }
      .actions { margin-top: 14px; height: 20px; width: fit-content; color: var(--dsw-alias-label-tertiary) }
      [role="dialog"] { width: 348px; padding: 20px; background: var(--dsw-alias-bg-layer-2); color: inherit;
        border: 1px solid var(--dsw-alias-border-l1); border-radius: var(--dsw-radius-panel, 14px); box-shadow: 0 12px 50px #0002 }
      [role="dialog"]::backdrop { background: #0003 }
      [role="dialog"] button { margin-top: 14px; width: 100%; justify-content: start; padding: 8px }
    `
    document.head.append(layout, overrides)

    const paths = {
      split: 'M3 4h18v16H3zM9 4v16',
      chat: 'M8 20a8.7 8.7 0 1 0-4-4l-1 5zM8 12h8m-4-4v8',
      plugin: 'M9 5a3 3 0 1 1 6 0v4h4a3 3 0 0 1 0 6h-4v4a3 3 0 0 1-6 0v-4H5a3 3 0 0 1 0-6h4z',
      clock: 'M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0ZM12 6v6l4 3',
      grid: 'M4 4h5v5H4zM4 15h5v5H4zM15 15h5v5h-5zM14 6.5h7M17.5 3v7',
      search: 'M17 10a7 7 0 1 1-14 0 7 7 0 0 1 14 0Zm-2 5 6 6',
      filter: 'M2 7h11m5 0h4M2 17h4m5 0h11M18 7a2.5 2.5 0 1 1-5 0 2.5 2.5 0 1 1 5 0ZM11 17a2.5 2.5 0 1 1-5 0 2.5 2.5 0 1 1 5 0Z',
      newFolder: 'M21 13v5q0 2-2 2H5q-2 0-2-2V5h6l2 3h3m5-5v7m-3.5-3.5h7',
      folder: 'M2 6q0-2 2-2h5l2 3h9q2 0 2 2v9q0 2-2 2H4q-2 0-2-2zM3 11h18',
      empty: 'M8 20a9 9 0 1 0-4-4m0 0-1 5 5-1M7 10h10m-10 4h6',
      more: 'M4 12h.1m7.7 0h.1m7.7 0h.1',
      mode: 'M9 6a3 3 0 1 1 6 0 3 3 0 1 1-6 0ZM3 17a3 3 0 1 1 6 0 3 3 0 1 1-6 0ZM15 17a3 3 0 1 1 6 0 3 3 0 1 1-6 0ZM4 13l3-6m10 0 3 6m-10 5h4',
      down: 'm5 9 7 7 7-7',
      plus: 'M4 12h16M12 4v16',
      up: 'M12 21V4m-7 7 7-7 7 7',
      copy: 'M9 8h11v13H9zM5 16H3V3h11v2',
      retry: 'M4 10a8 8 0 1 1 1 7M3 4v6h6',
      like: 'M7 20H3V10h4m0 10V10l4-8q4 0 2 7h6q3 0 2 4l-2 7H7'
    }
    const icon = (name, size = 16) => `<svg viewBox="0 0 24 24" width="${size}" height="${size}" fill="none"
      stroke="currentColor" stroke-linejoin="round" stroke-linecap="round" stroke-width="${name === 'more' ? 3 : 1.6}"
      aria-hidden="true"><path d="${paths[name]}"/></svg>`
    const whale = size => `<svg width="${size}" height="${size * .75}" viewBox="0 0 36 27" fill="currentColor" aria-hidden="true">
      <path fill-rule="evenodd" d="M28 10c-4-1-6-4-5-8 3 2 5 3 7 2l6-2c-1 4-3 7-6 8-1 5-3 8-5 10l3 4-6-2c-5 5-12 4-17-1C1 17-2 7 2 4c5-4 15 0 21 7 2 2 4 1 5-1ZM4 7c-3 3 1 11 6 13-1-3-1-4-4-6 4 0 7 2 10 5l5 1C16 13 9 4 4 7ZM16 10a1 1 0 1 0 2 0 1 1 0 1 0-2 0Z"/>
    </svg>`

    function markup(home, sidebarVisible, language) {
      const t = (zh, en) => language === 'en' ? en : zh
      const title = t('按日期整理任务', 'Group tasks by date')
      const workspace = t('日程助手', 'Day planner')
      const select = t('选择工作区', 'Select workspace')
      const sidebar = `<aside class="sm_sidebarCol" data-skin-part="sidebar">
        <div data-slot="sidebar">
          <div class="brand">${whale(24)}<b>deepseek</b><small>HARNESS</small><button>${icon('split')}</button></div>
          <button class="new-chat">${icon('chat')}${t('新会话', 'New chat')}</button>
          <nav>
            <button>${icon('plugin')}${t('插件', 'Plugins')}</button>
            <button>${icon('clock')}${t('自动化任务', 'Automations')}</button>
            <button>${icon('grid')}${t('更多', 'More')}</button>
          </nav>
          <section data-slot="sidebar.workspaces" data-skin-part="projectList">
            <div class="workspaces"><span>${t('工作区', 'Workspaces')}</span>${icon('search')}${icon('filter')}${icon('newFolder')}</div>
            ${home ? `<div class="empty">${icon('empty', 24)}${t('暂无会话', 'No chats yet')}</div>` : `
              <button role="treeitem" data-workspace-row>${icon('folder')}${workspace}${icon('down', 12)}</button>
              <button role="treeitem" class="session" data-session-id="today" data-selected="true"><span>${title}</span><time>${t('刚刚', 'Now')}</time></button>
              <button role="treeitem" class="session" data-session-id="yesterday"><span>${t('添加周视图', 'Add a week view')}</span><time>${t('昨天', '1d')}</time></button>`}
          </section>
          <button class="more">${icon('more')}${t('更多', 'More')}</button>
        </div>
      </aside>`
      const messages = `<div data-chat-flow>
        <div class="sm_userRow">
          <div class="sm_bubble" data-message-bubble data-skin-part="message.user">${t('用 JavaScript 把任务按日期分组，同一天的任务保持原来的顺序。', 'Group tasks by date in JavaScript. Keep tasks on the same day in their original order.')}</div>
        </div>
        <div class="answer" data-chat-flow-kind="assistant">${whale(26)}
          <article class="sm_root" data-skin-part="message.assistant">
            <div class="sm_body">
              ${t('如果每个任务都有 date 字段，可以用 Object.groupBy() 按日期分组。', 'If each task has a date field, use Object.groupBy() to group the tasks.')}
              <pre class="md-code-block" data-skin-part="codeBlock"><span class="code-title"><span>JavaScript</span><button>${icon('copy', 14)}${t('复制', 'Copy')}</button></span><code data-code-block-content><b>const</b> byDate = Object.groupBy(tasks, task =&gt; task.date)
<b>const</b> monday = byDate['2026-05-11'] ?? []</code></pre>
              ${t('同一天的任务会按输入顺序排好。如果周一没有任务，monday 就是空数组。', 'The tasks for each day stay in their original order. If Monday has no tasks, monday is an empty array.')}
            </div>
            <div class="actions" data-clock="end">${icon('copy')}${icon('like')}${icon('retry')}${icon('more')}</div>
          </article>
        </div>
      </div>`
      const phase = home ? 'hero' : 'active'
      return `<div class="sm_frame">
        ${sidebarVisible ? sidebar : ''}
        <main class="sm_centerCol" data-skin-part="content">
          <div class="conversation-layout sm_root" data-phase="${phase}">
          <header data-skin-part="header">
            <span data-conversation-header-leading>${sidebarVisible ? '' : icon('split')}</span>
            ${home ? '' : `<button>${title}${icon('down', 13)}</button><span></span>${icon('more')}`}
          </header>
          <section data-conversation-content data-conversation-variant="main" data-content-phase="${phase}" data-skin-part="${home ? 'home' : 'conversation'}">
            ${home ? '' : messages}
            <div data-composer-seat>
              ${home ? `<h1 class="sm_headline" data-skin-part="home.hero">${whale(36)}${t('探索未至之境', 'Into the unknown')}<small>${t('预览版', 'Preview')}</small></h1>
                <div class="choices sm_heroWorkspaceRow">
                  <button class="sm_ghost" data-skin-part="button.secondary" popovertarget="workspace">${icon('folder')}${select}${icon('down', 12)}</button>
                  <button>${icon('mode')}${t('标准模式', 'Standard mode')}${icon('down', 12)}</button>
                </div>` : ''}
              <div data-composer-card data-skin-part="composer">
                <div data-composer-input data-skin-part="composer.editor" tabindex="0"><span>${home ? t('选择一个工作区开始', 'Choose a workspace to start') : t('继续对话', 'Ask a follow-up')}</span></div>
                <div class="sm_row" data-skin-part="composer.toolbar">
                  <button class="attach">${icon('plus')}</button>
                  ${home ? '' : `<button class="sm_ghost" data-skin-part="button.secondary">${icon('mode')}${t('标准模式', 'Standard mode')}${icon('down', 12)}</button>
                    <button class="sm_primary" data-skin-part="button.primary">${icon('up', 18)}</button>`}
                </div>
              </div>
            </div>
          </section>
          </div>
        </main>
        <div data-shell-overlay></div>
        <div id="workspace" role="dialog" popover data-skin-part="dialog">
          <strong>${select}</strong><button popovertarget="workspace" popovertargetaction="hide">${icon('folder')}${workspace}</button>
        </div>
      </div>`
    }

    let current
    return function render({ scene, appearance, sidebarVisible, language, style }) {
      const page = [scene, sidebarVisible, language].join('/')
      if (page !== current) {
        root.innerHTML = markup(scene === 'home', sidebarVisible, language)
        root.dataset.scene = scene
        current = page
      }
      document.documentElement.lang = language
      document.documentElement.dataset.theme = appearance
      const tokens = style ? Object.entries(palette(style.tokens)).map(([name, value]) => name + ':' + value) : []
      const css = style ? stylesheet(style) : ''
      overrides.textContent = [tokens.length ? ':root{' + tokens.join(';') + '}' : '', css].filter(Boolean).join('\n')
    }
  }
})()
