// v0.20.0 (asked by Faraz Moula, 1 Jan 2027): performance records from both apps (every month since the first record) and
// appraisals written with Tarahum AI's help, downloaded as a Tarahum PDF for HR. (c) 2027 Faraz Moula. All rights reserved.
NAV.splice(NAV.findIndex((n) => n.id === 'performance') + 1, 0, { id: 'appraisals', label: 'Performance records & appraisals', show: () => !!S.me?.hasReports || isOffice() });
ROUTES.appraisals = pageAppraisals;

const AP_NUM = (v) => (v === null || v === undefined || v === '–' ? '–' : v);
function apBar(score) {
  if (score === null || score === undefined) return '<span class="muted">–</span>';
  const c = score >= 85 ? '#059669' : score >= 75 ? '#2563eb' : score >= 60 ? '#d97706' : '#dc2626';
  return `<span class="ap-bar"><i style="width:${Math.max(4, score)}%;background:${c}"></i></span> <b>${score}</b>`;
}
function apMonthName(m) { try { return new Date(m + '-01T08:00:00Z').toLocaleDateString(LANG === 'ar' ? 'ar-AE' : 'en-GB', { month: 'short', year: 'numeric' }); } catch { return m; } }
function apAddMonths(m, k) { const d = new Date(m + '-01T08:00:00Z'); d.setUTCMonth(d.getUTCMonth() + k); return d.toISOString().slice(0, 7); }

async function pageAppraisals(el, id, q) {
  const p = new URLSearchParams(location.hash.split('?')[1] || '');
  if (p.get('a')) return apEditor(el, p.get('a'));
  if (p.get('p')) return apPerson(el, p.get('p'));
  const r = await api('/api/appraisals/people');
  el.innerHTML = `<div class="page-head"><div><h1>${tr('Performance records & appraisals')}</h1>
      <div class="muted">${tr('Monthly records from Tarahum Logistics and Tarahum BMS for every month since the first record. Open a person to see the records and write the appraisal with Tarahum AI.')}</div></div></div>
    ${r.bmsError ? `<div class="notice warn">${tr('Tarahum BMS figures could not be read just now')}: ${esc(r.bmsError)}</div>` : ''}
    ${r.building ? `<div class="notice info">${tr('The monthly records are being made in the background – the list fills in by itself.')}</div>` : ''}
    <div class="card"><input id="apQ" placeholder="${esc(tr('Search name, number or department'))}" style="max-width:340px;margin-bottom:10px">
    <div class="table-wrap"><table><thead><tr><th>${tr('Name')}</th><th>${tr('Department')}</th><th>${tr('Latest month')}</th><th>${tr('Average (12 months)')}</th><th>${tr('Months recorded')}</th><th>${tr('Appraisal')}</th><th></th></tr></thead>
    <tbody id="apRows"></tbody></table></div></div>`;
  const draw = () => {
    const f = ($('#apQ', el).value || '').toLowerCase();
    const rows = r.people.filter((x) => !f || `${x.name} ${x.no} ${x.department || ''}`.toLowerCase().includes(f));
    $('#apRows', el).innerHTML = rows.map((x) => `<tr>
        <td><b>${esc(x.name)}</b><div class="small muted">${esc(x.no)}${x.jobTitle ? ' · ' + esc(x.jobTitle) : ''}</div></td><td>${esc(x.department || '—')}</td>
        <td>${x.latest ? `${esc(apMonthName(x.latest.month))} · ${apBar(x.latest.score)}` : '<span class="muted">–</span>'}</td>
        <td>${apBar(x.avg12)}</td><td>${x.months}</td>
        <td>${x.appraisal ? `<span class="chip ${x.appraisal.status === 'Final' ? 'ok' : 'warn'}">${tr(x.appraisal.status === 'Final' ? 'Final' : 'Draft')}</span> <span class="small muted">${esc(x.appraisal.toMonth)}</span>` : '<span class="muted">—</span>'}</td>
        <td><a class="btn sm" href="#/appraisals?p=${x.id}">${tr('Open')} →</a></td></tr>`).join('') || `<tr><td colspan="7" class="muted">${tr('No one to show.')}</td></tr>`;
  };
  $('#apQ', el).oninput = draw; draw();
}

