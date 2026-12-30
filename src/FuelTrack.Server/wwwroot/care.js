// v0.16.1 (agreed with Faraz Moula, 25 Dec 2026): Vehicle care - bills read by Tarahum AI and filed to the right vehicle,
// cost per vehicle, Tarahum AI advice, the weekly inspection (photos, damages, two signatures, PDF) and the weekly
// preventive-maintenance checklist. Fleet vans and Tarahum cars. (c) 2026 Faraz Moula. All rights reserved.
// v0.16.4: Vehicle care is a tab inside Fleet (not its own menu item)
{ const f = NAV.find((n) => n.id === 'fleet'); const s0 = f.show; f.show = () => s0() || !!S.me?.isVehicleInspector; }
ROUTES.care = pageCare;
ICON.care = '<path d="M14.7 6.3a4 4 0 0 0-5.4 5.4L3 18l3 3 6.3-6.3a4 4 0 0 0 5.4-5.4l-2.5 2.5-2.4-.6-.6-2.4z"/>';

const KINDS = ['Service', 'Repair', 'Tyres', 'Accident', 'Registration', 'Insurance', 'Permit', 'Fine', 'CarWash', 'Fuel', 'Purchase', 'Other'];
const KIND_LABEL = { CarWash: 'Car wash', Fuel: 'Petrol' };   // v0.17.15
const VERDICT = { keep: ['good', 'Keep'], repair: ['warn', 'Repair'], watch: ['warn', 'Watch'], sell: ['bad', 'Sell'], replace: ['bad', 'Replace'] };
const SIDE_AR = { Front: 'الأمام', Back: 'الخلف', Left: 'اليسار', Right: 'اليمين', AC: 'المكيف', Cabin: 'داخل المقصورة' };
const aedN = (v) => (v == null ? '—' : 'AED ' + n0(v));

async function pageCare(el, id, q) {
  // inside Fleet: the Fleet tabs on top, Vehicle care selected
  el.classList.add('fx');
  const inner = document.createElement('div');
  el.innerHTML = fleetHeadHtml('care');
  el.appendChild(inner);
  wireFleetTabs(el);
  return pageCareBody(inner, id, q);
}
async function pageCareBody(el, id, q) {
  if (q.get('ins')) return careInspection(el, q.get('ins'));
  if (q.get('check')) return careCheck(el, q.get('check'));
  if (id) return careVehicle(el, id);
  const tab = q.get('t') || 'vehicles';
  const r = await api('/api/care/vehicles');
  el.innerHTML = `<div class="page-head"><div><h1>${tr('Vehicle care')}</h1><div class="muted">${tr('Costs, bills, weekly inspections and checklists for the fleet vans and Tarahum cars')}</div></div></div>
    <div class="tabs" style="margin-bottom:12px"><button data-t="vehicles" class="${tab === 'vehicles' ? 'active' : ''}">${tr('Vehicles')}</button>
      ${r.office ? `<button data-t="bills" class="${tab === 'bills' ? 'active' : ''}">${tr('Upload bills')}${r.waiting ? ` <span class="chip warn">${r.waiting}</span>` : ''}</button>` : ''}</div>
    <div id="careBox"></div>`;
  $$('[data-t]', el).forEach((b) => b.onclick = () => (location.hash = '#/care?t=' + b.dataset.t));
  const box = $('#careBox', el);
  if (tab === 'bills') { let all = r.vehicles; try { all = (await api('/api/care/vehicles/refs')).vehicles; } catch { } return careBills(box, all); }   // v0.17.42: private cars too
  const cases = await api('/api/care/cases').catch(() => ({ cases: [] }));
  const due = r.vehicles.filter((v) => v.inspectionDue || v.checkDue).length;
  const max = Math.max(1, ...r.vehicles.map((v) => v.costs.total));
  box.innerHTML = `${due ? `<div class="notice warn">${due} ${tr('vehicle(s) due for the weekly inspection or checklist')}</div>` : ''}
    <div class="card"><h2>${tr('Cost per vehicle')} <span class="small muted">${fmtDate(r.from + 'T08:00:00Z')} – ${fmtDate(r.to + 'T08:00:00Z')}</span></h2>
    <div class="table-wrap"><table><thead><tr><th>${tr('Vehicle')}</th><th class="num">${tr('Total')}</th><th style="width:18%"></th><th class="num">${tr('Per km')}</th><th class="num">${tr('Fuel')}</th><th class="num">${tr('Repairs and service')}</th><th class="num">${tr('Renewals')}</th><th>${tr('Inspection')}</th><th>${tr('Checklist')}</th><th>${tr('Tarahum AI')}</th></tr></thead><tbody>
    ${r.vehicles.sort((a, b) => b.costs.total - a.costs.total).map((v) => { const c = v.costs; const rep = c.maintenance + c.tyres + c.accident;
      return `<tr class="click" data-v="${v.id}"><td><b>${esc(v.plate)}</b><div class="small muted">${esc(v.name)} · ${v.kind === 'car' ? tr('Tarahum car') : v.kind === 'private' ? tr('Private car (staff)') : tr('Fleet van')}</div></td>
        <td class="num"><b>${aedN(c.total)}</b></td><td><div class="ap-t"><i style="width:${c.total / max * 100}%;background:#4f46e5"></i></div></td><td class="num">${c.perKm != null ? c.perKm.toFixed(2) : '—'}</td>
        <td class="num">${n0(c.fuel)}</td><td class="num">${n0(rep)}</td><td class="num">${n0(c.renewals)}</td>
        <td>${v.inspectionDue ? `<span class="chip warn">${tr('Due')}</span>` : `<span class="chip ok">${fmtDate(v.lastInspection + 'T08:00:00Z')}</span>`}</td>
        <td>${v.checkDue ? `<span class="chip warn">${tr('Due')}</span>` : `<span class="chip ok">${fmtDate(v.lastCheck + 'T08:00:00Z')}</span>`}${v.openIssues ? ` <span class="chip bad">${v.openIssues} ${tr('to fix')}</span>` : ''}</td>
        <td>${v.advice ? `<span class="chip ${VERDICT[v.advice.verdict]?.[0] || 'info'}" title="${esc(v.advice.headline)}">${tr(VERDICT[v.advice.verdict]?.[1] || v.advice.verdict)}</span>` : '<span class="small muted">—</span>'}</td></tr>`; }).join('')}
    </tbody></table></div></div>`;
  $$('[data-v]', box).forEach((t) => t.onclick = () => (location.hash = '#/care/' + t.dataset.v));
  if (cases.cases?.length) { const c = document.createElement('div'); box.prepend(c); careCases(c, cases); }
}

// ---------------------------------------------------------------- v0.16.5: investigations of new damage
// v0.16.6: the real 3D model's state under the viewer, with Make / Remake
function model3dLine(el, i, m3, done) {
  const box = $('#c3dReal', el); if (!box || !m3) return;
  const btn = (label) => m3.canRemake ? `<button class="sm" id="c3dMake">${tr(label)}</button>` : '';   // super users only
  box.innerHTML = !m3.hasKey ? `<div class="notice info small">✦ ${tr('A real 3D model of this vehicle is made by Tarahum AI from its photos once a Tripo3D key is added (Settings > AI services). The drawn model is shown until then.')}</div>`
    : m3.state === 'ready' ? `<div class="small muted">✦ ${(m3.message || '').startsWith('Catalogue') ? tr('3D model of the same make and model, made by Tarahum AI from a clean catalogue photo') : tr('Real 3D model made by Tarahum AI from this vehicle\'s photos')}${m3.made ? ' · ' + fmtDate(m3.made) : ''} ${btn('Remake')}</div>`
    : m3.state === 'making' || m3.state === 'queued' ? `<div class="notice info small"><span class="spin"></span> ${tr('Tarahum AI is making the real 3D model from the photos (a few minutes).')}${m3.progress ? ` ${m3.progress}%` : ''} ${tr('The drawn model is shown until it is ready.')}</div>`
    : m3.state === 'failed' ? `<div class="notice warn small">${esc(tr(m3.message || 'The real 3D model could not be made.'))} ${btn('Try again')}</div>`
    : `<div class="small muted">${m3.canMake ? tr('The real 3D model will be made when this inspection is finished.') : tr('The real 3D model is made from the front photo and at least one more side.')} ${m3.canMake ? btn('Make it now') : ''}</div>`;
  const b = $('#c3dMake', box);
  if (b) b.onclick = (e) => runBusy(e.currentTarget, async () => { await api(`/api/care/vehicles/${i.vehicleId}/model3d/remake`, { method: 'POST', body: { inspectionId: m3.state === 'ready' || m3.state === 'failed' ? null : i.id } }); toast(tr('Started – the real 3D model will appear here in a few minutes'), 'ok'); model3dLine(el, i, { ...m3, state: 'making', progress: 0 }, done); watch3d(el, i); });
  if (m3.state === 'making' || m3.state === 'queued') watch3d(el, i);
}
function watch3d(el, i) {
  clearTimeout(watch3d.t);
  watch3d.t = setTimeout(async () => {
    if (!document.body.contains(el)) return;
    const m3 = await api(`/api/care/vehicles/${i.vehicleId}/model3d/state`).catch(() => null);
    if (m3?.state === 'ready') { toast(tr('The real 3D model is ready'), 'ok'); route(); } else if (m3) model3dLine(el, i, m3);
  }, 20000);
}

