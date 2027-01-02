// v0.16 (agreed with Faraz Moula, 25 Dec 2026): "My performance" for every role, the monthly leaderboard, About Tarahum
// in Settings, and the Tarahum AI chat on every page. (c) 2026 Faraz Moula. All rights reserved.
NAV.splice(NAV.findIndex((n) => n.id === 'me') + 1, 0, { id: 'performance', label: 'My performance', inNexus: true });   // v0.20.2: in Tarahum Nexus
ROUTES.performance = pagePerformance;
ICON.performance = '<path d="M12 3l2.6 5.3 5.9.9-4.3 4.1 1 5.8L12 16.4 6.8 19.1l1-5.8L3.5 9.2l5.9-.9z"/>';

const PERF_TONE = { good: '#16a34a', ok: '#d97706', bad: '#dc2626', info: '#4f46e5' };
const toneOf = (p) => (p == null ? 'info' : p >= 85 ? 'good' : p >= 60 ? 'ok' : 'bad');
const monthName = (m) => new Date(m + '-15T00:00:00Z').toLocaleDateString(LANG === 'ar' ? 'ar-AE' : 'en-GB', { month: 'long', year: 'numeric' });

/** One person's performance (any role), from /api/me/performance or /api/performance/person/{id}. */
function myPerfHtml(p, withName = false) {
  const ROLE = { Driver: tr('Driver'), Helper: tr('Helper'), Supervisor: tr('Supervisor'), Staff: tr('Staff'), Manager: tr('Manager') };
  const sc = p.score;
  const head = `<div class="pf-h">${withName ? `<span class="pf-av lg">${esc((p.name || '?').split(/\s+/).slice(0, 2).map((x) => x[0]).join(''))}</span>` : ''}
    <div style="flex:1"><h3>${esc(withName ? p.name : tr('My performance'))}</h3><div class="small muted">${esc(ROLE[p.role] || p.role)} · ${fmtDate(p.from + 'T08:00:00Z')} – ${fmtDate(p.to + 'T08:00:00Z')}${p.rank ? ` · <b>${tr('Rank')} ${p.rank} ${tr('of')} ${p.of}</b>` : ''}</div></div>
    ${p.role !== 'Staff' ? `<div class="pf-score" style="--c:${PERF_TONE[toneOf(sc)]}"><b>${sc ?? '—'}</b><span>${esc(tr(p.rating))}</span></div>` : ''}</div>`;
  const sum = p.summary?.length ? `<div class="pf-sec"><h4>${tr('Summary')}</h4><ul class="pf-sum">${p.summary.map((x) => `<li>${esc(x)}</li>`).join('')}</ul></div>` : '';
  const tips = p.tips?.length ? `<div class="pf-sec mp-tips"><h4>💡 ${tr('How to do better')}</h4><ul class="pf-sum">${p.tips.map((x) => `<li>${esc(tr(x))}</li>`).join('')}</ul>
      <div class="pf-plan" data-aiplan="${esc((p.to || '') + (withName ? ':' + (p.id || p.name) : ''))}"${withName ? ` data-aiq="${esc(`Write a short, practical plan (4-6 points) for ${p.name}, ${ROLE[p.role] || p.role}${(p.parts || []).some((x) => x.key === 'vtodo') ? ' (primary vehicle inspector: his job is vehicle care only, not donor planning or the warehouse)' : (p.parts || []).some((x) => x.key === 'supteam') ? ' (head of supervisors)' : ''}, to raise the performance score this month. Use only the parts listed below. Score ${sc ?? 'none'} (${p.rating}). How the score is made: ${(p.parts || []).map((x) => `${x.label} ${x.points ?? 'no data'}/100 (weight ${x.weight}%)`).join('; ')}. Key figures: ${(p.indicators || []).map((x) => `${x.label}: ${x.value}`).join('; ')}. Tips already shown: ${(p.tips || []).join(' ')} Do not repeat the tips word for word; focus on the weakest parts.`)}"` : ''}><span class="spin"></span> ${tr(withName ? 'Tarahum AI is making a plan…' : 'Tarahum AI is making your plan for this month…')}</div></div>` : '';
  const parts = p.parts?.length ? `<div class="pf-sec"><h4>${tr('How the score is made')}</h4><div class="ap-bars">${p.parts.map((x) => `<div class="ap-bar"><div class="ap-l"><b>${esc(tr(x.label))}</b><small>${x.weight}% · ${esc(tr(x.meaning))}</small></div>
      <div class="ap-t"><i style="width:${x.points ?? 0}%;background:${PERF_TONE[toneOf(x.points)]}"></i></div><div class="ap-v"><b>${x.points == null ? tr('no data') : x.points + ' / 100'}</b></div>
      <div class="ap-c">${x.points == null ? '' : `<span class="ap-vd ${toneOf(x.points)}">${tr(x.points >= 85 ? 'Good' : x.points >= 60 ? 'Fair' : 'Low')}</span>`}</div></div>`).join('')}</div></div>` : '';
  const ind = p.indicators?.length ? `<div class="pf-sec"><h4>${tr('Key figures')}</h4><div class="table-wrap"><table><tbody>${p.indicators.map((x) => `<tr><td><b>${esc(tr(x.label))}</b>${x.note ? `<div class="small muted">${esc(tr(x.note))}</div>` : ''}</td>
      <td class="num"><b>${esc(x.value)}</b>${x.team ? `<div class="small muted">${esc(x.team)}</div>` : ''}</td><td style="width:20px"><span class="mp-dot" style="background:${PERF_TONE[x.tone] || PERF_TONE.info}"></span></td></tr>`).join('')}</tbody></table></div></div>` : '';
  const trend = p.trend?.length ? `<div class="pf-sec"><h4>${tr('Score, last 6 months')}</h4><div class="ap-bars">${p.trend.map((t) => `<div class="ap-bar"><div class="ap-l"><b>${esc(monthName(t.month))}</b></div>
      <div class="ap-t"><i style="width:${t.score || 0}%;background:${PERF_TONE[toneOf(t.score)]}"></i></div><div class="ap-v"><b>${t.score ?? '—'}</b></div><div class="ap-c"></div></div>`).join('')}</div></div>` : '';
  // v0.17.86 (agreed 31 Dec 2026): KPI card - what was reached against the target
  const kpi = p.kpis?.length ? `<div class="pf-sec"><h4>${tr('KPIs')}</h4>${kpiTable(p.kpis)}</div>` : '';
  return `<div class="card pf-det">${head}${kpi}${tips}${parts}${ind}${sum}${trend}</div>`;
}
function kpiTable(kpis) {
  return `<div class="table-wrap"><table><thead><tr><th>${tr('KPI')}</th><th class="num">${tr('Reached')}</th><th class="num">${tr('Target')}</th><th style="width:150px"></th></tr></thead><tbody>${kpis.map((k) => `<tr>
    <td><b>${esc(tr(k.label))}</b>${k.note ? `<div class="small muted">${esc(tr(k.note))}</div>` : ''}</td><td class="num"><b>${esc(k.actual)}</b></td><td class="num">${esc(tr(k.target))}</td>
    <td><div class="ap-t"><i style="width:${k.points ?? 0}%;background:${PERF_TONE[k.tone] || PERF_TONE.info}"></i></div><span class="small" style="color:${PERF_TONE[k.tone] || PERF_TONE.info}">${k.points == null ? tr('no target yet') : k.points >= 85 ? tr('On target') : k.points >= 60 ? tr('Close') : tr('Below target')}</span></td></tr>`).join('')}</tbody></table></div>`;
}
function wireMyPerf(root) {
  $$('[data-askai]', root).forEach((b) => b.onclick = () => openTarahumAi(b.dataset.askai));
  // v0.17.16 (agreed 27 Dec 2026): the plan is made by itself (kept for the day in this browser)
  $$('[data-aiplan]', root).forEach(async (box) => {
    // v0.17.26: also for someone else's score (managers, supervisors): made by itself, no button
    const q = box.dataset.aiq || tr('How can I improve my score? Give me a plan for this month.');
    let hq = 0; for (const ch of q) hq = (hq * 31 + ch.charCodeAt(0)) | 0;   // v0.17.28: a new plan when the score's parts change (e.g. a new role)
    const key = `aiplan:${new Date(Date.now() + 4 * 3600000).toISOString().slice(0, 10)}:${box.dataset.aiplan}:${LANG}:${hq}`;
    const show = (t) => { box.innerHTML = `<div class="pf-plan-h">✦ ${tr(box.dataset.aiq ? 'Plan from Tarahum AI' : 'Your plan from Tarahum AI')}</div><div class="pf-plan-b">${fmtAi(t)}</div>
      <button class="sm" data-more>${tr('Ask Tarahum AI more')}</button>`; $('[data-more]', box).onclick = () => openTarahumAi(); };
    let cached = null; try { cached = sessionStorage.getItem(key); } catch { }
    if (cached) return show(cached);
    try {
      const r = await api('/api/assistant/chat', { method: 'POST', body: { question: q, history: [], lang: LANG, page: 'performance' } });
      try { sessionStorage.setItem(key, r.answer); } catch { }
      show(r.answer);
    } catch (e) { box.innerHTML = `<button class="sm" data-askai="${esc(q)}">✦ ${tr('Ask Tarahum AI for a plan')}</button>`; $('[data-askai]', box).onclick = () => openTarahumAi(q); }
  });
}

