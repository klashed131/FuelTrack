// v0.16 (agreed with Faraz Moula, 25 Dec 2026): "My performance" for every role, the monthly leaderboard, About Tarahum
// in Settings, and the Tarahum AI chat on every page. (c) 2026 Faraz Moula. All rights reserved.
NAV.splice(NAV.findIndex((n) => n.id === 'me') + 1, 0, { id: 'performance', label: 'My performance' });
ROUTES.performance = pagePerformance;
ICON.performance = '<path d="M12 3l2.6 5.3 5.9.9-4.3 4.1 1 5.8L12 16.4 6.8 19.1l1-5.8L3.5 9.2l5.9-.9z"/>';

const PERF_TONE = { good: '#16a34a', ok: '#d97706', bad: '#dc2626', info: '#4f46e5' };
const toneOf = (p) => (p == null ? 'info' : p >= 85 ? 'good' : p >= 60 ? 'ok' : 'bad');
const monthName = (m) => new Date(m + '-15T00:00:00Z').toLocaleDateString(LANG === 'ar' ? 'ar-AE' : 'en-GB', { month: 'long', year: 'numeric' });

/** One person's performance (any role), from /api/me/performance or /api/performance/person/{id}. */
function myPerfHtml(p, withName = false) {
  const ROLE = { Driver: tr('Driver'), Helper: tr('Helper'), Supervisor: tr('Supervisor'), Staff: tr('Staff') };
  const sc = p.score;
  const head = `<div class="pf-h">${withName ? `<span class="pf-av lg">${esc((p.name || '?').split(/\s+/).slice(0, 2).map((x) => x[0]).join(''))}</span>` : ''}
    <div style="flex:1"><h3>${esc(withName ? p.name : tr('My performance'))}</h3><div class="small muted">${esc(ROLE[p.role] || p.role)} · ${fmtDate(p.from + 'T08:00:00Z')} – ${fmtDate(p.to + 'T08:00:00Z')}${p.rank ? ` · <b>${tr('Rank')} ${p.rank} ${tr('of')} ${p.of}</b>` : ''}</div></div>
    ${p.role !== 'Staff' ? `<div class="pf-score" style="--c:${PERF_TONE[toneOf(sc)]}"><b>${sc ?? '—'}</b><span>${esc(tr(p.rating))}</span></div>` : ''}</div>`;
  const sum = p.summary?.length ? `<div class="pf-sec"><h4>${tr('Summary')}</h4><ul class="pf-sum">${p.summary.map((x) => `<li>${esc(x)}</li>`).join('')}</ul></div>` : '';
  const tips = p.tips?.length ? `<div class="pf-sec mp-tips"><h4>💡 ${tr('How to do better')}</h4><ul class="pf-sum">${p.tips.map((x) => `<li>${esc(tr(x))}</li>`).join('')}</ul>
      <button class="sm" data-askai="${esc(tr('How can I improve my score? Give me a plan for this month.'))}">✦ ${tr('Ask Tarahum AI for a plan')}</button></div>` : '';
  const parts = p.parts?.length ? `<div class="pf-sec"><h4>${tr('How the score is made')}</h4><div class="ap-bars">${p.parts.map((x) => `<div class="ap-bar"><div class="ap-l"><b>${esc(tr(x.label))}</b><small>${x.weight}% · ${esc(tr(x.meaning))}</small></div>
      <div class="ap-t"><i style="width:${x.points ?? 0}%;background:${PERF_TONE[toneOf(x.points)]}"></i></div><div class="ap-v"><b>${x.points == null ? tr('no data') : x.points + ' / 100'}</b></div>
      <div class="ap-c">${x.points == null ? '' : `<span class="ap-vd ${toneOf(x.points)}">${tr(x.points >= 85 ? 'Good' : x.points >= 60 ? 'Fair' : 'Low')}</span>`}</div></div>`).join('')}</div></div>` : '';
  const ind = p.indicators?.length ? `<div class="pf-sec"><h4>${tr('Key figures')}</h4><div class="table-wrap"><table><tbody>${p.indicators.map((x) => `<tr><td><b>${esc(tr(x.label))}</b>${x.note ? `<div class="small muted">${esc(tr(x.note))}</div>` : ''}</td>
      <td class="num"><b>${esc(x.value)}</b>${x.team ? `<div class="small muted">${esc(x.team)}</div>` : ''}</td><td style="width:20px"><span class="mp-dot" style="background:${PERF_TONE[x.tone] || PERF_TONE.info}"></span></td></tr>`).join('')}</tbody></table></div></div>` : '';
  const trend = p.trend?.length ? `<div class="pf-sec"><h4>${tr('Score, last 6 months')}</h4><div class="ap-bars">${p.trend.map((t) => `<div class="ap-bar"><div class="ap-l"><b>${esc(monthName(t.month))}</b></div>
      <div class="ap-t"><i style="width:${t.score || 0}%;background:${PERF_TONE[toneOf(t.score)]}"></i></div><div class="ap-v"><b>${t.score ?? '—'}</b></div><div class="ap-c"></div></div>`).join('')}</div></div>` : '';
  return `<div class="card pf-det">${head}${tips}${parts}${ind}${sum}${trend}</div>`;
}
function wireMyPerf(root) {
  $$('[data-askai]', root).forEach((b) => b.onclick = () => openTarahumAi(b.dataset.askai));
}