const OUTCOME = { responsible: 'Responsible', not: 'Not responsible', unknown: "Can't tell" };
function careCases(box, r) {
  box.innerHTML = `<div class="card"><h2>🔎 ${tr('Damage investigations')} <span class="chip warn">${r.cases.length}</span></h2>
    <p class="small muted">${tr('New damage was found. Check who had the vehicle, investigate, and choose for each person. A supervisor or admin then confirms; a confirmed "responsible" lowers that person\'s Vehicle care score.')}</p>
    ${r.cases.map((c) => `<div class="case" data-c="${c.id}"><div class="row" style="justify-content:space-between;flex-wrap:wrap"><b>${esc(c.plate)} · ${fmtDate(c.date + 'T08:00:00Z')}</b>
        <span><span class="chip ${c.severity === 'major' ? 'bad' : c.severity === 'medium' ? 'warn' : 'info'}">${tr(c.severity)}</span> <span class="chip ${c.status === 'Proposed' ? 'warn' : 'info'}">${tr(c.status === 'Proposed' ? 'Waiting for confirmation' : 'To investigate')}</span>
        <a href="#" data-pdf="${c.inspectionId}">${tr('Inspection')}</a></span></div>
      <div class="small" style="margin:4px 0">${esc(c.description)}</div>
      <div class="small muted">${tr('Who had the vehicle')} ${c.since ? tr('since') + ' ' + fmtDate(c.since + 'T08:00:00Z') : ''}:</div>
      <div class="table-wrap"><table><tbody>${(c.candidates || []).map((p) => { const d = (c.decisions || []).find((x) => x.employeeId === p.employeeId);
        return `<tr data-e="${p.employeeId}"><td><b>${esc(p.name)}</b><div class="small muted">${esc(p.role)} · ${esc(p.dates)}</div></td><td class="small">${n0(p.km)} km · ${esc(p.detail)}</td>
          <td>${c.status === 'Proposed' ? `<span class="chip ${d?.outcome === 'responsible' ? 'bad' : 'ok'}">${tr(OUTCOME[d?.outcome] || '—')}</span>${d?.note ? ` <span class="small muted">${esc(d.note)}</span>` : ''}`
            : `<select data-o>${Object.entries(OUTCOME).map(([k, l]) => `<option value="${k}" ${(d?.outcome || 'unknown') === k ? 'selected' : ''}>${tr(l)}</option>`).join('')}</select> <input data-n placeholder="${esc(tr('Note'))}" value="${esc(d?.note || '')}">`}</td></tr>`; }).join('')
        || `<tr><td class="empty">${tr('No one recorded with the vehicle in this time.')}</td></tr>`}</tbody></table></div>
      ${c.status === 'Proposed' ? `<div class="small muted">${tr('Decided by')} ${esc(c.decidedBy || '')}</div>${r.canConfirm ? `<div class="row" style="gap:6px;margin-top:6px"><input data-cn placeholder="${esc(tr('Note (optional)'))}" style="flex:1"><button class="sm primary" data-ok="1">${tr('Confirm')}</button><button class="sm" data-ok="0">${tr('Send back')}</button></div>` : ''}`
        : `${c.confirmNote ? `<div class="small"><b>${tr('Sent back')}:</b> ${esc(c.confirmNote)}</div>` : ''}<button class="sm primary" data-save style="margin-top:6px">${tr('Save decision')}</button>`}</div>`).join('')}</div>`;
  $$('[data-pdf]', box).forEach((a) => a.onclick = (e) => { e.preventDefault(); location.hash = '#/care?ins=' + a.dataset.pdf; });
  $$('.case', box).forEach((card) => {
    const id = card.dataset.c;
    $('[data-save]', card)?.addEventListener('click', (e) => runBusy(e.currentTarget, async () => {
      const decisions = $$('tr[data-e]', card).map((tr_) => ({ employeeId: tr_.dataset.e, outcome: $('[data-o]', tr_).value, note: $('[data-n]', tr_).value || null }));
      await api(`/api/care/cases/${id}`, { method: 'PUT', body: { decisions } }); toast(tr('Saved – waiting for confirmation'), 'ok'); route();
    }));
    $$('[data-ok]', card).forEach((b) => b.onclick = (e) => runBusy(e.currentTarget, async () => {
      await api(`/api/care/cases/${id}/confirm`, { method: 'POST', body: { agree: b.dataset.ok === '1', note: $('[data-cn]', card).value || null } }); toast(tr('Saved'), 'ok'); route();
    }));
  });
}

// ---------------------------------------------------------------- bills: drop many, AI files them, a person confirms
async function careBills(box, vehicles) {
  const vOpt = (sel) => `<option value="">${tr('— choose the vehicle —')}</option>` + vehicles.map((v) => `<option value="${v.id}" ${v.id === sel ? 'selected' : ''}>${esc(v.plate)} · ${esc(v.name)}</option>`).join('');
  box.innerHTML = `<div class="card"><h2>✦ ${tr('Upload bills, invoices and maintenance reports')}</h2>
      <p class="small muted">${tr('Drop as many as you like: PDF, photos, Word or Excel. Tarahum AI reads each one, finds the vehicle by its plate and files it. Check and confirm below.')} ${tr('A PDF with many bills scanned together is split by itself: each bill gets its own card to check.')}</p>
      <label class="drop" id="bDrop"><input type="file" id="bFiles" multiple accept=".pdf,.jpg,.jpeg,.png,.webp,.docx,.xlsx" hidden><b>${tr('Choose files')}</b> ${tr('or drop them here')}</label>
      <div id="bOut" style="margin-top:10px"></div></div>
    <div class="card"><h2>${tr('Waiting for a check')}</h2><div id="bWait"><div class="fx-loading"><span class="spin"></span></div></div></div>`;
  const send = async (list0) => {
    if (!list0.length) return;
    const out = $('#bOut', box); out.innerHTML = '';
    // v0.17.34: a PDF with several pages is a scan of many bills: Tarahum AI splits it and each bill is checked on its own card
    const single = [];
    for (const f of [...list0]) {
      if (/\.pdf$/i.test(f.name) && typeof billSplitFlow === 'function' && (await billPageCount(f)) > 1) {
        const sub = document.createElement('div'); sub.className = 'bs-wrap'; out.appendChild(sub);
        try { await billSplitFlow(f, sub, vehicles, () => loadWait()); } catch (e) { sub.innerHTML = `<div class="notice warn">${esc(f.name)}: ${esc(e.message)}</div>`; }
      } else single.push(f);
    }
    return sendSingle(single);
  };
  const sendSingle = async (list) => {
    if (!list.length) return;
    const out = document.createElement('div'); $('#bOut', box).appendChild(out);
    out.innerHTML = `<div class="notice"><span class="spin"></span> ${tr('Tarahum AI is reading')} ${list.length} ${tr('file(s)…')}</div>`;
    const fd = new FormData(); [...list].forEach((f) => fd.append('files', f));
    try {
      const res = await careJob('/api/care/bills', fd, out);   // v0.17.56: in the background (no error 524)
      out.innerHTML = `<ul class="pf-sum">${res.map((x) => `<li>${esc(x.file)}: ${x.ok ? (x.plate ? `<span class="chip ok">${esc(x.plate)}</span> ${esc(x.kind)} · ${esc(x.title || '')} · ${aedN(x.costAed)}` : `<span class="chip warn">${tr('vehicle not found')}</span> ${x.plateOnDocument ? esc(x.plateOnDocument) : ''}`) : `<span class="chip ${x.duplicate ? 'info' : 'bad'}">${esc(x.message)}</span>`}</li>`).join('')}</ul>`;
    } catch (e) { out.innerHTML = `<div class="notice warn">${esc(e.message)}</div>`; }
    loadWait();
  };
  $('#bFiles', box).onchange = (e) => send(e.target.files);
  const drop = $('#bDrop', box);
  drop.ondragover = (e) => { e.preventDefault(); drop.classList.add('on'); };
  drop.ondragleave = () => drop.classList.remove('on');
  drop.ondrop = (e) => { e.preventDefault(); drop.classList.remove('on'); send(e.dataTransfer.files); };
  const loadWait = async () => {
    const w = await api('/api/care/bills/waiting');
    const el = $('#bWait', box);
    if (!w.length) { el.innerHTML = `<div class="empty">${tr('Nothing waiting.')}</div>`; return; }
    el.innerHTML = w.map((b) => `<div class="bill" data-b="${b.id}">
        <div class="bill-g"><label>${tr('Vehicle')}<select data-f="vehicleId">${vOpt(b.vehicleId === '00000000-0000-0000-0000-000000000000' ? '' : b.vehicleId)}</select>${b.plateOnDocument ? `<small class="muted">${tr('on the document')}: ${esc(b.plateOnDocument)}</small>` : ''}${!b.plate ? ` <button class="sm" data-a="new" type="button">➕ ${tr('Add as new vehicle')}</button>` : ''}</label>
        <label>${tr('What')}<select data-f="kind">${KINDS.map((k) => `<option value="${k}" ${k === b.kind ? 'selected' : ''}>${esc(tr(KIND_LABEL[k] || k))}</option>`).join('')}</select></label>
        <label>${tr('Date')}<input type="date" data-f="date" value="${b.date}"></label>
        <label>${tr('Cost (AED)')}<input type="number" step="0.01" data-f="costAed" value="${b.costAed ?? ''}"></label>
        <label style="grid-column:1/-1">${tr('Title')}<input data-f="title" value="${esc(b.title)}"></label></div>
        <div class="small muted">${esc(b.workshop || '')}${b.referenceNo ? ' · #' + esc(b.referenceNo) : ''}${b.odometerKm ? ` · ${n0(b.odometerKm)} km` : ''}${b.details ? ' · ' + esc(b.details) : ''}</div>
        ${b.lines?.length ? `<div class="small" style="margin-top:4px">${b.lines.map((l) => `${esc(l.description)} <b>${l.amountAed != null ? n0(l.amountAed) : ''}</b> <span class="muted">(${esc(l.category)})</span>`).join(' · ')}</div>` : ''}
        <div class="row" style="gap:6px;margin-top:8px"><button class="primary sm" data-a="ok">${tr('Confirm')}</button><button class="sm" data-a="file">${tr('View file')}</button><button class="sm danger" data-a="del">${tr('Remove')}</button></div></div>`).join('');
    $$('[data-b]', el).forEach((card) => {
      const id = card.dataset.b;
      const val = (f) => $(`[data-f="${f}"]`, card).value;
      $('[data-a="ok"]', card).onclick = (e) => runBusy(e.currentTarget, async () => {
        await api(`/api/care/bills/${id}/confirm`, { method: 'POST', body: { vehicleId: val('vehicleId') || null, kind: val('kind'), date: val('date'), title: val('title'), costAed: val('costAed') === '' ? null : Number(val('costAed')) } });
        toast(tr('Filed'), 'ok'); card.remove();
      });
      $('[data-a="file"]', card).onclick = () => openDocument(`/api/care/records/${id}/file`, tr('Bill'));
      const nb = $('[data-a="new"]', card);
      if (nb) nb.onclick = async (e) => {
        e.preventDefault();
        const b = w.find((x) => x.id === id); const nv = await quickAddVehicle(b?.plateOnDocument || '');
        if (!nv) return;
        if (!vehicles.some((v) => v.id === nv.id)) vehicles.push({ id: nv.id, plate: nv.plate, name: nv.name, kind: nv.kind });
        const sel = $('[data-f="vehicleId"]', card); sel.innerHTML = vOpt(nv.id); nb.remove();
      };
      $('[data-a="del"]', card).onclick = async () => { if (!confirm(tr('Remove this upload?'))) return; await api(`/api/care/bills/${id}/confirm`, { method: 'POST', body: { remove: true } }); card.remove(); };
    });
  };
  loadWait();
}

