// Tarahum Logistics — Fleet (vans / pickups), v0.10 step A; v0.12 fleet collections: stop stages (Nearby → Arrived →
// Waiting for donor → Loading), legs, items with photos and estimated values, branded reports, vehicle records and costs.
// Supervisor / manager / admin: live vehicles, donors per driver and day, working-day logs, vehicles.
// Fleet drivers and helpers: their own schedule (today, past, future) and their working days.
// (c) 2026 Faraz Moula. All rights reserved.

const JOB_STATUS = {
  Pending: ['info', 'Planned'], Arrived: ['warn', 'Waiting for donor'], Loading: ['warn', 'Loading'], Collected: ['ok', 'Collected'],
  NotAvailable: ['warn', 'Not available'], Rescheduled: ['warn', 'Rescheduled'], Cancelled: ['bad', 'Cancelled'], Rejected: ['bad', 'Rejected'],
};
const jobChip = (s) => { const [c, l] = JOB_STATUS[s] || ['info', s]; return `<span class="chip ${c}">${esc(l)}</span>`; };
const mins = (m) => (m == null ? '—' : m >= 60 ? `${Math.floor(m / 60)}h ${String(Math.round(m % 60)).padStart(2, '0')}m` : `${Math.round(m)} min`);
const ymd = (d) => new Date(d.getTime() - d.getTimezoneOffset() * 60000).toISOString().slice(0, 10);
const dubaiToday = () => new Date(Date.now() + 4 * 3600000).toISOString().slice(0, 10);

async function pageFleet(el, _id, q) {
  const office = isFleetOffice();
  const tab = q.get('t') || (office ? 'live' : 'schedule');
  const tabs = office
    ? [['live', 'Live'], ['schedule', 'Donors / schedule'], ['days', 'Working days'], ['reports', 'Collection reports'], ['vehicles', 'Vehicles'], ['costs', 'Fleet costs']]
    : [['schedule', 'My schedule'], ['days', 'My working days']];
  el.innerHTML = `<div class="page-head"><div><h1>Fleet</h1><div class="muted">${office ? 'Vans and pickups: live view, donor collections and daily logs' : 'Your donor collections and working days'}</div></div></div>
    <div class="filters"><div class="tabs">${tabs.map(([k, l]) => `<button data-t="${k}" class="${k === tab ? 'active' : ''}">${l}</button>`).join('')}</div></div>
    <div id="ftab"></div>`;
  $$('[data-t]', el).forEach((b) => b.onclick = () => (location.hash = '#/fleet?t=' + b.dataset.t));
  const box = $('#ftab', el);
  if (tab === 'live' && office) return fleetLive(box);
  if (tab === 'vehicles' && office) return fleetVehicles(box);
  if (tab === 'reports' && office) return fleetReports(box, q);
  if (tab === 'costs' && office) return fleetCosts(box, q);
  if (tab === 'days') return fleetDays(box, q, office);
  return fleetSchedule(box, q, office);
}

// ---------------------------------------------------------------- live
/** v0.13.4 live map (agreed 20 Dec 2026): dark map, moving vehicles with heading, green / yellow / red (20 / 45 min, no signal 10 min),
 *  side list with the red ones first, call button. Refreshes every 20 seconds without reloading the page. */
async function fleetLive(box) {
  const RANK = { red: 0, yellow: 1, green: 2 };
  const COLOR = { green: '#22c55e', yellow: '#f59e0b', red: '#ef4444' };
  box.innerHTML = `<div class="lm-wrap">
      <div class="lm-stats" id="lmStats"></div>
      <div class="lm-stage"><div id="lmMap"></div>
        <div class="lm-side"><div class="lm-side-h"><span class="ai-dot"></span> ${tr('Live fleet')} <span class="small muted" id="lmAgo"></span></div><div id="lmList"></div></div></div>
      <div class="small muted" style="margin-top:6px">${tr('Green: on time. Yellow: 20+ min behind plan or stopped 20+ min away from a donor. Red: 45+ min, or no signal for 10+ min.')}</div></div>`;
  if (typeof L === 'undefined') { $('#lmMap').innerHTML = '<div class="empty">Map unavailable.</div>'; }
  const map = typeof L === 'undefined' ? null : L.map($('#lmMap'), { zoomControl: false, attributionControl: true }).setView([25.2321, 55.5612], 11);
  if (map) {
    L.control.zoom({ position: 'bottomleft' }).addTo(map);
    addBaseMap(map);   // v0.13.8: clear street map like Google / Waze (free, no key), English names
  }
  const marks = {}; let fitted = false;
  const icon = (d) => {
    const c = COLOR[d.live?.color || 'green'];
    const h = d.live?.heading;
    return L.divIcon({ className: '', iconSize: [0, 0], html: `<div class="lm-veh lm-${d.live?.color || 'green'}">
      <div class="lm-pulse" style="background:${c}"></div>
      <div class="lm-core" style="border-color:${c};box-shadow:0 0 14px ${c}">${h != null ? `<svg viewBox="0 0 24 24" style="transform:rotate(${h}deg)"><path d="M12 3l6 16-6-3-6 3z" fill="${c}"/></svg>` : '<span></span>'}</div>
      <div class="lm-tag"><b>${esc(d.vehicle?.plateNo || '')}</b> ${esc((d.driverName || '').split(' ')[0])}</div></div>` });
  };
  const glide = (m, to) => {   // smooth move from the old to the new position
    const from = m.getLatLng(); const t0 = performance.now();
    const step = (t) => { const k = Math.min(1, (t - t0) / 1200); m.setLatLng([from.lat + (to[0] - from.lat) * k, from.lng + (to[1] - from.lng) * k]); if (k < 1) requestAnimationFrame(step); };
    requestAnimationFrame(step);
  };
  const draw = (days) => {
    const red = days.filter((d) => d.live?.color === 'red').length, yel = days.filter((d) => d.live?.color === 'yellow').length;
    $('#lmStats').innerHTML = `<div class="lm-chip"><b>${days.length}</b> ${tr('out now')}</div>
      <div class="lm-chip g"><b>${days.length - red - yel}</b> ${tr('on time')}</div><div class="lm-chip y"><b>${yel}</b> ${tr('attention')}</div>
      <div class="lm-chip r"><b>${red}</b> ${tr('late / no signal')}</div>
      <div class="lm-chip"><b>${days.reduce((a, d) => a + d.jobsDone, 0)} / ${days.reduce((a, d) => a + d.jobsTotal, 0)}</b> ${tr('donors done')}</div>
      <div class="lm-chip"><b>${n0(days.reduce((a, d) => a + (d.itemsCollected || 0), 0))}</b> ${tr('items')}</div>`;
    const sorted = [...days].sort((a, b) => (RANK[a.live?.color] ?? 2) - (RANK[b.live?.color] ?? 2));
    $('#lmList').innerHTML = sorted.length ? sorted.map((d) => `<div class="lm-card lm-${d.live?.color || 'green'}" data-fly="${d.id}">
        <div class="lm-card-h"><span class="lm-dot" style="background:${COLOR[d.live?.color || 'green']}"></span><b>${esc(d.vehicle?.plateNo || '')}</b> · ${esc(d.driverName || '')}</div>
        <div class="small">${d.live?.next ? `${tr('Next')}: <b>${esc(d.live.next.donorName)}</b>${d.live.next.etaMinutes != null ? ` · ${tr('ETA')} ${d.live.next.etaMinutes} min` : ''}${d.live.next.status !== 'Pending' ? ` · ${tr('at the donor')}` : ''}` : tr('All donors done')}</div>
        <div class="small muted">${d.jobsDone}/${d.jobsTotal} ${tr('donors')} · ${n1(d.gpsKm)} km · ${d.last ? (d.last.minutesAgo < 1 ? tr('just now') : n0(d.last.minutesAgo) + ' min ago') : '—'}</div>
        ${(d.live?.reasons || []).map((r) => `<div class="lm-why">${esc(r)}</div>`).join('')}
        <div class="lm-act">${d.driverPhone ? `<a class="mini-btn" href="tel:${esc(d.driverPhone)}">📞 ${tr('Call')}</a>` : ''}<a class="mini-btn" href="#/fleetday/${d.id}">${tr('Open day')}</a></div></div>`).join('')
      : `<div class="empty" style="color:#94a3b8">${tr('No vehicle is out right now.')}</div>`;
    $$('[data-fly]', box).forEach((c) => c.onclick = (e) => { if (e.target.closest('a')) return; const m = marks[c.dataset.fly]; if (m && map) map.flyTo(m.getLatLng(), 15, { duration: .8 }); });
    if (!map) return;
    const seen = new Set();
    days.filter((d) => d.last).forEach((d) => {
      seen.add(d.id);
      const pos = [d.last.lat, d.last.lng];
      if (marks[d.id]) { marks[d.id].setIcon(icon(d)); glide(marks[d.id], pos); }
      else marks[d.id] = L.marker(pos, { icon: icon(d) }).addTo(map).on('click', () => (location.hash = '#/fleetday/' + d.id));
      // dashed line to the next donor
      if (marks[d.id]._next) { map.removeLayer(marks[d.id]._next); marks[d.id]._next = null; }
      const nx = d.live?.next;
      if (nx?.lat != null && nx.status === 'Pending') marks[d.id]._next = L.polyline([pos, [nx.lat, nx.lng]], { color: COLOR[d.live.color], weight: 2, opacity: .7, dashArray: '6 8' }).addTo(map);
    });
    Object.keys(marks).forEach((k) => { if (!seen.has(k)) { if (marks[k]._next) map.removeLayer(marks[k]._next); map.removeLayer(marks[k]); delete marks[k]; } });
    const pts = days.filter((d) => d.last).map((d) => [d.last.lat, d.last.lng]);
    // leave room for the side list (right in English, left in Arabic) so no vehicle hides behind it
    const side = window.innerWidth > 860 ? 380 : 40, rtl = document.documentElement.dir === 'rtl';
    if (!fitted && pts.length) { map.fitBounds(pts, { paddingTopLeft: [rtl ? side : 60, 60], paddingBottomRight: [rtl ? 60 : side, 60], maxZoom: 14 }); fitted = true; }
  };
  let last = Date.now();
  const load = async () => { try { draw(await api('/api/fleet/live')); last = Date.now(); } catch { /* keep the last picture */ } };
  await load();
  const tick = setInterval(() => { if (!document.body.contains(box)) { clearInterval(tick); clearInterval(ago); return; } load(); }, 20000);
  const ago = setInterval(() => { const el = $('#lmAgo'); if (!el) return; el.textContent = `· ${tr('updated')} ${Math.round((Date.now() - last) / 1000)} s`; }, 1000);
}

