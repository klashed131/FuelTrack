// v0.20.0 (asked by Faraz Moula, 1 Jan 2027): performance records from both apps (every month since the first record) and
// appraisals written with Tarahum AI's help, downloaded as a Tarahum PDF for HR. (c) 2027 Faraz Moula. All rights reserved.
NAV.splice(NAV.findIndex((n) => n.id === 'performance') + 1, 0, { id: 'appraisals', label: 'Performance records & appraisals', show: () => !!S.me?.hasReports || isOffice(), inNexus: true });
ROUTES.appraisals = pageAppraisals;

const AP_NUM = (v) => (v === null || v === undefined || v === '–' ? '–' : v);
function apBar(score) {
  if (score === null || score === undefined) return '<span class="muted">–</span>';
  const c = score >= 85 ? '#059669' : score >= 75 ? '#2563eb' : score >= 60 ? '#d97706' : '#dc2626';
  return `<span class="ap-mini"><i style="width:${Math.max(4, score)}%;background:${c}"></i></span> <b>${score}</b>`;
}
function apMonthName(m) { try { return new Date(m + '-01T08:00:00Z').toLocaleDateString(LANG === 'ar' ? 'ar-AE' : 'en-GB', { month: 'short', year: 'numeric' }); } catch { return m; } }
function apAddMonths(m, k) { const d = new Date(m + '-01T08:00:00Z'); d.setUTCMonth(d.getUTCMonth() + k); return d.toISOString().slice(0, 7); }

function apBadge(score) {
  if (score === null || score === undefined) return '<span class="ap-badge none">–</span>';
  const c = score >= 85 ? 'good' : score >= 75 ? 'ok' : score >= 60 ? 'mid' : 'low';
  return `<span class="ap-badge ${c}">${score}</span>`;
}
function apInit(n) { return esc((n || '').split(/\s+/).filter(Boolean).slice(0, 2).map((x) => x[0]).join('').toUpperCase()); }
function apState(x) { return !x.appraisal ? 'none' : x.appraisal.status === 'Final' ? 'done' : 'draft'; }
function apStatus(x) {
  const s = apState(x);
  if (s === 'done') return `<span class="ap-st done">✓ ${tr('Done')}</span><div class="small muted">${esc(apMonthName(x.appraisal.fromMonth))} – ${esc(apMonthName(x.appraisal.toMonth))}${x.appraisal.overall ? ` · ${x.appraisal.overall} ★` : ''}</div>`;
  if (s === 'draft') return `<span class="ap-st draft">✎ ${tr('In progress')}</span><div class="small muted">${esc(apMonthName(x.appraisal.toMonth))}</div>`;
  return `<span class="ap-st none">○ ${tr('Not started')}</span>`;
}
const AP_GO = '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M5 12h14M13 6l6 6-6 6"/></svg>';