// ---------------------------------------------------------------- one vehicle
async function careVehicle(el, id) {
  const r = await api(`/api/care/vehicles/${id}`);
  S.aiRecord = { page: (location.hash || '#/').slice(2).split('?')[0], key: 'vehicle:' + id };   // v0.17.16
  const v = r.vehicle, c = r.costsYear, a = r.advice;
  const cats = Object.entries(c.byCategory || {}).sort((x, y) => y[1] - x[1]);
  const catMax = Math.max(1, ...cats.map((x) => x[1]));
  el.innerHTML = `<div class="page-head"><div><a href="#/care" class="small">‹ ${tr('Vehicle care')}</a><h1>${esc(v.plate)}</h1><div class="muted">${esc(v.name)}${v.year ? ' · ' + v.year : ''} · ${v.kind === 'car' ? tr('Tarahum car') : tr('Fleet van')}${v.km ? ` · ${n0(v.km)} km` : ''}</div></div><div class="spacer"></div>
      <button class="primary" id="cvIns">📷 ${tr('New inspection')}</button><button id="cvChk">☑ ${tr('Weekly checklist')}</button></div>
    <div class="tiles"><div class="tile hi"><div class="label">${tr('Cost, last 12 months')}</div><div class="value">${aedN(c.total)}</div><div class="sub">${c.perKm != null ? c.perKm.toFixed(2) + ' ' + tr('AED per km') : ''}</div></div>
      <div class="tile"><div class="label">${tr('Fuel')}</div><div class="value">${aedN(c.fuel)}</div><div class="sub">${n0(c.km)} km</div></div>
      <div class="tile"><div class="label">${tr('Repairs and service')}</div><div class="value">${aedN(c.maintenance + c.tyres + c.accident + (c.wash || 0))}</div><div class="sub">${tr('tyres')} ${n0(c.tyres)} · ${tr('accident')} ${n0(c.accident)}${c.wash ? ` · ${tr('car wash')} ${n0(c.wash)}` : ''}</div></div>
      <div class="tile"><div class="label">${tr('Renewals and fines')}</div><div class="value">${aedN(c.renewals + c.fines)}</div><div class="sub">${tr('since bought')}: ${aedN(r.costsAll.total)}</div></div></div>
    <div class="card"><div class="row" style="justify-content:space-between"><h2>✦ ${tr('Tarahum AI advice')}</h2><button class="sm" id="cvAdv">${a ? tr('Ask again') : tr('Ask Tarahum AI')}</button></div><div id="cvAdvBox">${adviceHtml(a)}</div></div>
    ${cats.length ? `<div class="card"><h2>${tr('Where the repair money went')}</h2><div class="ap-bars">${cats.map(([k, x]) => `<div class="ap-bar"><div class="ap-l"><b>${esc(tr(k))}</b></div><div class="ap-t"><i style="width:${x / catMax * 100}%;background:#4f46e5"></i></div><div class="ap-v"><b>${aedN(x)}</b></div><div class="ap-c"></div></div>`).join('')}</div></div>` : ''}
    <div class="card" id="cvPapers"><span class="spin"></span></div>
    ${serviceCard(r)}
    <div class="card"><h2>${tr('Weekly inspections')}</h2>${r.inspections.length ? `<div class="table-wrap"><table><tbody>${r.inspections.map((i) => `<tr><td>${fmtDate(i.date + 'T08:00:00Z')}</td>
        <td>${i.status === 'Done' ? (i.newDamages ? `<span class="chip bad">${i.newDamages} ${tr('new damage')}</span>` : `<span class="chip ok">${tr('No new damage')}</span>`) : `<span class="chip warn">${tr('Not finished')}</span>`}</td>
        <td class="small">${esc(i.aiSummary || '')}${i.usersBetween ? `<div class="muted">${tr('Used by')}: ${esc(i.usersBetween)}</div>` : ''}</td><td class="small">${esc([i.inspector1, i.inspector2].filter(Boolean).join(', '))}</td>
        <td>${i.status === 'Done' ? `<a href="#" data-pdf="${i.id}">PDF</a>` : `<a href="#/care?ins=${i.id}">${tr('Continue')}</a>`}</td></tr>`).join('')}</tbody></table></div>` : `<div class="empty">${tr('No inspections yet.')}</div>`}</div>
    <div class="card"><h2>${tr('Weekly checklist')}</h2>${r.checks.length ? r.checks.map((k) => `<div class="chk"><div class="row" style="justify-content:space-between"><b>${fmtDate(k.date + 'T08:00:00Z')}</b><span class="small muted">${esc([k.driver && tr('Driver') + ': ' + k.driver, k.inspector && tr('By') + ': ' + k.inspector].filter(Boolean).join(' · '))}</span></div>
        <div class="chk-items">${k.items.map((it) => `<span class="chip ${it.ok ? 'ok' : it.fixedUtc ? 'info' : 'bad'}">${it.ok ? '✓' : it.fixedUtc ? '✓ ' + tr('fixed') : '✗'} ${esc(tr(it.label))}${it.note ? ' – ' + esc(it.note) : ''}${!it.ok && !it.fixedUtc ? ` <a href="#" data-fix="${k.id}|${it.key}">${tr('Mark fixed')}</a>` : ''}</span>`).join(' ')}</div>
        ${k.correctiveAction ? `<div class="small"><b>${tr('Corrective action')}:</b> ${esc(k.correctiveAction)}</div>` : ''}</div>`).join('') : `<div class="empty">${tr('No checklist yet.')}</div>`}</div>
    <div class="card" id="cvRecs"><div class="row" style="justify-content:space-between;align-items:center"><h2>${tr('Bills and records')}</h2>${r.records.length ? selBar() : ''}</div>${r.records.length ? `<div class="table-wrap"><table><tbody>${r.records.map((x) => `<tr><td style="width:28px"><input type="checkbox" data-sel="${x.id}" style="width:auto"></td><td>${fmtDate(x.date + 'T08:00:00Z')}</td><td><span class="chip info">${esc(tr(KIND_LABEL[x.kind] || x.kind))}</span>${x.confirmed ? '' : ` <span class="chip warn">${tr('to check')}</span>`}${x.estimateAed != null && x.costAed == null ? ` <span class="chip warn">${tr('Estimate')}</span>` : ''}${x.supporting ? ` <span class="chip">${tr('Supporting')}</span>` : ''}${x.checks ? ` <span class="chip bad" title="${esc(tr('Things to check'))}">⚠ ${x.checks}</span>` : ''}</td>
        <td><b>${esc(x.title)}</b><div class="small muted">${esc(x.workshop || '')}${x.odometerKm ? ` · ${n0(x.odometerKm)} km` : ''}</div></td><td class="num">${x.costAed != null ? aedN(x.costAed) : x.estimateAed != null ? `<span class="muted">${aedN(x.estimateAed)}</span>` : '—'}${x.sharePct ? `<div class="small muted">${x.sharePct}% ${tr('share')}</div>` : ''}</td><td><a href="#" data-rdet="${x.id}">${tr('Details')}</a>${x.hasFile ? ` · <a href="#" data-file="${x.id}">${tr('File')}</a>` : ''}</td></tr>`).join('')}</tbody></table></div>` : `<div class="empty">${tr('No bills yet. Upload them on the Vehicle care page.')}</div>`}</div>`;
  loadPapers(id);
  $('#cvIns').onclick = (e) => runBusy(e.currentTarget, async () => { const x = await api('/api/care/inspections', { method: 'POST', body: { vehicleId: id, odometerKm: v.km || null } }); location.hash = '#/care?ins=' + x.id; });
  $('#cvChk').onclick = () => (location.hash = `#/care?check=${id}`);
  wireSelDelete($('#cvRecs'), () => route());
  if (v.kind === 'private') { $('#cvIns').hidden = true; $('#cvChk').hidden = true; }   // v0.17.42: inspections and checklists are for fleet and Tarahum cars
  if ($('#cvDates')) $('#cvDates').onclick = () => editDates(id, r.service);   // v0.17.15
  $('#cvAdv').onclick = (e) => runBusy(e.currentTarget, async () => { $('#cvAdvBox').innerHTML = `<div class="notice"><span class="spin"></span> ${tr('Tarahum AI is looking at the costs, repairs and known problems of this model…')}</div>`; $('#cvAdvBox').innerHTML = adviceHtml(await api(`/api/care/vehicles/${id}/advice`, { method: 'POST' })); });
  // v0.17.16 (agreed 27 Dec 2026): made by itself when there is none yet, or new bills / an inspection came in since
  if (r.adviceStale && !CARE_ADV_TRIED.has(id)) { CARE_ADV_TRIED.add(id); $('#cvAdv').click(); }
  $$('[data-pdf]', el).forEach((x) => x.onclick = (e) => { e.preventDefault(); openDocument(`/api/care/inspections/${x.dataset.pdf}/report?format=pdf`, tr('Vehicle inspection')); });
  $$('[data-file]', el).forEach((x) => x.onclick = (e) => { e.preventDefault(); openDocument(`/api/care/records/${x.dataset.file}/file`, tr('Bill')); });
  // v0.17.34: the bill's details first (date, purpose, cost, lines, what to check), then the document, download or correct
  let vehs = null;
  $$('[data-rdet]', el).forEach((x) => x.onclick = async (e) => { e.preventDefault(); vehs ||= (await api('/api/care/vehicles')).vehicles; billDetails(x.dataset.rdet, vehs, () => route()); });
  $$('[data-fix]', el).forEach((x) => x.onclick = async (e) => { e.preventDefault(); const [cid, key] = x.dataset.fix.split('|'); await api(`/api/care/checks/${cid}/fix/${key}`, { method: 'POST' }); toast(tr('Saved'), 'ok'); route(); });
}