async function apPerson(el, pid) {
  el.innerHTML = '<div class="loading"><span class="spin"></span> ' + tr('Loading…') + '</div>';
  const r = await api(`/api/appraisals/records/${pid}`);
  const m = r.months;
  const latest = m[0]?.month || new Date().toISOString().slice(0, 7);
  const facts = (x, k) => (x.facts && x.facts[k] !== undefined ? x.facts[k] : '–');
  el.innerHTML = `<div class="page-head"><div><a class="small" href="#/appraisals">← ${tr('All people')}</a><h1>${esc(r.person.name)}</h1>
      <div class="muted">${esc(r.person.no)}${r.person.jobTitle ? ' · ' + esc(r.person.jobTitle) : ''}${r.person.department ? ' · ' + esc(r.person.department) : ''}</div></div>
      <div class="spacer"></div><button class="primary" id="apNew">✦ ${tr('Start appraisal')}</button></div>
    ${r.appraisals.length ? `<div class="card"><h2>${tr('Appraisals')}</h2><div class="table-wrap"><table><thead><tr><th>${tr('Period')}</th><th>${tr('Status')}</th><th>${tr('Overall')}</th><th>${tr('Last change')}</th><th></th></tr></thead><tbody>
      ${r.appraisals.map((a) => `<tr><td>${esc(apMonthName(a.fromMonth))} – ${esc(apMonthName(a.toMonth))}</td><td><span class="chip ${a.status === 'Final' ? 'ok' : 'warn'}">${tr(a.status === 'Final' ? 'Final' : 'Draft')}</span></td>
        <td>${a.overall ? a.overall + ' / 5' : '–'}</td><td>${fmtDT(a.updatedUtc)}</td><td><a class="btn sm" href="#/appraisals?a=${a.id}">${tr('Open')} →</a></td></tr>`).join('')}</tbody></table></div></div>` : ''}
    <div class="card"><h2>${tr('Monthly records')}</h2><div class="small muted" style="margin-bottom:8px">${tr('Score from Tarahum Logistics (out of 100) and the work in Tarahum BMS. The running month is updated every day.')}</div>
    <div class="table-wrap"><table><thead><tr><th>${tr('Month')}</th><th>${tr('Score')}</th><th>${tr('Role')}</th><th>${tr('Served (BMS)')}</th><th>${tr('Furniture')}</th><th>${tr('Clothing')}</th><th>${tr('Food')}</th>
      <th>${tr('Eligibility checks')}</th><th>${tr('Registered')}</th><th>${tr('Cancelled')}</th><th>${tr('Avg. minutes')}</th><th>${tr('Parts of the score')}</th></tr></thead><tbody>
    ${m.map((x) => `<tr><td><b>${esc(apMonthName(x.month))}</b>${x.final ? '' : ` <span class="chip">${tr('running')}</span>`}</td><td>${apBar(x.score)}</td><td>${esc(x.role || '—')}</td>
      <td>${AP_NUM(facts(x, 'served'))}</td><td>${AP_NUM(facts(x, 'servedFurniture'))}</td><td>${AP_NUM(facts(x, 'servedClothing'))}</td><td>${AP_NUM(facts(x, 'servedFood'))}</td>
      <td>${AP_NUM(facts(x, 'eligibilityChecks'))}</td><td>${AP_NUM(facts(x, 'registered'))}</td><td>${AP_NUM(facts(x, 'cancelled'))}</td><td>${AP_NUM(facts(x, 'avgServeMinutes'))}</td>
      <td class="small">${(x.parts || []).filter((p) => p.points !== null).map((p) => `${esc(p.label)} <b>${p.points}</b>`).join(' · ') || '—'}</td></tr>`).join('') || `<tr><td colspan="12" class="muted">${tr('No records yet.')}</td></tr>`}
    </tbody></table></div></div>`;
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

async function apEditor(el, aid) {
  const a = await api(`/api/appraisals/${aid}`);
  const final = a.status === 'Final';
  const ratings = a.ratings || {};
  const scores = (a.scores || []).filter((x) => x.score !== null && x.score !== undefined);
  const avg = scores.length ? Math.round(scores.reduce((s, x) => s + x.score, 0) / scores.length) : null;
  const sum = (k) => (a.scores || []).reduce((s, x) => s + (typeof x.facts?.[k] === 'number' ? x.facts[k] : 0), 0);
  const starSel = (k, v) => `<select data-r="${k}" ${final ? 'disabled' : ''}><option value="">–</option>${[5, 4, 3, 2, 1].map((n) => `<option value="${n}" ${v === n ? 'selected' : ''}>${'★'.repeat(n)}${'☆'.repeat(5 - n)} ${n}</option>`).join('')}</select>`;
  el.innerHTML = `<div class="page-head"><div><a class="small" href="#/appraisals?p=${a.person.id}">← ${esc(a.person.name)}</a>
      <h1>${tr('Appraisal')} · ${esc(a.person.name)}</h1><div class="muted">${esc(apMonthName(a.fromMonth))} – ${esc(apMonthName(a.toMonth))} · ${tr('by')} ${esc(a.manager || '')} ·
      <span class="chip ${final ? 'ok' : 'warn'}">${tr(final ? 'Final' : 'Draft')}</span></div></div>
      <div class="spacer"></div><button id="apPdf">📄 ${tr('PDF for HR')}</button>${final ? '' : `<button id="apDel" class="ghost">${tr('Remove')}</button>`}</div>
    <div class="tiles">
      <div class="tile"><div class="label">${tr('Average monthly score')}</div><div class="value">${avg ?? '–'}${avg === null ? '' : ' / 100'}</div></div>
      <div class="tile"><div class="label">${tr('Months in the period')}</div><div class="value">${(a.scores || []).length}</div></div>
      <div class="tile"><div class="label">${tr('Beneficiaries served (BMS)')}</div><div class="value">${sum('served')}</div></div>
      <div class="tile"><div class="label">${tr('Eligibility checks (BMS)')}</div><div class="value">${sum('eligibilityChecks')}</div></div></div>
    ${final ? '' : `<div class="card ap-ai"><h2>✦ ${tr('Write with Tarahum AI')}</h2>
      <div class="small muted">${tr('Tarahum AI reads the monthly records of both apps and writes the ratings, strengths, areas to improve and goals. Add your own notes first if you like. You check and change everything before saving.')}</div>
      <textarea id="apNotes" rows="2" placeholder="${esc(tr('Your notes for Tarahum AI (optional), e.g. always helps new staff, was late in March'))}"></textarea>
      <button class="primary" id="apAi">✦ ${tr('Write it for me')}</button> <span id="apAiMsg" class="small muted"></span></div>`}
    <div class="card"><h2>${tr('Ratings')}</h2><div class="table-wrap"><table><thead><tr><th>${tr('Area')}</th><th>${tr('Rating')}</th><th>${tr('Comment')}</th></tr></thead><tbody>
      ${a.areas.map((x) => `<tr><td><b>${esc(LANG === 'ar' ? x.ar : x.en)}</b><div class="small muted">${esc(tr(x.hint))}</div></td><td>${starSel(x.key, ratings[x.key]?.score ?? null)}</td>
        <td><textarea data-c="${x.key}" rows="2" ${final ? 'readonly' : ''}>${esc(ratings[x.key]?.comment || '')}</textarea></td></tr>`).join('')}</tbody></table></div></div>
    <div class="card"><div class="form">
      ${field(tr('Strengths'), `<textarea id="apS" rows="5" ${final ? 'readonly' : ''}>${esc(a.strengths || '')}</textarea>`, 'full')}
      ${field(tr('Areas to improve'), `<textarea id="apI" rows="4" ${final ? 'readonly' : ''}>${esc(a.improvements || '')}</textarea>`, 'full')}
      ${field(tr('Goals for the next period'), `<textarea id="apG" rows="4" ${final ? 'readonly' : ''}>${esc(a.goals || '')}</textarea>`, 'full')}
      ${field(tr("Manager's comments"), `<textarea id="apM" rows="3" ${final ? 'readonly' : ''}>${esc(a.managerComments || '')}</textarea>`, 'full')}
      ${final ? '' : `<div class="full"><button class="primary" id="apSave">${tr('Save draft')}</button> <button id="apFinal">✓ ${tr('Make final')}</button></div>`}</div></div>`;
  const body = () => {
    const rs = {}; a.areas.forEach((x) => { const v = $(`[data-r="${x.key}"]`, el).value; rs[x.key] = { score: v ? +v : null, comment: $(`[data-c="${x.key}"]`, el).value }; });
    return { ratings: rs, strengths: $('#apS', el).value, improvements: $('#apI', el).value, goals: $('#apG', el).value, managerComments: $('#apM', el).value };
  };
  $('#apPdf', el).onclick = () => docView({ title: tr('Appraisal'), langs: true, view: (lang) => ({ url: `/api/appraisals/${aid}/pdf?format=html&lang=${lang || LANG}` }),
    pdf: async (lang) => {
      let name = 'Appraisal.pdf';
      const blob = await pdfOr(async () => { const r = await api(`/api/appraisals/${aid}/pdf?lang=${lang || LANG}`, { raw: true });
        name = decodeURIComponent((r.headers.get('content-disposition') || '').match(/filename\*?=(?:UTF-8'')?"?([^";]+)/)?.[1] || name); return r.blob(); },
        () => fetchBlob(`/api/appraisals/${aid}/pdf?format=html&lang=${lang || LANG}`));
      return { blob, name };
    } });
  if (final) return;
  $('#apSave', el).onclick = async () => { await api(`/api/appraisals/${aid}`, { method: 'PUT', body: body() }); toast(tr('Saved'), 'ok'); };
  $('#apFinal', el).onclick = async () => {
    if (!confirm(tr('Make this appraisal final? It cannot be changed afterwards.'))) return;
    await api(`/api/appraisals/${aid}/final`, { method: 'POST', body: body() }); toast(tr('The appraisal is final – download the PDF for HR.'), 'ok'); apEditor(el, aid);
  };
  $('#apDel', el).onclick = async () => { if (!confirm(tr('Remove this draft appraisal?'))) return; await api(`/api/appraisals/${aid}`, { method: 'DELETE' }); location.hash = `#/appraisals?p=${a.person.id}`; };
  $('#apAi', el).onclick = async (e) => {
    const b = e.currentTarget; b.disabled = true; $('#apAiMsg', el).innerHTML = '<span class="spin"></span> ' + tr('Tarahum AI is reading the records…');
    try {
      await api(`/api/appraisals/${aid}`, { method: 'PUT', body: body() });   // his own ratings are kept
      const x = await api(`/api/appraisals/${aid}/ai`, { method: 'POST', body: { notes: $('#apNotes', el).value, lang: LANG } });
      a.areas.forEach((ar) => { const v = x.ratings?.[ar.key]; if (!v) return; if (v.score) $(`[data-r="${ar.key}"]`, el).value = String(v.score); if (v.comment) $(`[data-c="${ar.key}"]`, el).value = v.comment; });
      if (x.strengths) $('#apS', el).value = x.strengths; if (x.improvements) $('#apI', el).value = x.improvements; if (x.goals) $('#apG', el).value = x.goals;
      if (x.summary && !$('#apM', el).value.trim()) $('#apM', el).value = x.summary;
      $('#apAiMsg', el).textContent = tr('Done – please check and change anything, then Save draft.');
    } catch (err) { $('#apAiMsg', el).textContent = err.message; }
    b.disabled = false;
  };
}
(() => { const st = document.createElement('style'); st.textContent = '.ap-ai{margin-top:16px}.ap-bar{display:inline-block;width:70px;height:7px;border-radius:9px;background:#e8edf5;vertical-align:middle;overflow:hidden}.ap-bar i{display:block;height:100%;border-radius:9px}.ap-ai textarea{width:100%;margin:8px 0}'; document.head.appendChild(st); })();