async function pagePerformance(el, id, q) {
  const tab = q.get('t') || 'me';
  const month = q.get('m') || new Date(Date.now() + 4 * 3600000).toISOString().slice(0, 7);
  const months = [...Array(6)].map((_, k) => { const d = new Date(month + '-15T00:00:00Z'); d.setUTCMonth(d.getUTCMonth() - k); return d.toISOString().slice(0, 7); });
  const from = month + '-01', to = (() => { const d = new Date(month + '-15T00:00:00Z'); d.setUTCMonth(d.getUTCMonth() + 1, 0); return d.toISOString().slice(0, 10); })();
  el.innerHTML = `<div class="page-head"><div><h1>${tr('My performance')}</h1><div class="muted">${tr('Your score, what it is made of, and how to do better')}</div></div><div class="spacer"></div>
      <select id="mpM">${[new Date(Date.now() + 4 * 3600000).toISOString().slice(0, 7), ...months.slice(1)].filter((v, i, a) => a.indexOf(v) === i).map((m) => `<option value="${m}" ${m === month ? 'selected' : ''}>${esc(monthName(m))}</option>`).join('')}</select></div>
    <div class="tabs" style="margin-bottom:12px"><button data-t="me" class="${tab === 'me' ? 'active' : ''}">${tr('Me')}</button><button data-t="top" class="${tab === 'top' ? 'active' : ''}">${tr('Top of the month')}</button></div>
    <div id="mpBox"><div class="fx-loading"><span class="spin"></span></div></div>`;
  const go = (patch) => { const p = new URLSearchParams({ t: tab, m: month, ...patch }); location.hash = '#/performance?' + p.toString(); };
  $$('[data-t]', el).forEach((b) => b.onclick = () => go({ t: b.dataset.t }));
  $('#mpM', el).onchange = (e) => go({ m: e.target.value });
  const box = $('#mpBox', el);
  if (tab === 'me') {
    const p = await api(`/api/me/performance?from=${from}&to=${to}`);
    box.innerHTML = myPerfHtml(p);
    wireMyPerf(box);
    return;
  }
  const r = await api(`/api/performance/leaderboard?month=${month}`);
  const medal = (i) => ['🥇', '🥈', '🥉'][i] || `${i + 1}.`;
  const list = (title, rows, count, mine) => `<div class="card lb"><h3>${tr(title)}</h3>${rows.length ? `<ol class="lb-l">${rows.map((x, i) => `<li><span class="lb-m">${medal(i)}</span><b>${esc(x.name)}</b><span class="lb-s" style="color:${PERF_TONE[toneOf(x.score)]}">${x.score}</span></li>`).join('')}</ol>` : `<div class="empty">${tr('No scores yet this month.')}</div>`}
      ${mine ? `<div class="lb-me">${tr('You are')} <b>${mine}</b> ${tr('of')} ${count}</div>` : ''}</div>`;
  box.innerHTML = `<div class="lb-grid">${list('Top drivers', r.drivers, r.driversCount, r.myDriverRank)}${list('Top helpers', r.helpers, r.helpersCount, r.myHelperRank)}${list('Top supervisors', r.supervisors, r.supervisorsCount, r.mySupervisorRank)}</div>
    <div class="small muted" style="margin-top:8px">${tr('Scores are worked out from the system each month. Ask Tarahum AI what yours is made of and how to improve it.')}</div>`;
}