// ---------------------------------------------------------------- v0.17.15: papers, oil and service (vans and Tarahum cars)
const CARE_ADV_TRIED = new Set();
function serviceCard(r) {
  const s = r.service; if (!s) return '';
  const today = new Date().toISOString().slice(0, 10);
  const soon = new Date(Date.now() + 30 * 864e5).toISOString().slice(0, 10);
  const dt = (d) => !d ? `<span class="muted">${tr('not entered')}</span>` : `<span class="chip ${d < today ? 'bad' : d <= soon ? 'warn' : 'ok'}">${fmtDate(d + 'T08:00:00Z')}</span>`;
  const km = (k) => k == null ? '' : (s.km != null && s.km >= k ? `<span class="chip bad">${n0(k)} km</span>` : s.km != null && s.km >= k - 1000 ? `<span class="chip warn">${n0(k)} km</span>` : `${n0(k)} km`);
  const row = (label, val) => `<tr><td>${tr(label)}</td><td>${val}</td></tr>`;
  return `<div class="card"><div class="row" style="justify-content:space-between"><h2>${tr('Papers, oil and service')}</h2>${r.canEditDates ? `<button class="sm" id="cvDates">${tr('Edit')}</button>` : ''}</div>
    <div class="table-wrap"><table><tbody>
      ${row('Registration (Mulkiya) valid until', dt(s.registrationExpiry))}
      ${row('Insurance valid until', dt(s.insuranceExpiry))}
      ${row('Next oil change', s.oilNextKm != null || s.oilNextDate ? `${km(s.oilNextKm)}${s.oilNextDate ? ' · ' + dt(s.oilNextDate) : ''} <span class="small muted">${esc(tr('from'))} ${esc(s.oilNextSource || '')}</span>` : `<span class="muted">${tr('not entered')}</span>`)}
      ${row('Next service', s.nextServiceDate || s.nextServiceKm != null ? `${s.nextServiceDate ? dt(s.nextServiceDate) : ''} ${km(s.nextServiceKm)}` : `<span class="muted">${tr('not entered')}</span>`)}
      ${row('Odometer now', s.km != null ? n0(s.km) + ' km' : '—')}
    </tbody></table></div>
    <div class="small muted">${tr('Filled automatically when the registration, insurance and workshop bills are uploaded in Upload bills and confirmed. The To-do list reminds 30 days before.')}</div></div>`;
}

function editDates(id, s) {
  s = s || {};
  const num = (n, v, ph = '') => `<input type="number" name="${n}" data-type="number" value="${v ?? ''}" placeholder="${ph}">`;
  const date = (n, v) => `<input type="date" name="${n}" data-type="nullable" value="${v || ''}">`;
  modal(tr('Papers, oil and service'), `<div class="grid two" style="gap:10px">
      ${field(tr('Registration (Mulkiya) valid until'), date('registrationExpiry', s.registrationExpiry))}
      ${field(tr('Insurance valid until'), date('insuranceExpiry', s.insuranceExpiry))}
      ${field(tr('Next oil change at (km)'), num('oilNextKm', s.oilNextKm))}
      ${field(tr('Next service date'), date('nextServiceDate', s.nextServiceDate))}
      ${field(tr('Next service at (km)'), num('nextServiceKm', s.nextServiceKm))}
      ${field(tr('Service every (km)'), num('serviceIntervalKm', s.serviceIntervalKm, '10000'))}
      ${field(tr('Service every (months)'), num('serviceIntervalMonths', s.serviceIntervalMonths, '6'))}</div>`,
  [{ label: tr('Cancel') }, { label: tr('Save'), cls: 'primary', onClick: async (m, close) => {
    await api(`/api/care/vehicles/${id}/dates`, { method: 'PUT', body: readForm(m) }); close(); toast(tr('Saved'), 'ok'); route();
  } }]);
}

