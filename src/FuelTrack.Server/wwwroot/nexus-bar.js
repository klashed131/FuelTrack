/* v0.17.88 (agreed with Faraz Moula, 31 Dec 2026): Tarahum BMS opened through Tarahum Nexus - signed in by Nexus (no second
   sign-in) and a link back to the Nexus home. (c) 2026 Faraz Moula. All rights reserved. */
(() => {
  'use strict';
  const N = window.TARAHUM_NEXUS || { prefix: '/bms', home: '/nexus' };
  const key = () => {
    let k = localStorage.getItem('tarahumDeviceKeyV3');
    if (!/^[A-Za-z0-9_-]{20,128}$/.test(k || '')) { k = 'bms-' + (crypto.randomUUID ? crypto.randomUUID() : Date.now() + '-' + Math.random().toString(36).slice(2) + '-' + Math.random().toString(36).slice(2)); localStorage.setItem('tarahumDeviceKeyV3', k); }
    return k;
  };
  const lane = () => (/iPhone|iPad|iPod|Android|Mobile/i.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1) ? 'mobile' : 'web');
  // signed in to BMS through Nexus
  (async () => {
    try {
      const me = await fetch(N.prefix + '/api/me', { credentials: 'same-origin', cache: 'no-store' });
      if (me.ok) { sessionStorage.removeItem('nx-sso'); return; }
      const tries = +(sessionStorage.getItem('nx-sso') || 0);
      if (tries >= 2) return;                       // shows the BMS sign-in instead of trying for ever
      sessionStorage.setItem('nx-sso', String(tries + 1));
      const r = await fetch(N.prefix + '/api/nexus-sso', { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json', 'X-BMS-Device': key(), 'X-BMS-Client': lane() }, body: '{}' });
      if (r.ok) { location.reload(); return; }
      // v0.17.89: say why, so it can be fixed
      let why = ''; try { why = (await r.json()).error || ''; } catch (e) { }
      const show = () => { const b = document.createElement('div'); b.textContent = why || ('Tarahum Nexus sign-in failed (' + r.status + ')'); b.style.cssText = 'position:fixed;top:12px;left:50%;transform:translateX(-50%);z-index:99999;background:#fef3c7;color:#92400e;border:1px solid #fde68a;padding:10px 16px;border-radius:12px;font:600 13px Inter,system-ui,sans-serif;max-width:90vw'; document.body.appendChild(b); };
      if (document.body) show(); else document.addEventListener('DOMContentLoaded', show);
    } catch (e) { /* BMS shows its own sign-in */ }
  })();
  // the way back to the Nexus home
  const add = () => {
    if (document.getElementById('nxHome')) return;
    const a = document.createElement('a');
    a.id = 'nxHome'; a.href = N.home; a.title = 'Tarahum Nexus'; a.textContent = '\u2302 Nexus';
    a.style.cssText = 'position:fixed;bottom:14px;inset-inline-start:14px;z-index:99999;background:#0f172a;color:#fff;font:600 13px Inter,system-ui,sans-serif;padding:8px 14px;border-radius:999px;text-decoration:none;box-shadow:0 8px 24px -10px rgba(15,23,42,.6);opacity:.92';
    document.body.appendChild(a);
  };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', add); else add();
})();
