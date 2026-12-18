(function () {
  'use strict';
  const ACTION = 'https://app.armchro.internal/action';
  // Armchro opens its pages with a per-tab secret in the fragment; actions without it are ignored, so other pages
  // (an opener scripting this tab, a page navigating itself here) cannot use them.
  const TOKEN = new URLSearchParams(window.location.hash.slice(1)).get('t') || '';
  const params = new URLSearchParams(window.location.search);
  const url = params.get('url') || '';
  document.getElementById('address').textContent = url;
  document.getElementById('reason').textContent = params.get('reason') || '';
  document.getElementById('list').textContent = params.get('list') || 'unknown';

  document.getElementById('back').addEventListener('click', () => {
    window.location.href = ACTION + '?' + new URLSearchParams({ type: 'back', t: TOKEN }).toString();
  });
  document.getElementById('details').addEventListener('click', () => {
    document.getElementById('more').hidden = false;
    document.getElementById('details').setAttribute('aria-expanded', 'true');
  });
  document.getElementById('proceed').addEventListener('click', () => {
    window.location.href = ACTION + '?' + new URLSearchParams({ type: 'proceed', url: url, t: TOKEN }).toString();
  });
  document.getElementById('back').focus();
})();