function adviceHtml(a) {
  if (!a) return `<div class="small muted">${tr('Tarahum AI looks at this vehicle\'s costs, repairs and inspections, searches online for known problems of the model, and says whether to keep, repair or sell it and what inspectors should check.')}</div>`;
  const [cls, word] = VERDICT[a.verdict] || ['info', a.verdict];
  return `<div class="adv"><span class="chip ${cls} big">${tr(word)}</span> <b>${esc(a.headline)}</b></div>
    ${a.conclusion ? `<div class="notice info" style="margin-top:8px">🔎 <b>${tr('Conclusion')}:</b> ${esc(a.conclusion)}</div>` : ''}
    ${a.driverLinks?.length ? `<h4>${tr('Linked to the driving')}</h4><ul class="pf-sum">${a.driverLinks.map((x) => `<li><b>${esc(x.driver)}</b>: ${esc(x.finding)}</li>`).join('')}</ul>` : ''}
    ${a.prevent?.length ? `<h4>${tr('How to stop it happening again')}</h4><ul class="pf-sum">${a.prevent.map((x) => `<li>${esc(x)}</li>`).join('')}</ul>` : ''}
    ${a.reasons?.length ? `<h4>${tr('Why')}</h4><ul class="pf-sum">${a.reasons.map((x) => `<li>${esc(x)}</li>`).join('')}</ul>` : ''}
    ${a.patterns?.length ? `<h4>${tr('Patterns found')}</h4><ul class="pf-sum">${a.patterns.map((x) => `<li>${esc(x)}</li>`).join('')}</ul>` : ''}
    ${a.causes?.length ? `<h4>${tr('Likely causes and fixes')}</h4><div class="table-wrap"><table><thead><tr><th>${tr('Problem')}</th><th>${tr('Likely cause')}</th><th>${tr('Fix')}</th></tr></thead><tbody>${a.causes.map((x) => `<tr><td>${esc(x.issue)}</td><td>${esc(x.likelyCause)}</td><td>${esc(x.fix)}</td></tr>`).join('')}</tbody></table></div>` : ''}
    ${a.inspectorChecks?.length ? `<h4>${tr('What the next inspection should check')}</h4><ul class="pf-sum">${a.inspectorChecks.map((x) => `<li>${esc(x)}</li>`).join('')}</ul>` : ''}
    ${a.fleetNote ? `<div class="notice">${esc(a.fleetNote)}</div>` : ''}`;
}