async function pageAppraisals(el, id, q) {
  const hp = new URLSearchParams(location.hash.split('?')[1] || '');
  if (hp.get('a')) return apEditor(el, hp.get('a'));
  if (hp.get('p')) return apPerson(el, hp.get('p'));
  const r = await api('/api/appraisals/people');
  const P = r.people;
  const uniq = (f) => [...new Set(P.map(f).filter(Boolean))].sort((a, b) => a.localeCompare(b));
  const F = { q: '', dep: '', pos: '', role: '', st: '' };
  const opts = (list, all) => `<option value="">${esc(all)}</option>` + list.map((v) => `<option value="${esc(v)}">${esc(tr(v))}</option>`).join('');
  const cnt = (st) => P.filter((x) => apState(x) === st).length;
  const scored = P.map((x) => x.avg12).filter((v) => v !== null && v !== undefined);
  el.innerHTML = `<div class="page-head"><div><h1>${tr('Performance records & appraisals')}</h1>
      <div class="muted">${tr('Monthly records from Tarahum Logistics and Tarahum BMS for every month since the first record. Each appraisal is scored by the system and written by Tarahum AI – you check and accept.')}</div></div></div>
    ${r.bmsError ? `<div class="notice warn">${tr('Tarahum BMS figures could not be read just now')}: ${esc(r.bmsError)}</div>` : ''}
    ${r.building ? `<div class="notice info">${tr('The monthly records are being made in the background – the list fills in by itself.')}</div>` : ''}
    <div class="ap-sum">
      <button class="ap-sc on" data-st=""><span>${tr('Everyone')}</span><b>${P.length}</b></button>
      <button class="ap-sc done" data-st="done"><span>✓ ${tr('Appraisal done')}</span><b>${cnt('done')}</b></button>
      <button class="ap-sc draft" data-st="draft"><span>✎ ${tr('In progress')}</span><b>${cnt('draft')}</b></button>
      <button class="ap-sc none" data-st="none"><span>○ ${tr('Not started')}</span><b>${cnt('none')}</b></button>
      <div class="ap-sc avg"><span>${tr('Average score (12 months)')}</span><b>${scored.length ? Math.round(scored.reduce((a, b) => a + b, 0) / scored.length) : '–'}</b></div>
    </div>
    <div class="card ap-card">
      <div class="ap-filters">
        <label class="ap-search"><svg viewBox="0 0 24 24" width="17" height="17" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><circle cx="11" cy="11" r="7"/><path d="M20 20l-3.5-3.5"/></svg><input id="apQ" placeholder="${esc(tr('Search name or employee number'))}"></label>
        <select id="apDep">${opts(uniq((x) => x.department), tr('All departments'))}</select>
        <select id="apPos">${opts(uniq((x) => x.jobTitle), tr('All positions'))}</select>
        <select id="apRole">${opts(uniq((x) => x.role), tr('All roles and sections'))}</select>
        <select id="apSt"><option value="">${tr('Any appraisal status')}</option><option value="done">${tr('Appraisal done')}</option><option value="draft">${tr('In progress')}</option><option value="none">${tr('Not started')}</option></select>
        <button class="ghost sm" id="apClr">${tr('Clear')}</button>
      </div>
      <div class="small muted" id="apCount" style="margin:2px 0 8px"></div>
      <div class="table-wrap"><table class="ap-table"><thead><tr><th>${tr('Employee')}</th><th>${tr('Department')}</th><th>${tr('Position')}</th><th>${tr('Role / section')}</th><th>${tr('Latest score')}</th><th>${tr('12 months')}</th><th>${tr('Appraisal')}</th><th></th></tr></thead>
      <tbody id="apRows"></tbody></table></div></div>`;
  const draw = () => {
    const f = F.q.toLowerCase();
    const rows = P.filter((x) => (!f || `${x.name} ${x.no}`.toLowerCase().includes(f)) && (!F.dep || x.department === F.dep) && (!F.pos || x.jobTitle === F.pos) && (!F.role || x.role === F.role) && (!F.st || apState(x) === F.st));
    $('#apCount', el).textContent = `${rows.length} ${tr('of')} ${P.length} ${tr('people')}`;
    $('#apRows', el).innerHTML = rows.map((x) => `<tr class="ap-row" data-go="${x.id}">
        <td><div class="ap-who"><span class="ap-av">${apInit(x.name)}</span><span><b>${esc(x.name)}</b><small>${esc(x.no)}</small></span></div></td>
        <td class="small">${esc(x.department || '—')}</td><td class="small">${esc(x.jobTitle || '—')}</td><td class="small">${esc(x.role ? tr(x.role) : '—')}</td>
        <td>${apBadge(x.latest?.score)}${x.latest ? `<div class="small muted">${esc(apMonthName(x.latest.month))}</div>` : ''}</td>
        <td>${apBadge(x.avg12)}<div class="small muted">${x.months} ${tr('months')}</div></td>
        <td>${apStatus(x)}</td>
        <td class="ap-act">${apState(x) === 'none' ? `<a class="btn sm primary ap-go" href="#/appraisals?p=${x.id}&new=1">${tr('Start')} ${AP_GO}</a>` : `<a class="btn sm ap-go" href="#/appraisals?${apState(x) === 'draft' ? 'a=' + x.appraisal.id : 'p=' + x.id}">${tr(apState(x) === 'draft' ? 'Continue' : 'Open')} ${AP_GO}</a>`}</td></tr>`).join('')
      || `<tr><td colspan="8" class="muted" style="text-align:center;padding:28px">${tr('No one matches these filters.')}</td></tr>`;
    $$('.ap-row', el).forEach((tr_) => tr_.onclick = (e) => { if (!e.target.closest('a')) location.hash = `#/appraisals?p=${tr_.dataset.go}`; });
    $$('.ap-sc[data-st]', el).forEach((b) => b.classList.toggle('on', b.dataset.st === F.st));
  };
  $('#apQ', el).oninput = (e) => { F.q = e.target.value; draw(); };
  [['#apDep', 'dep'], ['#apPos', 'pos'], ['#apRole', 'role'], ['#apSt', 'st']].forEach(([s_, k]) => $(s_, el).onchange = (e) => { F[k] = e.target.value; draw(); });
  $$('.ap-sc[data-st]', el).forEach((b) => b.onclick = () => { F.st = b.dataset.st; $('#apSt', el).value = F.st; draw(); });
  $('#apClr', el).onclick = () => { Object.keys(F).forEach((k) => F[k] = ''); ['#apQ', '#apDep', '#apPos', '#apRole', '#apSt'].forEach((s_) => $(s_, el).value = ''); draw(); };
  draw();
}

