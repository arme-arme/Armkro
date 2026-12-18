// Armchro new tab page. Data is injected by the browser via window.armchroRender(data);
// actions are sent as navigations to https://app.armchro.internal/action?... which the browser intercepts.
(function () {
  'use strict';

  const ACTION = 'https://app.armchro.internal/action';
  // Per-tab secret Armchro puts in the fragment; actions without it are ignored (see warning.js).
  const TOKEN = new URLSearchParams(window.location.hash.slice(1)).get('t') || '';
  let state = null;
  let clockTimer = null;

  const $ = (id) => document.getElementById(id);

  function act(params) {
    const query = new URLSearchParams(Object.assign({}, params, { t: TOKEN })).toString();
    window.location.href = ACTION + '?' + query;
  }

  function hostOf(url) {
    try { return new URL(url).hostname.replace(/^www\./, ''); } catch (e) { return url; }
  }

  function colorFor(text) {
    let hash = 0;
    for (let i = 0; i < text.length; i++) { hash = (hash * 31 + text.charCodeAt(i)) | 0; }
    const hue = Math.abs(hash) % 360;
    return 'hsl(' + hue + ', 70%, 72%)';
  }

  function isWebUrl(url) {
    return typeof url === 'string' && /^https?:\/\//i.test(url);
  }

  function tile(item, removeAction) {
    const link = document.createElement('a');
    link.className = 'tile';
    link.href = item.url;
    link.title = item.title + '\n' + item.url;
    const host = hostOf(item.url);
    const avatar = document.createElement('div');
    avatar.className = 'avatar';
    avatar.style.background = colorFor(host);
    avatar.textContent = (item.title || host).trim().charAt(0).toUpperCase() || '?';
    const label = document.createElement('div');
    label.className = 'label';
    label.textContent = item.title || host;
    link.append(avatar, label);
    if (removeAction) {
      const remove = document.createElement('button');
      remove.className = 'remove';
      remove.type = 'button';
      remove.title = 'Remove';
      remove.textContent = '×';
      remove.addEventListener('click', (e) => {
        e.preventDefault();
        e.stopPropagation();
        act({ type: removeAction, url: item.url });
      });
      link.append(remove);
    }
    return link;
  }

  function addTile() {
    const button = document.createElement('div');
    button.className = 'tile add';
    button.tabIndex = 0;
    const avatar = document.createElement('div');
    avatar.className = 'avatar';
    avatar.textContent = '+';
    const label = document.createElement('div');
    label.className = 'label';
    label.textContent = 'Add shortcut';
    button.append(avatar, label);
    const open = () => {
      $('add-form').hidden = false;
      $('add-title').focus();
    };
    button.addEventListener('click', open);
    button.addEventListener('keydown', (e) => { if (e.key === 'Enter') { open(); } });
    return button;
  }

  function applyTheme(theme, data) {
    const root = document.documentElement.style;
    root.setProperty('--page', theme.page);
    root.setProperty('--surface', theme.surface);
    root.setProperty('--hover', theme.hover);
    root.setProperty('--border', theme.border);
    root.setProperty('--text', theme.text);
    root.setProperty('--muted', theme.muted);
    root.setProperty('--accent', theme.accent);
    root.setProperty('--accent-text', theme.accentText);
    root.setProperty('--radius', theme.radius + 'px');
    root.setProperty('--columns', String(data.columns || 6));
    root.setProperty('--dim', String((data.dim || 0) / 100));
    document.documentElement.style.colorScheme = theme.dark ? 'dark' : 'light';
    if (theme.font) {
      document.body.style.fontFamily = theme.font.split(',').map((f) => '"' + f.trim().replace(/"/g, '') + '"').join(', ') + ', system-ui, sans-serif';
    }

    const background = $('background');
    if (data.background && /^[\w.\-]+$/.test(data.background)) {
      background.style.backgroundImage = 'url("' + data.background + '")';
      background.className = 'image';
      document.body.classList.add('has-image');
    } else {
      background.style.backgroundImage = '';
      background.className = '';
      document.body.classList.remove('has-image');
    }
  }

  function tick() {
    const now = new Date();
    $('clock').textContent = now.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
    if (!state || !state.greeting) {
      const hour = now.getHours();
      $('greeting').textContent = hour < 5 ? 'Good night' : hour < 12 ? 'Good morning' : hour < 18 ? 'Good afternoon' : 'Good evening';
    }
  }

  window.armchroRender = function (data) {
    state = data;
    $('add-form').hidden = true;
    $('add-title').value = '';
    $('add-url').value = '';
    applyTheme(data.theme, data);
    $('private-banner').hidden = !data.isPrivate;
    $('search-form').hidden = !data.showSearch;
    $('search').placeholder = 'Search ' + data.engineName + ' or type a URL';

    $('clock-area').hidden = !data.showClock;
    if (data.showClock) {
      $('greeting').textContent = data.greeting || '';
      tick();
      if (!clockTimer) { clockTimer = setInterval(tick, 1000 * 15); }
    }

    const shortcuts = $('shortcuts');
    shortcuts.replaceChildren();
    $('shortcuts-area').hidden = !data.showShortcuts;
    if (data.showShortcuts) {
      (data.shortcuts || []).filter((s) => isWebUrl(s.url)).forEach((s) => shortcuts.append(tile(s, 'removeShortcut')));
      shortcuts.append(addTile());
    }

    const top = $('topsites');
    top.replaceChildren();
    const sites = (data.topSites || []).filter((s) => isWebUrl(s.url));
    $('topsites-area').hidden = !data.showTopSites || sites.length === 0;
    sites.forEach((s) => top.append(tile(s, 'hideTopSite')));

    if (data.showSearch && document.activeElement !== $('search')) {
      $('search').focus();
    }
  };

  $('search-form').addEventListener('submit', (e) => {
    e.preventDefault();
    const q = $('search').value.trim();
    if (q) { act({ type: 'search', q: q }); }
  });

  $('add-form').addEventListener('submit', (e) => {
    e.preventDefault();
    const url = $('add-url').value.trim();
    if (!url) { $('add-url').focus(); return; }
    act({ type: 'addShortcut', title: $('add-title').value.trim(), url: url });
  });

  $('add-cancel').addEventListener('click', () => {
    $('add-form').hidden = true;
    $('add-title').value = '';
    $('add-url').value = '';
  });

  $('customize').addEventListener('click', () => act({ type: 'customize' }));

  // Show a usable page even before the browser sends its data.
  $('search-form').hidden = false;
})();