// ---------------------------------------------------------------- the inspection (phone, iPad or computer)
async function careInspection(el, id) {
  const i = await api(`/api/care/inspections/${id}`);
  const done = i.status === 'Done';
  const bySide = (s) => i.photos.filter((p) => p.side === s);
  const dmg = (p) => (p.damages || []).map((d, k) => `<label class="dmg ${d.isNew ? 'new' : ''}"><input type="checkbox" data-d="${p.id}|${k}" ${d.confirmed !== false ? 'checked' : ''} ${done ? 'disabled' : ''}>
      <b>${esc(tr(d.type))}</b> – ${esc(d.where)} <span class="muted">(${esc(tr(d.severity))})</span>${d.isNew ? ` <span class="chip bad">${tr('NEW')}</span>` : ''}</label>`).join('') || `<div class="small muted">${tr('No damage found.')}</div>`;
  el.innerHTML = `<div class="page-head"><div><a href="#/care/${i.vehicleId}" class="small">‹ ${esc(i.plate)}</a><h1>${tr('Vehicle inspection')} · ${esc(i.plate)}</h1><div class="muted">${done ? tr('Finished') : tr('Take a photo of each side and inside the cabin. Tarahum AI marks the damage; untick anything that is not damage.')}</div></div></div>
    <div class="card"><div class="form-grid">
      <label>${tr('Inspection date')}<input type="date" id="iDate" value="${i.date}" ${done ? 'disabled' : ''}></label>
      <label>${tr('Next inspection')}<input type="date" id="iNext" value="${i.next || ''}" ${done ? 'disabled' : ''}></label>
      <label>${tr('Odometer (km)')}<input type="number" id="iOdo" value="${i.odometerKm ?? ''}" ${done ? 'disabled' : ''}></label>
      <label>${tr('2nd inspector')}<select id="iIns2" ${done ? 'disabled' : ''}><option value="">—</option>${i.inspectors.filter((x) => x.id !== i.inspector1Id).map((x) => `<option value="${x.id}" ${x.id === i.inspector2Id ? 'selected' : ''}>${esc(x.fullName)}</option>`).join('')}</select></label>
      <label style="grid-column:1/-1">${tr('Notes')}<textarea id="iNotes" rows="2" ${done ? 'disabled' : ''}>${esc(i.notes || '')}</textarea></label></div></div>
    <div class="card"><div class="row" style="justify-content:space-between;flex-wrap:wrap;gap:6px"><h3 style="margin:0">🚗 ${tr('3D model')} <span class="small muted" id="c3dName"></span></h3>
        <div class="row" style="gap:4px">${['front', 'left', 'back', 'right'].map((x) => `<button class="sm" data-turn="${x}">${tr(x[0].toUpperCase() + x.slice(1))}</button>`).join('')}</div></div>
      <div id="car3d" class="car3d"><div class="fx-loading"><span class="spin"></span> ${tr('Making the 3D model of this vehicle…')}</div></div>
      <div class="small muted">${done ? '' : tr('Spin with one finger, zoom with two. Tap the body to mark damage; tap a mark to see or remove it.')} <span class="c3d-key"><i style="background:#f59e0b"></i>${tr('minor')} <i style="background:#ea580c"></i>${tr('medium')} <i style="background:#dc2626"></i>${tr('major')} · ${tr('blue ring = found by Tarahum AI')}</span></div>
      <div id="c3dReal" style="margin-top:6px"></div>
      <div id="c3dList" class="chk-items" style="margin-top:6px"></div></div>
    <div class="ins-grid">${i.sides.map((s) => `<div class="card ins-side"><h3>${tr(s === 'AC' ? 'AC' : s === 'Cabin' ? 'Inside the cabin' : s + ' side')}</h3>
      ${bySide(s).map((p) => `<div class="ins-ph"><img data-ph="${p.id}" alt=""><div>${dmg(p)}${p.note ? `<div class="small muted">${esc(p.note)}</div>` : ''}</div></div>`).join('')}
      ${done ? '' : `<label class="drop sm"><input type="file" accept="image/*" capture="environment" data-side="${s}" hidden>📷 ${bySide(s).length ? tr('Add another photo') : tr('Take photo')}</label>`}</div>`).join('')}</div>
    <div class="card"><h3>${tr('Vehicle Inspection & Damage Responsibility Declaration')}</h3><p class="small">${esc(i.declaration)}</p>
      <div class="sig-grid">${[1, 2].map((n) => `<div><b>${n === 1 ? tr('1st inspected by') : tr('2nd inspected by')}:</b> ${esc((n === 1 ? i.inspector1 : i.inspector2) || '—')} ${(n === 1 ? i.signed1 : i.signed2) ? `<span class="chip ok">${tr('Signed')}</span>` : ''}
        ${done ? '' : `<canvas class="sig" data-sig="${n}" width="500" height="160"></canvas><div class="row" style="gap:6px"><button class="sm" data-clear="${n}">${tr('Clear')}</button><button class="sm primary" data-save="${n}">${tr('Save signature')}</button></div>`}</div>`).join('')}</div></div>
    ${done ? `<div class="card"><div class="notice ${i.newDamages ? 'warn' : ''}">${esc(i.aiSummary || '')}${i.usersBetween ? ` ${tr('Used since the last inspection by')}: ${esc(i.usersBetween)}` : ''}</div><button class="primary" id="iPdf">📄 ${tr('Download report (PDF)')}</button></div>`
      : `<div class="row" style="gap:8px;margin-bottom:30px"><button class="primary" id="iFinish">${tr('Finish inspection')}</button><button id="iDraft">📄 ${tr('Download report (draft)')}</button><button class="danger" id="iDel">${tr('Delete')}</button></div>`}`;
  $$('img[data-ph]', el).forEach(async (img) => { try { img.src = await photoUrl(`/api/care/photos/${img.dataset.ph}`); } catch { } });
  $$('img[data-ph]', el).forEach((img) => img.onclick = () => openGallery(i.photos.map((p) => ({ src: `/api/care/photos/${p.id}`, cap: p.side })), i.photos.findIndex((p) => p.id === img.dataset.ph)));
  // ---- the 3D model with the marks (AI ones from the photos, placed on the body part; manual ones where tapped)
  const manual = (i.marks || []).map((m) => ({ ...m, source: 'manual' }));
  const aiMarks = () => i.photos.flatMap((p) => (p.damages || []).filter((d) => d.confirmed !== false).map((d) => ({ type: d.type, zone: d.zone || 'other', severity: d.severity, isNew: d.isNew, note: d.where, source: 'ai' })));
  let viewer = null;
  const allMarks = () => [...aiMarks(), ...manual].map((m) => ({ ...m, label: `${tr(m.type)} · ${tr(ZONE_LABEL[m.zone] || m.zone)}` }));
  const drawList = () => {
    const nAi = aiMarks().length;
    $('#c3dList', el).innerHTML = allMarks().length ? `<div class="c3d-rows">${allMarks().map((m, k) => `<div class="c3d-row" data-k="${k}"><span class="c3d-n sev-${m.severity || 'minor'}">${k + 1}</span>
        <div><b>${esc(tr(m.type))}</b> · ${esc(tr(ZONE_LABEL[m.zone] || m.zone))} · ${esc(tr(m.severity || ''))}${m.isNew ? ` <span class="chip bad">${tr('NEW')}</span>` : ''}
        <div class="small muted">${m.source === 'ai' ? '✦ ' + tr('Found by Tarahum AI') : tr('Marked by the inspector')}${m.note ? ' – ' + esc(m.note) : ''}</div></div>
        ${!done && m.source === 'manual' ? `<a href="#" data-rm="${k - nAi}" title="${esc(tr('Remove'))}">✕</a>` : ''}</div>`).join('')}</div>` : `<span class="small muted">${tr('No damage marked.')}</span>`;
    // v0.17.5: tapping a mark in the list turns the vehicle to it, zooms in and brings the 3D view on screen
    $$('.c3d-row', el).forEach((r) => r.onclick = (e) => { if (e.target.closest('[data-rm]')) return;
      $$('.c3d-row', el).forEach((x) => x.classList.toggle('hl', x === r));
      $('#car3d', el)?.scrollIntoView({ behavior: 'smooth', block: 'center' });
      viewer?.focus(+r.dataset.k); });
    $$('[data-rm]', el).forEach((a) => a.onclick = (e) => { e.preventDefault(); manual.splice(+a.dataset.rm, 1); saveMarks(); });
  };
  const saveMarks = async () => { viewer?.setMarks(allMarks()); drawList(); if (!done) await api(`/api/care/inspections/${id}/marks`, { method: 'PUT', body: { marksJson: JSON.stringify(manual.map(({ source, ...m }) => m)) } }).catch(fail); };
  (async () => {
    try {
      const [shape, m3] = await Promise.all([api(`/api/care/vehicles/${i.vehicleId}/shape`), api(`/api/care/vehicles/${i.vehicleId}/model3d/state`).catch(() => null)]);
      $('#c3dName', el).textContent = shape.note ? '· ' + shape.note : '';
      model3dLine(el, i, m3, done);
      viewer = await mountCar3D($('#car3d', el), shape, { glbUrl: m3?.url,
        onPick: done ? null : (pt, zone) => {
          const m = modal(`${tr('Mark damage')} · ${tr(ZONE_LABEL[zone] || zone)}`, `<div class="form-grid">
              <label>${tr('What')}<select id="mkT">${['dent', 'scratch', 'crack', 'broken', 'missing', 'paint', 'rust', 'other'].map((x) => `<option value="${x}">${tr(x)}</option>`).join('')}</select></label>
              <label>${tr('Size')}<select id="mkS"><option value="minor">${tr('minor')}</option><option value="medium">${tr('medium')}</option><option value="major">${tr('major')}</option></select></label>
              <label>${tr('Body part')}<select id="mkZ">${Object.entries(ZONE_LABEL).map(([k, l]) => `<option value="${k}" ${k === zone ? 'selected' : ''}>${tr(l)}</option>`).join('')}</select></label>
              <label style="grid-column:1/-1">${tr('Note')}<input id="mkN" placeholder="${esc(tr('e.g. 10 cm scratch near the handle'))}"></label>
              <label style="grid-column:1/-1;display:flex;gap:8px;align-items:center;flex-direction:row"><input type="checkbox" id="mkNew" checked style="width:auto"> ${tr('New since the last inspection')}</label></div>`,
            [{ label: tr('Cancel') }, { label: tr('Add mark'), cls: 'primary', onClick: async (mm, close) => {
              manual.push({ id: Math.random().toString(36).slice(2), ...pt, zone: $('#mkZ', mm).value, type: $('#mkT', mm).value, severity: $('#mkS', mm).value, note: $('#mkN', mm).value || null, isNew: $('#mkNew', mm).checked });
              close(); await saveMarks();
            } }]);
        },
        onMarkTap: (k) => { viewer?.focus(k); const row = $(`.c3d-row[data-k="${k}"]`, el); $$('.c3d-row', el).forEach((x) => x.classList.toggle('hl', x === row)); row?.scrollIntoView({ block: 'nearest', behavior: 'smooth' }); },
      });
      viewer.setMarks(allMarks()); drawList();
      if (m3?.url && !viewer.real) $('#c3dReal', el).innerHTML = `<div class="notice warn small">${tr('The real 3D model could not be shown, so the drawn one is shown.')} ${esc(CAR3D.lastError || '')}</div>`;
      $$('[data-turn]', el).forEach((b) => b.onclick = () => viewer.turn(b.dataset.turn));
      // v0.17.26: a finished inspection's report uses the vehicle's current 3D model (after a remake from its own photos)
      if (done && viewer.real) { await new Promise((w) => setTimeout(w, 1200)); await api(`/api/care/inspections/${id}/views`, { method: 'POST', body: viewer.views() }).catch(() => { }); }
    } catch (e) { $('#car3d', el).innerHTML = `<div class="notice warn">${esc(e.message)}</div>`; }
    if (done) api(`/api/care/inspections/${id}/report?format=pdf`, { raw: true }).catch(() => { });   // made in the background, so View is instant
  })();
  if (done) {
    $('#iPdf').onclick = () => openDocument(`/api/care/inspections/${id}/report?format=pdf`, tr('Vehicle inspection')); return;
  }
  $('#iDraft').onclick = (e) => runBusy(e.currentTarget, async () => { await saveHead(); if (viewer) await api(`/api/care/inspections/${id}/views`, { method: 'POST', body: viewer.views() }).catch(() => {}); openDocument(`/api/care/inspections/${id}/report?format=pdf`, tr('Vehicle inspection')); });
  const saveHead = () => api(`/api/care/inspections/${id}`, { method: 'PUT', body: { date: $('#iDate').value, nextDate: $('#iNext').value, odometerKm: $('#iOdo').value ? Number($('#iOdo').value) : null, notes: $('#iNotes').value, inspector2Id: $('#iIns2').value || null } }).catch(fail);
  ['#iDate', '#iNext', '#iOdo', '#iNotes', '#iIns2'].forEach((s) => $(s).onchange = saveHead);
  $$('input[data-side]', el).forEach((inp) => inp.onchange = async () => {
    const f = inp.files[0]; if (!f) return;
    const lab = inp.closest('label'); lab.innerHTML = `<span class="spin"></span> ${tr('Tarahum AI is checking the photo…')}`;
    const fd = new FormData(); fd.append('side', inp.dataset.side); fd.append('file', await shrinkPhoto(f));
    try { await api(`/api/care/inspections/${id}/photo`, { method: 'POST', form: fd }); } catch (e) { fail(e); }
    route();
  });
  $$('[data-d]', el).forEach((cb) => cb.onchange = async () => {
    const [pid] = cb.dataset.d.split('|');
    const p = i.photos.find((x) => x.id === pid);
    const list = (p.damages || []).map((d, k) => ({ ...d, confirmed: $(`[data-d="${pid}|${k}"]`, el).checked }));
    await api(`/api/care/photos/${pid}`, { method: 'PUT', body: { damagesJson: JSON.stringify(list) } }).catch(fail);
    p.damages = list; viewer?.setMarks(allMarks()); drawList();
  });
  // signatures drawn with a finger, stylus or mouse
  $$('canvas.sig', el).forEach((cv) => {
    const g = cv.getContext('2d'); g.lineWidth = 3; g.lineCap = 'round'; g.strokeStyle = '#0f172a';
    let draw = false;
    const pos = (e) => { const b = cv.getBoundingClientRect(); const t = e.touches ? e.touches[0] : e; return [(t.clientX - b.left) * cv.width / b.width, (t.clientY - b.top) * cv.height / b.height]; };
    const start = (e) => { e.preventDefault(); draw = true; const [x, y] = pos(e); g.beginPath(); g.moveTo(x, y); cv.dataset.ink = '1'; };
    const move = (e) => { if (!draw) return; e.preventDefault(); const [x, y] = pos(e); g.lineTo(x, y); g.stroke(); };
    const end = () => { draw = false; };
    cv.addEventListener('pointerdown', start); cv.addEventListener('pointermove', move); window.addEventListener('pointerup', end);
    cv.style.touchAction = 'none';
  });
  $$('[data-clear]', el).forEach((b) => b.onclick = () => { const cv = $(`canvas[data-sig="${b.dataset.clear}"]`, el); cv.getContext('2d').clearRect(0, 0, cv.width, cv.height); cv.dataset.ink = ''; });
  $$('[data-save]', el).forEach((b) => b.onclick = (e) => runBusy(e.currentTarget, async () => {
    const n = +b.dataset.save; const cv = $(`canvas[data-sig="${n}"]`, el);
    if (!cv.dataset.ink) { toast(tr('Please sign in the box.'), 'bad'); return; }
    if (n === 2 && !$('#iIns2').value) { toast(tr('Choose the 2nd inspector first.'), 'bad'); return; }
    await saveHead();
    await api(`/api/care/inspections/${id}/sign`, { method: 'POST', body: { who: n, png: cv.toDataURL('image/png') } });
    toast(tr('Signature saved'), 'ok'); route();
  }));
  $('#iFinish').onclick = (e) => runBusy(e.currentTarget, async () => { await saveHead();
    // v0.17.10: a signature drawn but not saved yet is saved now (no need to press "Save signature" first)
    for (const n of [1, 2]) {
      const cv = $(`canvas[data-sig="${n}"]`, el);
      if (cv && cv.dataset.ink) {
        if (n === 2 && !$('#iIns2').value) { toast(tr('Choose the 2nd inspector first.'), 'bad'); return; }
        await api(`/api/care/inspections/${id}/sign`, { method: 'POST', body: { who: n, png: cv.toDataURL('image/png') } });
        cv.dataset.ink = '';
      }
    } if (viewer) await api(`/api/care/inspections/${id}/views`, { method: 'POST', body: viewer.views() }).catch(() => {}); const r = await api(`/api/care/inspections/${id}/finish`, { method: 'POST' }); toast(r.newDamages ? `${r.newDamages} ${tr('new damage – supervisors told')}` : tr('Inspection finished'), r.newDamages ? 'bad' : 'ok'); route(); });
  $('#iDel').onclick = async () => { if (!confirm(tr('Delete this inspection?'))) return; await api(`/api/care/inspections/${id}`, { method: 'DELETE' }); location.hash = '#/care/' + i.vehicleId; };
}

