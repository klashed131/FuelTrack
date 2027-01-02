/* Tarahum AI in Tarahum BMS and Tarahum Nexus - v0.20.0 (asked by Faraz Moula, 1 Jan 2027).
   This is exactly the Tarahum Logistics assistant (same button, questions, voice, live call, files, tables, reminders and
   options): it runs in a see-through window over the page. This page tells it which screen is open and what the screen
   shows, so it can read the page and help; only the part of the window the chat uses takes clicks.
   (c) 2027 Faraz Moula. All rights reserved. */
(() => {
  'use strict';
  if (window.__tarahumAi || window.top !== window) return;   // once, and never inside a Settings card
  window.__tarahumAi = 1;
  const isBms = /^\/bms(\/|$)/.test(location.pathname) || !!document.querySelector('meta[name="bms-interface-build"]');
  const signed = () => !!(localStorage.getItem('ft_access') || sessionStorage.getItem('ft_access'));
  let frame = null, ready = false, lastKey = '';

  // BMS: open a screen (asked by Tarahum AI, or ?open=<screen> when opened from Tarahum Logistics)
  function openBms(view) {
    if (!view) return;
    const go = () => {
      if (typeof window.navigate === 'function' && document.getElementById('app')) { try { window.navigate(view); } catch (_) { } return true; }
      if (typeof window.navigateStaff === 'function') { try { window.navigateStaff(view === 'distribution' ? 'eligibility' : view); } catch (_) { } return true; }
      return false;
    };
    let n = 0; const t = setInterval(() => { if (go() || ++n > 40) clearInterval(t); }, 300);
  }
  if (isBms) { const o = new URLSearchParams(location.search).get('open'); if (o && /^[A-Za-z]+$/.test(o)) openBms(o); }

  function page() {
    if (isBms) {
      let v = 'dashboard';
      try { if (typeof view !== 'undefined' && view) v = String(view); else if (/mobile/.test(location.pathname)) v = 'distribution'; } catch (_) { }
      return 'bms:' + v;
    }
    const h = location.hash.replace(/^#/, '');
    return h.startsWith('settings') ? 'nexus-settings-' + (h.split('/')[1] || 'health') : 'nexus';
  }
  function screen() {
    const root = document.querySelector(isBms ? '#content, main, #app' : '#m') || document.body;
    const title = (document.getElementById('pageTitle') || document.querySelector('h1, h2') || {}).textContent || document.title;
    let text = '';
    try {
      const parts = [];
      root.querySelectorAll('h1,h2,h3,h4,label,th,td,p,li,button,.kpi,.num,.chip,.badge,.notice,.msg,input,select,textarea').forEach((e) => {
        if (!e.offsetParent || e.closest('#txFrame')) return;
        let t = '';
        if (e.tagName === 'INPUT' || e.tagName === 'TEXTAREA') { const ty = (e.type || '').toLowerCase(); if (ty === 'password' || ty === 'hidden') return; const l = e.getAttribute('aria-label') || e.placeholder || e.name || ''; t = `[field ${l}: ${ty === 'checkbox' || ty === 'radio' ? (e.checked ? 'ticked' : 'not ticked') : (e.value || 'empty')}]`; }
        else if (e.tagName === 'SELECT') t = `[choice ${e.getAttribute('aria-label') || e.name || ''}: ${e.options[e.selectedIndex]?.text || ''}]`;
        else if (e.tagName === 'BUTTON') t = `[button ${e.textContent.trim()}]`;
        else if (!e.querySelector('h1,h2,h3,h4,p,li,td,th,label,div')) t = e.textContent.trim();
        if (t) parts.push(t.replace(/\s+/g, ' ').slice(0, 300));
      });
      text = [...new Set(parts)].join('\n').slice(0, 7000);
    } catch (_) { text = (root.innerText || '').slice(0, 7000); }
    return { title: String(title).trim().slice(0, 120), text };
  }
  function send(extra = {}) {
    if (!frame || !ready) return;
    const s = screen(), p = page(), key = p + '|' + s.text.length + '|' + s.title;
    if (key === lastKey && !extra.open) return; lastKey = key;
    frame.contentWindow.postMessage({ t: 'tai-page', page: p, title: s.title, text: s.text, ...extra }, location.origin);
  }
  function mount() {
    if (frame || !signed() || !document.body) return;
    frame = document.createElement('iframe');
    frame.id = 'txFrame'; frame.title = 'Tarahum AI';
    frame.setAttribute('allow', 'microphone; autoplay; clipboard-write');
    frame.src = '/logistics/?nxembed=ai&app=' + (isBms ? 'bms' : 'nexus') + '#/me';
    frame.style.cssText = 'position:fixed;inset:0;width:100%;height:100%;border:0;background:transparent;color-scheme:normal;z-index:2147483000;clip-path:inset(100%);pointer-events:auto';
    frame.setAttribute('allowtransparency', 'true');
    document.body.appendChild(frame);
    // v0.21.4 (asked 2 Jan 2027): room at the bottom of the page so the Tarahum AI button never covers the last buttons or text
    if (!document.getElementById('txRoom')) { const st = document.createElement('style'); st.id = 'txRoom'; st.textContent = 'html body{padding-bottom:max(96px,env(safe-area-inset-bottom))!important}'; document.head.appendChild(st); }
  }
  function unmount() { if (frame) { frame.remove(); frame = null; ready = false; lastKey = ''; } }
  window.addEventListener('message', (e) => {
    if (e.origin !== location.origin || !frame || e.source !== frame.contentWindow || !e.data) return;
    const d = e.data;
    if (d.t === 'tai-ready') { ready = true; send(); }
    else if (d.t === 'tai-box') {
      if (!d.r) { frame.style.clipPath = 'inset(100%)'; return; }
      const W = frame.clientWidth || document.documentElement.clientWidth, H = frame.clientHeight || document.documentElement.clientHeight, pad = 12;   // the layer's own size (not counting a scrollbar)
      const t = Math.max(0, d.r.t - pad), l = Math.max(0, d.r.l - pad), r = Math.max(0, W - d.r.r - pad), b = Math.max(0, H - d.r.b - pad);
      frame.style.clipPath = `inset(${t}px ${r}px ${b}px ${l}px)`;
    } else if (d.t === 'tai-go' && isBms) openBms(d.view);
  });
  document.addEventListener('mousedown', () => { if (frame && ready) frame.contentWindow.postMessage({ t: 'tai-outside' }, location.origin); }, true);   // like Logistics: a click outside closes the chat
  setInterval(() => { if (signed()) { mount(); send(); } else unmount(); }, 1500);
  window.addEventListener('hashchange', () => setTimeout(send, 300));
  if (document.readyState !== 'loading') mount(); else document.addEventListener('DOMContentLoaded', mount);
})();
