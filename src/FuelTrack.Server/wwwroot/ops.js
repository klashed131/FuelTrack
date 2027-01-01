// v0.15 (agreed with Faraz Moula, 24 Dec 2026): Problems page, warehouse receiving and stock, management dashboard,
// tracker (Falcon) import, best order for a day, moving items to the right donor, push notification setup.
// (c) 2026 Faraz Moula. All rights reserved.

// =====================================================================
// Problems
// =====================================================================
// v0.18.1: "Open" on a problem goes to the right card in Tarahum Nexus Settings (the settings pages are there now)
function nxProblemTarget(p) {
  const k = p.key || '', l = p.link || '';
  if (!(l === '#/settings' || l === '#/problems' || l.startsWith('/nexus#settings'))) return null;
  if (/^ai-|^live-voice/.test(k)) return 'ai/ai';
  if (/^backup-/.test(k)) return 'health/backup';
  if (k === 'bms-ai-key') return 'ai/bmslink';
  if (k === 'bms-backup-old') return 'health/maintenance';
  if (/^bms-/.test(k)) return 'health/operations';
  return 'health';
}
document.addEventListener('click', (e) => {
  const a = e.target.closest && e.target.closest('a[data-nxgo]');
  if (!a || window.top === window) return;
  e.preventDefault();
  try { window.top.location.hash = '#settings/' + a.dataset.nxgo; } catch { window.top.location.href = a.href; }
});
async function pageProblems(el, _id, q) {
  const all = q.get('all') === '1';
  const rows = await api(`/api/problems${all ? '?all=true' : ''}`);
  const sev = (p) => p.resolvedUtc ? `<span class="chip ok">${tr(p.autoResolved ? 'Fixed itself' : 'Resolved')}</span>` : p.severity === 'Error' ? `<span class="chip bad">${tr('Error')}</span>` : `<span class="chip warn">${tr('Warning')}</span>`;
  el.innerHTML = `<div class="page-head"><div><h1>${tr('Problems')}</h1><div class="muted">${tr('What failed or needs attention, so it is fixed the same day')}</div></div>
      <div class="spacer"></div><a class="btn" href="#/problems${all ? '' : '?all=1'}">${tr(all ? 'Open only' : 'Also resolved (30 days)')}</a>
      ${rows.some((p) => !p.resolvedUtc) ? `<button class="primary" id="pbFix">✦ ${tr('Fix automatically')}</button><button id="pbAll">${tr('Mark all resolved')}</button>` : ''}<button id="pbRep">📋 ${tr('Report for Claude')}</button></div>
    <div id="pbOut"></div>
    <div class="card"><div class="table-wrap"><table><thead><tr><th></th><th>${tr('Area')}</th><th>${tr('Problem')}</th><th class="num">${tr('Times')}</th><th>${tr('First')}</th><th>${tr('Last')}</th><th></th></tr></thead><tbody>
    ${rows.map((p) => `<tr class="${p.resolvedUtc ? 'muted' : ''}"><td>${sev(p)}</td><td>${esc(tr(p.area))}</td>
      <td><b>${esc(p.title)}</b>${p.detail ? `<div class="small muted" style="white-space:pre-wrap">${esc(p.detail)}</div>` : ''}${p.link ? (nxProblemTarget(p) ? `<div class="small"><a href="/nexus#settings/${nxProblemTarget(p)}" data-nxgo="${nxProblemTarget(p)}" target="_top">${tr('Open')} →</a></div>` : `<div class="small"><a href="${esc(NX_EMBED && p.link.startsWith('#') ? '/logistics/' + p.link : p.link)}"${NX_EMBED ? ' target="_blank"' : ''}>${tr('Open')} →</a></div>`) : ''}</td>
      <td class="num">${n0(p.count)}</td><td class="small">${fmtDT(p.firstUtc)}</td><td class="small">${fmtDT(p.lastUtc)}</td>
      <td>${p.resolvedUtc ? '' : `<button class="sm" data-res="${p.id}">${tr('Resolved')}</button>`}</td></tr>`).join('') || `<tr><td colspan="7" class="empty">${tr('No problems. Everything is working.')}</td></tr>`}
    </tbody></table></div></div>
    <div class="small muted">${tr('Checked every hour: disk space, database size, daily backup and its off-site copy, trips that could not be calculated, pool cars driven with nobody holding them, Tarahum AI and push. Tarahum BMS too: running, database, disk space, backups, program files and its Tarahum AI key. Many problems mark themselves fixed when the cause is gone.')}</div>`;
  // v0.17.29: speed check - the slowest screens since the service started
  el.insertAdjacentHTML('beforeend', `<div class="card" id="spdCard"><h3>${tr('Speed check')}</h3><div class="small muted">${tr('How long each screen takes to answer since the service started. Green is under 1 s.')}</div><div id="spdBox"><span class="spin"></span></div></div>`);
  api('/api/problems/speed').then((r) => {
    const col = (ms) => ms < 1000 ? '#16a34a' : ms < 3000 ? '#d97706' : '#dc2626';
    $('#spdBox', el).innerHTML = r.rows.length ? `<div class="table-wrap"><table><thead><tr><th>${tr('Screen')}</th><th class="num">${tr('Times')}</th><th class="num">${tr('Average')}</th><th class="num">${tr('Slowest')}</th><th class="num">${tr('Over 2 s')}</th></tr></thead><tbody>
      ${r.rows.map((x) => `<tr><td class="small"><code>${esc(x.path)}</code></td><td class="num">${n0(x.count)}</td><td class="num"><b style="color:${col(x.avgMs)}">${(x.avgMs / 1000).toFixed(1)} s</b></td><td class="num">${(x.maxMs / 1000).toFixed(1)} s</td><td class="num">${n0(x.slow)}</td></tr>`).join('')}</tbody></table></div>
      <div class="small muted">${tr('Since')} ${fmtDT(r.since)}</div>` : `<div class="empty">${tr('Nothing measured yet')}</div>`;
  }).catch(() => { $('#spdCard', el)?.remove(); });
  $$('[data-res]', el).forEach((b) => b.onclick = async () => { b.disabled = true; try { await api(`/api/problems/${b.dataset.res}/resolve`, { method: 'POST' }); route(); } catch (e) { fail(e); b.disabled = false; } });
  // v0.20.2 (asked by Faraz Moula): Fix automatically - real fixes checked again, steps for what needs him, Tarahum AI's advice
  const pf = $('#pbFix', el); if (pf) pf.onclick = async () => {
    pf.disabled = true; $('#pbOut', el).innerHTML = `<div class="card"><span class="spin"></span> ${tr('Fixing what can be fixed, checking both apps again and asking Tarahum AI about the rest…')}</div>`;
    try { const r = await api('/api/problems/auto-fix', { method: 'POST', body: { lang: LANG } }); pbShowFix(el, r); }
    catch (e) { $('#pbOut', el).innerHTML = `<div class="notice warn">${esc(e.message)}</div>`; }
    pf.disabled = false;
  };
  $('#pbRep', el).onclick = async (e) => {
    const b = e.currentTarget; b.disabled = true;
    try {
      const txt = await (await api('/api/problems/report', { raw: true })).text();
      try { await navigator.clipboard.writeText(txt); } catch { }
      saveBlob(new Blob([txt], { type: 'text/plain' }), `Tarahum problems report ${new Date().toISOString().slice(0, 10)}.txt`);
      toast(tr('The report is copied and downloaded – paste it to Claude for a permanent fix.'), 'ok');
    } catch (err) { toast(err.message, 'err'); }
    b.disabled = false;
  };
  const ra = $('#pbAll', el); if (ra) ra.onclick = async () => { if (!confirm(tr('Mark every open problem as resolved?'))) return; await api('/api/problems/resolve-all', { method: 'POST' }); route(); };
}

