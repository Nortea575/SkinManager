window.__ModuleLoader__.load({
  id: '@ancimen/skinmanager-harness',
  factory(require) {
    const React = require('react')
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
})
