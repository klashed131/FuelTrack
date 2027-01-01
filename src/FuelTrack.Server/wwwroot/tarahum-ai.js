/* Tarahum AI in Tarahum Nexus and Tarahum BMS - v0.19.0 (asked by Faraz Moula, 1 Jan 2027).
   The same Tarahum AI as in Tarahum Logistics (the same sign-in). For the super user it is a full assistant: developer helper,
   problem checker and adviser for both apps; any action it suggests is done only after he presses it and says OK.
   (c) 2027 Faraz Moula. All rights reserved. */
(() => {
  'use strict';
  if (window.__tarahumAi || window.top !== window) return;   // once, and never inside a Settings card
  window.__tarahumAi = 1;
  const page = /^\/bms/.test(location.pathname) ? 'bms' : 'nexus';
  const store = () => (localStorage.getItem('ft_remember') === '0' ? sessionStorage : localStorage);
  const token = () => store().getItem('ft_access') || localStorage.getItem('ft_access') || sessionStorage.getItem('ft_access');
  const AR = () => (localStorage.getItem('ft_lang') === 'ar' || document.documentElement.dir === 'rtl');
  const T = (en, ar) => (AR() ? ar : en);
  const esc = (v) => String(v ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const md = (t) => esc(t).replace(/\*\*(.+?)\*\*/g, '<b>$1</b>').replace(/`([^`]+)`/g, '<code>$1</code>').replace(/^[-•] (.+)$/gm, '<span class="tx-li">• $1</span>').replace(/\n/g, '<br>');
  const SCREENS = { home: '#/me', trips: '#/trips', 'fuel-bills': '#/bills', topups: '#/topups', allowance: '#/allowance', statement: '#/me', 'my-performance': '#/performance',
    leaderboard: '#/performance?t=top', fleet: '#/fleet', 'fleet-donors': '#/fleet?t=donors', 'fleet-drivers': '#/fleet?t=drivers&v=perf', warehouse: '#/fleet?t=warehouse', car: '#/cars', help: '#/me', notifications: '#/me' };
  const history = [];
  let busy = false, open = false;

  async function api(path, opt = {}) {
    const go = () => fetch(path, { method: opt.method || 'GET', headers: { 'Content-Type': 'application/json', Authorization: 'Bearer ' + token() }, body: opt.body ? JSON.stringify(opt.body) : undefined });
    let r = await go();
    const rf = store().getItem('ft_refresh');
    if (r.status === 401 && rf) {
      const x = await fetch('/api/auth/refresh', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ refreshToken: rf }) });
      if (x.ok) { const t = await x.json(); store().setItem('ft_access', t.accessToken); store().setItem('ft_refresh', t.refreshToken); r = await go(); }
    }
    const j = r.status === 204 ? null : await r.json().catch(() => null);
    if (!r.ok) throw new Error(j?.message || T('Tarahum AI is not available right now.', 'ذكاء تراحم غير متاح الآن.'));
    return j;
  }

  const css = document.createElement('style');
  css.textContent = `
  #txBtn{position:fixed;bottom:22px;inset-inline-end:22px;z-index:2147483000;display:flex;align-items:center;gap:9px;border:0;cursor:pointer;border-radius:999px;padding:11px 18px 11px 12px;
    font:700 14.5px 'Plus Jakarta Sans',Inter,system-ui,sans-serif;color:#fff;background:linear-gradient(135deg,#313c6f,#4a5899);box-shadow:0 14px 30px -12px rgba(49,60,111,.75)}
  #txBtn:hover{transform:translateY(-2px)}#txBtn img{width:26px;height:26px}
  #txPanel{position:fixed;bottom:84px;inset-inline-end:22px;z-index:2147483000;width:min(420px,calc(100vw - 24px));height:min(620px,calc(100vh - 120px));display:none;flex-direction:column;
    background:#fff;border:1px solid #e3e6ef;border-radius:22px;box-shadow:0 30px 70px -30px rgba(15,23,42,.55);overflow:hidden;font:14.5px/1.55 'Plus Jakarta Sans',Inter,'IBM Plex Sans Arabic',system-ui,sans-serif;color:#1c2550}
  #txPanel.on{display:flex}
  #txPanel .tx-h{display:flex;align-items:center;gap:10px;padding:14px 16px;background:linear-gradient(135deg,#313c6f,#4a5899);color:#fff}
  #txPanel .tx-h img{width:30px;height:30px}#txPanel .tx-h b{font-size:15.5px}#txPanel .tx-h small{display:block;opacity:.8;font-size:12px}
  #txPanel .tx-h button{margin-inline-start:auto;background:rgba(255,255,255,.15);border:0;color:#fff;border-radius:10px;width:32px;height:32px;cursor:pointer;font-size:16px}
  #txPanel .tx-m{flex:1;overflow:auto;padding:14px;display:flex;flex-direction:column;gap:10px;background:#fafbfd}
  #txPanel .tx-b{max-width:88%;padding:10px 13px;border-radius:16px;white-space:normal;word-wrap:break-word}
  #txPanel .tx-b.me{align-self:flex-end;background:#313c6f;color:#fff;border-end-end-radius:6px}
  #txPanel .tx-b.ai{align-self:flex-start;background:#fff;border:1px solid #e6e9f2;border-end-start-radius:6px}
  #txPanel .tx-b code{background:#f1f5f9;border-radius:5px;padding:0 4px;font-size:13px}#txPanel .tx-li{display:block}
  #txPanel .tx-acts{display:flex;flex-wrap:wrap;gap:6px;margin-top:8px}
  #txPanel .tx-chip{border:1px solid #dfe3ee;background:#fff;border-radius:999px;padding:5px 11px;font:600 12.5px inherit;cursor:pointer;color:#1c2550;text-decoration:none}
  #txPanel .tx-chip.act{border-color:#c9a36a;background:#fffaf0}#txPanel .tx-chip.done{background:#ecfdf5;color:#065f46;border-color:#a7f3d0;cursor:default}
  #txPanel .tx-f{display:flex;gap:8px;padding:10px;border-top:1px solid #eef0f6;background:#fff}
  #txPanel textarea{flex:1;resize:none;border:1px solid #dfe3ee;border-radius:14px;padding:10px 12px;font:inherit;max-height:120px;min-height:44px}
  #txPanel .tx-send{border:0;border-radius:14px;padding:0 16px;font:700 14px inherit;color:#fff;background:#313c6f;cursor:pointer}
  #txPanel .tx-dots i{display:inline-block;width:6px;height:6px;margin:0 2px;border-radius:50%;background:#94a3b8;animation:txd 1s infinite}#txPanel .tx-dots i:nth-child(2){animation-delay:.15s}#txPanel .tx-dots i:nth-child(3){animation-delay:.3s}
  @keyframes txd{50%{opacity:.2;transform:translateY(-3px)}}
  @media(max-width:560px){#txBtn span{display:none}#txBtn{padding:11px}#txPanel{bottom:78px;inset-inline-end:12px}}`;
  document.head.appendChild(css);

  const btn = document.createElement('button');
  btn.id = 'txBtn'; btn.type = 'button';
  btn.innerHTML = `<img src="/img/nexus-mark.svg?v=3" alt=""><span>${T('Tarahum AI', 'ذكاء تراحم')}</span>`;
  const panel = document.createElement('section');
  panel.id = 'txPanel'; panel.dir = AR() ? 'rtl' : 'ltr';
  panel.innerHTML = `<div class="tx-h"><img src="/img/nexus-mark.svg?v=3" alt=""><div><b>${T('Tarahum AI', 'ذكاء تراحم')}</b><small>${T('Ask anything', 'اسأل أي شيء')}</small></div><button type="button" id="txX" aria-label="Close">✕</button></div>
    <div class="tx-m" id="txM"></div><form class="tx-f" id="txF"><textarea id="txQ" rows="1" placeholder="${T('Type your question…', 'اكتب سؤالك…')}"></textarea><button class="tx-send">${T('Send', 'إرسال')}</button></form>`;
  const mount = () => { if (!document.body) return setTimeout(mount, 100); document.body.append(btn, panel); show(); };
  const show = () => { btn.style.display = token() ? '' : 'none'; if (!token()) panel.classList.remove('on'); };
  setInterval(show, 3000);
  mount();

  const label = (a) => a.kind === 'check_now' ? T('Check both apps now', 'افحص البرنامجين الآن') : a.kind === 'resolve_all' ? T('Mark all problems resolved', 'وضع علامة تم الحل على كل المشكلات') : T('Mark resolved', 'تم الحل') + ': ' + (a.title || '');
  function draw() {
    const box = panel.querySelector('#txM');
    box.innerHTML = (history.length ? '' : `<div class="tx-b ai">${T('Hello! How can I help?', 'مرحباً! كيف أساعدك؟')}</div>`) + history.map((m, i) => `<div class="tx-b ${m.role === 'user' ? 'me' : 'ai'}" dir="auto">${md(m.text)}
      ${m.actions && m.actions.length ? `<div class="tx-acts">${m.actions.map((a, j) => `<button type="button" class="tx-chip act ${a.done ? 'done' : ''}" data-act="${i}:${j}" ${a.done ? 'disabled' : ''}>${a.done ? '✓' : '⚡'} ${esc(label(a))}</button>`).join('')}</div>` : ''}
      ${m.screens && m.screens.length ? `<div class="tx-acts">${m.screens.filter((s) => SCREENS[s]).map((s) => `<a class="tx-chip" href="/logistics/${SCREENS[s]}" target="_blank">${esc(s.replace(/-/g, ' '))} →</a>`).join('')}</div>` : ''}
      ${m.followUps && m.followUps.length && i === history.length - 1 ? `<div class="tx-acts">${m.followUps.map((f) => `<button type="button" class="tx-chip" data-q="${esc(f)}">${esc(f)}</button>`).join('')}</div>` : ''}</div>`).join('')
      + (busy ? '<div class="tx-b ai"><span class="tx-dots"><i></i><i></i><i></i></span></div>' : '');
    box.scrollTop = box.scrollHeight;
    box.querySelectorAll('[data-q]').forEach((b) => (b.onclick = () => send(b.dataset.q)));
    box.querySelectorAll('[data-act]').forEach((b) => (b.onclick = () => act(b)));
  }
  async function send(text) {
    text = String(text || '').trim(); if (!text || busy) return;
    history.push({ role: 'user', text }); busy = true; draw();
    let m;
    try {
      const r = await api('/api/assistant/chat', { method: 'POST', body: { question: text, history: history.slice(0, -1).slice(-12).map((x) => ({ role: x.role === 'user' ? 'user' : 'ai', text: x.text })), lang: AR() ? 'ar' : 'en', page } });
      m = { role: 'ai', text: r.answer || '', followUps: r.followUps || [], screens: r.screens || [], actions: r.actions || [] };
    } catch (e) { m = { role: 'ai', text: e.message }; }
    busy = false; history.push(m); draw();
  }
  async function act(b) {
    const [i, j] = b.dataset.act.split(':').map(Number);
    const a = history[i]?.actions?.[j]; if (!a || a.done) return;
    if (!confirm(T('Do this now?', 'هل تريد تنفيذ هذا الآن؟') + '\n\n' + label(a))) return;
    b.disabled = true;
    try {
      if (a.kind === 'check_now') await api('/api/problems/check-now', { method: 'POST' });
      else if (a.kind === 'resolve_all') await api('/api/problems/resolve-all', { method: 'POST' });
      else if (a.kind === 'resolve') await api(`/api/problems/${a.id}/resolve`, { method: 'POST' });
      a.done = true; draw();
    } catch (e) { alert(e.message); b.disabled = false; }
  }
  btn.onclick = () => { open = !open; panel.classList.toggle('on', open); panel.dir = AR() ? 'rtl' : 'ltr'; if (open) { draw(); setTimeout(() => panel.querySelector('#txQ').focus(), 50); } };
  panel.querySelector('#txX').onclick = () => { open = false; panel.classList.remove('on'); };
  panel.querySelector('#txF').onsubmit = (e) => { e.preventDefault(); const q = panel.querySelector('#txQ'); const v = q.value; q.value = ''; send(v); };
  panel.querySelector('#txQ').addEventListener('keydown', (e) => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); panel.querySelector('#txF').requestSubmit(); } });
})();