/** What the team is doing now: driving to the next stop (with the leg estimate), nearby, waiting for the donor or loading. */
function stageCell(d) {
  const c = d.current;
  if (!c) return d.last && d.last.speedKmh > 5 ? `<span class="chip ok">Driving ${n0(d.last.speedKmh)} km/h</span>` : '<span class="chip info">Stopped</span>';
  const since = c.stageMinutes != null ? ` · ${mins(c.stageMinutes)}` : '';
  const leg = c.legPlannedKm != null ? `<div class="small muted">Leg ${n1(c.legPlannedKm)} km${c.legPlannedMinutes != null ? ' · ~' + mins(c.legPlannedMinutes) : ''}${c.legFuelAed != null ? ' · ' + aed(c.legFuelAed) + ' AED fuel' : ''}</div>` : '';
  const label = { Driving: ['ok', 'Driving to'], Nearby: ['info', 'Nearby'], Waiting: ['warn', 'Waiting for donor at'], Loading: ['warn', 'Loading at'] }[c.stage] || ['info', c.stage];
  return `<span class="chip ${label[0]}">${label[1]} ${esc(c.donorName)}${since}</span>${c.stage === 'Waiting' && c.callCount ? `<div class="small muted">${c.callCount} calls</div>` : ''}${c.stage === 'Driving' || c.stage === 'Nearby' ? leg : ''}`;
}

// ---------------------------------------------------------------- donors / schedule
async function fleetSchedule(box, q, office) {
  const date = q.get('d') || dubaiToday();
  const driver = q.get('drv') || '';
  const [res, crew] = await Promise.all([
    api(`/api/fleet/schedule?date=${date}${driver ? '&driverId=' + driver : ''}`),
    office ? api('/api/fleet/crew') : Promise.resolve([]),
  ]);
  const drivers = crew.filter((c) => c.fleetRole === 'Driver');
  const shift = (n) => { const d = new Date(date + 'T00:00:00'); d.setDate(d.getDate() + n); return ymd(d); };
  const go = (d, drv = driver) => (location.hash = `#/fleet?t=schedule&d=${d}${drv ? '&drv=' + drv : ''}`);
  const when = date === dubaiToday() ? 'Today' : date < dubaiToday() ? 'Past day' : 'Upcoming';
  box.innerHTML = `<div class="card"><div class="filters" style="margin:0;gap:8px;align-items:center">
      <button id="prev">‹</button><input type="date" id="dpick" value="${date}"><button id="next">›</button><button id="today">Today</button>
      <span class="chip ${when === 'Today' ? 'ok' : 'info'}">${when}</span>
      ${office ? `<select id="drv"><option value="">All drivers</option>${drivers.map((d) => opt(d.id, d.fullName, driver)).join('')}</select><div class="spacer"></div><button id="tpl">Excel template</button><button id="upload">Upload Excel</button><input type="file" id="xl" accept=".xlsx,.csv" hidden><button class="primary" id="addJob">+ Add donor</button>` : ''}
    </div></div>
    <div class="card"><div class="table-wrap"><table><thead><tr><th>#</th><th>Donor</th><th>Items</th>${office ? '<th>Driver</th>' : ''}<th>Status</th><th>Arrived</th><th>Time there</th><th>Note</th></tr></thead>
    <tbody>${res.jobs.length ? res.jobs.map((j, i) => `<tr class="${office ? 'click' : ''}" data-job="${j.id}"><td>${i + 1}</td>
      <td><b>${esc(j.donorName)}</b><div class="small muted"><bdi dir="ltr">${esc(j.donorPhone || '')}</bdi> ${j.address ? '· ' + esc(j.address) : ''}</div>${j.mapLink ? `<a class="small" href="${esc(j.mapLink)}" target="_blank" rel="noopener" onclick="event.stopPropagation()">Map</a>` : ''}${j.pinCorrected ? ' <span class="chip info small" title="The pin was moved to where the van stopped on an earlier visit">Pin corrected</span>' : ''}</td>
      <td class="small">${esc(j.items || '—')}</td>${office ? `<td>${esc(j.driverName || '— not assigned —')}</td>` : ''}
      <td>${jobChip(j.status)}${j.vehicleFull === true ? ' <span class="chip bad">Vehicle full</span>' : ''}${j.rescheduleDate ? `<div class="small muted">to ${esc(j.rescheduleDate)}</div>` : ''}</td>
      <td class="small">${j.arrivedUtc ? fmtTime(j.arrivedUtc) + (j.arrivedDistanceM != null ? `<div class="${j.arrivedDistanceM > 300 ? 'bad' : 'muted'}">${n0(j.arrivedDistanceM)} m from donor</div>` : '') : '—'}</td>
      <td>${mins(j.minutesThere)}${j.waitingMinutes != null ? `<div class="small muted">waited ${mins(j.waitingMinutes)}</div>` : ''}</td><td class="small">${esc(noteOf(j) || j.notes || '')}${j.hasPhoto ? ` <a href="#" data-ph="${j.id}">Photo</a>` : ''}${j.itemsCollected ? `<div>${n0(j.itemsCollected)} items · ${aed(j.valueLowAed)} AED (est.)</div>` : ''}</td></tr>`).join('')
      : `<tr><td colspan="8" class="empty">${office ? 'No donors planned for this day.' : 'No collections planned for you on this day.'}</td></tr>`}</tbody></table></div></div>`;
  $('#prev', box).onclick = () => go(shift(-1));
  $('#next', box).onclick = () => go(shift(1));
  $('#today', box).onclick = () => go(dubaiToday());
  $('#dpick', box).onchange = (e) => e.target.value && go(e.target.value);
  $$('[data-ph]', box).forEach((a) => a.onclick = (e) => { e.preventDefault(); e.stopPropagation(); fleetPhoto('job', a.dataset.ph); });
  if (!office) return;
  $('#drv', box).onchange = (e) => go(date, e.target.value);
  const edit = (j) => {
    const isNew = !j;
    j = j || { date, driverId: driver || null };
    modal(isNew ? 'Add donor' : 'Edit ' + j.donorName, `<div class="form">
      ${field('Date', `<input type="date" name="date" value="${esc(j.date)}">`)}
      ${field('Driver', `<select name="driverId" data-type="nullable"><option value="">— not assigned —</option>${drivers.map((d) => opt(d.id, d.fullName, j.driverId)).join('')}</select>`)}
      ${field('Donor name', `<input name="donorName" value="${esc(j.donorName || '')}">`)}
      ${field('Donor mobile', `<input name="donorPhone" data-type="nullable" value="${esc(j.donorPhone || '')}">`)}
      ${field('Address / area', `<input name="address" data-type="nullable" value="${esc(j.address || '')}">`, 'full')}
      ${field('Google Maps link (or "lat, lng")', `<input name="mapLink" data-type="nullable" value="${esc(j.mapLink || '')}">`, 'full')}
      ${field('Items', `<textarea name="items" data-type="nullable" rows="2">${esc(j.items || '')}</textarea>`, 'full')}
      ${field('Note for the driver', `<input name="notes" data-type="nullable" value="${esc(j.notes || '')}">`, 'full')}
      ${field('Order in the day', `<input name="sequence" data-type="number" type="number" min="0" value="${j.sequence ?? ''}">`)}</div>
      <div class="small muted" style="margin-top:8px">Short Google Maps links (maps.app.goo.gl) can't be read for the location yet. Open the link and copy the full address bar link, or type "lat, lng". Step B will read them automatically.</div>`,
      [...(!isNew && j.status === 'Pending' ? [{ label: 'Delete', cls: 'danger', onClick: async (m, close) => { await api('/api/fleet/jobs/' + j.id, { method: 'DELETE' }); close(); route(); } }] : []),
        { label: 'Cancel' }, { label: 'Save', cls: 'primary', onClick: async (m, close) => {
          const f = readForm(m);
          if (!f.donorName) throw new Error(tr('Donor name is needed.'));
          await api(isNew ? '/api/fleet/jobs' : '/api/fleet/jobs/' + j.id, { method: isNew ? 'POST' : 'PUT', body: f });
          close(); toast('Saved', 'ok'); route();
        } }]);
  };
  $('#addJob', box).onclick = () => edit(null);
  $('#tpl', box).onclick = () => {
    const csv = '\ufeffDate,Driver,Donor,Mobile,Address / Area,Map link,Items,Note,Order\n' + `${date},EMP-001,Donor name,0501234567,"Al Barsha, Dubai",25.11,55.20,"Sofa, 2 cupboards",Call before arriving,1\n`;
    const a = document.createElement('a'); a.href = URL.createObjectURL(new Blob([csv], { type: 'text/csv' })); a.download = 'Tarahum donors template.csv'; a.click();
  };
  $('#upload', box).onclick = () => $('#xl', box).click();
  $('#xl', box).onchange = async (e) => {
    const file = e.target.files[0]; if (!file) return;
    const fd = new FormData(); fd.append('file', file); fd.append('date', date);
    try {
      const r = await api('/api/fleet/jobs/import', { method: 'POST', form: fd });
      modal('Donors uploaded', `<p><b>${r.added}</b> added · <b>${r.updated}</b> updated.</p>${r.problems.length ? `<ul class="small">${r.problems.map((p) => `<li>${esc(p)}</li>`).join('')}</ul>` : '<p class="muted">Everything was read.</p>'}`, [{ label: 'OK', cls: 'primary', onClick: async (m, close) => { close(); route(); } }]);
    } catch (err) { fail(err); }
  };
  const byId = Object.fromEntries(res.jobs.map((j) => [j.id, j]));
  $$('tr[data-job]', box).forEach((r) => r.onclick = () => { const j = byId[r.dataset.job]; FINISHED.includes(j.status) ? jobRecord(j) : edit(j); });
}