async function pagePerformance(el, id, q) {
  const tab = q.get('t') || 'me';
  const month = q.get('m') || new Date(Date.now() + 4 * 3600000).toISOString().slice(0, 7);
  const months = [...Array(6)].map((_, k) => { const d = new Date(month + '-15T00:00:00Z'); d.setUTCMonth(d.getUTCMonth() - k); return d.toISOString().slice(0, 7); });
  const from = month + '-01', to = (() => { const d = new Date(month + '-15T00:00:00Z'); d.setUTCMonth(d.getUTCMonth() + 1, 0); return d.toISOString().slice(0, 10); })();
  el.innerHTML = `<div class="page-head"><div><h1>${tr('My performance')}</h1><div class="muted">${tr('Your score, what it is made of, and how to do better')}</div></div><div class="spacer"></div>
      <select id="mpM">${[new Date(Date.now() + 4 * 3600000).toISOString().slice(0, 7), ...months.slice(1)].filter((v, i, a) => a.indexOf(v) === i).map((m) => `<option value="${m}" ${m === month ? 'selected' : ''}>${esc(monthName(m))}</option>`).join('')}</select></div>
    <div class="tabs" style="margin-bottom:12px"><button data-t="me" class="${tab === 'me' ? 'active' : ''}">${tr('Me')}</button><button data-t="top" class="${tab === 'top' ? 'active' : ''}">${tr('Top of the month')}</button>${isAdmin() || isRole('Manager', 'ProcurementManager') ? `<button data-t="kpi" class="${tab === 'kpi' ? 'active' : ''}">${tr('Department KPIs')}</button>` : ''}</div>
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
  if (tab === 'kpi') {   // v0.17.86: the department KPI dashboard
    let d; try { d = await api(`/api/performance/department?from=${from}&to=${to}`); } catch (e) { box.innerHTML = `<div class="card empty">${esc(e.message)}</div>`; return; }
    const on = d.kpis.filter((k) => k.points >= 85).length, withT = d.kpis.filter((k) => k.points != null).length;
    box.innerHTML = `<div class="grid-tiles" style="display:grid;grid-template-columns:repeat(auto-fit,minmax(170px,1fr));gap:10px;margin-bottom:12px">
        <div class="card" style="margin:0"><div class="small muted">${tr("Team's average score")}</div><b style="font-size:26px;color:${PERF_TONE[toneOf(d.team.avg)]}">${d.team.avg != null ? Math.round(d.team.avg) : '—'}</b><div class="small muted">${d.team.scored} ${tr('people with a score')}</div></div>
        <div class="card" style="margin:0"><div class="small muted">${tr('KPIs on target')}</div><b style="font-size:26px">${on} / ${withT}</b><div class="small muted">${tr('Targets: the last 3 months, same number of days')}</div></div>
        ${d.team.groups.map((g) => `<div class="card" style="margin:0"><div class="small muted">${esc(tr(g.name))}</div><b style="font-size:22px;color:${PERF_TONE[toneOf(g.avg)]}">${g.avg != null ? Math.round(g.avg) : '—'}</b><div class="small muted">${g.count} ${tr('people')}</div></div>`).join('')}</div>
      <div class="card"><h3 style="margin-top:0">${tr('Department KPIs')} <span class="small muted">${fmtDate(d.from + 'T08:00:00Z')} – ${fmtDate(d.to + 'T08:00:00Z')}</span></h3>${kpiTable(d.kpis)}</div>`;
    return;
  }
  const r = await api(`/api/performance/leaderboard?month=${month}`);
  const medal = (i) => ['🥇', '🥈', '🥉'][i] || `${i + 1}.`;
  const list = (title, rows, count, mine) => `<div class="card lb"><h3>${tr(title)}</h3>${rows.length ? `<ol class="lb-l">${rows.map((x, i) => `<li><span class="lb-m">${medal(i)}</span><b>${esc(x.name)}</b><span class="lb-s" style="color:${PERF_TONE[toneOf(x.score)]}">${x.score}</span></li>`).join('')}</ol>` : `<div class="empty">${tr('No scores yet this month.')}</div>`}
      ${mine ? `<div class="lb-me">${tr('You are')} <b>${mine}</b> ${tr('of')} ${count}</div>` : ''}</div>`;
  box.innerHTML = `<div class="lb-grid">${list('Top drivers', r.drivers, r.driversCount, r.myDriverRank)}${list('Top helpers', r.helpers, r.helpersCount, r.myHelperRank)}${r.supervisorsCount ? list('Top supervisors', r.supervisors, r.supervisorsCount, r.mySupervisorRank) : ''}${r.staffCount ? list('Top warehouse and section staff', r.staff, r.staffCount, r.myStaffRank) : ''}${r.managers?.length ? list('Manager', r.managers, 0, null) : ''}</div>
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
  allowance: ['#/allowance', 'Vehicle allowance'], statement: ['#/me', 'My fuel statement'], 'my-performance': ['/nexus#performance', 'My performance'],
  leaderboard: ['/nexus#performance/t%3Dtop', 'Top of the month'], fleet: ['#/fleet', 'Fleet'], 'fleet-donors': ['#/fleet?t=donors', 'Donors'],
  'fleet-drivers': ['#/fleet?t=drivers&v=perf', 'Drivers and helpers'], warehouse: ['#/fleet?t=warehouse', 'Warehouse'], car: ['#/cars', 'Cars'],
  help: ['#/me', 'Help'], settings: ['/nexus#settings', 'Nexus Settings'], problems: ['/nexus#settings/health', 'Nexus Settings – Health'], notifications: ['#/me', 'Notifications'],
  // v0.20.0: Tarahum BMS screens (the BMS page opens them; from Logistics they open BMS on that screen)
  'bms-dashboard': ['/bms/?open=dashboard', 'BMS overview'], 'bms-households': ['/bms/?open=households', 'BMS beneficiaries'], 'bms-new': ['/bms/?open=new', 'Register beneficiary'],
  'bms-distribution': ['/bms/?open=distribution', 'Distribution desk'], 'bms-records': ['/bms/?open=records', 'Distribution records'],
  'bms-eligibilityChecks': ['/bms/?open=eligibilityChecks', 'Eligibility check records'], 'bms-reports': ['/bms/?open=reports', 'BMS reports'], 'bms-completeness': ['/bms/?open=completeness', 'Data completeness'],
};
const AI_CHAT = { history: [] };
// ---------------------------------------------------------------- v0.17.16 (agreed with Faraz Moula, 27 Dec 2026)
// Tarahum AI knows the page, tab and record on screen; questions about that page pop up beside the button; it makes reports,
// drafts notifications (sent only after Send), listens to voice and can read answers aloud in the chosen voice.
// It introduces itself once, at the start of a new chat: written for a typed question, spoken for a spoken one.
const AI_PREF = (() => { try { return JSON.parse(localStorage.getItem('ft_ai_pref') || '{}'); } catch { return {}; } })();
// v0.17.16b: the Tarahum emblem with a turning light ring is Tarahum AI's face (button, header, answers, thinking)
const taiLogo = (cls = '') => `<i class="tai-logo ${cls}"><b><img src="img/emblem.png" alt=""></b></i>`;
const TAI_ICON = {
  live: '<svg viewBox="0 0 24 24" width="17" height="17" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M4 10v4M8 7v10M12 4v16M16 7v10M20 10v4"/></svg>',
  min: '<svg viewBox="0 0 24 24" width="17" height="17" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M6 17h12"/></svg>',
  max: '<svg viewBox="0 0 24 24" width="17" height="17" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M15 4h5v5M9 20H4v-5M20 4l-6 6M4 20l6-6"/></svg>',
  rest: '<svg viewBox="0 0 24 24" width="17" height="17" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M14 10h5M14 10V5M10 14H5M10 14v5M14 10l6-6M10 14l-6 6"/></svg>',
  set: '<svg viewBox="0 0 24 24" width="17" height="17" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 6h10M18 6h2M4 12h4M12 12h8M4 18h12M20 18h0"/><circle cx="16" cy="6" r="2"/><circle cx="10" cy="12" r="2"/><circle cx="18" cy="18" r="2"/></svg>',
  neu: '<svg viewBox="0 0 24 24" width="17" height="17" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 20h9"/><path d="M16.5 3.5a2.1 2.1 0 0 1 3 3L7 19l-4 1 1-4z"/></svg>',
  x: '<svg viewBox="0 0 24 24" width="17" height="17" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round"><path d="M6 6l12 12M18 6L6 18"/></svg>',
  mic: '<svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5 11a7 7 0 0 0 14 0M12 18v3"/></svg>',
  stop: '<svg viewBox="0 0 24 24" width="18" height="18"><rect x="6" y="6" width="12" height="12" rx="2.5" fill="currentColor"/></svg>',
  send: '<svg viewBox="0 0 24 24" width="19" height="19" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M5 12h13M13 6l6 6-6 6"/></svg>',
  say: '<svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 9v6h4l5 4V5L8 9z"/><path d="M16.5 8.5a5 5 0 0 1 0 7"/></svg>',
  copy: '<svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="2"><rect x="8" y="8" width="12" height="12" rx="2"/><path d="M16 8V5a1 1 0 0 0-1-1H5a1 1 0 0 0-1 1v10a1 1 0 0 0 1 1h3"/></svg>',
};
function aiSavePref() { try { localStorage.setItem('ft_ai_pref', JSON.stringify(AI_PREF)); } catch { } }
function aiPage() { if (window.__taiHost) return window.__taiHost.page || 'nexus'; return (location.hash || '#/').slice(2) || 'home'; }
function aiRecord() { if (window.__taiHost) return window.__taiHost.text ? 'screen:' + window.__taiHost.title + '\n' + window.__taiHost.text : null; return S.aiRecord && S.aiRecord.page === aiPage().split('?')[0] ? S.aiRecord.key : null; }
function mountTarahumAi() {
  if (!S.access || !S.me || $('#taiBtn')) return;
  const b = document.createElement('button');
  b.id = 'taiBtn'; b.className = 'tai-btn'; b.innerHTML = `${taiLogo('fab')}<span>${tr('Tarahum AI')}</span>`;
  b.onclick = () => openTarahumAi();
  document.body.appendChild(b);
  aiBubbles();
}
// the questions that pop up beside the button (like a shop's "Ask" corner); × hides them for this page until the next visit
async function aiBubbles() {
  const page = aiPage(), key = page.split('&')[0];
  $('#taiPop')?.remove();
  if (!$('#taiBtn') || $('#taiPanel')?.classList.contains('open') || (AI_CHAT.hidPop || {})[key]) return;
  // v0.21.4 (asked 2 Jan 2027): the questions cover the page - shown once per page per visit, and they fade away by themselves
  try { if (sessionStorage.getItem('tai-pop:' + key)) return; sessionStorage.setItem('tai-pop:' + key, '1'); } catch { }
  AI_CHAT.popFor = key;
  let q = (AI_CHAT.pageStarters || {})[key];
  if (!q) { try { q = await api(`/api/assistant/starters?lang=${LANG}&page=${encodeURIComponent(page)}`); } catch { return; } (AI_CHAT.pageStarters ||= {})[key] = q; }
  if (AI_CHAT.popFor !== key || $('#taiPanel')?.classList.contains('open') || !q?.length) return;
  const pop = document.createElement('div'); pop.id = 'taiPop'; pop.className = 'tai-pop';
  pop.innerHTML = `<button class="tai-pop-x" aria-label="${esc(tr('Close'))}"><svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round"><path d="M6 6l12 12M18 6L6 18"/></svg></button>` + q.slice(0, 2).map((x, i) => `<button class="tai-pop-q" style="animation-delay:${0.15 + i * 0.18}s" data-q="${esc(x)}">${esc(x)}</button>`).join('');
  document.body.appendChild(pop);
  $('.tai-pop-x', pop).onclick = () => { (AI_CHAT.hidPop ||= {})[key] = true; pop.classList.add('out'); setTimeout(() => pop.remove(), 250); };
  $$('[data-q]', pop).forEach((x) => x.onclick = () => { pop.remove(); openTarahumAi(x.dataset.q); });
  setTimeout(() => { if (pop.isConnected && !pop.matches(':hover')) { pop.classList.add('out'); setTimeout(() => pop.remove(), 250); } }, 7000);
}
function openTarahumAi(ask) {
  let p = $('#taiPanel');
  $('#taiPop')?.remove();
  if (!p) {
    p = document.createElement('div');
    p.id = 'taiPanel'; p.className = 'tai-panel';
    p.innerHTML = `<div class="tai-h"><i class="tai-aurora"></i>${taiLogo('lg')}<div class="tai-ht"><b>${tr('Tarahum AI')}</b><span class="small" id="taiSub"><i class="tai-live"></i>${tr('Ask anything')}</span></div>
        <div class="tai-hb">${aiIsDev() ? `<button class="tai-ib tai-dev" id="taiDev" title="${esc(tr('Developer mode'))}">🛠</button>` : ''}<button class="tai-ib" id="taiSet" title="${esc(tr('Voice'))}">${TAI_ICON.set}</button><button class="tai-ib" id="taiNew" title="${esc(tr('New chat'))}">${TAI_ICON.neu}</button><button class="tai-ib" id="taiMin" title="${esc(tr('Minimize'))}">${TAI_ICON.min}</button><button class="tai-ib" id="taiMax" title="${esc(tr('Maximize'))}">${TAI_ICON.max}</button><button class="tai-ib" id="taiX" aria-label="Close">${TAI_ICON.x}</button></div></div>
      <div class="tai-set" id="taiSetBox" hidden></div>
      <div class="tai-msgs" id="taiMsgs"></div>
      <form class="tai-in" id="taiForm"><button type="button" class="tai-mic live" id="taiLive2" title="${esc(tr('Live voice call'))}">${TAI_ICON.live}</button><button type="button" class="tai-mic" id="taiMic" title="${esc(tr('Speak'))}">${TAI_ICON.mic}</button><button type="button" class="tai-mic" id="taiAtt" title="${esc(tr('Attach a photo or PDF'))}" aria-label="${esc(tr('Attach a photo or PDF'))}">📎</button><input type="file" id="taiFile" accept="image/*,application/pdf" multiple hidden>
        <div class="tai-files" id="taiFiles" hidden></div><textarea id="taiQ" rows="1" placeholder="${esc(tr('Type or speak your question…'))}"></textarea><button class="tai-send" type="submit" title="${esc(tr('Send'))}">${TAI_ICON.send}</button></form>
      <div class="tai-foot">${window.__taiHost?.app === 'bms' ? 'Tarahum BMS' : window.__taiHost ? 'Tarahum Nexus' : 'Tarahum Logistics'}</div>`;
    document.body.appendChild(p);
    $('#taiX').onclick = () => { p.classList.remove('open'); aiStopSpeak(); setTimeout(aiBubbles, 400); };
    $('#taiNew').onclick = () => { AI_CHAT.history = []; AI_CHAT.introduced = false; aiStopSpeak(); drawAi(); };
    // v0.17.20: maximize (big window, remembered) and minimize (only the header stays; tap it to open again)
    const setMax = (on) => { p.classList.toggle('max', on); p.classList.remove('min'); $('#taiMax').innerHTML = on ? TAI_ICON.rest : TAI_ICON.max; $('#taiMax').title = tr(on ? 'Restore' : 'Maximize'); try { localStorage.setItem('taiMax', on ? '1' : ''); } catch { } };
    try { if (localStorage.getItem('taiMax') === '1') setMax(true); } catch { }
    $('#taiMax').onclick = (e) => { e.stopPropagation(); setMax(!p.classList.contains('max')); };
    $('#taiMin').onclick = (e) => { e.stopPropagation(); p.classList.toggle('min'); $('#taiMin').title = tr(p.classList.contains('min') ? 'Open' : 'Minimize'); };
    $('.tai-h', p).addEventListener('click', (e) => { if (p.classList.contains('min') && !e.target.closest('.tai-ib')) { p.classList.remove('min'); $('#taiMin').title = tr('Minimize'); } });
    $('#taiSet').onclick = () => aiSettings();
    if ($('#taiDev')) $('#taiDev').onclick = (e) => { e.stopPropagation(); AI_CHAT.dev = !AI_CHAT.dev; $('#taiDev').classList.toggle('on', AI_CHAT.dev); $('#taiSub').innerHTML = AI_CHAT.dev ? '🛠 ' + tr('Developer mode – I work on the code of both apps') : `<i class="tai-live"></i>${tr('Ask anything')}`; };
    $('#taiMsgs').addEventListener('mousedown', () => aiSettings(false)); $('#taiQ').addEventListener('focus', () => aiSettings(false));
    $('#taiMic').onclick = () => aiMic();
    $('#taiLive2').onclick = () => aiLive();
    const q = $('#taiQ');
    q.oninput = () => { q.style.height = 'auto'; q.style.height = Math.min(120, q.scrollHeight) + 'px'; };
    q.onkeydown = (e) => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); $('#taiForm').requestSubmit(); } };
    $('#taiForm').onsubmit = (e) => { e.preventDefault(); const t = q.value.trim(); if (t || AI_CHAT.files?.length) { q.value = ''; q.style.height = ''; sendAi(t); } };
    // v0.17.32: photos and PDFs (vehicle papers, bills, fines, ENOC statement, a donor list) - also pasted screenshots
    const addFiles = (list) => { AI_CHAT.files = [...(AI_CHAT.files || []), ...[...list].filter((f) => /^image\/|pdf$/.test(f.type) && f.size < 12e6)].slice(0, 3); aiFilesDraw(); };
    $('#taiAtt').onclick = () => $('#taiFile').click();
    $('#taiFile').onchange = (e) => { addFiles(e.target.files); e.target.value = ''; };
    q.addEventListener('paste', (e) => { const fs = [...(e.clipboardData?.files || [])]; if (fs.length) { e.preventDefault(); addFiles(fs); } });
  }
  // questions for the page on screen, plus one general one
  const page = aiPage(), key = page.split('&')[0];
  if (AI_CHAT.startersFor !== key) {
    AI_CHAT.startersFor = key; AI_CHAT.starters = (AI_CHAT.pageStarters || {})[key] || null;
    if (!AI_CHAT.starters) api(`/api/assistant/starters?lang=${LANG}&page=${encodeURIComponent(page)}`).then((x) => { AI_CHAT.starters = x; (AI_CHAT.pageStarters ||= {})[key] = x; drawAi(); })
      .catch(() => { AI_CHAT.starters = [tr('How am I doing this month?')]; drawAi(); });
  }
  drawAi();
  p.classList.add('open');
  if (ask) sendAi(ask); else setTimeout(() => $('#taiQ')?.focus(), 50);
}
function drawAi(busy = false) {
  const box = $('#taiMsgs'); if (!box) return;
  const start = !AI_CHAT.history.length ? `<div class="tai-hi"><div class="tai-hello">${taiLogo('xl')}<div><b>${tr('Hello')} ${esc((S.me?.fullName || '').split(' ')[0])} 👋</b>
        <div class="small muted">${tr("Answers, reports, messages, translation – type, tap 🎤, or start a live call.")}</div></div></div>
      <div class="small muted" style="margin-top:4px">${tr('Try:')}</div>
      ${(AI_CHAT.starters || []).map((x, i) => `<button class="tai-chip in" style="animation-delay:${i * 0.07}s" data-q="${esc(x)}">${esc(x)}</button>`).join('') || '<span class="tai-dots"><i></i><i></i><i></i></span>'}</div>` : '';
  box.innerHTML = start + AI_CHAT.history.map((m, i) => `<div class="tai-m ${m.role}${m.fresh ? ' in' : ''}">
      ${m.role === 'ai' ? taiLogo('sm') : ''}<div class="tai-mc"><div class="tai-b" dir="auto">${m.role === 'ai' ? fmtAi(m.text) : esc(m.text)}${m.voice ? ' <span class="tai-vtag">🎤</span>' : ''}</div>
      ${m.role === 'ai' && m.text ? `<div class="tai-tools"><button class="tai-tb" data-say="${i}" title="${esc(tr('Listen'))}">${TAI_ICON.say}</button><button class="tai-tb" data-copy="${i}" title="${esc(tr('Copy'))}">${TAI_ICON.copy}</button></div>` : ''}
      ${m.table ? aiTableHtml(m.table, i) : ''}
      ${m.notify ? aiNotifyHtml(m.notify, i) : ''}
      ${m.work ? aiWorkHtml(m.work) : ''}${m.reminder ? aiReminderHtml(m.reminder) : ''}${m.donors ? aiDonorsHtml(m.donors, i) : ''}${m.file ? aiFileHtml(m.file, i) : ''}
      ${m.actions?.length ? aiActionsHtml(m.actions, i) : ''}
      ${m.dev ? devHtml(m, i) : ''}
      ${m.screens?.length ? `<div class="tai-acts">${m.screens.filter((s) => AI_SCREENS[s]).map((s) => `<a class="tai-go" href="${AI_SCREENS[s][0]}">${esc(tr(AI_SCREENS[s][1]))} →</a>`).join('')}</div>` : ''}
      ${m.followUps?.length && i === AI_CHAT.history.length - 1 ? `<div class="tai-acts">${m.followUps.map((f) => `<button class="tai-chip" dir="auto" data-q="${esc(f)}">${esc(f)}</button>`).join('')}</div>` : ''}</div></div>`).join('')
    + (busy ? `<div class="tai-m ai in">${taiLogo('sm busy')}<div class="tai-mc"><div class="tai-b tai-typing"><span class="tai-dots"><i></i><i></i><i></i></span> <span class="small muted">${esc(busy === 'voice' ? tr('Listening to your voice…') : tr('Thinking…'))}</span></div></div></div>` : '');
  AI_CHAT.history.forEach((m) => { m.fresh = false; });
  $$('[data-q]', box).forEach((b) => b.onclick = () => sendAi(b.dataset.q));
  $$('[data-aiact]', box).forEach((b) => b.onclick = () => aiDoAction(b));
  $$('[data-devdiff]', box).forEach((b) => b.onclick = () => devDiff(AI_CHAT.history[+b.dataset.devdiff]));
  $$('[data-devapply]', box).forEach((b) => b.onclick = () => devApply(AI_CHAT.history[+b.dataset.devapply], b));
  $$('[data-devundo]', box).forEach((b) => b.onclick = () => devUndo(AI_CHAT.history[+b.dataset.devundo], b));
  $$('[data-say]', box).forEach((b) => b.onclick = () => aiSpeak(AI_CHAT.history[+b.dataset.say].text, false, null, b));
  $$('[data-copy]', box).forEach((b) => b.onclick = () => { navigator.clipboard?.writeText(AI_CHAT.history[+b.dataset.copy].text); toast(tr('Copied'), 'ok'); });
  $$('[data-tsort]', box).forEach((th) => th.onclick = () => { const m = AI_CHAT.history[+th.dataset.m]; const c = +th.dataset.tsort; m.sort = { c, d: m.sort?.c === c ? !m.sort.d : true }; drawAi(); });
  $$('[data-texp]', box).forEach((ph) => { const m = AI_CHAT.history[+ph.dataset.texp]; exportButtons(ph, async () => aiTableModel(m.table)); });
  $$('[data-nsend]', box).forEach((b) => b.onclick = () => aiSendNotify(+b.dataset.nsend, b));
  $$('[data-dpick]', box).forEach((c) => c.onchange = () => { const [i, k] = c.dataset.dpick.split(':').map(Number); AI_CHAT.history[i].donors.pick[k] = c.checked; });
  $$('[data-dadd]', box).forEach((b) => b.onclick = () => aiAddDonors(+b.dataset.dadd, b));
  $$('[data-ffile]', box).forEach((b) => b.onclick = () => aiFileIt(+b.dataset.ffile, b));
  const vs = $$('select[id^="ffVeh"]', box);
  if (vs.length) (AI_CHAT.vehs ||= api('/api/care/vehicles').then((r) => (r.vehicles || r || []))).then((list) => vs.forEach((sel) => { if (sel.options.length < 2) sel.innerHTML += list.map((v) => `<option value="${v.id}">${esc(v.plate)} · ${esc(v.name || '')}</option>`).join(''); })).catch(() => { });
  $$('[data-nrm]', box).forEach((b) => b.onclick = () => { const [i, k] = b.dataset.nrm.split(':').map(Number); AI_CHAT.history[i].notify.to.splice(k, 1); drawAi(); });
  box.scrollTop = box.scrollHeight;
}
function aiRows(m) {
  const t = m.table, rows = [...t.rows];
  if (m.sort) rows.sort((a, b) => { const x = a[m.sort.c], y = b[m.sort.c]; const nx = typeof x === 'number', ny = typeof y === 'number';
    const c = x == null ? 1 : y == null ? -1 : nx && ny ? x - y : String(x).localeCompare(String(y)); return m.sort.d ? -c : c; });
  return rows;
}
function aiTableHtml(t, i) {
  const m = AI_CHAT.history[i], rows = aiRows(m);
  const num = (v) => typeof v === 'number' ? v.toLocaleString(undefined, { maximumFractionDigits: 2 }) : esc(v ?? '');
  const totals = t.columns.map((c, k) => k > 0 && rows.length > 1 && rows.every((r) => r[k] == null || typeof r[k] === 'number') && !/date|due|per km|points|year/i.test(c) && /AED|Trips|Days|Collected|available|Fines$|L$|km/.test(c)
    ? rows.reduce((a, r) => a + (r[k] || 0), 0) : null);
  return `<div class="tai-rep in"><div class="tai-rep-h"><div><b>📊 ${esc(t.title)}</b><div class="small muted">${esc(t.subtitle || '')} · ${rows.length} ${tr('rows')}</div></div><span class="tai-exp" data-texp="${i}"></span></div>
    <div class="tai-rep-t"><table><thead><tr>${t.columns.map((c, k) => `<th data-tsort="${k}" data-m="${i}">${esc(tr(c))}${m.sort?.c === k ? (m.sort.d ? ' ▼' : ' ▲') : ''}</th>`).join('')}</tr></thead>
    <tbody>${rows.slice(0, 200).map((r) => `<tr>${r.map((v) => `<td class="${typeof v === 'number' ? 'num' : ''}">${num(v)}</td>`).join('')}</tr>`).join('') || `<tr><td colspan="${t.columns.length}" class="muted">${tr('Nothing found for this period.')}</td></tr>`}</tbody>
    ${totals.some((x) => x != null) ? `<tfoot><tr>${totals.map((x, k) => `<td class="num">${k === 0 ? `<b>${tr('Total')}</b>` : x == null ? '' : `<b>${num(Math.round(x * 100) / 100)}</b>`}</td>`).join('')}</tr></tfoot>` : ''}</table></div>
    ${rows.length > 200 ? `<div class="small muted">${tr('Showing 200 rows here; the PDF and Excel have all of them.')}</div>` : ''}</div>`;
}
function aiTableModel(t) {
  const m = AI_CHAT.history.find((x) => x.table === t) || { table: t };
  const rows = aiRows(m);
  return { title: t.title, subtitle: t.subtitle, lang: LANG, fileName: t.title,
    sections: [{ heading: t.title, columns: t.columns.map((c) => ({ h: tr(c) })), rows: rows.map((r) => ({ cells: r })) }],
    note: tr('Made by Tarahum AI from the system data.') };
}
function aiNotifyHtml(n, i) {
  if (n.sent) return `<div class="tai-note sent in">✓ ${tr('Sent to')} ${n.sent} ${tr(n.sent === 1 ? 'person' : 'people')}</div>`;
  return `<div class="tai-note in"><div class="tai-note-h">🔔 ${tr('Notification draft')} <span class="small muted">${tr('– not sent yet')}</span></div>
    <div class="tai-to">${n.to.length ? n.to.map((x, k) => `<span class="tai-person">${esc(x.name)} <button data-nrm="${i}:${k}" title="${esc(tr('Remove'))}">✕</button></span>`).join('')
      : `<span class="small" style="color:#b91c1c">${tr('Nobody found for')} "${esc((n.asked || []).join(', '))}". ${tr('Write the full name and ask again.')}</span>`}</div>
    <input class="tai-nt" data-ntitle="${i}" value="${esc(n.title)}"><textarea class="tai-nx" data-ntext="${i}" rows="3">${esc(n.text)}</textarea>
    <div class="row" style="justify-content:flex-end;gap:6px"><button class="sm" data-nrm-all="${i}" onclick="this.closest('.tai-note').remove()">${tr('Cancel')}</button><button class="sm primary" data-nsend="${i}" ${n.to.length ? '' : 'disabled'}>${tr('Send')} (${n.to.length})</button></div></div>`;
}
async function aiSendNotify(i, btn) {
  const m = AI_CHAT.history[i], n = m.notify;
  n.title = $(`[data-ntitle="${i}"]`)?.value || n.title; n.text = $(`[data-ntext="${i}"]`)?.value || n.text;
  btn.disabled = true; btn.innerHTML = '<span class="spin"></span>';
  try { const r = await api('/api/assistant/notify', { method: 'POST', body: { to: n.to.map((x) => x.id), title: n.title, text: n.text } }); n.sent = r.sent; drawAi(); }
  catch (e) { toast(e.message, 'err'); btn.disabled = false; btn.textContent = tr('Send'); }
}
// ---- v0.17.32 (agreed 28 Dec 2026): Tarahum AI saves the day's work, reminders and notes, makes donor lists and files documents
function aiFilesDraw() {
  const el = $('#taiFiles'); if (!el) return;
  const fs = AI_CHAT.files || [];
  el.hidden = !fs.length;
  el.innerHTML = fs.map((f, k) => `<span class="tai-fchip">${/pdf$/.test(f.type) ? '📄' : '🖼️'} ${esc(f.name.slice(0, 28))}<button type="button" data-frm="${k}" aria-label="${esc(tr('Remove'))}">×</button></span>`).join('');
  $$('[data-frm]', el).forEach((b) => b.onclick = () => { AI_CHAT.files.splice(+b.dataset.frm, 1); aiFilesDraw(); });
}
function aiWorkHtml(w) {
  const v = (k) => k.kind === 'check' ? (k.value > 0 ? '✓' : '—') : (k.value ?? 0);
  return `<div class="tai-rep in"><b>✅ ${tr('Saved to your daily work')}</b> <span class="small muted">${fmtDate(w.date + 'T08:00:00Z')}</span>
    <ul class="small" style="margin:6px 0 4px 18px">${(w.kpis || []).map((k) => `<li>${esc(LANG === 'ar' && k.labelAr ? k.labelAr : k.label)}: <b>${v(k)}</b></li>`).join('')}</ul>
    <a class="tai-go" href="#/me?work=${w.date}">${tr('Open the daily form')} →</a></div>`;
}
function aiReminderHtml(r) {
  return `<div class="tai-rep in"><b>${r.remindUtc ? '⏰ ' + tr('Reminder set') : '📝 ' + tr('Note saved')}</b>${r.remindUtc ? ` · ${fmtDT(r.remindUtc)}` : ''}<div class="small">${esc(r.text)}${r.onName ? ` · <b>${esc(r.onName)}</b>` : ''}</div></div>`;
}
function aiDonorsHtml(d, i) {
  if (d.added) return `<div class="tai-rep in"><b>✅ ${d.added} ${tr('donors added for')} ${fmtDate(d.date + 'T08:00:00Z')}</b> <a class="tai-go" href="#/fleet?t=donors&date=${d.date}">${tr('Open donors')} →</a></div>`;
  return `<div class="tai-rep in"><b>📋 ${tr('Donor list')}</b> · ${d.list.length} ${tr('donors')}
    <div class="row" style="gap:6px;margin:6px 0;flex-wrap:wrap"><label class="small">${tr('Date')} <input type="date" id="dnDate${i}" value="${d.date}"></label>
      <span class="small">${tr('Driver')}: <b>${esc(d.driverName || d.asked || tr('not given yet'))}</b></span></div>
    <div class="tai-rep-t"><table><thead><tr><th></th><th>${tr('Donor')}</th><th>${tr('Phone')}</th><th>${tr('Area')}</th><th>${tr('Items')}</th></tr></thead><tbody>
    ${d.list.map((x, k) => `<tr><td><input type="checkbox" data-dpick="${i}:${k}" ${d.pick[k] ? 'checked' : ''} style="width:auto"></td><td>${esc(x.name)}${x.mapLink ? ' 📍' : ''}</td><td>${esc(x.phone || '')}</td><td>${esc(x.address || '')}</td><td class="small">${esc(x.items || '')}</td></tr>`).join('')}</tbody></table></div>
    <div class="row" style="justify-content:flex-end;margin-top:6px"><button class="sm primary" data-dadd="${i}">${tr('Add the ticked donors')}</button></div></div>`;
}
async function aiAddDonors(i, btn) {
  const d = AI_CHAT.history[i].donors;
  d.date = $(`#dnDate${i}`)?.value || d.date;
  const list = d.list.filter((_, k) => d.pick[k]);
  if (!list.length) return toast(tr('Tick at least one donor.'), 'err');
  btn.disabled = true; btn.innerHTML = '<span class="spin"></span>';
  let n = 0;
  for (const [k, x] of list.entries()) {
    try { await api('/api/fleet/jobs', { method: 'POST', body: { date: d.date, driverId: d.driverId || null, donorName: x.name, donorPhone: x.phone, address: x.address, mapLink: x.mapLink, items: x.items, notes: x.notes, sequence: k + 1 } }); n++; }
    catch (e) { toast(`${x.name}: ${e.message}`, 'err'); }
  }
  d.added = n; drawAi();
}
const AI_FILE_KIND = { registration: 'Registration card (mulkiya)', insurance: 'Insurance', bill: 'Workshop / fuel bill', fine: 'Fine or Salik', enoc: 'ENOC VIP statement', other: 'Document' };
function aiFileHtml(f, i) {
  if (f.done) return `<div class="tai-rep in"><b>✅ ${esc(f.done)}</b></div>`;
  if (!f.canFile || f.kind === 'other') return '';
  const needsCar = ['registration', 'insurance'].includes(f.kind);
  return `<div class="tai-rep in"><b>🗂️ ${tr(AI_FILE_KIND[f.kind] || 'Document')}</b>${f.plate ? ` · <span class="chip ok">${esc(f.plate)}</span>` : f.plateRead ? ` · <span class="chip warn">${esc(f.plateRead)} – ${tr('vehicle not found')}</span>` : ''}
    ${f.summary ? `<div class="small muted">${esc(f.summary)}</div>` : ''}
    ${needsCar && !f.vehicleId ? `<div class="small" style="margin-top:6px">${tr('Choose the vehicle:')} <select id="ffVeh${i}"><option value="">…</option></select></div>` : ''}
    <div class="row" style="justify-content:flex-end;margin-top:6px"><button class="sm primary" data-ffile="${i}">${tr(needsCar ? 'File it to the vehicle papers' : f.kind === 'bill' ? 'File the bill' : f.kind === 'fine' ? 'Add the fine' : 'Upload the statement')}</button></div></div>`;
}
async function aiFileIt(i, btn) {
  const f = AI_CHAT.history[i].file;
  const vid = f.vehicleId || $(`#ffVeh${i}`)?.value;
  btn.disabled = true; btn.innerHTML = '<span class="spin"></span>';
  try {
    const fd = new FormData();
    if (['registration', 'insurance'].includes(f.kind)) {
      if (!vid) throw new Error(tr('Choose the vehicle first.'));
      fd.append('kind', f.kind === 'registration' ? 'Registration' : 'Insurance'); f.blobs.forEach((b) => fd.append('files', b));
      const r = await api(`/api/care/vehicles/${vid}/papers`, { method: 'POST', form: fd });
      f.done = `${tr('Filed to the vehicle papers')}${r.filled?.length ? ' · ' + tr('filled') + ': ' + r.filled.map((x) => tr(x)).join(', ') : ''}`;
    } else if (f.kind === 'bill') { f.blobs.forEach((b) => fd.append('files', b)); const r = await careJob('/api/care/bills', fd); f.done = r.map((x) => `${x.plate || tr('vehicle not found')} · ${x.kind || ''} · ${x.costAed ?? ''} AED`).join('; '); }
    else if (f.kind === 'fine') { f.blobs.forEach((b) => fd.append('files', b)); const r = await api('/api/fleet/fines/read', { method: 'POST', form: fd }); f.done = `${r.added} ${tr('fines read')}`; }
    else if (f.kind === 'enoc') { fd.append('file', f.blobs[0]); const r = await api('/api/fleet/vip-statement', { method: 'POST', form: fd }); f.done = r.message || `${r.added} ${tr('fills added')}`; }
    drawAi();
  } catch (e) { toast(e.message, 'err'); btn.disabled = false; btn.textContent = tr('Try again'); }
}
function fmtAi(t) {
  return esc(t).replace(/\*\*(.+?)\*\*/g, '<b>$1</b>').replace(/\*(.+?)\*/g, '<i>$1</i>').replace(/^[-•] (.*)$/gm, '<li>$1</li>')
    .replace(/(<li>.*<\/li>\n?)+/g, (m) => `<ul>${m.replace(/\n/g, '')}</ul>`).replace(/\n/g, '<br>');
}
async function sendAi(text, viaVoice = false, voiceLang = null) {
  if (AI_CHAT.dev && aiIsDev()) return devSend(text);   // v0.20.0: developer mode (super user)
  const last = [...AI_CHAT.history].reverse().find((x) => x.role === 'ai' && !x.readNote);
  if (last && AI_READ_RE.test(text)) {
    AI_CHAT.history.push({ role: 'me', text, voice: viaVoice, fresh: true });
    AI_CHAT.history.push({ role: 'ai', text: '🔊 ' + tr('Reading it to you now. Tap ■ on the speaker to stop.'), readNote: true, fresh: true });
    drawAi();
    aiSpeak(aiReadable(last));
    return;
  }
  const first = !AI_CHAT.history.length;
  const files = AI_CHAT.files || []; AI_CHAT.files = []; aiFilesDraw();
  AI_CHAT.history.push({ role: 'me', text: text || (files.length ? '📎 ' + files.map((f) => f.name).join(', ') : ''), voice: viaVoice, fresh: true, fileNames: files.map((f) => f.name) });
  drawAi(true);
  let m;
  try {
    const enc = await Promise.all(files.map((f) => new Promise((ok, no) => { const rd = new FileReader(); rd.onload = () => ok({ name: f.name, mime: f.type, data: String(rd.result).split(',')[1] }); rd.onerror = no; rd.readAsDataURL(f); })));
    const r = await api('/api/assistant/chat', { method: 'POST', body: { question: text, history: AI_CHAT.history.slice(0, -1).map((m) => ({ role: m.role, text: m.text })),
      lang: LANG, page: aiPage(), record: aiRecord(), files: enc } });
    m = { role: 'ai', text: r.answer, followUps: r.followUps, screens: r.screens, table: r.table || null,
      notify: r.notify ? { ...r.notify, to: [...(r.notify.to || [])] } : null, fresh: true,
      actions: r.actions || [], work: r.work || null, reminder: r.reminder || null, donors: r.donors ? { ...r.donors, pick: r.donors.list.map(() => true) } : null, file: r.file ? { ...r.file, blobs: files } : null };
  } catch (e) { m = { role: 'ai', text: e.message || tr('Tarahum AI is not available right now.'), fresh: true }; }
  // it introduces itself once, at the start of a chat: written for a typed question, spoken for a spoken one
  const intro = first && !AI_CHAT.introduced;
  AI_CHAT.introduced = true;
  // v0.17.22: no introduction - it just answers (it says who it is only when asked)
  AI_CHAT.history.push(m);
  drawAi();
  if (viaVoice) aiSpeak(m.text, intro, voiceLang);
  else aiPrewarm(m.text);
}
// v0.17.22: the first part of each answer is made in the background, so the 🔊 button starts at once
// v0.17.74 (agreed 31 Dec 2026): no speech is made in the background any more - only when someone presses 🔊 or asks by voice
function aiPrewarm(text) {
  return;
  if (AI_PREF.engine === 'device' || !text) return;
  const c = aiChunks(text)[0];
  if (c) api('/api/assistant/speak', { method: 'POST', raw: true, body: { text: c, voice: AI_PREF.gvoice || 'Kore' } }).catch(() => { });
}
// ---- voice in: tap 🎤 to start, tap again to stop (stops by itself after 60 s)
async function aiMic() {
  const btn = $('#taiMic');
  if (AI_CHAT.rec) { AI_CHAT.rec.stop(); return; }
  if (!navigator.mediaDevices?.getUserMedia || typeof MediaRecorder === 'undefined') { toast(tr('This browser cannot record. Type your question instead.'), 'err'); return; }
  let stream;
  try { stream = await navigator.mediaDevices.getUserMedia({ audio: true }); } catch { toast(tr('Allow the microphone to speak to Tarahum AI.'), 'err'); return; }
  aiStopSpeak();
  const type = ['audio/webm;codecs=opus', 'audio/webm', 'audio/mp4', 'audio/ogg'].find((t) => MediaRecorder.isTypeSupported?.(t)) || '';
  const rec = new MediaRecorder(stream, type ? { mimeType: type } : undefined), parts = [];
  AI_CHAT.rec = rec; const t0 = Date.now();
  btn.classList.add('rec'); btn.innerHTML = TAI_ICON.stop; $('#taiQ').placeholder = tr('Listening… tap 🎤 again to stop');
  const tick = setInterval(() => { const s = Math.round((Date.now() - t0) / 1000); btn.dataset.t = `0:${String(s).padStart(2, '0')}`; if (s >= 60) rec.stop(); }, 250);
  rec.ondataavailable = (e) => e.data.size && parts.push(e.data);
  rec.onstop = async () => {
    clearInterval(tick); stream.getTracks().forEach((t) => t.stop()); AI_CHAT.rec = null; btn.classList.remove('rec'); btn.innerHTML = TAI_ICON.mic; delete btn.dataset.t;
    $('#taiQ').placeholder = tr('Type or speak your question…');
    if (Date.now() - t0 < 700) return;
    const blob = new Blob(parts, { type: rec.mimeType || 'audio/webm' });
    drawAi('voice');
    try {
      const fd = new FormData(); fd.append('file', blob, 'question.' + ((rec.mimeType || '').includes('mp4') ? 'm4a' : 'webm'));
      const r = await api('/api/assistant/voice', { method: 'POST', form: fd });
      sendAi(r.text, true, r.lang);
    } catch (e) { drawAi(); toast(e.message || tr('Tarahum AI could not hear any words.'), 'err'); }
  };
  rec.start();
}
// ---- voice out: the browser's voices; the person picks one in ⚙
const AI_LANG_TAG = { ar: 'ar', en: 'en', ur: 'ur', hi: 'hi' };
function aiVoices() { return (window.speechSynthesis?.getVoices() || []); }
function aiStopSpeak() { try { window.speechSynthesis?.cancel(); } catch { } try { AI_CHAT.audio?.pause(); } catch { } AI_CHAT.audio = null; AI_CHAT.speakSeq = (AI_CHAT.speakSeq || 0) + 1; }
// v0.17.17: natural voices (Gemini, made on the server); the browser's own voice only when that is not available
// v0.17.20: the answer is cut into short parts; the first part is made and played at once while the next ones are made (no long wait)
function aiChunks(t) {
  const parts = String(t).replace(/\*\*|\*|#+/g, '').replace(/^[-•] /gm, '').split(/(?<=[.!?؟。\n])\s+|(?<=^[^.!?؟]{60,}?[,،])\s+/).map((x) => x.trim()).filter(Boolean);
  const out = []; let cur = '';
  for (const p of parts) {
    const lim = out.length ? 900 : 260;   // v0.17.74: bigger parts - a normal answer is 2-3 voice requests instead of up to 12
    if (cur && (cur + ' ' + p).length > lim) { out.push(cur); cur = p; } else cur = cur ? cur + ' ' + p : p;
  }
  if (cur) out.push(cur);
  return out.slice(0, 6);
}
async function aiSpeakNatural(text, intro, lang) {
  if (AI_PREF.engine === 'device') return false;
  const seq = (AI_CHAT.speakSeq = (AI_CHAT.speakSeq || 0) + 1);
  const hello = '';
  const chunks = aiChunks((intro ? hello : '') + String(text));
  if (!chunks.length) return false;
  const make = (c) => api('/api/assistant/speak', { method: 'POST', raw: true, body: { text: c, voice: AI_PREF.gvoice || 'Kore' } }).then((r) => r.blob()).catch(() => null);
  const jobs = [make(chunks[0])];
  if (chunks[1]) jobs.push(make(chunks[1]));
  for (let i = 0; i < chunks.length; i++) {
    const blob = await jobs[i];
    if (seq !== AI_CHAT.speakSeq) return true;
    if (!blob || !blob.size) return i > 0;
    if (chunks[i + 2]) jobs.push(make(chunks[i + 2]));
    const a = new Audio(URL.createObjectURL(blob)); a.playbackRate = 1; AI_CHAT.audio = a;
    $$('.tai-tb.speaking').forEach((b) => b.classList.remove('speaking'));
    try { await a.play(); } catch { return i > 0; }
    await new Promise((res) => { a.onended = res; a.onpause = res; a.onerror = res; });
    if (seq !== AI_CHAT.speakSeq) return true;
  }
  return true;
}
// v0.17.20: "read me the report / read it" reads the last answer (and its table) aloud instead of asking the AI again
const AI_READ_RE = /^\s*(please\s+|can you\s+|could you\s+)?(read|speak|say)\b(\s+(it|this|that|me|out|aloud|loud|again|the|report|table|answer|list|to me|for me|please))*\s*[.!?]*\s*$|^\s*(اقرأ|اقرا|إقرأ|اقرئ)(\s|لي|ها|ه|التقرير|الجدول)*\s*[.!؟]*\s*$|پڑھ/i;
function aiReadable(m) {
  let t = m.text || '';
  if (m.table && m.table.rows?.length) {
    const rows = aiRows(m), cols = m.table.columns || [];
    t += `\n${m.table.title}. ${rows.length} ${tr('rows')}.`;
    rows.slice(0, 10).forEach((r, i) => { t += `\n${i + 1}. ` + cols.map((c, j) => r[j] == null || r[j] === '' ? '' : `${tr(c)}: ${r[j]}`).filter(Boolean).join(', ') + '.'; });
    if (rows.length > 10) t += `\n${tr('And')} ${rows.length - 10} ${tr('more rows. The full list is in the PDF or Excel.')}`;
  }
  return t;
}
async function aiSpeak(text, intro = false, lang = null, btn = null) {
  aiStopSpeak();
  btn?.classList.add('speaking');
  const ok = await aiSpeakNatural(text, intro, lang);
  btn?.classList.remove('speaking');
  if (ok) return;
  const ss = window.speechSynthesis; if (!ss) { toast(tr('This browser cannot read aloud.'), 'err'); return; }
  const plain = String(text || '').replace(/\*\*|\*|#+|[-•] /g, '').replace(/\s+/g, ' ').trim();
  const isAr = /[\u0600-\u06FF]/.test(plain), want = lang || (isAr ? (/[ٹڈڑںےۓ]/.test(plain) ? 'ur' : 'ar') : 'en');
  const pick = aiVoices().find((v) => v.voiceURI === AI_PREF.voice && v.lang.toLowerCase().startsWith(AI_LANG_TAG[want] || want))
    || aiVoices().find((v) => v.lang.toLowerCase().startsWith(AI_LANG_TAG[want] || want));
  // voices read "Tarahum" letter by letter or as "Trraahm": they get it spelled the way it is said (Ta-RAA-hum) and "AI" as two letters
  const sayable = (t) => t.replace(/تراحم\s*AI/g, 'تَراحُم إيه آي').replace(/تراحم/g, 'تَراحُم').replace(/Tarahum\s*AI/gi, 'Ta-raa-hum A.I.').replace(/Tarahum/gi, 'Ta-raa-hum').replace(/\bAI\b/g, 'A.I.');
  const say0 = plain;
  const say = sayable(say0);
  const u = new SpeechSynthesisUtterance(say.slice(0, 2500));
  if (pick) u.voice = pick; u.lang = pick?.lang || want; u.rate = 1;
  ss.speak(u);
}
function aiSettings(force) {
  const box = $('#taiSetBox'); if (!box) return;
  const show = force ?? box.hidden;
  box.hidden = !show; $('#taiSet')?.classList.toggle('on', show);
  if (!show) return;
  const draw = async () => {
    const nat = AI_CHAT.voices || (AI_CHAT.voices = await api(`/api/assistant/voices?lang=${LANG}`).catch(() => []));
    const vs = aiVoices();
    const groups = ['en', 'ar', 'ur', 'hi'].map((l) => [l, vs.filter((v) => v.lang.toLowerCase().startsWith(l))]).filter((g) => g[1].length);
    box.innerHTML = `<div class="tai-set-r"><b>${tr('Voice')}</b><select id="taiVoice">
        ${nat.length ? `<optgroup label="${esc(tr('Natural voices (Tarahum AI)'))}">${nat.map((v) => `<option value="g:${esc(v.name)}" ${AI_PREF.engine !== 'device' && (AI_PREF.gvoice || 'Kore') === v.name ? 'selected' : ''}>${esc(v.label)}</option>`).join('')}</optgroup>` : ''}
        ${groups.map(([l, list]) => `<optgroup label="${esc(tr('Device voice'))} · ${esc({ en: 'English', ar: 'العربية', ur: 'اردو', hi: 'हिन्दी' }[l])}">${list.map((v) => `<option value="d:${esc(v.voiceURI)}" ${AI_PREF.engine === 'device' && v.voiceURI === AI_PREF.voice ? 'selected' : ''}>${esc(v.name)}</option>`).join('')}</optgroup>`).join('')}</select>
        <button class="sm" id="taiTry">▶ ${tr('Try')}</button></div>

      <div class="small muted">${tr('Spoken questions are answered aloud; typed questions in writing.')}</div>`;
    $('#taiVoice').onchange = (e) => { const [k, v] = [e.target.value.slice(0, 1), e.target.value.slice(2)];
      if (k === 'g') { AI_PREF.engine = 'natural'; AI_PREF.gvoice = v; } else { AI_PREF.engine = 'device'; AI_PREF.voice = v; } aiSavePref(); };

    $('#taiTry').onclick = (e) => aiSpeak(LANG === 'ar' ? 'هكذا سيبدو صوتي عندما أقرأ لك الإجابات.' : 'This is how I will sound when I read answers to you.', true, null, e.currentTarget);
  };
  draw();
  if (!aiVoices().length && window.speechSynthesis) window.speechSynthesis.onvoiceschanged = () => { if (!box.hidden) draw(); };
}
/** v0.16.0: Tarahum AI only for a signed-in person, never on the sign-in page; signing out (or another person signing in)
 *  removes the chat and its conversation from the screen and from memory. */
function unmountTarahumAi() {
  AI_CHAT.history = []; AI_CHAT.owner = null; AI_CHAT.starters = null;
  $('#taiBtn')?.remove(); $('#taiPanel')?.remove(); $('#taiPop')?.remove(); AI_CHAT.pageStarters = null; AI_CHAT.startersFor = null; aiStopSpeak();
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
// v0.17.16b: a click anywhere outside the chat closes it (not inside a dialog or a document it opened)
document.addEventListener('mousedown', (e) => {
  const p = $('#taiPanel');
  if (!p || !p.classList.contains('open') || p.classList.contains('min')) return; // a minimized chat stays while you work on the page
  if (e.target.closest('#taiPanel, #taiBtn, #taiPop, .modal-back, .toast, #toasts, .doc-view')) return;
  p.classList.remove('open'); aiStopSpeak(); setTimeout(aiBubbles, 400);
}, true);
window.addEventListener('hashchange', () => { aiGuard(); S.aiRecord = null; setTimeout(aiBubbles, 1500); });
setInterval(aiGuard, 2000);

// ---- v0.17.22: live voice call (full screen) - talk and it answers at once, like a phone call
async function aiLive(voice) {
  aiStopSpeak();
  let ov = document.getElementById('taiLiveOv');
  let tk;
  try { tk = await api('/api/assistant/live/ticket', { method: 'POST', body: { page: aiPage(), record: aiRecord(), voice: voice || AI_PREF.liveVoice || 'Umbriel' } }); }
  catch (e) { toast(e.message, 'err'); return; }
  if (voice) { AI_PREF.liveVoice = voice; aiSavePref(); }
  if (!ov) { ov = document.createElement('div'); ov.id = 'taiLiveOv'; ov.className = 'tai-live-ov'; document.body.appendChild(ov); }
  ov.innerHTML = `<iframe allow="microphone; autoplay" src="live.html?v=4#t=${tk.ticket}&voice=${encodeURIComponent(voice || AI_PREF.liveVoice || 'Umbriel')}&lang=${LANG}"></iframe>`;
  document.body.classList.add('tai-live-on');
}
window.addEventListener('message', (e) => {
  if (e.origin !== location.origin || !e.data || !e.data.tai) return;
  const m = e.data.tai, ov = document.getElementById('taiLiveOv');
  if (m.type === 'retry') { aiLive(m.voice); return; }
  if (m.type === 'close') {
    ov?.remove(); document.body.classList.remove('tai-live-on');
    // what was said goes into the chat, so the reports can be opened and exported
    const turns = (m.turns || []).filter((t) => t.text);
    if (turns.length) {
      AI_CHAT.history.push({ role: 'ai', text: '📞 ' + tr('Live call'), fresh: true, readNote: true });
      for (const t of turns) AI_CHAT.history.push(t.role === 'me' ? { role: 'me', text: t.text, voice: true } : { role: 'ai', text: t.table ? '' : t.text, table: t.table || null, fresh: true });
      AI_CHAT.introduced = true;
      if (!$('#taiPanel')?.classList.contains('open')) $('#taiBtn')?.click();
      drawAi();
    }
    if (m.open && AI_SCREENS[m.open]) { const to = AI_SCREENS[m.open][0]; if (to.startsWith('/')) location.href = to; else location.hash = to; }
  }
});

// v0.19.0 (asked by Faraz Moula): the super user's Tarahum AI suggests a safe action; it is done only when he presses it and says OK
function aiActionLabel(a) {
  return a.kind === 'check_now' ? tr('Check both apps now') : a.kind === 'resolve_all' ? tr('Mark all problems resolved') : `${tr('Mark resolved')}: ${a.title || ''}`;
}
function aiActionsHtml(list, i) {
  return `<div class="tai-acts">${list.map((a, j) => a.done ? `<span class="tai-chip" style="background:#ecfdf5;color:#065f46">✓ ${esc(aiActionLabel(a))}</span>`
    : `<button class="tai-chip" style="border-color:#c9a36a;font-weight:700" data-aiact="${i}:${j}">⚡ ${esc(aiActionLabel(a))}</button>`).join('')}</div>`;
}
async function aiDoAction(b) {
  const [i, j] = b.dataset.aiact.split(':').map(Number);
  const a = AI_CHAT.history[i]?.actions?.[j]; if (!a) return;
  if (!confirm(`${tr('Do this now?')}\n\n${aiActionLabel(a)}`)) return;
  b.disabled = true;
  try {
    if (a.kind === 'check_now') await api('/api/problems/check-now', { method: 'POST' });
    else if (a.kind === 'resolve_all') await api('/api/problems/resolve-all', { method: 'POST' });
    else if (a.kind === 'resolve') await api(`/api/problems/${a.id}/resolve`, { method: 'POST' });
    a.done = true; toast(tr('Done'), 'ok'); drawAi();
  } catch (e) { toast(e.message, 'bad'); b.disabled = false; }
}

// ---- v0.20.0 (asked by Faraz Moula, 1 Jan 2027): this same Tarahum AI over Tarahum BMS and Tarahum Nexus.
// The page around sends which screen is open and what it shows; this window tells it which part the chat uses,
// so only that part takes clicks. Links to screens open them in the page around.
if (typeof NX_EMBED !== 'undefined' && NX_EMBED === 'ai') {
  const HOST = window.__taiHost = { app: NX_Q.get('app') || 'nexus', page: NX_Q.get('app') === 'bms' ? 'bms:dashboard' : 'nexus', title: '', text: '' };
  window.addEventListener('message', (e) => {
    if (e.origin !== location.origin || !e.data) return;
    if (e.data.t === 'tai-outside') { const p = $('#taiPanel'); if (p && p.classList.contains('open') && !p.classList.contains('min')) { p.classList.remove('open'); aiStopSpeak(); setTimeout(aiBubbles, 400); } return; }
    if (e.data.t !== 'tai-page') return;
    const moved = HOST.page !== e.data.page;
    HOST.page = e.data.page || HOST.page; HOST.title = e.data.title || ''; HOST.text = e.data.text || '';
    if (moved) { AI_CHAT.startersFor = null; $('#taiPop')?.remove(); setTimeout(aiBubbles, 600); }
    if (e.data.open) openTarahumAi(e.data.ask);
  });
  document.addEventListener('click', (e) => {
    const a = e.target.closest('a[href]'); if (!a) return;
    const href = a.getAttribute('href') || ''; e.preventDefault();
    const m = href.match(/^\/bms\/\?open=([A-Za-z]+)/);
    if (m && HOST.app === 'bms') parent.postMessage({ t: 'tai-go', view: m[1] }, location.origin);
    else top.location.href = href.startsWith('#/') ? '/logistics/' + href : href;
  }, true);
  const SEL = ['#taiBtn', '#taiPop', '#taiPanel.open', '#taiLiveOv', '.modal-back', '.doc-view', '#toasts > *'];
  let last = '';
  const tell = () => {
    let r = null;
    SEL.forEach((s) => document.querySelectorAll(s + ', ' + s + ' *').forEach((el) => {   // every part (the questions beside the button too)
      const b = el.getBoundingClientRect(); if (b.width < 2 || b.height < 2 || getComputedStyle(el).display === 'none') return;
      r = r ? { l: Math.min(r.l, b.left), t: Math.min(r.t, b.top), r: Math.max(r.r, b.right), b: Math.max(r.b, b.bottom) } : { l: b.left, t: b.top, r: b.right, b: b.bottom };
    }));
    const k = JSON.stringify(r); if (k === last) return; last = k;
    parent.postMessage({ t: 'tai-box', r }, location.origin);
  };
  setInterval(tell, 200);
  new MutationObserver(tell).observe(document.documentElement, { subtree: true, childList: true, attributes: true, attributeFilter: ['class', 'style', 'hidden'] });
  window.addEventListener('resize', tell);
  parent.postMessage({ t: 'tai-ready' }, location.origin);
}

// ---- v0.20.0 (asked by Faraz Moula, 1 Jan 2027): developer mode - the developer Tarahum AI for the super user.
// It investigates and changes the code of both apps; its steps show live; nothing goes live until he presses Apply.
function aiIsDev() { return !!(S.me && (S.me.isSuperUser || S.me.role === 'Developer' || (S.me.employeeNo || '').toLowerCase() === 'admin')); }
const DEV_ICON = { list: '📂', read: '📄', search: '🔎', sql: '🗃', logs: '📜', health: '🩺', edit: '✏️', write: '📝', test: '🧪' };
async function devSend(text) {
  text = (text || '').trim(); if (!text) return;
  const before = AI_CHAT.history.filter((x) => x.devTalk).slice(-6).map((x) => (x.role === 'me' ? 'Super user: ' : 'You: ') + (x.text || '').slice(0, 3000));
  AI_CHAT.history.push({ role: 'me', text, fresh: true, devTalk: true });
  const m = { role: 'ai', text: '🛠 ' + tr('Working on it…'), fresh: true, devTalk: true, dev: { status: 'Working', steps: [] } };
  AI_CHAT.history.push(m); drawAi();
  try { const r = await api('/api/dev/tasks', { method: 'POST', body: { task: text, before } }); m.dev.id = r.id; devPoll(m); }
  catch (e) { m.text = e.message; m.dev = null; drawAi(); }
}
async function devPoll(m) {
  let last = '';
  for (;;) {
    let t; try { t = await api(`/api/dev/tasks/${m.dev.id}`); } catch { await new Promise((r) => setTimeout(r, 4000)); continue; }
    const key = t.status + t.steps.length + (t.answer || '').length;
    if (key !== last) {
      last = key; m.dev = { ...m.dev, ...t };
      m.text = t.answer || ('🛠 ' + (t.steps.length ? (t.steps[t.steps.length - 1].say || tr('Working on it…')) : tr('Working on it…')));
      if (AI_CHAT.history.includes(m)) drawAi();
    }
    if (!['Working', 'Applying'].includes(t.status)) return;
    await new Promise((r) => setTimeout(r, t.status === 'Applying' ? 6000 : 2000));
  }
}
function devHtml(m, i) {
  const d = m.dev; if (!d) return '';
  const st = { Working: ['🛠', tr('Working')], Done: ['✓', tr('Done')], Failed: ['⚠', tr('Stopped')], Applying: ['⏳', tr('Installing…')], Applied: ['✅', tr('Installed and running')], RolledBack: ['↩', tr('Put back – the change did not start, the earlier version runs')], Undone: ['↩', tr('Undone')] }[d.status] || ['', d.status];
  const steps = (d.steps || []);
  return `<div class="tai-dev-box"><div class="tai-dev-st"><b>${st[0]} ${esc(st[1])}</b> <span class="small muted">· ${steps.length} ${tr('steps')}</span></div>
    ${steps.length ? `<details ${d.status === 'Working' ? 'open' : ''}><summary class="small">${tr('What I did')}</summary><ol class="tai-dev-steps">${steps.slice(-40).map((s) => `<li title="${esc((s.result || '').slice(0, 400))}">${DEV_ICON[s.tool] || '•'} ${esc(s.say || s.tool)} <span class="muted small">${esc(s.args || '')}</span></li>`).join('')}</ol></details>` : ''}
    ${d.changes?.length ? `<div class="small" style="margin-top:6px"><b>${tr('Changes')}:</b> ${d.changes.map((c) => `<code>${esc(c.app === 'bms' ? 'BMS' : 'Logistics')}: ${esc(c.path)}</code>`).join(' ')}</div>` : ''}
    ${d.testLog ? `<div class="small ${d.tested ? 'ok-t' : 'bad-t'}" style="margin-top:4px;white-space:pre-wrap">${d.tested ? '🧪 ' : '⚠ '}${esc(d.testLog)}</div>` : ''}
    <div class="tai-acts">${d.diff ? `<button class="tai-chip" data-devdiff="${i}">${tr('Show the changes')}</button>` : ''}
      ${d.canApply ? `<button class="tai-chip act" data-devapply="${i}">⚡ ${tr('Apply – install it')}</button>` : ''}
      ${['Applied', 'Applying'].includes(d.status) ? `<button class="tai-chip" data-devundo="${i}">↩ ${tr('Undo')}</button>` : ''}</div>
    ${d.applyMsg ? `<div class="small muted" style="white-space:pre-wrap;margin-top:4px">${esc(d.applyMsg)}</div>` : ''}</div>`;
}
function devDiff(m) {
  const lines = (m.dev.diff || '').split('\n').map((l) => `<span class="${l.startsWith('+') && !l.startsWith('+++') ? 'dv-add' : l.startsWith('-') && !l.startsWith('---') ? 'dv-del' : l.startsWith('@@') || l.startsWith('---') || l.startsWith('+++') ? 'dv-h' : ''}">${esc(l)}</span>`).join('\n');
  modal(tr('The changes'), `<pre class="dv-diff">${lines}</pre>`, [{ label: tr('Close') }], { wide: true });
}
async function devApply(m, b) {
  if (!confirm(tr('Install this change now?') + '\n\n' + (m.dev.changes || []).map((c) => (c.app === 'bms' ? 'BMS: ' : 'Logistics: ') + c.path).join('\n') + '\n\n' + tr('A backup is kept and the app goes back by itself if it does not start.'))) return;
  b.disabled = true;
  try { const r = await api(`/api/dev/tasks/${m.dev.id}/apply`, { method: 'POST' }); m.dev.applyMsg = r.message; m.dev.status = r.status; m.dev.canApply = false; drawAi(); if (r.status === 'Applying') devPoll(m); }
  catch (e) { toast(e.message, 'err'); b.disabled = false; }
}
async function devUndo(m, b) {
  if (!confirm(tr('Put back the files from before this change?'))) return;
  b.disabled = true;
  try { const r = await api(`/api/dev/tasks/${m.dev.id}/undo`, { method: 'POST' }); m.dev.applyMsg = r.message; m.dev.status = 'Undone'; drawAi(); }
  catch (e) { toast(e.message, 'err'); b.disabled = false; }
}
(() => { const st = document.createElement('style'); st.textContent = '.tai-ib.tai-dev.on{background:#c9a36a!important;color:#fff!important}.tai-dev-box{margin-top:8px;border:1px solid #e3e6ef;border-radius:12px;padding:8px 10px;background:#fbfbfd}.tai-dev-steps{margin:4px 0;padding-inline-start:20px;max-height:220px;overflow:auto;font-size:12.5px}.tai-dev-steps li{margin:2px 0}.ok-t{color:#065f46}.bad-t{color:#b91c1c}.dv-diff{font:12px/1.45 Consolas,monospace;max-height:70vh;overflow:auto;background:#0f172a;color:#e2e8f0;padding:12px;border-radius:10px;white-space:pre}.dv-add{color:#86efac}.dv-del{color:#fca5a5}.dv-h{color:#93c5fd}'; document.head.appendChild(st); })();