// ---------------------------------------------------------------- About Tarahum + supervisor score (Settings)
const _pageSettings0 = pageSettings;
ROUTES.settings = async function pageSettingsAbout(el, id, q) {
  await _pageSettings0(el, id, q);
  if (!isAdmin() || $('#aboutCard')) return;
  const a = await api('/api/about').catch(() => ({ en: '', ar: '', supervisorWeights: 'A' }));
  const card = document.createElement('div');
  card.className = 'card'; card.id = 'aboutCard';
  card.innerHTML = `<h2>✦ ${tr('About Tarahum (for Tarahum AI)')}</h2>
    <p class="small muted">${tr('Tarahum AI answers questions about the foundation ONLY from this text: who we are, our purpose, the GM and Chairman, services, departments, contacts, working hours and rules. Write it once; staff can then ask the chat.')}</p>
    <label class="small">English</label><textarea id="abEn" rows="9" style="width:100%" placeholder="${esc(tr('e.g. Tarahum Charity Foundation is a UAE charity based in Dubai. Our purpose is ... Chairman: ... General Manager: ... Services: ... Contact: ...'))}">${esc(a.en)}</textarea>
    <label class="small" style="margin-top:8px;display:block">العربية</label><textarea id="abAr" rows="7" dir="rtl" style="width:100%">${esc(a.ar)}</textarea>
    <h3 style="margin-top:14px">${tr("Supervisors' score")}</h3>
    <select id="abW"><option value="A" ${a.supervisorWeights !== 'B' ? 'selected' : ''}>${tr('Team results 30% · planning 25% · response 20% · follow-up 15% · data quality 10%')}</option>
      <option value="B" ${a.supervisorWeights === 'B' ? 'selected' : ''}>${tr('Team results 40% · planning 25% · response 15% · follow-up 10% · data quality 10%')}</option></select>
    <div style="margin-top:10px"><button class="primary" id="abSave">${tr('Save')}</button></div>`;
  $('#content').appendChild(card);
  $('#abSave').onclick = (e) => runBusy(e.currentTarget, async () => {
    await api('/api/admin/about', { method: 'PUT', body: { en: $('#abEn').value, ar: $('#abAr').value, supervisorWeights: $('#abW').value } });
    toast(tr('Saved'), 'ok');
  });
};