/** Red count on the Problems menu item and a banner on top of the page (admins). */
async function refreshProblemBadge() {
  if (!S.me || !['Admin', 'Developer'].includes(S.me.role)) return;
  try {
    const r = await api('/api/problems/summary');
    const a = $('.nav a[href="#/problems"]');
    if (a) { let b = $('.badge', a); if (!b) { b = document.createElement('span'); b.className = 'badge'; a.appendChild(b); } b.hidden = !r.open; b.textContent = r.open; b.classList.toggle('bad', r.errors > 0); }
    let ban = $('#probBanner');
    const page = parseHash().page;
    if (r.errors > 0 && page !== 'problems') {
      if (!ban) { ban = document.createElement('a'); ban.id = 'probBanner'; ban.className = 'prob-banner'; ban.href = '/nexus#settings/health'; ban.target = '_top'; $('.content')?.prepend(ban); }
      ban.textContent = `⚠ ${r.errors} ${tr(r.errors === 1 ? 'problem needs attention' : 'problems need attention')} – ${tr('open Nexus Settings')}`;
    } else if (ban) ban.remove();
  } catch { /* ignore */ }
}
setInterval(() => { if (S && S.access) refreshProblemBadge(); }, 120000);

// =====================================================================
// Warehouse: receiving after unloading, and the donated stock
// =====================================================================
async function fleetWarehouse(box, q) {
  const view = q.get('v') || 'receive';
  const date = q.get('date') || '';   // v0.17.31: no date = everything still waiting, oldest first
  box.innerHTML = `<div class="fx-tabs sub" style="margin-bottom:12px">${[['receive', 'Receiving'], ['stock', 'Stock'], ['in', 'Stock in'], ['out', 'Given out'], ['flow', 'Received vs donated']].map(([k, l]) =>
    `<button class="${k === view ? 'on' : ''}" data-wv="${k}">${tr(l)}</button>`).join('')}</div><div id="whBody"><div class="loading"><span class="spin"></span></div></div>`;
  $$('[data-wv]', box).forEach((b) => b.onclick = () => (location.hash = `#/fleet?t=warehouse&v=${b.dataset.wv}`));
  const body = $('#whBody', box);
  if (view === 'receive') return whReceive(body, date);
  if (view === 'in') return whStockIn(body);
  if (view === 'flow') return whFlow(body, q);
  return whStock(body, view === 'out' ? 'Distributed' : 'InStock', q);
}

