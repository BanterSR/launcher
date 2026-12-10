'use strict';
// Momoko launcher UI. The host posts one "state" message with the whole view
// model; this file renders it and sends user actions back. Dialog and sheet
// visibility is local UI state. Developer panels live in dev/ and are only
// shipped and loaded in the developer build.
(() => {
  const host = window.chrome && window.chrome.webview;
  const send = (type, data) => { if (host) host.postMessage(Object.assign({ type }, data || {})); };

  const SPARK = 'M12 2C12.8 8 16 11.2 22 12C16 12.8 12.8 16 12 22C11.2 16 8 12.8 2 12C8 11.2 11.2 8 12 2Z';
  const GEAR = 'M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06A1.65 1.65 0 0 0 4.68 15a1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06A1.65 1.65 0 0 0 9 4.68a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06A1.65 1.65 0 0 0 19.4 9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z';
  const icons = {
    gear: `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="12" cy="12" r="3"/><path d="${GEAR}"/></svg>`,
    play: '<svg viewBox="0 0 24 24" fill="currentColor" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round" aria-hidden="true"><path d="M7 5v14l11-7z"/></svg>',
    close: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18"/></svg>',
    shield: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 3l7 3v5c0 4.5-3 8.3-7 9.5C8 19.3 5 15.5 5 11V6z"/><path d="M9 11.5l2 2 4-4"/></svg>',
    refresh: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M20 11a8 8 0 1 0-2.3 5.7"/><path d="M20 4v7h-7"/></svg>',
    folder: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/></svg>',
    download: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 4v11"/><path d="M7 10l5 5 5-5"/><path d="M5 20h14"/></svg>'
  };

  const esc = (value) => String(value ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const attr = (name, on) => (on ? ` ${name}` : '');

  // Developer build hooks (dev/dev.js). Each list holds functions returning HTML.
  const ext = { stage: [], panel: [], general: [], game: [], login: [], mounted: [], messages: [], actions: {}, changes: {}, submits: {}, wide: false, badge: '', foot: '' };

  let state = null;
  const ui = { settings: null, dialog: null, pending: null, view: '', licenses: null };
  const $ = (id) => document.getElementById(id);

  // ---------- theme ----------
  const media = matchMedia('(prefers-color-scheme: dark)');
  const initialTheme = new URLSearchParams(location.search).get('theme');
  document.documentElement.dataset.theme = initialTheme === 'light' ? 'light' : 'dark';
  function applyTheme() {
    if (!state) return;
    const dark = state.theme === 'dark' || (state.theme === 'system' && media.matches);
    document.documentElement.dataset.theme = dark ? 'dark' : 'light';
  }
  media.addEventListener('change', () => {
    applyTheme();
    send('theme.system', { dark: media.matches });
  });

  // ---------- DOM patching ----------
  // Replaces a region only when its markup changed and keeps what the user is
  // typing: inputs marked data-keep and the focused input survive a re-render.
  // Scroll containers marked data-scroll="<key>" keep their position when
  // the same key is rendered again.
  function patch(el, html) {
    if (el._html === html) return false;
    const keep = [];
    let focus = null;
    el.querySelectorAll('input[id]').forEach((input) => {
      const focused = document.activeElement === input;
      if (input.type !== 'checkbox' && (input.hasAttribute('data-keep') || focused)) keep.push([input.id, input.value]);
      if (focused) focus = [input.id, input.selectionStart, input.selectionEnd];
    });
    const scrolls = [...el.querySelectorAll('[data-scroll]')].map((node) => [node.dataset.scroll, node.scrollTop]);
    el.innerHTML = html;
    el._html = html;
    for (const [key, top] of scrolls) {
      const node = el.querySelector(`[data-scroll="${CSS.escape(key)}"]`);
      if (node) node.scrollTop = top;
    }
    for (const [id, value] of keep) {
      const input = el.querySelector('#' + CSS.escape(id));
      if (input) input.value = value;
    }
    if (focus) {
      const input = el.querySelector('#' + CSS.escape(focus[0]));
      if (input && !input.disabled) {
        input.focus();
        try { input.setSelectionRange(focus[1], focus[2]); } catch { /* not a text input */ }
      }
    }
    return true;
  }

  // ---------- helpers ----------
  const current = () => {
    const list = state.servers || [];
    return list.find((server) => server.id === state.selected) || list[0] || null;
  };
  const serverState = (server) => {
    switch (server.state) {
      case 'running': return ['ok', server.online >= 0 ? `运行中 · 在线 ${server.online}` : '运行中'];
      case 'maintenance': return ['warn', '维护中'];
      case 'starting': return ['warn', '启动中'];
      case 'stopping': return ['warn', '停止中'];
      case 'stopped': return ['bad', '已停止'];
      case 'unreachable': return ['bad', '无法连接'];
      default: return ['', '状态未知'];
    }
  };
  // Why the passport cannot use a server (access other than ok); a banned passport sees until when and why.
  const accessText = (server) => server.access === 'banned' ? server.ban : ({
    no_access: '这台服务器要接受邀请才能玩。在通行证网页输入邀请码后回来刷新。'
  }[server.access] || '这台服务器暂时无法启动，请稍后再试。');
  const accessTitle = (access) => ({ no_access: '要接受邀请才能玩', banned: '你被禁止使用这台服务器' }[access] || '暂时无法启动');
  const avatar = (account, large) => {
    const cls = large ? 'avatar large' : 'avatar';
    if (account && account.avatar) return `<span class="${cls}"><img src="${esc(account.avatar)}" alt=""></span>`;
    return `<span class="${cls}">${esc(account ? account.initial : '')}</span>`;
  };
  const sw = (id, checked, disabled, data) =>
    `<span class="switch"><input id="${id}" type="checkbox" role="switch"${attr('checked', checked)}${attr('disabled', disabled)} ${data}><span class="track" aria-hidden="true"></span></span>`;
  const section = (title, body, dev) => `<section class="section"><h3${dev ? ' class="dev"' : ''}>${esc(title)}</h3>${body}</section>`;
  const divider = '<span class="divider" aria-hidden="true"></span>';
  // A newer launcher release on GitHub (user build only), or null.
  const newer = () => (state.update && state.update.latest ? state.update : null);

  // ---------- passport screens ----------
  function passportBackdrop() {
    return `<div class="backdrop-dots" aria-hidden="true">
      <svg class="spark-big" viewBox="0 0 24 24"><path d="${SPARK}"/></svg>
      <svg class="spark-line" viewBox="0 0 24 24"><path d="${SPARK}"/></svg></div>`;
  }

  // The Momoko logo, the same image as the application icon.
  const logo = '<img src="logo.png" alt="">';

  function passportCard() {
    const update = newer();
    const head = `<span class="logo" aria-hidden="true">${logo}</span><h1 class="brand">MOMOKO</h1><p class="brand-sub">游戏启动器</p>${update
      ? `<div class="links"><button type="button" class="link update-link" data-action="ui.update">发现新版本 ${esc(update.latest)}，立即更新</button></div>` : ''}`;
    const login = state.login || {};
    const busy = !!login.busy;
    const error = `<p class="form-error" role="alert">${esc(login.error || '')}</p>`;
    if (state.phase === 'starting') {
      return `<div class="passport">${head}<div class="status-line"><span class="spinner" aria-hidden="true"></span>正在连接 Momoko 通行证…</div></div>`;
    }
    if (state.phase === 'offline') {
      const who = state.account ? `<p class="form-hint">当前通行证：${esc(state.account.name)}</p>` : '';
      return `<div class="passport">${head}
        <p class="notice">${esc(state.notice || '无法连接 Momoko 通行证。')}</p>
        <div class="form">${who}<button type="button" class="primary" data-send="auth.retry">${icons.refresh}重试</button></div>
        <div class="links"><button type="button" class="link" data-action="ui.logout">退出登录</button></div></div>`;
    }
    if (login.code) {
      return `<div class="passport">${head}
        <p class="form-hint auth-hint">已在浏览器中打开 Momoko 通行证。登录后核对下面的验证码，与浏览器中一致时点击「授权」。</p>
        <div class="auth-code" aria-label="验证码">${esc(login.code)}</div>
        <div class="status-line"><span class="spinner" aria-hidden="true"></span>等待浏览器授权…</div>
        <div class="form"><button type="button" class="btn" data-send="auth.reopen">重新打开浏览器</button></div>
        <div class="links"><button type="button" class="link" data-send="auth.cancel">取消</button></div></div>`;
    }
    return `<div class="passport">${head}
      <div class="form">
        <p class="form-hint">在浏览器中登录 Momoko 通行证，并授权这台电脑。</p>
        <button type="button" class="primary" data-send="auth.start"${attr('disabled', busy)}>${busy ? '<span class="spinner" aria-hidden="true"></span>正在打开浏览器' : `${icons.shield}登录通行证`}</button>
        ${error}
      </div>
      <div class="links"><button type="button" class="link" data-send="open.register">注册通行证</button><span aria-hidden="true">·</span><button type="button" class="link" data-send="open.forgot">忘记密码</button></div>
      ${ext.login.map((fn) => fn(state)).join('')}</div>`;
  }

  // ---------- game page ----------
  // Game page background uploaded for the server in Momoko: an image or a
  // looping muted video, shown from the launcher's cache.
  function artView(server) {
    let media = '';
    if (server && server.background) {
      media = server.backgroundVideo
        ? `<video src="${esc(server.background)}" autoplay muted loop playsinline></video>`
        : `<img src="${esc(server.background)}" alt="">`;
    }
    return `<div class="art" aria-hidden="true">${media}<div class="scrim-b"></div><div class="scrim-l"></div></div>`;
  }

  // A server is always named with its game: "game (server)".
  const fullName = (server) => `${server.title} (${server.name})`;

  // Icon uploaded for the server in Momoko (the only source, same as the admin
  // and the passport); without one an empty tile.
  const gameIcon = (item) => (item.icon ? `<img src="${esc(item.icon)}" alt="">` : '<span class="blank"></span>');

  function railView(server) {
    // The selected server: an accent bar beside its icon (no frame on the icon).
    const games = (state.servers || []).map((item) => {
      const selected = server && item.id === server.id;
      return `<div class="slot${selected ? ' current' : ''}"><button type="button" class="game" data-send="server.select" data-id="${esc(item.id)}"
        data-tip="${esc(fullName(item))}" aria-label="${esc(fullName(item))}"${selected ? ' aria-current="page"' : ''}>
        ${gameIcon(item)}</button><span class="caption" aria-hidden="true">${esc(item.name)}</span></div>`;
    }).join('');
    return `<nav class="rail" aria-label="游戏">
      <span class="mark" aria-hidden="true">${logo}</span><span class="sep" aria-hidden="true"></span>
      <div class="games">${games}</div>
      <div class="fill"></div>${newer()
        ? `<button type="button" class="icon update" data-action="ui.update" data-tip="发现新版本 ${esc(newer().latest)}" data-tip-sub="点击更新启动器" aria-label="更新启动器">${icons.download}</button>` : ''}
      <button type="button" class="icon" data-send="server.refresh" data-tip="刷新服务器列表" aria-label="刷新服务器列表">${icons.refresh}</button>
      <button type="button" class="icon" data-action="ui.settings" data-tab="general" data-tip="设置" aria-label="设置">${icons.gear}</button>
      <button type="button" class="avatar-button" data-action="ui.account" data-tip="${esc(state.account ? state.account.name : '')}" data-tip-sub="Momoko 通行证" aria-label="通行证账号">${avatar(state.account)}</button>
    </nav>`;
  }

  function mainView(server) {
    if (!server) {
      return `<div class="heading"><span class="wordmark">MOMOKO</span><h1>还没有可启动的游戏</h1></div>
        <div class="actions"><div class="card row"><span class="beacon warn" aria-hidden="true"></span><span class="stack">
          <span class="title">通行证下没有可启动的服务器</span>
          <span class="body">公开的服务器和你拿到邀请的服务器会出现在左侧。有邀请码的话，在通行证网页里输入。</span></span></div>
          <div class="cta-row"><button type="button" class="btn" data-send="open.invite">输入邀请码</button><button type="button" class="btn accent" data-send="server.refresh">刷新</button></div></div>`;
    }
    const [tone, label] = serverState(server);
    // Several servers can run the same game: the heading always names the server.
    const heading = `<div class="heading"><h1>${esc(fullName(server))}</h1>
      <span class="server"><span class="dot ${tone}" aria-hidden="true"></span>${esc(label)}</span></div>`;
    const status = server.status;
    const player = server.player;
    const hook = server.hook || {};
    // What the game's Hook package (game.json) describes; null until it is ready.
    const setup = server.setup;
    // Developer build: the test password login reaches the SDK (or the game's own SDK panel) without the passport.
    const devPassword = !!(server.developer && server.developer.loginMethod === 'password');
    const canLaunch = server.access === 'ok' || devPassword;
    const cleans = !!(setup && setup.cleansGameFolder);
    let card = '';
    if (status === 'running') {
      // 游戏内通行证登录经启动器完成，游戏运行期间启动器需要保持运行。
      const passport = setup && setup.login === 'gamePassport'
        ? '在游戏的登录界面登录，在浏览器中授权后回到游戏即可进入。' : '';
      // Only a game that puts files into its folder has anything to clean up after exit.
      const exit = cleans
        ? '退出游戏后会自动清理本次登录留下的文件，存档和资源缓存不受影响。这时退出启动器会先最小化，清理完成后自动退出。'
        : '游戏运行期间退出启动器会先最小化，游戏退出后自动退出。';
      card = `<div class="card row" role="status"><span class="beacon" aria-hidden="true"></span><span class="stack"><span class="title">游戏运行中</span>
        <span class="body">${passport}${exit}</span></span></div>`;
    } else if (status === 'cleaning') {
      card = `<div class="card row" role="status"><span class="beacon warn" aria-hidden="true"></span><span class="stack"><span class="title">${cleans ? '正在清理' : '正在结束'}</span>
        <span class="body">${cleans ? '游戏已退出，正在删除本次登录留下的文件。' : '游戏已退出，正在结束本次启动。'}</span></span></div>`;
    } else if (status === 'busy') {
      card = `<div class="card row" role="status"><span class="beacon warn" aria-hidden="true"></span><span class="stack"><span class="title">另一台服务器正在运行</span>
        <span class="body">同一个游戏一次只能运行一份，请先退出正在运行的游戏。</span></span></div>`;
    } else if (!canLaunch) {
      const buttons = server.access === 'no_access'
        ? '<div class="buttons"><button type="button" class="btn accent" data-send="open.invite">输入邀请码</button></div>' : '';
      card = `<div class="card"><span class="stack"><span class="title">${accessTitle(server.access)}</span>
        <span class="body">${esc(accessText(server))}</span></span>${buttons}</div>`;
    } else if (hook.state === 'loading') {
      card = '<div class="card row" role="status"><span class="spinner" aria-hidden="true"></span><span class="stack"><span class="title">正在准备</span><span class="body">正在准备这个游戏的启动组件…</span></span></div>';
    } else if (hook.state !== 'ready') {
      let buttons = '';
      if (hook.state === 'failed') buttons = `<div class="buttons"><button type="button" class="btn accent" data-send="hook.retry" data-game="${esc(server.game)}">重试</button></div>`;
      const title = { unsupported: '暂不支持', locked: '要接受邀请才能玩' }[hook.state] || '无法准备启动';
      card = `<div class="card"><span class="stack"><span class="title">${title}</span><span class="body">${esc(hook.message || '')}</span></span>${buttons}</div>`;
    } else if (!setup.executable.valid) {
      card = `<div class="card row"><span class="beacon warn" aria-hidden="true"></span><span class="stack"><span class="title">没有找到游戏程序</span>
        <span class="body">请选择 ${esc(setup.executable.name)} 的位置。</span></span></div>`;
    } else if (!player && !devPassword) {
      card = `<div class="card row"><span class="beacon" aria-hidden="true"></span><span class="stack"><span class="title">第一次进入这台服务器</span>
        <span class="body">开始游戏时会自动为你的通行证建好游戏账号。</span></span></div>`;
    }
    const pill = player && (status === 'idle' || status === 'launching')
      ? `<button type="button" class="pill" data-action="ui.player" data-id="${esc(server.id)}" aria-label="游戏账号信息"><span class="dot ok" aria-hidden="true"></span><span>玩家 ${esc(player.displayId || player.id)}${player.nickname ? ' · ' + esc(player.nickname) : ''}</span></button>` : '';
    let cta;
    if (status === 'launching') cta = '<button type="button" class="cta quiet" disabled><span class="spinner" aria-hidden="true"></span>正在启动</button>';
    else if (status === 'running') cta = '<button type="button" class="cta quiet" disabled>运行中</button>';
    else if (status === 'cleaning') cta = '<button type="button" class="cta quiet" disabled><span class="spinner" aria-hidden="true"></span>正在清理</button>';
    else if (status === 'busy') cta = '<button type="button" class="cta quiet small-text" disabled>运行中</button>';
    else if (!canLaunch || hook.state !== 'ready') cta = `<button type="button" class="cta quiet" disabled>${icons.play}开始游戏</button>`;
    else if (!setup.executable.valid) cta = `<button type="button" class="cta small-text" data-send="game.browse" data-game="${esc(server.game)}">${icons.folder}选择游戏程序</button>`;
    else cta = `<button type="button" class="cta" data-send="server.launch" data-id="${esc(server.id)}">${icons.play}开始游戏</button>`;
    const extra = ext.stage.map((fn) => fn(server, state)).join('');
    const panel = ext.panel.map((fn) => fn(server, state)).join('');
    return `${heading}${extra}<div class="actions">${panel}${card}${pill}<div class="cta-row">${cta}
      <button type="button" class="round" data-action="ui.settings" data-tab="game" aria-label="游戏设置">${icons.gear}</button></div></div>`;
  }

  // ---------- settings ----------
  function generalSections() {
    const themes = [['system', '跟随系统'], ['light', '浅色'], ['dark', '深色']].map(([key, label]) =>
      `<button type="button" aria-pressed="${state.theme === key}" data-send="theme.set" data-value="${key}">${label}</button>`).join('');
    const account = state.account;
    const closeAction = (state.window && state.window.closeAction) || 'ask';
    const closes = [['ask', '每次询问'], ['tray', '最小化到托盘'], ['exit', '退出启动器']].map(([key, label]) =>
      `<button type="button" aria-pressed="${closeAction === key}" data-send="close.set" data-value="${key}">${label}</button>`).join('');
    const list = [
      section('外观', `<div class="group"><div class="item"><span class="label"><span>主题</span></span><div class="seg" role="group" aria-label="主题">${themes}</div></div></div>`),
      section('窗口', `<div class="group"><div class="item"><span class="label"><span>关闭窗口时</span><small>托盘图标在任务栏通知区域，点击可重新打开启动器</small></span>
          <div class="seg" role="group" aria-label="关闭窗口时">${closes}</div></div></div>`),
      section('通行证', `<div class="group"><div class="item">${avatar(account, true)}<span class="label"><span>${esc(account ? account.name : '')}</span>
          <small>${esc(account && account.username !== account.name ? account.username + ' · ' : '')}Momoko 通行证 · 所有游戏共用</small></span>
          <button type="button" class="btn" data-send="open.account">管理</button></div>
          <span class="divider" aria-hidden="true"></span><button type="button" class="item danger" data-action="ui.logout">退出登录</button></div>`),
      section('帮助', `<div class="group"><div class="item"><span class="label"><span>日志目录</span><small>遇到问题时，把 launcher.log 发给服务器维护者</small></span>
          <button type="button" class="btn" data-send="open.logs">打开</button></div>
          <span class="divider" aria-hidden="true"></span>
          <div class="item"><span class="label"><span>开源许可</span><small>启动器使用的第三方组件及其许可</small></span>
          <button type="button" class="btn" data-action="ui.licenses">查看</button></div></div>`),
      section('关于', aboutGroup())
    ];
    return list.concat(ext.general.map((fn) => fn(state)));
  }

  function aboutGroup() {
    const update = state.update || {};
    let detail;
    let button = '';
    if (!update.enabled) {
      detail = state.edition === 'dev' ? '开发版不检查更新' : '本地构建，不检查更新';
    } else if (update.checking) {
      detail = '正在检查更新…';
    } else if (update.latest) {
      detail = update.installing ? `正在更新到 ${update.latest}…` : `发现新版本 ${update.latest}`;
      button = '<button type="button" class="btn accent" data-action="ui.update">更新</button>';
    } else {
      detail = update.error ? `检查更新失败：${update.error}` : '已是最新版本';
      button = '<button type="button" class="btn" data-send="update.check">检查更新</button>';
    }
    return `<div class="group"><div class="item"><span class="label"><span>Momoko 启动器 ${esc(update.version || '')}</span>
      <small>${esc(detail)}</small></span>${button}</div></div>`;
  }

  // One row of a game setting from the Hook package's game.json.
  function settingRow(server, item, running) {
    const id = `set-${esc(server.game)}-${esc(item.id)}`;
    const data = `data-game="${esc(server.game)}" data-item="${esc(item.id)}"`;
    if (item.type === 'toggle') {
      // A toggle that needs an import first can still be turned off.
      const blocked = !!item.disabled && item.value !== true;
      const hint = blocked ? item.disabled : item.hint;
      return `<label class="item" for="${id}"><span class="label"><span>${esc(item.label)}</span>${hint ? `<small>${esc(hint)}</small>` : ''}</span>
        ${sw(id, item.value === true, running || blocked, `data-change="game.setting" ${data}`)}</label>`;
    }
    if (item.type === 'text') {
      return `<div class="item input-row"><label for="${id}">${esc(item.label)}</label>
        <input id="${id}" class="field" spellcheck="false" value="${esc(item.value)}"${attr('disabled', running)} data-change="game.setting" data-key="value" ${data}></div>`;
    }
    const hint = item.hint ? `<small>${esc(item.hint)}</small>` : '';
    // A folder or file is chosen with the system dialog (game.pick); clearing sends an empty value.
    if (item.type === 'folder' || item.type === 'file') {
      const path = item.value || '';
      const shown = path ? `<small class="mono" title="${esc(path)}">${esc(path)}</small>` : '<small>未选择</small>';
      const missing = item.missing ? `<small class="bad">${item.type === 'folder' ? '这个文件夹' : '这个文件'}已经不在了，请重新选择。</small>` : '';
      const clear = path ? `<button type="button" class="btn" data-send="game.setting" data-value="" ${data}${attr('disabled', running)}>清除</button>` : '';
      return `<div class="item"><span class="label"><span>${esc(item.label)}</span>${hint}${shown}${missing}</span>${clear}
        <button type="button" class="btn" data-send="game.pick" ${data}${attr('disabled', running)}>${path ? '更改' : '选择'}</button></div>`;
    }
    if (item.type === 'select') {
      const options = (item.options || []).map((option) =>
        `<option value="${esc(option.value)}"${attr('selected', option.value === item.value)}>${esc(option.label)}</option>`).join('');
      return `<div class="item"><label class="label" for="${id}"><span>${esc(item.label)}</span>${hint}</label>
        <select id="${id}" class="field choice"${attr('disabled', running)} data-change="game.setting" data-key="value" ${data}>${options}</select></div>`;
    }
    if (item.type === 'number') {
      return `<div class="item"><label class="label" for="${id}"><span>${esc(item.label)}</span>${hint}</label>
        <input id="${id}" class="field number" type="number" min="${esc(item.min)}" max="${esc(item.max)}" step="${esc(item.step)}" value="${esc(item.value)}"${attr('disabled', running)} data-change="game.setting" data-key="value" ${data}></div>`;
    }
    if (item.type === 'import') {
      return `<div class="item"><span class="label"><span>${esc(item.label)}</span>${hint}</span>
        <button type="button" class="btn" data-send="game.import" ${data}${attr('disabled', running)}>${esc(item.button)}</button></div>`;
    }
    // A control from a newer launcher: the host only sends its label and why it cannot be set here.
    return `<div class="item"><span class="label"><span>${esc(item.label)}</span>${hint}</span></div>`;
  }

  function gameSections(server) {
    const setup = server.setup;
    if (!setup) {
      const hook = server.hook || {};
      const text = hook.state === 'loading' ? '正在准备这个游戏的启动组件…' : (hook.message || '这个游戏暂时不能设置。');
      return [section('游戏', `<div class="group"><div class="item"><span class="label"><span>${esc(text)}</span></span></div></div>`)]
        .concat(ext.game.map((fn) => fn(server, state)));
    }
    const exe = setup.executable;
    const running = server.status !== 'idle';
    const list = [
      section('游戏', `<div class="group"><div class="item"><span class="label"><span>游戏程序</span>
          <small class="mono" title="${esc(exe.path)}">${esc(exe.path)}</small>${exe.valid ? '' : `<small class="bad">找不到有效的 ${esc(exe.name)}，请重新选择。</small>`}</span>
          <button type="button" class="btn" data-send="game.browse" data-game="${esc(server.game)}">更改</button></div></div>`)
    ];
    // Items grouped by section, in the order game.json lists them; a section of developer items only is marked.
    const groups = new Map();
    for (const item of setup.settings) {
      if (!groups.has(item.section)) groups.set(item.section, []);
      groups.get(item.section).push(item);
    }
    for (const [title, items] of groups) {
      list.push(section(title, `<div class="group">${items.map((item) => settingRow(server, item, running)).join(divider)}</div>`,
        items.every((item) => item.developer)));
    }
    return list.concat(ext.game.map((fn) => fn(server, state)));
  }

  // Every game in the rail gets a tab, once (rail order): settings belong to the game, not to one of its servers.
  // The selected server stands for its game so its developer panels show; other games use their first server.
  function settingsGames(server) {
    const list = [];
    for (const item of state.servers || []) {
      if (!list.some((entry) => entry.game === item.game)) list.push(server && server.game === item.game ? server : item);
    }
    return list;
  }

  function settingsView(server) {
    const games = settingsGames(server);
    const game = games.find((item) => ui.settings === 'game:' + item.game) || null;
    const tab = game ? ui.settings : 'general';
    const tabs = [`<button type="button" role="tab" aria-selected="${tab === 'general'}" data-action="ui.settings" data-tab="general">通用</button>`]
      .concat(games.map((item) => `<button type="button" role="tab" aria-selected="${tab === 'game:' + item.game}" data-action="ui.settings" data-tab="game:${esc(item.game)}">${esc(item.title)}</button>`));
    const sections = game ? gameSections(game) : generalSections();
    let content;
    if (ext.wide) {
      const columns = [[], []];
      sections.forEach((item, index) => columns[index % 2].push(item));
      content = `<div class="columns">${columns.map((column) => `<div class="column">${column.join('')}</div>`).join('')}</div>`;
    } else {
      content = sections.join('');
    }
    return `<div class="scrim dim-overlay" data-dismiss><div class="sheet settings${ext.wide ? ' wide' : ''}${entering()}" role="dialog" aria-modal="true" aria-labelledby="settings-title">
      <div class="head"><h2 id="settings-title">设置${ext.badge}</h2><span class="grow"></span>
        <button type="button" class="close" data-action="ui.close" aria-label="关闭设置">${icons.close}</button></div>
      <div class="tabs"><div class="seg" role="tablist" aria-label="设置分类">${tabs.join('')}</div></div>
      <div class="content" data-scroll="settings-${esc(tab)}">${content}</div>
      <div class="foot">${esc(ext.foot || '更改会自动保存')}</div></div></div>`;
  }

  // ---------- dialogs ----------
  const fact = (label, value, hint) => `<div class="fact"><span>${esc(label)}</span><b>${esc(value)}${hint ? `<small>${esc(hint)}</small>` : ''}</b></div>`;

  // Passport card: opened from the account avatar in the rail.
  function accountCard() {
    const account = state.account;
    if (!account) return '';
    const email = account.email ? fact('邮箱', account.email, account.emailVerified ? '' : '未验证') : fact('邮箱', '没有绑定邮箱');
    return `<div class="who">${avatar(account, true)}<span class="label"><span id="dialog-title">${esc(account.name)}</span>
        <small>${account.username && account.username !== account.name ? '@' + esc(account.username) + ' · ' : ''}Momoko 通行证${account.joined ? ' · ' + esc(account.joined) + ' 加入' : ''}</small></span></div>
      <div class="facts">${email}${fact('最近登录', account.lastLogin || '—')}${fact('两步验证', account.totpEnabled ? '已开启' : '未开启')}</div>
      <p class="note">通行证所有游戏共用，资料与安全设置在通行证网页里管理。</p>
      <div class="row-buttons"><button type="button" class="btn" data-action="ui.logout">退出登录</button><span class="grow"></span>
        <button type="button" class="btn accent" data-send="open.account">管理通行证</button></div>`;
  }

  // Game account card: the passport's account on the selected server,
  // opened from the player pill.
  function playerCard(server) {
    const player = server.player;
    const rows = [
      fact('游戏内 ID', player.displayId || player.id),
      player.level > 0 ? fact('等级', `Lv ${player.level}`) : '',
      player.account ? fact('登录账号', player.account) : '',
      fact('最近启动', player.lastLaunch || '还没有从启动器启动过')
    ].join('');
    return `<div class="who"><span class="game-icon">${gameIcon(server)}</span>
        <span class="label"><span id="dialog-title">${esc(player.nickname || '游戏账号')}</span><small>${esc(fullName(server))}</small></span></div>
      <div class="facts">${rows}</div>
      <div class="row-buttons"><button type="button" class="btn" data-action="ui.close">关闭</button><span class="grow"></span>
        <button type="button" class="btn accent" data-send="open.gameSpace" data-id="${esc(server.id)}">打开游戏空间</button></div>`;
  }

  function dialogView() {
    const dialog = ui.dialog;
    const server = dialog.id ? (state.servers || []).find((item) => item.id === dialog.id) : null;
    const pending = ui.pending === dialog.kind;
    const wrap = (body) => `<div class="scrim modal" data-dismiss><div class="sheet dialog${entering()}" role="dialog" aria-modal="true" aria-labelledby="dialog-title">${body}</div></div>`;
    // Cards next to what opened them; a click outside closes them.
    const card = (cls, body) => `<div class="scrim" data-dismiss><div class="sheet card-pop ${cls}${entering()}" role="dialog" aria-modal="true" aria-labelledby="dialog-title">${body}</div></div>`;
    if (dialog.kind === 'account') return card('account', accountCard());
    if (dialog.kind === 'player' && server && server.player) return card('player', playerCard(server));
    if (dialog.kind === 'licenses') {
      return wrap(`<h2 id="dialog-title">开源许可</h2>
        <pre class="licenses">${esc(ui.licenses ?? '正在读取…')}</pre>
        <div class="row-buttons"><button type="button" class="btn" data-action="ui.close">关闭</button></div>`).replace('sheet dialog', 'sheet dialog wide-dialog');
    }
    if (dialog.kind === 'update') {
      const update = state.update || {};
      const installing = !!update.installing;
      const percent = Math.max(0, Math.min(100, update.progress));
      const progress = installing
        ? `<div class="progress" role="progressbar" aria-valuemin="0" aria-valuemax="100" aria-valuenow="${percent}"><span style="width:${percent}%"></span></div>
          <p class="form-hint">${percent < 100 ? `正在下载 ${percent}%` : '正在安装，启动器即将重启…'}</p>` : '';
      const blocked = !installing && update.blocked ? `<p class="form-error" role="alert">${esc(update.blocked)}</p>` : '';
      const confirm = update.installable
        ? `<button type="button" class="btn accent" data-send="update.install"${attr('disabled', installing || !!update.blocked)}>${installing ? '正在更新…' : '立即更新'}</button>`
        : '<button type="button" class="btn accent" data-send="update.open">前往下载</button>';
      return wrap(`<h2 id="dialog-title">发现新版本 ${esc(update.latest)}</h2>
        <p>当前版本 ${esc(update.version)}。${update.installable ? '立即更新会下载新版启动器，校验后替换当前程序并自动重启。' : '这个版本没有可自动安装的启动器文件，请前往 GitHub 下载。'}</p>
        ${update.notes ? `<pre class="licenses release-notes">${esc(update.notes)}</pre>` : ''}${progress}${blocked}
        <div class="row-buttons"><button type="button" class="btn" data-send="update.open">发布页</button><span class="grow"></span>
          <button type="button" class="btn" data-action="ui.close">稍后</button>${confirm}</div>`);
    }
    if (dialog.kind === 'close') {
      const choice = dialog.choice || 'tray';
      const options = [['tray', '最小化到托盘'], ['exit', '退出启动器']].map(([key, label]) =>
        `<button type="button" aria-pressed="${choice === key}" data-action="ui.closeChoice" data-value="${key}">${label}</button>`).join('');
      return wrap(`<h2 id="dialog-title">关闭启动器</h2>
        <p>${choice === 'tray' ? '启动器在后台运行，图标留在任务栏通知区域，点击图标重新打开。' : '退出启动器。游戏运行中时，启动器会等游戏退出并清理完成后再退出。'}</p>
        <div class="seg full choice" role="group" aria-label="关闭方式">${options}</div>
        <div class="group remember"><label class="item" for="close-remember"><span class="label"><span>记住我的选择</span>
          <small>不再询问，可在「设置 → 通用 → 窗口」里更改</small></span>${sw('close-remember', !!dialog.remember, false, 'data-change="ui.closeRemember"')}</label></div>
        <div class="row-buttons"><button type="button" class="btn" data-action="ui.close">取消</button>
          <button type="button" class="btn accent" data-action="confirm.close">确定</button></div>`);
    }
    if (dialog.kind === 'logout') {
      return wrap(`<h2 id="dialog-title">退出登录</h2>
        <p>会删除这台电脑上保存的通行证登录，下次打开启动器需要重新登录。游戏账号的绑定不受影响。</p>
        <div class="row-buttons"><button type="button" class="btn" data-action="ui.close">取消</button>
          <button type="button" class="btn danger" data-action="confirm.logout">退出登录</button></div>`);
    }
    return '';
  }

  // ---------- render ----------
  // The open animation plays only when a sheet first appears: re-rendering
  // an open sheet (state updates, typing, check for updates) must not replay
  // it. The class stays for the length of the animation, then the next render
  // drops it.
  let sheetKey = '';
  let sheetOpenedAt = 0;
  const entering = () => (performance.now() - sheetOpenedAt < 200 ? ' enter' : '');

  function render() {
    if (!state) return;
    applyTheme();
    const ready = state.phase === 'ready';
    if (!ready) ui.settings = null;
    // Logout, update and close dialogs also work on the passport screens.
    if (ui.dialog && !['logout', 'update', 'close'].includes(ui.dialog.kind) && !ready) ui.dialog = null;
    if (ui.dialog && ui.dialog.kind === 'update' && !newer()) ui.dialog = null;
    const server = ready ? current() : null;
    // The game account card closes when the account or the selection goes away.
    if (ui.dialog && ui.dialog.id) {
      const gone = !server || ui.dialog.id !== server.id;
      if (gone || (ui.dialog.kind === 'player' && !server.player)) { ui.dialog = null; ui.pending = null; }
    }
    const key = ui.dialog ? 'dialog:' + ui.dialog.kind : ui.settings ? 'settings' : '';
    if (key !== sheetKey) { sheetKey = key; sheetOpenedAt = key ? performance.now() : 0; }

    patch($('art-slot'), ready ? artView(server) : passportBackdrop());
    patch($('rail-slot'), ready ? railView(server) : '');
    patch($('main-slot'), ready ? mainView(server) : passportCard());
    patch($('overlay'), ui.dialog ? dialogView() : ui.settings ? settingsView(server) : '');
    $('stage').classList.toggle('dim', !!ui.settings && ready);

    const view = ready ? 'ready' : state.phase + (state.login && state.login.code ? '-code' : '');
    if (view !== ui.view) {
      ui.view = view;
      const first = document.querySelector('#main-slot input:not([disabled])');
      if (first) (first.value ? document.querySelector('#login-password') || first : first).focus();
    }
    ext.mounted.forEach((fn) => fn(server, state));
  }

  // ---------- toasts & tooltip ----------
  function toast(kind, text) {
    const box = $('toasts');
    const item = document.createElement('div');
    item.className = 'toast';
    item.innerHTML = `<span class="dot ${kind === 'ok' ? 'ok' : kind === 'error' ? 'bad' : 'warn'}" aria-hidden="true"></span><span></span>`;
    item.lastChild.textContent = text;
    box.appendChild(item);
    while (box.children.length > 3) box.firstChild.remove();
    setTimeout(() => { item.classList.add('leaving'); setTimeout(() => item.remove(), 220); }, kind === 'error' ? 6000 : 3800);
  }

  const tip = document.createElement('div');
  tip.className = 'tip';
  tip.setAttribute('aria-hidden', 'true');
  document.addEventListener('mouseover', (event) => {
    const target = event.target.closest('[data-tip]');
    if (!target || !target.dataset.tip) { tip.classList.remove('show'); return; }
    tip.innerHTML = `${esc(target.dataset.tip)}${target.dataset.tipSub ? `<small>${esc(target.dataset.tipSub)}</small>` : ''}`;
    const rect = target.getBoundingClientRect();
    tip.style.left = `${rect.right + 14}px`;
    tip.style.top = `${rect.top + rect.height / 2}px`;
    tip.classList.add('show');
  });

  // ---------- events ----------
  function closeOverlay() {
    if (ui.dialog) { ui.dialog = null; ui.pending = null; } else ui.settings = null;
    render();
  }

  const actions = {
    // data-tab "game" opens the selected server's game.
    'ui.settings': (el) => {
      const tab = el.dataset.tab || 'general';
      const server = tab === 'game' && state ? current() : null;
      ui.settings = tab === 'game' ? (server ? 'game:' + server.game : 'general') : tab;
      render();
    },
    'ui.close': closeOverlay,
    'ui.logout': () => { ui.dialog = { kind: 'logout' }; render(); },
    'ui.licenses': () => {
      ui.dialog = { kind: 'licenses' };
      render();
      if (ui.licenses == null) {
        fetch('THIRD_PARTY.md').then((r) => (r.ok ? r.text() : Promise.reject(new Error(String(r.status)))))
          .then((text) => { ui.licenses = text; }, (error) => { ui.licenses = '读取失败：' + error.message; })
          .then(render);
      }
    },
    'confirm.logout': () => { ui.dialog = null; ui.settings = null; send('auth.logout'); render(); },
    'ui.update': () => { ui.dialog = { kind: 'update' }; render(); },
    'ui.account': () => { ui.settings = null; ui.dialog = { kind: 'account' }; render(); },
    'ui.player': (el) => { ui.settings = null; ui.dialog = { kind: 'player', id: el.dataset.id }; render(); },
    'ui.closeChoice': (el) => { ui.dialog.choice = el.dataset.value; render(); },
    'confirm.close': () => {
      const dialog = ui.dialog;
      ui.dialog = null;
      render();
      send('window.closeChoice', { action: dialog.choice || 'tray', remember: !!dialog.remember });
    }
  };

  // Changes that only touch local UI state.
  const localChanges = {
    'ui.closeRemember': (el) => { if (ui.dialog) ui.dialog.remember = el.checked; }
  };

  const submits = {};

  let pressed = null;
  document.addEventListener('mousedown', (event) => { pressed = event.target; }, true);
  document.addEventListener('click', (event) => {
    if (event.target.hasAttribute && event.target.hasAttribute('data-dismiss')) {
      if (pressed === event.target) closeOverlay();
      return;
    }
    const el = event.target.closest('[data-send],[data-action]');
    if (!el || el.disabled) return;
    if (el.dataset.send) {
      const args = Object.assign({}, el.dataset);
      delete args.send; delete args.tip; delete args.tipSub;
      send(el.dataset.send, args);
      if (el.dataset.send === 'theme.set' && state) { state.theme = el.dataset.value; render(); }
      return;
    }
    const name = el.dataset.action;
    const handler = actions[name] || ext.actions[name];
    if (handler) handler(el, event);
  });

  document.addEventListener('change', (event) => {
    const el = event.target.closest('[data-change]');
    if (!el) return;
    const name = el.dataset.change;
    if (localChanges[name]) { localChanges[name](el, event); return; }
    if (ext.changes[name]) { ext.changes[name](el, event); return; }
    const args = Object.assign({}, el.dataset);
    delete args.change; delete args.key;
    args[el.dataset.key || (el.type === 'checkbox' ? 'enabled' : 'value')] = el.type === 'checkbox' ? el.checked : el.value;
    send(name, args);
  });

  document.addEventListener('submit', (event) => {
    event.preventDefault();
    const name = event.target.dataset.submit;
    const handler = submits[name] || ext.submits[name];
    if (handler) handler(event.target, event);
  });

  document.addEventListener('keydown', (event) => {
    if (event.key === 'Escape' && (ui.dialog || ui.settings)) { event.preventDefault(); closeOverlay(); }
  });

  document.addEventListener('load', (event) => {
    if (event.target.tagName === 'IMG') event.target.classList.add('loaded');
  }, true);

  // Fallback for runtimes without non-client region support: drag from JS.
  $('titlebar').addEventListener('mousedown', (event) => { if (event.button === 0) send('window.drag'); });

  // ---------- host messages ----------
  let devLoaded = false;
  function loadDeveloper() {
    devLoaded = true;
    const link = document.createElement('link');
    link.rel = 'stylesheet';
    link.href = 'dev/dev.css';
    document.head.appendChild(link);
    const script = document.createElement('script');
    script.src = 'dev/dev.js';
    document.head.appendChild(script);
  }

  if (host) {
    host.addEventListener('message', (event) => {
      const message = event.data;
      if (!message || typeof message !== 'object') return;
      if (message.type === 'state') {
        state = message;
        if (state.edition === 'dev' && !devLoaded) loadDeveloper();
        render();
        return;
      }
      if (message.type === 'toast') {
        toast(message.kind, message.text);
        if (ui.pending) { ui.pending = null; render(); }
        return;
      }
      // A newer release found by the update check; does not replace a dialog in use.
      if (message.type === 'update.prompt') {
        if (!ui.dialog || ui.dialog.kind === 'update') { ui.dialog = { kind: 'update' }; render(); }
        return;
      }
      // "打开设置" in the notification area menu.
      if (message.type === 'settings.open') {
        ui.dialog = null;
        ui.settings = 'general';
        render();
        return;
      }
      if (message.type === 'close.ask') {
        ui.settings = null;
        ui.dialog = { kind: 'close', choice: 'tray', remember: false };
        render();
        return;
      }
      ext.messages.forEach((fn) => fn(message));
    });
  }

  window.Launcher = {
    send, render, esc, attr, sw, section, divider, icons, patch, toast,
    get state() { return state; },
    ui,
    extend(hooks) {
      for (const key of ['stage', 'panel', 'general', 'game', 'login', 'mounted', 'messages']) if (hooks[key]) ext[key].push(hooks[key]);
      for (const key of ['actions', 'changes', 'submits']) if (hooks[key]) Object.assign(ext[key], hooks[key]);
      if (hooks.wide) ext.wide = true;
      if (hooks.badge) ext.badge = hooks.badge;
      if (hooks.foot) ext.foot = hooks.foot;
      render();
    }
  };

  document.getElementById('stage').innerHTML = '<div id="art-slot"></div><div id="rail-slot"></div><div id="main-slot"></div>';
  document.getElementById('app').appendChild(tip);
  send('ready');
})();
