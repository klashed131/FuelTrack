/* v0.17.91 (agreed with Faraz Moula, 31 Dec 2026): Tarahum BMS opened through Tarahum Nexus - signed in by Nexus (no second
   sign-in, no flash of the sign-in page), the same "Tarahum Nexus" button as in Logistics, and Sign out signs out of Nexus.
   (c) 2026 Faraz Moula. All rights reserved. */
(() => {
  'use strict';
  const N = window.TARAHUM_NEXUS || { prefix: '/bms', home: '/nexus' };
  const root = document.documentElement;
  const ready = () => root.classList.remove('nx-wait');
  const key = () => {
    let k = localStorage.getItem('tarahumDeviceKeyV3');
    if (!/^[A-Za-z0-9_-]{20,128}$/.test(k || '')) { k = 'bms-' + (crypto.randomUUID ? crypto.randomUUID() : Date.now() + '-' + Math.random().toString(36).slice(2) + '-' + Math.random().toString(36).slice(2)); localStorage.setItem('tarahumDeviceKeyV3', k); }
    return k;
  };
  const lane = () => (/iPhone|iPad|iPod|Android|Mobile/i.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1) ? 'mobile' : 'web');
  const note = (text) => { const b = document.createElement('div'); b.textContent = text; b.style.cssText = 'position:fixed;top:12px;left:50%;transform:translateX(-50%);z-index:99999;background:#fef3c7;color:#92400e;border:1px solid #fde68a;padding:10px 16px;border-radius:12px;font:600 13px Inter,system-ui,sans-serif;max-width:90vw'; (document.body || root).appendChild(b); };
  // signed in through Nexus; the page stays hidden until BMS knows who it is (no flash of the sign-in page)
  (async () => {
    try {
      // v0.18.4: BMS may be restarting (after an upgrade): wait and try again quietly instead of showing an error
      const busy = (x) => x.status === 502 || x.status === 503 || x.status === 504;
      const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
      let me, t1 = Date.now();
      for (;;) {
        try { me = await fetch(N.prefix + '/api/me', { credentials: 'same-origin', cache: 'no-store' }); } catch (e) { me = { ok: false, status: 502 }; }
        if (!busy(me)) { if (me.ok && Date.now() - t1 > 1500 && !sessionStorage.getItem('nx-rl')) { sessionStorage.setItem('nx-rl', '1'); location.reload(); return; } sessionStorage.removeItem('nx-rl'); break; }
        if (Date.now() - t1 > 20000) {
          ready();
          const show = () => note('Tarahum BMS is restarting – this page opens by itself as soon as it answers.');
          if (document.body) show(); else document.addEventListener('DOMContentLoaded', show);
          for (;;) { await sleep(5000); try { const x = await fetch(N.prefix + '/api/me', { credentials: 'same-origin', cache: 'no-store' }); if (!busy(x)) { location.reload(); return; } } catch (e) { } }
        }
        await sleep(2000);
      }
      if (me.ok) {
        sessionStorage.removeItem('nx-sso');
        // v0.17.96: stay hidden until BMS has really put its own sign-in screen away (it shows it first while it checks)
        const t0 = Date.now();
        const inApp = () => { const l = document.getElementById('login'), m = document.getElementById('loginArea');
          const gone = (el, c) => !el || el.classList.contains(c) || el.offsetParent === null;
          return document.body && (l || m) && gone(l, 'hidden') && gone(m, 'hide'); };
        const wait = () => { if (inApp() || Date.now() - t0 > 25000) { setTimeout(ready, 120); return; } setTimeout(wait, 60); };
        wait(); return;
      }
      const tries = +(sessionStorage.getItem('nx-sso') || 0);
      if (tries >= 2) { ready(); return; }
      sessionStorage.setItem('nx-sso', String(tries + 1));
      let r;
      for (let i = 0; ; i++) {
        r = await fetch(N.prefix + '/api/nexus-sso', { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json', 'X-BMS-Device': key(), 'X-BMS-Client': lane() }, body: '{}' });
        if (!busy(r) || i >= 8) break;
        await sleep(2500);
      }
      if (busy(r)) { sessionStorage.removeItem('nx-sso'); ready(); note('Tarahum BMS is restarting – refresh the page in a minute.'); return; }
      if (r.ok) { location.reload(); return; }
      let why = ''; try { why = (await r.json()).error || ''; } catch (e) { }
      ready();
      const show = () => note(why || ('Tarahum Nexus sign-in failed (' + r.status + ')'));
      if (document.body) show(); else document.addEventListener('DOMContentLoaded', show);
    } catch (e) { ready(); }
  })();
  // Sign out in BMS = sign out of Tarahum Nexus (otherwise Nexus would sign him straight back in)
  document.addEventListener('click', (e) => {
    const b = e.target.closest && e.target.closest('button,a');
    if (!b || b.id === 'nxHome' || !/^(Sign out|تسجيل الخروج)$/.test((b.textContent || '').trim())) return;
    ['ft_access', 'ft_refresh', 'ft_me'].forEach((k) => { localStorage.removeItem(k); sessionStorage.removeItem(k); });
    sessionStorage.removeItem('nx-sso');
    fetch('/api/nexus-home/session', { method: 'DELETE', credentials: 'same-origin' }).catch(() => {});
    setTimeout(() => { location.href = N.home; }, 700);   // BMS signs out first
  }, true);
  // the same "Tarahum Nexus" button as in Logistics, in the BMS header next to Sign out
  const btn = (fixed) => {
    const a = document.createElement('a');
    a.id = 'nxHome'; a.href = N.home; a.title = 'Tarahum Nexus';
    a.innerHTML = '<img src="/img/nexus-mark.svg?v=3" alt="" style="width:20px;height:20px;flex:none"><span>Tarahum Nexus</span>';
    a.style.cssText = 'display:inline-flex;align-items:center;gap:8px;text-decoration:none;font:650 13.5px Inter,system-ui,sans-serif;color:#fff;background:linear-gradient(135deg,#0b1736,#1e3a8a);border:1px solid rgba(255,255,255,.15);border-radius:999px;padding:7px 14px 7px 9px;box-shadow:0 8px 20px -10px rgba(30,58,138,.8);white-space:nowrap;'
      + (fixed ? 'position:fixed;top:14px;inset-inline-end:14px;z-index:99999;' : 'margin-inline-end:8px;');
    return a;
  };
  const place = () => {
    // v0.17.93: like Logistics - straight after the page title in the header
    const top = document.querySelector('header.topbar');
    if (top && top.firstElementChild) {
      let a = document.getElementById('nxHome');
      if (a && a.dataset.inHeader === '2' && a.parentNode === top && a.previousElementSibling === top.firstElementChild) return;
      if (a) a.remove();
      a = btn(false); a.dataset.inHeader = '2'; a.style.margin = '0 0 0 8px';
      top.firstElementChild.after(a);
      return;
    }
    const out = [...document.querySelectorAll('button,a')].find((b) => b.id !== 'nxHome' && /^(Sign out|تسجيل الخروج)$/.test((b.textContent || '').trim()) && b.offsetParent !== null);
    let a = document.getElementById('nxHome');
    if (out) {
      if (a && a.dataset.inHeader === '1' && a.nextElementSibling === out) return;
      if (a) a.remove();
      a = btn(false); a.dataset.inHeader = '1';
      out.parentNode.insertBefore(a, out);
      return;
    }
    if (!a) document.body.appendChild(btn(true));
  };
  const add = () => { place(); new MutationObserver(() => { clearTimeout(add.t); add.t = setTimeout(place, 150); }).observe(document.body, { childList: true, subtree: true }); };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', add); else add();
})();