async function whReceive(body, date) {
  const r = await api(`/api/warehouse/receiving${date ? '?date=' + date : ''}`);
  const st = (i) => i.receiveStatus === 'Received' ? `<span class="chip ok">${tr('Received')}${i.receivedCount != null && i.receivedCount !== i.count ? ` ${i.receivedCount}/${i.count}` : ''}</span>`
    : i.receiveStatus === 'Missing' ? `<span class="chip bad">${tr('Missing')} ${i.count - (i.receivedCount || 0)}</span>` : i.receiveStatus === 'Damaged' ? `<span class="chip warn">${tr('Damaged')}</span>` : `<span class="chip">${tr('Not checked')}</span>`;
  body.innerHTML = `<div class="card"><div class="filters" style="margin:0;align-items:center"><div class="fx-seg"><button id="whPend" class="${r.pending ? 'on' : ''}">${tr('Waiting – all dates')}</button><button id="whOne" class="${r.pending ? '' : 'on'}">${tr('One date')}</button></div>
      ${r.pending ? '' : `<label class="small muted">${tr('Collection date')} <input type="date" id="whDate" value="${r.date}"></label>`}
      <div class="spacer"></div><span class="small muted">${n0(r.received)} / ${n0(r.total)} ${tr('received')} · ${n0(r.open)} ${tr('not checked')}${r.missing ? ` · <b class="bad">${n0(r.missing)} ${tr('missing')}</b>` : ''}</span></div></div>
    ${r.groups.map((g, gi) => `${r.pending && (gi === 0 || r.groups[gi - 1].date !== g.date) ? `<h3 class="wh-day">${fmtDate(g.date + 'T08:00:00Z')} ${g.daysWaiting > 0 ? `<span class="chip ${g.daysWaiting >= 2 ? 'bad' : 'warn'}">${g.daysWaiting} ${tr(g.daysWaiting === 1 ? 'day waiting' : 'days waiting')}</span>` : `<span class="chip">${tr('today')}</span>`}</h3>` : ''}<div class="card"><div class="fx-card-h"><h2>${esc(g.donor)}</h2><span class="small muted">${esc(g.driver || '')} · ${g.doneUtc ? fmtTime(g.doneUtc) : ''}</span>
        <div class="spacer"></div>${r.canDelete ? `<button class="sm ghost danger-t" data-delall="${g.jobId}">🗑 ${tr('Delete not received')}</button> ` : ''}<button class="sm primary" data-all="${g.jobId}">${tr('All received')}</button></div>
      <div class="table-wrap"><table><tbody>${g.items.map((i) => `<tr><td style="width:84px">${i.hasPhoto ? `<img class="fx-th" data-src="/api/fleet/photo/item/${i.id}?thumb=1" data-big="${i.id}" data-ph="${phKey(i)}" data-crop="${i.cropBox ? 1 : 0}" data-cap="${esc(itemCap(i))}" alt="">` : ''}</td>
        <td><b>${n0(i.count)} × ${esc(LANG === 'ar' && i.categoryAr ? i.categoryAr : i.category)}</b><div class="small muted">${esc((i.description || '').replace(/^Closest match:\s*/i, ''))}</div></td>
        <td>${st(i)}${i.receiveNote ? `<div class="small muted">${esc(i.receiveNote)}</div>` : ''}${i.isElectrical ? `<div class="small" style="margin-top:4px">⚡ ${i.workingStatus === 'Works' ? `<b style="color:var(--ok)">${tr('Works')}</b>` : i.workingStatus === 'NotWorking' ? `<b style="color:var(--bad)">${tr('Not working')}</b>` : `<span class="muted">${tr('Test it:')}</span>`}
          <button class="sm" data-ws="${i.id}" data-w="Works">${tr('Works')}</button> <button class="sm" data-ws="${i.id}" data-w="NotWorking">${tr('Not working')}</button></div>` : ''}</td>
        <td class="num" style="white-space:nowrap"><button class="sm" data-rc="${i.id}" data-s="Received">✓</button> <button class="sm" data-rc="${i.id}" data-s="Missing" data-n="${i.count}">${tr('Missing')}</button>
          <button class="sm" data-rc="${i.id}" data-s="Damaged">${tr('Damaged')}</button>${i.receiveStatus ? ` <button class="ghost sm" data-rc="${i.id}" data-s="Undo">↺</button>` : ''}${r.canDelete && (!i.receiveStatus || i.receiveStatus === 'Missing') ? ` <button class="ghost sm" data-del="${i.id}" title="${esc(tr('Delete'))}" aria-label="${esc(tr('Delete'))}">🗑</button>` : ''}</td></tr>`).join('')}</tbody></table></div></div>`).join('')
    || `<div class="card empty">${tr(r.pending ? 'Everything collected has been received. Nothing is waiting.' : 'No collected items on this date.')}</div>`}`;
  loadPhotos(body); wireGallery(body);
  if ($('#whDate', body)) $('#whDate', body).onchange = (e) => (location.hash = `#/fleet?t=warehouse&v=receive&date=${e.target.value}`);
  $('#whPend', body).onclick = () => (location.hash = '#/fleet?t=warehouse&v=receive');
  $('#whOne', body).onclick = () => (location.hash = `#/fleet?t=warehouse&v=receive&date=${dubaiToday()}`);
  // v0.17.31: delete items that never arrived (reason + typed DELETE; a copy is kept)
  const del = (ids, what) => modal(tr('Delete items'), `<p>${esc(what)}</p><p class="small muted">${tr('Only items that did not arrive. They are removed from the day, the reports and the value. A copy is kept and the delete is in the audit log.')}</p>
      <div class="form">${field(tr('Why are they deleted?'), '<textarea name="reason" rows="2"></textarea>', 'full')}${field(tr('Type DELETE to confirm'), '<input name="confirm" autocomplete="off">', 'full')}</div>`,
    [{ label: tr('Cancel') }, { label: tr('Delete'), cls: 'danger', onClick: async (m, close) => {
      const f = readForm(m);
      const x = await api('/api/warehouse/delete', { method: 'POST', body: { itemIds: ids, reason: f.reason, confirm: f.confirm } });
      close(); toast(`${x.deleted} ${tr('items deleted')}`, 'ok'); whReceive(body, date);
    } }]);
  const itemOf = (id) => r.groups.flatMap((g) => g.items).find((i) => i.id === id);
  $$('[data-del]', body).forEach((b) => b.onclick = () => { const i = itemOf(b.dataset.del); del([i.id], `${i.count} × ${i.category} – ${i.donor} (${fmtDate(i.date + 'T08:00:00Z')})`); });
  $$('[data-delall]', body).forEach((b) => b.onclick = () => {
    const g = r.groups.find((x) => x.jobId === b.dataset.delall); const ids = g.items.filter((i) => !i.receiveStatus || i.receiveStatus === 'Missing').map((i) => i.id);
    if (!ids.length) return toast(tr('Nothing to delete here.'), 'bad');
    del(ids, `${ids.length} ${tr('items of')} ${g.donor} (${fmtDate(g.date + 'T08:00:00Z')})`);
  });
  const send = async (ids, status, count, note) => { await api('/api/warehouse/receive', { method: 'POST', body: { itemIds: ids, status, count, note } }); whReceive(body, date); };
  $$('[data-all]', body).forEach((b) => b.onclick = () => { const g = r.groups.find((x) => x.jobId === b.dataset.all); send(g.items.filter((i) => !i.receiveStatus).map((i) => i.id), 'Received').catch(fail); });
  // v0.17.41: electrical items are tested at the office (not by the driver on the road)
  $$('[data-ws]', body).forEach((b) => b.onclick = async () => { b.disabled = true; try { await api(`/api/fleet/items/${b.dataset.ws}`, { method: 'PUT', body: { workingStatus: b.dataset.w } }); toast(tr('Saved'), 'ok'); route(); } catch (e) { b.disabled = false; toast(e.message, 'err'); } });
  $$('[data-rc]', body).forEach((b) => b.onclick = async () => {
    const s = b.dataset.s; let count = null, note = null;
    if (s === 'Missing') { const n = prompt(tr('How many of these arrived? (0 = none)'), '0'); if (n === null) return; count = Math.max(0, parseInt(n, 10) || 0); note = prompt(tr('Note (optional)'), '') || null; }
    if (s === 'Damaged') { note = prompt(tr('What is damaged? (optional)'), '') || null; }
    send([b.dataset.rc], s, count, note).catch(fail);
  });
}