/**
 * v0.13.8: a clear, modern street map in the style of Google Maps / Waze: OpenFreeMap "Liberty" vector map (free, no key,
 * no limits) drawn by MapLibre inside Leaflet, with place and street names in English (Arabic when the portal is in Arabic).
 * Falls back to the plain OpenStreetMap map when the vector map can't load.
 */
function addBaseMap(map) {
  const osm = () => L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', { maxZoom: 19, attribution: '© OpenStreetMap contributors' }).addTo(map);
  if (!(window.maplibregl && L.maplibreGL)) return osm();
  try {
    const gl = L.maplibreGL({ style: 'https://tiles.openfreemap.org/styles/liberty', attribution: '© OpenFreeMap © OpenMapTiles © OpenStreetMap contributors' }).addTo(map);
    const m = gl.getMaplibreMap();
    const key = LANG === 'ar' ? 'name:ar' : 'name:en';
    const names = () => {
      for (const l of m.getStyle()?.layers || []) {
        if (l.type !== 'symbol') continue;
        const tf = m.getLayoutProperty(l.id, 'text-field');
        if (tf != null && JSON.stringify(tf).includes('name')) m.setLayoutProperty(l.id, 'text-field', ['coalesce', ['get', key], ['get', key.replace(':', '_')], ['get', 'name:en'], ['get', 'name']]);
      }
    };
    m.on('style.load', names);
    if (m.isStyleLoaded()) names();
    return gl;
  } catch { return osm(); }
}

/** v0.13.6: a donor with an outcome is a finished record: shown read-only with its collection report, never the edit form. */
const FINISHED = ['Collected', 'Rejected', 'NotAvailable', 'Rescheduled', 'Cancelled'];
async function jobRecord(j) {
  let d = null;
  try { if (j.dayId) d = await api('/api/fleet/days/' + j.dayId); } catch { /* the stop still shows */ }
  const items = (d?.items || []).filter((i) => i.jobId === j.id);
  const job = (d?.jobs || []).find((x) => x.id === j.id) || j;
  const row = (k, v) => v ? `<tr><th style="width:34%">${tr(k)}</th><td>${v}</td></tr>` : '';
  const itemRows = items.map((i) => {
    const cat = LANG === 'ar' && i.categoryAr ? i.categoryAr : i.category;
    return `<tr><td>${i.hasPhoto ? `<img data-src="/api/fleet/photo/item/${i.id}" class="thumb" data-big="${i.id}">` : ''}</td>
      <td><b>${n0(i.count)} × ${esc(cat)}</b> ${i.byAi ? '<span class="ai-chip">✦ Tarahum AI</span>' : ''}<div class="small muted">${esc(i.description || '')}</div></td>
      <td>${i.condition === 'Rejected' ? `<span class="chip bad">${tr('Rejected')}</span><div class="small">${esc(REJECT[i.rejectReason] || '')}</div>` : `<span class="chip ok">${esc(i.condition)}</span>`}</td>
      <td class="num">${i.condition === 'Rejected' ? '—' : aed(i.valueLowAed)}</td></tr>`;
  }).join('');
  const back = modal(`${j.donorName} · ${tr('collection record')}`, `
    <div style="margin-bottom:10px">${jobChip(j.status)} <span class="chip info">${tr('Finished – read only')}</span></div>
    <table class="kv"><tbody>
      ${row('Date', esc(j.date))}${row('Driver', esc(j.driverName || ''))}
      ${row('Donor', `${esc(j.donorName)} · <bdi dir="ltr">${esc(j.donorPhone || '')}</bdi>${j.address ? ' · ' + esc(j.address) : ''}`)}
      ${row('Arrived', j.arrivedUtc ? fmtTime(j.arrivedUtc) + (j.arrivedDistanceM != null ? ` · ${n0(j.arrivedDistanceM)} m ${tr('from donor')}` : '') : '')}
      ${row('Finished', j.doneUtc ? fmtTime(j.doneUtc) : '')}
      ${row('Time there', j.minutesThere != null ? mins(j.minutesThere) : '')}
      ${row('Waiting / loading', job.waitingMinutes != null ? `${mins(job.waitingMinutes)} / ${mins(job.loadingMinutes)}` : '')}
      ${row('Reason', j.rejectReason ? esc(REJECT[j.rejectReason] || j.rejectReason) : '')}
      ${row('Moved to', j.rescheduleDate ? esc(j.rescheduleDate) : '')}
      ${row('Driver note', (noteOf(j) ? `${j.voiceId ? '<span class="ai-chip">✦ Tarahum AI</span> ' : ''}${esc(noteOf(j))}` : '') + (j.hasPhoto ? ` <a href="#" data-ph="${j.id}">${tr('Photo')}</a>` : ''))}
      ${row('Items planned', esc(j.items || ''))}
      ${row('Collected', j.itemsCollected != null ? `${n0(j.itemsCollected)} ${tr('items')} · ${aed(j.valueLowAed)} AED (est.)${j.itemsRejected ? ` · ${n0(j.itemsRejected)} ${tr('rejected')}` : ''}` : '')}
    </tbody></table>
    ${items.length ? `<h3 style="margin-top:14px">${tr('Items')}</h3><div class="table-wrap"><table><thead><tr><th></th><th>${tr('Items')}</th><th>${tr('Condition')}</th><th class="num">${tr('Value AED (est.)')}</th></tr></thead><tbody>${itemRows}</tbody></table></div>` : ''}`,
    [...(j.dayId ? [{ label: tr('Open the working day'), onClick: async (m, close) => { close(); location.hash = '#/fleetday/' + j.dayId; } },
      ...(d && d.status !== 'Active' ? [{ label: tr('View report'), cls: 'primary', onClick: async () => openBlob(`/api/fleet/days/${j.dayId}/report`) }] : [])] : []),
      { label: tr('Close') }], { wide: true });
  loadPhotos(back);
  $$('[data-big]', back).forEach((img) => img.onclick = () => fleetPhoto('item', img.dataset.big));
  $$('[data-ph]', back).forEach((a) => a.onclick = (e) => { e.preventDefault(); fleetPhoto('job', a.dataset.ph); });
}

/** v0.13.6: where the day's km came from, and a warning when its odometer readings don't make sense together. */
function kmNote(d, long = false) {
  if (d.endOdometerKm == null || d.odometerOk !== false) return '';
  const src = d.kmSource === 'ai' ? tr('Tarahum AI reading of the photos') : tr('GPS');
  return long ? `<div class="sub bad">${tr('Odometer readings do not make sense for this day; km from')} ${src}.</div>`
    : `<div class="small bad" title="${esc(tr('Odometer readings do not make sense for this day; km from') + ' ' + src)}">${src}</div>`;
}


/** The stop's note in the language the portal is shown in (spoken notes are saved in English and Arabic). */
const noteOf = (j) => (LANG === 'ar' && j.outcomeNoteAr ? j.outcomeNoteAr : j.outcomeNote);
/** "Does it work?" for electrical items, with buttons for the warehouse / office to record the test (v0.13.1). */
function workCell(i, finished) {
  const chip = !i.isElectrical ? '' : i.workingStatus === 'Works' ? `<div class="small"><span class="chip ok">${tr('Works (tested)')}</span></div>`
    : i.workingStatus === 'NotWorking' ? `<div class="small"><span class="chip bad">${tr('Not working')}</span>${i.notWorkingFoundLater ? ` <span class="small muted">${tr('found after collection')}</span>` : ''}</div>`
    : `<div class="small"><span class="chip warn">${tr('Not tested · value 0 until tested')}</span></div>`;
  const btns = [];
  // v0.13.6: the test buttons show only until the item is tested; once marked "works" or "not working" the result stands
  const untested = i.isElectrical && i.workingStatus !== 'Works' && i.workingStatus !== 'NotWorking';
  if (untested) btns.push(`<button class="mini" data-work="${i.id}|Works">${tr('Tested: works')}</button>`);
  if (untested) btns.push(`<button class="mini danger" data-work="${i.id}|NotWorking">${tr('Not working')}</button>`);
  return chip + (finished && btns.length ? `<div style="display:flex;gap:4px;margin-top:4px;flex-wrap:wrap">${btns.join('')}</div>` : '');
}
const REJECT = { Damaged: 'Damaged', TooOld: 'Too old', NotFitToDistribute: 'Not suitable', NotWorking: 'Not working', Other: 'Other' };

async function fleetPhoto(kind, id) {
  const m = modal('Photo', '<img data-src="/api/fleet/photo/' + kind + '/' + id + '" style="width:100%;border-radius:10px">', [{ label: 'Close' }]);
  loadPhotos(m);
}

