(() => {
  const theme = __SM_THEME__;
  const root = document.getElementById('root');
  root.dataset.claudePreview = 'true';
  root.dataset.sm = 'root';
  root.dataset.skinPart = 'window';
  const layout = document.createElement('style');
  const overrides = document.createElement('style');
  layout.textContent = `
    :root {
      color-scheme: light;
      --paper: #faf9f5; --rail: #f5f4ef; --card: #fff; --ink: #24231f; --sub: #706f68;
      --line: #201e181c; --rim: #201e1845; --press: #201e1810; --selected: #201e181b; --bubble: #efece5;
      --warm: #cc6745; --serif: Georgia, 'Times New Roman', 'Songti SC', SimSun, serif;
    }
    :root[data-theme=dark] {
      color-scheme: dark;
      --paper: #262624; --rail: #1f1e1d; --card: #30302e; --ink: #f5f3ec; --sub: #b5b3aa;
      --line: #fffaf020; --rim: #fffaf042; --press: #fffaf013; --selected: #fffaf022; --bubble: #151514;
      --warm: #df8666;
    }
    * { box-sizing: border-box }
    body { margin: 0; overflow: hidden; color: var(--ink); background: var(--paper);
      font: 15px/1.5 'Segoe UI', 'Microsoft YaHei UI', sans-serif; }
    /* The host inserts its media and focus layers outside #root. */
    #root { position: relative; z-index: 1; display: flex; width: 100vw; height: 100vh; overflow: hidden }
    svg { flex: none; display: block; width: 18px; height: 18px }
    button { display: inline-flex; align-items: center; justify-content: center; gap: 7px; padding: 5px;
      background: none; border: 0; border-radius: 8px; font: inherit; color: inherit; white-space: nowrap }
    button:hover { background-color: var(--press) }
    .row { display: flex; align-items: center; gap: 8px }
    .grow { flex: 1; min-width: 0 }
    .cut { overflow: hidden; text-overflow: ellipsis; white-space: nowrap }
    .sub { color: var(--sub) }
    .small svg { width: 14px; height: 14px }
    .top { display: flex; align-items: center; height: 46px; padding: 0 13px; gap: 6px; flex: none }
    .switch { display: inline-flex; padding: 2px; border-radius: 10px; background: var(--press) }
    .switch span { display: inline-flex; align-items: center; justify-content: center; padding: 3px 8px; border-radius: 8px }
    .switch span:first-child { background: var(--card); color: var(--ink); box-shadow: 0 0 0 1px var(--line), 0 1px 2px #0001 }
    aside { display: flex; flex-direction: column; flex: 0 0 clamp(174px, 19.3vw, 260px); min-width: 0;
      background: var(--rail); border-right: 1px solid var(--line); backdrop-filter: blur(14px) }
    .rail-actions { justify-content: space-between; padding: 0 10px 0 18px }
    .rail-actions .sub { gap: 14px }
    .rail-scroll { flex: 1; overflow: hidden; padding: 5px 10px }
    aside button { justify-content: flex-start; width: 100%; padding: 6px 10px; gap: 10px; margin-bottom: 2px; min-height: 33px }
    aside button[aria-current=page] { background: var(--selected) }
    .recents { margin: 19px 10px 7px; gap: 4px; font-size: 14px }
    .recents svg:last-child { margin-left: auto }
    .dot { border: 1px solid currentColor; border-radius: 100%; width: 6px; height: 6px; opacity: .34; margin: 0 5px; flex: none }
    .account { padding: 12px 17px; border-top: 1px solid var(--line); flex: none }
    .avatar { display: grid; place-items: center; background: #7e65d9; color: white; border-radius: 50%; width: 25px; height: 25px; font-size: 13px }
    main { display: flex; flex-direction: column; position: relative; min-width: 0; flex: 1 }
    header .sys { gap: 27px; padding: 0 5px; margin-left: auto }
    .sys svg { width: 15px; height: 15px }
    .title { margin-left: 6px; font-weight: 500; min-width: 0 }
    .stage { flex: 1; min-height: 0; display: flex; flex-direction: column; align-items: center; padding: 0 22px }
    .home { justify-content: center; padding-bottom: min(4vh,32px) }
    .offer { position: absolute; top: 12%; border-radius: 8px; padding: 3px 9px; background: var(--rail); color: var(--sub) }
    .offer span { color: #4681ba; text-decoration: underline }
    h1 { display: flex; align-items: center; justify-content: center; gap: .24em; margin: 0 0 clamp(18px,4.7vh,45px);
      font: 600 clamp(26px,3.15vw,44px)/1.28 var(--serif); letter-spacing: -.035em; text-align: center }
    :lang(zh) h1 { font-family: 'SimSun', var(--serif); font-weight: bold; letter-spacing: 0 }
    .sun { color: var(--warm); width: .98em; height: .98em }
    .compose { width: min(100%,660px); padding: 14px 13px 10px; flex: none; border-radius: 17px;
      background: var(--card); box-shadow: 0 4px 17px #17130f0d; border: 1px solid var(--rim); backdrop-filter: blur(16px) }
    .editor { padding: 0 4px; font-size: 16px; min-height: clamp(36px,6vh,55px) }
    .toolbar { gap: 7px; flex-wrap: nowrap; font-size: 14px }
    .model { margin-left: auto; min-width: 0; gap: 6px; white-space: nowrap }
    .model svg { width: 13px; height: 13px }
    .send { width: 30px; height: 30px; color: white; background: var(--warm); flex: none; border-radius: 9px }
    .choices { justify-content: center; gap: 9px; margin-top: clamp(16px,4.6vh,40px); width: 100%; flex-wrap: wrap }
    .choices button { background: var(--press); padding: 4px 9px; font-size: 14px; gap: 5px }
    .choices button:hover { background: var(--selected) }
    .chat { padding-bottom: 18px; gap: 16px }
    .thread { width: min(100%,660px); flex: 1; min-height: 0; overflow: auto; scrollbar-width: thin; padding: 6vh 0 16px }
    .question { width: fit-content; max-width: 88%; margin: 0 0 27px auto; background: var(--bubble);
      padding: 11px 17px; border-radius: 17px; overflow-wrap: anywhere }
    article { padding: 8px 12px; font: 17px/1.75 var(--serif); border-radius: 12px }
    article p { margin: 0 }
    .sample { background: var(--rail); border: 1px solid var(--line); border-radius: 11px; overflow: hidden; margin: 15px 0 }
    .sample .row { justify-content: space-between; font: 13px 'Segoe UI', sans-serif; border-bottom: 1px solid var(--line); padding: 9px 15px }
    pre { margin: 0; padding: 15px; font: 14px/1.7 Consolas, monospace; white-space: pre-wrap; overflow-wrap: anywhere }
    .tools { padding: 2px 12px; gap: 13px; font-size: 24px }
    .tools svg:not(.sun) { width: 16px; height: 16px }
    .tools .sun { margin-right: auto }
    @media (max-width: 880px) {
      .rail-actions .sub, .toolbar .switch, .model .sub { display: none }
      .stage { padding-left: 14px; padding-right: 14px }
      .choices { gap: 6px }
    }
    @media (max-width: 660px) {
      aside { flex-basis: 52px }
      .rail-actions, .account, aside button { justify-content: center; padding-inline: 0 }
      .rail-actions > :not(:first-child), aside button span, .account > :not(.avatar), .recents, .history { display: none }
      .choices button:nth-child(n+4), .sys > :first-child { display: none }
      header .sys { gap: 14px }
      .editor { font-size: 14px }
      .toolbar { gap: 3px; font-size: 12px }
      .compose { padding: 10px }
    }
    @media (max-height: 540px) {
      .offer { display: none }
      .thread { padding-top: 2vh }
      .home { padding-bottom: 8px }
    }
    @media (max-height: 330px) { .choices { display: none } }
  `;
  document.head.append(layout, overrides);

  const paths = {
    menu: 'M3 6h18M3 12h13M3 18h8', split: 'M5 4h14q2 0 2 2v12q0 2-2 2H5q-2 0-2-2V6q0-2 2-2ZM10 4v16',
    back: 'm15 5-7 7 7 7', next: 'm9 5 7 7-7 7', down: 'm5 9 7 7 7-7', code: 'm6 7-5 5 5 5m12-10 5 5-5 5M14 4l-4 16',
    talk: 'M12 15a7 7 0 1 1 4-7M5 12l-2 4 5-1M20 18l2 3-5-1a6 6 0 1 1 3-2Z', add: 'M12 4v16M4 12h16',
    search: 'M17 10a7 7 0 1 1-14 0 7 7 0 0 1 14 0Zm-2 5 6 6', folder: 'M3 6q0-2 2-2h5l2 3h7q2 0 2 2v10H3ZM3 10h18',
    library: 'M3 4v16M8 4v16m4-15 5-1 4 15-5 1z', explore: 'm12 2 3 7 7 3-7 3-3 7-3-7-7-3 7-3Z',
    plug: 'm7 8 9 9-2 2a6.4 6.4 0 0 1-9-9Zm3 3 6-6m-2 10 6-6M5 19l-3 3', sort: 'M3 6h18M6 12h12M9 18h6',
    devices: 'M10 17H3V4h17v5M7 21h4m-2 0v-4m5-5h7v10h-7z', ghost: 'M4 20V11a8 8 0 1 1 16 0v9l-4-3-4 3-4-3ZM9 10v2m6-2v2',
    min: 'M5 12h14', max: 'M5 5h14v14H5z', close: 'm5 5 14 14M5 19 19 5', mic: 'M9 6a3 3 0 1 1 6 0v6a3 3 0 0 1-6 0ZM5 11a7 7 0 1 0 14 0m-7 7v4',
    wave: 'M3 11v2M8 6v12m5-15v18m5-13v8m4-6v4', up: 'M12 20V4m-7 7 7-7 7 7',
    pen: 'M4 15 17 2l5 5L9 20l-6 1Zm11-11 5 5M3 21l5-5', cap: 'm2 10 10-5 10 5-10 5Zm4 2v5l6 3 6-3v-5m4-2v6',
    coffee: 'M3 8h14v6q0 5-5 5H8q-5 0-5-5Zm14 1h2a3 3 0 0 1 0 6h-2M7 3v2m5-2v2', bulb: 'M9 17c0-3-4-4-4-8a7 7 0 1 1 14 0c0 4-4 5-4 8Zm1 4h4',
    copy: 'M9 8h11v13H9zM5 16H3V3h11v2', retry: 'M4 11a8 8 0 1 1 2 7M3 5v6h6', like: 'M3 10h4v10H3Zm4 0 5-8q3 0 1 7h6q3 0 2 4l-2 7H7'
  };
  const icon = key => `<svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><path d="${paths[key]}"/></svg>`;
  const sun = `<svg class="sun" viewBox="-20 -20 40 40" aria-hidden="true" stroke="currentColor" stroke-linecap="round" stroke-width="3.8">${[17,16,18,17,16,18,17,18,16,18,17,16,18].map((n,i) => `<path transform="rotate(${i*360/13})" d="M0 0L1 -${n}"/>`).join('')}</svg>`;

  function markup(home, sidebar, en) {
    const t = (zh, english) => en ? english : zh;
    const topic = t('计算一周的阅读时间', 'Weekly reading time');
    const nav = [ ['add', t('新建','New')], ['search',t('搜索','Search')], ['folder',t('项目','Projects')],
      ['library',t('您的资料库','Your library')], ['explore',t('探索','Explore')], ['plug',t('插件','Plugins')] ];
    const history = [topic,t('整理旅行手记','Travel journal'),t('春日摄影计划','Spring photo walk')];
    const rail = `<aside data-sm="sidebar" data-skin-part="sidebar">
      <div class="top rail-actions">${icon('menu')}${icon('split')}<div class="row sub">${icon('back')}${icon('next')}</div>
        <div class="switch"><span>${icon('talk')}</span><span>${icon('code')}</span></div></div>
      <div class="rail-scroll">
        ${nav.map(([key,label],i) => `<button data-sm="navitem" ${home && i === 0 ? 'aria-current="page"' : ''}>${icon(key)}<span class="cut">${label}</span></button>`).join('')}
        <div class="history" data-skin-part="projectList">
          <div class="row recents small">${t('对话和任务','Chats and tasks')}${icon('down')}${icon('sort')}</div>
          ${history.map((label,i) => `<button data-sm="navitem" ${!home && i === 0 ? 'aria-current="page"' : ''}><i class="dot"></i><span class="cut">${label}</span></button>`).join('')}
          <button class="sub" data-sm="muted">${t('查看全部','View all')}</button>
        </div>
      </div>
      <div class="row account"><div class="avatar">A</div><span class="grow cut">Alex <span class="sub">· Free</span></span>${icon('devices')}</div>
    </aside>`;
    const composer = `<div class="compose" data-sm="composer" data-skin-part="composer">
      <div class="editor sub" data-sm="editor" data-skin-part="composer.editor">${home ? t('今天有什么可以帮您？','How can I help you today?') : t('回复 Claude…','Reply to Claude…')}</div>
      <div class="row toolbar" data-sm="toolbar" data-skin-part="composer.toolbar">
        ${icon('add')}${home ? `<div class="switch"><span>${t('对话','Chat')}</span><span>Cowork</span></div>` : ''}
        <div class="row model"><span class="cut">Sonnet 5.5</span><span class="sub" data-sm="muted">${t('中等','Medium')}</span>${icon('down')}</div>
        ${icon('mic')}${home ? icon('wave') : `<button class="send" data-sm="primary" data-skin-part="button.primary" aria-label="${t('发送','Send')}">${icon('up')}</button>`}
      </div>
    </div>`;
    const choices = [['pen',t('写写','Write')],['cap',t('学习','Learn')],['code',t('编程','Code')],['coffee',t('日常生活','Life')],['bulb',t('Claude 推荐','From Claude')]];
    const welcome = `<section class="stage home" data-sm="home" data-skin-part="home">
      <div class="offer">${t('Free 套餐','Free plan')} · <span>${t('升级','Upgrade')}</span></div>
      <h1 data-sm="hero" data-skin-part="home.hero">${sun}${t('来动动脑筋','Let’s brainstorm')}</h1>
      ${composer}
      <div class="row choices">${choices.map(([key,label]) => `<button data-sm="button" data-skin-part="button.secondary">${icon(key)}${label}</button>`).join('')}</div>
    </section>`;
    const thread = `<section class="stage chat" data-sm="chat" data-skin-part="conversation">
      <div class="thread">
        <div class="question" data-sm="user" data-skin-part="message.user">${t('用 Python 算一下这周每天平均读了多少分钟。','Use Python to find my average reading time per day this week.')}</div>
        <article data-sm="assistant" data-skin-part="message.assistant">
          <p>${t('把每天的阅读时长相加，再除以记录的天数。没有阅读的那天也算一天，记作 0 分钟。','Add the daily reading times and divide by the number of days. Count days without reading as zero minutes.')}</p>
          <div class="sample" data-sm="code" data-skin-part="codeBlock">
            <div class="row small"><span>Python</span>${icon('copy')}</div>
            <pre>minutes = [20, 35, 0, 45, 25, 40, 45]\nprint(sum(minutes) / len(minutes))</pre>
          </div>
          <p>${t('这周一共读了 210 分钟，平均每天 <strong>30 分钟</strong>。','That’s 210 minutes this week, or <strong>30 minutes a day</strong>.')}</p>
        </article>
        <div class="tools row sub" data-sm="muted">${sun}${icon('copy')}${icon('like')}${icon('retry')}</div>
      </div>
      ${composer}
    </section>`;
    return `${sidebar ? rail : ''}<main data-sm="main" data-skin-part="content">
      <header class="top" data-sm="header" data-skin-part="header">
        ${sidebar ? '' : icon('menu') + icon('split')}
        ${home ? '' : `<div class="title row small"><span class="cut">${topic}</span>${icon('down')}</div>`}
        <div class="row sys">${icon('ghost')}${icon('min')}${icon('max')}${icon('close')}</div>
      </header>
      ${home ? welcome : thread}
    </main>`;
  }

  let current;
  window.__SKIN_MANAGER_PREVIEW__.render = ({scene, appearance, sidebarVisible, language, style}) => {
    const page = [scene, sidebarVisible, language].join('/');
    document.documentElement.lang = language;
    document.documentElement.dataset.theme = appearance;
    if (page !== current) {
      root.dataset.scene = scene;
      root.innerHTML = markup(scene === 'home', sidebarVisible, language === 'en');
      current = page;
    }
    overrides.textContent = style ? theme(style) : '';
  };
})();