async function whStock(body, status, q) {
  const r = await api(`/api/warehouse/stock?status=${status}${q.get('cat') ? '&category=' + encodeURIComponent(q.get('cat')) : ''}${q.get('sec') ? '&section=' + q.get('sec') : ''}`);
  const pick = new Set();
  body.innerHTML = `<div class="tiles"><div class="tile"><div class="label">${tr(status === 'InStock' ? 'In stock' : 'Given out')}</div><div class="value">${n0(r.count)}</div><div class="sub">${tr('items')}</div></div>
      <div class="tile"><div class="label">${tr('Value (low)')}</div><div class="value">${n0(r.valueAed)}</div><div class="sub">AED</div></div></div>
    <div class="card"><div class="filters" style="margin:0;align-items:center"><input id="whQ" placeholder="${esc(tr('Search code, item, donor or place'))}" style="max-width:260px">
      <select id="whSec"><option value="">${tr('All sections')}</option>${[['clothing', tr('Clothing, shoes, bags, toys')], ['furniture', tr('Furniture, electronics, appliances')], ['food', tr('Food')]].map(([v, l]) => opt(v, l, q.get('sec'))).join('')}</select>
      <select id="whCat"><option value="">${tr('All categories')}</option>${r.categories.map((c) => opt(c.category, `${c.category} (${c.count})`, q.get('cat'))).join('')}</select>
      <div class="spacer"></div>${status === 'InStock' ? `<button id="whOut" disabled>${tr('Give out / dispose')}</button>` : `<button id="whBack" disabled>${tr('Put back in stock')}</button>`}<button id="whCsv">${tr('Export (Excel / BMS)')}</button></div>
    <div class="table-wrap"><table><thead><tr><th></th><th></th><th>${tr('Item')}</th><th>${tr('Condition')}</th><th>${tr('Donor')}</th><th>${tr('Received')}</th><th>${tr(status === 'InStock' ? 'Place' : 'Given to')}</th></tr></thead>
    <tbody id="whRows"></tbody></table></div></div>`;
  const rowsEl = $('#whRows', body);
  const paint = () => {
    const qq = ($('#whQ', body).value || '').toLowerCase();
    rowsEl.innerHTML = r.rows.filter((i) => !qq || `${i.code || ''} ${i.category} ${i.description} ${i.donor} ${i.stockLocation || ''} ${i.addedBy || ''}`.toLowerCase().includes(qq)).map((i) => `<tr>
      <td>${status === 'InStock' || !i.bmsSubmissionId ? `<input type="checkbox" data-pk="${i.id}" ${pick.has(i.id) ? 'checked' : ''} style="width:auto">` : `<span class="small muted" title="${esc(tr('Revert it in Tarahum BMS: Settings → Delete or revert'))}">BMS</span>`}</td>
      <td style="width:84px">${i.hasPhoto ? `<img class="fx-th" data-src="/api/fleet/photo/item/${i.id}?thumb=1" data-big="${i.id}" data-ph="${phKey(i)}" data-crop="${i.cropBox ? 1 : 0}" data-cap="${esc(itemCap(i))}" alt="">` : ''}</td>
      <td><b>${n0(i.receivedCount ?? i.count)} × ${esc(i.category)}</b>${i.code ? ` <span class="chip" style="font-family:ui-monospace,monospace">${esc(i.code)}</span>` : ''}${i.pilot ? ' <span class="chip warn">PILOT</span>' : ''}${i.addedSource === 'Warehouse' ? ` <span class="chip">${tr('Warehouse')} · ${esc(i.addedBy || '')}</span>` : ''}<div class="small muted">${esc((i.description || '').replace(/^Closest match:\s*/i, ''))}</div></td>
      <td>${tr(i.condition)} · ${n0(i.valueLowAed)} AED</td><td>${esc(i.donor)}<div class="small muted">${esc(i.date)}</div></td><td class="small">${fmtDT(i.receivedUtc)}</td>
      <td class="small">${status === 'InStock' ? esc(i.stockLocation || '—') + (i.stockIn ? ` <span class="chip">${tr('Stock in')}</span>` : '') : `${i.bmsSubmissionId ? `<span class="chip ok">BMS #${i.bmsSubmissionId}</span> ` : ''}${i.foundAtHandover ? `<span class="chip warn">${tr('Not checked in at receiving')}</span> ` : ''}${esc(i.stockOutTo || '')} ${i.stockStatus === 'Disposed' ? `<span class="chip">${tr('Disposed')}</span>` : ''}<div class="muted">${i.stockOutUtc ? fmtDate(i.stockOutUtc) : ''} ${esc(i.stockOutNote || '')}</div>`}</td></tr>`).join('')
      || `<tr><td colspan="7" class="empty">${tr('Nothing here yet. Items appear once the warehouse receives them.')}</td></tr>`;
    loadPhotos(rowsEl); wireGallery(rowsEl);
    $$('[data-pk]', rowsEl).forEach((c) => c.onchange = () => { c.checked ? pick.add(c.dataset.pk) : pick.delete(c.dataset.pk); const b = $('#whOut', body); if (b) { b.disabled = !pick.size; b.textContent = `${tr('Give out / dispose')}${pick.size ? ` (${pick.size})` : ''}`; } const bb = $('#whBack', body); if (bb) { bb.disabled = !pick.size; bb.textContent = `${tr('Put back in stock')}${pick.size ? ` (${pick.size})` : ''}`; } });
  };
  paint();
  $('#whQ', body).oninput = paint;
  $('#whCat', body).onchange = (e) => (location.hash = `#/fleet?t=warehouse&v=${status === 'InStock' ? 'stock' : 'out'}${e.target.value ? '&cat=' + encodeURIComponent(e.target.value) : ''}${q.get('sec') ? '&sec=' + q.get('sec') : ''}`);
  $('#whSec', body).onchange = (e) => (location.hash = `#/fleet?t=warehouse&v=${status === 'InStock' ? 'stock' : 'out'}${e.target.value ? '&sec=' + e.target.value : ''}`);
  // v0.17.71: warehouse stock-in by staff (Tarahum BMS → Warehouse stock-in) - counts in their performance
  if (status === 'InStock') Promise.all([api('/api/warehouse/stock/warehouse-staff'), api('/api/warehouse/stock/warehouse-links').catch(() => ({ staff: [], employees: [] }))]).then(([w, l]) => {
    if ((!w.rows || !w.rows.length) && !(l.staff || []).length) return;
    const c = document.createElement('div'); c.className = 'card';
    // v0.17.85: whoever is warehouse staff in Tarahum BMS is counted in performance (role "Warehouse stock-in")
    const opts = (sel) => `<option value="">${tr('— choose the employee —')}</option>${(l.employees || []).map((e) => `<option value="${e.id}"${e.id === sel ? ' selected' : ''}>${esc(e.name)}</option>`).join('')}`;
    c.innerHTML = `<h3 style="margin-top:0">${tr('Warehouse stock-in by staff')} <span class="small muted">${esc(w.from)} – ${esc(w.to)}</span></h3>
      <p class="small muted">${tr('Whoever is chosen as warehouse staff in Tarahum BMS is counted automatically in performance (pieces checked and added, van items received the same day, days worked, supervisor rating).')}</p>
      <div class="table-wrap"><table><thead><tr><th>${tr('Staff')}</th><th>${tr('Employee')}</th><th>${tr('Checked (already in stock)')}</th><th>${tr('Added')}</th><th>${tr('Value')} (AED)</th><th>${tr('Days')}</th><th>${tr('Last')}</th></tr></thead><tbody>${(w.rows || []).map((x) => `<tr><td><b>${esc(x.staff)}</b></td><td>${x.employee ? esc(x.employee) : `<span class="muted">${tr('not linked')}</span>`}</td><td>${n0(x.checkedPieces)}</td><td>${n0(x.addedPieces)}</td><td>${n0(x.valueAed)}</td><td>${n0(x.days)}</td><td class="small">${x.last ? fmtDT(x.last) : ''}</td></tr>`).join('')}</tbody></table></div>
      ${(l.staff || []).length ? `<h4>${tr('Warehouse staff in Tarahum BMS')}</h4><div class="table-wrap"><table><tbody>${l.staff.map((x) => `<tr><td><b>${esc(x.name)}</b></td><td><select data-whlink="${esc(x.name)}">${opts(x.employeeId)}</select></td><td class="small ${x.employeeId ? 'ok' : 'muted'}">${x.employeeId ? tr('counted in performance') : tr('choose the employee to count him')}</td></tr>`).join('')}</tbody></table></div>` : ''}`;
    body.append(c);
    $$('[data-whlink]', c).forEach((sel) => sel.onchange = async () => {
      await api('/api/warehouse/stock/warehouse-links', { method: 'POST', body: { name: sel.dataset.whlink, employeeId: sel.value || null } });
      toast(tr('Saved'), 'ok');
    });
  }).catch(() => {});
  $('#whCsv', body).onclick = (e) => runBusy(e.currentTarget, async () => download(`/api/warehouse/stock/export?status=${status === 'InStock' ? 'InStock' : 'All'}`, `Tarahum donated stock ${dubaiToday()}.csv`));
  // v0.17.66 (asked 30 Dec 2026): a give-out made here by mistake is reverted (BMS handovers are reverted from BMS)
  const back = $('#whBack', body);
  if (back) back.onclick = () => modal(tr('Put back in stock'), `<p>${tr('The chosen items go back into the stock, as before they were given out.')}</p>`, [{ label: tr('Cancel') }, { label: tr('Put back in stock'), cls: 'primary', onClick: async (m, close) => {
    const r2 = await api('/api/warehouse/stock/out', { method: 'POST', body: { itemIds: [...pick], status: 'InStock' } }); close(); toast(`${r2.changed} ${tr('items updated')}`, 'ok'); route();
  } }]);
  const out = $('#whOut', body);
  if (out) out.onclick = () => modal(tr('Give out or dispose'), `<div class="form">
      <p class="small muted full">${tr('Families are served through Tarahum BMS (the handover page there records them). Use this only for a programme or event, or to dispose of items.')}</p>
      ${field(tr('What happens'), `<select name="status"><option value="Distributed">${tr('Given to a programme / event (not a family)')}</option><option value="Disposed">${tr('Disposed (not usable)')}</option></select>`, 'full')}
      ${field(tr('Programme or event'), '<input name="to" data-type="nullable">', 'full')}
      ${field(tr('Note'), '<input name="note" data-type="nullable">', 'full')}</div>`,
    [{ label: tr('Cancel') }, { label: tr('Save'), cls: 'primary', onClick: async (m, close) => {
      const f = readForm(m);
      const r2 = await api('/api/warehouse/stock/out', { method: 'POST', body: { itemIds: [...pick], status: f.status, to: f.to, note: f.note } });
      close(); toast(`${r2.changed} ${tr('items updated')}`, 'ok'); route();
    } }]);
}