// ---------------------------------------------------------------- working days
async function fleetDays(box, q, office) {
  const to = q.get('to') || dubaiToday();
  const from = q.get('from') || (() => { const d = new Date(to + 'T00:00:00'); d.setDate(d.getDate() - 30); return ymd(d); })();
  const days = await api(`/api/fleet/days?from=${from}&to=${to}`);
  const sum = (k) => days.reduce((a, d) => a + (d[k] || 0), 0);
  box.innerHTML = `<div class="card"><div class="filters" style="margin:0;gap:8px;align-items:center">From <input type="date" id="f1" value="${from}"> to <input type="date" id="f2" value="${to}"></div></div>
    <div class="tiles"><div class="tile"><div class="label">Working days</div><div class="value">${days.length}</div></div>
      <div class="tile"><div class="label">${tr('Km driven')}</div><div class="value">${n0(sum('kmUsed'))}</div>${days.some((d) => d.odometerOk === false) ? `<div class="sub bad">${days.filter((d) => d.odometerOk === false).length} ${tr('day(s) with odometer readings to check')}</div>` : ''}</div>
      <div class="tile"><div class="label">Driving time</div><div class="value">${mins(sum('drivingMinutes'))}</div></div>
      <div class="tile"><div class="label">Donors collected</div><div class="value">${sum('collected')}</div></div>
      <div class="tile"><div class="label">Fuel (est.)</div><div class="value">${aed(sum('fuelCostAed'))}</div><div class="sub">AED · ${n1(sum('litres'))} L</div></div></div>
    <div class="card"><div class="table-wrap"><table><thead><tr><th>Day</th><th>Driver / helpers</th><th>Vehicle</th><th>Time out → in</th><th>Km out → in</th><th class="num">Km</th><th>Driving / stopped</th><th>Donors</th><th class="num">Fuel AED</th></tr></thead>
    <tbody>${days.length ? days.map((d) => `<tr class="click" data-day="${d.id}"><td>${fmtDate(d.startUtc)}${d.status === 'Active' ? ' <span class="chip ok">Out now</span>' : ''}</td>
      <td><b>${esc(d.driverName)}</b><div class="small muted">${d.helpers.map((h) => esc(h.name)).join(', ')}</div></td><td>${esc(d.vehicle?.plateNo || '')}</td>
      <td>${fmtTime(d.startUtc)} → ${d.endUtc ? fmtTime(d.endUtc) : '…'}</td><td class="${d.odometerOk === false ? 'bad' : ''}">${n0(d.startOdometerKm)} → ${d.endOdometerKm != null ? n0(d.endOdometerKm) : '…'}</td>
      <td class="num">${n1(d.kmUsed)}${kmNote(d)}</td><td>${mins(d.drivingMinutes)} / ${mins(d.stoppedMinutes)}</td>
      <td>${d.collected} collected / ${d.jobsTotal}</td><td class="num">${aed(d.fuelCostAed)}</td></tr>`).join('')
      : '<tr><td colspan="9" class="empty">No working days in this period.</td></tr>'}</tbody></table></div></div>`;
  const go = () => (location.hash = `#/fleet?t=days&from=${$('#f1').value}&to=${$('#f2').value}`);
  $('#f1', box).onchange = go; $('#f2', box).onchange = go;
  $$('tr[data-day]', box).forEach((r) => r.onclick = () => (location.hash = '#/fleetday/' + r.dataset.day));
}