async function apPerson(el, pid) {
  el.innerHTML = '<div class="loading"><span class="spin"></span> ' + tr('Loading…') + '</div>';
  const r = await api(`/api/appraisals/records/${pid}`);
  const m = r.months;
  const latest = m[0]?.month || new Date().toISOString().slice(0, 7);
  const facts = (x, k) => (x.facts && x.facts[k] !== undefined ? x.facts[k] : '–');
  el.innerHTML = `<a class="small" href="#/appraisals">← ${tr('All people')}</a>
    <div class="card ap-head"><span class="ap-av lg">${apInit(r.person.name)}</span><div class="ap-hd"><h1>${esc(r.person.name)}</h1>
      <div class="muted">${esc(r.person.no)}${r.person.jobTitle ? ' · ' + esc(r.person.jobTitle) : ''}${r.person.department ? ' · ' + esc(r.person.department) : ''}</div></div>
      <div class="ap-hk"><div><span>${tr('Latest score')}</span>${apBadge(m.find((x) => x.score !== null)?.score)}</div><div><span>${tr('Months recorded')}</span><b>${m.length}</b></div>
      <div><span>${tr('Appraisal')}</span>${r.appraisals.length ? `<span class="ap-st ${r.appraisals[0].status === 'Final' ? 'done' : 'draft'}">${r.appraisals[0].status === 'Final' ? '✓ ' + tr('Done') : '✎ ' + tr('In progress')}</span>` : `<span class="ap-st none">○ ${tr('Not started')}</span>`}</div></div>
      <button class="primary" id="apNew">✦ ${tr('Start appraisal')}</button></div>
    ${r.appraisals.length ? `<div class="card"><h2>${tr('Appraisals')}</h2><div class="table-wrap"><table><thead><tr><th>${tr('Period')}</th><th>${tr('Status')}</th><th>${tr('Overall')}</th><th>${tr('Last change')}</th><th></th></tr></thead><tbody>
      ${r.appraisals.map((a) => `<tr><td>${esc(apMonthName(a.fromMonth))} – ${esc(apMonthName(a.toMonth))}</td><td><span class="chip ${a.status === 'Final' ? 'ok' : 'warn'}">${tr(a.status === 'Final' ? 'Final' : 'Draft')}</span></td>
        <td>${a.overall ? a.overall + ' / 5' : '–'}</td><td>${fmtDT(a.updatedUtc)}</td><td class="ap-act"><a class="btn sm ap-go" href="#/appraisals?a=${a.id}">${tr('Open')} ${AP_GO}</a></td></tr>`).join('')}</tbody></table></div></div>` : ''}
    <div class="card"><h2>${tr('Monthly records')}</h2><div class="small muted" style="margin-bottom:8px">${tr('Score from Tarahum Logistics (out of 100) and the work in Tarahum BMS. The running month is updated every day.')}</div>
    <div class="table-wrap"><table><thead><tr><th>${tr('Month')}</th><th>${tr('Score')}</th><th>${tr('Role')}</th><th>${tr('Served (BMS)')}</th><th>${tr('Furniture')}</th><th>${tr('Clothing')}</th><th>${tr('Food')}</th>
      <th>${tr('Eligibility checks')}</th><th>${tr('Registered')}</th><th>${tr('Cancelled')}</th><th>${tr('Avg. minutes')}</th><th>${tr('Parts of the score')}</th></tr></thead><tbody>
    ${m.map((x) => `<tr><td><b>${esc(apMonthName(x.month))}</b>${x.final ? '' : ` <span class="chip">${tr('running')}</span>`}</td><td>${apBadge(x.score)}</td><td>${esc(x.role || '—')}</td>
      <td>${AP_NUM(facts(x, 'served'))}</td><td>${AP_NUM(facts(x, 'servedFurniture'))}</td><td>${AP_NUM(facts(x, 'servedClothing'))}</td><td>${AP_NUM(facts(x, 'servedFood'))}</td>
      <td>${AP_NUM(facts(x, 'eligibilityChecks'))}</td><td>${AP_NUM(facts(x, 'registered'))}</td><td>${AP_NUM(facts(x, 'cancelled'))}</td><td>${AP_NUM(facts(x, 'avgServeMinutes'))}</td>
      <td class="small">${(x.parts || []).filter((p) => p.points !== null).map((p) => `${esc(p.label)} <b>${p.points}</b>`).join(' · ') || '—'}</td></tr>`).join('') || `<tr><td colspan="12" class="muted">${tr('No records yet.')}</td></tr>`}
    </tbody></table></div></div>`;
  if (new URLSearchParams(location.hash.split('?')[1] || '').get('new')) setTimeout(() => $('#apNew', el)?.click(), 50);
  $('#apNew', el).onclick = () => {
    const from = apAddMonths(latest, -11);
    modal(tr('Start appraisal'), `<div class="form"><label class="field"><span>${tr('From month')}</span><input type="month" id="apF" value="${from}"></label>
      <label class="field"><span>${tr('To month')}</span><input type="month" id="apT" value="${latest}"></label></div>
      <div class="small muted">${tr('The monthly records of this period are kept in the appraisal as they are today.')}</div>`, [
      { label: tr('Cancel') },
      { label: tr('Start'), cls: 'primary', onClick: async (back, close) => { const x = await api('/api/appraisals', { method: 'POST', body: { employeeId: pid, fromMonth: $('#apF', back).value, toMonth: $('#apT', back).value } }); close(); location.hash = `#/appraisals?a=${x.id}`; } },
    ]);
  };
}