// v0.17.64 (agreed 30 Dec 2026): stock that did not come through the vans (bought, bulk donations, food boxes, gift cards)
async function whStockIn(body) {
  body.innerHTML = `<div class="card"><h3 style="margin-top:0">${tr('Add stock from another source')}</h3>
    <p class="muted small">${tr('For items that did not come through the vans: bought items, bulk donations (for example the CDA televisions), food boxes, gift cards. A photo is required: Tarahum BMS recognises the item by it at handover.')}</p>
    <div class="form" id="siForm">
      ${field(tr('Photo of the item'), '<input type="file" name="photo" accept="image/*" capture="environment"> <button type="button" id="siAi" class="ghost">✦ ' + esc(tr('Fill in with Tarahum AI')) + '</button>', 'full')}
      ${field(tr('Where it came from (supplier, donor or programme)'), '<input name="source" required>', 'full')}
      ${field(tr('What it is (item type)'), '<input name="category" required placeholder="TV, Sofa, Food box, Gift card…">')}
      ${field(tr('Description'), '<input name="description" placeholder="55 inch Samsung, AED 200 card…">')}
      ${field(tr('How many'), '<input name="count" type="number" min="1" value="1">')}
      ${field(tr('Unit'), `<select name="unit">${['piece', 'kg', 'bag', 'box', 'carton', 'set', 'pair'].map((u) => `<option value="${u}">${tr(u)}</option>`).join('')}</select>`)}
      ${field(tr('Enter as separate pieces'), `<select name="pieces"><option value="1">${tr('No – one line with a count (plates, food boxes)')}</option><option value="each">${tr('Yes – each piece on its own (televisions, fridges)')}</option></select>`)}
      ${field(tr('Condition'), `<select name="condition"><option value="New">${tr('New')}</option><option value="Excellent">${tr('Excellent')}</option><option value="Good">${tr('Good')}</option><option value="Fair">${tr('Fair')}</option></select>`)}
      ${field(tr('Place in the warehouse'), '<input name="place" data-type="nullable">')}
      ${field(tr('Note'), '<input name="note" data-type="nullable">', 'full')}
    </div><div style="margin-top:12px"><button class="primary" id="siSave">${tr('Add to stock')}</button></div></div>`;
  const f = $('#siForm', body), el = (n) => f.querySelector(`[name="${n}"]`);
  $('#siAi', body).onclick = (e) => runBusy(e.currentTarget, async () => {
    const file = el('photo').files[0]; if (!file) return toast(tr('Add the photo first.'), 'bad');
    const fd = new FormData(); fd.append('photo', file);
    const r = await api('/api/warehouse/stock/in/read', { method: 'POST', form: fd });
    if (!r.ok) return toast(tr('Tarahum AI could not recognise the item. Fill it in by hand.'), 'bad');
    if (!el('category').value) el('category').value = r.category || ''; if (!el('description').value) el('description').value = r.description || ''; if (r.count > 1) el('count').value = r.count;
  });
  $('#siSave', body).onclick = (e) => runBusy(e.currentTarget, async () => {
    const file = el('photo').files[0]; if (!file) return toast(tr('Add a photo of the item.'), 'bad');
    const n = Number(el('count').value) || 0;
    const fd = new FormData();
    fd.append('photo', file);
    for (const k of ['source', 'category', 'description', 'condition', 'place', 'note', 'unit']) fd.append(k, el(k).value || '');
    fd.append('count', String(n)); fd.append('pieces', el('pieces').value === 'each' ? String(Math.min(n, 200)) : '1');
    const r = await api('/api/warehouse/stock/in', { method: 'POST', form: fd });
    toast(`${tr('Added to stock')}: ${n} × ${el('category').value}`, 'ok');
    location.hash = '#/fleet?t=warehouse&v=stock';
  });
}

