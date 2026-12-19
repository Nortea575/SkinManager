(style) => {
  const { tokens: t = {}, components: parts = {}, panelOpacity, background } = style;
  const rules = [];
  const editor = ':is([data-testid="chat-input"],.ProseMirror[contenteditable="true"],div[role="textbox"][contenteditable="true"])';
  const mainBox = ':is(main,[role="main"])';
  const main = `${mainBox}:not(:has(${mainBox}))`;
  const sidebarBox = ':is(nav,aside,[data-testid="sidebar"])';
  const sidebar = `${sidebarBox}:has(a:is([href="/new"],[href^="/chat/"])):not(${sidebarBox} ${sidebarBox})`;
  const user = '[data-testid="user-message"]';
  const reply = ':is([data-testid="assistant-message"],.font-claude-response)';
  const surface = ':is([class*="bg-surface-"],[class*="bg-bg-"],[class*="bg-background"])';
  const inputBox = ':is(form,[data-testid="input-area"],div.rounded-2xl,div.rounded-3xl,[data-cds-part="composer-card"])';
  const input = `${inputBox}:has(${editor})`;
  const scope = 'body:has(> #sm-claude-wallpaper-v1)';
  const protectedArea = ':is(dialog,[role="dialog"],[role="alertdialog"],[role="menu"],[role="listbox"],[popover],a[href*="/upgrade"])';
  const live = selector => `${scope} :where(${selector}):not(${protectedArea},${protectedArea} *)`;
  const target = (part, selector) => `:is([data-sm="${part}"],${live(selector)})`;
  const states = {
    selected: ':is([aria-selected="true"],[aria-pressed="true"],[aria-checked="true"],[aria-current="page"],[data-active="true"])',
    hover: ':hover', focused: ':focus-within', pressed: ':active', disabled: ':is(:disabled,[aria-disabled="true"])'
  };
  function color(value) {
    if (value === 'none') return 'transparent';
    if (typeof value !== 'string' || !/^(?:#(?:[a-f\d]{3,4}|[a-f\d]{6}|[a-f\d]{8})|rgba?\([\d\s,.]+\))$/i.test(value.trim()))
      throw new Error('SkinManager: invalid color');
    return value.trim();
  }
  function number(value, min, max) {
    if (!Number.isFinite(value)) throw new Error('SkinManager: invalid number');
    return Math.min(max, Math.max(min, value));
  }
  function fill(raw, opacity) {
    const face = color(raw);
    return opacity == null || face === 'transparent' ? face : `rgb(from ${face} r g b / ${number(opacity, 0, 1)})`;
  }
  function add(selector, p, opacity) {
    const css = [];
    const put = (key, value) => css.push(`${key}:${value}!important`);
    if (p.background != null) put('background-color', fill(p.background, opacity ?? p.fillOpacity));
    if (p.color != null) put('color', color(p.color));
    if (p.radius != null) put('border-radius', `${number(p.radius, 0, 120)}px`);
    if (p.blur != null) put('backdrop-filter', `blur(${number(p.blur, 0, 60)}px)`);
    for (const side of ['', 'Top', 'Right', 'Bottom', 'Left']) {
      const key = `border${side}`;
      const prop = side ? `border-${side.toLowerCase()}` : 'border';
      if (p[key + 'Color'] != null) put(prop + '-color', color(p[key + 'Color']));
      if (p[key + 'Width'] != null) {
        put(prop + '-style', 'solid');
        put(prop + '-width', `${number(p[key + 'Width'], 0, 12)}px`);
      }
    }
    const shadow = p.shadow;
    if (shadow != null) put('box-shadow', shadow === 'none' ? 'none' :
      [shadow.x, shadow.y, shadow.blur, shadow.spread].map(n => number(n, -200, 200) + 'px').join(' ') + ' ' + fill(shadow.color, shadow.opacity));
    if (css.length) rules.push(`${selector}{${css.join(';')}}`);
  }
  function component(key, selector, defaults = {}, panel = false) {
    const component = parts[key];
    const base = { ...defaults, ...component?.properties };
    const opacity = panel ? panelOpacity : null;
    if (panel) base.fillOpacity ??= t['material.fillOpacity'];
    add(selector, base, opacity);
    for (const [state, suffix] of Object.entries(states)) {
      const patch = component?.states?.[state];
      if (!patch) continue;
      const paint = patch.background != null || patch.fillOpacity != null;
      add(selector + suffix, { background: paint ? base.background : null, fillOpacity: base.fillOpacity, ...patch }, opacity);
    }
  }

  const primary = parts.window?.properties?.color ?? t['color.text.primary'];
  const secondary = t['color.text.secondary'] ?? primary;
  const send = ':is([data-testid="send-button"],[data-testid="chat-input-send"],[type="submit"])';
  const tool = `:is(button,[role="button"],[role="radio"]):not(${send})`;
  const rail = `${sidebar} :is(button,[role="button"],[role="radio"],[role="heading"],h2,h3,a[href^="/"])`;
  const header = ':is(.dframe-header,#dframe-header-actions-slot,[data-testid="primary-pane"] > header,[data-testid="chat-header"])';
  const title = `${header} :is(button,[role="button"],[role="radio"],h1,h2,[role="heading"],[data-testid="chat-title"])`;
  const commands = [
    '菜单', '打开菜单', '隐藏侧边栏', '显示侧边栏', '展开侧边栏', '收起侧边栏', '返回', '后退', '前进', '使用无痕模式', '退出无痕模式',
    'Menu', 'Open menu', 'Hide sidebar', 'Show sidebar', 'Toggle sidebar', 'Open sidebar', 'Close sidebar',
    'Back', 'Go back', 'Forward', 'Go forward', 'Use incognito', 'Use incognito mode', 'Start incognito chat', 'Exit incognito mode'
  ].map(name => `[aria-label="${name}" i]`).join(',');
  const chrome = `:is(button,[role="button"]):is(${commands}):not(${user} *,${reply} *,pre *,code *)`;
  const switcher = '[role="radiogroup"]:is([aria-label="模式"],[aria-label="Mode" i],:has([aria-label="Code" i]))';
  const mode = `:is(${header},${sidebar},${input},${switcher}) :is([role="radio"],label:has(input[type="radio"]))`;
  const greeting = '[data-new-page-greeting-text]';
  const root = ':is([data-sm="root"],body:has(> #sm-claude-wallpaper-v1))';
  const windowColor = parts.window?.properties?.background ?? t['color.surface.window'];
  if (background) {
    const bg = background.color ?? windowColor;
    add('#sm-claude-wallpaper-v1', { background: bg });
    add('#sm-claude-wallpaper-v1 > div', { background: background.overlayColor });
  }
  add(root, { background: background ? null : windowColor });
  add('[data-sm="root"]', { color: primary });
  if (background || windowColor) {
    // Only clear structural wrappers, never arbitrary cards, buttons, popovers or dialogs.
    const wrappers = `${surface}:has(${mainBox},${sidebarBox} a[href="/new"],${editor}),${mainBox},${mainBox} ${surface}:has(${user},${reply})`;
    add(live(wrappers), { background: 'none' });
  }
  component('content', target('main', main), { color: primary });
  component('home', target('home', `${main}:not(:has(${user},${reply}))`));
  component('conversation', target('chat', `${main}:has(${user},${reply})`));
  component('home.hero', target('hero', `${main} :is(h1,[data-testid="greeting"])`), { color: primary });
  add(live(greeting), { color: parts['home.hero']?.properties?.color ?? primary });
  component('header', target('header', `:is([data-testid="primary-pane"] > header,[data-testid="chat-header"],${main} > header)`), { color: primary }, true);
  add(live(`${title},${chrome}`), { color: parts.header?.properties?.color ?? primary });
  component('sidebar', target('sidebar', sidebar), { background: t['color.surface.sidebar'], color: primary }, true);
  add(live(rail), { color: parts.sidebar?.properties?.color ?? primary });
  // Claude's inner sidebar boxes inherit or repaint the sidebar surface; keep a single translucent layer.
  add(live(`${sidebarBox} ${sidebarBox}`), { background: 'none' });
  component('projectList', target('navitem', `${sidebar} a[href^="/"]`));
  component('message.user', target('user', user), { background: t['color.surface.userMessage'], color: primary }, true);
  component('message.assistant', target('assistant', reply), { background: t['color.surface.assistantMessage'], color: primary }, true);
  component('codeBlock', target('code', `${reply} pre,${user} pre`), { background: t['color.surface.code'] }, true);
  const composer = target('composer', `${input}:not(:has(${inputBox} ${editor}))`);
  if (parts.composer?.properties?.background || t['color.surface.input']) {
    add(live(`${input}${surface}:has(${inputBox} ${editor}),${input} ${surface}:has(${editor})`), { background: 'none' });
  }
  add(composer + ':focus-within', { borderColor: t['color.border.focus'] });
  component('composer', composer, {
    background: t['color.surface.input'], color: primary, radius: t['radius.control'],
    borderColor: t['color.border.default'], blur: t['material.blur'], shadow: t['shadow.panel']
  }, true);
  component('composer.editor', target('editor', editor), { color: primary });
  component('composer.toolbar', target('toolbar', `${input} [role="toolbar"]`));
  component('button.primary', target('primary', 'button[data-testid="send-button"],button[data-testid="chat-input-send"]'), { background: t['color.accent'] });
  component('button.secondary', target('button', `${input} ${tool}`), { color: secondary });
  if (primary) {
    // Claude sets its own foreground on nested labels and icons. Keep their
    // parent control's active/hover/disabled paint, including SVG currentColor.
    const labels = `:is(${greeting},${rail},${title},${chrome},${mode},${input} ${tool}) :is(span,div,svg)`;
    rules.push(`${live(labels)}{color:inherit!important}`);
    // A separate light selection indicator can cover the radio's own fill.
    // Keep the selected label dark on both the indicator and the themed button.
    const shade = value => {
      if (!/^#[\da-f]{6}$/i.test(value)) return NaN;
      const rgb = parseInt(value.slice(1), 16);
      return (rgb >> 16) * .299 + (rgb >> 8 & 255) * .587 + (rgb & 255) * .114;
    };
    const selected = parts['button.secondary']?.states?.selected;
    const light = shade(primary) > 175 ? primary : selected?.background ?? t['color.surface.userMessage'];
    const dark = shade(primary) < 105 ? primary : t['color.surface.input'];
    const checked = ':is([aria-checked="true"],[data-checked=""],[data-checked="true"],[data-state="checked"],label:has(input[type="radio"]:checked))';
    add(live(mode), { color: primary });
    add(live(mode) + checked, { color: shade(dark) < 105 ? dark : '#182433', background: shade(light) > 175 ? light : '#ebf1fa' });
    add(live(`${mode}${checked} ${surface}`), { background: 'none' });
  }
  add(target('muted', `${sidebar} .text-secondary,${input} .text-secondary`), { color: t['color.text.secondary'] });
  add(target('link', `${reply} a[href]`), { color: t['color.text.link'] ?? t['color.accent'] });
  return rules.join('\n');
}