// ---------------------------------------------------------------- Tarahum AI chat (every page)
const AI_SCREENS = {
  home: ['#/me', 'Start page'], trips: ['#/trips', 'My trips'], 'fuel-bills': ['#/bills', 'Fuel bills'], topups: ['#/topups', 'Top-up requests'],
  allowance: ['#/allowance', 'Vehicle allowance'], statement: ['#/me', 'My fuel statement'], 'my-performance': ['#/performance', 'My performance'],
  leaderboard: ['#/performance?t=top', 'Top of the month'], fleet: ['#/fleet', 'Fleet'], 'fleet-donors': ['#/fleet?t=donors', 'Donors'],
  'fleet-drivers': ['#/fleet?t=drivers&v=perf', 'Drivers and helpers'], warehouse: ['#/fleet?t=warehouse', 'Warehouse'], car: ['#/cars', 'Cars'],
  help: ['#/me', 'Help'], settings: ['#/settings', 'Settings'], problems: ['#/problems', 'Problems'], notifications: ['#/me', 'Notifications'],
};
const AI_CHAT = { history: [] };
function mountTarahumAi() {
  if (!S.access || !S.me || $('#taiBtn')) return;
  const b = document.createElement('button');
  b.id = 'taiBtn'; b.className = 'tai-btn'; b.innerHTML = `✦ <span>${tr('Tarahum AI')}</span>`;
  b.onclick = () => openTarahumAi();
  document.body.appendChild(b);
}
function openTarahumAi(ask) {
  let p = $('#taiPanel');
  if (!p) {
    p = document.createElement('div');
    p.id = 'taiPanel'; p.className = 'tai-panel';
    p.innerHTML = `<div class="tai-h"><b>✦ ${tr('Tarahum AI')}</b><span class="small muted">${tr('Ask anything – about your work, the app or Tarahum')}</span><span style="flex:1"></span>
        <button class="ghost sm" id="taiNew" title="${esc(tr('New chat'))}">↺</button><button class="ghost sm" id="taiX" aria-label="Close">✕</button></div>
      <div class="tai-msgs" id="taiMsgs"></div>
      <form class="tai-in" id="taiForm"><textarea id="taiQ" rows="1" placeholder="${esc(tr('Type your question…'))}"></textarea><button class="primary" type="submit">${tr('Send')}</button></form>
      <div class="tai-foot">${tr('Tarahum Logistics · developed by Faraz Moula')}</div>`;
    document.body.appendChild(p);
    $('#taiX').onclick = () => p.classList.remove('open');
    $('#taiNew').onclick = () => { AI_CHAT.history = []; drawAi(); };
    const q = $('#taiQ');
    q.onkeydown = (e) => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); $('#taiForm').requestSubmit(); } };
    $('#taiForm').onsubmit = (e) => { e.preventDefault(); const t = q.value.trim(); if (t) { q.value = ''; sendAi(t); } };
    drawAi();
  }
  // v0.16.2: first questions made for this person (role, weakest part of the score)
  if (!AI_CHAT.starters) api(`/api/assistant/starters?lang=${LANG}`).then((x) => { AI_CHAT.starters = x; drawAi(); }).catch(() => { AI_CHAT.starters = [tr('How am I doing this month?')]; drawAi(); });
  p.classList.add('open');
  if (ask) sendAi(ask); else setTimeout(() => $('#taiQ')?.focus(), 50);
}
function drawAi(busy = false) {
  const box = $('#taiMsgs'); if (!box) return;
  const start = !AI_CHAT.history.length ? `<div class="tai-hi"><b>${tr('Hello')} ${esc((S.me?.fullName || '').split(' ')[0])} 👋</b><div class="small muted">${tr('Try:')}</div>
      ${(AI_CHAT.starters || []).map((x) => `<button class="tai-chip" data-q="${esc(x)}">${esc(x)}</button>`).join('') || '<span class="spin"></span>'}</div>` : '';
  box.innerHTML = start + AI_CHAT.history.map((m) => `<div class="tai-m ${m.role}"><div class="tai-b">${m.role === 'ai' ? fmtAi(m.text) : esc(m.text)}</div>
      ${m.screens?.length ? `<div class="tai-acts">${m.screens.filter((s) => AI_SCREENS[s]).map((s) => `<a class="tai-go" href="${AI_SCREENS[s][0]}">${esc(tr(AI_SCREENS[s][1]))} →</a>`).join('')}</div>` : ''}
      ${m.followUps?.length ? `<div class="tai-acts">${m.followUps.map((f) => `<button class="tai-chip" data-q="${esc(f)}">${esc(f)}</button>`).join('')}</div>` : ''}</div>`).join('')
    + (busy ? `<div class="tai-m ai"><div class="tai-b"><span class="spin"></span> ${tr('Thinking…')}</div></div>` : '');
  $$('[data-q]', box).forEach((b) => b.onclick = () => sendAi(b.dataset.q));
  box.scrollTop = box.scrollHeight;
}
function fmtAi(t) {
  return esc(t).replace(/\*\*(.+?)\*\*/g, '<b>$1</b>').replace(/\*(.+?)\*/g, '<i>$1</i>').replace(/^[-•] (.*)$/gm, '<li>$1</li>')
    .replace(/(<li>.*<\/li>\n?)+/g, (m) => `<ul>${m.replace(/\n/g, '')}</ul>`).replace(/\n/g, '<br>');
}
async function sendAi(text) {
  AI_CHAT.history.push({ role: 'me', text });
  drawAi(true);
  try {
    const r = await api('/api/assistant/chat', { method: 'POST', body: { question: text, history: AI_CHAT.history.slice(0, -1).map((m) => ({ role: m.role, text: m.text })), lang: LANG } });
    AI_CHAT.history.push({ role: 'ai', text: r.answer, followUps: r.followUps, screens: r.screens });
  } catch (e) { AI_CHAT.history.push({ role: 'ai', text: e.message || tr('Tarahum AI is not available right now.') }); }
  drawAi();
}
/** v0.16.0: Tarahum AI only for a signed-in person, never on the sign-in page; signing out (or another person signing in)
 *  removes the chat and its conversation from the screen and from memory. */
function unmountTarahumAi() {
  AI_CHAT.history = []; AI_CHAT.owner = null; AI_CHAT.starters = null;
  $('#taiBtn')?.remove(); $('#taiPanel')?.remove();
}
function aiGuard() {
  const signedIn = !!S.access && !!S.me && !location.hash.startsWith('#/login') && !document.querySelector('.login2');
  if (!signedIn) { unmountTarahumAi(); return; }
  if (AI_CHAT.owner && AI_CHAT.owner !== S.me.id) unmountTarahumAi();   // another person signed in
  AI_CHAT.owner = S.me.id;
  mountTarahumAi();
}
const _afterRender0 = typeof afterRender === 'function' ? afterRender : null;
afterRender = function () { if (_afterRender0) _afterRender0(); aiGuard(); };
const _renderLogin0 = renderLogin;
renderLogin = function (...a) { unmountTarahumAi(); return _renderLogin0(...a); };
const _logout0 = logout;
logout = function (...a) { unmountTarahumAi(); return _logout0(...a); };
window.addEventListener('hashchange', aiGuard);
setInterval(aiGuard, 2000);