async function pageFleetDay(el, id) {
  const d = await api('/api/fleet/days/' + id);
  const stopRows = d.jobs.map((j, i) => `<tr><td>${i + 1}</td><td><b>${esc(j.donorName)}</b><div class="small muted"><bdi dir="ltr">${esc(j.donorPhone || '')}</bdi></div></td>
      <td>${jobChip(j.status)}${j.rejectReason ? `<div class="small">${esc(REJECT[j.rejectReason] || j.rejectReason)}</div>` : ''}${j.vehicleFull === true ? ' <span class="chip bad">Vehicle full</span>' : ''}</td>
      <td class="num">${j.legPlannedKm != null ? n1(j.legPlannedKm) : '—'}<div class="small muted">${j.legPlannedMinutes != null ? '~' + mins(j.legPlannedMinutes) : ''}</div></td>
      <td class="num">${j.legActualKm != null ? n1(j.legActualKm) : '—'}</td>
      <td>${mins(j.driveMinutes)}</td><td>${mins(j.waitingMinutes)}</td><td>${mins(j.loadingMinutes)}</td><td class="num">${j.callCount || 0}</td>
      <td class="num">${j.legFuelAed != null ? aed(j.legFuelAed) : '—'}</td>
      <td class="small">${j.voiceId && noteOf(j) ? `<span class="ai-chip" title="${esc(tr('Spoken note turned into text and translated by Tarahum AI'))}">✦ Tarahum AI</span> ` : ''}${esc(noteOf(j) || '')}${j.voiceId ? ` <a href="#" data-voice="${j.voiceId}">▶ recording</a>` : ''}${j.hasPhoto ? ` <a href="#" data-ph="${j.id}">Photo</a>` : ''}</td></tr>`).join('');
  const items = d.items || [];
  const itemRows = items.map((i) => {
    const job = d.jobs.find((j) => j.id === i.jobId);
    const cat = LANG === 'ar' && i.categoryAr ? i.categoryAr : i.category;
    return `<tr><td>${i.hasPhoto ? `<img data-src="/api/fleet/photo/item/${i.id}" class="thumb" data-big="${i.id}">` : ''}</td><td>${i.category === 'Item' && i.aiScore == null ? `<b>${n0(i.count)} ×</b> <span class="chip warn">${tr('Not recognised')}</span>` : `<b>${n0(i.count)} × ${esc(cat)}</b> ${i.byAi ? `<span class="ai-chip" title="${esc(tr('Recognised by Tarahum AI'))}${i.aiModel ? ' · ' + esc(i.aiModel) : ''}">✦ Tarahum AI</span>` : ''}`}${i.size ? `<div class="small muted">${esc(i.size)}</div>` : ''}${i.aiCount != null && i.aiCount !== i.count ? `<div class="small muted">AI counted ${n0(i.aiCount)}</div>` : ''}<div class="small muted">${esc(i.description || '')}${i.brand && i.brand !== 'Unknown' ? ' · ' + esc(i.brand) : ''}</div></td>
      <td>${esc(job?.donorName || '')}</td>
      <td>${i.condition === 'Rejected' ? `<span class="chip bad">Rejected</span><div class="small">${esc(REJECT[i.rejectReason] || '')}${i.rejectNote ? ' – ' + esc(LANG === 'ar' && i.rejectNoteAr ? i.rejectNoteAr : i.rejectNote) : ''}</div>` : `<span class="chip ok">${esc(i.condition)}</span>`}${i.aiScore != null ? `<div class="small muted">score ${i.aiScore}/100</div>` : ''}${workCell(i, d.status !== 'Active')}</td>
      <td class="num">${i.condition === 'Rejected' ? '—' : aed(i.valueLowAed)}<div class="small muted">${i.unitValueLowAed != null && i.condition !== 'Rejected' ? `${aed(i.unitValueLowAed)}–${aed(i.unitValueHighAed)} each` : ''}</div>${i.newPriceAed ? `<div class="small muted">${tr('New price')} ~${aed(i.newPriceAed)}</div>` : ''}${i.priceChecked ? `<div><span class="ai-chip" title="${esc(i.priceNote || '')}">✦ ${tr('Price checked online')}</span></div>` : ''}</td></tr>`;
  }).join('');
  el.classList.add('fleetday');
  el.innerHTML = `<div class="page-head"><div><a href="#/fleet?t=days" class="small">‹ Working days</a><h1>${esc(d.driverName)} · ${fmtDate(d.startUtc)}</h1>
      <div class="muted">${esc(d.vehicle?.plateNo || '')} ${esc(d.vehicle?.name || '')} · helpers: ${d.helpers.map((h) => esc(h.name)).join(', ') || 'none'}</div></div>
      <div class="spacer"></div>${d.status === 'Active' ? '<span class="chip ok">Out now</span>' : '<span class="chip info">Finished</span>'}<span class="ai-chip big" title="${esc(tr('Item types, counts, condition and values are read from the photos by Tarahum AI; spoken notes are turned into text and translated by Tarahum AI.'))}">✦ Tarahum AI</span>
      ${d.status === 'Active' ? '' : `<button id="viewRep">View report</button><button class="primary" id="dlRep">Download report (PDF)</button>`}</div>
    <div class="tiles fd-tiles">
      <div class="tile"><div class="label">${tr('Time out – in')}</div><div class="value">${fmtTime(d.startUtc)} – ${d.endUtc ? fmtTime(d.endUtc) : '…'}</div><div class="sub">${mins(d.totalMinutes)} ${tr('in total')}</div></div>
      <div class="tile${d.odometerOk === false ? ' warn' : ''}"><div class="label">${tr('Distance')}</div><div class="value">${n1(d.kmUsed)} km</div>${kmNote(d, true)}<div class="sub">${tr('Odometer')} ${n0(d.startOdometerKm)} → ${d.endOdometerKm != null ? n0(d.endOdometerKm) : '…'}</div>${d.aiStartStatus || d.aiEndStatus ? `<div class="sub" style="margin-top:4px"><span class="ai-chip">✦ Tarahum AI</span> ${tr('out')}: ${d.aiStartStatus ? aiOdo(d.aiStartStatus, d.aiStartKm) : '…'} ${d.endOdometerKm != null ? `· ${tr('in')}: ${d.aiEndStatus ? aiOdo(d.aiEndStatus, d.aiEndKm) : '…'}` : ''}</div>` : ''}</div>
      <div class="tile"><div class="label">${tr('Donors')}</div><div class="value">${d.collected ?? 0} / ${d.jobsTotal ?? 0}</div><div class="sub">${tr('collected')}</div></div>
      <div class="tile ok"><div class="label">${tr('Items collected')}</div><div class="value">${n0(d.itemsCollected)}</div><div class="sub">${n0(d.itemsRejected)} ${tr('rejected')}</div></div>
      <div class="tile"><div class="label">${tr('Estimated value')}</div><div class="value">${aed(d.valueLowAed)} <small>AED</small></div><div class="sub">${tr('low end of UAE second-hand prices')}</div></div>
      <div class="tile"><div class="label">${tr('At donors')}</div><div class="value">${mins((d.waitingMinutes || 0) + (d.loadingMinutes || 0))}</div><div class="sub">${tr('waiting')} ${mins(d.waitingMinutes)} · ${tr('loading')} ${mins(d.loadingMinutes)} · ${d.calls} ${tr('calls')}</div></div>
      <div class="tile${(d.unplannedStops ?? 0) > 0 ? ' warn' : ''}"><div class="label">${tr('Other stops')}</div><div class="value">${d.unplannedStops ?? 0}</div><div class="sub">${mins(d.unplannedMinutes)} ${tr('not at a donor')}</div></div>
      <div class="tile"><div class="label">${tr('Fuel (est.)')}</div><div class="value">${aed(d.fuelCostAed)} <small>AED</small></div><div class="sub">${n1(d.litres)} L ${esc(d.vehicle?.fuel || '')}</div></div></div>
    ${d.aiSummaryEn ? `<div class="card ai-card"><span class="ai-chip big">✦ Tarahum AI</span> <b>${tr('Summary')}</b> <span>${esc(LANG === 'ar' && d.aiSummaryAr ? d.aiSummaryAr : d.aiSummaryEn)}</span></div>` : ''}
    ${(d.items || []).length && d.status !== 'Active' && S.me?.isSuperUser && !(d.items || []).some((i) => i.category === 'Item' && i.aiScore == null) ? `<div class="card ai-card"><span class="ai-chip big">✦ Tarahum AI</span> <span class="small">${tr('Not right? Read every photo again with the newest Tarahum AI model. Items the team already checked by hand are kept.')}</span> <button id="recogAll">${tr('Read all photos again with Tarahum AI')}</button></div>` : ''}
    ${(d.items || []).some((i) => i.category === 'Item' && i.aiScore == null) ? `<div class="card notice"><b>${tr('Some item photos were not recognised')}</b> <span class="muted small">${tr('(taken before Tarahum AI was set up, or it did not answer).')}</span> <button id="recog">${tr('Recognise with Tarahum AI')}</button></div>` : ''}
    <div class="grid two" style="margin-top:16px">
      ${d.hasStartPhoto ? `<div class="card"><h2>Odometer out</h2><img data-src="/api/fleet/photo/start/${d.id}" style="width:100%;border-radius:10px"></div>` : ''}
      ${d.hasEndPhoto ? `<div class="card"><h2>Odometer in</h2><img data-src="/api/fleet/photo/end/${d.id}" style="width:100%;border-radius:10px"></div>` : ''}</div>
    <div class="card"><h2>Route and stops</h2><div id="map"></div></div>
    <div class="card"><h2>Stops: planned against actual</h2><div class="table-wrap"><table><thead><tr><th>#</th><th>Donor</th><th>Outcome</th><th class="num">Planned km</th><th class="num">Driven km</th><th>Drive</th><th>Waiting</th><th>Loading</th><th class="num">Calls</th><th class="num">Fuel AED</th><th>Note</th></tr></thead>
      <tbody>${stopRows || '<tr><td colspan="11" class="empty">No donors on this day.</td></tr>'}</tbody></table></div></div>
    <div class="card"><h2>Items ${items.some((i) => i.byAi) ? `<span class="ai-chip big">✦ ${tr('Recognised by Tarahum AI')}</span>` : ''}</h2><div class="table-wrap"><table><thead><tr><th></th><th>Items</th><th>Donor</th><th>Condition</th><th class="num">Value AED (est.)</th></tr></thead>
      <tbody>${itemRows || '<tr><td colspan="5" class="empty">No item photos on this day.</td></tr>'}</tbody></table></div>
      <div class="small muted">${tr('Estimates: Tarahum AI finds each item\'s original new price in the UAE and values it for its condition. Electrical items count only once tested as working.')}</div></div>
    <div class="card"><h2>All stops on the route</h2><div class="table-wrap"><table><thead><tr><th>From</th><th>To</th><th>Stopped</th><th>Where</th></tr></thead>
      <tbody>${(d.stops || []).length ? d.stops.map((s) => `<tr><td>${fmtTime(s.fromUtc)}</td><td>${fmtTime(s.toUtc)}</td><td>${mins(s.minutes)}</td>
        <td>${s.donor ? `<b>${esc(s.donor)}</b>` : '<span class="chip info">Not at a donor</span>'} <a class="small" href="https://www.google.com/maps?q=${s.lat},${s.lng}" target="_blank" rel="noopener">map</a></td></tr>`).join('')
        : `<tr><td colspan="4" class="empty">${d.status === 'Active' ? 'Stops are worked out when the day ends.' : 'No stops.'}</td></tr>`}</tbody></table></div></div>`;
  loadPhotos(el);
  $$('[data-ph]', el).forEach((a) => a.onclick = (e) => { e.preventDefault(); fleetPhoto('job', a.dataset.ph); });
  $$('[data-big]', el).forEach((img) => img.onclick = () => fleetPhoto('item', img.dataset.big));
  $$('[data-voice]', el).forEach((a) => a.onclick = async (e) => { e.preventDefault(); try { const r = await api(`/api/fleet/voice/${a.dataset.voice}/audio`, { raw: true }); new Audio(URL.createObjectURL(await r.blob())).play(); } catch (err) { fail(err); } });
  $$('[data-rep]', el).forEach((a) => a.onclick = (e) => { e.preventDefault(); openBlob(`/api/fleet/reports/${a.dataset.rep}/file`); });
  if ($('#viewRep')) $('#viewRep').onclick = () => openBlob(`/api/fleet/days/${id}/report`);
  if ($('#dlRep')) $('#dlRep').onclick = async () => {
    const b = $('#dlRep'); b.disabled = true; b.innerHTML = '<span class="spin"></span>';
    try {
      const r = await api(`/api/fleet/days/${id}/report`, { method: 'POST' });   // the current report (made automatically)
      const res = await api(`/api/fleet/reports/${r.id}/file`, { raw: true });
      const blob = await res.blob();
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = `Collection report ${fmtDate(d.startUtc)} ${d.vehicle?.plateNo || ''} ${d.driverName || ''}.${r.isPdf ? 'pdf' : 'html'}`.replace(/[^\p{L}\p{N} ._-]/gu, '');
      document.body.appendChild(a); a.click(); a.remove();
      if (!r.isPdf) toast(tr('No PDF printer on the server: the report was downloaded as a page. Open it and choose Print → Save as PDF.'), 'info');
    } catch (e) { fail(e); }
    b.disabled = false; b.textContent = tr('Download report (PDF)');
  };
  $$('[data-work]', el).forEach((b) => b.onclick = async () => {
    const [itemId, st] = b.dataset.work.split('|');
    if (st === 'NotWorking' && !confirm(tr('Mark this item as not working? Its value becomes 0 and it is counted as rejected (reason: not working).'))) return;
    try { await api(`/api/fleet/items/${itemId}`, { method: 'PUT', body: { workingStatus: st, foundLater: st === 'NotWorking' } }); toast(tr('Saved'), 'ok'); route(); } catch (e) { fail(e); }
  });
  if ($('#recogAll')) $('#recogAll').onclick = async () => {
    const b = $('#recogAll'); b.disabled = true; b.innerHTML = '<span class="spin"></span> ' + tr('Reading the photos…');
    try { const r = await api(`/api/fleet/days/${id}/items/recognise?all=true`, { method: 'POST' }); toast(r.message, r.done ? 'ok' : 'info'); route(); }
    catch (e) { fail(e); b.disabled = false; b.textContent = tr('Read all photos again with Tarahum AI'); }
  };
  if ($('#recog')) $('#recog').onclick = async () => {
    const b = $('#recog'); b.disabled = true; b.innerHTML = '<span class="spin"></span> ' + tr('Reading the photos…');
    try { const r = await api(`/api/fleet/days/${id}/items/recognise`, { method: 'POST' }); toast(r.message, r.done ? 'ok' : 'bad'); route(); }
    catch (e) { fail(e); b.disabled = false; b.textContent = tr('Recognise with Tarahum AI'); }
  };
  if (typeof L === 'undefined') return;
  const map = L.map($('#map'), { scrollWheelZoom: false });
  addBaseMap(map);
  const pts = (d.route || []).map((p) => [p.lat, p.lng]);
  const dot = (c) => ({ radius: 8, color: '#fff', weight: 2, fillColor: c, fillOpacity: 1 });
  if (pts.length > 1) map.fitBounds(L.polyline(pts, { color: '#2563eb', weight: 4, opacity: .85 }).addTo(map).getBounds(), { padding: [30, 30] });
  else map.setView([25.2321, 55.5612], 11);
  (d.stops || []).forEach((s) => L.circleMarker([s.lat, s.lng], dot(s.donor ? '#f59e0b' : '#94a3b8')).addTo(map)
    .bindPopup(`<b>${esc(s.donor || 'Stop')}</b><br>${fmtTime(s.fromUtc)}–${fmtTime(s.toUtc)} (${mins(s.minutes)})`));
  d.jobs.filter((j) => j.lat).forEach((j) => L.circleMarker([j.lat, j.lng], { ...dot('#7c3aed'), radius: 6 }).addTo(map).bindPopup('Donor: ' + esc(j.donorName)));
}

/** Opens a protected page or PDF (needs the sign-in) in a new tab. */
async function openBlob(path) {
  const w = window.open('', '_blank');
  try {
    const r = await api(path, { raw: true });
    const url = URL.createObjectURL(await r.blob());
    if (w) w.location = url; else location.href = url;
  } catch (e) { if (w) w.close(); fail(e); }
}