/** Photos from phones are made smaller (long side 1600 px) before upload: faster and enough to see damage. */
async function shrinkPhoto(file) {
  try {
    const bmp = await createImageBitmap(file, { imageOrientation: 'from-image' });
    const s = Math.min(1, 1600 / Math.max(bmp.width, bmp.height));
    const c = document.createElement('canvas'); c.width = Math.round(bmp.width * s); c.height = Math.round(bmp.height * s);
    c.getContext('2d').drawImage(bmp, 0, 0, c.width, c.height);
    const blob = await new Promise((ok) => c.toBlob(ok, 'image/jpeg', 0.85));
    return new File([blob], 'photo.jpg', { type: 'image/jpeg' });
  } catch { return file; }
}

// ---------------------------------------------------------------- the weekly checklist
async function careCheck(el, vehicleId) {
  const [f, r] = await Promise.all([api('/api/care/checks/form'), api(`/api/care/vehicles/${vehicleId}`)]);
  const v = r.vehicle;
  el.innerHTML = `<div class="page-head"><div><a href="#/care/${vehicleId}" class="small">‹ ${esc(v.plate)}</a><h1>${tr('Weekly checklist')} · ${esc(v.plate)}</h1><div class="muted">${tr('Preventive maintenance: tick each item. Anything not OK needs a corrective action and stays open until fixed.')}</div></div></div>
    <div class="card"><div class="form-grid"><label>${tr('Date')}<input type="date" id="cDate" value="${new Date(Date.now() + 4 * 3600000).toISOString().slice(0, 10)}"></label>
      <label>${tr('Driver')}<select id="cDrv"><option value="">—</option>${f.drivers.map((d) => `<option value="${d.id}">${esc(d.fullName)}</option>`).join('')}</select></label></div>
      <div class="chk-form">${f.items.map((it) => `<div class="chk-row" data-k="${it.key}"><b>${esc(LANG === 'ar' ? it.labelAr : it.label)}</b>
        <div class="seg"><button class="on" data-ok="1">✓ ${tr('OK')}</button><button data-ok="0">✗ ${tr('Not OK')}</button></div>
        <input placeholder="${esc(tr('Note (optional)'))}" data-note><label class="small"><input type="file" accept="image/*" capture="environment" data-photo hidden>📷 ${tr('Photo')}</label></div>`).join('')}</div>
      <label style="display:block;margin-top:10px">${tr('Corrective action (if any)')}<textarea id="cAct" rows="2" style="width:100%"></textarea></label>
      <div style="margin-top:10px"><button class="primary" id="cSave">${tr('Save checklist')}</button></div></div>`;
  $$('.chk-row', el).forEach((row) => $$('[data-ok]', row).forEach((b) => b.onclick = () => { $$('[data-ok]', row).forEach((x) => x.classList.toggle('on', x === b)); row.classList.toggle('bad', b.dataset.ok === '0'); }));
  $$('[data-photo]', el).forEach((p) => p.onchange = () => { p.closest('label').lastChild.textContent = ' ✓ ' + tr('photo added'); });
  $('#cSave').onclick = (e) => runBusy(e.currentTarget, async () => {
    const items = $$('.chk-row', el).map((row) => ({ key: row.dataset.k, ok: $('[data-ok].on', row).dataset.ok === '1', note: $('[data-note]', row).value || null }));
    const res = await api('/api/care/checks', { method: 'POST', body: { vehicleId, date: $('#cDate').value, driverId: $('#cDrv').value || null, items, correctiveAction: $('#cAct').value || null } });
    for (const row of $$('.chk-row', el)) {
      const file = $('[data-photo]', row).files[0];
      if (file) { const fd = new FormData(); fd.append('file', await shrinkPhoto(file)); await api(`/api/care/checks/${res.id}/photo/${row.dataset.k}`, { method: 'POST', form: fd }).catch(() => {}); }
    }
    toast(res.open ? `${res.open} ${tr('item(s) to fix – supervisors told')}` : tr('Checklist saved'), res.open ? 'bad' : 'ok');
    location.hash = '#/care/' + vehicleId;
  });
}


