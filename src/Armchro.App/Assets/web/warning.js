(function () {
  'use strict';
  const ACTION = 'https://app.armchro.internal/action';
  const params = new URLSearchParams(window.location.search);
  const url = params.get('url') || '';
  document.getElementById('address').textContent = url;
  document.getElementById('reason').textContent = params.get('reason') || '';
  document.getElementById('list').textContent = params.get('list') || 'unknown';

  document.getElementById('back').addEventListener('click', () => {
    window.location.href = ACTION + '?type=back';
  });
  document.getElementById('details').addEventListener('click', () => {
    document.getElementById('more').hidden = false;
    document.getElementById('details').setAttribute('aria-expanded', 'true');
  });
  document.getElementById('proceed').addEventListener('click', () => {
    window.location.href = ACTION + '?' + new URLSearchParams({ type: 'proceed', url: url }).toString();
  });
  document.getElementById('back').focus();
})();
