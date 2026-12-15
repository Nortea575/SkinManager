;(() => {
  const id = '@ancimen/skinmanager-harness'
  const frame = '#root [class*="_frame"]:has(> [data-shell-overlay])'
  const parts = {
    window: 'body',
    content: frame + ' > [class*="_centerCol"]',
    sidebar: frame + ' > [class*="_sidebarCol"]',
    header: 'header:has([data-conversation-header-leading])',
    home: '[data-conversation-variant="main"][data-content-phase="hero"]',
    'home.hero': '[data-composer-seat] [class*="_headline"]',
    projectList: '[data-slot="sidebar.workspaces"] :is([role="treeitem"],button[data-session-id],[data-workspace-row])',
    conversation: '[data-conversation-variant="main"][data-content-phase="active"]',
    'message.user': '[data-chat-flow] [class*="_userRow"] [class*="_bubble"]',
    'message.assistant': '[data-chat-flow] [class*="_root"]:has(> [class*="_body"])',
    codeBlock: '[data-chat-flow] pre',
    composer: '[data-composer-card]',
    'composer.editor': '[data-composer-input]',
    'composer.toolbar': '[data-composer-card] > [class*="_row"]',
    'button.primary': 'button[class*="_primary"]',
    'button.secondary': 'button:is([class*="_ghost"],[class*="_outline"])',
    dialog: '[role="dialog"]'
  }
  const states = {
    selected: ':is([aria-selected="true"],[aria-pressed="true"],[data-selected="true"])',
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
    'color.accent': ['alias-state-business-primary', 'alias-button-info-fill', 'alias-button-info-hover', 'alias-button-primary-fill', 'alias-button-primary-hover', 'alias-link'],
    'color.text.link': ['alias-link'],
    'color.border.default': ['alias-border-l1', 'alias-border-l2', 'alias-border-l3', 'alias-border-l4'],
    'color.border.focus': ['alias-border-selected', 'focus-ring-color'],
    'color.border.error': ['alias-state-error-primary']
  }
  const surfaces = {
    sidebar: 'specific-sidebar-fill', header: 'alias-bg-base', composer: 'specific-input-major', 'message.user': 'specific-bubble',
    'message.assistant': 'alias-bg-layer-1', codeBlock: 'alias-markdown-code-block', dialog: 'alias-bg-layer-2'
  }

  function color(raw) {
    if (raw === 'none') return 'transparent'
    if (!/^(?:#[0-9a-f]{3,8}|rgba?\([\d\s,.]+\))$/i.test(raw.trim()) || !CSS.supports('color', raw)) {
      throw new Error('Invalid skin color')
    }
    return raw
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
      if (tokens[key] != null) for (const name of variables) result['--dsw-' + name] = color(tokens[key])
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
    if (background) {
      add('body', 'isolation:isolate')
      add('#root,' + frame + ',' + parts.content + ',[data-phase]:has([data-conversation-content]),[data-composer-seat]',
        'background:transparent!important')
      add('[data-content-phase="active"] [data-composer-seat]', 'backdrop-filter:blur(14px);mask-image:linear-gradient(transparent,#000 32px)')
    }
    if (components.sidebar?.properties?.background || panelOpacity != null || tokens['material.fillOpacity'] != null) {
      add('[data-slot="sidebar"] > [class*="_root"]', 'background:transparent!important')
    }
    if (tokens['color.border.focus']) add('[data-composer-card]:focus-within', 'border-color:var(--dsw-alias-border-selected)')
    for (const [part, selector] of Object.entries(parts)) {
      const component = components[part]
      const base = component?.properties ?? {}
      const layerColor = (face, opacity) => {
        if (part === 'dialog') {
          // Opaque dialogs keep the foreground legible over the workspace and its text.
          return fill(face === 'transparent' ? 'var(--dsw-alias-bg-layer-2)' : face, 1)
        }
        return fill(face, opacity)
      }
      if (background && part === 'window') add('body', declarations(base))
      else {
        const variable = surfaces[part]
        let fallback = variable && 'var(--dsw-' + variable + ')'
        if (part === 'message.assistant') {
          fallback = tokens['color.surface.assistantMessage'] && color(tokens['color.surface.assistantMessage'])
        }
        const opacity = (variable && panelOpacity) ?? base.fillOpacity ?? (variable && tokens['material.fillOpacity'])
        const layer = base.background != null ? color(base.background) : fallback
        if (!component && opacity == null && part !== 'message.assistant') continue
        add(selector, declarations(base, layerColor(layer, opacity)))
      }
      for (const [state, pseudo] of Object.entries(states)) {
        const values = component?.states?.[state]
        if (!values) continue
        const face = values.background ?? base.background
        const opacity = (surfaces[part] && panelOpacity) ?? values.fillOpacity ?? base.fillOpacity
        const layer = face != null ? color(face) : surfaces[part] && 'var(--dsw-' + surfaces[part] + ')'
        add(selector + pseudo, declarations(values, (values.background != null || values.fillOpacity != null) && layerColor(layer, opacity)))
      }
    }
    return rules.join('\n')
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
      let image, video, song, volume = 0

      function playback() {
        if (!video) return
        const audible = volume > 0 && document.hasFocus() && !document.hidden && navigator.userActivation.hasBeenActive
        video.volume = volume
        video.muted = Boolean(song) || !audible
        if (song) {
          song.volume = volume
          song.muted = !audible
        }
        for (const item of [video, song]) {
          if (!item) continue
          if (document.hidden || (item === song && !audible)) item.pause()
          else if (item.paused) item.play().catch(error => {
            if (error.name !== 'AbortError') console.error('SkinManager media', error)
          })
        }
      }

      function clear() {
        for (const item of [video, song]) {
          if (!item) continue
          item.pause()
          item.removeAttribute('src')
          item.load()
        }
        layer.remove()
        layer.replaceChildren(overlay)
        image = video = song = undefined
      }

      function load(tag, file, signal) {
        const element = document.createElement(tag)
        element.dataset.file = file
        if (tag !== 'img') Object.assign(element, {
          muted: true, defaultMuted: true, loop: true, preload: 'auto', playsInline: true,
          disableRemotePlayback: true, disablePictureInPicture: true
        })
        const listeners = new AbortController()
        const options = { signal: listeners.signal }
        const loaded = new Promise((resolve, reject) => {
          element.addEventListener(tag === 'img' ? 'load' : tag === 'video' ? 'loadeddata' : 'loadedmetadata', resolve, options)
          element.addEventListener('error', () => reject(new Error('Failed to load ' + file)), options)
          signal.addEventListener('abort', () => reject(signal.reason), options)
        }).finally(() => listeners.abort())
        layer.insertBefore(element, overlay)
        element.src = '/skinmanager/media/' + file
        return { element, loaded }
      }

      async function show(background, level, signal) {
        if (!background) return clear()
        volume = level
        const file = background.image ?? undefined
        const track = background.audio ?? undefined
        if (image?.dataset.file !== file || song?.dataset.file !== track) {
          clear()
          const pending = []
          if (file) {
            const isVideo = /\.(mp4|webm)$/.test(file)
            const visual = load(isVideo ? 'video' : 'img', file, signal)
            image = visual.element
            pending.push(visual.loaded)
            if (isVideo) video = image
          }
          if (track) {
            const sound = load('audio', track, signal)
            song = sound.element
            pending.push(sound.loaded)
          }
          try {
            await Promise.all(pending)
          } catch (error) {
            clear()
            throw error
          }
        }
        layer.style.backgroundColor = background.color ? color(background.color) : 'var(--dsw-alias-bg-base)'
        if (image) Object.assign(image.style, {
          position: 'absolute', inset: '0', width: '100%', height: '100%',
          objectFit: background.fit ?? 'cover',
          objectPosition: (background.focusX ?? 0.5) * 100 + '% ' + (background.focusY ?? 0.5) * 100 + '%',
          opacity: background.opacity ?? 1
        })
        overlay.style.backgroundColor = background.overlayColor ? color(background.overlayColor) : 'transparent'
        overlay.style.opacity = background.overlayOpacity ?? 1
        if (!layer.isConnected) document.body.prepend(layer)
        playback()
      }

      return { show, clear, playback }
    }

    return {
      inject: ['slots', 'theme'],
      apply(ctx) {
        const style = document.createElement('style')
        style.dataset.plugin = id
        const media = mediaLayer()
        const events = new AbortController()
        const theme = ctx.theme
        let request, disposeOverrides, disposeTheme, original, forced
        let scene = 'conversation'
        let active = false, updating = false
        let nativeScheme = theme.getTheme().active.colorScheme

        function selectScheme(scheme) {
          if (scheme !== forced) {
            if (forced) {
              if (theme.getTheme().preference === id + '/' + forced) theme.setTheme(original)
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
          active = false
          style.remove()
          media.clear()
          disposeOverrides?.()
          disposeOverrides = undefined
          selectScheme(undefined)
        }

        async function render(skin, signal) {
          if (skin?.skinId == null) return reset()
          const appearance = skin.appearance === 'system' ? undefined : skin.appearance
          updating = true
          try {
            selectScheme(appearance)
            const { light, dark } = skin.styles
            const mode = appearance ?? nativeScheme
            const chosen = skin.styles[mode][scene]
            const css = stylesheet(chosen)
            const day = palette(light[scene].tokens), night = palette(dark[scene].tokens)
            const entries = {}
            for (const key of new Set([...Object.keys(day), ...Object.keys(night)])) {
              entries[key] = { light: day[key] ?? night[key], dark: night[key] ?? day[key] }
            }
            if (Object.keys(entries).length) disposeOverrides = theme.overrideTokens(id, entries)
            else {
              disposeOverrides?.()
              disposeOverrides = undefined
            }
            style.textContent = css
            if (css && !style.isConnected) document.head.append(style)
            if (!css) style.remove()
            active = true
          } finally {
            updating = false
          }
          await media.show(skin.styles[appearance ?? nativeScheme][scene].background, skin.volume, signal)
        }

        async function sync(signal) {
          let applied
          while (!signal.aborted) {
            try {
              const response = await fetch('/skinmanager/sync', {
                method: 'POST', cache: 'no-store', signal,
                headers: applied ? { 'X-SkinManager-Applied': applied } : {}
              })
              if (response.status === 204) continue
              if (!response.ok) throw new Error('SkinManager sync failed (' + response.status + ')')
              const skin = await response.json()
              signal.throwIfAborted()
              await render(skin, signal)
              applied = skin?.revision ?? 'empty'
            } catch (error) {
              if (signal.aborted) return
              console.error('SkinManager', error)
              reset()
              applied = undefined
              await new Promise(resolve => setTimeout(resolve, 3000))
            }
          }
        }

        function refresh() {
          request?.abort()
          request = new AbortController()
          void sync(request.signal)
        }

        function HeroFrame({ hero, children }) {
          React.useLayoutEffect(() => {
            if (!hero) return
            scene = 'home'
            if (active) refresh()
            return () => {
              scene = 'conversation'
              if (active) refresh()
            }
          }, [hero])
          return children
        }

        ctx.slots.inject('conversation.hero.frame', () => ctx.slots.register({
          name: 'conversation.hero.frame', id: 'ancimen-skinmanager'
        }, HeroFrame))
        ctx.on('theme/change', ({ active: next }) => {
          if (updating || !active || (forced ? next.id === id + '/' + forced : next.colorScheme === nativeScheme)) return
          nativeScheme = next.colorScheme
          refresh()
        })
        ctx.effect(() => {
          for (const name of ['focus', 'blur', 'click', 'keydown', 'visibilitychange']) {
            window.addEventListener(name, media.playback, { capture: true, signal: events.signal })
          }
          refresh()
          return () => {
            events.abort()
            request.abort()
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
        --dsw-alias-bg-layer-2: light-dark(#fff, #24262b);
        --dsw-specific-input-major: light-dark(#fff, #23252a);
        --dsw-specific-bubble: light-dark(#eef3fd, #293653);
        --dsw-alias-markdown-code-block: light-dark(#f6f7f9, #101114);
        --dsw-alias-label-primary: light-dark(#191c22, #ebedf2);
        --dsw-alias-label-secondary: light-dark(#636975, #aeb3bc);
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
      .sm_root { flex: 1; min-width: 0; padding: 8px 14px; border-radius: var(--dsw-radius-panel, 12px) }
      pre { margin: 14px 0; padding: 12px 15px 15px; white-space: pre-wrap; font: 15px/1.75 Consolas, monospace;
        background: var(--dsw-alias-markdown-code-block); border-radius: var(--dsw-radius-md, 10px) }
      code { font: inherit }
      code b { color: var(--dsw-alias-state-business-primary) }
      .code-title, .actions { display: flex; align-items: center; gap: 16px; color: var(--dsw-alias-label-secondary); font: 12px/1.5 "Segoe UI", sans-serif }
      .code-title { margin-bottom: 10px; padding-bottom: 9px; border-bottom: 1px solid var(--dsw-alias-border-l1) }
      .actions { margin-top: 14px; height: 20px }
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
              <button data-workspace-row>${icon('folder')}${workspace}${icon('down', 12)}</button>
              <button class="session" data-session-id="today" data-selected="true"><span>${title}</span><time>${t('刚刚', 'Now')}</time></button>
              <button class="session" data-session-id="yesterday"><span>${t('添加周视图', 'Add a week view')}</span><time>${t('昨天', '1d')}</time></button>`}
          </section>
          <button class="more">${icon('more')}${t('更多', 'More')}</button>
        </div>
      </aside>`
      const messages = `<div data-chat-flow>
        <div class="sm_userRow">
          <div class="sm_bubble" data-skin-part="message.user">${t('用 JavaScript 把任务按日期分组，同一天的任务保持原来的顺序。', 'Group tasks by date in JavaScript. Keep tasks on the same day in their original order.')}</div>
        </div>
        <div class="answer">${whale(26)}
          <article class="sm_root" data-skin-part="message.assistant">
            <div class="sm_body">
              ${t('如果每个任务都有 date 字段，可以用 Object.groupBy() 按日期分组。', 'If each task has a date field, use Object.groupBy() to group the tasks.')}
              <pre data-skin-part="codeBlock"><span class="code-title"><span>JavaScript</span><button>${icon('copy', 14)}${t('复制', 'Copy')}</button></span><code><b>const</b> byDate = Object.groupBy(tasks, task =&gt; task.date)
<b>const</b> monday = byDate['2026-05-11'] ?? []</code></pre>
              ${t('同一天的任务会按输入顺序排好。如果周一没有任务，monday 就是空数组。', 'The tasks for each day stay in their original order. If Monday has no tasks, monday is an empty array.')}
            </div>
            <div class="actions">${icon('copy')}${icon('like')}${icon('retry')}${icon('more')}</div>
          </article>
        </div>
      </div>`
      const phase = home ? 'hero' : 'active'
      return `<div class="sm_frame">
        ${sidebarVisible ? sidebar : ''}
        <main class="sm_centerCol" data-skin-part="content" data-phase="${phase}">
          <header data-skin-part="header">
            <span data-conversation-header-leading>${sidebarVisible ? '' : icon('split')}</span>
            ${home ? '' : `<button>${title}${icon('down', 13)}</button><span></span>${icon('more')}`}
          </header>
          <section data-conversation-content data-conversation-variant="main" data-content-phase="${phase}" data-skin-part="${home ? 'home' : 'conversation'}">
            ${home ? '' : messages}
            <div data-composer-seat>
              ${home ? `<h1 class="sm_headline" data-skin-part="home.hero">${whale(36)}${t('探索未至之境', 'Into the unknown')}<small>${t('预览版', 'Preview')}</small></h1>
                <div class="choices">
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
      overrides.textContent = style ? ':root{' + tokens.join(';') + '}\n' + stylesheet(style) : ''
    }
  }
})()