// ---------------------------------------------------------------- collection reports (points 20, 21)
async function fleetReports(box, q) {
  const t = q.get('to') || dubaiToday();
  const f = q.get('from') || t.slice(0, 8) + '01';
  const kind = q.get('k') || 'summary';
  const veh = q.get('veh') || '', drv = q.get('drv') || '', area = q.get('area') || '';
  const qs = `from=${f}&to=${t}${veh ? '&vehicleId=' + veh : ''}${drv ? '&driverId=' + drv : ''}${area ? '&area=' + encodeURIComponent(area) : ''}`;
  const [vehicles, crew, r] = await Promise.all([api('/api/fleet/vehicles?all=true'), api('/api/fleet/crew'), api(`/api/fleet/reports/${kind === 'rejected' ? 'rejected' : 'summary'}?${qs}`)]);
  const go = (patch) => { const p = new URLSearchParams({ t: 'reports', from: f, to: t, k: kind, veh, drv, area, ...patch }); location.hash = '#/fleet?' + p.toString(); };
  const quick = [['This month', t.slice(0, 8) + '01', t], ['This year', t.slice(0, 5) + '01-01', t]];
  const catName = (x) => (LANG === 'ar' && x.categoryAr ? x.categoryAr : x.category);
  box.innerHTML = `<div class="card"><div class="filters" style="margin:0;gap:8px;align-items:center;flex-wrap:wrap">
      <div class="tabs"><button data-k="summary" class="${kind === 'summary' ? 'active' : ''}">Collections</button><button data-k="rejected" class="${kind === 'rejected' ? 'active' : ''}">Rejected items</button></div>
      From <input type="date" id="f1" value="${f}"> to <input type="date" id="f2" value="${t}">
      ${quick.map(([l, a, b]) => `<button data-q="${a}|${b}">${l}</button>`).join('')}
      <select id="veh"><option value="">All vehicles</option>${vehicles.map((v) => opt(v.id, v.plateNo, veh)).join('')}</select>
      <select id="drv"><option value="">All drivers</option>${crew.filter((c) => c.fleetRole === 'Driver').map((c) => opt(c.id, c.fullName, drv)).join('')}</select>
      <input id="area" placeholder="Area" value="${esc(area)}" style="width:130px"></div></div>
    <div id="rbody"></div>`;
  $$('[data-k]', box).forEach((b) => b.onclick = () => go({ k: b.dataset.k }));
  $$('[data-q]', box).forEach((b) => b.onclick = () => { const [a, c] = b.dataset.q.split('|'); go({ from: a, to: c }); });
  $('#f1', box).onchange = (e) => go({ from: e.target.value });
  $('#f2', box).onchange = (e) => go({ to: e.target.value });
  $('#veh', box).onchange = (e) => go({ veh: e.target.value });
  $('#drv', box).onchange = (e) => go({ drv: e.target.value });
  $('#area', box).onchange = (e) => go({ area: e.target.value });
  const body = $('#rbody', box);
  if (kind === 'rejected') {
    body.innerHTML = `<div class="tiles"><div class="tile"><div class="label">Rejected items</div><div class="value">${n0(r.total)}</div></div>
        ${r.byReason.map((x) => `<div class="tile"><div class="label">${esc(REJECT[x.reason] || x.reason)}</div><div class="value">${n0(x.count)}</div></div>`).join('')}</div>
      <div class="grid two"><div class="card"><h2>By item type</h2><table><tbody>${r.byType.map((x) => `<tr><td>${esc(catName(x))}</td><td class="num">${n0(x.count)}</td></tr>`).join('') || '<tr><td class="empty">None</td></tr>'}</tbody></table></div>
        <div class="card"><h2>By donor</h2><table><tbody>${r.byDonor.map((x) => `<tr><td>${esc(x.donor)}</td><td class="num">${n0(x.count)}</td></tr>`).join('') || '<tr><td class="empty">None</td></tr>'}</tbody></table></div></div>
      <div class="card"><h2>All rejected items</h2><div class="table-wrap"><table><thead><tr><th>Date</th><th>Donor</th><th>Item</th><th class="num">Count</th><th>Reason</th><th>Note</th></tr></thead>
        <tbody>${r.rows.map((x) => `<tr><td>${esc(x.date)}</td><td>${esc(x.donor)}</td><td>${esc(catName(x))}<div class="small muted">${esc(x.description || '')}</div></td><td class="num">${n0(x.count)}</td>
          <td>${esc(REJECT[x.reason] || x.reason)}</td><td class="small">${esc(LANG === 'ar' && x.rejectNoteAr ? x.rejectNoteAr : x.rejectNote || '')}${x.hasPhoto ? ` <a href="#" data-big="${x.id}">Photo</a>` : ''}</td></tr>`).join('') || '<tr><td colspan="6" class="empty">No rejected items in this period.</td></tr>'}</tbody></table></div></div>`;
    $$('[data-big]', body).forEach((a) => a.onclick = (e) => { e.preventDefault(); fleetPhoto('item', a.dataset.big); });
    return;
  }
  const maxType = Math.max(1, ...r.byType.map((x) => x.count));
  body.innerHTML = `<div class="card"><h2>${esc(r.title)}</h2><div class="tiles" style="margin:0">
      <div class="tile"><div class="label">Estimated value (low end)</div><div class="value">${aed(r.valueLowAed)}</div><div class="sub">AED</div></div>
      <div class="tile"><div class="label">Items collected</div><div class="value">${n0(r.itemsCollected)}</div><div class="sub">${n0(r.itemsRejected)} rejected</div></div>
      <div class="tile"><div class="label">Donor visits</div><div class="value">${n0(r.stops)}</div><div class="sub">${n0(r.collections)} collected</div></div>
      <div class="tile"><div class="label">Locations visited</div><div class="value">${n0(r.locations.length)}</div></div></div>
      <div class="small muted" style="margin-top:6px">${esc(r.valueNote)}</div></div>
    <div class="grid two">
      <div class="card"><h2>Items by type</h2><table><thead><tr><th>Type</th><th class="num">Items</th><th class="num">Donors</th><th class="num">Share</th><th class="num">Value AED</th></tr></thead><tbody>
        ${r.byType.map((x) => `<tr><td>${esc(catName(x))}<div class="bar"><span style="width:${(100 * x.count / maxType).toFixed(0)}%"></span></div></td><td class="num">${n0(x.count)}</td><td class="num">${n0(x.donors)}</td><td class="num">${n1(x.sharePct)}%</td><td class="num">${aed(x.valueLowAed)}</td></tr>`).join('') || '<tr><td colspan="5" class="empty">No items in this period.</td></tr>'}</tbody></table></div>
      <div class="card"><h2>Top donors</h2><table><thead><tr><th>Donor</th><th class="num">Collections</th><th class="num">Items</th><th class="num">Value AED</th></tr></thead><tbody>
        ${r.topDonors.map((x) => `<tr><td>${esc(x.donor)}<div class="small muted"><bdi dir="ltr">${esc(x.phone || '')}</bdi></div></td><td class="num">${x.collections}</td><td class="num">${n0(x.items)}</td><td class="num">${aed(x.valueLowAed)}</td></tr>`).join('') || '<tr><td colspan="4" class="empty">None</td></tr>'}</tbody></table></div>
      <div class="card"><h2>Regular donors (2 or more collections)</h2><table><tbody>
        ${r.regularDonors.map((x) => `<tr><td>${esc(x.donor)}</td><td class="num">${x.collections} collections</td></tr>`).join('') || '<tr><td class="empty">None yet</td></tr>'}</tbody></table></div>
      <div class="card"><h2>Areas</h2><table><tbody>${r.areas.map((x) => `<tr><td>${esc(x.area)}</td><td class="num">${x.stops} visits</td></tr>`).join('') || '<tr><td class="empty">No addresses</td></tr>'}</tbody></table>
        <div id="lmap" style="height:260px;margin-top:8px"></div></div></div>`;
  if (typeof L !== 'undefined' && r.locations.length) {
    const map = L.map($('#lmap', body), { scrollWheelZoom: false });
    addBaseMap(map);
    const pts = r.locations.map((p) => [p.lat, p.lng]);
    pts.forEach((p) => L.circleMarker(p, { radius: 5, color: '#fff', weight: 1, fillColor: '#7c3aed', fillOpacity: 1 }).addTo(map));
    map.fitBounds(pts, { padding: [20, 20], maxZoom: 13 });
  }
}

// ---------------------------------------------------------------- vehicles (point 22)
const V_STATUS = { InUse: ['ok', 'In use'], Workshop: ['warn', 'In the workshop'], OffRoad: ['bad', 'Off the road'] };
async function fleetVehicles(box) {
  const [list, ren] = await Promise.all([api('/api/fleet/vehicles?all=true'), api('/api/fleet/renewals?days=30')]);
  const byType = {}; list.forEach((v) => { byType[v.type] = (byType[v.type] || 0) + 1; });
  box.innerHTML = `<div class="tiles">${Object.entries(byType).map(([t, n]) => `<div class="tile"><div class="label">${esc(t)}</div><div class="value">${n}</div></div>`).join('')}
      <div class="tile ${ren.some((r) => r.overdue) ? 'bad' : ren.length ? 'warn' : 'ok'}"><div class="label">Due in 30 days</div><div class="value">${ren.length}</div><div class="sub">${ren.filter((r) => r.overdue).length} overdue</div></div></div>
    ${ren.length ? `<div class="card"><h2>Renewals and services due</h2><table><tbody>${ren.map((r) => `<tr class="click" data-veh="${r.vehicleId}"><td><b>${esc(r.plateNo)}</b></td><td>${esc(r.what)}</td><td>${r.due ? esc(r.due) : n0(r.dueKm) + ' km'}</td><td>${r.overdue ? '<span class="chip bad">Overdue</span>' : '<span class="chip warn">Due soon</span>'}</td></tr>`).join('')}</tbody></table></div>` : ''}
    <div class="card"><div class="filters" style="margin:0"><div class="muted">${list.length} vehicles</div><div class="spacer"></div>
      <button id="vip">Upload ENOC VIP statement</button><input type="file" id="vipf" accept=".xlsx,.csv" hidden><button class="primary" id="addV">+ Add vehicle</button></div>
    <div class="table-wrap"><table><thead><tr><th>Plate</th><th>Vehicle</th><th>Type</th><th>Capacity</th><th>Fuel</th><th>VIP tag</th><th class="num">Last km</th><th>Status</th><th></th></tr></thead>
    <tbody>${list.length ? list.map((v) => `<tr class="click" data-veh="${v.id}"><td><b>${esc(v.plateNo)}</b></td><td>${esc(v.name)}</td><td>${esc(v.type)}</td><td>${v.capacityTons ? n1(v.capacityTons) + ' t' : '—'}</td>
      <td>${esc(v.fuel)}</td><td>${esc(v.vipTagNo || '—')}</td><td class="num">${n0(v.lastOdometerKm)}</td>
      <td>${v.isActive ? (v.inUseBy ? `<span class="chip ok">Out with ${esc(v.inUseBy)}</span>` : '<span class="chip info">Available</span>') : '<span class="chip">Inactive</span>'}</td>
      <td><button class="ghost small" data-edit="${v.id}">Edit</button></td></tr>`).join('')
      : '<tr><td colspan="9" class="empty">No vehicles yet. Add the vans and pickups.</td></tr>'}</tbody></table></div></div>`;
  const byId = Object.fromEntries(list.map((v) => [v.id, v]));
  $$('tr[data-veh]', box).forEach((r) => r.onclick = () => (location.hash = '#/fleetvehicle/' + r.dataset.veh));
  $$('[data-edit]', box).forEach((b) => b.onclick = (e) => { e.stopPropagation(); editFleetVehicle(byId[b.dataset.edit]); });
  $('#addV', box).onclick = () => editFleetVehicle(null);
  $('#vip', box).onclick = () => $('#vipf', box).click();
  $('#vipf', box).onchange = async (e) => {
    const file = e.target.files[0]; if (!file) return;
    const fd = new FormData(); fd.append('file', file);
    try {
      const r = await api('/api/fleet/vip-statement', { method: 'POST', form: fd });
      modal('ENOC VIP statement', r.message ? `<p>${esc(r.message)}</p>` : `<p><b>${r.added}</b> fills added · ${r.skipped} already in or unreadable.</p>
        ${r.unmatched.length ? `<p class="small">No vehicle has these tags or plates yet: ${r.unmatched.map(esc).join(', ')}. Add the VIP tag number to the vehicle and upload again.</p>` : ''}
        <p class="small muted">Each vehicle's fuel figure is measured from these litres once it has 500 km of odometer readings.</p>`, [{ label: 'OK', cls: 'primary', onClick: async (m, close) => { close(); route(); } }]);
    } catch (err) { fail(err); }
  };
}