// ---- v0.17.26 (agreed with Faraz Moula, 28 Dec 2026): papers - mulkiya and insurance read by Tarahum AI, required details, all documents
const PAPER_FIELDS = [
  ['plateCode', 'Plate code', 'text'], ['plateNo', 'Plate number', 'text'], ['emirate', 'Emirate', 'text'],
  ['registrationExpiry', 'Registration expiry', 'date'], ['insuranceExpiry', 'Insurance expiry', 'date'], ['firstRegistration', 'First registration date', 'date'],
  ['engineNo', 'Engine number', 'text'], ['chassisNo', 'Chassis number', 'text'], ['insurer', 'Insurer name', 'text'], ['policyNo', 'Policy number', 'text'],
  ['make', 'Make', 'text'], ['model', 'Model', 'text'], ['year', 'Year', 'number'], ['colour', 'Colour', 'text'],
];
const PAPER_REQ = { plateNo: 1, plateCode: 1, registrationExpiry: 1, insuranceExpiry: 1, firstRegistration: 1, engineNo: 1, chassisNo: 1, insurer: 1 };
const DOC_KIND = { Registration: '🪪 Mulkiya', Insurance: '🛡️ Insurance', Service: '🔧 Service', Repair: '🛠️ Repair', Fuel: '⛽ Fuel', CarWash: '🧽 Car wash', Tyres: '🛞 Tyres', Accident: '💥 Accident', Fine: '🚦 Fine', Permit: '📜 Permit', Purchase: '🧾 Purchase', Other: '📄 Other' };
async function loadPapers(id, note) {
  const box = $('#cvPapers'); if (!box) return;
  let p; try { p = await api(`/api/care/vehicles/${id}/papers`); } catch (e) { box.innerHTML = `<div class="notice bad">${esc(e.message)}</div>`; return; }
  const val = (k) => k === 'registrationExpiry' || k === 'insuranceExpiry' ? p[k] : k === 'make' || k === 'model' || k === 'year' ? p[k] : p.details?.[k];
  const reqTile = (r) => `<div class="pp-doc ${r.doc ? 'ok' : 'miss'}"><div class="pp-ic">${r.doc ? '✓' : '!'}</div><div style="flex:1;min-width:0"><b>${esc(tr(r.label))}</b>
      <div class="small muted">${r.doc ? `${tr('Uploaded')} ${fmtDate(r.doc.date + 'T08:00:00Z')}${r.doc.expiry ? ' · ' + tr('expires') + ' ' + fmtDate(r.doc.expiry + 'T08:00:00Z') : ''}` : tr('Not uploaded yet')}</div></div>
      ${r.doc ? `<button class="sm" data-view="${r.doc.id}" data-t="${esc(tr(r.label))}">${tr('View')}</button>` : ''}
      ${p.canEdit ? `<label class="sm primary pp-up">${r.doc ? tr('Upload new') : '📷 ' + tr('Upload')}<input type="file" accept="image/*,application/pdf" multiple hidden data-up="${r.key}"></label>` : ''}</div>`;
  const kinds = [...new Set(p.documents.map((d) => d.kind))];
  box.innerHTML = `<div class="row" style="justify-content:space-between;align-items:center"><h2>🗂️ ${tr('Papers and documents')}</h2>
      ${p.missing.length || p.missingDocs.length ? `<span class="chip warn">${p.missing.length + p.missingDocs.length} ${tr('missing')}</span>` : `<span class="chip ok">✓ ${tr('Complete')}</span>`}</div>
    <div class="pp-docs">${p.required.map(reqTile).join('')}</div>
    <div id="ppNote">${note || ''}</div>
    ${p.missing.length || p.missingDocs.length ? `<div class="notice warn small">⚠ ${tr('Still missing')}: <b>${esc([...p.missingDocs, ...p.missing].map((x) => tr(x)).join(', '))}</b>. ${tr('Supervisors are reminded every week until it is filled.')}</div>` : ''}
    <div class="form pp-form" id="ppForm">${PAPER_FIELDS.map(([k, l, t]) => `<label class="field${PAPER_REQ[k] && !val(k) ? ' pp-need' : ''}"><span>${tr(l)}${PAPER_REQ[k] ? ' *' : ''}</span>
      <input name="${k}" type="${t}" value="${esc(val(k) ?? '')}"${p.canEdit ? '' : ' disabled'}${t === 'text' ? ' dir="auto"' : ''}></label>`).join('')}</div>
    ${p.canEdit ? `<button class="primary" id="ppSave">${tr('Save details')}</button>` : ''}
    <div class="row" style="justify-content:space-between;align-items:center;margin:18px 0 6px"><h3 style="margin:0">${tr('All documents')} <span class="muted small">(${p.documents.length})</span></h3>${p.canEdit && p.documents.length ? selBar() : ''}</div>
    ${p.documents.length ? `<div class="pp-filter">${['all', ...kinds].map((k) => `<button class="chip${k === 'all' ? ' on' : ''}" data-f="${k}">${k === 'all' ? tr('All') : esc(tr(DOC_KIND[k] || k))}</button>`).join('')}</div>
    <div class="table-wrap"><table><thead><tr><th>${tr('Type')}</th><th>${tr('Document')}</th><th>${tr('Date')}</th><th>${tr('Expires')}</th><th></th></tr></thead><tbody>
      ${p.documents.map((d) => `<tr data-k="${d.kind}">${p.canEdit ? `<td style="width:28px"><input type="checkbox" data-sel="${d.id}" style="width:auto"></td>` : ''}<td>${esc(tr(DOC_KIND[d.kind] || d.kind))}</td><td><b dir="auto">${esc(d.title || d.name || '')}</b>${d.supplier ? `<div class="small muted">${esc(d.supplier)}${d.costAed != null ? ' · ' + aedN(d.costAed) : ''}</div>` : ''}</td>
        <td>${fmtDate(d.date + 'T08:00:00Z')}</td><td>${d.expiry ? fmtDate(d.expiry + 'T08:00:00Z') : '—'}</td><td><button class="sm" data-view="${d.id}" data-t="${esc(d.title || d.name || '')}">${tr('View')}</button></td></tr>`).join('')}</tbody></table></div>`
      : `<div class="empty">${tr('No documents uploaded yet.')}</div>`}`;
  // v0.17.28: papers already uploaded (before, or from the phone) are read by Tarahum AI by itself and the empty details filled
  if (p.unread > 0 && !box.dataset.reading) {
    box.dataset.reading = '1';
    $('#ppNote').innerHTML = `<div class="notice info"><span class="spin"></span> ${tr('Tarahum AI is reading the uploaded papers and filling the empty details…')}</div>`;
    api(`/api/care/vehicles/${id}/papers/read`, { method: 'POST' }).then((r) => {
      let h = r.filled?.length ? `<div class="notice ok small">✓ ${tr('Filled from the uploaded papers')}: <b>${esc(r.filled.map((x) => tr(x)).join(', '))}</b></div>` : '';
      if (r.conflicts?.length) h += `<div class="notice warn small"><b>${tr('The document shows a different value – check:')}</b>${r.conflicts.map((c) => `<div class="row" style="gap:8px;margin-top:4px;flex-wrap:wrap">${esc(tr(c.field))}: <s>${esc(c.current)}</s> → <b dir="auto">${esc(c.read)}</b> <button class="sm" data-take="${esc(c.field)}" data-v="${esc(c.read)}">${tr('Use the document value')}</button></div>`).join('')}</div>`;
      loadPapers(id, h).then(() => { delete box.dataset.reading; });
    }).catch((e) => { $('#ppNote').innerHTML = `<div class="notice warn small">${esc(e.message)}</div>`; delete box.dataset.reading; });
  }
  $$('[data-view]', box).forEach((b) => b.onclick = () => openDocument(`/api/care/records/${b.dataset.view}/file`, b.dataset.t || tr('Document')));
  wireSelDelete(box, () => loadPapers(id));   // v0.17.43
  $$('[data-f]', box).forEach((b) => b.onclick = () => { $$('[data-f]', box).forEach((x) => x.classList.toggle('on', x === b)); $$('tr[data-k]', box).forEach((r) => (r.hidden = b.dataset.f !== 'all' && r.dataset.k !== b.dataset.f)); });
  $$('[data-up]', box).forEach((inp) => inp.onchange = async () => {
    if (!inp.files.length) return;
    const fd = new FormData(); fd.append('kind', inp.dataset.up); [...inp.files].forEach((f) => fd.append('files', f));
    $('#ppNote').innerHTML = `<div class="notice info"><span class="spin"></span> ${tr('Tarahum AI is reading the document and filling the details…')}</div>`;
    try {
      const r = await api(`/api/care/vehicles/${id}/papers`, { method: 'POST', form: fd });
      let h = '';
      if (r.filled?.length) h += `<div class="notice ok small">✓ ${tr('Filled from the document')}: <b>${esc(r.filled.map((x) => tr(x)).join(', '))}</b></div>`;
      else if (!r.read) h += `<div class="notice warn small">${tr('The document was saved, but Tarahum AI could not read it. Type the details below.')}</div>`;
      if (r.conflicts?.length) h += `<div class="notice warn small"><b>${tr('The document shows a different value – check:')}</b>${r.conflicts.map((c) => `<div class="row" style="gap:8px;margin-top:4px;flex-wrap:wrap">${esc(tr(c.field))}: <s>${esc(c.current)}</s> → <b dir="auto">${esc(c.read)}</b> <button class="sm" data-take="${esc(c.field)}" data-v="${esc(c.read)}">${tr('Use the document value')}</button></div>`).join('')}</div>`;
      await loadPapers(id, h);
    } catch (e) { $('#ppNote').innerHTML = `<div class="notice bad">${esc(e.message)}</div>`; }
  });
  const FIELD_OF = { 'Plate code': 'plateCode', 'Plate number': 'plateNo', Emirate: 'emirate', 'Engine number': 'engineNo', 'Chassis number': 'chassisNo', 'First registration date': 'firstRegistration',
    'Insurer name': 'insurer', 'Policy number': 'policyNo', Colour: 'colour', 'Registration expiry': 'registrationExpiry', 'Insurance expiry': 'insuranceExpiry', Make: 'make', Model: 'model', Year: 'year' };
  $$('[data-take]', box).forEach((b) => b.onclick = (e) => runBusy(e.currentTarget, async () => {
    const k = FIELD_OF[b.dataset.take]; if (!k) return;
    await api(`/api/care/vehicles/${id}/papers`, { method: 'PUT', body: { values: { [k]: b.dataset.v } } });
    toast(tr('Saved'), 'ok'); await loadPapers(id);
  }));
  if ($('#ppSave')) $('#ppSave').onclick = (e) => runBusy(e.currentTarget, async () => {
    const values = {}; $$('#ppForm input', box).forEach((i) => (values[i.name] = i.value || null));
    await api(`/api/care/vehicles/${id}/papers`, { method: 'PUT', body: { values } });
    toast(tr('Saved'), 'ok'); await loadPapers(id);
  });
}


// ---------------------------------------------------------------- v0.17.43 (asked 29 Dec 2026): select and delete bills, records and documents
function selBar() {
  return `<div class="row" style="gap:8px;align-items:center"><label class="small"><input type="checkbox" data-selall style="width:auto"> ${tr('Select all')}</label><button class="sm danger" data-delsel disabled>🗑 ${tr('Delete selected')}</button></div>`;
}
function wireSelDelete(box, done) {
  if (!box) return;
  const all = $('[data-selall]', box), del = $('[data-delsel]', box);
  if (!del) return;
  const picks = () => $$('[data-sel]', box).filter((c) => c.checked && !c.closest('tr')?.hidden);
  const upd = () => { const n = picks().length; del.disabled = !n; del.textContent = `🗑 ${tr('Delete selected')}${n ? ` (${n})` : ''}`; };
  $$('[data-sel]', box).forEach((c) => { c.onclick = (e) => e.stopPropagation(); c.onchange = upd; });
  if (all) all.onchange = () => { $$('[data-sel]', box).forEach((c) => { if (!c.closest('tr')?.hidden) c.checked = all.checked; }); upd(); };
  del.onclick = () => {
    const ids = picks().map((c) => c.dataset.sel); if (!ids.length) return;
    modal(tr('Delete selected'), `<p>${ids.length} ${tr('record(s) will be deleted and no longer counted in the costs. A copy is kept for the admin.')}</p><div class="form"><label>${tr('Type DELETE to confirm')}<input name="confirm" autocomplete="off"></label></div>`,
      [{ label: tr('Cancel') }, { label: tr('Delete'), cls: 'danger', onClick: async (m, close) => {
        await api('/api/fleet/records/delete', { method: 'POST', body: { ids, confirm: readForm(m).confirm } });
        close(); toast(tr('Deleted'), 'ok'); done && done();
      } }]);
  };
}