// v0.17.64: received vs donated (with Tarahum BMS handovers)
async function whFlow(body, q) {
  const t = dubaiToday(), f0 = q.get('from') || t.slice(0, 8) + '01', t0 = q.get('to') || t;
  const r = await api(`/api/warehouse/flow?from=${f0}&to=${t0}`);
  const tile = (l, v, sub) => `<div class="tile"><div class="label">${tr(l)}</div><div class="value">${v}</div><div class="sub">${sub || ''}</div></div>`;
  body.innerHTML = `<div class="card"><div class="filters" style="margin:0;align-items:center"><label class="small muted">${tr('From')} <input type="date" id="flF" value="${r.from}"></label>
      <label class="small muted">${tr('To')} <input type="date" id="flT" value="${r.to}"></label><button id="flGo">${tr('Show')}</button></div></div>
    <div class="tiles">${tile('Received', n0(r.received), tr('items'))}${tile('Donated', n0(r.donated), `${n0(r.viaBms)} ${tr('through BMS')}`)}${tile('Families served', n0(r.families), 'BMS')}
      ${tile('Not checked in at receiving', n0(r.foundAtHandover || 0), tr('found at handover'))}${tile('Disposed', n0(r.disposed), tr('items'))}${tile('In stock now', n0(r.inStock), tr('items'))}${tile('Value donated (low)', n0(r.valueDonatedAed), 'AED')}</div>
    ${(() => { let m = null; try { m = r.bmsMatch ? JSON.parse(r.bmsMatch) : null; } catch { } if (!m) return ''; const bad = (m.rows || []).filter((x) => !x.ok);
      return `<div class="card"><h3 style="margin-top:0">${tr('Tarahum BMS match check')} <span class="chip ${bad.length ? 'bad' : 'ok'}">${bad.length ? bad.length + ' ' + tr('differences') : tr('all match')}</span></h3>
      <div class="small muted">${tr('Checked')} ${esc((m.checked || '').slice(0, 16).replace('T', ' '))} · ${n0(m.total)} ${tr('BMS distributions with stock')}</div>
      ${bad.length ? `<div class="table-wrap"><table><thead><tr><th>BMS #</th><th>${tr('Family')}</th><th>BMS</th><th>Logistics</th><th>${tr('Problem')}</th></tr></thead><tbody>${bad.slice(0, 50).map((x) => `<tr><td>${x.id}</td><td>${esc(x.family || '')}</td><td>${n0(x.bms)}</td><td>${n0(x.logistics)}</td><td>${esc(x.problem || '')}</td></tr>`).join('')}</tbody></table></div><p class="small muted">${tr('Fix them in Tarahum BMS: Settings → Match check.')}</p>` : ''}</div>`; })()}
    <div class="card"><h3 style="margin-top:0">${tr('By item type')}</h3><div class="table-wrap"><table><thead><tr><th>${tr('Item')}</th><th>${tr('Received')}</th><th>${tr('Donated')}</th><th>${tr('Through BMS')}</th><th>${tr('Disposed')}</th><th>${tr('In stock now')}</th><th>${tr('Days in stock (average)')}</th></tr></thead>
      <tbody>${r.byType.map((x) => `<tr><td><b>${esc(x.category)}</b></td><td>${n0(x.received)}</td><td>${n0(x.donated)}</td><td>${n0(x.viaBms)}</td><td>${n0(x.disposed)}</td><td>${n0(x.inStock)}</td><td>${x.avgDays ? n0(x.avgDays) : '—'}</td></tr>`).join('') || `<tr><td colspan="7" class="empty">${tr('Nothing in this period.')}</td></tr>`}</tbody></table></div></div>
    <div class="card"><h3 style="margin-top:0">${tr('By donor / source')}</h3><div class="table-wrap"><table><thead><tr><th>${tr('Donor / source')}</th><th>${tr('Received')}</th><th>${tr('Donated')}</th></tr></thead>
      <tbody>${r.bySource.map((x) => `<tr><td>${esc(x.source)} ${x.stockIn ? `<span class="chip">${tr('Stock in')}</span>` : ''}</td><td>${n0(x.received)}</td><td>${n0(x.donated)}</td></tr>`).join('') || `<tr><td colspan="3" class="empty">—</td></tr>`}</tbody></table></div></div>
    <div class="card"><h3 style="margin-top:0">${tr('Longest in stock')}</h3><div class="table-wrap"><table><thead><tr><th>${tr('Item')}</th><th>${tr('Days')}</th><th>${tr('Donor / source')}</th><th>${tr('Place')}</th></tr></thead>
      <tbody>${r.oldest.map((x) => `<tr><td>${n0(x.count)} × ${esc(x.category)}<div class="small muted">${esc(x.description || '')}</div></td><td>${n0(x.days)}</td><td>${esc(x.donor || '')}</td><td>${esc(x.place || '—')}</td></tr>`).join('') || `<tr><td colspan="4" class="empty">—</td></tr>`}</tbody></table></div></div>`;
  $('#flGo', body).onclick = () => (location.hash = `#/fleet?t=warehouse&v=flow&from=${$('#flF', body).value}&to=${$('#flT', body).value}`);
}

// =====================================================================
// Management dashboard
// =====================================================================
async function fleetDashboard(box, q) {
  const month = q.get('m') || new Date(Date.now() + 4 * 3600000).toISOString().slice(0, 7);
  const r = await api(`/api/fleet/dashboard?months=6&month=${month}`);
  const cur = r.months[r.months.length - 1] || {};
  const prev = r.months[r.months.length - 2];
  const delta = (k, better = 'up') => { if (!prev || prev[k] == null || cur[k] == null || !prev[k]) return ''; const d = (cur[k] - prev[k]) / Math.abs(prev[k]) * 100; if (Math.abs(d) < 1) return ''; const good = better === 'up' ? d > 0 : d < 0; return `<span class="${good ? 'ok' : 'bad'}" style="font-weight:700">${d > 0 ? '▲' : '▼'} ${n0(Math.abs(d))}%</span>`; };
  const tile = (l, v, sub, k, better) => `<div class="tile"><div class="label">${tr(l)}</div><div class="value">${v}</div><div class="sub">${sub || ''} ${k ? delta(k, better) : ''}</div></div>`;
  const maxC = Math.max(1, ...r.months.map((m) => m.collected));
  const maxV = Math.max(1, ...r.months.map((m) => m.valueAed));
  box.innerHTML = `<div class="filters" style="align-items:center"><label class="small muted">${tr('Month')} <input type="month" id="dbM" value="${r.focus}"></label>
      <div class="spacer"></div><span class="small muted">${tr('Compared with the month before')}</span></div>
    <div class="tiles">${tile('Collections', n0(cur.collected), `${n0(cur.visits)} ${tr('visits')}`, 'collected')}${tile('Items', n0(cur.items), '', 'items')}
      ${tile('Value collected', n0(cur.valueAed), 'AED', 'valueAed')}${tile('Driven', n0(cur.km), 'km', 'km', 'down')}${tile('Fuel', aed(cur.fuelAed), 'AED', 'fuelAed', 'down')}
      ${tile('Cost per collection', cur.costPerCollection != null ? aed(cur.costPerCollection) : '—', 'AED', 'costPerCollection', 'down')}
      ${tile('Value per km', cur.valuePerKm != null ? n1(cur.valuePerKm) : '—', 'AED / km', 'valuePerKm')}${tile('Km per collection', cur.kmPerCollection != null ? n1(cur.kmPerCollection) : '—', 'km', 'kmPerCollection', 'down')}
      ${tile('Unload trips', n0(cur.unloadTrips), tr('back to the office'), null)}</div>
    <div class="card"><h2>${tr('Last 6 months')}</h2><div class="db-bars">${r.months.map((m) => `<div class="db-m"><div class="db-col"><div class="db-b c" style="height:${m.collected / maxC * 100}%" title="${m.collected} ${tr('collections')}"></div><div class="db-b v" style="height:${m.valueAed / maxV * 100}%" title="${n0(m.valueAed)} AED"></div></div>
      <div class="small"><b>${m.month.slice(5)}/${m.month.slice(2, 4)}</b></div><div class="small muted">${n0(m.collected)} · ${n0(m.valueAed / 1000)}k</div></div>`).join('')}</div>
      <div class="small muted"><span class="db-k c"></span> ${tr('Collections')} <span class="db-k v"></span> ${tr('Value (AED)')}</div>
      <div class="table-wrap" style="margin-top:12px"><table><thead><tr><th>${tr('Month')}</th><th class="num">${tr('Visits')}</th><th class="num">${tr('Collected')}</th><th class="num">${tr('Not collected')}</th><th class="num">${tr('Items')}</th><th class="num">${tr('Value AED')}</th><th class="num">km</th><th class="num">${tr('Fuel AED')}</th><th class="num">${tr('AED / collection')}</th><th class="num">${tr('AED value / km')}</th></tr></thead>
      <tbody>${r.months.map((m) => `<tr><td>${m.month}</td><td class="num">${n0(m.visits)}</td><td class="num">${n0(m.collected)}</td><td class="num">${n0(m.notCollected)}</td><td class="num">${n0(m.items)}</td><td class="num">${n0(m.valueAed)}</td><td class="num">${n0(m.km)}</td><td class="num">${aed(m.fuelAed)}</td><td class="num">${m.costPerCollection != null ? aed(m.costPerCollection) : '—'}</td><td class="num">${m.valuePerKm != null ? n1(m.valuePerKm) : '—'}</td></tr>`).join('')}</tbody></table></div></div>
    <div class="grid two"><div class="card"><h2>${tr('Drivers')} · ${r.focus}</h2><div class="table-wrap"><table><thead><tr><th>${tr('Driver')}</th><th class="num">${tr('Days')}</th><th class="num">${tr('Collected')}</th><th class="num">%</th><th class="num">${tr('Value AED')}</th><th class="num">km</th><th class="num">${tr('AED / collection')}</th></tr></thead>
      <tbody>${r.drivers.map((d) => `<tr><td>${esc(d.driver || '—')}</td><td class="num">${n0(d.days)}</td><td class="num">${n0(d.collected)}</td><td class="num">${d.successPct != null ? n0(d.successPct) + '%' : '—'}</td><td class="num">${n0(d.valueAed)}</td><td class="num">${n0(d.km)}</td><td class="num">${d.costPerCollection != null ? aed(d.costPerCollection) : '—'}</td></tr>`).join('') || `<tr><td colspan="7" class="empty">${tr('No data')}</td></tr>`}</tbody></table></div></div>
      <div class="card"><h2>${tr('Areas')} · ${r.focus}</h2><div class="table-wrap"><table><thead><tr><th>${tr('Area')}</th><th class="num">${tr('Donors')}</th><th class="num">${tr('Collected')}</th><th class="num">%</th><th class="num">${tr('Items')}</th><th class="num">${tr('Value AED')}</th></tr></thead>
      <tbody>${r.areas.map((a) => `<tr><td>${esc(a.area)}</td><td class="num">${n0(a.donors)}</td><td class="num">${n0(a.collected)}</td><td class="num">${a.successPct != null ? n0(a.successPct) + '%' : '—'}</td><td class="num">${n0(a.items)}</td><td class="num">${n0(a.valueAed)}</td></tr>`).join('') || `<tr><td colspan="6" class="empty">${tr('No data')}</td></tr>`}</tbody></table></div></div></div>
    <div class="small muted">${tr('Fuel = the vans’ fuel cost of the working days. Value = the low estimate of the items collected (rejected items not counted).')}</div>`;
  $('#dbM', box).onchange = (e) => (location.hash = `#/fleet?t=dashboard&m=${e.target.value}`);
}