function apAsk(title, text, okLabel, danger = false) {
  return new Promise((done) => {
    let answered = false;
    const back = modal(title, `<p style="margin:0">${esc(text)}</p>`, [
      { label: tr('Cancel'), onClick: (b, close) => { answered = true; close(); done(false); } },
      { label: okLabel, cls: danger ? 'danger' : 'primary', onClick: (b, close) => { answered = true; close(); done(true); } },
    ]);
    new MutationObserver((m, o) => { if (!document.body.contains(back)) { o.disconnect(); if (!answered) done(false); } }).observe(document.body, { childList: true });
  });
}

async function apEditor(el, aid) {
  let a = await api(`/api/appraisals/${aid}`);
  const final = a.status === 'Final';
  // v0.20.2 (asked by Faraz Moula): a new appraisal is scored from the records and written by Tarahum AI by itself
  if (!final && !a.prepared) {
    el.innerHTML = `<div class="card" style="text-align:center;padding:40px"><div class="spin" style="margin:0 auto 14px"></div><h2>${tr('Preparing the appraisal…')}</h2>
      <div class="muted">${tr('The system scores every area from the monthly records of both apps and Tarahum AI writes the comments. You only check and accept.')}</div></div>`;
    try { a = await api(`/api/appraisals/${aid}/auto`, { method: 'POST', body: { lang: LANG } }); }
    catch (e) { toast(e.message, 'err'); a.prepared = true; }
  }
  const ratings = a.ratings || {};
  const st = {}; a.areas.forEach((x) => { st[x.key] = { mine: !!ratings[x.key]?.mine, auto: ratings[x.key]?.auto !== false && ratings[x.key]?.score != null }; });
  const scores = (a.scores || []).filter((x) => x.score !== null && x.score !== undefined);
  const avg = scores.length ? Math.round(scores.reduce((s, x) => s + x.score, 0) / scores.length) : null;
  const sum = (k) => (a.scores || []).reduce((s, x) => s + (typeof x.facts?.[k] === 'number' ? x.facts[k] : 0), 0);
  const starSel = (k, v) => `<select data-r="${k}" ${final ? 'disabled' : ''}><option value="">–</option>${[5, 4, 3, 2, 1].map((n) => `<option value="${n}" ${v === n ? 'selected' : ''}>${'★'.repeat(n)}${'☆'.repeat(5 - n)} ${n}</option>`).join('')}</select>`;
  const basis = (k) => { const x = a.auto?.[k]; return x && x.basis != null ? `${tr('From the records')}: ${x.basis}/100 → ${x.stars} ★` : tr('No records for this area'); };
  const tag = (k) => st[k].mine ? `<span class="chip">✍ ${tr('written by you')}</span>` : st[k].auto ? `<span class="chip ok">✓ ${tr('scored by the system')}</span>` : `<span class="chip warn">✎ ${tr('your rating')}</span>`;
  el.innerHTML = `<div class="page-head"><div><a class="small" href="#/appraisals?p=${a.person.id}">← ${esc(a.person.name)}</a>
      <h1>${tr('Appraisal')} · ${esc(a.person.name)}</h1><div class="muted">${esc(apMonthName(a.fromMonth))} – ${esc(apMonthName(a.toMonth))} · ${tr('by')} ${esc(a.manager || '')} ·
      <span class="chip ${final ? 'ok' : 'warn'}">${tr(final ? 'Final' : 'Draft')}</span></div></div>
      <div class="spacer"></div><button id="apPdf">📄 ${tr('PDF for HR')}</button>${final ? `<button id="apReopen">✎ ${tr('Reopen to change')}</button>` : ''}
      <button id="apNew2">＋ ${tr('New appraisal')}</button><button id="apDel" class="ghost">🗑 ${tr('Delete')}</button></div>
    <div class="tiles">
      <div class="tile"><div class="label">${tr('Average monthly score')}</div><div class="value">${avg ?? '–'}${avg === null ? '' : ' / 100'}</div></div>
      <div class="tile"><div class="label">${tr('Overall rating')}</div><div class="value" id="apOv">${a.overall ? a.overall + ' / 5' : '–'}</div></div>
      <div class="tile"><div class="label">${tr('Beneficiaries served (BMS)')}</div><div class="value">${sum('served')}</div></div>
      <div class="tile"><div class="label">${tr('Eligibility checks (BMS)')}</div><div class="value">${sum('eligibilityChecks')}</div></div></div>
    ${final ? '' : `<div class="card ap-ai"><h2>✦ ${tr('Prepared by the system and Tarahum AI')}</h2>
      <div class="small muted">${tr('Every rating is scored from the records and every comment matches its rating. Change any rating and its comment is written again to fit. Write anything yourself and it is kept.')}</div>
      <textarea id="apNotes" rows="2" placeholder="${esc(tr('Your notes for Tarahum AI (optional), e.g. always helps new staff, was late in March'))}"></textarea>
      <button class="primary" id="apAi">✦ ${tr('Write it again with my notes')}</button> <button id="apRescore">↺ ${tr('Score again from the records')}</button> <span id="apAiMsg" class="small muted"></span></div>`}
    <div class="card"><h2>${tr('Ratings')}</h2><div class="table-wrap"><table><thead><tr><th>${tr('Area')}</th><th>${tr('Rating')}</th><th>${tr('Comment')}</th></tr></thead><tbody>
      ${a.areas.map((x) => `<tr><td><b>${esc(LANG === 'ar' ? x.ar : x.en)}</b><div class="small muted">${esc(tr(x.hint))}</div></td>
        <td>${starSel(x.key, ratings[x.key]?.score ?? null)}<div class="small muted" style="margin-top:4px">${esc(basis(x.key))}</div><div data-tag="${x.key}" style="margin-top:4px">${tag(x.key)}</div></td>
        <td><textarea data-c="${x.key}" rows="3" ${final ? 'readonly' : ''}>${esc(ratings[x.key]?.comment || '')}</textarea><div class="small muted" data-cm="${x.key}"></div></td></tr>`).join('')}</tbody></table></div></div>
    <div class="card"><div class="form">
      ${field(tr('Strengths'), `<textarea id="apS" rows="5" ${final ? 'readonly' : ''}>${esc(a.strengths || '')}</textarea>`, 'full')}
      ${field(tr('Areas to improve'), `<textarea id="apI" rows="4" ${final ? 'readonly' : ''}>${esc(a.improvements || '')}</textarea>`, 'full')}
      ${field(tr('Goals for the next period'), `<textarea id="apG" rows="4" ${final ? 'readonly' : ''}>${esc(a.goals || '')}</textarea>`, 'full')}
      ${field(tr("Manager's comments"), `<textarea id="apM" rows="3" ${final ? 'readonly' : ''}>${esc(a.managerComments || '')}</textarea>`, 'full')}
      ${final ? '' : `<div class="full"><button class="primary" id="apSave">${tr('Save draft')}</button> <button id="apFinal">✓ ${tr('Accept and make final')}</button></div>`}</div></div>`;
  const body = () => {
    const rs = {}; a.areas.forEach((x) => { const v = $(`[data-r="${x.key}"]`, el).value; rs[x.key] = { score: v ? +v : null, comment: $(`[data-c="${x.key}"]`, el).value, auto: st[x.key].auto, mine: st[x.key].mine }; });
    return { ratings: rs, strengths: $('#apS', el).value, improvements: $('#apI', el).value, goals: $('#apG', el).value, managerComments: $('#apM', el).value };
  };
  const overall = () => { const v = a.areas.map((x) => +$(`[data-r="${x.key}"]`, el).value).filter(Boolean); $('#apOv', el).textContent = v.length ? (Math.round(v.reduce((s, n) => s + n, 0) / v.length * 100) / 100) + ' / 5' : '–'; };
  $('#apPdf', el).onclick = () => docView({ title: tr('Appraisal'), langs: true, view: (lang) => ({ url: `/api/appraisals/${aid}/pdf?format=html&lang=${lang || LANG}` }),
    pdf: async (lang) => {
      let name = 'Appraisal.pdf';
      const blob = await pdfOr(async () => { const r = await api(`/api/appraisals/${aid}/pdf?lang=${lang || LANG}`, { raw: true });
        name = decodeURIComponent((r.headers.get('content-disposition') || '').match(/filename\*?=(?:UTF-8'')?"?([^";]+)/)?.[1] || name); return r.blob(); },
        () => fetchBlob(`/api/appraisals/${aid}/pdf?format=html&lang=${lang || LANG}`));
      return { blob, name };
    } });
  $('#apNew2', el).onclick = () => { location.hash = `#/appraisals?p=${a.person.id}&new=1`; };
  $('#apDel', el).onclick = async () => {
    if (!await apAsk(tr('Delete appraisal'), tr('Delete this appraisal? This cannot be undone.'), tr('Delete'), true)) return;
    await api(`/api/appraisals/${aid}`, { method: 'DELETE' }); toast(tr('Deleted'), 'ok'); location.hash = `#/appraisals?p=${a.person.id}`;
  };
  if (final) {
    $('#apReopen', el).onclick = async () => {
      if (!await apAsk(tr('Reopen to change'), tr('Reopen this appraisal so you can change it? Make it final again when you are done.'), tr('Reopen'))) return;
      await api(`/api/appraisals/${aid}/reopen`, { method: 'POST' }); apEditor(el, aid);
    };
    return;
  }
  a.areas.forEach((x) => {
    const sel = $(`[data-r="${x.key}"]`, el), ta = $(`[data-c="${x.key}"]`, el), msg = $(`[data-cm="${x.key}"]`, el);
    ta.addEventListener('input', () => { st[x.key].mine = true; $(`[data-tag="${x.key}"]`, el).innerHTML = tag(x.key); });
    sel.onchange = async () => {
      overall();
      const v = +sel.value; const sys = a.auto?.[x.key];
      st[x.key].auto = !!(sys && sys.stars === v);
      $(`[data-tag="${x.key}"]`, el).innerHTML = tag(x.key);
      if (!v) return;
      if (st[x.key].mine) { msg.innerHTML = `<button class="sm" data-rw="${x.key}">✦ ${tr('Write the comment again to match')}</button>`; $('[data-rw]', msg).onclick = () => { st[x.key].mine = false; sel.onchange(); }; return; }
      msg.innerHTML = '<span class="spin"></span> ' + tr('Tarahum AI is writing a comment that matches…'); ta.disabled = true;
      try { const r = await api(`/api/appraisals/${aid}/comment`, { method: 'POST', body: { area: x.key, score: v, lang: LANG } }); ta.value = r.comment || ta.value; msg.textContent = ''; }
      catch (e) { msg.textContent = e.message; }
      ta.disabled = false;
    };
  });
  $('#apSave', el).onclick = async () => { await api(`/api/appraisals/${aid}`, { method: 'PUT', body: body() }); toast(tr('Saved'), 'ok'); };
  $('#apFinal', el).onclick = async () => {
    if (!await apAsk(tr('Accept and make final'), tr('Make this appraisal final? You can reopen it later if something must change.'), tr('Make final'))) return;
    await api(`/api/appraisals/${aid}/final`, { method: 'POST', body: body() }); toast(tr('The appraisal is final – download the PDF for HR.'), 'ok'); apEditor(el, aid);
  };
  const again = async (b, rescore) => {
    b.disabled = true; $('#apAiMsg', el).innerHTML = '<span class="spin"></span> ' + tr('Tarahum AI is reading the records…');
    try {
      await api(`/api/appraisals/${aid}`, { method: 'PUT', body: body() });   // what he wrote himself is kept
      await api(`/api/appraisals/${aid}/auto`, { method: 'POST', body: { notes: $('#apNotes', el).value, lang: LANG, rescore } });
      apEditor(el, aid);
    } catch (err) { $('#apAiMsg', el).textContent = err.message; b.disabled = false; }
  };
  $('#apAi', el).onclick = (e) => again(e.currentTarget, false);
  $('#apRescore', el).onclick = (e) => again(e.currentTarget, true);
}
(() => { const st = document.createElement('style'); st.textContent = '.ap-sum{display:grid;grid-template-columns:repeat(auto-fit,minmax(170px,1fr));gap:12px;margin-bottom:16px}.ap-sc{display:flex;flex-direction:column;align-items:flex-start;gap:4px;text-align:start;border:1px solid var(--line);background:var(--panel);border-radius:16px;padding:14px 16px;cursor:pointer;box-shadow:var(--shadow);font:inherit;color:inherit;transition:.15s}.ap-sc span{font-size:12.5px;color:var(--ink-2);font-weight:600}.ap-sc b{font-size:26px;font-weight:800;letter-spacing:-.02em}.ap-sc.on{border-color:#2563eb;box-shadow:0 0 0 3px rgba(37,99,235,.14)}.ap-sc:hover{transform:translateY(-1px)}.ap-sc.done b{color:#059669}.ap-sc.draft b{color:#d97706}.ap-sc.none b{color:#64748b}.ap-sc.avg{cursor:default}.ap-card{padding-top:14px}.ap-filters{display:flex;flex-wrap:wrap;gap:8px;align-items:center;margin-bottom:8px}.ap-filters select{width:auto;min-width:150px;max-width:230px}.ap-search{display:flex;align-items:center;gap:8px;border:1px solid var(--line);border-radius:12px;padding:0 12px;background:#fff;flex:1;min-width:220px;color:var(--ink-3)}.ap-search input{border:0!important;box-shadow:none!important;padding:9px 0!important;background:transparent;flex:1;min-width:0}.ap-table td{vertical-align:middle;padding-top:10px;padding-bottom:10px}.ap-row{cursor:pointer}.ap-row:hover td{background:#f8faff}.ap-who{display:flex;align-items:center;gap:10px;min-width:210px}.ap-who b{display:block;font-size:13.5px;line-height:1.25}.ap-who small{color:var(--ink-3);font-size:12px}.ap-av{flex:none;width:36px;height:36px;border-radius:50%;display:grid;place-items:center;background:linear-gradient(135deg,#313c6f,#4a5899);color:#fff;font-weight:800;font-size:13px}.ap-av.lg{width:58px;height:58px;font-size:20px}.ap-badge{display:inline-grid;place-items:center;min-width:40px;height:28px;padding:0 8px;border-radius:9px;font-weight:800;font-size:14px}.ap-badge.good{background:#e7f8f0;color:#047857}.ap-badge.ok{background:#e8f0ff;color:#1d4ed8}.ap-badge.mid{background:#fff4e0;color:#b45309}.ap-badge.low{background:#fdecec;color:#b91c1c}.ap-badge.none{background:#f1f5f9;color:#94a3b8}.ap-st{display:inline-flex;align-items:center;gap:4px;border-radius:999px;padding:3px 10px;font-size:12.5px;font-weight:700;white-space:nowrap}.ap-st.done{background:#e7f8f0;color:#047857}.ap-st.draft{background:#fff4e0;color:#b45309}.ap-st.none{background:#f1f5f9;color:#64748b}.ap-act{text-align:end;white-space:nowrap}.ap-go{display:inline-flex!important;align-items:center;gap:6px;white-space:nowrap;border-radius:10px}.ap-head{display:flex;align-items:center;gap:16px;flex-wrap:wrap;margin:8px 0 16px}.ap-hd{flex:1;min-width:200px}.ap-hd h1{margin:0;font-size:24px}.ap-hk{display:flex;gap:22px;flex-wrap:wrap}.ap-hk>div{display:flex;flex-direction:column;gap:4px}.ap-hk span:first-child{font-size:12px;color:var(--ink-3);font-weight:600}.ap-hk b{font-size:20px}.ap-ai{margin-top:16px}.ap-mini{display:inline-block;width:70px;height:7px;border-radius:9px;background:#e8edf5;vertical-align:middle;overflow:hidden}.ap-mini i{display:block;height:100%;border-radius:9px}.ap-ai textarea{width:100%;margin:8px 0}'; document.head.appendChild(st); })();
