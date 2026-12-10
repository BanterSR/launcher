'use strict';
// Developer build only (copied into dist\dev, never into the user build).
// Adds the run log, per-server endpoint overrides, test password login, Hook
// packages dragged onto the window (with each game's package details) and
// launch arguments on top of ui/app.js. Game
// settings marked developer in game.json (client console, GM panel, ...) are
// rendered by app.js.
(() => {
  const L = window.Launcher;
  const { esc, attr, sw, section, send, divider } = L;

  // ---------- run log (persistent element, survives re-renders) ----------
  const log = document.createElement('div');
  log.className = 'dev-log-lines';
  log.setAttribute('role', 'log');
  log.setAttribute('aria-live', 'polite');
  const MAX_LINES = 400;
  function appendLine(message) {
    const stick = log.scrollTop + log.clientHeight >= log.scrollHeight - 8;
    const row = document.createElement('div');
    row.className = 'dev-line ' + (message.level || 'info');
    const time = document.createElement('span');
    time.className = 'time';
    time.textContent = message.time || '';
    const text = document.createElement('span');
    text.className = 'text';
    text.textContent = message.text || '';
    row.append(time, text);
    log.appendChild(row);
    while (log.childElementCount > MAX_LINES) log.firstElementChild.remove();
    if (stick) log.scrollTop = log.scrollHeight;
  }

  const developer = () => (L.state && L.state.developer) || { status: '', pid: '' };

  function logPanel() {
    const dev = developer();
    return `<section class="dev-panel dev-log" aria-labelledby="dev-log-title">
      <div class="dev-log-head"><h2 id="dev-log-title">运行日志</h2><span class="mono">log/launcher.log</span><span class="grow"></span>
        <button type="button" class="btn small" data-action="dev.clear">清空</button>
        <button type="button" class="btn small" data-send="open.logs">日志目录</button></div>
      <div id="dev-log-slot" class="dev-log-slot"></div>
      <div class="dev-log-foot"><span class="state"><span class="dot ok" aria-hidden="true"></span>${esc(dev.status)}</span><span class="grow"></span>
        ${dev.pid ? `<span class="mono">PID ${esc(dev.pid)}</span>` : ''}<span class="mono">${esc(dev.momoko)}</span></div></section>`;
  }

  // Server origins a game can use. Each game module reports the ones it uses
  // (developer.usedEndpoints); only those are shown and overridden.
  const ENDPOINTS = {
    sdk: { short: 'SDK', label: 'SDK', momoko: 'momokoSdk', input: 'dev-sdk', fallback: '' },
    game: { short: '游戏', label: '游戏服务端', momoko: 'momokoGame', input: 'dev-game', fallback: '' },
    resource: { short: '资源', label: '资源服务器', momoko: 'momokoResource', input: 'dev-resource', fallback: '官方资源' }
  };
  const usedEndpoints = (server) => (server.developer && server.developer.usedEndpoints) || ['sdk'];

  function serverPanel(server) {
    const endpoints = server.endpoints || {};
    const setup = server.setup;
    const method = server.developer ? server.developer.loginMethod : 'passport';
    // login 'launcher': the launcher signs in before starting; otherwise the game signs in on its own login screen.
    const launcher = !setup || setup.login === 'launcher';
    const label = launcher ? (method === 'password' ? '账号密码登录' : '通行证登录')
      : (method === 'password' ? '游戏内账号密码登录' : '游戏内通行证登录');
    const idle = server.status === 'idle';
    const overridden = (key) => endpoints[key] !== endpoints[ENDPOINTS[key].momoko];
    const rows = usedEndpoints(server).map((key) =>
      `<span class="k">${ENDPOINTS[key].short}</span><span class="v${overridden(key) ? ' changed' : ''}" title="${esc(endpoints[key])}">${esc(endpoints[key] || '官方')}</span>`).join('');
    const hook = (server.developer && server.developer.hook) || {};
    const hookText = hook.source ? `${hook.source === 'local' ? '本地' : 'Momoko'} · ${hook.version}` : '没有 · 拖入 .mhook';
    const source = `<span class="k">组件</span><span class="v${hook.source === 'local' ? ' changed' : ''}${server.hook && server.hook.state !== 'ready' ? ' bad' : ''}" title="${esc(hookText)}">${esc(hookText)}</span>`;
    // The game's toggles (game.json), quick to flip before a launch.
    const toggles = (setup ? setup.settings : []).filter((item) => item.type === 'toggle').map((item) => {
      const id = `dev-quick-${esc(item.id)}`;
      const blocked = !!item.disabled && item.value !== true;
      return `<label class="dev-switch" for="${id}"><span>${esc(item.label)}</span>${sw(id, item.value === true, !idle || blocked,
        `data-change="game.setting" data-game="${esc(server.game)}" data-item="${esc(item.id)}"`)}</label>`;
    }).join('');
    return `<div class="card dev-panel">
      <div class="dev-card-head"><span>本服务器 · <b>${label}</b></span>
        <button type="button" class="link dev-link" data-action="ui.settings" data-tab="game">编辑</button></div>
      <div class="dev-endpoints"><span class="k">应用</span><span class="v" title="${esc(server.id)}">${esc(server.id)}</span>${rows}${source}</div>
      ${toggles}
      <div class="buttons">${launcher ? `<button type="button" class="btn" data-send="dev.loginOnly" data-id="${esc(server.id)}"${attr('disabled', !idle || !setup || (!server.player && method !== 'password'))}>仅登录</button>
        ` : ''}<button type="button" class="btn" data-send="dev.cancel"${attr('disabled', server.status !== 'launching')}>取消操作</button></div></div>`;
  }

  // ---------- Hook package ----------
  const HOOK_STATES = { loading: '读取中', ready: '可用', unsupported: 'Momoko 上没有',
    locked: '没有能玩的服务器', failed: '出错' };
  const SIGN_IN = { launcher: '启动器登录', game: '游戏内登录' };
  const bytes = (n) => (n >= 1048576 ? `${(n / 1048576).toFixed(2)} MB` : n >= 1024 ? `${(n / 1024).toFixed(1)} KB` : `${n} B`);

  function hookSection(server, h) {
    const state = server.hook || {};
    const local = h.source === 'local';
    const kv = (k, v, cls) => `<span class="k">${k}</span><span class="v${cls ? ' ' + cls : ''}" title="${esc(v)}">${esc(v || '—')}</span>`;
    const status = (HOOK_STATES[state.state] || state.state || '—') + (state.message ? ` · ${state.message}` : '');
    const rows = [
      kv('来源', local ? '拖入的本地包' : h.source === 'momoko' ? 'Momoko 下发' : '没有', local ? 'changed' : ''),
      kv('状态', status, state.state === 'ready' ? 'ok' : state.state === 'loading' ? '' : 'bad'),
      h.source ? kv('版本', h.version) : '',
      h.source === 'momoko' ? kv('版本 ID', h.id) : '',
      h.source ? kv('游戏版本', h.client) : '',
      h.executable ? kv('游戏程序', h.executable) : '',
      h.signIn ? kv('登录', SIGN_IN[h.signIn] || h.signIn) : '',
      h.inject ? kv('注入', h.inject) : '',
      h.endpoints && h.endpoints.length ? kv('地址', h.endpoints.join(' · ')) : '',
      h.executable ? kv('设置项', `${h.settings} 项（开发项 ${h.developerSettings}）`) : '',
      h.source ? kv('大小', bytes(h.size)) : '',
      h.sha256 ? kv('SHA-256', h.sha256) : '',
      h.savedAt ? kv('拖入时间', h.savedAt) : ''
    ].join('');
    const files = (h.files || []).map((f) => `<li><span>${esc(f.name)}</span><span>${bytes(f.size)}</span></li>`).join('');
    const remove = local ? `<button type="button" class="btn small" data-send="dev.hookRemove" data-game="${esc(server.game)}"${attr('disabled', server.status !== 'idle')}>改用 Momoko 下发的</button>` : '';
    return section('启动组件', `<div class="dev-kv">${rows}</div>${files ? `<ul class="dev-files">${files}</ul>` : ''}
      <div class="dev-hook-actions">${remove}<button type="button" class="btn small" data-send="dev.hookFolder">打开本地包目录</button></div>
      <p class="dev-note">把 .mhook（各游戏 windows-hook 的 pack.cmd 产出）拖到启动器窗口任意位置，就按包里的游戏换上，下次开始游戏直接用；有本地包时代替 Momoko 下发的。游戏运行中不能换。</p>`, true);
  }

  // Dropping .mhook files anywhere on the window replaces each one's game package (dev.hookDrop).
  const drop = document.createElement('div');
  drop.className = 'dev-drop';
  drop.hidden = true;
  drop.innerHTML = '<div class="dev-drop-box"><b>松开以更新启动组件</b><span>.mhook 按包里的游戏换上</span></div>';
  document.body.appendChild(drop);
  let dragDepth = 0;
  const carriesFiles = (event) => !!event.dataTransfer && Array.from(event.dataTransfer.types || []).includes('Files');
  window.addEventListener('dragenter', (event) => {
    if (!carriesFiles(event)) return;
    event.preventDefault();
    dragDepth++;
    drop.hidden = false;
  });
  window.addEventListener('dragover', (event) => {
    if (!carriesFiles(event)) return;
    event.preventDefault();
    event.dataTransfer.dropEffect = 'copy';
  });
  window.addEventListener('dragleave', (event) => {
    if (!carriesFiles(event)) return;
    dragDepth = Math.max(0, dragDepth - 1);
    if (!dragDepth) drop.hidden = true;
  });
  window.addEventListener('drop', (event) => {
    if (!carriesFiles(event)) return;
    event.preventDefault();
    dragDepth = 0;
    drop.hidden = true;
    const files = Array.from(event.dataTransfer.files || []);
    const hooks = files.filter((file) => /\.mhook$/i.test(file.name));
    if (!hooks.length) { L.toast('error', '只能拖入启动组件（.mhook）。'); return; }
    hooks.forEach(uploadHook);
  });
  function uploadHook(file) {
    if (file.size > 128 * 1024 * 1024) { L.toast('error', `${file.name} 超过 128 MB。`); return; }
    const reader = new FileReader();
    reader.onload = () => {
      const url = String(reader.result);
      send('dev.hookDrop', { name: file.name, data: url.slice(url.indexOf(',') + 1) });
    };
    reader.onerror = () => L.toast('error', `${file.name} 读不出来。`);
    reader.readAsDataURL(file);
  }

  // ---------- settings ----------
  function inputRow(id, label, value, placeholder, data) {
    return `<div class="item input-row"><label for="${id}">${label}</label>
      <input id="${id}" class="field" spellcheck="false" value="${esc(value)}" placeholder="${esc(placeholder)}" ${data}></div>`;
  }

  function generalSections(state) {
    const dev = state.developer || {};
    const own = dev.momoko !== dev.configMomoko ? dev.momoko : '';
    return section('开发', `<div class="group">${inputRow('dev-momoko', 'Momoko', own, dev.configMomoko, 'data-change="dev.momoko"')}</div>
      <p class="dev-note">留空使用内置地址（构建参数 MomokoOrigin）。更换后需要重新登录通行证。</p>`, true);
  }

  // 登录页上改 Momoko 地址：默认地址连不上时不用先登录也能换。
  function loginMomoko(state) {
    const dev = state.developer || {};
    const own = dev.momoko !== dev.configMomoko ? dev.momoko : '';
    return `<div class="dev-login">${inputRow('dev-login-momoko', 'Momoko 地址', own, dev.configMomoko, 'data-change="dev.momoko"')}</div>`;
  }

  function gameSections(server, state) {
    const endpoints = server.endpoints || {};
    const data = `data-change="dev.endpoints" data-id="${esc(server.id)}"`;
    const inputs = usedEndpoints(server).map((key) => {
      const field = ENDPOINTS[key];
      const momoko = endpoints[field.momoko];
      return inputRow(field.input, field.label, endpoints[key] !== momoko ? endpoints[key] : '', momoko || field.fallback, data);
    }).join(divider);
    const servers = section('服务器', `<div class="group">${inputs}</div>
      <p class="dev-note">留空使用 Momoko 下发的地址。</p>`, true);

    const developer = server.developer || { loginMethod: 'passport', account: '', passwordSaved: false, hook: {} };
    const password = developer.loginMethod === 'password';
    // A game that signs in on its own login screen has no saved credentials: the game's SDK panel asks for them.
    const launcher = !server.setup || server.setup.login === 'launcher';
    const methods = [['passport', '通行证'], ['password', '账号密码（测试）']].map(([key, label]) =>
      `<button type="button" aria-pressed="${developer.loginMethod === key}" data-send="dev.loginMethod" data-id="${esc(server.id)}" data-value="${key}">${label}</button>`).join('');
    const credentials = password && launcher ? `<form class="group dev-credentials" data-submit="dev.password" data-id="${esc(server.id)}" autocomplete="off">
        ${inputRow('dev-account', '游戏账号', developer.account, '', '')}${divider}
        <div class="item input-row"><label for="dev-password">密码</label><input id="dev-password" class="field" type="password" data-keep
          placeholder="${developer.passwordSaved ? '已保存，重新输入可覆盖' : ''}">
          <button type="submit" class="btn">保存</button></div></form>` : '';
    const login = section('游戏登录方式', `<div class="seg full" role="group" aria-label="游戏登录方式">${methods}</div>${credentials}
      <p class="dev-note">${launcher
        ? (password ? '直接用游戏账号密码登录 SDK，不经过 Momoko。只有以 -tags dev 编译的游戏服务器提供这个入口。密码保存在 Windows 凭据管理器。' : '用应用 ID 向 Momoko 申请启动票据，再换取游戏会话。')
        : (password ? '启动器不接管登录，在游戏的 SDK 登录弹窗输入账号密码，不经过 Momoko。只有以 -tags dev 编译的游戏服务器提供这个入口。' : '在游戏的登录界面登录，浏览器授权后由启动器申请启动票据，再换取游戏会话。')}</p>`, true);

    const dev = state.developer || {};
    const hook = hookSection(server, developer.hook || {});
    const debug = section('调试', `<div class="group">${inputRow('dev-args', '启动参数', dev.arguments, '空格分隔', 'data-change="dev.args"')}</div>`, true);
    return servers + login + hook + debug;
  }

  L.extend({
    wide: true,
    badge: '<span class="badge-dev">DEV</span>',
    foot: '更改会自动保存 · 蓝色分组只编译进开发版',
    stage: (server) => (server ? logPanel() : ''),
    panel: (server) => (server ? serverPanel(server) : ''),
    general: generalSections,
    game: gameSections,
    login: loginMomoko,
    mounted: () => {
      const slot = document.getElementById('dev-log-slot');
      if (slot && log.parentElement !== slot) {
        slot.appendChild(log);
        log.scrollTop = log.scrollHeight;
      }
    },
    messages: (message) => { if (message.type === 'log') appendLine(message); },
    actions: {
      'dev.clear': () => { log.textContent = ''; }
    },
    changes: {
      // Origins the game does not use have no input and are sent empty (cleared).
      'dev.endpoints': (el) => {
        const value = (id) => { const input = document.getElementById(id); return input ? input.value : ''; };
        send('dev.endpoints', { id: el.dataset.id, sdk: value('dev-sdk'), game: value('dev-game'), resource: value('dev-resource') });
      }
    },
    submits: {
      'dev.password': (form) => {
        const input = document.getElementById('dev-password');
        send('dev.password', { id: form.dataset.id, account: document.getElementById('dev-account').value, password: input.value });
        input.value = '';
      }
    }
  });
  send('dev.replay');
})();