// =====================================================================
// Tracker (Falcon) import - on the Vehicles tab
// =====================================================================
async function trackerImport() {
  const pickFile = () => new Promise((res) => { const i = document.createElement('input'); i.type = 'file'; i.accept = '.xlsx,.csv'; i.onchange = () => res(i.files[0]); i.click(); });
  const f = await pickFile(); if (!f) return;
  const fd = new FormData(); fd.append('file', f);
  let up;
  try { up = await api('/api/tracker/upload', { method: 'POST', form: fd }); } catch (e) { fail(e); return; }
  const colSel = (name, sel, optional = true) => `<select name="${name}" data-type="nullable">${optional ? `<option value="">${tr('— none —')}</option>` : ''}${up.columns.map((c, i) => `<option value="${i}" ${sel === i ? 'selected' : ''}>${esc(c || `#${i + 1}`)}</option>`).join('')}</select>`;
  modal(tr('Import tracker report'), `<p class="small muted">${esc(f.name)} · ${n0(up.rows)} ${tr('rows')}. ${tr('Check which column is which, then import.')}</p>
    <div class="form">${field(tr('Date and time (or time)'), colSel('time', up.guess.time, false))}${field(tr('Date (if separate)'), colSel('date', up.guess.date))}
      ${field(tr('Latitude'), colSel('lat', up.guess.lat, false))}${field(tr('Longitude'), colSel('lng', up.guess.lng, false))}
      ${field(tr('Speed'), colSel('speed', up.guess.speed))}${field(tr('Odometer'), colSel('odometer', up.guess.odometer))}
      ${field(tr('Plate / vehicle column'), colSel('plate', up.guess.plate))}${field(tr('…or the van’s plate (one van in the file)'), '<input name="plateText" data-type="nullable" placeholder="P 44291">')}
      ${field(tr('Times in the file are'), `<select name="off"><option value="4">${tr('Dubai time')}</option><option value="0">UTC</option></select>`)}</div>
    <div class="table-wrap" style="margin-top:10px"><table class="small"><thead><tr>${up.columns.map((c) => `<th>${esc(c)}</th>`).join('')}</tr></thead><tbody>${up.sample.map((r) => `<tr>${r.map((c) => `<td>${esc(c)}</td>`).join('')}</tr>`).join('')}</tbody></table></div>`,
  [{ label: tr('Cancel') }, { label: tr('Import'), cls: 'primary', onClick: async (m, close) => {
    const v = readForm(m); const num = (x) => (x === null || x === '' || x === undefined ? null : +x);
    const r = await api('/api/tracker/import', { method: 'POST', body: { token: up.token, time: num(v.time), date: num(v.date), lat: +v.lat, lng: +v.lng, speed: num(v.speed),
      odometer: num(v.odometer), plate: num(v.plate), plateText: v.plateText, utcOffsetHours: +v.off } });
    close(); toast(`${n0(r.added)} ${tr('positions imported')} (${r.plates.join(', ')})${r.already ? ` · ${n0(r.already)} ${tr('already there')}` : ''}`, 'ok');
  } }], { wide: true });
}

// =====================================================================
// Best order for a driver's donors (Donors tab)
// =====================================================================
async function bestOrderDialog() {
  const crew = await api('/api/fleet/crew');
  const drivers = crew.filter((c) => c.fleetRole === 'Driver');
  modal(tr('Best order for the day'), `<p class="small muted">${tr('Use it when planning, before the driver leaves: it puts his donors for that day in the order with the least driving (office → donors → office, with traffic), so he follows stop 1, 2, 3… on his phone. Donors already visited keep their place. During the day the app also suggests the nearest next donor after each stop.')}</p>
    <div class="form">${field(tr('Date'), `<input type="date" name="date" value="${dubaiToday()}">`)}
      ${field(tr('Driver'), `<select name="driverId">${drivers.map((d) => opt(d.id, d.fullName)).join('')}</select>`)}</div><div id="boOut"></div>`,
  [{ label: tr('Close') }, { label: tr('Put in best order'), cls: 'primary', onClick: async (m) => {
    const f = readForm(m);
    const r = await api('/api/fleet/plan/best-order', { method: 'POST', body: f });
    $('#boOut', m).innerHTML = `<div class="notice ok" style="margin-top:10px"><b>${n0(r.count)} ${tr('donors ordered')}</b>${r.km ? ` · ${n1(r.km)} km` : ''}${r.minutes ? ` · ${mins(r.minutes)} ${tr('driving')}` : ''} · ${esc(r.source === 'TomTom' ? tr('TomTom, live traffic') : tr('nearest next (no TomTom key)'))}
      <ol class="small" style="margin:8px 0 0 18px">${r.order.map((n) => `<li>${esc(n)}</li>`).join('')}</ol></div>`;
  } }]);
}