function editFleetVehicle(v) {
  const isNew = !v;
  v = v || { type: 'Pickup', fuel: 'Petrol', isActive: true, odometerDigitCount: 6 };
  modal(isNew ? 'Add vehicle' : 'Edit ' + v.plateNo, `<div class="form">
    ${field('Plate number', `<input name="plateNo" value="${esc(v.plateNo || '')}">`)}
    ${field('Vehicle (make / model)', `<input name="name" value="${esc(v.name || '')}" placeholder="e.g. Isuzu 3-ton pickup">`)}
    ${field('Type', `<select name="type">${['Pickup', 'Van', 'Truck', 'Other'].map((t) => opt(t, t, v.type)).join('')}</select>`)}
    ${field('Load capacity (tons)', `<input name="capacityTons" data-type="number" type="number" step="0.1" value="${v.capacityTons ?? ''}">`)}
    ${field('Cargo length (m)', `<input name="cargoLengthM" data-type="number" type="number" step="0.01" value="${v.cargoLengthM ?? ''}">`)}
    ${field('Cargo width (m)', `<input name="cargoWidthM" data-type="number" type="number" step="0.01" value="${v.cargoWidthM ?? ''}">`)}
    ${field('Cargo height (m)', `<input name="cargoHeightM" data-type="number" type="number" step="0.01" value="${v.cargoHeightM ?? ''}">`)}
    ${field('Fuel', `<select name="fuel">${['Petrol', 'Diesel'].map((t) => opt(t, t, v.fuel)).join('')}</select>`)}
    ${field('ENOC VIP tag no.', `<input name="vipTagNo" data-type="nullable" value="${esc(v.vipTagNo || '')}">`)}
    ${field('Fuel use L/100 km (only if no maker\'s figure or statement)', `<input name="lPer100Km" data-type="number" type="number" step="0.1" value="${v.lPer100Km ?? ''}" placeholder="pickup ~15">`)}
    ${field('Odometer digits', `<input name="odometerDigitCount" data-type="number" type="number" min="4" max="8" value="${v.odometerDigitCount ?? 6}">`)}
    ${field('Odometer display', `<select name="odometerDisplayType" data-type="nullable">${[['', 'Not sure'], ['DigitalSegment', 'LCD (segment digits)'], ['DigitalTft', 'Screen (TFT)'], ['Mechanical', 'Rolling numbers']].map(([k, l]) => opt(k, l, v.odometerDisplayType || '')).join('')}</select>`)}
    <label class="check full"><input type="checkbox" name="isActive" ${v.isActive ? 'checked' : ''}> Active</label></div>`,
    [{ label: 'Cancel' }, { label: 'Save', cls: 'primary', onClick: async (m, close) => {
      const f = readForm(m);
      if (!f.plateNo) throw new Error(tr('Plate number is needed.'));
      await api(isNew ? '/api/fleet/vehicles' : '/api/fleet/vehicles/' + v.id, { method: isNew ? 'POST' : 'PUT', body: f });
      close(); toast('Saved', 'ok'); route();
    } }]);
}

// ---------------------------------------------------------------- one vehicle: register, timeline, documents, costs (points 22-28)
const REC_KINDS = ['Service', 'Repair', 'Tyres', 'Registration', 'Insurance', 'Permit', 'Purchase', 'Fine', 'Accident', 'Other'];
async function pageFleetVehicle(el, id) {
  const r = await api('/api/fleet/vehicles/' + id);
  const v = r.vehicle, c = r.lastYear;
  const [sc, sl] = V_STATUS[v.status] || ['info', v.status];
  el.innerHTML = `<div class="page-head"><div><a href="#/fleet?t=vehicles" class="small">‹ Vehicles</a><h1>${esc(v.plateNo)} · ${esc(v.name || ((v.make || '') + ' ' + (v.model || '')))}</h1>
      <div class="muted">${esc(v.type)} · ${esc(v.fuel)} · ${v.year || ''} <span class="chip ${sc}">${esc(sl)}</span></div></div><div class="spacer"></div>
      <button id="rep">Cost and history report</button><button id="repAr">التقرير بالعربية</button></div>
    <div class="tiles">
      <div class="tile"><div class="label">Last 12 months spend</div><div class="value">${aed(c.total)}</div><div class="sub">AED · fuel ${aed(c.fuel)} · maintenance ${aed(c.maintenance)}</div></div>
      <div class="tile"><div class="label">Cost per km</div><div class="value">${c.perKm != null ? aed(c.perKm) : '—'}</div><div class="sub">AED · ${n0(c.km)} km · ${c.collections} collections</div></div>
      <div class="tile"><div class="label">Fuel figure</div><div class="value">${n1(v.figure)} <small>L/100 km</small></div><div class="sub">${esc(v.figureSource)}${v.measuredLPer100Km ? ` · measured over ${n0(v.measuredKm)} km` : ''}</div></div>
      <div class="tile"><div class="label">Market value (estimate)</div><div class="value">${v.marketValueLowAed != null ? aed(v.marketValueLowAed) : '—'}</div>
        <div class="sub">${v.marketValueLowAed != null ? `${aed(v.marketValueLowAed)}–${aed(v.marketValueHighAed)} AED · ${fmtDate(v.marketValueUtc)}` : 'AED'} <button class="ghost small" id="mv">${v.marketValueLowAed != null ? 'Update' : 'Estimate now'}</button></div></div></div>
    ${r.renewals.length ? `<div class="card"><h2>Due soon</h2>${r.renewals.map((x) => `<span class="chip ${x.overdue ? 'bad' : 'warn'}">${esc(x.what)} ${x.due ? esc(x.due) : n0(x.dueKm) + ' km'}</span>`).join(' ')}</div>` : ''}
    <div class="grid two">
      <div class="card"><h2>Register</h2><div class="form" id="reg">
        ${field('Make', `<input name="make" value="${esc(v.make || '')}">`)}${field('Model', `<input name="model" value="${esc(v.model || '')}">`)}
        ${field('Year', `<input name="year" data-type="number" type="number" value="${v.year ?? ''}">`)}
        ${field('Status', `<select name="status">${Object.entries(V_STATUS).map(([k, [, l]]) => opt(k, l, v.status)).join('')}</select>`)}
        ${v.fuel === 'Petrol' ? field('Petrol grade', `<select name="petrolGrade" data-type="nullable">${['Special95', 'Super98', 'EPlus91'].map((g) => opt(g, GRADES[g], v.petrolGrade || 'Special95')).join('')}</select>`) : ''}
        ${field("Maker's official L/100 km (× UAE factor until VIP statements measure it)", `<input name="officialLPer100Km" data-type="number" type="number" step="0.1" value="${v.officialLPer100Km ?? ''}">`)}
        ${field('Acquired on', `<input name="acquiredDate" data-type="nullable" type="date" value="${v.acquiredDate || ''}">`)}
        ${field('Purchase price AED', `<input name="purchasePriceAed" data-type="number" type="number" value="${v.purchasePriceAed ?? ''}">`)}
        ${field('Registration expires', `<input name="registrationExpiry" data-type="nullable" type="date" value="${v.registrationExpiry || ''}">`)}
        ${field('Insurance expires', `<input name="insuranceExpiry" data-type="nullable" type="date" value="${v.insuranceExpiry || ''}">`)}
        ${field('Service every (km)', `<input name="serviceIntervalKm" data-type="number" type="number" value="${v.serviceIntervalKm ?? ''}">`)}
        ${field('Service every (months)', `<input name="serviceIntervalMonths" data-type="number" type="number" value="${v.serviceIntervalMonths ?? ''}">`)}
        ${field('Next service date', `<input name="nextServiceDate" data-type="nullable" type="date" value="${v.nextServiceDate || ''}">`)}
        ${field('Next service at (km)', `<input name="nextServiceKm" data-type="number" type="number" value="${v.nextServiceKm ?? ''}">`)}
        <div class="full"><button class="primary" id="saveReg">Save register</button></div></div></div>
      <div class="card"><h2>Documents and records</h2>
        <p class="muted small">Upload registration cards, insurance policies, workshop invoices or permits, new or old. ${r.aiReady ? 'The AI reads the dates, amounts and numbers, and you confirm them before they are saved.' : 'The AI service is not set up yet, so you fill in the details yourself (Settings → AI services).'}</p>
        <div style="display:flex;gap:8px;flex-wrap:wrap"><button class="primary" id="doc">Upload document</button><input type="file" id="docf" accept=".pdf,.jpg,.jpeg,.png,.webp" hidden><button id="addRec">+ Add record</button></div></div></div>
    <div class="card"><h2>Timeline</h2><div class="table-wrap"><table><thead><tr><th>Date</th><th>What</th><th>Details</th><th class="num">km</th><th class="num">AED</th><th></th></tr></thead><tbody>
      ${r.timeline.map((x) => x.type === 'record' ? `<tr class="${x.confirmed ? '' : 'warnrow'}"><td>${esc(x.date)}</td><td><b>${esc(x.kind)}</b>: ${esc(x.title)}${x.confirmed ? '' : ' <span class="chip warn">To confirm</span>'}</td>
          <td class="small">${esc(x.details || '')}${x.expiryDate ? ` · until ${esc(x.expiryDate)}` : ''}${x.workshop ? ' · ' + esc(x.workshop) : ''}${x.referenceNo ? ' · ' + esc(x.referenceNo) : ''}</td>
          <td class="num">${x.odometerKm != null ? n0(x.odometerKm) : ''}</td><td class="num">${x.costAed != null ? aed(x.costAed) : ''}</td>
          <td>${x.hasDocument ? `<a href="#" data-doc="${x.id}">Document</a> ` : ''}<button class="ghost small" data-rec="${x.id}">Edit</button></td></tr>`
        : x.type === 'fuel' ? `<tr><td>${esc(monthLabel(x.date))}</td><td>Fuel</td><td class="small">${x.days} working days · ${n0(x.km)} km · ${n1(x.litres)} L${x.fromStatement ? ' (ENOC VIP statement)' : ' (estimate)'}</td><td></td><td class="num">${aed(x.costAed)}</td><td></td></tr>`
        : `<tr><td>${esc(x.date)}</td><td>Acquired by Tarahum</td><td></td><td></td><td class="num">${x.purchasePriceAed != null ? aed(x.purchasePriceAed) : ''}</td><td></td></tr>`).join('') || '<tr><td colspan="6" class="empty">Nothing yet. Upload the vehicle\'s documents to build its history.</td></tr>'}</tbody></table></div></div>`;
  const recById = Object.fromEntries(r.timeline.filter((x) => x.type === 'record').map((x) => [x.id, x]));
  $('#saveReg').onclick = async () => { try { await api(`/api/fleet/vehicles/${id}/register`, { method: 'PUT', body: readForm($('#reg')) }); toast('Saved', 'ok'); route(); } catch (e) { fail(e); } };
  $('#rep').onclick = () => openBlob(`/api/fleet/vehicles/${id}/report?lang=en`);
  $('#repAr').onclick = () => openBlob(`/api/fleet/vehicles/${id}/report?lang=ar`);
  $('#mv').onclick = async (e) => { const b = e.target; b.disabled = true; b.innerHTML = '<span class="spin"></span>'; try { await api(`/api/fleet/vehicles/${id}/market-value`, { method: 'POST' }); route(); } catch (err) { fail(err); b.disabled = false; b.textContent = 'Try again'; } };
  $$('[data-doc]', el).forEach((a) => a.onclick = (e) => { e.preventDefault(); openBlob(`/api/fleet/records/${a.dataset.doc}/document`); });
  $$('[data-rec]', el).forEach((b) => b.onclick = () => editRecord(id, recById[b.dataset.rec]));
  $('#addRec').onclick = () => editRecord(id, null);
  $('#doc').onclick = () => $('#docf').click();
  $('#docf').onchange = async (e) => {
    const file = e.target.files[0]; if (!file) return;
    const fd = new FormData(); fd.append('file', file);
    const b = $('#doc'); b.disabled = true; b.innerHTML = '<span class="spin"></span> Reading…';
    try {
      const res = await api(`/api/fleet/vehicles/${id}/documents`, { method: 'POST', form: fd });
      if (!res.plateMatches) toast(`The document shows plate ${res.plateOnDocument}, not ${v.plateNo}. Check it before confirming.`, 'error');
      editRecord(id, { id: res.id, ...res.record, confirmed: false, hasDocument: true }, true);
    } catch (err) { fail(err); } finally { b.disabled = false; b.textContent = 'Upload document'; }
  };
}