// =====================================================================
// Move items to the right donor (visit panel)
// =====================================================================
async function moveItemsDialog(d, j, its, done) {
  const others = (d.jobs || []).filter((x) => x.id !== j.id);
  if (!others.length) { toast(tr('There is no other donor on this working day.'), 'bad'); return; }
  modal(`${tr('Move items from')} ${j.donorName}`, `<p class="small muted">${tr('Tick the items saved under the wrong donor. Items on the same photo move together.')}</p>
    <div class="mv-list">${its.map((i) => `<label class="check"><input type="checkbox" value="${i.id}"> ${n0(i.count)} × ${esc(i.category)} <span class="small muted">${esc((i.description || '').replace(/^Closest match:\s*/i, '').slice(0, 70))}</span></label>`).join('')}</div>
    <div class="form" style="margin-top:10px">${field(tr('Move to'), `<select name="to">${others.map((x) => opt(x.id, `${x.donorName}${x.address ? ' – ' + x.address : ''}`)).join('')}</select>`, 'full')}</div>`,
  [{ label: tr('Cancel') }, { label: tr('Move'), cls: 'primary', onClick: async (m, close) => {
    const ids = $$('.mv-list input:checked', m).map((c) => c.value);
    if (!ids.length) throw new Error(tr('Tick at least one item.'));
    const r = await api('/api/fleet/items/move', { method: 'POST', body: { itemIds: ids, toJobId: readForm(m).to } });
    close(); toast(`${r.moved} ${tr('items moved to')} ${r.to}`, 'ok'); done && done();
  } }]);
}

// =====================================================================
// Push notifications (Settings)
// =====================================================================
async function pushSettingsCard(box) {
  let p; try { p = await api('/api/admin/push'); } catch { return; }
  const c = document.createElement('div'); c.className = 'card';
  c.innerHTML = `<h2>${tr('Push notifications (iPhone)')} ${p.ready ? `<span class="chip ok">${tr('On')}</span>` : `<span class="chip">${tr('Not set up')}</span>`}</h2>
    <p class="small muted">${tr('Needs the Apple Developer account. In developer.apple.com > Keys, make a key with “Apple Push Notifications service (APNs)”, download the .p8 file once, and paste its text here. The app must be installed from TestFlight (signed for push). Phones registered')}: <b>${n0(p.phones)}</b></p>
    <div class="form">${field('Team ID', `<input id="psTeam" value="${esc(p.teamId || '')}" placeholder="ABCDE12345">`)}${field('Key ID', `<input id="psKey" value="${esc(p.keyId || '')}" placeholder="XYZ987ABCD">`)}
      ${field(tr('App bundle ID'), `<input id="psBundle" value="${esc(p.bundleId || 'ae.tarahum.fueltrack')}">`)}
      <label class="check"><input type="checkbox" id="psSandbox" ${p.sandbox ? 'checked' : ''}> ${tr('Test (sandbox) server')}</label>
      ${field(tr('.p8 key text'), `<textarea id="psP8" rows="4" placeholder="${esc(p.hasKey ? tr('Saved. Paste again only to replace it.') : '-----BEGIN PRIVATE KEY-----')}" data-noi18n></textarea>`, 'full')}</div>
    <div style="margin-top:10px;display:flex;gap:8px"><button class="primary" id="psSave">${tr('Save')}</button><button id="psTest" ${p.ready ? '' : 'disabled'}>${tr('Send a test to my phone')}</button></div>`;
  box.appendChild(c);
  $('#psSave', c).onclick = async () => { try { await api('/api/admin/push', { method: 'PUT', body: { teamId: $('#psTeam', c).value, keyId: $('#psKey', c).value, bundleId: $('#psBundle', c).value, sandbox: $('#psSandbox', c).checked, keyP8: $('#psP8', c).value || null } }); toast(tr('Saved'), 'ok'); route(); } catch (e) { fail(e); } };
  $('#psTest', c).onclick = async (e) => runBusy(e.currentTarget, async () => { const r = await api('/api/admin/push/test', { method: 'POST' }); toast(r.message, 'ok'); });
}

function pbShowFix(el, r) {
  const S = { fixed: ['ok', '✓ ' + tr('Fixed')], fixing: ['info', '⏳ ' + tr('Being fixed now')], needs_you: ['warn', '👤 ' + tr('Needs you')], needs_dev: ['warn', '🛠 ' + tr('Needs a program change')], watch: ['info', '👁 ' + tr('Watched')], failed: ['bad', '⚠ ' + tr('Could not fix')] };
  const list = r.results || [];
  $('#pbOut', el).innerHTML = `<div class="card"><h3>✦ ${tr('Result')} – ${list.filter((x) => x.status === 'fixed').length} ${tr('of')} ${list.length} ${tr('fixed')}</h3>
    ${list.map((x, i) => `<div class="pb-fix"><div><span class="chip ${S[x.status]?.[0] || ''}">${S[x.status]?.[1] || esc(x.status)}</span> <b>${esc(x.title)}</b></div>
      <div class="small" style="margin-top:4px">${esc(x.what)}</div>
      ${x.steps?.length ? `<ol class="small pb-steps">${x.steps.map((st) => `<li>${esc(st)}</li>`).join('')}</ol>` : ''}
      ${x.advice ? `<div class="small pb-adv">✦ <b>${tr('Tarahum AI')}:</b> ${esc(x.advice)}</div>` : ''}
      ${x.actions?.length ? `<div class="bar" style="margin-top:6px;flex-wrap:wrap;gap:6px">${x.actions.map((a, j) => `<button class="sm ${a.kind === 'backup-folder' ? 'primary' : ''}" data-pa="${i}:${j}">${esc(a.label)}</button>`).join('')}</div>` : ''}</div>`).join('') || `<div class="empty">${tr('No open problems.')}</div>`}</div>`;
  $$('[data-pa]', el).forEach((b) => b.onclick = async () => {
    const [i, j] = b.dataset.pa.split(':').map(Number); const a = list[i].actions[j];
    b.disabled = true;
    try {
      if (a.kind === 'backup-folder') { const x = await api('/api/problems/backup-folder', { method: 'POST', body: { folder: a.value } }); toast(tr('Backup copies now go to') + ' ' + x.folder, 'ok'); route(); return; }
      if (a.kind === 'dev') { await api('/api/dev/tasks', { method: 'POST', body: { task: a.value } }); b.textContent = '✓ ' + tr('Sent – follow it in Tarahum AI › 🛠'); return; }
      if (a.kind === 'link') { window.top.location.href = a.value; return; }
    } catch (e) { toast(e.message, 'err'); }
    b.disabled = false;
  });
}
(() => { const st = document.createElement('style'); st.textContent = '.pb-fix{border-top:1px solid var(--line);padding:10px 0}.pb-fix:first-of-type{border-top:0}.pb-steps{margin:6px 0;padding-inline-start:20px}.pb-adv{margin-top:6px;background:#f5f7ff;border-radius:10px;padding:8px 10px}'; document.head.appendChild(st); })();