function editRecord(vehicleId, x, fromDoc = false) {
  const isNew = !x;
  x = x || { kind: 'Service', date: dubaiToday(), confirmed: true };
  modal(fromDoc ? 'Check what the document says' : isNew ? 'Add record' : 'Edit record', `${fromDoc ? '<p class="small muted">Filled in from the document. Correct anything that is wrong, then confirm.</p>' : ''}<div class="form">
    ${field('What', `<select name="kind">${REC_KINDS.map((k) => opt(k, k, x.kind)).join('')}</select>`)}
    ${field('Date', `<input name="date" type="date" value="${esc(x.date || '')}">`)}
    ${field('Title', `<input name="title" value="${esc(x.title || '')}">`, 'full')}
    ${field('Details', `<input name="details" data-type="nullable" value="${esc(x.details || '')}">`, 'full')}
    ${field('Workshop / company', `<input name="workshop" data-type="nullable" value="${esc(x.workshop || '')}">`)}
    ${field('Cost AED (incl. VAT)', `<input name="costAed" data-type="number" type="number" step="0.01" value="${x.costAed ?? ''}">`)}
    ${field('Odometer km', `<input name="odometerKm" data-type="number" type="number" value="${x.odometerKm ?? ''}">`)}
    ${field('Valid until (registration, insurance, permit)', `<input name="expiryDate" data-type="nullable" type="date" value="${esc(x.expiryDate || '')}">`)}
    ${field('Reference no.', `<input name="referenceNo" data-type="nullable" value="${esc(x.referenceNo || '')}">`)}</div>`,
    [...(!isNew ? [{ label: 'Delete', cls: 'danger', onClick: async (m, close) => { if (!confirm('Delete this record? The document file is kept on the server.')) return; await api('/api/fleet/records/' + x.id, { method: 'DELETE' }); close(); route(); } }] : []),
      { label: 'Cancel', onClick: async (m, close) => { close(); route(); } },
      { label: fromDoc || !x.confirmed ? 'Confirm and save' : 'Save', cls: 'primary', onClick: async (m, close) => {
        const f = { ...readForm(m), confirmed: true };
        await api(isNew ? `/api/fleet/vehicles/${vehicleId}/records` : '/api/fleet/records/' + x.id, { method: isNew ? 'POST' : 'PUT', body: f });
        close(); toast('Saved', 'ok'); route();
      } }]);
}

// ---------------------------------------------------------------- fleet costs (point 29)
async function fleetCosts(box, q) {
  const t = q.get('to') || dubaiToday();
  const f = q.get('from') || t.slice(0, 5) + '01-01';
  const r = await api(`/api/fleet/fleet-report?from=${f}&to=${t}`);
  const go = (a, b) => (location.hash = `#/fleet?t=costs&from=${a}&to=${b}`);
  const months = r.fuelByMonth[0]?.months.map((m) => m.month) || [];
  box.innerHTML = `<div class="card"><div class="filters" style="margin:0;gap:8px;align-items:center">From <input type="date" id="f1" value="${f}"> to <input type="date" id="f2" value="${t}"></div></div>
    ${r.renewals.length ? `<div class="card"><h2>Renewals and services (next 60 days)</h2><table><tbody>${r.renewals.map((x) => `<tr class="click" data-veh="${x.vehicleId}"><td><b>${esc(x.plateNo)}</b></td><td>${esc(x.what)}</td><td>${x.due ? esc(x.due) : n0(x.dueKm) + ' km'}</td><td>${x.overdue ? '<span class="chip bad">Overdue</span>' : '<span class="chip warn">Due</span>'}</td></tr>`).join('')}</tbody></table></div>` : ''}
    <div class="card"><h2>Spend per vehicle (costliest first)</h2><div class="table-wrap"><table><thead><tr><th>Vehicle</th><th class="num">Fuel</th><th class="num">Maintenance</th><th class="num">Registration / insurance</th><th class="num">Other</th><th class="num">Total AED</th><th class="num">km</th><th class="num">AED / km</th><th class="num">Collections</th></tr></thead><tbody>
      ${[...r.vehicles].map((v) => `<tr class="click" data-veh="${v.id}"><td><b>${esc(v.plateNo)}</b><div class="small muted">${esc(v.name)} · ${esc((V_STATUS[v.status] || [, v.status])[1])}</div></td><td class="num">${aed(v.fuel)}</td><td class="num">${aed(v.maintenance)}</td><td class="num">${aed(v.renewals)}</td><td class="num">${aed(v.other)}</td><td class="num"><b>${aed(v.total)}</b></td><td class="num">${n0(v.km)}</td><td class="num">${v.perKm != null ? aed(v.perKm) : '—'}</td><td class="num">${v.collections}</td></tr>`).join('') || '<tr><td colspan="9" class="empty">No vehicles.</td></tr>'}</tbody></table></div></div>
    <div class="card"><h2>Fuel cost by month (AED)</h2><div class="table-wrap"><table><thead><tr><th>Vehicle</th>${months.map((m) => `<th class="num">${esc(monthLabel(m))}</th>`).join('')}</tr></thead><tbody>
      ${r.fuelByMonth.map((v) => `<tr><td>${esc(v.plateNo)}</td>${v.months.map((m) => `<td class="num">${m.costAed ? aed(m.costAed) : '—'}</td>`).join('')}</tr>`).join('')}</tbody></table></div>
      <div class="small muted">From ENOC VIP statements where uploaded, otherwise estimated from the working days.</div></div>`;
  $('#f1', box).onchange = (e) => go(e.target.value, t);
  $('#f2', box).onchange = (e) => go(f, e.target.value);
  $$('[data-veh]', box).forEach((row) => row.onclick = () => (location.hash = '#/fleetvehicle/' + row.dataset.veh));
}
