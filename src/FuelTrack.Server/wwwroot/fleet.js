// Tarahum Logistics — Fleet (vans / pickups), v0.10 step A; v0.12 fleet collections: stop stages (Nearby → Arrived →
// Waiting for donor → Loading), legs, items with photos and estimated values, branded reports, vehicle records and costs.
// Supervisor / manager / admin: live vehicles, donors per driver and day, working-day logs, vehicles.
// Fleet drivers and helpers: their own schedule (today, past, future) and their working days.
// (c) 2026 Faraz Moula. All rights reserved.

// v0.17.21: the Tarahum office is on every map (its logo and the 500 m "at the office" circle)
let OFFICE_P = null;
const officeInfo = () => (OFFICE_P ||= (typeof api === 'function' ? api('/api/office') : Promise.reject()).then((o) => { if (o?.lateAt) LATE_AT = o.lateAt; return o; }).catch(() => { OFFICE_P = null; return null; }));
if (typeof L !== 'undefined') L.Map.addInitHook(function () {
  const map = this;
  officeInfo().then((o) => {
    if (!o || !o.lat || map._officeShown) return;
    map._officeShown = true;
    const pane = map.getPane('officePane') || map.createPane('officePane'); pane.style.zIndex = 590;
    L.circle([o.lat, o.lng], { radius: o.radiusM || 500, color: '#4f46e5', weight: 1.5, dashArray: '5 6', fillColor: '#6366f1', fillOpacity: 0.07, interactive: false }).addTo(map);
    L.marker([o.lat, o.lng], { pane: 'officePane', title: tr('Tarahum office'), keyboard: false,
      icon: L.divIcon({ className: '', iconSize: [0, 0], html: `<div class="office-pin"><img src="img/emblem.png" alt=""><span>${esc(tr('Tarahum office'))}</span></div>` }) })
      .bindTooltip(`${esc(tr('Tarahum office'))} · ${tr('cars within')} ${Math.round(o.radiusM || 500)} m ${tr('are at the office')}`).addTo(map);
  });
});

const JOB_STATUS = {
  Pending: ['info', 'Planned'], Arrived: ['warn', 'Waiting for donor'], Loading: ['warn', 'Loading'], Collected: ['ok', 'Collected'],
  NotAvailable: ['warn', 'Not available'], Rescheduled: ['warn', 'Rescheduled'], Cancelled: ['bad', 'Cancelled'], Rejected: ['bad', 'Rejected'],
};
const jobChip = (s) => { const [c, l] = JOB_STATUS[s] || ['info', s]; return `<span class="chip ${c}">${esc(l)}</span>`; };
const mins = (m) => { if (m == null) return '—'; m = Math.round(m); return m >= 60 ? `${Math.floor(m / 60)}${tr('h')} ${String(m % 60).padStart(2, '0')}${tr('m')}` : `${m} ${tr('min')}`; };
const ymd = (d) => new Date(d.getTime() - d.getTimezoneOffset() * 60000).toISOString().slice(0, 10);
const dubaiToday = () => new Date(Date.now() + 4 * 3600000).toISOString().slice(0, 10);

/** v0.16.4: the Fleet tabs - Dashboard first; Vehicle care is part of Fleet */
function fleetTabs() {
  const office = isFleetOffice();
  return office
    ? [['dashboard', 'Dashboard'], ['todo', 'To-do'], ['today', 'Today'], ['drivers', 'Drivers'], ['schedule', 'Donors'], ['reports', 'Reports'], ['vehicles', 'Vehicles & costs'], ['care', 'Vehicle care']]
    : S.me?.isVehicleInspector && !['Driver', 'Helper'].includes(S.me?.fleetRole) ? [['care', 'Vehicle care']]
    : [['schedule', 'My schedule'], ['days', 'My working days'], ...(S.me?.isVehicleInspector ? [['care', 'Vehicle care']] : [])];
}
function fleetHeadHtml(tab) {
  return `<div class="fx-head"><div class="fx-title"><h1>${tr('Fleet')}</h1>
      <div class="fx-tabs" role="tablist">${fleetTabs().map(([k, l]) => `<button role="tab" aria-selected="${k === tab}" data-t="${k}" class="${k === tab ? 'on' : ''}">${tr(l)}</button>`).join('')}</div></div></div>`;
}
function wireFleetTabs(el) { $$('.fx-tabs [data-t]', el).forEach((b) => b.onclick = () => (location.hash = b.dataset.t === 'care' ? '#/care' : '#/fleet?t=' + b.dataset.t)); if (typeof todoBadge === 'function') todoBadge(); try { const bar = $('.fx-tabs', el), on = $('.fx-tabs .on', el); if (bar && on) bar.scrollLeft = on.offsetLeft - (bar.clientWidth - on.offsetWidth) / 2; } catch { } }   // v0.17.24: the open tab stays in view on phones

/** v0.21.6 (asked 2 Jan 2027): Warehouse is its own page in the side menu (it was a Fleet tab) */
async function pageWarehouse(el, _id, q) {
  if (!isFleetOffice()) { location.hash = '#/fleet'; return; }
  el.classList.add('fx');
  el.innerHTML = `<div class="fx-head"><div class="fx-title"><h1>${tr('Warehouse')}</h1></div></div><div id="ftab"></div>`;
  return fleetWarehouse($('#ftab', el), q);
}

async function pageFleet(el, _id, q) {
  const office = isFleetOffice();
  let tab = q.get('t') || (office ? 'dashboard' : fleetTabs()[0][0]);
  if (tab === 'live') tab = 'today';
  if (tab === 'costs') tab = 'vehicles';
  if (tab === 'care') { location.hash = '#/care'; return; }
  if (tab === 'warehouse') { q.delete('t'); location.hash = '#/warehouse' + (q.toString() ? '?' + q.toString() : ''); return; }   // v0.21.6: old links
  el.classList.add('fx');
  el.innerHTML = `${fleetHeadHtml(tab)}
    <div id="ftab"></div>`;
  wireFleetTabs(el);
  const box = $('#ftab', el);
  if (tab === 'today' && office) return fleetToday(box);
  if (tab === 'drivers' && office) return q.get('v') === 'perf' ? fleetPerformance(box, q) : q.get('v') === 'fines' ? fleetFines(box, q) : fleetDrivers(box, q);
  if (tab === 'vehicles' && office) { await fleetVehicles(box, q); const c = document.createElement('div'); box.appendChild(c); return fleetCosts(c, q); }
  if (tab === 'reports' && office) return fleetReports(box, q);
  if (tab === 'warehouse' && office) return fleetWarehouse(box, q);   // v0.15
  if (tab === 'dashboard' && office) return fleetDashboard(box, q);   // v0.15
  if (tab === 'todo' && office) return fleetTodo(box);   // v0.17.3
  if (tab === 'days') return fleetDays(box, q, office);
  return office ? fleetRequests(box, q) : fleetSchedule(box, q, office);
}

// ---------------------------------------------------------------- today (supervisor dashboard)
const LIVE_COLOR = { green: '#16a34a', yellow: '#f59e0b', red: '#ef4444' };
const fxChip = (cls, text) => `<span class="fx-chip ${cls}">${esc(text)}</span>`;
// ---------------------------------------------------------------- v0.13.35 (agreed 22 Dec 2026): donors on the Today map
/** After this time (Dubai) a donor not visited yet is late: red pin and an alert for the office. */
let LATE_AT = '13:30';   // v0.17.28: from Settings (was 11:30)
const IS_OFFICE_UI = () => isFleetOffice();
const DONOR_STATES = {
  waiting: { c: '#f59e0b', l: 'Waiting', g: '' },
  late: { c: '#dc2626', l: 'Late', g: '' },
  atdonor: { c: '#4f46e5', l: 'At the donor', g: '' },
  collected: { c: '#16a34a', l: 'Collected', g: '✓' },
  rejected: { c: '#ea580c', l: 'Rejected', g: '✕' },
  moved: { c: '#2563eb', l: 'Rescheduled', g: '↻' },
  cancelled: { c: '#64748b', l: 'Cancelled', g: '–' },
};
const REJECT_LABEL = { Damaged: 'Damaged', TooOld: 'Too old', NotFitToDistribute: 'Not fit to distribute', NotWorking: 'Not working', Other: 'Other' };
const dubaiHM = () => new Date(Date.now() + 4 * 3600000).toISOString().slice(11, 16);
/** Which colour a donor is on the map. */
function donorState(j, today) {
  switch (j.status) {
    case 'Collected': return 'collected';
    case 'Rejected': return 'rejected';
    case 'Rescheduled': case 'NotAvailable': return 'moved';
    case 'Cancelled': return 'cancelled';
    case 'Arrived': case 'Loading': return 'atdonor';
    default: return j.date < today || (j.date === today && dubaiHM() >= LATE_AT) ? 'late' : 'waiting';
  }
}
const stateChip = (st, label) => `<span class="fx-st" style="--c:${DONOR_STATES[st].c}">${esc(tr(label || DONOR_STATES[st].l))}</span>`;
const mapsLink = (j) => j.lat != null ? `https://www.google.com/maps/dir/?api=1&destination=${j.lat},${j.lng}` : j.mapLink || null;

/** The card that opens when a donor's pin is clicked. Photos and items load into it afterwards. */
// v0.13.47: "6.3 km left · ≈ 14 min · arrives about 10:17" for the donor the van is driving to
function legText(nx) {
  if (!nx || nx.status !== 'Pending') return '';
  if (nx.kmLeft == null) return nx.lat == null ? tr('donor has no map location yet') : '';
  if (nx.minutesLeft === 0) return tr('almost there');
  return `${n1(nx.kmLeft)} km ${tr('left')} · ≈ ${n0(nx.minutesLeft)} min${nx.traffic ? ' ' + tr('with traffic') : ''} · ${tr('arrives about')} ${fmtTime(nx.arriveUtc)}`;
}
// v0.13.49: one small icon set for the fleet pages (line icons, the same on every computer)
const FX_IC = {
  unload: '<path d="M3 21V9l9-5 9 5v12"/><path d="M7 21v-7h10v7"/><path d="M12 7v6m-3-3l3 3 3-3"/>',
  base: '<path d="M3 21V8l9-4 9 4v13"/><path d="M8 21v-6h8v6M8 18h8"/>',
  van: '<circle cx="7" cy="17" r="2"/><circle cx="17" cy="17" r="2"/><path d="M5 17H3V6a1 1 0 0 1 1-1h9v12m-4 0h6m4 0h2v-6h-8m0-5h5l3 5"/>',
  donor: '<path d="M5 12H3l9-9 9 9h-2M5 12v7a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2v-7"/><path d="M10 21v-5h4v5"/>',
  load: '<path d="M12 3l8 4.5v9L12 21l-8-4.5v-9L12 3"/><path d="M12 12l8-4.5M12 12v9M12 12L4 7.5"/>',
  wait: '<path d="M6.5 7h11M6.5 17h11M6 20v-2a6 6 0 1 1 12 0v2a1 1 0 0 1-1 1H7a1 1 0 0 1-1-1zM6 4v2a6 6 0 1 0 12 0V4a1 1 0 0 0-1-1H7a1 1 0 0 0-1 1z"/>',
  ok: '<path d="M5 12l5 5L20 7"/>', bad: '<path d="M18 6L6 18M6 6l12 12"/>', stop: '<path d="M7 5h3v14H7zM14 5h3v14h-3z"/>',
  phone: '<path d="M5 4h4l2 5-2.5 1.5a11 11 0 0 0 5 5L15 13l5 2v4a2 2 0 0 1-2 2A16 16 0 0 1 3 6a2 2 0 0 1 2-2"/>',
  fuel: '<path d="M14 11h1a2 2 0 0 1 2 2v3a1.5 1.5 0 0 0 3 0V9l-3-3M4 20V6a2 2 0 0 1 2-2h6a2 2 0 0 1 2 2v14M3 20h12M4 11h10"/>',
  odo: '<circle cx="12" cy="13" r="8"/><path d="M12 13l4-4M8 17h8"/>', resched: '<rect x="4" y="5" width="16" height="16" rx="2"/><path d="M16 3v4M8 3v4M4 11h16"/>',
  clock: '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 3"/>', pin: '<circle cx="12" cy="11" r="3"/><path d="M17.7 16.7l-4.3 4.2a2 2 0 0 1-2.8 0l-4.3-4.2a8 8 0 1 1 11.4 0z"/>',
  items: '<path d="M4 7l8-4 8 4v10l-8 4-8-4z"/><path d="M4 7l8 4 8-4M12 11v10"/>', money: '<rect x="3" y="6" width="18" height="12" rx="2"/><circle cx="12" cy="12" r="2.5"/>',
  route: '<circle cx="6" cy="19" r="2"/><circle cx="18" cy="5" r="2"/><path d="M12 19h4.5a3.5 3.5 0 0 0 0-7h-8a3.5 3.5 0 0 1 0-7H12"/>',
  warn: '<path d="M12 9v4M12 17h.01M10.3 3.9L1.8 18a2 2 0 0 0 1.7 3h17a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0z"/>',
};
const fxIc = (k, size = 14) => `<svg class="fx-ic" viewBox="0 0 24 24" width="${size}" height="${size}" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${FX_IC[k] || ''}</svg>`;
const JOB_ICON = { Collected: 'ok', Rejected: 'bad', Cancelled: 'bad', Rescheduled: 'resched', NotAvailable: 'bad', Arrived: 'wait', Loading: 'load', Pending: 'donor' };

/** v0.14.1 "Play the day": the van moves along its route with the day's events on a timeline (like the tracker's playback,
 *  plus what the team was doing: donors, waiting, loading, unexplained stops). from/to: play only one part (a visit).
 *  v0.14.2: Dubai times, smooth follow camera, donor names on the map, km and fuel per donor and so far. */
async function openPlayback(d, from, to) {
  let res;
  try { res = await api(`/api/fleet/days/${d.id}/playback`); } catch (e) { fail(e); return; }
  const T = (x) => { const v = toDate(x); return v ? v.getTime() : NaN; };   // server times are UTC (no "Z")
  const iso = (ms) => new Date(ms).toISOString();
  let pts = (res.points || []).map((p) => ({ ...p, ms: T(p.t) }));
  if (from) pts = pts.filter((p) => p.ms >= T(from) - 60000 && (!to || p.ms <= T(to) + 60000));
  if (pts.length < 2) { toast(tr('Not enough GPS points to play this.'), 'bad'); return; }
  const l100 = res.lPer100Km || null, price = res.pricePerLitre || null;
  const t0 = pts[0].ms, t1 = pts[pts.length - 1].ms, km0 = pts[0].km;
  const idxAt = (t) => { let lo = 0, hi = pts.length - 1; while (lo < hi) { const mid = (lo + hi + 1) >> 1; if (pts[mid].ms <= t) lo = mid; else hi = mid - 1; } return lo; };
  const kmAt = (t) => { const i = idxAt(t), a = pts[i], b = pts[Math.min(i + 1, pts.length - 1)]; const f = b.ms > a.ms ? Math.min(1, Math.max(0, (t - a.ms) / (b.ms - a.ms))) : 0; return a.km + (b.km - a.km) * f - km0; };
  const litres = (km) => (l100 ? (km * l100) / 100 : null);
  const fuelTxt = (km) => { const l = litres(km); if (l == null) return '–'; return `${n1(l)} L${price ? ` · ${aed(l * price)} AED` : ''}`; };
  const inR = (ms) => Number.isFinite(ms) && ms >= t0 && ms <= t1;
  // donor legs: from the previous job's end (or leaving base) to arriving at this donor
  const jobs = d.jobs.filter((j) => j.arrivedUtc).map((j) => ({ ...j, aMs: T(j.arrivedUtc), lMs: T(j.loadingUtc), dMs: T(j.doneUtc) })).sort((a, b) => a.aMs - b.aMs);
  let prevEnd = Number.isFinite(T(d.startUtc)) ? T(d.startUtc) : t0;
  jobs.forEach((j) => { j.legFrom = Math.max(t0, prevEnd); j.legKm = inR(j.aMs) ? Math.max(0, kmAt(j.aMs) - kmAt(j.legFrom)) : null; prevEnd = Number.isFinite(j.dMs) ? j.dMs : j.aMs; });
  const ev = [];
  if (inR(T(d.startUtc))) ev.push({ t: T(d.startUtc), k: 'base', txt: tr('Left base') });
  jobs.forEach((j) => {
    if (inR(j.aMs)) ev.push({ t: j.aMs, k: 'donor', txt: `${tr('Arrived')} · ${j.donorName}`, sub: j.legKm != null ? `${n1(j.legKm)} km · ${fuelTxt(j.legKm)}` : '' });
    if (inR(j.lMs) && j.lMs - j.aMs > 30000) ev.push({ t: j.lMs, k: 'load', txt: `${tr('Loading')} · ${j.donorName}`, sub: `${tr('Waited')} ${mins((j.lMs - j.aMs) / 60000)}` });
    if (inR(j.dMs)) ev.push({ t: j.dMs, k: j.status === 'Collected' ? 'ok' : 'bad', txt: `${tr((JOB_STATUS[j.status] || [, j.status])[1])} · ${j.donorName}`, sub: `${tr('At donor')} ${mins((j.dMs - j.aMs) / 60000)}` });
  });
  (d.stops || []).filter((s) => s.unplanned && inR(T(s.fromUtc))).forEach((s) => ev.push({ t: T(s.fromUtc), k: 'stop', txt: `${tr('Unexplained stop')} · ${mins(s.minutes)}` }));
  const unl = (d.unloads || []).map((u) => ({ ...u, sMs: T(u.startUtc), aMs: T(u.arrivedUtc), eMs: T(u.doneUtc) }));
  unl.forEach((u) => {
    if (inR(u.sMs)) ev.push({ t: u.sMs, k: 'unl', txt: tr('Back to the office to unload'), sub: u.reason === 'VehicleFull' ? tr('Van full') : '' });
    if (inR(u.aMs)) ev.push({ t: u.aMs, k: 'unl', txt: tr('At the office: unloading'), sub: `${n1(Math.max(0, kmAt(u.aMs) - kmAt(u.sMs)))} km · ${fuelTxt(Math.max(0, kmAt(u.aMs) - kmAt(u.sMs)))}` });
    if (inR(u.eMs)) ev.push({ t: u.eMs, k: 'unl', txt: tr('Unloaded: out again'), sub: Number.isFinite(u.aMs) ? `${tr('unloading')} ${mins((u.eMs - u.aMs) / 60000)}` : '' });
  });
  if (inR(T(d.endUtc))) ev.push({ t: T(d.endUtc), k: 'base', txt: tr('Back at base') });
  ev.sort((a, b) => a.t - b.t);
  const totKm = pts[pts.length - 1].km - km0;
  const pct = (t) => ((t - t0) / (t1 - t0)) * 100;
  const SPEEDS = [[10, '×10'], [30, '×30'], [60, '×60'], [120, '×120'], [300, '×300']];
  const body = `<div class="pb">
    <div class="pb-main"><div class="pb-mapwrap"><div id="pbMap"></div>
        <label class="pb-follow"><input type="checkbox" id="pbFollow" checked> ${tr('Follow the van')}</label></div>
      <div class="pb-ctl">
        <button class="primary sm" id="pbPlay" aria-label="Play">▶</button>
        <select id="pbSpeed" aria-label="${esc(tr('Speed'))}" title="${esc(tr('×60 = one hour of the day in one minute'))}">${SPEEDS.map(([x, l]) => `<option value="${x}" ${x === 60 ? 'selected' : ''}>${l}</option>`).join('')}</select>
        <div class="pb-track"><input type="range" id="pbSlider" min="${t0}" max="${t1}" step="1000" value="${t0}" aria-label="${esc(tr('Time'))}">
          <div class="pb-marks">${ev.map((e, i) => `<button class="pb-mk ${e.k}" style="left:${pct(e.t)}%" data-i="${i}" title="${esc(fmtTime(iso(e.t)) + ' · ' + e.txt)}"></button>`).join('')}</div>
          <div class="pb-ends"><span>${fmtTime(iso(t0))}</span><span>${fmtTime(iso(t1))}</span></div></div>
        <span id="pbClock" class="pb-clock"></span>
      </div></div>
    <div class="pb-side">
      <div class="pb-now"><div class="small muted">${tr('Now')}</div><b id="pbState">…</b><div class="small" id="pbNext"></div></div>
      <div class="pb-k"><div><span>${tr('Time')}</span><b id="pbTime">–</b></div><div><span>${tr('Speed')}</span><b id="pbV">–</b></div>
        <div><span>${tr('Driven')}</span><b id="pbKm">–</b></div><div><span>${tr('Fuel used')}</span><b id="pbL">–</b></div></div>
      <div class="pb-tot small">${tr('Whole')} ${from ? tr('visit') : tr('day')}: <b>${n1(totKm)} km</b> · <b>${fuelTxt(totKm)}</b>${l100 ? ` <span class="muted">(${n1(l100)} L/100 km${res.plate ? ' · ' + esc(res.plate) : ''})</span>` : ` <span class="muted">${tr('No fuel rate for this car')}</span>`}</div>
      ${res.source === 'tracker' ? `<div class="small" style="color:#b45309">${tr('The phone recorded no route: this is the van’s GPS tracker (Falcon import).')}</div>` : ''}
      <h4>${tr('Events')}</h4>
      <div class="pb-ev">${ev.map((e, i) => `<button class="pb-e ${e.k}" data-i="${i}"><time>${fmtTime(iso(e.t))}</time><span>${esc(e.txt)}${e.sub ? `<small>${esc(e.sub)}</small>` : ''}</span></button>`).join('') || `<div class="muted small">${tr('No events in this part.')}</div>`}</div>
    </div></div>`;
  const m = modal(from ? tr('Play this visit') : `${tr('Play the day')} · ${d.driverName || ''}`, body, [], { wide: true });
  $('.modal', m).classList.add('xwide');
  const map = L.map($('#pbMap', m), { zoomControl: true, zoomSnap: 0.25, preferCanvas: true });
  addBaseMap(map);
  const ll = pts.map((p) => [p.lat, p.lng]);
  const full = L.polyline(ll, { color: '#64748b', weight: 4, opacity: .45 }).addTo(map);
  for (let i = 1; i < pts.length; i++) if ((pts[i].v || 0) > 100) L.polyline([ll[i - 1], ll[i]], { color: '#dc2626', weight: 6, opacity: .9 }).addTo(map);
  const done = L.polyline([], { color: '#4f46e5', weight: 5, opacity: .95 }).addTo(map);
  let no = 0;
  d.jobs.filter((j) => j.lat).forEach((j) => {
    const col = j.status === 'Collected' ? '#16a34a' : j.status === 'Pending' || j.status === 'Assigned' ? '#64748b' : '#f59e0b';
    L.marker([j.lat, j.lng], { icon: L.divIcon({ className: 'pb-pin', html: `<div style="background:${col}">${++no}</div>`, iconSize: [24, 24], iconAnchor: [12, 12] }) })
      .addTo(map).bindTooltip(esc(j.donorName), { permanent: true, direction: 'right', offset: [12, 0], className: 'pb-lbl' });
  });
  const van = L.marker(ll[0], { zIndexOffset: 1000, icon: L.divIcon({ className: 'pb-van', html: `<div><i class="pb-arrow"></i>${fxIc('van', 16)}</div>`, iconSize: [34, 34], iconAnchor: [17, 17] }) }).addTo(map);
  map.fitBounds(full.getBounds(), { padding: [40, 40] });
  setTimeout(() => { map.invalidateSize(); map.fitBounds(full.getBounds(), { padding: [40, 40] }); }, 60);
  const stateAt = (t) => {
    const at = jobs.find((j) => j.aMs <= t && (!Number.isFinite(j.dMs) || j.dMs >= t));
    if (at) return Number.isFinite(at.lMs) && at.lMs <= t ? `${tr('Loading at')} ${at.donorName}` : `${tr('Waiting at')} ${at.donorName}`;
    const un = unl.find((u) => u.sMs <= t && (!Number.isFinite(u.eMs) || u.eMs >= t));
    if (un) return Number.isFinite(un.aMs) && un.aMs <= t ? tr('Unloading at the office') : tr('Going to the office to unload');
    if ((d.stops || []).some((s) => s.unplanned && T(s.fromUtc) <= t && T(s.toUtc) >= t)) return tr('Unexplained stop');
    if (Number.isFinite(T(d.startUtc)) && t < T(d.startUtc)) return tr('At base');
    const next = jobs.find((j) => j.aMs > t);
    if (next) return `${tr('Driving to')} ${next.donorName}`;
    if (Number.isFinite(T(d.endUtc)) && t >= T(d.endUtc)) return tr('Back at base');
    return tr('Driving');
  };
  let t = t0, playing = false, last = 0, heading = 0;
  const slider = $('#pbSlider', m), playB = $('#pbPlay', m), follow = $('#pbFollow', m), arrow = () => $('.pb-arrow', m);
  let userMoved = 0; map.on('dragstart', () => { userMoved = Date.now(); });
  const draw = (jump) => {
    const i = idxAt(t), a = pts[i], b = pts[Math.min(i + 1, pts.length - 1)];
    const f = b.ms > a.ms ? Math.min(1, Math.max(0, (t - a.ms) / (b.ms - a.ms))) : 0;
    const pos = [a.lat + (b.lat - a.lat) * f, a.lng + (b.lng - a.lng) * f];
    van.setLatLng(pos);
    done.setLatLngs(ll.slice(0, i + 1).concat([pos]));
    if (b !== a && (Math.abs(b.lat - a.lat) + Math.abs(b.lng - a.lng)) > 0.00005) heading = (Math.atan2((b.lng - a.lng) * Math.cos(a.lat * Math.PI / 180), b.lat - a.lat) * 180) / Math.PI;
    const ar = arrow(); if (ar) ar.style.transform = `rotate(${heading}deg)`;
    if (follow.checked && Date.now() - userMoved > 4000) {
      if (jump || map.getZoom() < 14) map.setView(pos, Math.max(map.getZoom(), 15), { animate: false });
      else map.panTo(pos, { animate: false });
    }
    slider.value = t;
    const tt = fmtTime(iso(t)), km = kmAt(t);
    $('#pbTime', m).textContent = tt; $('#pbClock', m).textContent = tt;
    const v = a.v != null ? a.v + ((b.v ?? a.v) - a.v) * f : null;
    $('#pbV', m).textContent = v != null ? `${n0(v)} km/h` : '–';
    $('#pbKm', m).textContent = `${n1(km)} km`;
    $('#pbL', m).textContent = fuelTxt(km);
    $('#pbState', m).textContent = stateAt(t);
    const next = jobs.find((j) => j.aMs > t && inR(j.aMs));
    $('#pbNext', m).textContent = next && !jobs.some((j) => j.aMs <= t && (!Number.isFinite(j.dMs) || j.dMs >= t))
      ? `${n1(Math.max(0, kmAt(next.aMs) - km))} km · ${mins((next.aMs - t) / 60000)} ${tr('to go')}` : '';
    $$('.pb-e', m).forEach((e) => e.classList.toggle('past', ev[+e.dataset.i].t <= t));
  };
  const tick = (now) => {
    if (!playing || !m.isConnected) return;
    const dt = last ? Math.min(100, now - last) : 0; last = now;
    t = Math.min(t1, t + dt * +$('#pbSpeed', m).value);
    draw(false);
    if (t >= t1) { playing = false; playB.textContent = '▶'; return; }
    requestAnimationFrame(tick);
  };
  playB.onclick = () => {
    playing = !playing; playB.textContent = playing ? '❚❚' : '▶';
    if (playing) { if (t >= t1) t = t0; last = 0; if (follow.checked) { userMoved = 0; draw(true); } requestAnimationFrame(tick); }
  };
  follow.onchange = () => { userMoved = 0; if (follow.checked) draw(true); else map.fitBounds(full.getBounds(), { padding: [40, 40] }); };
  slider.oninput = () => { t = +slider.value; draw(true); };
  $$('[data-i]', m).forEach((b) => b.onclick = () => { t = ev[+b.dataset.i].t; userMoved = 0; draw(true); });
  draw(false);
}

/** v0.13.49: one donor's visit — drive, wait and load on one bar, items, and earlier visits. */
async function openVisit(d, jobId) {
  const j = d.jobs.find((x) => x.id === jobId); if (!j) return;
  const done = d.jobs.filter((x) => x.doneUtc && x.id !== j.id && (!j.arrivedUtc || x.doneUtc <= j.arrivedUtc)).sort((a, b) => a.doneUtc < b.doneUtc ? 1 : -1)[0];
  const legFrom = j.legStartUtc || done?.doneUtc || d.startUtc;
  const T = (x) => (x ? new Date(x).getTime() : null);
  const tA = T(j.arrivedUtc), tL = T(j.loadingUtc) || tA, tD = T(j.doneUtc) || (['Arrived', 'Loading'].includes(j.status) && d.status === 'Active' ? Date.now() : null), t0 = T(legFrom);
  const drive = tA && t0 ? Math.round(Math.max(0, (tA - t0) / 60000)) : null, wait = tA && tL ? Math.round(Math.max(0, (tL - tA) / 60000)) : 0, load = tL && tD ? Math.round(Math.max(0, (tD - tL) / 60000)) : 0;
  const total = (drive || 0) + wait + load;
  const seg = (k, m, cls, lbl) => m > 0.4 ? `<div class="vb-s ${cls}" style="flex:${Math.max(m, total * .06)}" title="${esc(lbl)} ${mins(m)}">${fxIc(k, 13)}<span>${esc(lbl)} ${mins(m)}</span></div>` : '';
  const its = (d.items || []).filter((i) => i.jobId === j.id);
  const st = j.status, col = { Collected: 'ok', Rejected: 'bad', Cancelled: 'bad', Rescheduled: 'warn', NotAvailable: 'warn' }[st] || 'pri';
  const grp = st === 'Collected' ? 'done' : ['Cancelled', 'Rejected', 'NotAvailable'].includes(st) ? 'cr' : st === 'Pending' ? 'new' : 'prog';
  const km = j.legActualKm ?? j.legPlannedKm;
  const shown = new Set();
  const body = `<div class="vp">
    <div class="vp-h"><div class="vp-av ${col}">${fxIc('donor', 20)}</div><div style="flex:1"><b class="vp-n">${esc(j.donorName)}</b> ${fxChip(col, tr((JOB_STATUS[st] || [, st])[1]))}
      <div class="small muted">${fxIc('pin', 12)} ${esc(j.address || '—')}${j.donorPhone ? ` · ${fxIc('phone', 12)} <bdi dir="ltr">${esc(j.donorPhone)}</bdi>` : ''}</div></div>
      <a class="fx-b" href="#/fleet?t=schedule&g=${grp}&from=${j.date}&to=${j.date}&id=${j.id}">${tr('Donor profile')} →</a></div>
    ${tA ? `<div style="margin-top:10px"><button class="sm" id="vpPlay">▶ ${tr('Play this visit')}</button></div>` : ''}
    ${tA ? `<div class="small muted" style="margin-top:14px">${tr('This visit')} · ${fmtTime(legFrom)} → ${j.doneUtc ? fmtTime(j.doneUtc) : '…'} · ${mins(total)}</div>
    <div class="vb">${seg('van', drive || 0, 'drv', tr('Driving'))}${seg('wait', wait, 'wt', tr('Waiting'))}${seg('load', load, 'ld', tr('Loading'))}</div>
    <div class="vb-t"><span>${fmtTime(legFrom)} ${done ? tr('left') + ' ' + esc(done.donorName) : tr('left base')}</span><span>${fmtTime(j.arrivedUtc)} ${tr('arrived')}</span>${j.loadingUtc && tL - tA > 30000 ? `<span>${fmtTime(j.loadingUtc)} ${tr('loading')}</span>` : ''}<span>${j.doneUtc ? fmtTime(j.doneUtc) + ' ' + tr('done') : tD ? tr('now') : ''}</span></div>
    ${j.arrivedPressedUtc ? `<div class="fx-note warn">${fxIc('warn', 13)} ${tr('"Arrived" was tapped at')} ${fmtTime(j.arrivedPressedUtc)}, ${tr('but GPS shows the van got there at')} ${fmtTime(j.arrivedUtc)}.</div>` : ''}`
    : `<div class="muted" style="margin-top:14px">${tr('Not visited yet.')}</div>`}
    <div class="vp-k">
      <div>${fxIc('route')}<span>${tr('Drive')}</span><b>${km != null ? n1(km) + ' km' : '—'}</b></div>
      <div>${fxIc('phone')}<span>${tr('Calls')}</span><b>${n0(j.callCount || 0)}</b></div>
      <div>${fxIc('items')}<span>${tr('Items')}</span><b>${n0(j.itemsCollected || 0)}${j.itemsRejected ? ` <small class="bad">+${j.itemsRejected} ${tr('rejected')}</small>` : ''}</b></div>
      <div>${fxIc('money')}<span>${tr('Value')}</span><b>${n0(j.valueLowAed || 0)} AED</b></div></div>
    ${its.length ? `<h4 style="display:flex;align-items:center;gap:8px">${tr('Items donated')}${IS_OFFICE_UI() ? `<span style="flex:1"></span><button class="sm" id="vpMove">${tr('Move to another donor')}</button>` : ''}</h4><div class="vp-it">${its.map((i) => { const first = i.hasPhoto && !shown.has(phKey(i)) && (shown.add(phKey(i)), true);
      return `<div class="vp-i${i.suggestReject && i.condition !== 'Rejected' ? ' fx-low' : ''}">${i.hasPhoto ? `<img class="${first ? '' : 'dim'}" data-src="/api/fleet/photo/item/${i.id}?thumb=1" data-big="${i.id}" data-ph="${phKey(i)}" data-crop="${i.cropBox ? 1 : 0}" data-cap="${esc(itemCap(i))}" alt="">` : `<span class="vp-np">${fxIc('items', 20)}</span>`}
        <div><b>${n0(i.count)} × ${esc(LANG === 'ar' && i.categoryAr ? i.categoryAr : i.category)}</b><div class="small muted">${esc((LANG === 'ar' && i.descriptionAr ? i.descriptionAr : i.description || '').replace(/^Closest match:\s*/i, ''))}</div>
        <div class="small">${i.suggestReject && i.condition !== 'Rejected' ? `<span class="fx-low-c">${fxIc('warn', 12)} ${tr('Condition')} ${n0(i.aiScore)}% – ${tr('check')}</span> ` : ''}${i.condition === 'Rejected' ? fxChip('bad', tr('Rejected')) : `${tr(i.condition)} · ${n0(i.valueLowAed)} AED`}${i.dupOfId ? ' ' + fxChip('warn', tr('Possible duplicate')) : ''}</div></div></div>`; }).join('')}</div>` : ''}
    ${noteOf(j) ? `<div class="fx-quote">“${esc(noteOf(j))}”</div>` : ''}
    <h4>${tr('Earlier visits')}</h4><div id="vpHist" class="small muted">…</div></div>`;
  const m = modal(j.donorName, body, [], { wide: true });
  loadPhotos(m);
  wireGallery(m);   // v0.14.6
  const mv = $('#vpMove', m); if (mv) mv.onclick = () => moveItemsDialog(d, j, its, () => { m.remove(); route(); });   // v0.15
  $$('a[href^="#/"]', m).forEach((a) => a.addEventListener('click', () => m.remove()));
  const vp = $('#vpPlay', m); if (vp) vp.onclick = () => { m.remove(); openPlayback(d, legFrom, j.doneUtc || null); };
  try {
    const h = await api(`/api/fleet/requests/${j.id}/history`);
    const rows = (h.items || []).filter((x) => x.id !== j.id);
    $('#vpHist', m).innerHTML = rows.length ? rows.map((x) => `<div class="vp-hr"><span>${esc(x.date || '')}</span><span>${tr((JOB_STATUS[x.status] || [, x.status])[1])}</span><span>${x.itemsCollected != null ? n0(x.itemsCollected) + ' ' + tr('items') : ''}${x.valueAed ? ' · ' + n0(x.valueAed) + ' AED' : ''}</span></div>`).join('') : tr('First visit to this donor.');
  } catch { $('#vpHist', m).textContent = '—'; }
}

function donorCard(j, st, stop, stops) {
  const row = (k, v) => v ? `<div class="fx-pr"><span>${esc(tr(k))}</span><b>${v}</b></div>` : '';
  const label = j.status === 'NotAvailable' ? 'Not available' : null;
  const go = mapsLink(j);
  const note = [j.outcomeNote, LANG === 'ar' ? j.outcomeNoteAr : null].filter(Boolean)[LANG === 'ar' && j.outcomeNoteAr ? 1 : 0] || j.outcomeNote;
  let out = '';
  if (st === 'collected') out = `<div class="fx-pbox ok"><b>${n0(j.itemsCollected || 0)} ${tr('items collected')}</b>${j.valueLowAed ? ` · ${n0(j.valueLowAed)} AED` : ''}${j.itemsRejected ? ` · ${n0(j.itemsRejected)} ${tr('rejected')}` : ''}</div>`;
  if (st === 'rejected') out = `<div class="fx-pbox bad"><b>${tr('Reason')}: ${esc(tr(REJECT_LABEL[j.rejectReason] || 'Not given'))}</b>${note ? `<div>${esc(note)}</div>` : ''}</div>`;
  if (st === 'moved') out = `<div class="fx-pbox info"><b>${j.rescheduleDate ? `${tr('New date')}: ${fmtDate(j.rescheduleDate + 'T08:00:00Z')}` : tr(label || 'Rescheduled')}</b>${note ? `<div>${esc(note)}</div>` : ''}</div>`;
  if (st === 'cancelled') out = `<div class="fx-pbox mute"><b>${tr('Cancelled')}</b>${note ? `<div>${esc(note)}</div>` : ''}</div>`;
  if (st === 'late') out = `<div class="fx-pbox bad"><b>${tr('Not collected by')} ${LATE_AT}</b><div>${tr('Stop')} ${stop} ${tr('of')} ${stops} ${tr('for the driver')}</div></div>`;
  if (st === 'atdonor') out = `<div class="fx-pbox info"><b>${tr(j.status === 'Loading' ? 'Loading now' : 'Waiting for the donor')}</b>${j.stageMinutes != null ? ` · ${mins(j.stageMinutes)}` : ''}</div>`;
  const times = [j.arrivedUtc ? `${tr('Arrived')} ${fmtTime(j.arrivedUtc)}` : '', j.doneUtc ? `${tr('Finished')} ${fmtTime(j.doneUtc)}` : '', j.minutesThere != null && j.doneUtc ? mins(j.minutesThere) + ' ' + tr('there') : ''].filter(Boolean).join(' · ');
  return `<div class="fx-pc" style="--c:${DONOR_STATES[st].c}">
    <div class="fx-ph"><div><small>${tr('Stop')} ${stop}/${stops}</small><h3>${esc(j.donorName)}</h3></div>${stateChip(st, label)}</div>
    ${out}
    <div class="fx-pg">
      ${row('Address', esc(j.address || '—') + (j.pinApprox ? ` <span class="chip warn small" title="${esc(tr('Placed from the address only; the first visit corrects it'))}">${tr('approx. location')}</span>` : ''))}
      ${row('Phone', j.donorPhone ? `<a href="tel:${esc(j.donorPhone)}">${esc(j.donorPhone)}</a>` : '')}
      ${row('Requested', esc(j.items || ''))}
      ${row('Driver', j.driverName ? esc(j.driverName) + (j.driverPhone ? ` · <a href="tel:${esc(j.driverPhone)}">${tr('Call')}</a>` : '') : `<span class="bad">${tr('No driver')}</span>`)}
      ${row('Van', esc(j.vehiclePlate || ''))}
      ${row('Times', times)}
      ${row('Notes', esc(j.notes || ''))}
    </div>
    <div class="fx-pphotos" data-ph="${j.id}"></div>
    ${IS_OFFICE_UI() && OPEN_ST.includes(j.status) ? `<div class="fx-pa fx-office"><button class="fx-b" data-mclose="${j.id}">${tr('Close donor')}</button><button class="fx-b bad" data-mcancel="${j.id}">${tr('Cancel donor')}</button></div>` : ''}
    <div class="fx-pa">${go ? `<a href="${esc(go)}" target="_blank" rel="noopener">${tr('Directions')}</a>` : ''}${j.dayId ? `<a href="#/fleet?t=drivers&day=${j.dayId}">${tr('Open working day')} →</a>` : `<a href="#/fleet?t=schedule">${tr('Donor list')} →</a>`}</div>
  </div>`;
}

/** Photos for a donor card: the driver's photo and photos of rejected items (rejected), or of what was collected. */
async function donorPhotos(el, j, st) {
  const box = el.querySelector(`[data-ph="${j.id}"]`);
  if (!box || !['rejected', 'collected', 'atdonor'].includes(st)) return;
  let items = [];
  try { items = await api(`/api/fleet/jobs/${j.id}/items`); } catch { /* no items */ }
  const pick = items.filter((i) => i.hasPhoto && (st === 'rejected' ? i.condition === 'Rejected' : i.condition !== 'Rejected'));
  const seen = new Set(); const shots = [];
  if (j.hasPhoto) shots.push({ src: `/api/fleet/photo/job/${j.id}`, cap: tr("Driver's photo") });
  for (const i of pick) {
    const k = phKey(i);
    if (seen.has(k)) { const sh = shots.find((x) => x.k === k); if (sh) sh.more.push(itemCap(i)); continue; }
    seen.add(k); shots.push({ k, crop: !!i.cropBox, src: `/api/fleet/photo/item/${i.id}`, cap: `${n0(i.count)} × ${i.category}`, full: itemCap(i), more: [] });
  }
  if (!shots.length) return;
  // v0.14.6: tap any photo to open them all with previous / next
  box.innerHTML = `<div class="fx-pt">${tr(st === 'rejected' ? 'Rejected items' : 'Items')} (${shots.length})</div><div class="fx-pimgs">${shots.slice(0, 6).map((s, k) => `<figure data-g="${k}" style="cursor:zoom-in"><img data-src="${s.src}${s.src.includes('/item/') ? '?thumb=1' : ''}" alt=""><figcaption>${esc(s.cap)}${k === 5 && shots.length > 6 ? ` · +${shots.length - 6}` : ''}</figcaption></figure>`).join('')}</div>`;
  loadPhotos(box);
  const list = shots.map((x) => ({ src: x.src, cap: x.full || x.cap, sub: (x.more || []).join('\n'), crop: x.crop }));
  $$('[data-g]', box).forEach((f) => f.onclick = () => openGallery(list, +f.dataset.g));
}

const localDay = (utc) => new Date(toDate(utc).getTime() + 4 * 3600000).toISOString().slice(0, 10);

/** v0.13.26 design C: map across the top with the day's numbers on it, then what needs attention, every van, today's donors,
 *  this month's costs, collections per day, drivers and the latest reports. The map and vans refresh every 20 seconds. */
async function fleetToday(box) {
  const today = dubaiToday();
  const month = today.slice(0, 8) + '01';
  const weekAgo = (() => { const d = new Date(today + 'T12:00:00'); d.setDate(d.getDate() - 6); return ymd(d); })();
  const from = weekAgo < month ? weekAgo : month;
  box.innerHTML = '<div class="fx-loading"><span class="spin"></span></div>';
  const [days, vehicles, renewals, sched, costs] = await Promise.all([
    api(`/api/fleet/days?from=${from}&to=${today}`), api('/api/fleet/vehicles?all=true'), api('/api/fleet/renewals?days=30').catch(() => []),
    api(`/api/fleet/schedule?date=${today}`).catch(() => ({ jobs: [] })), api(`/api/fleet/fleet-report?from=${month}&to=${today}`).catch(() => null)]);
  const todays = days.filter((d) => localDay(d.startUtc) === today);
  const monthDays = days.filter((d) => localDay(d.startUtc) >= month);
  const sum = (arr, k) => arr.reduce((a, d) => a + (d[k] || 0), 0);
  const monthValue = sum(monthDays, 'valueLowAed');

  // what needs the supervisor's attention
  const att = [];
  todays.filter((d) => d.status === 'Active' && d.live?.color && d.live.color !== 'green').forEach((d) => att.push({ lvl: d.live.color === 'red' ? 'bad' : 'warn', t: d.live.color === 'red' ? tr('Late or no signal') : tr('Behind plan'), s: `${d.vehicle?.plateNo || ''} · ${d.driverName || ''}${(d.live.reasons || [])[0] ? ' – ' + d.live.reasons[0] : ''}`, go: '#/fleet?t=drivers&day=' + d.id }));
  days.filter((d) => d.odometerOk === false).slice(0, 3).forEach((d) => att.push({ lvl: 'bad', t: tr('Odometer check'), s: `${d.vehicle?.plateNo || ''} · ${fmtDate(d.startUtc)} · ${n0(d.startOdometerKm)} → ${d.endOdometerKm != null ? n0(d.endOdometerKm) : '…'}`, go: '#/fleetday/' + d.id }));
  todays.forEach((d) => (d.attention || []).filter((a) => ['untested', 'waiting', 'nopin'].includes(a.kind)).forEach((a) => att.push({ lvl: 'warn', t: { untested: tr('Not tested'), waiting: tr('Waiting at donor'), nopin: tr('No map location') }[a.kind], s: `${d.driverName || ''}: ${a.text}`, go: '#/fleet?t=drivers&day=' + d.id })));
  (sched.jobs || []).filter((j) => donorState(j, today) === 'late').forEach((j) => att.push({ lvl: 'bad', t: tr('Late donor'), s: `${j.donorName} · ${j.driverName || tr('no driver')}`, go: '#/fleet?t=schedule' }));
  const resch = (sched.jobs || []).filter((j) => j.status === 'Rescheduled');
  if (resch.length) att.push({ lvl: 'warn', t: tr('Rescheduled'), s: `${resch.length} ${tr('donor(s) need a new date')}`, go: '#/fleet?t=schedule' });
  const unassigned = (sched.jobs || []).filter((j) => !j.driverId && j.status === 'Pending');
  if (unassigned.length) att.push({ lvl: 'warn', t: tr('No driver'), s: `${unassigned.length} ${tr('donor(s) today have no driver yet')}`, go: '#/fleet?t=schedule' });
  renewals.slice(0, 4).forEach((r) => att.push({ lvl: r.overdue ? 'bad' : 'info', t: r.what, s: `${r.plateNo} · ${r.due ? fmtDate(r.due) : n0(r.dueKm) + ' km'}${r.overdue ? ' · ' + tr('overdue') : ''}`, go: (r.kind === 'car' ? '#/care/' : '#/fleetvehicle/') + r.vehicleId }));   // v0.17.15: Tarahum cars open in Vehicle care

  // every van today
  const vehRow = (v) => {
    const d = todays.find((x) => x.vehicle?.id === v.id && x.status === 'Active') || todays.find((x) => x.vehicle?.id === v.id);
    let st;
    if (v.isActive === false) st = fxChip('bad', tr('Not in use'));
    else if (!d) st = fxChip('grey', tr('At base'));
    else if (d.status === 'Active') st = fxChip(d.live?.color === 'red' ? 'bad' : d.live?.color === 'yellow' ? 'warn' : 'ok', d.live?.color === 'red' ? tr('Late / no signal') : d.live?.color === 'yellow' ? tr('Behind plan') : tr('On time'));
    else st = fxChip('grey', tr('Back') + ' ' + fmtTime(d.endUtc));
    const now = !d ? (v.isActive === false ? '—' : tr('No job today')) : d.status === 'Active'
      ? (d.atDonor ? `${tr('At')} ${esc(d.atDonor)}` : d.live?.next ? `${tr(d.live.next.status === 'Pending' ? 'Driving to' : 'At')} <b>${esc(d.live.next.donorName)}</b>${legText(d.live.next) ? `<div class="small muted">${legText(d.live.next)}</div>` : ''}` : tr('All donors done'))
      : `${d.collected}/${d.jobsTotal} ${tr('donors collected')}`;
    return `<tr class="click" data-go="${d ? '#/fleet?t=drivers&day=' + d.id : '#/fleetvehicle/' + v.id}"><td><b>${esc(v.plateNo)}</b><div class="small muted">${esc(v.name || '')}</div></td><td>${d ? esc(d.driverName || '') : '—'}</td><td>${st}</td><td>${now}</td>
      <td class="num">${d ? n1(d.kmUsed) : '—'}</td><td class="num">${d ? aed(d.fuelCostAed) : '—'}</td><td>${d?.status === 'Active' && d.last ? `<span class="${d.last.minutesAgo > 10 ? 'bad' : 'ok'}">${d.last.minutesAgo < 1 ? tr('now') : n0(d.last.minutesAgo) + ' min'}</span>` : '<span class="muted">—</span>'}</td></tr>`;
  };
  const vans = vehicles.filter((v) => v.isActive !== false || todays.some((d) => d.vehicle?.id === v.id));

  // today's donors in order
  const plan = (sched.jobs || []).map((j) => `<a class="fx-plan" data-pin="${j.id}" href="${j.dayId ? '#/fleet?t=drivers&day=' + j.dayId : '#/fleet?t=schedule'}"><span class="fx-dot" style="background:${DONOR_STATES[donorState(j, today)].c}"></span><span class="fx-grow"><b>${esc(j.donorName)}</b><span class="muted small"> · ${esc(j.driverName || tr('no driver'))}</span></span>
      ${(() => { const st = donorState(j, today); return stateChip(st, j.status === 'NotAvailable' ? 'Not available' : null) + (j.doneUtc ? ' <span class="small muted">' + fmtTime(j.doneUtc) + '</span>' : ''); })()}</a>`).join('');

  // collections per day (last 7 days)
  const week = [...Array(7)].map((_, i) => { const d = new Date(today + 'T12:00:00'); d.setDate(d.getDate() - 6 + i); return ymd(d); });
  const perDay = week.map((k) => ({ k, n: days.filter((d) => localDay(d.startUtc) === k).reduce((a, d) => a + (d.collected || 0), 0) }));
  const maxDay = Math.max(1, ...perDay.map((x) => x.n));

  // drivers this month
  const drv = {};
  monthDays.forEach((d) => { const r = (drv[d.driverName || '—'] ||= { id: d.driverId, days: 0, donors: 0, items: 0, value: 0, km: 0 }); r.days++; r.donors += d.collected || 0; r.items += d.itemsCollected || 0; r.value += d.valueLowAed || 0; r.km += d.kmUsed || 0; });
  const drivers = Object.entries(drv).sort((a, b) => b[1].donors - a[1].donors);

  const ct = costs?.vehicles || [];
  const fuel = ct.reduce((a, v) => a + (v.fuel || 0), 0), allCost = ct.reduce((a, v) => a + (v.total || 0), 0), km = ct.reduce((a, v) => a + (v.km || 0), 0), cols = ct.reduce((a, v) => a + (v.collections || 0), 0);
  const recent = days.filter((d) => d.status !== 'Active').slice(0, 5);

  box.innerHTML = `
    <section class="fx-hero"><div id="lmMap"></div>
      <div class="fx-kpis" id="fxKpis"></div>
      <div class="fx-vans" id="fxVans"><div class="fx-vans-h" id="lmHead"><span class="ai-dot"></span> ${tr('Vans on the road')} <span class="small muted" id="lmAgo"></span><button type="button" class="fx-vans-x" id="fxVansX" title="${esc(tr('Hide the list'))}" aria-label="${esc(tr('Hide the list'))}">‹</button></div><div id="lmList"></div>
        <div id="lmDonor" hidden><button class="fx-back" id="lmBack">← ${tr('Vans on the road')}</button><div id="lmDonorBody"></div></div></div>
      <button class="fx-full" id="fxFull" title="${esc(tr('Full screen'))}" aria-label="${esc(tr('Full screen'))}"><svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 9V4h5M20 9V4h-5M4 15v5h5M20 15v5h-5"/></svg><span>${tr('Full screen')}</span></button>
      <div class="fx-legend" id="fxLegend"></div></section>
    <div class="fx-alerts" id="fxAlerts" aria-live="polite"></div>
    ${att.length ? `<section class="fx-card"><div class="fx-card-h"><h2>${tr('Needs your attention')} <span class="fx-count">${att.length}</span></h2></div>
      <div class="fx-att">${att.slice(0, 10).map((a) => `<a class="fx-att-i ${a.lvl}" href="${a.go}"><b>${esc(a.t)}</b><span>${esc(a.s)}</span></a>`).join('')}</div></section>` : ''}
    <div class="fx-grid3">
      <section class="fx-card fx-span2"><div class="fx-card-h"><h2>${tr('All vans today')}</h2></div><div class="table-wrap"><table class="fx-t"><thead><tr><th>${tr('Van')}</th><th>${tr('Driver')}</th><th>${tr('Status')}</th><th>${tr('Now / next')}</th><th class="num">km</th><th class="num">${tr('Fuel AED')}</th><th>${tr('Signal')}</th></tr></thead>
        <tbody>${vans.map(vehRow).join('') || `<tr><td colspan="7" class="empty">${tr('No vehicles yet.')}</td></tr>`}</tbody></table></div></section>
      <section class="fx-card"><div class="fx-card-h"><h2>${tr("Today's donors")}</h2><a class="small" href="#/fleet?t=schedule">${tr('Plan')} →</a></div>
        ${plan || `<div class="empty">${tr('No donors planned for today.')}</div>`}
        ${todays.length ? `<div class="fx-foot">${tr('Average at a donor')}: ${tr('waiting')} ${mins(sum(todays, 'waitingMinutes') / Math.max(1, sum(todays, 'collected')))} · ${tr('loading')} ${mins(sum(todays, 'loadingMinutes') / Math.max(1, sum(todays, 'collected')))}</div>` : ''}</section>
    </div>
    <div class="fx-grid3">
      <section class="fx-card"><div class="fx-card-h"><h2>${tr('Fleet costs')} · ${esc(monthLabel(today.slice(0, 7)))}</h2><a class="small" href="#/fleet?t=vehicles">${tr('Details')} →</a></div>
        <div class="fx-mini"><a href="#/fleet?t=vehicles"><span>${tr('Fuel spent')}</span><b>${n0(fuel)} <small>AED</small></b></a><a href="#/fleet?t=vehicles"><span>${tr('All costs')}</span><b>${n0(allCost)} <small>AED</small></b></a>
        <a href="#/fleet?t=vehicles"><span>${tr('Distance')}</span><b>${n0(km)} km</b></a><a href="#/fleet?t=reports"><span>${tr('Cost per collection')}</span><b>${cols ? aed(allCost / cols) : '—'} <small>AED</small></b></a></div></section>
      <section class="fx-card"><div class="fx-card-h"><h2>${tr('Donors collected per day')}</h2></div>
        <div class="fx-bars">${perDay.map((x, i) => `<a class="fx-bar" href="#/fleet?t=drivers&d=${x.k}" title="${esc(fmtDate(x.k + 'T08:00:00Z'))}"><small>${x.n || ''}</small><div style="height:${Math.round(8 + 100 * x.n / maxDay)}px" class="${i === 6 ? 'now' : ''}"></div><span>${i === 6 ? tr('Today') : new Date(x.k + 'T12:00:00').toLocaleDateString(LOCALE, { weekday: 'short' })}</span></a>`).join('')}</div></section>
      <section class="fx-card"><div class="fx-card-h"><h2>${tr('Drivers this month')}</h2></div>
        <div class="table-wrap"><table class="fx-t"><thead><tr><th>${tr('Driver')}</th><th class="num">${tr('Days')}</th><th class="num">${tr('Donors')}</th><th class="num">${tr('Value AED')}</th></tr></thead>
        <tbody>${drivers.map(([n, r]) => `<tr class="click" data-go="#/fleet?t=reports&k=days&from=${month}&to=${today}${r.id ? '&drv=' + r.id : ''}"><td>${esc(n)}</td><td class="num">${r.days}</td><td class="num">${r.donors}</td><td class="num">${n0(r.value)}</td></tr>`).join('') || `<tr><td colspan="4" class="empty">${tr('No working days this month.')}</td></tr>`}</tbody></table></div></section>
    </div>
    <section class="fx-card"><div class="fx-card-h"><h2>${tr('Latest collection reports')}</h2><a class="small" href="#/fleet?t=reports">${tr('All reports')} →</a></div>
      ${reportRows(recent)}</section>`;
  $$('[data-go]', box).forEach((r) => r.onclick = () => (location.hash = r.dataset.go));
  wireReportButtons(box);

  // live map and vans (refreshed every 20 seconds)
  const map = typeof L === 'undefined' ? null : L.map($('#lmMap'), { zoomControl: false }).setView([25.2321, 55.5612], 11);
  if (map) { L.control.zoom({ position: 'bottomleft' }).addTo(map); addBaseMap(map); }
  else $('#lmMap').innerHTML = '<div class="empty">Map unavailable.</div>';
  const marks = {}; let fitted = false;
  // v0.13.35: donor pins (colour by status), a filter by status, and an alert for each late donor
  let jobsNow = sched.jobs || [];
  const dmarks = {}; const hidden = new Set(JSON.parse(localStorage.getItem('fx-hide') || '[]'));
  const stopOf = (j) => { const mine = jobsNow.filter((x) => x.driverId === j.driverId); return [mine.indexOf(j) + 1, mine.length]; };
  // v0.17.27 (asked 28 Dec 2026): each donor pin shows the donor's name and, for a donor still to visit, how far the driver's van is and about how long it takes
  const legOf = (j, st) => {
    if (['collected', 'cancelled', 'rejected', 'moved'].includes(st) || j.lat == null) return null;
    const v = liveNow.find((d) => d.driverId === j.driverId && d.last);
    if (!v) return null;
    if (v.live?.next?.id === j.id && v.live.next.kmLeft != null) return { km: v.live.next.kmLeft, min: v.live.next.minutesLeft, plate: v.vehicle?.plateNo };
    const R = 6371, rad = (x) => x * Math.PI / 180, dLa = rad(j.lat - v.last.lat), dLo = rad(j.lng - v.last.lng);
    const a = Math.sin(dLa / 2) ** 2 + Math.cos(rad(v.last.lat)) * Math.cos(rad(j.lat)) * Math.sin(dLo / 2) ** 2;
    const km = 2 * R * Math.asin(Math.sqrt(a)) * 1.3;   // roads are about 30% longer than a straight line
    return { km, min: Math.max(1, Math.round(km / 38 * 60)), plate: v.vehicle?.plateNo, rough: true };   // about 38 km/h in the city
  };
  const donorIcon = (j, st) => {
    const [n] = stopOf(j);
    const lg = legOf(j, st);
    const name = (j.donorName || '').trim().split(/\s+/).slice(0, 2).join(' ');
    const leg = lg ? `<small>🚚 ${n1(lg.km)} km · ${lg.rough ? '≈' : ''}${n0(lg.min)} min</small>` : '';
    return L.divIcon({ className: '', iconSize: [0, 0], html: `<div class="fx-dp ${st}" style="--c:${DONOR_STATES[st].c}"><svg viewBox="0 0 32 42" aria-hidden="true"><path d="M16 1C7.7 1 1 7.6 1 15.8 1 27 16 41 16 41s15-14 15-25.2C31 7.6 24.3 1 16 1z"/></svg><span>${DONOR_STATES[st].g || n}</span><em class="${['collected', 'cancelled', 'rejected', 'moved'].includes(st) ? 'fx-done' : ''}">${esc(name)}${leg}</em></div>` });
  };

  // v0.13.36: the donor's card opens in the side panel (it was a popup, hidden under the boxes at the top)
  let picked = null, pickedSt = null;
  const showDonor = (j, force) => {
    const jj = jobsNow.find((x) => x.id === j.id) || j; const st = donorState(jj, today);
    if (!force && picked === jj.id && pickedSt === st) return;
    picked = jj.id; pickedSt = st;
    const [n, of] = stopOf(jj);
    $('#lmList').hidden = true; $('#lmHead').hidden = true; $('#lmDonor').hidden = false;
    const coming = liveNow.find((d) => d.live?.next?.id === jj.id && d.live.next.status === 'Pending');
    const body = $('#lmDonorBody'); body.innerHTML = (coming ? `<div class="fx-coming"><b>${esc(coming.vehicle?.plateNo || '')} · ${esc(coming.driverName || '')}</b> ${tr('is driving here')}${legText(coming.live.next) ? `<div>${legText(coming.live.next)}</div>` : ''}</div>` : '') + donorCard(jj, st, n, of); donorPhotos(body, jj, st);
    const reload = async () => { try { const sc = await api(`/api/fleet/schedule?date=${today}`); jobsNow = sc.jobs || []; drawDonors(); showDonor(jj, true); } catch { /* next refresh */ } };
    $('[data-mclose]', body)?.addEventListener('click', () => closeJobModal(jj, false, reload));
    $('[data-mcancel]', body)?.addEventListener('click', () => closeJobModal(jj, true, reload));
    Object.entries(dmarks).forEach(([k, mk]) => mk.getElement()?.classList.toggle('fx-picked', k === jj.id));
  };
  const closeDonor = () => { picked = null; $('#lmList').hidden = false; $('#lmHead').hidden = false; $('#lmDonor').hidden = true; Object.values(dmarks).forEach((mk) => mk.getElement()?.classList.remove('fx-picked')); };
  $('#lmBack').onclick = closeDonor;
  const openDonor = (j) => {
    const m = dmarks[j.id]; if (!m || !map) return;
    map.flyTo(m.getLatLng(), Math.max(map.getZoom(), 15), { duration: .7 });
    showDonor(j, true);
  };
  // full screen map (Esc or the button again to leave)
  const hero = $('.fx-hero', box);
  const setFull = (on) => {
    hero.classList.toggle('full', on); document.body.classList.toggle('fx-noscroll', on);
    $('#fxFull span').textContent = tr(on ? 'Exit full screen' : 'Full screen');
    setTimeout(() => map?.invalidateSize(), 50);
  };
  $('#fxFull').onclick = () => setFull(!hero.classList.contains('full'));
  // v0.17.84 (asked 31 Dec 2026): the "Vans on the road" panel can be hidden and shown again (remembered on this computer)
  const setVans = (open) => { const p = $('#fxVans'); if (!p) return; p.classList.toggle('fx-vans-closed', !open); const b = $('#fxVansX'); if (b) { b.textContent = open ? '‹' : '›'; b.title = tr(open ? 'Hide the list' : 'Show the list'); } try { localStorage.setItem('fx-vans-open', open ? '1' : '0'); } catch { } };
  setVans((() => { try { return localStorage.getItem('fx-vans-open') !== '0'; } catch { return true; } })());
  $('#fxVansX').onclick = (e) => { e.stopPropagation(); setVans($('#fxVans').classList.contains('fx-vans-closed')); };
  $('#lmHead').onclick = () => { if ($('#fxVans').classList.contains('fx-vans-closed')) setVans(true); };
  const onKey = (e) => { if (e.key === 'Escape') { if (!$('#lmDonor')?.hidden) closeDonor(); else if (hero.classList.contains('full')) setFull(false); } };
  document.addEventListener('keydown', onKey);
  // v0.17.29 (asked 28 Dec 2026, "things are overlapping"): a name tag that would cover a van or a more important tag is hidden
  // (late first, then at the donor, then the donor a van is driving to, then the nearest). Hover or tap the pin to see it.
  const declutter = () => {
    if (!map) return;
    const pr = { late: 0, atdonor: 1, waiting: 3 };
    const taken = [];
    const hit = (r) => taken.some((t) => r.left < t.right + 3 && r.right > t.left - 3 && r.top < t.bottom + 3 && r.bottom > t.top - 3);
    Object.values(marks).forEach((m) => { const c = m.getElement()?.querySelector('.fx-veh-core'); if (c) taken.push(c.getBoundingClientRect()); });
    Object.values(marks).forEach((m) => {   // van plate tags: one shown where vans stand together
      const tg = m.getElement()?.querySelector('.fx-veh-tag'); if (!tg) return;
      tg.classList.remove('fx-hid'); const r = tg.getBoundingClientRect();
      if (hit(r)) tg.classList.add('fx-hid'); else taken.push(r);
    });
    const rows = Object.entries(dmarks).filter(([, m]) => map.hasLayer(m) && m.getElement()).map(([id, m]) => {
      const j = jobsNow.find((x) => x.id === id); const st = m._st;
      const coming = liveNow.some((d) => d.live?.next?.id === id);
      return { m, el: m.getElement(), p: (pr[st] ?? 9) - (coming ? 1.5 : 0) + (j && legOf(j, st) ? Math.min(legOf(j, st).km, 99) / 100 : 0) };
    }).sort((a, b) => a.p - b.p);
    rows.forEach((r) => {   // most important first; a tag never covers a van, another tag or a more important pin
      const em = r.el.querySelector('em');
      if (em && !em.classList.contains('fx-done')) {
        em.classList.remove('fx-hid');
        const box2 = em.getBoundingClientRect();
        if (hit(box2) && picked !== r.m._jid) em.classList.add('fx-hid'); else taken.push(box2);
      }
      const pin = r.el.querySelector('svg'); if (pin) taken.push(pin.getBoundingClientRect());
    });
  };
  map?.on('zoomend moveend', () => setTimeout(declutter, 50));
  const drawDonors = () => {
    if (!map) return;
    const counts = {}; const seenIds = new Set();
    jobsNow.forEach((j) => {
      const st = donorState(j, today); counts[st] = (counts[st] || 0) + 1;
      if (j.lat == null || j.lng == null) return;
      seenIds.add(j.id);
      const show = !hidden.has(st);
      let m = dmarks[j.id];
      if (!m) {
        m = dmarks[j.id] = L.marker([j.lat, j.lng], { icon: donorIcon(j, st), riseOnHover: true, keyboard: true, title: j.donorName })
          .on('mouseover', () => m.getElement()?.querySelector('em')?.classList.remove('fx-hid'))
          .on('click', () => showDonor(j, true));
      }
      const key = st + '|' + (legOf(j, st) ? Math.round(legOf(j, st).km * 10) : '');
      if (m._st !== st || m._k !== key) { m.setIcon(donorIcon(j, st)); m._k = key; if (picked === j.id) setTimeout(() => m.getElement()?.classList.add('fx-picked')); }
      if (m._st !== st) { m._st = st; if (picked === j.id) setTimeout(() => m.getElement()?.classList.add('fx-picked')); m.setZIndexOffset(st === 'late' ? 900 : st === 'atdonor' ? 800 : st === 'waiting' ? 700 : 0); }
      m.setLatLng([j.lat, j.lng]);
      if (show && !map.hasLayer(m)) m.addTo(map); else if (!show && map.hasLayer(m)) map.removeLayer(m);
    });
    Object.keys(dmarks).forEach((k) => { if (!seenIds.has(k)) { map.removeLayer(dmarks[k]); delete dmarks[k]; } });
    Object.entries(dmarks).forEach(([k, mk]) => (mk._jid = k));
    setTimeout(declutter, 30);
    const noPin = jobsNow.filter((j) => j.lat == null).length;
    $('#fxLegend').innerHTML = Object.keys(DONOR_STATES).filter((k) => counts[k]).map((k) => `<button class="${hidden.has(k) ? 'off' : ''}" data-st="${k}" aria-pressed="${!hidden.has(k)}" style="--c:${DONOR_STATES[k].c}"><i></i>${esc(tr(DONOR_STATES[k].l))} <b>${counts[k]}</b></button>`).join('')
      + (noPin ? `<a class="fx-lg-np" href="#/fleet?t=schedule">${noPin} ${tr('without a map location')}</a>` : '');
    $$('[data-st]', $('#fxLegend')).forEach((b) => b.onclick = () => { const k = b.dataset.st; hidden.has(k) ? hidden.delete(k) : hidden.add(k); localStorage.setItem('fx-hide', JSON.stringify([...hidden])); drawDonors(); });
  };
  map?.on('zoomend', () => $('#lmMap').classList.toggle('fx-far', map.getZoom() < 13));
  // one alert per late donor (once each, until dismissed); the office sees who, where and which driver
  const lateKey = 'fx-late-' + today;
  const lateAlerts = () => {
    const done = new Set(JSON.parse(localStorage.getItem(lateKey) || '[]'));
    const late = jobsNow.filter((j) => donorState(j, today) === 'late' && !done.has(j.id));
    const box2 = $('#fxAlerts'); if (!box2) return;
    box2.innerHTML = late.slice(0, 3).map((j) => { const [n, of] = stopOf(j); return `<div class="fx-alert" role="alert">
      <div class="fx-alert-h"><span>!</span><b>${tr('Late donor')} – ${tr('not collected by')} ${LATE_AT}</b><button class="fx-x" data-dis="${j.id}" aria-label="${esc(tr('Dismiss'))}">×</button></div>
      <div class="fx-alert-b"><b>${esc(j.donorName)}</b>${j.address ? ` · ${esc(j.address)}` : ''}${j.donorPhone ? `<div><a href="tel:${esc(j.donorPhone)}">${esc(j.donorPhone)}</a></div>` : ''}
        <div class="muted">${j.driverName ? `${tr('Driver')}: ${esc(j.driverName)}${j.vehiclePlate ? ' · ' + esc(j.vehiclePlate) : ''} · ${tr('stop')} ${n}/${of}` : tr('No driver assigned')}</div>
        ${j.items ? `<div class="muted">${tr('Requested')}: ${esc(j.items)}</div>` : ''}</div>
      <div class="fx-alert-a">${j.lat != null ? `<button class="fx-b" data-show="${j.id}">${tr('Show on map')}</button>` : ''}${j.driverPhone ? `<a class="fx-b" href="tel:${esc(j.driverPhone)}">${tr('Call driver')}</a>` : ''}<button class="fx-b" data-dis="${j.id}">${tr('Dismiss')}</button></div></div>`; }).join('')
      + (late.length > 3 ? `<div class="fx-alert more"><a href="#/fleet?t=schedule">${late.length - 3} ${tr('more late donors')} →</a></div>` : '');
    $$('[data-dis]', box2).forEach((b) => b.onclick = () => { done.add(b.dataset.dis); localStorage.setItem(lateKey, JSON.stringify([...done])); lateAlerts(); });
    $$('[data-show]', box2).forEach((b) => b.onclick = () => { const j = jobsNow.find((x) => x.id === b.dataset.show); if (j) { $('#lmMap').scrollIntoView({ behavior: 'smooth', block: 'center' }); openDonor(j); } });
  };
  $$('[data-pin]', box).forEach((a) => a.onclick = (e) => { const j = jobsNow.find((x) => x.id === a.dataset.pin); if (j?.lat != null && map) { e.preventDefault(); $('#lmMap').scrollIntoView({ behavior: 'smooth', block: 'center' }); openDonor(j); } });
  const icon = (d) => {
    const c = LIVE_COLOR[d.live?.color || 'green'];
    const h = d.live?.heading;
    return L.divIcon({ className: '', iconSize: [0, 0], html: `<div class="fx-veh"><div class="fx-veh-core" style="background:${c}">${h != null ? `<svg viewBox="0 0 24 24" style="transform:rotate(${h}deg)"><path d="M12 3l6 16-6-3-6 3z" fill="#fff"/></svg>` : ''}</div>
      <div class="fx-veh-tag">${esc(d.vehicle?.plateNo || '')} · ${esc((d.driverName || '').split(' ')[0])}${d.last?.source === 'tracker' ? ' · 🛰' : ''}</div></div>` });
  };
  const glide = (m, to) => { const f = m.getLatLng(); const t0 = performance.now(); const step = (t) => { const k = Math.min(1, (t - t0) / 1200); m.setLatLng([f.lat + (to[0] - f.lat) * k, f.lng + (to[1] - f.lng) * k]); if (k < 1) requestAnimationFrame(step); }; requestAnimationFrame(step); };
  let liveNow = [];
  const draw = (live) => {
    liveNow = live;
    const all = todays.length ? todays : live;
    const done = all.reduce((a, d) => a + (d.collected || 0), 0), totalJobs = Math.max(all.reduce((a, d) => a + (d.jobsTotal || 0), 0), (sched.jobs || []).length);
    const late = live.filter((d) => d.live?.color && d.live.color !== 'green').length;
    const lateN = jobsNow.filter((j) => donorState(j, today) === 'late').length;
    $('#fxKpis').innerHTML = `<a class="fx-kpi" href="#/fleet?t=drivers"><span>${tr('Vans out')}</span><b>${live.length}</b><em class="${late ? 'warn' : 'ok'}">● ${late ? late + ' ' + tr('need attention') : tr('all on time')}</em></a>
      <a class="fx-kpi" href="#/fleet?t=schedule"><span>${tr('Donors collected')}</span><b>${done}<small>/${totalJobs}</small></b><i><s style="width:${totalJobs ? Math.round(100 * done / totalJobs) : 0}%"></s></i>${lateN ? `<em class="bad">● ${lateN} ${tr('late')}</em>` : ''}</a>
      <a class="fx-kpi" href="#/fleet?t=drivers"><span>${tr('Items today')}</span><b>${n0(all.reduce((a, d) => a + (d.itemsCollected || 0), 0))}</b><em>${n0(all.reduce((a, d) => a + (d.itemsRejected || 0), 0))} ${tr('rejected')}</em></a>
      <a class="fx-kpi hi" href="#/fleet?t=reports&k=summary"><span>${tr('Value this month')}</span><b>${monthValue >= 10000 ? n1(monthValue / 1000) + 'k' : n0(monthValue)}</b><em>${tr('AED, estimated')}</em></a>`;
    $('#lmList').innerHTML = live.length ? [...live].sort((a, b) => ({ red: 0, yellow: 1 }[a.live?.color] ?? 2) - ({ red: 0, yellow: 1 }[b.live?.color] ?? 2)).map((d) => `<div class="fx-van" data-fly="${d.id}">
        <div class="fx-van-h"><b>${esc(d.vehicle?.plateNo || '')}</b> ${fxChip(d.live?.color === 'red' ? 'bad' : d.live?.color === 'yellow' ? 'warn' : 'ok', d.live?.color === 'red' ? tr('Late') : d.live?.color === 'yellow' ? tr('Behind') : tr('On time'))}${d.live?.atOffice ? ' ' + fxChip('info', '🏢 ' + tr('At the office')) : ''}</div>
        <div class="small">${esc(d.driverName || '')} · ${d.live?.next ? `${tr(d.live.next.status === 'Pending' ? 'driving to' : 'at')} <b>${esc(d.live.next.donorName)}</b>` : tr('all donors done')}</div>${legText(d.live?.next) ? `<div class="fx-leg">→ ${legText(d.live.next)}</div>` : ''}
        <div class="small muted">${d.jobsDone}/${d.jobsTotal} ${tr('donors')} · ${d.last ? (d.last.minutesAgo < 1 ? tr('just now') : n0(d.last.minutesAgo) + ' min ago') : '—'}</div>
        <div class="fx-van-a">${d.driverPhone ? `<a href="tel:${esc(d.driverPhone)}">${tr('Call')}</a>` : ''}<a href="#/fleet?t=drivers&day=${d.id}">${tr('Open day')} →</a></div></div>`).join('')
      : `<div class="small muted" style="padding:6px 2px">${tr('No vehicle is out right now.')}</div>`;
    $$('[data-fly]', box).forEach((c) => c.onclick = (e) => { if (e.target.closest('a')) return; const m = marks[c.dataset.fly]; if (m && map) map.flyTo(m.getLatLng(), 15, { duration: .8 }); });
    if (!map) return;
    const seen = new Set();
    live.filter((d) => d.last).forEach((d) => {
      seen.add(d.id); const pos = [d.last.lat, d.last.lng];
      if (marks[d.id]) { marks[d.id].setIcon(icon(d)); glide(marks[d.id], pos); }
      else marks[d.id] = L.marker(pos, { icon: icon(d), zIndexOffset: 5000 }).addTo(map).on('click', () => (location.hash = '#/fleet?t=drivers&day=' + d.id));   // v0.17.29: vans always above the donor pins
      if (marks[d.id]._next) { map.removeLayer(marks[d.id]._next); marks[d.id]._next = null; }
      const nx = d.live?.next;
      if (nx?.lat != null && nx.status === 'Pending') marks[d.id]._next = L.polyline([pos, [nx.lat, nx.lng]], { color: LIVE_COLOR[d.live.color], weight: 3, opacity: .8, dashArray: '6 8' }).addTo(map);
    });
    Object.keys(marks).forEach((k) => { if (!seen.has(k)) { if (marks[k]._next) map.removeLayer(marks[k]._next); map.removeLayer(marks[k]); delete marks[k]; } });
    setTimeout(declutter, 1300);   // after the vans have glided to their place
    const pts = live.filter((d) => d.last).map((d) => [d.last.lat, d.last.lng]);
    const wide = window.innerWidth > 980, rtl = document.documentElement.dir === 'rtl';
    drawDonors();
    pts.push(...jobsNow.filter((j) => j.lat != null).map((j) => [j.lat, j.lng]));
    if (!fitted && pts.length) { map.fitBounds(pts, { paddingTopLeft: [wide && !rtl ? 420 : 40, 60], paddingBottomRight: [wide && rtl ? 420 : 40, 60].map((x, i) => i === 0 && wide ? Math.max(x, 320) : x), maxZoom: 14 }); fitted = true; }
  };
  // v0.17.82 (asked 31 Dec 2026): every vehicle with a Falcon tracker is on the map at its real position - vans, cars and other trackers,
  // working, idle or off (grey = parked, green = engine on, red = no signal for a day). Working vans keep their own marker above.
  const fmarks = {};
  const fAgo = (m) => m == null ? '—' : m < 1 ? tr('just now') : m < 60 ? `${n0(m)} min ${tr('ago')}` : m < 48 * 60 ? `${n0(m / 60)} h ${tr('ago')}` : `${n0(m / 1440)} ${tr('days ago')}`;
  const fIcon = (v) => {
    const silent = v.minutesAgo == null || v.minutesAgo > 24 * 60;
    const c = silent ? '#dc2626' : v.ignition ? '#16a34a' : '#64748b';
    return L.divIcon({ className: '', iconSize: [0, 0], html: `<div class="fx-veh"><div class="fx-veh-core" style="background:${c};width:18px;height:18px;border:3px solid #fff"></div><div class="fx-veh-tag" style="background:#334155">${esc(v.plate)}</div></div>` });
  };
  const loadFalcon = async () => {
    if (!map) return;
    let r; try { r = await api('/api/falcon/map'); } catch { return; }
    const onDay = new Set(liveNow.map((d) => d.vehicle?.id).filter(Boolean));
    const keep = new Set();
    r.vehicles.filter((v) => !onDay.has(v.id)).forEach((v) => {
      keep.add(v.id); const pos = [v.lat, v.lng];
      const tip = `<b>${esc(v.plate)}</b> ${esc(v.name || '')} <span class="muted">${v.kind === 'car' ? tr('Tarahum car') : v.kind === 'van' ? tr('Fleet') : ''}</span><br>${v.ignition ? tr('Engine on') : tr('Parked')}${v.speedKmh ? ' · ' + n0(v.speedKmh) + ' km/h' : ''}<br>${esc((v.place || '').split(',').slice(0, 2).join(','))}<br><span class="muted">🛰 ${tr('last signal')} ${fAgo(v.minutesAgo)}</span>`;
      if (fmarks[v.id]) { fmarks[v.id].setIcon(fIcon(v)); fmarks[v.id].setLatLng(pos); fmarks[v.id].setPopupContent(tip); }
      else fmarks[v.id] = L.marker(pos, { icon: fIcon(v), zIndexOffset: 3000 }).addTo(map).bindPopup(tip);
    });
    Object.keys(fmarks).forEach((k) => { if (!keep.has(k)) { map.removeLayer(fmarks[k]); delete fmarks[k]; } });
  };
  let last = Date.now();
  const load = async () => {
    try {
      const [live, sc] = await Promise.all([api('/api/fleet/live'), api(`/api/fleet/schedule?date=${today}`).catch(() => null)]);
      if (sc) jobsNow = sc.jobs || [];
      draw(live); last = Date.now(); lateAlerts();
    } catch { /* keep the last picture */ }
  };
  await load();
  loadFalcon();
  const ftick = setInterval(() => { if (!document.body.contains(box)) { clearInterval(ftick); return; } loadFalcon(); }, 20000);
  const tick = setInterval(() => { if (!document.body.contains(box)) { clearInterval(tick); clearInterval(ago); document.removeEventListener('keydown', onKey); document.body.classList.remove('fx-noscroll'); return; } load(); if (picked) { const j = jobsNow.find((x) => x.id === picked); if (j) showDonor(j); } }, 20000);
  setTimeout(lateAlerts, 0);
  const ago = setInterval(() => { const e = $('#lmAgo'); if (e) e.textContent = `· ${tr('updated')} ${Math.round((Date.now() - last) / 1000)} s`; }, 1000);
}

/** The list of working days with their report buttons (View opens a popup on the same page; PDF downloads). */
function reportRows(list) {
  if (!list.length) return `<div class="empty">${tr('No finished working days in this period.')}</div>`;
  return `<div class="table-wrap"><table class="fx-t"><thead><tr><th>${tr('Date')}</th><th>${tr('Driver · van')}</th><th>${tr('Time')}</th><th class="num">km</th><th class="num">${tr('Donors')}</th><th class="num">${tr('Items')}</th><th class="num">${tr('Value AED')}</th><th class="num">${tr('Report')}</th></tr></thead><tbody>
    ${list.map((d) => `<tr class="click" ${d.status === 'Active' ? `data-go="#/fleet?t=drivers&day=${d.id}"` : `data-row="${d.id}"`}><td>${fmtDate(d.startUtc)}</td><td><b>${esc(d.driverName || '')}</b> <span class="muted">· ${esc(d.vehicle?.plateNo || '')}</span></td><td>${fmtTime(d.startUtc)} – ${d.endUtc ? fmtTime(d.endUtc) : '…'}</td>
      <td class="num${d.odometerOk === false ? ' bad' : ''}">${n1(d.kmUsed)}</td><td class="num">${d.collected}/${d.jobsTotal}</td><td class="num">${n0(d.itemsCollected)}</td><td class="num">${n0(d.valueLowAed)}</td>
      <td class="num">${d.status === 'Active' ? fxChip('warn', tr('On the road')) : `<span class="fx-btns"><button class="fx-b" data-view="${d.id}" data-name="${esc(repNameOf(d))}">${tr('View')}</button><button class="fx-b pri" data-pdf="${d.id}" data-name="${esc(repNameOf(d))}">PDF</button><button class="fx-b xl" data-xlsx="${d.id}" data-name="${esc(repNameOf(d))}">Excel</button></span>`}</td></tr>`).join('')}
    </tbody></table></div>`;
}
const repNameOf = (d) => `${fmtDate(d.startUtc)} ${d.vehicle?.plateNo || ''} ${d.driverName || ''}`;
function wireReportButtons(root) {
  $$('[data-row]', root).forEach((r) => r.onclick = () => openReport(r.dataset.row, undefined, $('[data-view]', r)?.dataset.name || ''));
  $$('tr[data-go]', root).forEach((r) => r.onclick = () => (location.hash = r.dataset.go));
  $$('[data-view]', root).forEach((b) => b.onclick = (e) => { e.stopPropagation(); openReport(b.dataset.view, undefined, b.dataset.name || ''); });
  $$('[data-pdf]', root).forEach((b) => b.onclick = (e) => { e.stopPropagation(); downloadReport(b.dataset.pdf, LANG === 'ar' ? 'ar' : 'en', b.dataset.name, b); });
  $$('[data-xlsx]', root).forEach((b) => b.onclick = (e) => { e.stopPropagation(); downloadReport(b.dataset.xlsx, LANG === 'ar' ? 'ar' : 'en', b.dataset.name, b, 'xlsx'); });
}

/** v0.13.27: the day's report opens as a popup on the same page (English / Arabic), with PDF and Excel downloads. */
function openReport(dayId, lang, name = '') {
  return docView({ title: tr('Collection report'), langs: true, lang,
    view: (l) => ({ url: `/api/fleet/days/${dayId}/report?lang=${l}` }),
    pdf: (l) => reportFile(dayId, l, name, 'pdf'), xlsx: (l) => reportFile(dayId, l, name, 'xlsx') });
}
async function reportFile(dayId, lang, name, fmt) {
  const file = `Collection report ${name || ''} ${lang === 'ar' ? 'AR' : 'EN'}.${fmt}`;
  if (fmt === 'xlsx') return { blob: await fetchBlob(`/api/fleet/days/${dayId}/report/xlsx?lang=${lang}`), name: file };
  return { blob: await pdfOr(async () => { const r = await api(`/api/fleet/days/${dayId}/report?lang=${lang}`, { method: 'POST' }); return fetchBlob(`/api/fleet/reports/${r.id}/file`); },
    () => fetchBlob(`/api/fleet/days/${dayId}/report?lang=${lang}`)), name: file };
}
async function downloadReport(dayId, lang, name, btn, fmt = 'pdf') {
  await runBusy(btn, async () => { const f = await reportFile(dayId, lang, name, fmt); saveBlob(f.blob, f.name); });
}

// ---------------------------------------------------------------- drivers at work (design C, agreed 21 Dec 2026)
async function fleetDrivers(box, q) {
  const date = q.get('d') || dubaiToday();
  box.innerHTML = '<div class="fx-loading"><span class="spin"></span></div>';
  const days = await api(`/api/fleet/days?from=${date}&to=${date}`);
  const pick = q.get('day') || days.find((d) => d.status === 'Active')?.id || days[0]?.id;
  const out = days.filter((d) => d.status === 'Active').length;
  box.innerHTML = `${driversSwitch('today')}<div class="fx-sub"><div><b>${days.length}</b> ${tr('driver(s) at work')} · ${out} ${tr('out')}, ${days.length - out} ${tr('back')}</div>
      <label class="small muted">${tr('Day')} <input type="date" id="fxD" value="${date}"></label></div>
    <div class="fx-drivers">${days.map((d) => {
      const pct = d.jobsTotal ? Math.round(100 * d.jobsDone / d.jobsTotal) : (d.status === 'Active' ? 0 : 100);
      const col = d.status !== 'Active' ? '#16a34a' : LIVE_COLOR[d.live?.color || 'green'];
      const chip = d.status !== 'Active' ? fxChip('grey', tr('Back') + ' ' + fmtTime(d.endUtc)) : fxChip(d.live?.color === 'red' ? 'bad' : d.live?.color === 'yellow' ? 'warn' : 'ok', d.live?.color === 'red' ? tr('Late / no signal') : d.live?.color === 'yellow' ? tr('Behind plan') : tr('On time'));
      const ini = (d.driverName || '?').split(' ').filter(Boolean).slice(0, 2).map((w) => w[0]).join('');
      return `<button class="fx-drv${d.id === pick ? ' on' : ''}" data-day="${d.id}"><div class="fx-drv-h"><span class="fx-av">${esc(ini)}</span><span class="fx-grow"><b>${esc(d.driverName || '')}</b><span class="small muted">${esc(d.vehicle?.plateNo || '')} ${esc(d.vehicle?.name || '')} · ${d.helpers.length} ${tr('helper(s)')}</span></span>${chip}</div>
        <i class="fx-prog"><s style="width:${pct}%;background:${col}"></s></i>
        <div class="fx-drv-f"><span>${d.jobsDone}/${d.jobsTotal} ${tr('donors')}</span><span>${n0(d.itemsCollected)} ${tr('items')}</span><span>${tr('Out')} ${fmtTime(d.startUtc)}</span></div></button>`;
    }).join('') || `<div class="fx-card empty">${tr('Nobody started a working day on this date.')}</div>`}</div>
    <div id="fxDay"></div>`;
  wireDriversSwitch(box);
  $('#fxD', box).onchange = (e) => (location.hash = '#/fleet?t=drivers&d=' + e.target.value);
  $$('[data-day]', box).forEach((b) => b.onclick = () => (location.hash = `#/fleet?t=drivers&d=${date}&day=${b.dataset.day}`));
  if (pick) await driverDay($('#fxDay', box), pick);
}

/** One driver's day for the supervisor: actions, numbers, timeline, route, odometer photos, what to check and the items. */
async function driverDay(el, id) {
  el.innerHTML = '<div class="fx-loading"><span class="spin"></span></div>';
  const d = await api('/api/fleet/days/' + id);
  const items = d.items || [];
  const live = d.status === 'Active';
  // the timeline: leaving base, each donor and each stop that was not at a donor, in time order
  const ev = [{ t: d.startUtc, kind: 'base', ic: 'base', html: `<b>${tr('Left base')}</b><div class="small muted">${tr('Odometer')} ${n0(d.startOdometerKm)}${d.aiStartStatus === 'Match' ? ' · ✓' : d.aiStartStatus ? ' · ' + tr('check photo') : ''}</div>` }];
  // v0.13.45: donors closed without any visit (cancelled, not available...) are listed apart, not in the time order
  const unvisited = d.jobs.filter((j) => !j.arrivedUtc && !['Pending', 'Arrived', 'Loading'].includes(j.status));
  d.jobs.filter((j) => !unvisited.includes(j)).forEach((j) => {
    const doneish = !['Pending'].includes(j.status);
    const col = { Collected: 'ok', Rejected: 'bad', Cancelled: 'bad', Rescheduled: 'warn', NotAvailable: 'warn', Arrived: 'now', Loading: 'now' }[j.status] || 'plan';
    const vals = j.status === 'Collected' ? ` · ${n0(j.itemsCollected)} ${tr('items')} · ${n0(j.valueLowAed)} AED` : '';
    ev.push({ t: j.arrivedUtc || j.doneUtc || null, kind: col, ic: JOB_ICON[j.status] || 'donor', html: `<button class="fx-dn" data-visit="${j.id}">${esc(j.donorName)}</button> ${doneish ? fxChip(col === 'now' ? 'pri' : col === 'plan' ? 'grey' : col, tr((JOB_STATUS[j.status] || [, j.status])[1])) : ''}
      ${j.address ? `<div class="small muted">${esc(j.address)}</div>` : ''}
      ${j.arrivedPressedUtc ? `<div class="small warn">${fxIc('warn', 12)} ${tr('"Arrived" tapped early at')} ${fmtTime(j.arrivedPressedUtc)}</div>` : ''}
      ${j.arrivedUtc ? `<div class="small">${tr('Arrived')} ${fmtTime(j.arrivedUtc)}${j.doneUtc ? ` → ${tr('finished')} ${fmtTime(j.doneUtc)}` : ''} · ${tr('waiting')} ${mins(j.waitingMinutes)} · ${tr('loading')} ${mins(j.loadingMinutes)}${j.callCount ? ` · ${j.callCount} ${tr('calls')}` : ''}${vals}</div>` : `<div class="small muted">${live && d.current?.id === j.id ? tr('On the way') : tr('Planned')}</div>`}
      ${noteOf(j) ? `<div class="fx-quote">“${esc(noteOf(j))}”</div>` : ''}` });
  });
  // v0.17.52: stops seen by the van's GPS tracker that were not at a donor, the yard or a fuel station
  (d.trackerStops || []).filter((s) => s.kind === 'other' && s.minutes >= 10).forEach((s) => ev.push({ t: s.arrivalUtc, kind: 'warn', ic: 'stop', html: `<b>📡 ${tr('Stop not at a donor')}</b> ${fxChip('warn', mins(s.minutes))}<div class="small muted">${esc((s.place || '').split(',').slice(0, 3).join(','))} · ${fmtTime(s.arrivalUtc)} – ${s.departUtc ? fmtTime(s.departUtc) : '…'}${s.lat ? ` · <a href="https://www.google.com/maps?q=${s.lat},${s.lng}" target="_blank" rel="noopener">${tr('map')}</a>` : ''}</div>` }));
  (d.stops || []).filter((s) => s.unplanned).forEach((s) => ev.push({ t: s.fromUtc, kind: 'warn', ic: 'stop', html: `<b>${tr('Unexplained stop')}</b> ${fxChip('warn', mins(s.minutes))}<div class="small muted">${tr('Van did not move')} ${fmtTime(s.fromUtc)} – ${fmtTime(s.toUtc)} · <a href="https://www.google.com/maps?q=${s.lat},${s.lng}" target="_blank" rel="noopener">${tr('map')}</a></div>` }));
  // v0.14.4: back to the office to unload (van full) - its own trip
  (d.unloads || []).forEach((u) => ev.push({ t: u.startUtc, kind: u.stage === 'Done' ? 'unl' : 'now', ic: 'unload', html: `<b>${tr('Back to the office to unload')}</b> ${u.reason === 'VehicleFull' ? fxChip('warn', tr('Van full')) : ''}${u.stage !== 'Done' ? ' ' + fxChip('pri', tr(u.stage === 'Driving' ? 'Driving' : 'Unloading')) : ''}
      <div class="small">${tr('Left')} ${fmtTime(u.startUtc)}${u.arrivedUtc ? ` → ${tr('at the office')} ${fmtTime(u.arrivedUtc)}${u.arrivedAuto ? ' (GPS)' : ''}` : ''}${u.doneUtc ? ` → ${tr('unloaded')} ${fmtTime(u.doneUtc)}` : ''}</div>
      <div class="small muted">${tr('Drive')} ${mins(u.driveMinutes)}${u.unloadMinutes != null ? ` · ${tr('unloading')} ${mins(u.unloadMinutes)}` : ''} · ${n1(u.km ?? u.plannedKm)} km${u.fuelAed != null ? ` · ${aed(u.fuelAed)} AED` : ''}</div>` }));
  if (d.endUtc) ev.push({ t: d.endUtc, kind: 'base', ic: 'base', html: `<b>${tr('Back at base')}</b><div class="small muted">${tr('Odometer')} ${d.endOdometerKm != null ? n0(d.endOdometerKm) : '…'}</div>` });
  const timed = ev.filter((e) => e.t).sort((a, b) => new Date(a.t) - new Date(b.t)), later = ev.filter((e) => !e.t);
  const checks = [...(d.attention || []).map((a) => a.text)];
  if (d.odometerOk === false) checks.push(tr('Odometer readings do not match the distance driven'));
  if ((d.unplannedStops || 0) > 0) checks.push(`${d.unplannedStops} ${tr('unexplained stop(s)')} (${mins(d.unplannedMinutes)})`);
  const shownPhoto = new Set();
  el.innerHTML = `<section class="fx-card fx-day">
    <div class="fx-day-h"><div><h2>${esc(d.driverName)}${LANG === 'ar' ? '' : "'s day"}</h2><div class="muted small">${esc(d.vehicle?.plateNo || '')} ${esc(d.vehicle?.name || '')} · ${tr('helpers')}: ${d.helpers.map((h) => esc(h.name)).join(', ') || tr('none')}${d.driverPhone ? ` · <bdi dir="ltr">${esc(d.driverPhone)}</bdi>` : ''}</div></div>
      <div class="fx-btns">${d.driverPhone ? `<a class="fx-b" href="tel:${esc(d.driverPhone)}">${tr('Call driver')}</a>` : ''}<a class="fx-b" href="#/fleetday/${d.id}">${tr('All details')}</a>${live ? '' : `<button class="fx-b" data-view="${d.id}" data-name="${esc(repNameOf(d))}">${tr('View report')}</button><button class="fx-b pri" data-pdf="${d.id}" data-name="${esc(repNameOf(d))}">PDF</button><button class="fx-b xl" data-xlsx="${d.id}" data-name="${esc(repNameOf(d))}">Excel</button>`}</div></div>
    <div class="fx-tiles">
      <a href="#" data-scroll="fxTl"><span>${tr('Out – in')}</span><b>${fmtTime(d.startUtc)} – ${d.endUtc ? fmtTime(d.endUtc) : '…'}</b><em>${mins(d.totalMinutes)}</em></a>
      <a href="#" data-scroll="fxOdo" class="${d.odometerOk === false ? 'warn' : ''}"><span>${tr('Distance')}</span><b>${n1(d.kmUsed)} km</b><em>${n0(d.startOdometerKm)} → ${d.endOdometerKm != null ? n0(d.endOdometerKm) : '…'}</em></a>
      <a href="#" data-scroll="fxTl"><span>${tr('At donors')}</span><b>${mins((d.waitingMinutes || 0) + (d.loadingMinutes || 0))}</b><em>${d.calls ?? 0} ${tr('calls')}</em></a>
      <a href="#" data-scroll="fxMap" class="${(d.unplannedStops || 0) > 0 ? 'warn' : ''}"><span>${tr('Unexplained stops')}</span><b>${d.unplannedStops ?? 0}</b><em>${mins(d.unplannedMinutes)}</em></a>
      ${(d.unloadTrips || 0) > 0 ? `<a href="#" data-scroll="fxTl"><span>${tr('Unload trips')}</span><b>${d.unloadTrips}</b><em>${n1(d.unloadKm)} km · ${mins(d.unloadMinutes)}</em></a>` : ''}
      <a href="#/fleetday/${d.id}"><span>${tr('Fuel (est.)')}</span><b>${n1(d.litres)} L</b><em>${aed(d.fuelCostAed)} AED</em></a>
      <a href="#" data-scroll="fxItems" class="hi"><span>${tr(live ? 'Value so far' : 'Value collected')}</span><b>${n0(d.valueLowAed)}</b><em>AED · ${n0(d.itemsCollected)} ${tr('items')}</em></a></div>
    <div class="fx-day-g"><div id="fxTl"><h3>${tr('Timeline')}</h3><div class="fx-tl">
      ${timed.map((e) => `<div class="fx-tl-i ${e.kind}"><time>${fmtTime(e.t)}</time><i>${fxIc(e.ic || 'donor', 13)}</i><div>${e.html}</div></div>`).join('')}
      ${live && d.unload ? `<div class="fx-tl-i now"><time>${tr('Now')}</time><i>${fxIc('unload', 13)}</i><div><b>${tr(d.unload.stage === 'Driving' ? 'Going to the office to unload' : 'Unloading at the office')}</b>${d.unload.kmLeft != null ? `<div class="fx-leg">${n1(d.unload.kmLeft)} km · ${mins(d.unload.minutesLeft)} ${tr('left')}</div>` : ''}</div></div>` : ''}
      ${live && !d.unload ? `<div class="fx-tl-i now"><time>${tr('Now')}</time><i>${fxIc(d.current ? ({ Waiting: 'wait', Loading: 'load' }[d.current.stage] || 'van') : 'ok', 13)}</i><div><b>${d.current ? `${{ Driving: tr('Driving to'), Nearby: tr('Nearby'), Waiting: tr('Waiting at'), Loading: tr('Loading at') }[d.current.stage] || ''} ${esc(d.current.donorName)}` : tr('All donors done')}</b>${legText(d.live?.next) ? `<div class="fx-leg">${legText(d.live.next)}</div>` : ''}</div></div>` : ''}
      ${later.length ? `<div class="fx-tl-h">${tr('Still to visit')} (${later.length})</div>` : ''}
      ${later.map((e) => `<div class="fx-tl-i plan"><time>${tr('later')}</time><i>${fxIc('donor', 13)}</i><div>${e.html}</div></div>`).join('')}</div>
      ${unvisited.length ? `<h3 style="margin-top:18px">${tr('Closed without a visit')} (${unvisited.length})</h3><div class="fx-cl">${unvisited.map((j) => `<div class="fx-cl-i">
        <div><b>${esc(j.donorName)}</b> ${fxChip(j.status === 'Rescheduled' || j.status === 'NotAvailable' ? 'warn' : 'bad', tr((JOB_STATUS[j.status] || [, j.status])[1]))}${j.address ? ` <span class="small muted">${esc(j.address)}</span>` : ''}</div>
        <div class="small muted">${j.doneUtc ? fmtTime(j.doneUtc) : ''}${j.rescheduleDate ? ` · ${tr('New date')}: ${esc(j.rescheduleDate)}` : ''}</div>
        ${noteOf(j) ? `<div class="fx-quote">“${esc(noteOf(j))}”</div>` : ''}</div>`).join('')}</div>` : ''}</div>
      <div class="fx-side"><div class="fx-maphead"><button class="primary sm" id="fxPlay">▶ ${tr('Play the day')}</button></div><div id="fxMap"></div>
        <div class="fx-odo" id="fxOdo"><h3>${tr('Odometer photos')}</h3><div>${d.hasStartPhoto ? `<img data-src="/api/fleet/photo/start/${d.id}" data-odo="start" alt="${esc(tr('Odometer out'))}">` : `<span>${tr('Out')} – ${tr('no photo')}</span>`}${d.hasEndPhoto ? `<img data-src="/api/fleet/photo/end/${d.id}" data-odo="end" alt="${esc(tr('Odometer in'))}">` : `<span>${tr('In')} – ${tr(live ? 'not yet' : 'no photo')}</span>`}</div></div>
        ${checks.length ? `<div class="fx-check"><b>${tr('To check')}</b>${checks.map((c) => `<div>${esc(c)}</div>`).join('')}</div>` : `<div class="fx-ok">✓ ${tr('Nothing to check')}</div>`}</div></div>
    <h3 id="fxItems">${tr('Items collected')}${live ? ' ' + tr('so far') : ''}</h3>
    ${items.length ? `<div class="table-wrap"><table class="fx-t"><thead><tr><th style="width:70px">${tr('Photo')}</th><th>${tr('Item')}</th><th>${tr('Donor')}</th><th class="num">${tr('Qty')}</th><th>${tr('Condition')}</th><th class="num">${tr('Value AED')}</th></tr></thead><tbody>
      ${items.map((i) => { const first = i.hasPhoto && !shownPhoto.has(phKey(i)) && (shownPhoto.add(phKey(i)), true); const cat = LANG === 'ar' && i.categoryAr ? i.categoryAr : i.category;
        const low = i.suggestReject && i.condition !== 'Rejected';
        const cond = (low ? `<span class="fx-low-c">${fxIc('warn', 12)} ${tr('Condition')} ${n0(i.aiScore)}% – ${tr('check')}</span> ` : '') + (i.condition === 'Rejected' ? fxChip('bad', tr('Rejected')) : fxChip(i.isElectrical && i.workingStatus !== 'Works' ? 'warn' : 'ok', tr(i.condition) + (i.isElectrical ? ' · ' + (i.workingStatus === 'Works' ? tr('works') : i.workingStatus === 'NotWorking' ? tr('not working') : tr('not tested')) : '')));
        return `<tr class="${low ? 'fx-low' : ''}"><td>${first ? `<img class="fx-th" data-src="/api/fleet/photo/item/${i.id}?thumb=1" data-big="${i.id}" data-ph="${phKey(i)}" data-crop="${i.cropBox ? 1 : 0}" data-cap="${esc(itemCap(i))}" alt="">` : i.hasPhoto ? `<span class="fx-th2" title="${esc(tr('Also on the photo above'))}"><img class="fx-th dim" data-src="/api/fleet/photo/item/${i.id}?thumb=1" data-big="${i.id}" data-ph="${phKey(i)}" data-crop="${i.cropBox ? 1 : 0}" data-cap="${esc(itemCap(i))}" alt=""><em>${tr('same photo')} ↑</em></span>` : ''}</td>
        <td><b>${i.category === 'Item' && i.aiScore == null ? (i.aiGaveUp ? tr('Could not be recognised') : tr('Waiting for Tarahum AI')) : esc(cat)}</b>${i.brand && i.brand !== 'Unknown' ? ` <span class="fx-brand">${esc(i.brand)}</span>` : ''}<div class="small muted">${esc((LANG === 'ar' && i.descriptionAr ? i.descriptionAr : i.description || '').replace(/^Closest match:\s*/i, ''))}</div></td>
        <td>${esc(d.jobs.find((j) => j.id === i.jobId)?.donorName || '')}${i.dupOfId ? `<div class="fx-dup">${fxIc('warn', 12)} ${tr('Looks like the same item as')} ${esc((items.find((o) => o.id === i.dupOfId) || {}).category || tr('another photo'))}
          <div><button class="fx-b" data-dup="${i.id}" data-same="1">${tr('Same item – remove this')}</button><button class="fx-b" data-dup="${i.id}" data-same="0">${tr('Different – keep both')}</button></div></div>` : ''}</td><td class="num">${n0(i.count)}</td><td>${cond}</td><td class="num">${i.condition === 'Rejected' ? '—' : n0(i.valueLowAed)}</td></tr>`; }).join('')}
    </tbody></table></div>` : `<div class="empty">${tr('No item photos yet.')}</div>`}</section>`;
  loadPhotos(el);
  wireReportButtons(el);
  $$('[data-scroll]', el).forEach((a) => a.onclick = (e) => { e.preventDefault(); const t = document.getElementById(a.dataset.scroll); if (t) { t.scrollIntoView({ behavior: 'smooth', block: 'center' }); t.classList.remove('fx-flash'); void t.offsetWidth; t.classList.add('fx-flash'); } });
  wireGallery(el);   // v0.14.6
  $$('[data-visit]', el).forEach((b) => b.onclick = () => openVisit(d, b.dataset.visit));
  const pbBtn = $('#fxPlay', el); if (pbBtn) pbBtn.onclick = () => openPlayback(d);
  $$('[data-dup]', el).forEach((b) => b.onclick = async () => { b.disabled = true; try { await api(`/api/fleet/items/${b.dataset.dup}/duplicate`, { method: 'POST', body: { same: b.dataset.same === '1' } }); toast(tr('Saved')); route(); } catch (e) { fail(e); b.disabled = false; } });
  $$('[data-odo]', el).forEach((img) => img.onclick = () => fleetPhoto(img.dataset.odo, d.id));
  if (typeof L === 'undefined') return;
  const map = L.map($('#fxMap', el), { scrollWheelZoom: false, zoomControl: false });
  addBaseMap(map);
  const pts = (d.route || []).map((p) => [p.lat, p.lng]);
  if (pts.length > 1) map.fitBounds(L.polyline(pts, { color: '#4f46e5', weight: 4, opacity: .85 }).addTo(map).getBounds(), { padding: [20, 20] });
  else map.setView(d.last ? [d.last.lat, d.last.lng] : [25.2321, 55.5612], 12);
  d.jobs.filter((j) => j.lat).forEach((j) => L.circleMarker([j.lat, j.lng], { radius: 7, color: '#fff', weight: 2, fillColor: j.status === 'Collected' ? '#16a34a' : j.status === 'Pending' ? '#94a3b8' : '#f59e0b', fillOpacity: 1 }).addTo(map).bindPopup(esc(j.donorName)));
  if (live && d.last) L.circleMarker([d.last.lat, d.last.lng], { radius: 9, color: '#fff', weight: 3, fillColor: '#4f46e5', fillOpacity: 1 }).addTo(map);
  // v0.13.52: working hours (07:00-16:00) outside the collection day: grey dashed line + one line under the timeline
  if (d.driverId) {
    const dt = new Date(new Date(d.startUtc).getTime() + 4 * 3600000).toISOString().slice(0, 10);
    api(`/api/fleet/duty?employeeId=${d.driverId}&date=${dt}`).then((w) => {
      const out = (w.points || []).filter((p) => p.utc < d.startUtc || (d.endUtc && p.utc > d.endUtc));
      if (!out.length) return;
      L.polyline(out.map((p) => [p.lat, p.lng]), { color: '#64748b', weight: 3, opacity: .8, dashArray: '4 7' }).addTo(map);
      const before = out.filter((p) => p.utc < d.startUtc), after = out.filter((p) => d.endUtc && p.utc > d.endUtc);
      const span = (a) => a.length ? `${fmtTime(a[0].utc)} – ${fmtTime(a[a.length - 1].utc)}` : '';
      $('#fxTl', el)?.insertAdjacentHTML('beforeend', `<div class="fx-duty">${fxIc('clock', 13)} <b>${tr('Working hours outside the day')}</b>
        ${before.length ? `<div>${tr('Before leaving base')}: ${span(before)}</div>` : ''}${after.length ? `<div>${tr('After the end of the day')}: ${span(after)}</div>` : ''}
        <div class="small muted">${tr('Grey dashed line on the map')} · ${tr('recorded on days with donors, 07:00–16:00')}</div></div>`);
    }).catch(() => {});
  }
}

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
      ${office ? `<select id="drv"><option value="">All drivers</option>${drivers.map((d) => opt(d.id, d.fullName, driver)).join('')}</select><div class="spacer"></div><button id="tpl">Excel template</button><button id="upload">Upload Excel</button><input type="file" id="xl" accept=".xlsx,.xls,.csv,.txt,.htm,.html" hidden><button class="primary" id="addJob">+ Add donor</button>` : ''}
    </div></div>
    ${office ? `<div class="sel-bar" id="selBar" hidden><b id="selN">0</b> ${tr('selected')}
      <select id="bDrv"><option value="">${tr('Keep driver')}</option><option value="none">${tr('— not assigned —')}</option>${drivers.map((d) => opt(d.id, d.fullName)).join('')}</select>
      <input type="date" id="bDate" title="${esc(tr('New date'))}">
      <button class="primary" id="bApply">${tr('Apply')}</button><button class="danger" id="bCancel">${tr('Cancel donors')}</button><button id="bClear">${tr('Clear')}</button></div>` : ''}
    <div id="secs">${jobSections(res.jobs, office, date)}</div>`;
  $('#prev', box).onclick = () => go(shift(-1));
  $('#next', box).onclick = () => go(shift(1));
  $('#today', box).onclick = () => go(dubaiToday());
  $('#dpick', box).onchange = (e) => e.target.value && go(e.target.value);
  $$('[data-ph]', box).forEach((a) => a.onclick = (e) => { e.preventDefault(); e.stopPropagation(); fleetPhoto('job', a.dataset.ph); });
  $$('[data-fold]', box).forEach((b) => b.onclick = () => {
    const k = b.dataset.fold;
    const folded = JSON.parse(localStorage.getItem('fx-fold') || 'null') ?? JOB_GROUPS.filter((g) => g.fold).map((g) => g.k);
    localStorage.setItem('fx-fold', JSON.stringify(folded.includes(k) ? folded.filter((x) => x !== k) : [...folded, k]));
    route();
  });
  if (!office) return;
  $('#drv', box).onchange = (e) => go(date, e.target.value);
  // selection: tick donors (or Select all), then give them a driver and / or a new date at once, or cancel them
  const picked = () => $$('.jsel:checked', box).map((c) => c.value);
  const syncSel = () => {
    const n = picked().length; $('#selBar', box).hidden = n === 0; $('#selN', box).textContent = n;
    $$('[data-all]', box).forEach((a) => { const cs = $$('.jsel', a.closest('.job-sec')); a.checked = cs.length > 0 && cs.every((c) => c.checked); a.indeterminate = !a.checked && cs.some((c) => c.checked); });
  };
  $$('.jsel', box).forEach((c) => c.onchange = syncSel);
  $$('[data-all]', box).forEach((a) => a.onchange = () => { $$('.jsel', a.closest('.job-sec')).forEach((c) => c.checked = a.checked); syncSel(); });
  $('#bClear', box).onclick = () => { $$('.jsel', box).forEach((c) => c.checked = false); syncSel(); };
  $('#bApply', box).onclick = () => runBusy($('#bApply', box), async () => {
    const dv = $('#bDrv', box).value; const nd = $('#bDate', box).value;
    if (!dv && !nd) return toast(tr('Choose a driver or a date.'), 'bad');
    const r = await api('/api/fleet/jobs/bulk', { method: 'POST', body: { ids: picked(), setDriver: !!dv, driverId: dv && dv !== 'none' ? dv : null, date: nd || null } });
    toast(`${r.changed} ${tr('donors updated')}${r.skipped ? ` · ${r.skipped} ${tr('already started, not changed')}` : ''}`, 'ok'); route();
  });
  $('#bCancel', box).onclick = () => {
    const ids = picked(); if (!ids.length) return;
    modal(`${tr('Cancel donors')} (${ids.length})`, `<div class="form">${field('Why are they cancelled?', '<textarea name="note" rows="3"></textarea>', 'full')}</div>`,
      [{ label: tr('Back') }, { label: tr('Cancel donors'), cls: 'danger', onClick: async (m, close) => {
        const note = (readForm(m).note || '').trim(); if (!note) throw new Error(tr('Write the reason.'));
        for (const id of ids) { const fd = new FormData(); fd.append('data', JSON.stringify({ status: 'Cancelled', note })); await api(`/api/fleet/jobs/${id}/outcome`, { method: 'POST', form: fd }); }
        close(); toast(`${ids.length} ${tr('donors cancelled')}`, 'ok'); route();
      } }]);
  };
  $$('[data-close]', box).forEach((b) => b.onclick = () => closeJobModal(res.jobs.find((x) => x.id === b.dataset.close), false, route));
  $$('[data-cancel]', box).forEach((b) => b.onclick = () => closeJobModal(res.jobs.find((x) => x.id === b.dataset.cancel), true, route));
  const edit = (j) => {
    const isNew = !j;
    j = j || { date, driverId: driver || null };
    const em = modal(isNew ? 'Add donor' : 'Edit ' + j.donorName, `<div class="form">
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
    if (!isNew && j.id) driversByDistance(em, j.id);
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
    return `<tr data-row="${i.id}"><td>${i.hasPhoto ? `<img data-src="/api/fleet/photo/item/${i.id}?thumb=1" class="thumb" data-big="${i.id}" data-ph="${phKey(i)}" data-crop="${i.cropBox ? 1 : 0}">` : ''}</td>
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
      ...(d && d.status !== 'Active' ? [{ label: tr('View report'), cls: 'primary', onClick: async () => openReport(j.dayId, undefined, `${fmtDate(d.startUtc)} ${d.vehicle?.plateNo || ''} ${d.driverName || ''}`) }] : [])] : []),
      { label: tr('Close') }], { wide: true });
  loadPhotos(back);
  wireGallery(back);   // v0.14.6
  $$('[data-ph]', back).forEach((a) => a.onclick = (e) => { e.preventDefault(); fleetPhoto('job', a.dataset.ph); });
}

/** v0.13.6: where the day's km came from, and a warning when its odometer readings don't make sense together. */
function kmNote(d, long = false) {
  if (d.kmSource === 'tracker') {   // v0.17.49: km from the van's Falcon tracker
    const t = `📡 ${tr('GPS tracker')}`;
    if (d.trackerNote) return long ? `<div class="sub bad">${esc(d.trackerNote)}</div>` : `<div class="small bad" title="${esc(d.trackerNote)}">${t} ⚠</div>`;
    return long ? `<div class="sub">${tr('Km from the van\'s GPS tracker')}${d.trackerMaxKmh ? ` · ${tr('top speed')} ${n0(d.trackerMaxKmh)} km/h` : ''}${d.trackerSpeeding ? ` · ${d.trackerSpeeding} ${tr('speeding alerts')}` : ''}</div>` : `<div class="small muted">${t}</div>`;
  }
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
// ---------------------------------------------------------------- v0.13.39 (agreed 22 Dec 2026): donors in sections by status,
// select several to assign a driver / change the date, and the office can close or cancel a donor
const JOB_GROUPS = [
  { k: 'progress', l: 'In progress', st: ['Arrived', 'Loading'], c: '#4f46e5' },
  { k: 'waiting', l: 'Waiting', st: ['Pending'], c: '#f59e0b' },
  { k: 'collected', l: 'Collected', st: ['Collected'], c: '#16a34a', fold: true },
  { k: 'rejected', l: 'Rejected', st: ['Rejected'], c: '#ea580c' },
  { k: 'moved', l: 'Rescheduled / not available', st: ['Rescheduled', 'NotAvailable'], c: '#2563eb' },
  { k: 'cancelled', l: 'Cancelled', st: ['Cancelled'], c: '#64748b', fold: true },
];
const OPEN_ST = ['Pending', 'Arrived', 'Loading'];
function jobSections(jobs, office, date) {
  const folded = JSON.parse(localStorage.getItem('fx-fold') || 'null') ?? JOB_GROUPS.filter((g) => g.fold).map((g) => g.k);
  const order = new Map(jobs.map((j, i) => [j.id, i + 1]));
  const late = (j) => j.status === 'Pending' && (j.date < dubaiToday() || (j.date === dubaiToday() && dubaiHM() >= LATE_AT));
  const cols = office ? 10 : 8;
  const rows = (j) => `<tr class="${office ? 'click' : ''}${late(j) ? ' late-row' : ''}" data-job="${j.id}">
      ${office ? `<td class="ck" onclick="event.stopPropagation()">${j.status === 'Pending' ? `<input type="checkbox" class="jsel" value="${j.id}" aria-label="${esc(tr('Select'))} ${esc(j.donorName)}">` : ''}</td>` : ''}
      <td>${order.get(j.id)}</td>
      <td><b>${esc(j.donorName)}</b>${late(j) ? ` <span class="chip bad">${tr('Late')}</span>` : ''}<div class="small muted"><bdi dir="ltr">${esc(j.donorPhone || '')}</bdi> ${j.address ? '· ' + esc(j.address) : ''}</div>${j.mapLink ? `<a class="small" href="${esc(j.mapLink)}" target="_blank" rel="noopener" onclick="event.stopPropagation()">Map</a>` : ''}${j.pinCorrected ? ' <span class="chip info small" title="The pin was moved to where the van stopped on an earlier visit">Pin corrected</span>' : ''}</td>
      <td class="small">${esc(j.items || '—')}</td>${office ? `<td>${esc(j.driverName || tr('— not assigned —'))}</td>` : ''}
      <td>${jobChip(j.status)}${j.vehicleFull === true ? ' <span class="chip bad">Vehicle full</span>' : ''}${j.rescheduleDate ? `<div class="small muted">to ${esc(j.rescheduleDate)}</div>` : ''}</td>
      <td class="small">${j.arrivedUtc ? fmtTime(j.arrivedUtc) + (j.arrivedDistanceM != null ? `<div class="${j.arrivedDistanceM > 300 ? 'bad' : 'muted'}">${n0(j.arrivedDistanceM)} m from donor</div>` : '') : '—'}</td>
      <td>${mins(j.minutesThere)}${j.waitingMinutes != null ? `<div class="small muted">waited ${mins(j.waitingMinutes)}</div>` : ''}</td>
      <td class="small">${esc(noteOf(j) || j.notes || '')}${j.hasPhoto ? ` <a href="#" data-ph="${j.id}">Photo</a>` : ''}${j.itemsCollected ? `<div>${n0(j.itemsCollected)} items · ${aed(j.valueLowAed)} AED (est.)</div>` : ''}</td>
      ${office ? `<td class="acts" onclick="event.stopPropagation()">${OPEN_ST.includes(j.status) ? `<button class="mini" data-close="${j.id}">${tr('Close')}</button> <button class="mini danger" data-cancel="${j.id}">${tr('Cancel')}</button>` : ''}</td>` : ''}</tr>`;
  if (!jobs.length) return `<div class="card"><div class="empty">${office ? tr('No donors planned for this day.') : tr('No collections planned for you on this day.')}</div></div>`;
  return JOB_GROUPS.map((g) => {
    const list = jobs.filter((j) => g.st.includes(j.status));
    if (!list.length) return '';
    const fold = folded.includes(g.k);
    const selectable = office && list.some((j) => j.status === 'Pending');
    return `<div class="card job-sec${fold ? ' folded' : ''}" data-sec="${g.k}" style="--c:${g.c}">
      <div class="job-sec-h"><button class="job-sec-t" data-fold="${g.k}" aria-expanded="${!fold}"><span class="dot"></span>${esc(tr(g.l))} <b>${list.length}</b><i>${fold ? '▸' : '▾'}</i></button>
        ${selectable ? `<label class="small"><input type="checkbox" data-all="${g.k}"> ${tr('Select all')}</label>` : ''}</div>
      ${fold ? '' : `<div class="table-wrap"><table><thead><tr>${office ? '<th class="ck"></th>' : ''}<th>#</th><th>${tr('Donor')}</th><th>${tr('Items')}</th>${office ? `<th>${tr('Driver')}</th>` : ''}<th>${tr('Status')}</th><th>${tr('Arrived')}</th><th>${tr('Time there')}</th><th>${tr('Note')}</th>${office ? '<th></th>' : ''}</tr></thead>
      <tbody>${list.map(rows).join('')}</tbody></table></div>`}</div>`;
  }).join('') + `<span hidden data-cols="${cols}"></span>`;
}

/** The office closes (with an outcome) or cancels a donor; a reason is written for anything but "collected". */
function closeJobModal(j, cancel, done) {
  modal(`${tr(cancel ? 'Cancel donor' : 'Close donor')} · ${j.donorName}`, `<div class="form">
      ${cancel ? '' : field('What happened', `<select name="status">
        <option value="Collected">${tr('Collected')}</option><option value="Rejected">${tr('Rejected')}</option>
        <option value="NotAvailable">${tr('Not available')}</option><option value="Rescheduled">${tr('Rescheduled')}</option><option value="Cancelled">${tr('Cancelled')}</option></select>`)}
      <div data-only="Rejected" hidden>${field('Reason for rejection', `<select name="rejectReason">${Object.entries(REJECT).map(([k, v]) => `<option value="${k}">${esc(tr(v))}</option>`).join('')}</select>`)}</div>
      <div data-only="Rescheduled" hidden>${field('New date', `<input type="date" name="rescheduleDate" min="${j.date}">`)}</div>
      ${field(cancel ? 'Why is it cancelled?' : 'Reason / note', `<textarea name="note" rows="3" placeholder="${esc(tr('The driver sees this'))}"></textarea>`, 'full')}</div>
      <div class="small muted" style="margin-top:8px">${j.driverName ? `${esc(j.driverName)} ${tr('is told, and the donor leaves his list.')}` : tr('No driver is assigned.')}</div>`,
    [{ label: tr('Back') }, { label: tr(cancel ? 'Cancel donor' : 'Close donor'), cls: cancel ? 'danger' : 'primary', onClick: async (m, close) => {
      const f = readForm(m);
      const status = cancel ? 'Cancelled' : f.status;
      if (status !== 'Collected' && !(f.note || '').trim()) throw new Error(tr('Write the reason.'));
      if (status === 'Rescheduled' && !f.rescheduleDate) throw new Error(tr('Choose the new date.'));
      const fd = new FormData();
      fd.append('data', JSON.stringify({ status, note: f.note || null, rescheduleDate: f.rescheduleDate || null, rejectReason: status === 'Rejected' ? f.rejectReason : null }));
      await api(`/api/fleet/jobs/${j.id}/outcome`, { method: 'POST', form: fd });
      close(); toast(tr(cancel ? 'Donor cancelled' : 'Donor closed'), 'ok'); done?.();
    } }]);
  const m = document.querySelector('.modal:last-of-type') || document;
  const sel = $('select[name=status]', m);
  const sync = () => $$('[data-only]', m).forEach((d) => d.hidden = d.dataset.only !== (sel?.value || ''));
  if (sel) { sel.onchange = sync; sync(); }
}


/** v0.14.6: one line about an item, for the photo viewer */
/** v0.15.2: an item cut out of a shared photo is its own picture (not "same photo") */
function phKey(i) { return i.cropBox ? i.id : (i.photoId || i.id); }
function itemCap(i) {
  const cat = LANG === 'ar' && i.categoryAr ? i.categoryAr : i.category;
  const desc = (LANG === 'ar' && i.descriptionAr ? i.descriptionAr : i.description || '').replace(/^Closest match:\s*/i, '');
  return `${n0(i.count)} × ${cat}${desc ? ' – ' + desc : ''} · ${i.condition === 'Rejected' ? tr('Rejected') : `${tr(i.condition)} · ${n0(i.valueLowAed)} AED`}`;
}

/** v0.14.6: every item photo in this part of the page opens in one viewer with previous / next.
 *  Items on the same photo are shown together under that photo. */
function wireGallery(root) {
  const els = $$('[data-big]', root);
  if (!els.length) return;
  const photos = [], at = new Map();
  els.forEach((el) => {
    const key = el.dataset.ph || el.dataset.big;
    if (!at.has(key)) { at.set(key, photos.length); photos.push({ src: `/api/fleet/photo/item/${el.dataset.big}`, caps: [], crop: el.dataset.crop === '1' }); }
    const cap = el.dataset.cap; const p = photos[at.get(key)];
    if (cap && !p.caps.includes(cap)) p.caps.push(cap);
  });
  const list = photos.map((p) => ({ src: p.src, cap: p.caps[0] || '', sub: p.caps.slice(1).join('\n'), crop: p.crop }));
  els.forEach((el) => {
    el.style.cursor = 'zoom-in';
    const open = (e) => { e.preventDefault(); e.stopPropagation(); openGallery(list, at.get(el.dataset.ph || el.dataset.big)); };
    el.onclick = open;
    const box = el.closest('.vp-i, .fx-th2'); if (box) { box.style.cursor = 'zoom-in'; box.onclick = open; }
  });
}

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
  // v0.15.2: one row can be drawn again by itself (after "Tested: works") without reloading the page
  const dayRow = (i) => {
    const job = d.jobs.find((j) => j.id === i.jobId);
    const cat = LANG === 'ar' && i.categoryAr ? i.categoryAr : i.category;
    return `<tr><td>${i.hasPhoto ? `<img data-src="/api/fleet/photo/item/${i.id}?thumb=1" class="thumb" data-big="${i.id}" data-ph="${phKey(i)}" data-crop="${i.cropBox ? 1 : 0}">` : ''}</td><td>${i.category === 'Item' && i.aiScore == null ? `<b>${n0(i.count)} ×</b> <span class="chip ${i.aiGaveUp ? 'bad' : 'warn'}">${i.aiGaveUp ? tr('Could not be recognised') : `✦ ${tr('Waiting for Tarahum AI')}${i.aiTries ? ` (${i.aiTries}/3)` : ''}`}</span>` : `<b>${n0(i.count)} × ${esc(cat)}</b> ${i.byAi ? `<span class="ai-chip" title="${esc(tr('Recognised by Tarahum AI'))}${i.aiModel ? ' · ' + esc(i.aiModel) : ''}">✦ Tarahum AI</span>` : ''}`}${i.size ? `<div class="small muted">${esc(i.size)}</div>` : ''}${i.aiCount != null && i.aiCount !== i.count ? `<div class="small muted">AI counted ${n0(i.aiCount)}</div>` : ''}<div class="small muted">${esc(i.description || '')}${i.brand && i.brand !== 'Unknown' ? ' · ' + esc(i.brand) : ''}</div></td>
      <td>${esc(job?.donorName || '')}${canDelItems() ? `<div><button class="sm ghost" style="color:var(--bad)" data-delitem="${i.id}" title="${esc(tr('Delete this item'))}">🗑 ${tr('Delete')}</button></div>` : ''}</td>
      <td>${i.condition === 'Rejected' ? `<span class="chip bad">Rejected</span><div class="small">${esc(REJECT[i.rejectReason] || '')}${i.rejectNote ? ' – ' + esc(LANG === 'ar' && i.rejectNoteAr ? i.rejectNoteAr : i.rejectNote) : ''}</div>` : `<span class="chip ok">${esc(i.condition)}</span>`}${i.aiScore != null ? `<div class="small muted">score ${i.aiScore}/100</div>` : ''}${workCell(i, d.status !== 'Active')}</td>
      <td class="num">${i.condition === 'Rejected' ? '—' : aed(i.valueLowAed)}<div class="small muted">${i.unitValueLowAed != null && i.condition !== 'Rejected' ? `${aed(i.unitValueLowAed)}–${aed(i.unitValueHighAed)} each` : ''}</div>${i.newPriceAed ? `<div class="small muted">${tr('New price')} ~${aed(i.newPriceAed)}</div>` : ''}${i.priceChecked ? `<div><span class="ai-chip" title="${esc(i.priceNote || '')}">✦ ${tr('Price checked online')}</span></div>` : ''}</td></tr>`;
  };
  const itemRows = items.map(dayRow).join('');
  el.classList.add('fleetday');
  el.innerHTML = `<div class="page-head"><div><a href="#/fleet?t=days" class="small">‹ Working days</a><h1>${esc(d.driverName)} · ${fmtDate(d.startUtc)}</h1>
      <div class="muted">${esc(d.vehicle?.plateNo || '')} ${esc(d.vehicle?.name || '')} · helpers: ${d.helpers.map((h) => esc(h.name)).join(', ') || 'none'}</div></div>
      <div class="spacer"></div>${d.status === 'Active' ? '<span class="chip ok">Out now</span>' : '<span class="chip info">Finished</span>'}<span class="ai-chip big" title="${esc(tr('Item types, counts, condition and values are read from the photos by Tarahum AI; spoken notes are turned into text and translated by Tarahum AI.'))}">✦ Tarahum AI</span>
      ${d.status === 'Active' ? '' : `<button id="viewRep">View report</button><button class="primary" id="dlRep">Download PDF</button><button id="xlRep">Download Excel</button>`}</div>
    <div class="tiles fd-tiles">
      <div class="tile"><div class="label">${tr('Time out – in')}</div><div class="value">${fmtTime(d.startUtc)} – ${d.endUtc ? fmtTime(d.endUtc) : '…'}</div><div class="sub">${mins(d.totalMinutes)} ${tr('in total')}</div></div>
      <div class="tile${d.odometerOk === false ? ' warn' : ''}"><div class="label">${tr('Distance')}</div><div class="value">${n1(d.kmUsed)} km</div>${kmNote(d, true)}<div class="sub">${tr('Odometer')} ${n0(d.startOdometerKm)} → ${d.endOdometerKm != null ? n0(d.endOdometerKm) : '…'}</div>${d.aiStartStatus || d.aiEndStatus ? `<div class="sub" style="margin-top:4px"><span class="ai-chip">✦ Tarahum AI</span> ${tr('out')}: ${d.aiStartStatus ? aiOdo(d.aiStartStatus, d.aiStartKm) : '…'} ${d.endOdometerKm != null ? `· ${tr('in')}: ${d.aiEndStatus ? aiOdo(d.aiEndStatus, d.aiEndKm) : '…'}` : ''}</div>` : ''}</div>
      <div class="tile"><div class="label">${tr('Donors')}</div><div class="value">${d.collected ?? 0} / ${d.jobsTotal ?? 0}</div><div class="sub">${tr('collected')}</div></div>
      <div class="tile ok"><div class="label">${tr('Items collected')}</div><div class="value">${n0(d.itemsCollected)}</div><div class="sub">${n0(d.itemsRejected)} ${tr('rejected')}</div></div>
      <div class="tile"><div class="label">${tr('Estimated value')}</div><div class="value">${aed(d.valueLowAed)} <small>AED</small></div><div class="sub">${tr('low end of UAE second-hand prices')}</div></div>
      <div class="tile"><div class="label">${tr('At donors')}</div><div class="value">${mins((d.waitingMinutes || 0) + (d.loadingMinutes || 0))}</div><div class="sub">${tr('waiting')} ${mins(d.waitingMinutes)} · ${tr('loading')} ${mins(d.loadingMinutes)} · ${d.calls} ${tr('calls')}</div></div>
      <div class="tile${(d.unplannedStops ?? 0) > 0 ? ' warn' : ''}"><div class="label">${tr('Unexplained stops')}</div><div class="value">${d.unplannedStops ?? 0}</div><div class="sub">${mins(d.unplannedMinutes)} · ${tr('10 min+ not moving')}</div></div>
      <div class="tile"><div class="label">${tr('Fuel (est.)')}</div><div class="value">${aed(d.fuelCostAed)} <small>AED</small></div><div class="sub">${n1(d.litres)} L ${esc(d.vehicle?.fuel || '')}</div></div></div>
    ${d.aiSummaryEn ? `<div class="card ai-card"><span class="ai-chip big">✦ Tarahum AI</span> <b>${tr('Summary')}</b> <span>${esc(LANG === 'ar' && d.aiSummaryAr ? d.aiSummaryAr : d.aiSummaryEn)}</span></div>` : ''}
    ${(d.items || []).length && d.status !== 'Active' && S.me?.isSuperUser && !(d.items || []).some((i) => i.category === 'Item' && i.aiScore == null) ? `<div class="card ai-card"><span class="ai-chip big">✦ Tarahum AI</span> <span class="small">${tr('Not right? Read every photo again with the newest Tarahum AI model. Items the team already checked by hand are kept.')}</span> <button id="recogAll">${tr('Read all photos again with Tarahum AI')}</button></div>` : ''}
    ${(() => { const w = (d.items || []).filter((i) => i.waiting), g = (d.items || []).filter((i) => i.aiGaveUp && !i.byAi);   // v0.13.29: read automatically
      return w.length || g.length ? `<div class="card notice">${w.length ? `<b>✦ ${new Set(w.map((i) => i.photoId)).size} ${tr('photo(s) waiting for Tarahum AI')}</b> <span class="muted small">${tr('They are read automatically every few minutes (up to 3 tries).')}</span>` : ''}${g.length ? `<div class="small" style="margin-top:4px"><b>${new Set(g.map((i) => i.photoId)).size} ${tr('photo(s) could not be recognised after 3 tries')}</b> <span class="muted">${tr('– not scanned again. Remove them or correct them by hand.')}</span></div>` : ''}</div>` : ''; })()}
    <div class="grid two" style="margin-top:16px">
      ${d.hasStartPhoto ? `<div class="card"><h2>Odometer out</h2><img data-src="/api/fleet/photo/start/${d.id}" style="width:100%;border-radius:10px"></div>` : ''}
      ${d.hasEndPhoto ? `<div class="card"><h2>Odometer in</h2><img data-src="/api/fleet/photo/end/${d.id}" style="width:100%;border-radius:10px"></div>` : ''}</div>
    <div class="card"><h2>Route and stops</h2><div id="map"></div></div>
    ${trackerStopsCard(d)}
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
  wireGallery(el);   // v0.14.6
  $$('[data-voice]', el).forEach((a) => a.onclick = async (e) => { e.preventDefault(); try { const r = await api(`/api/fleet/voice/${a.dataset.voice}/audio`, { raw: true }); new Audio(URL.createObjectURL(await r.blob())).play(); } catch (err) { fail(err); } });
  $$('[data-rep]', el).forEach((a) => a.onclick = (e) => { e.preventDefault(); openReport(id, a.dataset.lang || undefined, `${fmtDate(d.startUtc)} ${d.vehicle?.plateNo || ''} ${d.driverName || ''}`); });
  const repName = `${fmtDate(d.startUtc)} ${d.vehicle?.plateNo || ''} ${d.driverName || ''}`;
  if ($('#viewRep')) $('#viewRep').onclick = () => openReport(id, undefined, repName);
  if ($('#dlRep')) $('#dlRep').onclick = (e) => downloadReport(id, LANG === 'ar' ? 'ar' : 'en', repName, e.currentTarget);
  if ($('#xlRep')) $('#xlRep').onclick = (e) => downloadReport(id, LANG === 'ar' ? 'ar' : 'en', repName, e.currentTarget, 'xlsx');
  // v0.15.2: saves at once and redraws only that item (no page reload); the buttons are locked while it saves
  const wireWork = (root) => $$('[data-work]', root).forEach((b) => b.onclick = async () => {
    const [itemId, st] = b.dataset.work.split('|');
    if (st === 'NotWorking' && !confirm(tr('Mark this item as not working? Its value becomes 0 and it is counted as rejected (reason: not working).'))) return;
    const pair = $$(`[data-work^="${itemId}|"]`, el); pair.forEach((x) => { x.disabled = true; });
    const txt = b.textContent; b.innerHTML = '<span class="spin"></span> ' + esc(txt);
    try {
      const u = await api(`/api/fleet/items/${itemId}`, { method: 'PUT', body: { workingStatus: st, foundLater: st === 'NotWorking' } });
      const k = items.findIndex((x) => x.id === itemId);
      const row = $(`tr[data-row="${itemId}"]`, el);
      if (k >= 0 && row && u && u.id) {
        items[k] = { ...items[k], ...u };
        row.outerHTML = dayRow(items[k]);
        const nr = $(`tr[data-row="${itemId}"]`, el);
        loadPhotos(nr); wireGallery(el); wireWork(nr);
      }
      toast(tr('Saved'), 'ok');
    } catch (e) { fail(e); pair.forEach((x) => { x.disabled = false; }); b.textContent = txt; }
  });
  wireWork(el);
  // v0.17.55: the office / super user deletes an item captured by mistake (typed confirmation; the delete is in the audit log)
  $$('[data-delitem]', el).forEach((b) => b.onclick = () => {
    const it = items.find((x) => x.id === b.dataset.delitem);
    modal(tr('Delete this item'), `<p><b>${esc(it ? `${n0(it.count)} × ${it.name || it.category || ''}` : '')}</b></p><p>${tr('The item is removed from this collection, its value is no longer counted, and the delete is kept in the audit log.')}</p>${field(tr('Type DELETE to confirm'), '<input name="confirm" autocomplete="off">', 'full')}`,
      [{ label: tr('Cancel') }, { label: tr('Delete'), cls: 'danger', onClick: async (m, close) => {
        if (String(readForm(m).confirm || '').trim().toUpperCase() !== 'DELETE') throw new Error(tr('Type DELETE to confirm'));
        await api(`/api/fleet/items/${b.dataset.delitem}`, { method: 'DELETE' }); close(); toast(tr('Deleted'), 'ok'); route();
      } }]);
  });
  if ($('#recogAll')) $('#recogAll').onclick = async () => {
    const b = $('#recogAll'); b.disabled = true; b.innerHTML = '<span class="spin"></span> ' + tr('Reading the photos…');
    try { const r = await api(`/api/fleet/days/${id}/items/recognise?all=true`, { method: 'POST' }); toast(r.message, r.done ? 'ok' : 'info'); route(); }
    catch (e) { fail(e); b.disabled = false; b.textContent = tr('Read all photos again with Tarahum AI'); }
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

const openBlob = (path) => openDocument(path, tr('Document'));

// ---------------------------------------------------------------- collection reports (points 20, 21)
const PERIOD_SECTIONS = [['summary', 'Summary'], ['items', 'Items collected (merged, by type)'], ['rejected', 'Rejected items'], ['requests', 'Donation requests not collected'],
  ['donors', 'Donors and locations'], ['drivers', 'Drivers'], ['vehicles', 'Vehicles and trips'], ['days', 'Day by day']];
async function fleetReports(box, q) {
  const t = q.get('to') || dubaiToday();
  const f = q.get('from') || t.slice(0, 8) + '01';
  const kind = q.get('k') || 'days';
  const veh = q.get('veh') || '', drv = q.get('drv') || '', area = q.get('area') || '';
  const qs = `from=${f}&to=${t}${veh ? '&vehicleId=' + veh : ''}${drv ? '&driverId=' + drv : ''}${area ? '&area=' + encodeURIComponent(area) : ''}`;
  const [vehicles, crew, r] = await Promise.all([api('/api/fleet/vehicles?all=true'), api('/api/fleet/crew'), kind === 'days' ? api(`/api/fleet/days?from=${f}&to=${t}${drv ? '&driverId=' + drv : ''}`) : ['costs', 'weekly'].includes(kind) ? null : api(`/api/fleet/reports/${kind === 'rejected' ? 'rejected' : 'summary'}?${qs}`)]);
  const go = (patch) => { const p = new URLSearchParams({ t: 'reports', from: f, to: t, k: kind, veh, drv, area, by: q.get('by') || 'day', ...patch }); location.hash = '#/fleet?' + p.toString(); };
  const today = dubaiToday();
  const dd = (x, n) => { const z = new Date(x + 'T12:00:00Z'); z.setUTCDate(z.getUTCDate() + n); return z.toISOString().slice(0, 10); };
  const wk = dd(today, -((new Date(today + 'T12:00:00Z').getUTCDay() + 1) % 7));      // the week starts on Saturday
  const lm = (() => { const z = new Date(today.slice(0, 8) + '01T12:00:00Z'); z.setUTCMonth(z.getUTCMonth() - 1); return z.toISOString().slice(0, 10); })();
  const quick = [['This week', wk, today], ['This month', today.slice(0, 8) + '01', today], ['Last month', lm, dd(today.slice(0, 8) + '01', -1)], ['This year', today.slice(0, 5) + '01-01', today]];
  const catName = (x) => (LANG === 'ar' && x.categoryAr ? x.categoryAr : x.category);
  box.innerHTML = `<div class="card"><div class="filters" style="margin:0;gap:8px;align-items:center;flex-wrap:wrap">
      <div class="tabs"><button data-k="days" class="${kind === 'days' ? 'active' : ''}">Day reports</button><button data-k="summary" class="${kind === 'summary' ? 'active' : ''}">Collections summary</button><button data-k="rejected" class="${kind === 'rejected' ? 'active' : ''}">Rejected items</button><button data-k="costs" class="${kind === 'costs' ? 'active' : ''}">${tr('Cost vs donations')}</button><button data-k="weekly" class="${kind === 'weekly' ? 'active' : ''}">${tr('Weekly report')}</button></div>
      From <input type="date" id="f1" value="${f}"> to <input type="date" id="f2" value="${t}">
      ${quick.map(([l, a, b]) => `<button data-q="${a}|${b}" class="${a === f && b === t ? 'on' : ''}">${tr(l)}</button>`).join('')}
      <select id="veh"><option value="">All vehicles</option>${vehicles.map((v) => opt(v.id, v.plateNo, veh)).join('')}</select>
      <select id="drv"><option value="">All drivers</option>${crew.filter((c) => c.fleetRole === 'Driver').map((c) => opt(c.id, c.fullName, drv)).join('')}</select>
      <input id="area" placeholder="Area" value="${esc(area)}" style="width:130px"></div></div>
    <section class="fx-card fx-build"><div class="fx-card-h"><h2>${tr('Build a report')}</h2><span class="small muted">${fmtDate(f + 'T08:00:00Z')} – ${fmtDate(t + 'T08:00:00Z')} · ${esc([drv && crew.find((c) => c.id === drv)?.fullName, veh && vehicles.find((v) => v.id === veh)?.plateNo, area].filter(Boolean).join(' · ') || tr('everyone'))}</span></div>
      <div class="fx-secs"><label class="fx-sec all"><input type="checkbox" id="secAll" checked> <b>${tr('Everything')}</b></label>
        ${PERIOD_SECTIONS.map(([k, l]) => `<label class="fx-sec"><input type="checkbox" data-sec="${k}" checked> ${tr(l)}</label>`).join('')}</div>
      <div class="fx-build-a"><div class="fx-seg" id="pl"><button data-pl="en" class="${LANG === 'ar' ? '' : 'on'}">English</button><button data-pl="ar" class="${LANG === 'ar' ? 'on' : ''}">عربي</button></div>
        <span class="fx-grow"></span><button class="fx-b" id="pView">${tr('View report')}</button><button class="fx-b pri" id="pPdf">${DL_ICON} PDF</button><button class="fx-b xl" id="pXl">${DL_ICON} Excel</button></div></section>
    <div id="rbody"></div>`;
  $$('[data-k]', box).forEach((b) => b.onclick = () => go({ k: b.dataset.k }));
  // v0.13.27 (agreed 21 Dec 2026): the period report - everything in one, or only the ticked sections
  let plang = LANG === 'ar' ? 'ar' : 'en';
  $$('[data-pl]', box).forEach((b) => b.onclick = () => { plang = b.dataset.pl; $$('[data-pl]', box).forEach((x) => x.classList.toggle('on', x === b)); });
  const secs = () => $$('[data-sec]', box).filter((c) => c.checked).map((c) => c.dataset.sec);
  $('#secAll', box).onchange = (e) => $$('[data-sec]', box).forEach((c) => { c.checked = e.target.checked; });
  $$('[data-sec]', box).forEach((c) => c.onchange = () => { const n = secs().length; $('#secAll', box).checked = n === PERIOD_SECTIONS.length; $('#secAll', box).indeterminate = n > 0 && n < PERIOD_SECTIONS.length; });
  const purl = (l, fmt) => `/api/fleet/period-report?from=${f}&to=${t}${veh ? '&vehicleId=' + veh : ''}${drv ? '&driverId=' + drv : ''}${area ? '&area=' + encodeURIComponent(area) : ''}&sections=${secs().join(',')}&lang=${l}${fmt ? '&format=' + fmt : ''}`;
  const pname = (l, ext) => `Collections report ${f} to ${t} ${[drv && crew.find((c) => c.id === drv)?.fullName, veh && vehicles.find((v) => v.id === veh)?.plateNo, area].filter(Boolean).join(' ')} ${l.toUpperCase()}.${ext}`;
  const need = () => { if (!secs().length) { toast(tr('Tick at least one part of the report.'), 'bad'); return false; } return true; };
  $('#pView', box).onclick = () => need() && docView({ title: tr('Collections report'), langs: true, lang: plang, view: (l) => ({ url: purl(l) }),
    pdf: async (l) => ({ blob: await pdfOr(() => fetchBlob(purl(l, 'pdf')), () => fetchBlob(purl(l))), name: pname(l, 'pdf') }), xlsx: async (l) => ({ blob: await fetchBlob(purl(l, 'xlsx')), name: pname(l, 'xlsx') }) });
  $('#pPdf', box).onclick = (e) => need() && runBusy(e.currentTarget, async () => saveBlob(await pdfOr(() => fetchBlob(purl(plang, 'pdf')), () => fetchBlob(purl(plang))), pname(plang, 'pdf')));
  $('#pXl', box).onclick = (e) => need() && runBusy(e.currentTarget, async () => saveBlob(await fetchBlob(purl(plang, 'xlsx')), pname(plang, 'xlsx')));
  $$('[data-q]', box).forEach((b) => b.onclick = () => { const [a, c] = b.dataset.q.split('|'); go({ from: a, to: c }); });
  $('#f1', box).onchange = (e) => go({ from: e.target.value });
  $('#f2', box).onchange = (e) => go({ to: e.target.value });
  $('#veh', box).onchange = (e) => go({ veh: e.target.value });
  $('#drv', box).onchange = (e) => go({ drv: e.target.value });
  $('#area', box).onchange = (e) => go({ area: e.target.value });
  const body = $('#rbody', box);
  if (kind === 'days') {   // v0.13.26: every working day with its report: View opens a popup, PDF downloads
    const list = r.filter((d) => (!veh || d.vehicle?.id === veh) && (!area || (d.jobs || []).some((j) => (j.address || '').toLowerCase().includes(area.toLowerCase()))));
    const fin = list.filter((d) => d.status !== 'Active');
    body.innerHTML = `<div class="fx-mini fx-card" style="grid-template-columns:repeat(4,1fr)"><div><span>${tr('Working days')}</span><b>${list.length}</b></div><div><span>${tr('Donors collected')}</span><b>${n0(list.reduce((a, d) => a + d.collected, 0))}</b></div>
        <div><span>${tr('Items')}</span><b>${n0(list.reduce((a, d) => a + d.itemsCollected, 0))}</b></div><div><span>${tr('Value AED')}</span><b>${n0(list.reduce((a, d) => a + d.valueLowAed, 0))}</b></div></div>
      <section class="fx-card"><div class="fx-card-h"><h2>${tr('Collection reports')}</h2><span class="small muted">${fin.length} ${tr('ready')}</span></div>${reportRows(list)}</section>`;
    wireReportButtons(body);
    return;
  }
  // v0.17.29 (agreed 28 Dec 2026): cost against donations, and the weekly report (also sent every Thursday)
  if (kind === 'costs' || kind === 'weekly') {
    $('.fx-build', box).hidden = true;
    const by = q.get('by') || 'day';
    const lang = () => (LANG === 'ar' ? 'ar' : 'en');
    const url = (fmt) => kind === 'weekly' ? `/api/fleet/reports/weekly?to=${t}&lang=${lang()}${fmt ? '&format=' + fmt : ''}` : `/api/fleet/reports/cost-value?from=${f}&to=${t}&by=${by}&lang=${lang()}&format=${fmt || 'html'}`;
    const nm = (ext) => (kind === 'weekly' ? `Weekly collections report ${t}` : `Cost against donations ${f} to ${t}`) + '.' + ext;
    body.innerHTML = `<section class="fx-card"><div class="fx-card-h"><h2>${tr(kind === 'weekly' ? 'Weekly report' : 'Cost vs donations')}</h2>
        ${kind === 'costs' ? `<div class="fx-seg" id="cvBy">${[['day', 'Daily'], ['week', 'Weekly'], ['month', 'Monthly']].map(([k, l]) => `<button data-by="${k}" class="${k === by ? 'on' : ''}">${tr(l)}</button>`).join('')}</div>` : `<span class="small muted">${tr('Saturday to the chosen "to" date, against the same days of the week before. Sent to the admin and the head of supervisors every Thursday.')}</span>`}
        <span class="fx-grow"></span><button class="fx-b pri" id="cvPdf">${DL_ICON} PDF</button><button class="fx-b xl" id="cvXl">${DL_ICON} Excel</button></div>
        <iframe id="cvFrame" title="${esc(tr('Report'))}" style="width:100%;height:1100px;border:0;border-radius:12px;background:#fff"></iframe></section>`;
    fetchBlob(url(kind === 'weekly' ? '' : 'html')).then((b) => b.text()).then((h) => { $('#cvFrame', body).srcdoc = h; }).catch((e) => { $('#cvFrame', body).outerHTML = `<div class="notice warn">${esc(e.message)}</div>`; });
    $$('[data-by]', body).forEach((b) => b.onclick = () => go({ by: b.dataset.by }));
    $('#cvPdf', body).onclick = (e) => runBusy(e.currentTarget, async () => saveBlob(await pdfOr(() => fetchBlob(url('pdf')), () => fetchBlob(url(kind === 'weekly' ? '' : 'html'))), nm('pdf')));
    $('#cvXl', body).onclick = (e) => runBusy(e.currentTarget, async () => saveBlob(await fetchBlob(url('xlsx')), nm('xlsx')));
    return;
  }
  if (kind === 'rejected') {
    body.innerHTML = `<div class="tiles"><div class="tile"><div class="label">Rejected items</div><div class="value">${n0(r.total)}</div></div>
        ${r.byReason.map((x) => `<div class="tile"><div class="label">${esc(REJECT[x.reason] || x.reason)}</div><div class="value">${n0(x.count)}</div></div>`).join('')}</div>
      <div class="grid two"><div class="card"><h2>By item type</h2><table><tbody>${r.byType.map((x) => `<tr><td>${esc(catName(x))}</td><td class="num">${n0(x.count)}</td></tr>`).join('') || '<tr><td class="empty">None</td></tr>'}</tbody></table></div>
        <div class="card"><h2>By donor</h2><table><tbody>${r.byDonor.map((x) => `<tr><td>${esc(x.donor)}</td><td class="num">${n0(x.count)}</td></tr>`).join('') || '<tr><td class="empty">None</td></tr>'}</tbody></table></div></div>
      <div class="card"><h2>All rejected items</h2><div class="table-wrap"><table><thead><tr><th>Date</th><th>Donor</th><th>Item</th><th class="num">Count</th><th>Reason</th><th>Note</th></tr></thead>
        <tbody>${r.rows.map((x) => `<tr><td>${esc(x.date)}</td><td>${esc(x.donor)}</td><td>${esc(catName(x))}<div class="small muted">${esc(x.description || '')}</div></td><td class="num">${n0(x.count)}</td>
          <td>${esc(REJECT[x.reason] || x.reason)}</td><td class="small">${esc(LANG === 'ar' && x.rejectNoteAr ? x.rejectNoteAr : x.rejectNote || '')}${x.hasPhoto ? ` <a href="#" data-big="${x.id}">Photo</a>` : ''}</td></tr>`).join('') || '<tr><td colspan="6" class="empty">No rejected items in this period.</td></tr>'}</tbody></table></div></div>`;
    wireGallery(body);   // v0.14.6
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
// v0.17.42 (agreed 29 Dec 2026): one list of every vehicle - fleet vans and pickups, Tarahum cars and staff private cars - with a type filter
const VK_LABEL = { fleet: 'Fleet', car: 'Tarahum cars', private: 'Private cars' };
const vkNow = (q) => (q && q.get('vk')) || 'all';
function vkChips(q, counts) {
  const cur = vkNow(q);
  return `<div class="seg" style="margin:0 0 8px">${['all', 'fleet', 'car', 'private'].map((k) => `<button class="${k === cur ? 'on' : ''}" data-vk="${k}">${tr(k === 'all' ? 'All' : VK_LABEL[k])} (${k === 'all' ? Object.values(counts).reduce((a, b) => a + b, 0) : counts[k] || 0})</button>`).join('')}</div>`;
}
function vkWire(box, q) {
  $$('[data-vk]', box).forEach((b) => { if (b.tagName === 'BUTTON') b.onclick = () => { const p = new URLSearchParams(q); p.set('t', 'vehicles'); p.set('vk', b.dataset.vk); location.hash = '#/fleet?' + p.toString(); }; });
}
async function fleetVehicles(box, q) {
  const [list0, ren, cars] = await Promise.all([api('/api/fleet/vehicles?all=true'), api('/api/fleet/renewals?days=30'), api('/api/care/cars').catch(() => [])]);
  const counts = { fleet: list0.length, car: cars.filter((c) => c.kind === 'car').length, private: cars.filter((c) => c.kind === 'private').length };
  const vk = vkNow(q);
  const list = vk === 'all' || vk === 'fleet' ? list0 : [];
  const carRows = vk === 'all' ? cars : cars.filter((c) => c.kind === vk);
  const byType = {}; list0.forEach((v) => { byType[v.type] = (byType[v.type] || 0) + 1; });
  if (counts.car) byType[tr('Tarahum cars')] = counts.car;
  if (counts.private) byType[tr('Private cars')] = counts.private;
  box.innerHTML = `<div class="tiles">${Object.entries(byType).map(([t, n]) => `<div class="tile"><div class="label">${esc(t)}</div><div class="value">${n}</div></div>`).join('')}
      <div class="tile ${ren.some((r) => r.overdue) ? 'bad' : ren.length ? 'warn' : 'ok'}"><div class="label">Due in 30 days</div><div class="value">${ren.length}</div><div class="sub">${ren.filter((r) => r.overdue).length} overdue</div></div></div>
    ${ren.length ? `<div class="card"><h2>Renewals and services due</h2><table><tbody>${ren.map((r) => `<tr class="click" data-veh="${r.vehicleId}"><td><b>${esc(r.plateNo)}</b></td><td>${esc(r.what)}</td><td>${r.due ? esc(r.due) : n0(r.dueKm) + ' km'}</td><td>${r.overdue ? '<span class="chip bad">Overdue</span>' : '<span class="chip warn">Due soon</span>'}</td></tr>`).join('')}</tbody></table></div>` : ''}
    <div id="dupHost"></div><div class="card">${vkChips(q, counts)}<div class="filters" style="margin:0"><div class="muted">${list.length + carRows.length} ${tr('vehicles')}</div><div class="spacer"></div>
      <button id="trk">${tr('Import tracker report (Falcon)')}</button><button id="vip">Upload ENOC VIP statement</button><input type="file" id="vipf" accept=".xlsx,.xls,.csv,.txt,.htm,.html" hidden><button id="impV">📥 ${tr('Import vehicles from Excel')}</button><button class="primary" id="addV">+ Add vehicle</button></div>
    <div class="table-wrap"><table><thead><tr><th>Plate</th><th>Vehicle</th><th>Type</th><th>${tr('Section / given to')}</th><th>Capacity</th><th>Fuel</th><th>VIP tag</th><th class="num">Last km</th><th>Status</th><th></th></tr></thead>
    <tbody>${list.length ? list.map((v) => `<tr class="click" data-veh="${v.id}"><td><b>${esc(v.plateNo)}</b></td><td>${esc(v.name)}${v.year ? ` <span class="small muted">${v.year}</span>` : ''}</td><td>${esc(v.type)}</td><td>${v.assignedTo ? `👤 ${esc(v.assignedTo)}` : esc(v.section || '—')}</td><td>${v.capacityTons ? n1(v.capacityTons) + ' t' : '—'}</td>
      <td>${esc(v.fuel)}</td><td>${esc(v.vipTagNo || '—')}</td><td class="num">${n0(v.lastOdometerKm)}</td>
      <td>${v.isActive ? (v.inUseBy ? `<span class="chip ok">Out with ${esc(v.inUseBy)}</span>` : '<span class="chip info">Available</span>') : '<span class="chip">Inactive</span>'}</td>
      <td><button class="ghost small" data-edit="${v.id}">Edit</button></td></tr>`).join('') : ''}
      ${carRows.map((c) => `<tr class="click" data-car="${c.id}"><td><b>${esc(c.plateNo)}</b></td><td>${esc(c.name)}${c.year ? ` <span class="small muted">${c.year}</span>` : ''}</td><td><span class="chip ${c.kind === 'private' ? 'warn' : 'info'}">${tr(c.kind === 'private' ? 'Private car' : 'Tarahum car')}</span></td><td>${c.owner ? `👤 ${esc(c.owner)}` : '—'}</td><td>—</td>
      <td>${esc(c.fuel || '')}</td><td>—</td><td class="num">${n0(c.lastOdometerKm)}</td>
      <td>${c.isActive ? (c.inUseBy != null ? `<span class="chip ok">${tr('On a trip')}${c.inUseBy ? ' · ' + esc(c.inUseBy) : ''}</span>` : '<span class="chip info">Available</span>') : '<span class="chip">Inactive</span>'}</td><td><button class="ghost small" data-cedit="${c.id}">Edit</button></td></tr>`).join('')}
      ${!list.length && !carRows.length ? '<tr><td colspan="10" class="empty">No vehicles yet. Add the vans and pickups, or import them from Excel.</td></tr>' : ''}</tbody></table></div></div>`;
  const byId = Object.fromEntries(list.map((v) => [v.id, v]));
  $$('tr[data-veh]', box).forEach((r) => r.onclick = () => (location.hash = '#/fleetvehicle/' + r.dataset.veh));
  $$('tr[data-car]', box).forEach((r) => r.onclick = () => (location.hash = '#/care/' + r.dataset.car));
  $$('[data-cedit]', box).forEach((b) => b.onclick = (e) => { e.stopPropagation(); location.hash = '#/cars?edit=' + b.dataset.cedit; });   // v0.17.51: cars are edited in Cars
  vkWire(box, q);
  dupBanner($('#dupHost', box));   // v0.17.43
  $$('[data-edit]', box).forEach((b) => b.onclick = (e) => { e.stopPropagation(); editFleetVehicle(byId[b.dataset.edit]); });
  $('#addV', box).onclick = () => editFleetVehicle(null);
  $('#impV', box).onclick = () => vehicleImport();
  $('#vip', box).onclick = () => $('#vipf', box).click();
  $('#trk', box).onclick = () => trackerImport();   // v0.15
  $('#vipf', box).onchange = async (e) => {
    const file = e.target.files[0]; if (!file) return; e.target.value = '';   // the same file can be chosen again
    const fd = new FormData(); fd.append('file', file);
    try {
      const r = await api('/api/fleet/vip-statement', { method: 'POST', form: fd });
      vipResult(r);
    } catch (err) { fail(err); }
  };
}

// ---------------------------------------------------------------- v0.17.16: vehicles from an Excel list (vans, pickups and Tarahum cars)
function vehicleImport() {
  const m = modal(tr('Import vehicles from Excel'), `<p class="muted">${tr('Choose the Excel list of vehicles. Vans and pickups go to the fleet with the section that uses them (or the person they are given to); company cars go to Tarahum cars, assigned to their person. You see everything first, nothing is saved until you press Import. A plate already in the system is updated, not added twice.')}</p>
    <div class="row" style="gap:8px;flex-wrap:wrap"><input type="file" id="viF" accept=".xlsx,.xls,.csv,.txt,.htm,.html"><a class="sm" href="#" id="viT">⬇ ${tr('Empty template')}</a></div>
    <div id="viL" style="margin-top:12px"></div>`, [{ label: tr('Close') }], { wide: true });
  m.querySelector('.modal')?.classList.add('xl');
  $('#viT', m).onclick = async (e) => { e.preventDefault(); saveBlob(await fetchBlob('/api/fleet/vehicles/import/template'), 'Tarahum vehicles - template.csv'); };
  $('#viF', m).onchange = async (e) => {
    const file = e.target.files[0]; if (!file) return;
    const L = $('#viL', m); L.innerHTML = '<div class="fx-loading"><span class="spin"></span></div>';
    const fd = new FormData(); fd.append('file', file);
    let r; try { r = await api('/api/fleet/vehicles/import/preview', { method: 'POST', form: fd }); } catch (err) { L.innerHTML = `<div class="notice bad">${esc(err.message)}</div>`; return; }
    const rows = r.rows, people = r.people;
    const personSel = (x, i) => `<select data-p="${i}" style="max-width:230px"><option value="">${x.kind === 'car' ? tr('— pool car (nobody) —') : tr('— nobody, the section uses it —')}</option>
      ${x.candidates.length ? `<optgroup label="${esc(tr('Best matches for'))} “${esc(x.assignedText || '')}”">${x.candidates.map((c) => `<option value="${c.id}" ${c.id === x.assignedId ? 'selected' : ''}>${esc(c.name)} (${Math.round(c.score * 100)}%)</option>`).join('')}</optgroup>` : ''}
      <optgroup label="${esc(tr('Everyone'))}">${people.map((p) => `<option value="${p.id}" ${p.id === x.assignedId && !x.candidates.some((c) => c.id === p.id) ? 'selected' : ''}>${esc(p.name)}</option>`).join('')}</optgroup></select>`;
    const draw = () => {
      const n = (k) => rows.filter((x) => x.kind === k).length;
      L.innerHTML = `<div class="tiles"><div class="tile"><div class="label">${tr('Fleet vans and pickups')}</div><div class="value">${n('fleet')}</div></div>
        <div class="tile"><div class="label">${tr('Tarahum cars')}</div><div class="value">${n('car')}</div></div>
        <div class="tile"><div class="label">${tr('Already in the system')}</div><div class="value">${rows.filter((x) => x.action === 'update').length}</div><div class="sub">${tr('updated')}</div></div>
        <div class="tile ${rows.some((x) => x.action === 'skip') ? 'warn' : ''}"><div class="label">${tr('Need a plate')}</div><div class="value">${rows.filter((x) => x.action === 'skip').length}</div></div></div>
      <div class="table-wrap" style="max-height:52vh"><table><thead><tr><th>✓</th><th>${tr('Goes to')}</th><th>${tr('Plate')}</th><th>${tr('Vehicle')}</th><th>${tr('Year')}</th><th>${tr('Section')}</th><th>${tr('Person')}</th><th>${tr('Active')}</th><th></th></tr></thead><tbody>
      ${rows.map((x, i) => `<tr class="${x.action === 'skip' ? 'muted' : ''}"><td><input type="checkbox" data-inc="${i}" ${x.action !== 'skip' && x.inc !== false ? 'checked' : ''}></td>
        <td><select data-k="${i}"><option value="fleet" ${x.kind === 'fleet' ? 'selected' : ''}>${tr('Fleet')}</option><option value="car" ${x.kind === 'car' ? 'selected' : ''}>${tr('Tarahum car')}</option></select></td>
        <td><input data-pl="${i}" value="${esc(x.plate)}" style="width:110px" placeholder="${esc(tr('plate'))}"></td>
        <td>${esc(x.name)}<div class="small muted">${esc(x.type)}</div></td><td>${x.year ?? '—'}</td>
        <td>${x.kind === 'fleet' ? `<input data-s="${i}" value="${esc(x.section || '')}" style="width:140px">` : '—'}</td>
        <td>${personSel(x, i)}</td><td><input type="checkbox" data-a="${i}" ${x.active ? 'checked' : ''}></td>
        <td>${x.action === 'update' ? `<span class="chip info">${tr('update')}</span>` : x.action === 'skip' ? `<span class="chip warn">${tr('no plate')}</span>` : `<span class="chip ok">${tr('new')}</span>`}${x.note ? `<div class="small muted">${esc(tr(x.note))}</div>` : ''}</td></tr>`).join('')}</tbody></table></div>
      <div class="row" style="justify-content:flex-end;margin-top:10px"><button class="primary" id="viGo">📥 ${tr('Import')} (<span id="viN"></span>)</button></div>`;
      const count = () => { $('#viN', L).textContent = $$('[data-inc]', L).filter((c) => c.checked).length; };
      $$('[data-inc]', L).forEach((c) => c.onchange = () => { rows[+c.dataset.inc].inc = c.checked; count(); });
      $$('[data-k]', L).forEach((c) => c.onchange = () => { rows[+c.dataset.k].kind = c.value; rows[+c.dataset.k].type = c.value === 'car' ? 'Car' : (rows[+c.dataset.k].type === 'Car' ? 'Van' : rows[+c.dataset.k].type); draw(); });
      $$('[data-pl]', L).forEach((c) => c.oninput = () => { const x = rows[+c.dataset.pl]; x.plate = c.value; const box = $(`[data-inc="${c.dataset.pl}"]`, L); if (c.value.replace(/[^A-Za-z0-9]/g, '').length >= 3 && x.action === 'skip') { x.action = 'new'; box.checked = true; x.inc = true; count(); } });
      $$('[data-s]', L).forEach((c) => c.oninput = () => { rows[+c.dataset.s].section = c.value; });
      $$('[data-p]', L).forEach((c) => c.onchange = () => { rows[+c.dataset.p].assignedId = c.value || null; });
      $$('[data-a]', L).forEach((c) => c.onchange = () => { rows[+c.dataset.a].active = c.checked; });
      count();
      $('#viGo', L).onclick = (ev) => runBusy(ev.currentTarget, async () => {
        const body = { rows: rows.map((x, i) => ({ kind: x.kind, plate: x.plate, name: x.name, make: x.make, model: x.model, year: x.year, type: x.type,
          section: x.kind === 'fleet' && !x.assignedId ? (x.section || null) : null, assignedId: x.assignedId || null, active: !!x.active,
          include: !!$(`[data-inc="${i}"]`, L)?.checked })) };
        const res = await api('/api/fleet/vehicles/import/apply', { method: 'POST', body });
        L.innerHTML = `<div class="notice ok">✓ <b>${res.added}</b> ${tr('added')} · <b>${res.updated}</b> ${tr('updated')} · ${res.skipped} ${tr('left out')}.</div>
          <p class="small muted">${tr('Next: open each vehicle to add its ENOC tag, registration and insurance dates (or upload the papers in Vehicle care). Tarahum cars use a standard fuel figure until their bills measure it.')}</p>`;
        route();
      });
    };
    draw();
  };
}

async function editFleetVehicle(v) {
  const isNew = !v;
  const people = (await api('/api/fleet/fines/options').catch(() => ({ people: [] }))).people;   // v0.17.16: section / person it is given to
  v = v || { type: 'Pickup', fuel: 'Petrol', isActive: true, odometerDigitCount: 6 };
  modal(isNew ? 'Add vehicle' : 'Edit ' + v.plateNo, `<div class="form">
    ${plateFields(v.plateNo)}
    ${field('Vehicle (make / model)', `<input name="name" value="${esc(v.name || '')}" placeholder="e.g. Isuzu 3-ton pickup">`)}
    ${field('Type', `<select name="type">${['Pickup', 'Van', 'Truck', 'Other'].map((t) => opt(t, t, v.type)).join('')}</select>`)}
    ${field('Load capacity (tons)', `<input name="capacityTons" data-type="number" type="number" step="0.1" value="${v.capacityTons ?? ''}">`)}
    ${field('Cargo length (m)', `<input name="cargoLengthM" data-type="number" type="number" step="0.01" value="${v.cargoLengthM ?? ''}">`)}
    ${field('Cargo width (m)', `<input name="cargoWidthM" data-type="number" type="number" step="0.01" value="${v.cargoWidthM ?? ''}">`)}
    ${field('Cargo height (m)', `<input name="cargoHeightM" data-type="number" type="number" step="0.01" value="${v.cargoHeightM ?? ''}">`)}
    ${field('Fuel', `<select name="fuel">${['Petrol', 'Diesel'].map((t) => opt(t, t, v.fuel)).join('')}</select>`)}
    ${field('ENOC VIP tag no.', `<input name="vipTagNo" data-type="nullable" value="${esc(v.vipTagNo || '')}">`)}
    ${!isNew ? field(tr('Falcon tracker IMEI'), `<input name="trackerImei" data-nomic inputmode="numeric" maxlength="20" value="${esc(v.trackerImei || '')}" placeholder="869066062147831">`) : ''}
    ${field('Fuel use L/100 km (only if no maker\'s figure or statement)', `<input name="lPer100Km" data-type="number" type="number" step="0.1" value="${v.lPer100Km ?? ''}" placeholder="pickup ~15">`)}
    ${field('Odometer digits', `<input name="odometerDigitCount" data-type="number" type="number" min="4" max="8" value="${v.odometerDigitCount ?? 6}">`)}
    ${field('Odometer display', `<select name="odometerDisplayType" data-type="nullable">${[['', 'Not sure'], ['DigitalSegment', 'LCD (segment digits)'], ['DigitalTft', 'Screen (TFT)'], ['Mechanical', 'Rolling numbers']].map(([k, l]) => opt(k, l, v.odometerDisplayType || '')).join('')}</select>`)}
    ${field(tr('Section that uses it'), `<input name="section" data-type="nullable" value="${esc(v.section || '')}" placeholder="${esc(tr('e.g. In-Kind Donation'))}">`)}
    ${field(tr('Given to (one person)'), `<select name="assignedToId" data-type="nullable"><option value="">${tr('— nobody, the section uses it —')}</option>${people.map((p) => opt(p.id, p.fullName, v.assignedToId)).join('')}</select>`)}
    <label class="check full"><input type="checkbox" name="isActive" ${v.isActive ? 'checked' : ''}> Active</label></div>`,
    [...(!isNew ? [{ label: '🗑 ' + tr('Delete'), cls: 'danger', onClick: async (m, close) => { close(); deleteVehicle(v.id, v.plateNo); } }] : []),
      { label: 'Cancel' }, { label: 'Save', cls: 'primary', onClick: async (m, close) => {
      const f = readForm(m);
      f.plateNo = plateJoin(f);   // v0.17.48: plate code + plate number
      const imeiNew = f.trackerImei; delete f.trackerImei;
      if (!isNew && imeiNew !== undefined && imeiNew !== (v.trackerImei || '')) await api('/api/falcon/imei', { method: 'PUT', body: { vehicleId: v.id, imei: imeiNew } });   // v0.17.49
      if (!f.plateNo) throw new Error(tr('Plate number is needed.'));
      await api(isNew ? '/api/fleet/vehicles' : '/api/fleet/vehicles/' + v.id, { method: isNew ? 'POST' : 'PUT', body: f });
      close(); toast('Saved', 'ok'); route();
    } }]);
}

// ---------------------------------------------------------------- one vehicle: register, timeline, documents, costs (points 22-28)
const REC_KINDS = ['Service', 'Repair', 'Tyres', 'Registration', 'Insurance', 'Permit', 'Purchase', 'Fine', 'Accident', 'CarWash', 'Fuel', 'Other'];   // v0.17.15/16: car wash and petrol bills
async function pageFleetVehicle(el, id) {
  const r = await api('/api/fleet/vehicles/' + id);
  const v = r.vehicle, c = r.lastYear;
  const [sc, sl] = V_STATUS[v.status] || ['info', v.status];
  el.innerHTML = `<div class="page-head"><div><a href="#/fleet?t=vehicles" class="small">‹ Vehicles</a><h1>${esc(v.plateNo)} · ${esc(v.name || ((v.make || '') + ' ' + (v.model || '')))}</h1>
      <div class="muted">${esc(v.type)} · ${esc(v.fuel)} · ${v.year || ''} <span class="chip ${sc}">${esc(sl)}</span></div></div><div class="spacer"></div>
      <a class="btn primary" href="#/care/${v.id}">📷 ${tr('Inspection and checklist')}</a><button id="rep">Cost and history report</button><button id="repAr">التقرير بالعربية</button></div>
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
        ${field(tr('Next oil change at (km)'), `<input name="oilNextKm" data-type="number" type="number" value="${v.oilNextKm ?? ''}" data-oil="1">`)}
        <div class="small muted full">🛢️ ${v.oilLastDate ? `${tr('Last oil change')} ${esc(v.oilLastDate)}${v.oilLastKm != null ? ' · ' + n0(v.oilLastKm) + ' km' : ''} · ` : ''}${v.oilNextKm != null ? `${tr('next at')} ${n0(v.oilNextKm)} km${v.oilNextSource ? ' (' + esc(tr(v.oilNextSource)) + ')' : ''}` : tr('Read from the workshop bills: the km for the next oil change is taken from the bill when it is written there.')}</div>
        <div class="full"><button class="primary" id="saveReg">Save register</button></div></div></div>
      <div class="card"><h2>Documents and records</h2>
        <p class="muted small">Upload registration cards, insurance policies, workshop invoices or permits, new or old. ${r.aiReady ? 'The AI reads the dates, amounts and numbers, and you confirm them before they are saved.' : 'The AI service is not set up yet, so you fill in the details yourself (Settings → AI services).'}</p>
        <div style="display:flex;gap:8px;flex-wrap:wrap"><button class="primary" id="doc">Upload document</button><input type="file" id="docf" accept=".pdf,.jpg,.jpeg,.png,.webp" hidden><button id="addRec">+ Add record</button></div></div></div>
    <div class="card"><div class="row" style="align-items:center;gap:8px;flex-wrap:wrap"><h2 style="margin:0">Timeline</h2><span class="spacer"></span><span class="small muted" id="tlN"></span><button class="sm danger" id="tlDel" disabled>🗑 ${tr('Delete selected')}</button></div>
      <div class="table-wrap"><table><thead><tr><th style="width:30px"><input type="checkbox" id="tlAll" title="${esc(tr('Select all'))}" aria-label="${esc(tr('Select all'))}" style="width:auto"></th><th>Date</th><th>What</th><th>Details</th><th class="num">km</th><th class="num">AED</th><th></th></tr></thead><tbody>
      ${r.timeline.map((x) => x.type === 'record' ? `<tr class="${x.confirmed ? '' : 'warnrow'}"><td><input type="checkbox" data-sel="${x.id}" style="width:auto"></td><td>${esc(x.date)}</td><td><b>${esc(x.kind)}</b>: ${esc(x.title)}${x.confirmed ? '' : ' <span class="chip warn">To confirm</span>'}${x.estimateAed != null && x.costAed == null ? ` <span class="chip warn">${tr('Estimate')}</span>` : ''}${x.supporting ? ` <span class="chip">${tr('Supporting')}</span>` : ''}${x.warnings ? ` <span class="chip bad" title="${esc(x.warnings)}">⚠</span>` : ''}</td>
          <td class="small">${esc(x.details || '')}${x.expiryDate ? ` · until ${esc(x.expiryDate)}` : ''}${x.workshop ? ' · ' + esc(x.workshop) : ''}${x.referenceNo ? ' · ' + esc(x.referenceNo) : ''}${x.sharePct ? ` · ${x.sharePct}% ${tr('share')}` : ''}</td>
          <td class="num">${x.odometerKm != null ? n0(x.odometerKm) : ''}</td><td class="num">${x.costAed != null ? aed(x.costAed) : x.estimateAed != null ? `<span class="muted" title="${esc(tr('Estimate – not counted yet'))}">(${aed(x.estimateAed)})</span>` : ''}</td>
          <td style="white-space:nowrap"><a href="#" data-rdet="${x.id}">${tr('Details')}</a> ${x.hasDocument ? `· <a href="#" data-doc="${x.id}">Document</a> ` : ''}<button class="ghost small" data-rec="${x.id}">Edit</button></td></tr>`
        : x.type === 'fuel' ? `<tr><td></td><td>${esc(monthLabel(x.date))}</td><td>Fuel</td><td class="small">${x.days} working days · ${n0(x.km)} km · ${n1(x.litres)} L${x.fromStatement ? ' (ENOC VIP statement)' : ' (estimate)'}</td><td></td><td class="num">${aed(x.costAed)}</td><td></td></tr>`
        : `<tr><td></td><td>${esc(x.date)}</td><td>Acquired by Tarahum</td><td></td><td></td><td class="num">${x.purchasePriceAed != null ? aed(x.purchasePriceAed) : ''}</td><td></td></tr>`).join('') || '<tr><td colspan="7" class="empty">Nothing yet. Upload the vehicle\'s documents to build its history.</td></tr>'}</tbody></table></div></div>`;
  const recById = Object.fromEntries(r.timeline.filter((x) => x.type === 'record').map((x) => [x.id, x]));
  // v0.17.36 (asked 28 Dec 2026): select records (or all) and delete them together; the bill details window from the timeline
  const selBoxes = () => $$('[data-sel]', el);
  const selUpd = () => { const n = selBoxes().filter((c) => c.checked).length; $('#tlDel').disabled = !n; $('#tlN').textContent = n ? `${n} ${tr('selected')}` : ''; };
  $('#tlAll').onchange = (e) => { selBoxes().forEach((c) => (c.checked = e.target.checked)); selUpd(); };
  selBoxes().forEach((c) => c.onchange = selUpd);
  $('#tlDel').onclick = () => {
    const ids = selBoxes().filter((c) => c.checked).map((c) => c.dataset.sel);
    modal(tr('Delete records'), `<p>${ids.length} ${tr('record(s) will be deleted from this vehicle. A copy is kept and the delete is in the audit log; the document files stay on the server.')}</p>${field(tr('Type DELETE to confirm'), '<input name="confirm" autocomplete="off">', 'full')}`,
      [{ label: tr('Cancel') }, { label: tr('Delete'), cls: 'danger', onClick: async (m, close) => {
        const x = await api('/api/fleet/records/delete', { method: 'POST', body: { ids, confirm: readForm(m).confirm } }); close(); toast(`${x.deleted} ${tr('deleted')}`, 'ok'); route();
      } }]);
  };
  let careVehs = null;
  $$('[data-rdet]', el).forEach((a) => a.onclick = async (e) => { e.preventDefault(); careVehs ||= (await api('/api/care/vehicles')).vehicles; billDetails(a.dataset.rdet, careVehs, () => route()); });
  $('#saveReg').onclick = async () => { try { const f = readForm($('#reg')); f.oilEdited = (f.oilNextKm ?? null) !== (v.oilNextKm ?? null); await api(`/api/fleet/vehicles/${id}/register`, { method: 'PUT', body: f }); toast('Saved', 'ok'); route(); } catch (e) { fail(e); } };
  const vrep = (lang) => docView({ title: tr('Vehicle report'), langs: true, lang,
    view: (l) => ({ url: `/api/fleet/vehicles/${id}/report?lang=${l}` }),
    pdf: async (l) => ({ blob: await pdfOr(() => fetchBlob(`/api/fleet/vehicles/${id}/report?lang=${l}&format=pdf`), () => fetchBlob(`/api/fleet/vehicles/${id}/report?lang=${l}`)), name: `Vehicle report ${r.vehicle?.plateNo || ''} ${l.toUpperCase()}.pdf` }),
    xlsx: async (l) => ({ blob: await fetchBlob(`/api/fleet/vehicles/${id}/report?lang=${l}&format=xlsx`), name: `Vehicle report ${r.vehicle?.plateNo || ''} ${l.toUpperCase()}.xlsx` }) });
  $('#rep').onclick = () => vrep('en');
  $('#repAr').onclick = () => vrep('ar');
  $('#mv').onclick = async (e) => { const b = e.target; b.disabled = true; b.innerHTML = '<span class="spin"></span>'; try { await api(`/api/fleet/vehicles/${id}/market-value`, { method: 'POST' }); route(); } catch (err) { fail(err); b.disabled = false; b.textContent = 'Try again'; } };
  $$('[data-doc]', el).forEach((a) => a.onclick = (e) => { e.preventDefault(); openDocument(`/api/fleet/records/${a.dataset.doc}/document`, tr('Document')); });
  $$('[data-rec]', el).forEach((b) => b.onclick = () => editRecord(id, recById[b.dataset.rec]));
  $('#addRec').onclick = () => editRecord(id, null);
  $('#doc').onclick = () => $('#docf').click();
  $('#docf').onchange = async (e) => {
    const file = e.target.files[0]; if (!file) return;
    // v0.17.34 (agreed 28 Dec 2026): a PDF of many bills scanned together is split into its bills (each checked on its own card)
    if (/\.pdf$/i.test(file.name) && typeof billSplitFlow === 'function' && (await billPageCount(file)) > 1) {
      let box = $('#docSplit'); if (!box) { box = document.createElement('div'); box.id = 'docSplit'; box.className = 'card'; $('#doc').closest('.card').after(box); }
      box.scrollIntoView({ behavior: 'smooth', block: 'start' });
      try { const vs = (await api('/api/care/vehicles')).vehicles; await billSplitFlow(file, box, vs, () => setTimeout(route, 2500), id); } catch (err) { box.innerHTML = `<div class="notice warn">${esc(err.message)}</div>`; }
      e.target.value = '';
      return;
    }
    const fd = new FormData(); fd.append('file', file);
    const b = $('#doc'); b.disabled = true; b.innerHTML = '<span class="spin"></span> Reading…';
    try {
      const res = await api(`/api/fleet/vehicles/${id}/documents`, { method: 'POST', form: fd });
      if (!res.plateMatches) toast(`The document shows plate ${res.plateOnDocument}, not ${v.plateNo}. Check it before confirming.`, 'error');
      if (res.duplicateOf) toast(`${tr('This looks like a bill already saved')}: ${res.duplicateOf}`, 'error');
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
  const vk = vkNow(q);
  const tab = q.get('t') || 'costs';
  const go = (a, b) => (location.hash = `#/fleet?t=${tab}&from=${a}&to=${b}${vk !== 'all' ? '&vk=' + vk : ''}`);
  const rows = r.vehicles.filter((v) => vk === 'all' || (v.kind || 'fleet') === vk);
  const months = r.fuelByMonth[0]?.months.map((m) => m.month) || [];
  box.innerHTML = `<div class="card"><div class="filters" style="margin:0;gap:8px;align-items:center">From <input type="date" id="f1" value="${f}"> to <input type="date" id="f2" value="${t}"></div></div>
    ${r.renewals.length ? `<div class="card"><h2>Renewals and services (next 60 days)</h2><table><tbody>${r.renewals.map((x) => `<tr class="click" data-veh="${x.vehicleId}" data-vk="${x.kind || 'fleet'}"><td><b>${esc(x.plateNo)}</b></td><td>${esc(x.what)}</td><td>${x.due ? esc(x.due) : n0(x.dueKm) + ' km'}</td><td>${x.overdue ? '<span class="chip bad">Overdue</span>' : '<span class="chip warn">Due</span>'}</td></tr>`).join('')}</tbody></table></div>` : ''}
    <div class="card"><h2>Spend per vehicle (costliest first)</h2><div class="small muted" style="margin:-4px 0 6px">${tr('Private cars: only what Tarahum pays (official trips) and the bills filed on them.')}</div><div class="table-wrap"><table><thead><tr><th>Vehicle</th><th class="num">Fuel</th><th class="num">Maintenance</th><th class="num">Registration / insurance</th><th class="num">Other</th><th class="num">Total AED</th><th class="num">km</th><th class="num">AED / km</th><th class="num">Collections</th></tr></thead><tbody>
      ${rows.map((v) => `<tr class="click" data-veh="${v.id}" data-vk="${v.kind === 'fleet' || !v.kind ? 'fleet' : 'car'}"><td><b>${esc(v.plateNo)}</b>${v.kind && v.kind !== 'fleet' ? ` <span class="chip ${v.kind === 'private' ? 'warn' : 'info'}">${tr(v.kind === 'private' ? 'Private car' : 'Tarahum car')}</span>` : ''}<div class="small muted">${esc(v.name)}${v.owner ? ' · 👤 ' + esc(v.owner) : ''}${v.status ? ' · ' + esc((V_STATUS[v.status] || [, v.status])[1]) : ''}</div></td><td class="num">${aed(v.fuel)}</td><td class="num">${aed(v.maintenance)}</td><td class="num">${aed(v.renewals)}</td><td class="num">${aed(v.other)}</td><td class="num"><b>${aed(v.total)}</b></td><td class="num">${n0(v.km)}</td><td class="num">${v.perKm != null ? aed(v.perKm) : '—'}</td><td class="num">${v.kind && v.kind !== 'fleet' ? '—' : v.collections}</td></tr>`).join('') || '<tr><td colspan="9" class="empty">No vehicles.</td></tr>'}</tbody></table></div></div>
    <div id="vipUnl"></div>
    <div class="card"><h2>Fuel cost by month (AED)</h2><div class="table-wrap"><table><thead><tr><th>Vehicle</th>${months.map((m) => `<th class="num">${esc(monthLabel(m))}</th>`).join('')}</tr></thead><tbody>
      ${r.fuelByMonth.map((v) => `<tr><td>${esc(v.plateNo)}</td>${v.months.map((m) => `<td class="num">${m.costAed ? aed(m.costAed) : '—'}</td>`).join('')}</tr>`).join('')}</tbody></table></div>
      <div class="small muted">From ENOC VIP statements where uploaded, otherwise estimated from the working days.</div></div>`;
  $('#f1', box).onchange = (e) => go(e.target.value, t);
  $('#f2', box).onchange = (e) => go(f, e.target.value);
  $$('tr[data-veh]', box).forEach((row) => row.onclick = () => (location.hash = (row.dataset.vk === 'car' ? '#/care/' : '#/fleetvehicle/') + row.dataset.veh));
  vipUnlinked($('#vipUnl', box));   // v0.17.47
}

// ================================================================ v0.13.40 (agreed 23 Dec 2026)
// Donors dashboard (office): requests on the left by status (New / In progress / Completed / Cancelled & rejected), search by
// name or phone through every date, newest or oldest first, 10–100 per page; the chosen request's details on the right with
// its actions, the donor's earlier requests, and "New request for this donor" (filled in from the earlier one).
const RQ_GROUPS = { new: 'New', prog: 'In progress', done: 'Completed', cr: 'Cancelled / rejected', arch: 'Archived duplicates' };
const RQ_TONE = { Pending: 'warn', Arrived: 'info', Loading: 'info', Collected: 'ok', Rejected: 'bad', Cancelled: 'grey', NotAvailable: 'bad' };

function jobEditor(j, drivers, done) {
  const isNew = !j?.id;
  j = j || {};
  const em = modal(isNew ? tr('Add donor') : tr('Edit') + ' ' + j.donorName, `<div class="form">
    ${field('Date', `<input type="date" name="date" value="${esc(j.date || dubaiToday())}">`)}
    ${field('Driver', `<select name="driverId" data-type="nullable"><option value="">— not assigned —</option>${drivers.map((d) => opt(d.id, d.fullName, j.driverId)).join('')}</select>`)}
    ${field('Donor name', `<input name="donorName" value="${esc(j.donorName || '')}">`)}
    ${field('Donor mobile', `<input name="donorPhone" data-type="nullable" value="${esc(j.donorPhone || '')}">`)}
    ${field('Address / area', `<input name="address" data-type="nullable" value="${esc(j.address || '')}">`, 'full')}
    ${field('Google Maps link (or "lat, lng")', `<input name="mapLink" data-type="nullable" value="${esc(j.mapLink || (j.lat != null ? `${j.lat}, ${j.lng}` : ''))}">`, 'full')}
    ${field('Items', `<textarea name="items" data-type="nullable" rows="2">${esc(j.items || '')}</textarea>`, 'full')}
    ${field('Note for the driver', `<input name="notes" data-type="nullable" value="${esc(j.notes || '')}">`, 'full')}
    ${field('Order in the day', `<input name="sequence" data-type="number" type="number" min="0" value="${j.sequence ?? ''}">`)}</div>
    ${j.fromId ? `<div class="small muted" style="margin-top:8px">${tr('Filled in from the donor\'s earlier request. Check the date, items and driver.')}</div>` : ''}`,
    [...(!isNew && j.status === 'Pending' ? [{ label: tr('Delete'), cls: 'danger', onClick: async (m, close) => { await api('/api/fleet/jobs/' + j.id, { method: 'DELETE' }); close(); done?.(); } }] : []),
      { label: tr('Cancel') }, { label: tr('Save'), cls: 'primary', onClick: async (m, close) => {
        const f = readForm(m);
        if (!f.donorName) throw new Error(tr('Donor name is needed.'));
        const r = await api(isNew ? '/api/fleet/jobs' : '/api/fleet/jobs/' + j.id, { method: isNew ? 'POST' : 'PUT', body: f });
        close(); toast(tr('Saved'), 'ok'); done?.(r);
      } }]);
  if (!isNew && j.id) driversByDistance(em, j.id);
}

/** v0.17.16 (agreed 27 Dec 2026): the driver list of a donor, nearest first (where the van is now, else his nearest stop, else Tarahum). */
async function driversByDistance(m, jobId) {
  const sel = m && $('select[name=driverId]', m); if (!sel) return;
  let r; try { r = await api(`/api/fleet/jobs/${jobId}/nearest-drivers`); } catch { return; }
  if (!r.hasLocation || !r.drivers?.length) return;
  const cur = sel.value;
  sel.innerHTML = `<option value="">${tr('— not assigned —')}</option>` + r.drivers.map((d, i) =>
    `<option value="${d.driverId}" ${d.driverId === cur ? 'selected' : ''}>${esc(d.name)} · ${d.km != null ? d.km + ' km' : '—'}${i === 0 ? ' · ' + tr('closest') : ''} · ${d.stopsLeft} ${tr('stops left')}</option>`).join('');
  const best = r.drivers[0];
  const hint = document.createElement('div'); hint.className = 'small dist-hint';
  hint.innerHTML = `📍 ${tr('Sorted by distance')}: <b>${esc(best.name)}</b> ${tr('is closest')} (${best.km} km ${esc(tr(best.from))}, ${best.stopsLeft} ${tr('stops left')}).`;
  sel.closest('.field, label, div')?.appendChild(hint);
}

async function fleetRequests(box, q) {
  const crew = await api('/api/fleet/crew');
  const drivers = crew.filter((c) => c.fleetRole === 'Driver');
  const S = {
    group: q.get('g') || null, q: '', sort: localStorage.getItem('rq-sort') || 'desc', page: 1, size: +(localStorage.getItem('rq-size') || 10),
    from: q.get('from') || ymd(new Date(Date.now() + 4 * 3600000 - 30 * 864e5)), to: q.get('to') || '', drv: q.get('drv') || '',
    pick: q.get('id') || null, res: null, byId: {},
  };
  box.innerHTML = `<div class="card"><div class="filters" style="margin:0;gap:8px;align-items:center">
      <label class="small muted">${tr('From')} <input type="date" id="rFrom" value="${S.from}"></label>
      <label class="small muted">${tr('To')} <input type="date" id="rTo" value="${S.to}"></label>
      <select id="rDrv"><option value="">${tr('All drivers')}</option>${drivers.map((d) => opt(d.id, d.fullName, S.drv)).join('')}</select>
      <div class="spacer"></div><button id="nearBtn">💡 ${tr('Nearby donors')}</button><button id="bestOrd">${tr('Best order for a day')}</button><button id="tpl">${tr('Excel template')}</button><button id="upload">${tr('Upload Excel')}</button><input type="file" id="xl" accept=".xlsx,.xls,.csv,.txt,.htm,.html" hidden>
      <button class="primary" id="addJob">+ ${tr('Add donor')}</button></div></div>
    <div class="sel-bar" id="selBar" hidden><b id="selN">0</b> ${tr('selected')}
      <select id="bDrv"><option value="">${tr('Keep driver')}</option><option value="none">${tr('— not assigned —')}</option>${drivers.map((d) => opt(d.id, d.fullName)).join('')}</select>
      <input type="date" id="bDate" title="${esc(tr('New date'))}">
      <button class="primary" id="bApply">${tr('Apply')}</button><button class="danger" id="bCancel">${tr('Cancel donors')}</button><button id="bClear">${tr('Clear')}</button></div>
    <div id="dupBox"></div>
    <div class="rq">
      <div class="card rq-list">
        <div class="rq-head">
          <div class="row"><select id="rGroup" class="rq-group" aria-label="${esc(tr('Status'))}"></select>
            <button id="rSort" class="rq-sort"></button></div>
          <div class="row"><input id="rQ" type="search" placeholder="${esc(tr('Search donor name or phone'))}" autocomplete="off">
            <label class="small rq-all" id="rAllWrap"><input type="checkbox" id="rAll"> ${tr('All')}</label></div>
        </div>
        <div id="rRows" class="rq-rows"></div>
        <div class="rq-foot"><span id="rCount"></span><span class="row"><label class="small muted" for="rSize">${tr('Per page')}</label>
          <select id="rSize">${[10, 25, 50, 100].map((n) => `<option ${n === S.size ? 'selected' : ''}>${n}</option>`).join('')}</select>
          <button id="rPrev" aria-label="${esc(tr('Previous page'))}">‹</button><button id="rNext" aria-label="${esc(tr('Next page'))}">›</button></span></div>
      </div>
      <div class="card rq-det" id="rDet"></div>
    </div>`;

  const keep = () => history.replaceState(null, '', `#/fleet?t=schedule&g=${S.group || ''}&from=${S.from}&to=${S.to}${S.drv ? '&drv=' + S.drv : ''}${S.pick ? '&id=' + S.pick : ''}`);
  const sortLbl = () => $('#rSort', box).textContent = S.sort === 'desc' ? tr('Newest first') + ' ↓' : tr('Oldest first') + ' ↑';
  sortLbl();
  const tag = (j) => [
    j.late ? `<span class="chip bad">${tr('Late')}</span>` : '',
    j.rescheduledFrom ? `<span class="chip info" title="${esc(j.rescheduleReason || '')}">↻ ${tr('Rescheduled from')} ${fmtDate(j.rescheduledFrom + 'T08:00:00Z')}</span>` : '',
  ].join(' ');
  const statusLbl = (s) => tr({ Pending: 'New', Arrived: 'At the donor', Loading: 'Loading', Collected: 'Collected', Rejected: 'Rejected', Cancelled: 'Cancelled', NotAvailable: 'Not available' }[s] || s);

  const load = async (keepPick) => {
    const p = new URLSearchParams({ sort: S.sort, page: S.page, size: S.size, from: S.from });
    if (S.group) p.set('group', S.group); if (S.q) p.set('q', S.q); if (S.to) p.set('to', S.to); if (S.drv) p.set('driverId', S.drv);
    $('#rRows', box).innerHTML = '<div class="fx-loading"><span class="spin"></span></div>';
    const r = S.res = await api('/api/fleet/requests?' + p);
    if (r.donors) r.items = r.items.map((x) => ({ ...x.row, requestCount: x.requestCount }));
    S.group = r.group;
    r.items.forEach((j) => S.byId[j.id] = j);
    $('#rGroup', box).innerHTML = Object.entries(RQ_GROUPS).map(([k, l]) => `<option value="${k}" ${k === r.group ? 'selected' : ''}>${esc(tr(l))} (${r.counts[k] || 0})</option>`).join('');
    $('#rGroup', box).disabled = !!S.q;
    const sel = r.group === 'new' && !S.q;
    $('#rAllWrap', box).hidden = !sel;
    $('#rRows', box).innerHTML = r.items.length ? r.items.map((j) => `<div class="rq-row ${j.id === S.pick ? 'on' : ''}" data-id="${j.id}" tabindex="0" role="button">
        ${sel ? `<input type="checkbox" class="jsel" value="${j.id}" aria-label="${esc(tr('Select'))} ${esc(j.donorName)}">` : ''}
        <div class="rq-main"><div class="rq-top"><b>${esc(j.donorName)}</b><span class="chip ${RQ_TONE[j.status] || 'grey'}">${esc(statusLbl(j.status))}</span></div>
          <div class="small muted"><bdi dir="ltr">${esc(j.donorPhone || '')}</bdi>${j.address ? ' · ' + esc(j.address) : ''}</div>
          <div class="small muted">${fmtDate(j.date + 'T08:00:00Z')} · ${esc(j.driverName || tr('No driver'))} ${tag(j)}${j.requestCount > 1 ? ` <span class="chip info">${j.requestCount} ${tr('requests')}</span>` : ''}</div></div></div>`).join('')
      : `<div class="empty">${S.q ? tr('No donor found with that name or number.') : tr('Nothing here.')}</div>`;
    const a = (r.page - 1) * r.size;
    $('#rCount', box).textContent = r.total ? `${a + 1}–${Math.min(r.total, a + r.size)} ${tr('of')} ${r.total}` : '0';
    $('#rPrev', box).disabled = r.page <= 1; $('#rNext', box).disabled = a + r.size >= r.total;
    $$('.rq-row', box).forEach((row) => {
      const open = (e) => {
        if (e.target.classList.contains('jsel')) return;
        if (picked().length) { $$('.jsel', box).forEach((c) => c.checked = false); $('#selBar', box).hidden = true; $$('.rq-row', box).forEach((r) => r.classList.remove('ticked')); lastSel = 0; }
        S.pick = row.dataset.id; $$('.rq-row', box).forEach((x) => x.classList.toggle('on', x === row)); details(); keep();
      };
      row.onclick = open; row.onkeydown = (e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); open(e); } };
    });
    $$('.jsel', box).forEach((c) => c.onchange = syncSel); syncSel();
    if (!keepPick || !S.byId[S.pick]) S.pick = r.items[0]?.id || null;
    $$('.rq-row', box).forEach((x) => x.classList.toggle('on', x.dataset.id === S.pick));
    details(); keep();
  };

  const details = async () => {
    const d = $('#rDet', box);
    const j = S.byId[S.pick];
    if (!j) { d.innerHTML = `<div class="empty">${tr('Choose a request on the left to see its details.')}</div>`; return; }
    const open = ['Pending', 'Arrived', 'Loading'].includes(j.status);
    const row = (k, v) => v ? `<div class="rq-kv"><span>${esc(tr(k))}</span><b>${v}</b></div>` : '';
    const go = j.lat != null ? `https://www.google.com/maps/dir/?api=1&destination=${j.lat},${j.lng}` : j.mapLink;
    const back = S.back && S.back !== j.id && !$$('.rq-row', box).some((x) => x.dataset.id === j.id) ? S.back : null;
    if (!back) S.back = null;
    d.innerHTML = `${back ? `<button class="rq-back" id="rBack">← ${tr('Back to')} ${esc(S.byId[back]?.donorName || '')} · ${tr('this is an earlier request')}</button>` : ''}<div class="rq-dh"><div><h3>${esc(j.donorName)}</h3><div class="small muted">${fmtDate(j.date + 'T08:00:00Z')}${j.sequence ? ` · ${tr('stop')} ${j.sequence}` : ''}</div></div>
        <span class="chip ${RQ_TONE[j.status] || 'grey'}">${esc(statusLbl(j.status))}</span></div>
      ${j.rescheduledFrom ? `<div class="rq-note info">↻ ${tr('Rescheduled from')} ${fmtDate(j.rescheduledFrom + 'T08:00:00Z')}${j.rescheduleReason ? ' – ' + esc(j.rescheduleReason) : ''}</div>` : ''}
      ${j.archived ? `<div class="rq-note warn">${tr('Archived')}: ${esc(j.archivedReason || '')} ${tr('Deleted on')} ${fmtDate(j.deleteOn + 'T08:00:00Z')}. <button class="mini" data-a="restore">${tr('Restore')}</button></div>` : ''}
      ${j.late ? `<div class="rq-note bad">${tr('Late')}: ${tr('not collected by')} ${LATE_AT}</div>` : ''}
      ${['Rejected', 'Cancelled', 'NotAvailable'].includes(j.status) ? `<div class="rq-note bad"><b>${esc(statusLbl(j.status))}${j.rejectReason ? ': ' + esc(tr(REJECT[j.rejectReason] || j.rejectReason)) : ''}</b>${j.outcomeNote ? ' – ' + esc(LANG === 'ar' && j.outcomeNoteAr ? j.outcomeNoteAr : j.outcomeNote) : ''}</div>` : ''}
      <div class="rq-sec" id="rDonor"><h4>${tr('Donor')}</h4>
        ${row('Phone', j.donorPhone ? `<a href="tel:${esc(j.donorPhone)}">${esc(j.donorPhone)}</a>` : '')}
        ${row('Address', esc(j.address || ''))}
        ${row('Map', go ? `<a href="${esc(go)}" target="_blank" rel="noopener">${tr('Open in Google Maps')}</a>` : `<span class="bad">${tr('No location')}</span>`)}</div>
      <div class="rq-sec"><h4>${tr('Request')}</h4>
        ${row('Items', esc(j.items || '—'))}
        ${row('Driver', esc(j.driverName || tr('— not assigned —')) + (j.vehiclePlate ? ' · ' + esc(j.vehiclePlate) : ''))}
        ${row('Notes', esc(j.notes || ''))}
        ${row('Arrived', j.arrivedUtc ? fmtTime(j.arrivedUtc) + (j.minutesThere != null ? ` · ${mins(j.minutesThere)} ${tr('there')}` : '') : '')}</div>
      ${j.status === 'Collected' || j.itemsCollected ? `<div class="rq-sec"><h4>${tr('Collected')}</h4>
        ${row('Items', `${n0(j.itemsCollected)}${j.itemsRejected ? ` · ${n0(j.itemsRejected)} ${tr('rejected')}` : ''}`)}
        ${row('Value', j.valueAed ? `${n0(j.valueAed)} AED (${tr('est.')})` : '')}
        ${row('Photos', j.photos ? `${j.photos}` : '')}</div>` : ''}
      <div class="rq-sec"><h4>${tr('Actions')}</h4><div class="rq-acts">
        ${j.status === 'Pending' ? `<button data-a="edit">${tr('Edit')} / ${tr('assign driver')} / ${tr('change date')}</button>` : ''}
        ${j.status !== 'Pending' && FINISHED.includes(j.status) ? `<button data-a="record">${tr('View record and report')}</button>` : ''}
        ${['Arrived', 'Loading'].includes(j.status) ? `<a class="btn" href="#/fleet?t=today">${tr('Open on map')}</a>` : ''}
        ${open ? `<button data-a="close">${tr('Close')}</button><button class="danger" data-a="cancel">${tr('Cancel')}</button>` : ''}
        ${j.hasPhoto ? `<button data-a="photo">${tr("Driver's photo")}</button>` : ''}
        <button class="primary" data-a="again">↻ ${tr('New request for this donor')}</button></div>
        <div class="small muted" style="margin-top:6px">${tr('Opens a new request with the name, phone, address and location already filled in.')}</div></div>
      <div class="rq-sec"><h4>${tr('Earlier requests from this donor')}</h4><div id="rHist" class="small muted">…</div></div>`;
    if (back) $('#rBack', d).onclick = () => { S.pick = back; S.back = null; $$('.rq-row', box).forEach((x) => x.classList.toggle('on', x.dataset.id === S.pick)); details(); };
    const act = (k, f) => { const b = $(`[data-a="${k}"]`, d); if (b) b.onclick = () => { if (S.pick !== j.id) return toast(tr('Open the donor again and retry.'), 'bad'); f(); }; };
    act('edit', () => jobEditor(j, drivers, () => load(true)));
    act('record', () => jobRecord(j));
    act('photo', () => fleetPhoto('job', j.id));
    act('close', () => closeJobModal(j, false, () => load(true)));
    act('cancel', () => closeJobModal(j, true, () => load(true)));
    act('restore', async () => { await api(`/api/fleet/requests/${j.id}/restore`, { method: 'POST' }); toast(tr('Restored'), 'ok'); load(); });
    // "New request for this donor": the donor's most complete details (map, phone, address) from all his requests
    act('again', async () => {
      let b = S.best?.[j.id];
      if (!b) { try { b = (await api(`/api/fleet/requests/${j.id}/history`)).best; } catch { b = null; } }
      b = b || j;
      jobEditor({ donorName: b.donorName, donorPhone: b.donorPhone, address: b.address, mapLink: b.mapLink, lat: b.lat, lng: b.lng,
        driverId: j.driverId, date: dubaiToday(), fromId: j.id }, drivers, () => { S.group = 'new'; S.q = ''; $('#rQ', box).value = ''; load(); });
    });
    try {
      const hr = await api(`/api/fleet/requests/${j.id}/history`);
      if (S.pick !== j.id) return;
      (S.best ||= {})[j.id] = hr.best;
      // v0.13.43: the donor's most complete details (map, phone, address) from all his requests
      const b = hr.best;
      if (b && ((b.lat != null || b.mapLink) && j.lat == null && !j.mapLink || (b.address && !j.address) || (b.donorPhone && !j.donorPhone))) {
        const go2 = b.lat != null ? `https://www.google.com/maps/dir/?api=1&destination=${b.lat},${b.lng}` : b.mapLink;
        $('#rDonor', d).innerHTML = `<h4>${tr('Donor')}</h4>
          ${row('Phone', b.donorPhone ? `<a href="tel:${esc(b.donorPhone)}">${esc(b.donorPhone)}</a>` : '')}
          ${row('Address', esc(b.address || ''))}
          ${row('Map', go2 ? `<a href="${esc(go2)}" target="_blank" rel="noopener">${tr('Open in Google Maps')}</a>` : `<span class="bad">${tr('No location')}</span>`)}
          <div class="small muted">${tr('From the donor\'s request of')} ${fmtDate(b.fromDate + 'T08:00:00Z')} ${tr('(the one with the full details)')}</div>`;
      }
      const h = hr.items, o = hr.otherNames || [];
      [...h, ...o].forEach((x) => S.byId[x.id] = x);
      const line = (x) => `<a href="#" class="rq-h" data-h="${x.id}"><span>${fmtDate(x.date + 'T08:00:00Z')} · ${o.includes(x) ? '<b>' + esc(x.donorName) + '</b> · ' : ''}${esc(x.items || '—')}</span><span class="chip ${RQ_TONE[x.status] || 'grey'}">${esc(statusLbl(x.status))}</span></a>`;
      $('#rHist', box).innerHTML = (h.length ? h.map(line).join('') : tr('None'))
        + (o.length ? `<div class="small muted" style="margin-top:10px">${tr('Same phone, but another name')}:</div>${o.map(line).join('')}` : '');
      $$('[data-h]', d).forEach((a) => a.onclick = (e) => { e.preventDefault(); const back = j.id; S.pick = a.dataset.h; S.back = back; $$('.rq-row', box).forEach((x) => x.classList.toggle('on', x.dataset.id === S.pick)); details(); });
    } catch { $('#rHist', box).textContent = '—'; }
  };

  // selection (New): tick, or "All" for this page, then a driver and / or a date for all of them, or cancel them
  const picked = () => $$('.jsel:checked', box).map((c) => c.value);
  // v0.13.42: ticking decides what the right side shows (a ticked donor was not the one opened, so Cancel could hit the wrong donor)
  let lastSel = 0;
  function syncSel() {
    const ids = picked(); const n = ids.length; $('#selBar', box).hidden = n === 0; $('#selN', box).textContent = n;
    const cs = $$('.jsel', box); const a = $('#rAll', box);
    a.checked = cs.length > 0 && cs.every((c) => c.checked); a.indeterminate = !a.checked && cs.some((c) => c.checked);
    $$('.rq-row', box).forEach((r) => r.classList.toggle('ticked', ids.includes(r.dataset.id)));
    if (n === 1 && (lastSel !== 1 || S.pick !== ids[0])) { S.pick = ids[0]; $$('.rq-row', box).forEach((x) => x.classList.toggle('on', x.dataset.id === S.pick)); details(); }
    else if (n > 1) { $$('.rq-row', box).forEach((x) => x.classList.remove('on')); manyDetails(ids); }
    else if (n === 0 && lastSel > 1) { S.pick = null; $('#rDet', box).innerHTML = `<div class="empty">${tr('Choose a request on the left to see its details.')}</div>`; }
    lastSel = n;
  }
  function manyDetails(ids) {
    S.pick = null;
    $('#rDet', box).innerHTML = `<div class="rq-dh"><div><h3>${ids.length} ${tr('donors ticked')}</h3><div class="small muted">${tr('Use the dark bar above to give them a driver or a date, or to cancel them.')}</div></div></div>
      <div class="rq-sec">${ids.map((id) => S.byId[id]).filter(Boolean).map((j) => `<div class="rq-h"><span><b>${esc(j.donorName)}</b> · <bdi dir="ltr">${esc(j.donorPhone || '')}</bdi> · ${fmtDate(j.date + 'T08:00:00Z')}</span><span>${esc(j.driverName || tr('No driver'))}</span></div>`).join('')}</div>`;
  }
  $('#rAll', box).onchange = (e) => { $$('.jsel', box).forEach((c) => c.checked = e.target.checked); syncSel(); };
  $('#bClear', box).onclick = () => { $$('.jsel', box).forEach((c) => c.checked = false); syncSel(); };
  $('#bApply', box).onclick = () => runBusy($('#bApply', box), async () => {
    const dv = $('#bDrv', box).value; const nd = $('#bDate', box).value;
    if (!dv && !nd) return toast(tr('Choose a driver or a date.'), 'bad');
    const r = await api('/api/fleet/jobs/bulk', { method: 'POST', body: { ids: picked(), setDriver: !!dv, driverId: dv && dv !== 'none' ? dv : null, date: nd || null } });
    toast(`${r.changed} ${tr('donors updated')}${r.skipped ? ` · ${r.skipped} ${tr('already started, not changed')}` : ''}`, 'ok'); load(true);
  });
  $('#bCancel', box).onclick = () => {
    const ids = picked(); if (!ids.length) return;
    modal(`${tr('Cancel donors')} (${ids.length})`, `<div class="form">${field('Why are they cancelled?', '<textarea name="note" rows="3"></textarea>', 'full')}</div>`,
      [{ label: tr('Back') }, { label: tr('Cancel donors'), cls: 'danger', onClick: async (m, close) => {
        const note = (readForm(m).note || '').trim(); if (!note) throw new Error(tr('Write the reason.'));
        for (const id of ids) { const fd = new FormData(); fd.append('data', JSON.stringify({ status: 'Cancelled', note })); await api(`/api/fleet/jobs/${id}/outcome`, { method: 'POST', form: fd }); }
        close(); toast(`${ids.length} ${tr('donors cancelled')}`, 'ok'); load(true);
      } }]);
  };

  const dups = async () => {
    let list = [];
    try { list = await api('/api/fleet/requests/duplicates'); } catch { /* not shown */ }
    const el = $('#dupBox', box);
    if (!list.length) { el.innerHTML = ''; return; }
    const card = (x, other) => `<div class="dup-c"><b>${esc(x.donorName)}</b> <bdi dir="ltr" class="small">${esc(x.donorPhone || '—')}</bdi>
      <div class="small muted">${esc(x.address || '—')} · ${fmtDate(x.date + 'T08:00:00Z')} · ${esc(x.driverName || tr('No driver'))}</div>
      <div class="small">${x.lat != null || x.mapLink ? '📍 ' + tr('map') : '<span class="bad">' + tr('no map') + '</span>'} · ${esc(x.items || '—')}</div>
      <button class="mini primary" data-keep="${x.id}" data-drop="${other.id}">${tr('Keep this one')}</button></div>`;
    el.innerHTML = `<div class="card dup"><details ${list.length <= 3 ? 'open' : ''}><summary><b>${list.length} ${tr('possible duplicates to check')}</b> <span class="small muted">${tr('Same phone with another name, or same name with another phone. Choose which to keep; the other is archived (its history is kept).')}</span></summary>
      ${list.map((p) => `<div class="dup-p"><div class="dup-why">${esc(tr(p.why))}</div><div class="dup-row">${card(p.a, p.b)}${card(p.b, p.a)}
        <button class="mini" data-ign="${p.a.id}|${p.b.id}">${tr('They are different donors')}</button></div></div>`).join('')}</details></div>`;
    $$('[data-keep]', el).forEach((b) => b.onclick = () => runBusy(b, async () => { await api('/api/fleet/requests/duplicates/keep', { method: 'POST', body: { keepId: b.dataset.keep, dropId: b.dataset.drop } }); toast(tr('Kept, the other is archived'), 'ok'); dups(); load(true); }));
    $$('[data-ign]', el).forEach((b) => b.onclick = () => runBusy(b, async () => { const [a, c] = b.dataset.ign.split('|'); await api('/api/fleet/requests/duplicates/ignore', { method: 'POST', body: { a, b: c } }); dups(); }));
  };
  dups();
  $('#rGroup', box).onchange = (e) => { S.group = e.target.value; S.page = 1; S.pick = null; load(); };
  $('#rSort', box).onclick = () => { S.sort = S.sort === 'desc' ? 'asc' : 'desc'; localStorage.setItem('rq-sort', S.sort); sortLbl(); S.page = 1; load(); };
  let t0; $('#rQ', box).oninput = (e) => { clearTimeout(t0); t0 = setTimeout(() => { S.q = e.target.value.trim(); S.page = 1; S.pick = null; load(); }, 300); };
  $('#rSize', box).onchange = (e) => { S.size = +e.target.value; localStorage.setItem('rq-size', S.size); S.page = 1; load(true); };
  $('#rPrev', box).onclick = () => { S.page--; load(); };
  $('#rNext', box).onclick = () => { S.page++; load(); };
  $('#rFrom', box).onchange = (e) => { S.from = e.target.value; S.page = 1; load(); };
  $('#rTo', box).onchange = (e) => { S.to = e.target.value; S.page = 1; load(); };
  $('#rDrv', box).onchange = (e) => { S.drv = e.target.value; S.page = 1; load(); };
  $('#addJob', box).onclick = () => jobEditor(null, drivers, () => { S.group = 'new'; load(); });
  $('#bestOrd', box).onclick = () => bestOrderDialog();   // v0.15
  $('#nearBtn', box).onclick = () => nearbyDialog(null, () => load(true));   // v0.17.3
  if (q.get('near')) setTimeout(() => nearbyDialog(q.get('near'), () => load(true)), 300);
  $('#tpl', box).onclick = () => {
    const csv = '\ufeffDate,Driver,Donor,Mobile,Address / Area,Map link,Items,Note,Order\n' + `${dubaiToday()},Yousif,Donor name,0501234567,"Al Barsha, Dubai",25.11,55.20,"Sofa, 2 cupboards",Call before arriving,1\n`;
    const a = document.createElement('a'); a.href = URL.createObjectURL(new Blob([csv], { type: 'text/csv' })); a.download = 'Tarahum donors template.csv'; a.click();
  };
  $('#upload', box).onclick = () => $('#xl', box).click();
  $('#xl', box).onchange = async (e) => {
    const file = e.target.files[0]; if (!file) return;
    const fd = new FormData(); fd.append('file', file); fd.append('date', dubaiToday());
    try {
      const r = await api('/api/fleet/jobs/import', { method: 'POST', form: fd });
      modal(tr('Donors uploaded'), `<p><b>${r.added}</b> ${tr('added')} · <b>${r.updated}</b> ${tr('updated')}.</p>${r.problems.length ? `<ul class="small">${r.problems.map((p) => `<li>${esc(p)}</li>`).join('')}</ul>` : `<p class="muted">${tr('Everything was read.')}</p>`}`,
        [{ label: 'OK', cls: 'primary', onClick: async (m, close) => { close(); S.group = 'new'; load(); } }]);
    } catch (err) { fail(err); }
    e.target.value = '';
  };
  await load(true);
}

/** v0.15.7 (asked 25 Dec 2026): a driver's appraisal in plain words - no "per 100 km" figures. Every measure says what it
 *  is, how this driver did, how the fleet did, and a verdict. Used by the Drivers page and its PDF / Excel. */
function driverAppraisal(r) {
  const p = r.driver, f = r.fleet || {};
  const km = p.km || 0;
  const pl = (n, one, many) => `${n} ${n === 1 ? tr(one) : tr(many)}`;
  const every = (per100) => (per100 > 0 ? `${tr('1 every')} ${n0(100 / per100)} km` : tr('None'));
  // verdict: lower is better unless up = true
  const judge = (v, avg, up = false) => {
    if (v == null) return { tone: 'info', verdict: '' };
    if (avg == null || avg === 0) return up ? { tone: 'info', verdict: '' } : (v === 0 ? { tone: 'good', verdict: tr('Good') } : { tone: 'ok', verdict: tr('Check') });
    const ratio = up ? avg / Math.max(v, 0.0001) : v / avg;
    return ratio <= 1.1 ? { tone: 'good', verdict: ratio < 0.9 ? tr('Better than fleet') : tr('Like the fleet') } : ratio <= 1.5 ? { tone: 'ok', verdict: tr('A bit worse') } : { tone: 'bad', verdict: tr('Needs attention') };
  };
  const pct = (v, avg) => { const m = Math.max(v || 0, avg || 0) * 1.4 || 1; return { pct: (v || 0) / m * 100, avgPct: avg != null ? avg / m * 100 : null }; };
  const rating = p.score == null ? tr('No score yet') : p.score >= 85 ? tr('Excellent') : p.score >= 75 ? tr('Good') : p.score >= 60 ? tr('Fair – can improve') : tr('Needs improvement');
  const sections = [];
  sections.push({ heading: tr('Summary'), points: r.summary });

  // 1) how the score is made
  // v0.17.86: the weights agreed 31 Dec 2026 (same as the server)
  const PARTS = [['onTime', 'Reaching donors on time', 18], ['collected', 'Collecting from donors', 18], ['driving', 'Safe driving', 18], ['workload', 'Work done at the donors', 13], ['fuel', 'Fuel use', 9], ['fines', 'No road fines', 4], ['care', 'Vehicle care', 10], ['rating', "Manager's rating", 10]];
  const donors = Math.max(p.timed || 0, p.withOutcome || 0);
  if (p.score == null && p.days > 0 && donors < 5) sections.push({ heading: tr('No score yet'), points: [`${tr('Only')} ${donors} ${tr('donor(s) in this period. A score comes after 5 donors, so a few easy visits cannot beat a full month of work.')}`] });
  else if (p.fewVisits) sections.push({ heading: tr('Too few visits to judge'), points: [tr('Under 10 donors: the score is pulled towards the fleet average until there are more visits.')] });
  sections.push({ heading: tr('How the score is made'), note: tr('Each part is out of 100. A part with no data this period is left out and the others count more.'),
    bars: PARTS.map(([k, l, w]) => { const v = p.parts?.[k]; return { label: tr(l), note: `${w}% ${tr('of the score')}`, value: v == null ? tr('no data') : `${v} / 100`, pct: v || 0,
      tone: v == null ? 'info' : v >= 85 ? 'good' : v >= 60 ? 'ok' : 'bad', verdict: v == null ? '' : v >= 85 ? tr('Good') : v >= 60 ? tr('Fair') : tr('Low') }; }) });

  // 2) donors, in one clear count
  const lateNote = tr('Against the time each donor could really be reached (office order, drive, work and waiting before)');
  sections.push({ heading: tr('Donors'), columns: [{ h: tr('What') }, { h: tr('Count'), fmt: 'int' }, { h: tr('Meaning') }], rows: [
    [tr('Donors given'), p.assigned, tr('All donors on his days')],
    [tr('Collected'), p.collected, tr('Items picked up')],
    [tr('Not collected'), p.notCollected, tr('Donor not home, items refused, or moved to another day')],
    [tr('Not finished'), p.open, tr('No result recorded by the end of the day')],
    [tr('On time'), `${p.onTime} / ${p.timed}`, lateNote],
    [tr('Time at a donor'), p.avgMinutes != null ? mins(p.avgMinutes) : '—', tr('Average, from arrival to done')],
    [tr('Items collected'), p.items, `${tr('worth about')} AED ${n0(p.valueAed)}`]].map((c) => ({ cells: c })) });

  // 3) driving, in plain words
  const bars = [];
  if (km > 5) {
    const overPer100 = km > 0 ? p.overLimitMin * 100 / km : 0;
    const fOver = f.overLimitPer100 != null ? f.overLimitPer100 * km / 100 : null;
    const limitWord = p.roadLimits ? tr('above the road speed limit') : tr('above 100 km/h');
    let j = judge(overPer100, f.overLimitPer100);
    bars.push({ label: tr('Speeding'), note: `${tr('Time driven more than 5 km/h')} ${limitWord}`, value: p.overLimitMin === 0 ? tr('Never') : p.overLimitMin < 1 ? tr('Under 1 min') : `${n0(p.overLimitMin)} min`,
      avg: fOver != null ? `${tr('fleet')}: ${fOver < 1 ? (fOver === 0 ? tr('never') : tr('under 1 min')) : n0(fOver) + ' min'}` : '', ...pct(p.overLimitMin, fOver), ...j });
    if (p.topKmh != null) {
      const t = p.topKmh > 120 ? { tone: 'bad', verdict: tr('Too fast') } : p.topKmh > 100 ? { tone: 'ok', verdict: tr('Check') } : { tone: 'good', verdict: tr('Good') };
      bars.push({ label: tr('Top speed'), note: p.topUtc ? `${fmtDate(p.topUtc)} ${fmtTime(p.topUtc)} · ${tr('see on map')}` : '', link: p.topLat != null ? `https://www.google.com/maps?q=${p.topLat},${p.topLng}` : null,
        value: `${n0(p.topKmh)} km/h`, avg: f.topKmh ? `${tr('fleet usual top')}: ${n0(f.topKmh)}` : '', pct: p.topKmh / 160 * 100, avgPct: f.topKmh ? f.topKmh / 160 * 100 : null, ...t });
    }
    j = judge(p.brakesPer100, f.brakesPer100);
    bars.push({ label: tr('Harsh braking'), note: `${pl(Math.round(p.brakesPer100 * km / 100), 'time', 'times')} ${tr('in')} ${n0(km)} km`, value: every(p.brakesPer100), avg: `${tr('fleet')}: ${every(f.brakesPer100 || 0)}`, ...pct(p.brakesPer100, f.brakesPer100), ...j });
    j = judge(p.accelsPer100, f.accelsPer100);
    bars.push({ label: tr('Sudden starts'), note: `${pl(Math.round(p.accelsPer100 * km / 100), 'time', 'times')} ${tr('in')} ${n0(km)} km`, value: every(p.accelsPer100), avg: `${tr('fleet')}: ${every(f.accelsPer100 || 0)}`, ...pct(p.accelsPer100, f.accelsPer100), ...j });
    j = judge(p.idlePct, f.idlePct);
    bars.push({ label: tr('Engine running while parked'), note: tr('Share of engine time standing still'), value: `${n0(p.idlePct)}%`, avg: `${tr('fleet')}: ${n0(f.idlePct || 0)}%`, ...pct(p.idlePct, f.idlePct), ...j });
    if (p.kmPerL) { j = judge(p.kmPerL, f.kmPerL, true); bars.push({ label: tr('Fuel use'), note: tr('Kilometres per litre (more is better)'), value: `${p.kmPerL} km/L`, avg: f.kmPerL ? `${tr('fleet')}: ${f.kmPerL} km/L` : '', ...pct(p.kmPerL, f.kmPerL), ...j }); }
    if (p.nightPct > 0 || f.nightPct > 0) { j = judge(p.nightPct, f.nightPct); bars.push({ label: tr('Night driving'), note: tr('Share of driving after dark'), value: `${n0(p.nightPct)}%`, avg: `${tr('fleet')}: ${n0(f.nightPct || 0)}%`, ...pct(p.nightPct, f.nightPct), ...j }); }
  }
  sections.push({ heading: tr('Driving'), bars, note: km > 5 ? `${tr('Grey mark = fleet average.')} ${p.roadLimits ? tr('Road speed limits from TomTom.') : tr('No TomTom key: 100 km/h is used as the limit.')}${p.limitsPending ? ' ' + tr('Some road limits are still being checked; speeding may go up a little.') : ''}` : tr('Not enough driving in this period.') });

  // 4) speed bands
  const bands = p.bands || [0, 0, 0, 0, 0], tot = bands.reduce((a, b) => a + b, 0);
  if (tot > 1) sections.push({ heading: tr('Speed while driving'), note: tr('Minutes spent at each speed.'),
    bars: ['0–60', '60–80', '80–100', '100–120', tr('over 120')].map((l, i) => ({ label: `${l} km/h`, value: `${n0(bands[i])} min`, avg: `${n0(bands[i] / tot * 100)}%`, pct: bands[i] / tot * 100,
      tone: i <= 2 ? 'good' : i === 3 ? 'ok' : 'bad' })) });

  // 5) score by month
  sections.push({ heading: tr('Score, last 6 months'), bars: r.trend.map((t) => ({ label: new Date(t.month + '-15T00:00:00Z').toLocaleDateString(LANG === 'ar' ? 'ar-AE' : 'en-GB', { month: 'long', year: 'numeric' }),
    value: t.score != null ? `${t.score}` : '—', avg: t.days ? pl(t.days, 'day', 'days') : tr('not working'), pct: t.score || 0, tone: t.score == null ? 'info' : t.score >= 85 ? 'good' : t.score >= 60 ? 'ok' : 'bad' })) });

  // 6) day by day
  sections.push({ heading: tr('Day by day'), dayIds: r.history.map((h) => h.id), empty: tr('No working days in this period.'),
    columns: [{ h: tr('Date') }, { h: tr('Van') }, { h: 'Km', fmt: 'int' }, { h: tr('Donors'), fmt: 'int' }, { h: tr('Collected'), fmt: 'int' }, { h: tr('Late'), fmt: 'int' }, { h: tr('Top speed') }, { h: tr('Speeding') }, { h: tr('Harsh') , fmt: 'int' }],
    rows: r.history.map((h) => ({ cells: [fmtDate(h.date + 'T08:00:00Z'), h.van || '', h.km, h.donors, h.collected, h.late, h.topKmh != null ? `${n0(h.topKmh)} km/h` : '—',
      !h.overSpeedMin ? '—' : h.overSpeedMin < 1 ? tr('under 1 min') : `${n0(h.overSpeedMin)} min`, h.harsh] })) });

  const tiles = [{ label: tr('On time'), value: p.timed ? `${p.onTime} / ${p.timed}` : '—', sub: lateNote },
    { label: tr('Collected'), value: `${p.collected} / ${p.assigned}`, sub: tr('donors') },
    { label: tr('Km driven'), value: n0(km), sub: p.topKmh != null ? `${tr('top speed')} ${n0(p.topKmh)} km/h` : '' },
    { label: tr('Items'), value: n0(p.items), sub: `AED ${n0(p.valueAed)}` }];
  return { rating, tiles, sections };
}

// ================================================================ Drivers: performance and history (for appraisals)
async function fleetPerformance(box, q) {
  const today = dubaiToday();
  const mStart = today.slice(0, 8) + '01';
  const last = new Date(mStart + 'T00:00:00'); last.setMonth(last.getMonth() - 1);
  const lastEnd = new Date(mStart + 'T00:00:00'); lastEnd.setDate(0);
  const q3 = new Date(mStart + 'T00:00:00'); q3.setMonth(q3.getMonth() - 2);
  const PERIODS = { month: [mStart, today, 'This month'], last: [ymd(last), ymd(lastEnd), 'Last month'], q3: [ymd(q3), today, 'Last 3 months'], year: [today.slice(0, 4) + '-01-01', today, 'This year'] };
  let per = q.get('p') || 'month';
  let from = q.get('from') || PERIODS[per]?.[0] || mStart, to = q.get('to') || PERIODS[per]?.[1] || today;
  let pick = q.get('id');
  let role = ['helpers', 'supervisors', 'staff', 'managers', 'top'].includes(q.get('r')) ? q.get('r') : 'drivers';
  box.innerHTML = `${driversSwitch('perf')}
    <div class="card"><div class="filters" style="margin:0;gap:8px;align-items:center">
      <select id="pPer">${Object.entries(PERIODS).map(([k, v]) => `<option value="${k}" ${k === per ? 'selected' : ''}>${esc(tr(v[2]))}</option>`).join('')}<option value="custom" ${per === 'custom' ? 'selected' : ''}>${tr('Choose dates…')}</option></select>
      <label class="small muted">${tr('From')} <input type="date" id="pFrom" value="${from}"></label><label class="small muted">${tr('To')} <input type="date" id="pTo" value="${to}"></label>
      <div class="spacer"></div><span class="small muted">${tr('Driving: Falcon tracker for vans with one')} · ${tr('late: not reached by the time the donor could be reached (never before')} ${LATE_AT})</span></div></div>
    <div class="pf"><div class="card pf-list"><div class="seg pf-role"><button data-r="drivers">${tr('Drivers')}</button><button data-r="helpers">${tr('Helpers')}</button><button data-r="supervisors">${tr('Supervisors')}</button><button data-r="staff">${tr('Section staff')}</button><button data-r="managers">${tr('Manager')}</button><button data-r="top">🏆 ${tr('Top performers')}</button></div><input id="pQ" type="search" placeholder="${esc(tr('Search'))}"><div id="pRows"></div></div><div class="card pf-det" id="pDet"></div></div>`;
  const keep = () => history.replaceState(null, '', `#/fleet?t=drivers&v=perf&r=${role}&p=${per}&from=${from}&to=${to}${pick ? '&id=' + pick : ''}`);
  const scoreCol = (s) => s == null ? '#94a3b8' : s >= 85 ? '#16a34a' : s >= 75 ? '#d97706' : '#dc2626';
  const ini = (n) => (n || '?').split(/\s+/).filter(Boolean).slice(0, 2).map((x) => x[0]).join('').toUpperCase();
  let list = [];
  let listSeq = 0;
  const loadList = async () => {
    const mySeq = ++listSeq, myRole = role;
    $('#pRows', box).innerHTML = '<div class="fx-loading"><span class="spin"></span></div>';
    $$('[data-r]', box).forEach((b) => b.classList.toggle('on', b.dataset.r === role));
    let r;
    // v0.17.86 (asked 31 Dec 2026): the best of every section, and the manager's score
    if (role === 'top') { list = []; $('#pRows', box).innerHTML = `<div class="small muted" style="padding:10px">${tr('The best scores of every section in this period.')}</div>`; detail(); return; }
    if (role === 'managers') {
      try { r = await api(`/api/performance/managers?from=${from}&to=${to}`); } catch (e) { $('#pRows', box).innerHTML = `<div class="notice warn small">${esc(e.message)}</div>`; $('#pDet', box).innerHTML = ''; return; }
      if (mySeq !== listSeq) return;
      list = r.managers.map((x) => ({ days: 0, collected: 0, ...x }));
      if (!pick || !list.some((d) => d.id === pick)) pick = list[0]?.id || null;
      drawList(); detail(); return;
    }
    try { r = await api(role === 'helpers' ? `/api/fleet/helpers-performance?from=${from}&to=${to}` : role === 'supervisors' ? `/api/fleet/supervisors-performance?from=${from}&to=${to}` : role === 'staff' ? `/api/performance/section-staff?from=${from}&to=${to}` : `/api/fleet/performance?from=${from}&to=${to}`); }
    catch (e) { $('#pRows', box).innerHTML = `<div class="notice warn small">${esc(e.message)}</div>`; $('#pDet', box).innerHTML = ''; return; }   // v0.17.32: one failing list no longer blanks the page
    if (mySeq !== listSeq || myRole !== role) return;   // a newer tab was chosen meanwhile
    list = (role === 'helpers' ? r.helpers : role === 'supervisors' ? r.supervisors : role === 'staff' ? r.staff : r.drivers).map((x) => ({ days: 0, collected: 0, ...x }));
    if (!pick || !list.some((d) => d.id === pick)) pick = list[0]?.id || null;
    drawList(); detail();
  };
  const drawList = () => {
    const s = ($('#pQ', box).value || '').toLowerCase();
    $('#pRows', box).innerHTML = list.filter((d) => d.name.toLowerCase().includes(s)).map((d) => `<div class="pf-row ${d.id === pick ? 'on' : ''}" data-id="${d.id}" role="button" tabindex="0">
        <span class="pf-av">${esc(ini(d.name))}</span><span class="pf-nm"><b>${esc(d.name)}</b><span class="small muted">${role === 'staff' || role === 'managers' ? esc(tr(d.role || '')) : `${d.days} ${tr('days')} · ${d.collected} ${tr('collected')}`}${d.fines ? ` · <span class="bad">${d.fines} ${tr('fines')}</span>` : ''}</span></span>
        <b class="pf-sc" style="color:${scoreCol(d.score)}">${d.score ?? '—'}</b></div>`).join('') || `<div class="empty">${tr(role === 'staff' ? 'No section staff yet. Put people in a job role in Settings → Job roles and KPIs.' : role === 'helpers' ? 'No helpers' : role === 'supervisors' ? 'No supervisors' : 'No drivers')}</div>`;
    $$('.pf-row', box).forEach((r) => { const o = () => { pick = r.dataset.id; drawList(); detail(); }; r.onclick = o; r.onkeydown = (e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); o(); } }; });
  };
  const detail = async () => {
    keep();
    // v0.17.86: a fresh box for each choice - an older answer arriving late is drawn into its own (removed) box, never over this one
    const old = $('#pDet', box); const d = old.cloneNode(false); old.replaceWith(d);
    if (!pick) { d.innerHTML = `<div class="empty">${tr(role === 'staff' ? 'No section staff yet. Put people in a job role in Settings → Job roles and KPIs.' : 'Nobody to show for this period.')}</div>`; return; }
    // v0.17.86 (asked 31 Dec 2026): the monthly rating and today's help bar on everyone's page (drivers, helpers, supervisors, staff)
    if (role === 'top') {
      d.innerHTML = '<div class="fx-loading"><span class="spin"></span></div>';
      const t = await api(`/api/performance/leaderboard?from=${from}&to=${to}`);
      const medal = (i) => ['🥇', '🥈', '🥉'][i] || `${i + 1}.`;
      const col = (title, rows, count, r2) => `<div class="card lb" style="margin:0"><h3>${tr(title)}${count ? ` <span class="small muted">${count}</span>` : ''}</h3>${rows?.length ? `<ol class="lb-l">${rows.map((x, i) => `<li data-goto="${r2}:${x.id}" style="cursor:pointer"><span class="lb-m">${medal(i)}</span><b>${esc(x.name)}</b>${x.role ? `<span class="small muted" style="margin-inline-start:6px">${esc(x.role)}</span>` : ''}<span class="lb-s" style="color:${scoreCol(x.score)}">${x.score}</span></li>`).join('')}</ol>` : `<div class="empty">${tr('No scores yet.')}</div>`}</div>`;
      d.innerHTML = `<h3 style="margin-top:0">🏆 ${tr('Top performers')} <span class="small muted">${fmtDate(from + 'T08:00:00Z')} – ${fmtDate(to + 'T08:00:00Z')}</span></h3>
        <div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(240px,1fr));gap:12px">${col('Top drivers', t.drivers, t.driversCount, 'drivers')}${col('Top helpers', t.helpers, t.helpersCount, 'helpers')}${col('Top supervisors', t.supervisors, t.supervisorsCount, 'supervisors')}${col('Top warehouse and section staff', t.staff, t.staffCount, 'staff')}${t.managers?.length ? col('Manager', t.managers, 0, 'managers') : ''}</div>
        <div class="small muted" style="margin-top:8px">${tr('A score needs at least 5 donors; fewer visits are not ranked.')}</div>`;
      $$('[data-goto]', d).forEach((li) => li.onclick = () => { const [r3, id] = li.dataset.goto.split(':'); role = r3; pick = id; loadList(); });
      return;
    }
    if (role === 'managers') { d.innerHTML = '<div class="fx-loading"><span class="spin"></span></div>'; const pp = await api(`/api/performance/person/${pick}?from=${from}&to=${to}`); d.innerHTML = myPerfHtml(pp, true); wireMyPerf(d, pp); return; }
    const withTools = () => { if (role === 'staff' || $('#wkT', d)) return; d.insertAdjacentHTML('afterbegin', workStaffTools(pick)); wireWorkStaffTools(d, pick, () => detail()); };
    if (role === 'helpers') { await helperDetail(d, pick, from, to, scoreCol, ini); withTools(); return; }
    if (role === 'supervisors') { d.innerHTML = '<div class="fx-loading"><span class="spin"></span></div>'; const pp = await api(`/api/performance/person/${pick}?from=${from}&to=${to}`); d.innerHTML = myPerfHtml(pp, true); wireMyPerf(d, pp); withTools(); return; }
    if (role === 'staff') { d.innerHTML = '<div class="fx-loading"><span class="spin"></span></div>'; const pp = await api(`/api/performance/person/${pick}?from=${from}&to=${to}`); d.innerHTML = workStaffTools(pick) + myPerfHtml(pp, true); wireMyPerf(d, pp); wireWorkStaffTools(d, pick, () => detail()); return; }
    d.innerHTML = '<div class="fx-loading"><span class="spin"></span></div>';
    const r = await api(`/api/fleet/performance/${pick}?from=${from}&to=${to}`);
    const p = r.driver, f = r.fleet;
    // v0.15.7 (asked 25 Dec 2026): the appraisal in plain words - the same sections on the screen and in the PDF / Excel
    const A = driverAppraisal(r);
    const tone = (t) => (t === 'good' ? '#16a34a' : t === 'ok' ? '#d97706' : t === 'bad' ? '#dc2626' : '#4f46e5');
    const secHtml = (s) => `<div class="pf-sec"><h4>${esc(s.heading)}</h4>
      ${s.points ? `<ul class="pf-sum">${s.points.map((x) => `<li>${esc(x)}</li>`).join('')}</ul>` : ''}
      ${s.bars ? `<div class="ap-bars">${s.bars.map((b) => `<div class="ap-bar"><div class="ap-l"><b>${esc(b.label)}</b>${b.note ? `<small>${b.link ? `<a href="${esc(b.link)}" target="_blank" rel="noopener">${esc(b.note)}</a>` : esc(b.note)}</small>` : ''}</div>
          <div class="ap-t"><i style="width:${Math.max(0, Math.min(100, b.pct))}%;background:${tone(b.tone)}"></i>${b.avgPct != null ? `<em style="inset-inline-start:${Math.max(0, Math.min(100, b.avgPct))}%"></em>` : ''}</div>
          <div class="ap-v"><b>${esc(b.value)}</b>${b.avg ? `<small>${esc(b.avg)}</small>` : ''}</div><div class="ap-c">${b.verdict ? `<span class="ap-vd ${b.tone}">${esc(b.verdict)}</span>` : ''}</div></div>`).join('')}</div>` : ''}
      ${s.columns ? `<div class="table-wrap"><table><thead><tr>${s.columns.map((c) => `<th class="${c.fmt && c.fmt !== 'text' ? 'num' : ''}">${esc(c.h)}</th>`).join('')}</tr></thead><tbody>${s.rows.map((x, k) => `<tr ${s.dayIds ? `class="click" data-day="${s.dayIds[k]}"` : ''}>${x.cells.map((v, i) => `<td class="${s.columns[i].fmt && s.columns[i].fmt !== 'text' ? 'num' : ''}">${esc(v == null ? '' : String(typeof v === 'number' ? n0(v) : v))}</td>`).join('')}</tr>`).join('') || `<tr><td colspan="${s.columns.length}" class="empty">${esc(s.empty || tr('Nothing in this period.'))}</td></tr>`}</tbody></table></div>` : ''}
      ${s.note ? `<div class="small muted" style="margin-top:6px">${esc(s.note)}</div>` : ''}</div>`;
    d.innerHTML = `<div class="pf-h"><span class="pf-av lg">${esc(ini(p.name))}</span><div style="flex:1"><h3>${esc(p.name)}</h3><div class="small muted">${r.usualVan ? tr('Usually van') + ' ' + esc(r.usualVan) + ' · ' : ''}${fmtDate(r.from + 'T08:00:00Z')} – ${fmtDate(r.to + 'T08:00:00Z')}</div></div>
        <span id="pExp"><button>${tr('Appraisal')}</button></span>
        <div class="pf-score" style="--c:${scoreCol(p.score)}"><b>${p.score ?? '—'}</b><span>${esc(A.rating)}</span></div></div>
      <div class="pf-sec"><div class="pf-ks">${A.tiles.map((t) => `<div class="pf-k"><span>${esc(t.label)}</span><b>${esc(t.value)}</b>${t.sub ? `<small>${esc(t.sub)}</small>` : ''}</div>`).join('')}</div></div>
      ${A.sections.map(secHtml).join('')}
      ${r.fines.length ? `<div class="pf-sec"><h4>${tr('Road fines')}</h4><div class="table-wrap"><table><tbody>${r.fines.map((x) => `<tr><td>${x.occurred ? fmtDate(x.occurred) + ' ' + fmtTime(x.occurred) : ''}</td><td>${esc(x.violation || '')}</td><td class="small">${esc(x.place || '')}</td><td>${n0(x.amountAed)} AED</td><td>${x.blackPoints || 0} ${tr('pts')}</td><td>${x.hasPhoto ? `<a href="#" data-fph="${x.id}">${tr('Screenshot')}</a>` : ''}</td></tr>`).join('')}</tbody></table></div></div>` : ''}`;
    $$('tr[data-day]', d).forEach((tr_) => tr_.onclick = () => (location.hash = `#/fleet?t=drivers&day=${tr_.dataset.day}`));
    $$('[data-fph]', d).forEach((a) => a.onclick = (e) => { e.preventDefault(); openDocument(`/api/fleet/fines/${a.dataset.fph}/photo`, tr('Fine')); });
    // appraisal: PDF / Excel (Tarahum logo top right, watermark) from the same sections
    exportButtons($('#pExp button', d), async () => ({
      title: `${tr('Driver appraisal')} – ${p.name}`, subtitle: `${fmtDate(r.from + 'T08:00:00Z')} – ${fmtDate(r.to + 'T08:00:00Z')}${r.usualVan ? ' · ' + tr('Usually van') + ' ' + r.usualVan : ''}`, lang: LANG,
      fileName: `Appraisal ${p.name} ${r.from} to ${r.to}`,
      tiles: [{ label: tr('Score'), value: `${p.score ?? '—'} / 100`, sub: A.rating, hi: true }, ...A.tiles.slice(0, 4)],
      sections: [...A.sections.map((s) => ({ heading: s.heading, points: s.points || null, note: s.note || null,
          bars: s.bars ? s.bars.map((b) => ({ label: b.label, value: b.value, pct: Math.max(0, Math.min(100, b.pct)), avgPct: b.avgPct, tone: b.tone, verdict: b.verdict || null, note: b.note || null, avg: b.avg || null })) : null,
          columns: s.columns || null, rows: s.rows || null })),
        ...(r.fines.length ? [{ heading: tr('Road fines'), columns: [{ h: tr('Date') }, { h: tr('Violation') }, { h: tr('Place') }, { h: 'AED', fmt: 'int' }, { h: tr('Black points'), fmt: 'int' }],
          rows: r.fines.map((x) => ({ cells: [x.occurred ? fmtDate(x.occurred) : '', x.violation || '', x.place || '', x.amountAed || 0, x.blackPoints || 0] })) }] : [])],
    }));
    withTools();
  };
  const setPer = (k) => { per = k; if (PERIODS[k]) { [from, to] = PERIODS[k]; $('#pFrom', box).value = from; $('#pTo', box).value = to; } loadList(); };
  $('#pPer', box).onchange = (e) => setPer(e.target.value);
  $('#pFrom', box).onchange = (e) => { from = e.target.value; per = 'custom'; $('#pPer', box).value = 'custom'; loadList(); };
  $('#pTo', box).onchange = (e) => { to = e.target.value; per = 'custom'; $('#pPer', box).value = 'custom'; loadList(); };
  $('#pQ', box).oninput = drawList;
  $$('[data-r]', box).forEach((b) => b.onclick = () => { role = b.dataset.r; pick = null; loadList(); });
  wireDriversSwitch(box);
  await loadList();
}
const driversSwitch = (v) => `<div class="seg pf-switch"><button data-v="today" class="${v === 'today' ? 'on' : ''}">${tr('At work today')}</button><button data-v="perf" class="${v === 'perf' ? 'on' : ''}">${tr('Performance and history')}</button><button data-v="fines" class="${v === 'fines' ? 'on' : ''}">${tr('Road fines')}</button></div>`;
const wireDriversSwitch = (box) => $$('.pf-switch [data-v]', box).forEach((b) => b.onclick = () => (location.hash = b.dataset.v === 'today' ? '#/fleet?t=drivers' : '#/fleet?t=drivers&v=' + b.dataset.v));

// ================================================================ v0.13.41 (agreed 23 Dec 2026): road fines, helper scores
async function fleetFines(box, q) {
  // v0.17.15: Tarahum cars too, and any staff member as the driver of a Tarahum car
  const ops = await api('/api/fleet/fines/options').catch(() => ({ vehicles: [], people: [] }));
  const vans = ops.vehicles, drivers = ops.people.filter((p) => p.fleetRole === 'Driver'), staff = ops.people.filter((p) => p.fleetRole !== 'Driver');
  const vehOpts = (sel) => ['fleet', 'car'].map((k) => { const l = vans.filter((v) => v.kind === k); return l.length ? `<optgroup label="${esc(tr(k === 'fleet' ? 'Fleet vans' : 'Tarahum cars'))}">${l.map((v) => opt(v.id, v.plateNo + (v.name ? ' · ' + v.name : ''), sel)).join('')}</optgroup>` : ''; }).join('');
  const drvOpts = (sel) => `<optgroup label="${esc(tr('Fleet drivers'))}">${drivers.map((d) => opt(d.id, d.fullName, sel)).join('')}</optgroup><optgroup label="${esc(tr('Other staff'))}">${staff.map((d) => opt(d.id, d.fullName, sel)).join('')}</optgroup>`;
  let view = q.get('s') || 'ToCheck';
  box.innerHTML = `${driversSwitch('fines')}
    <div class="card fn-up" id="fnDrop"><div><b>${tr('Upload fine screenshots')}</b><div class="small muted">${tr('From the Dubai Police or RTA app / website – one or many at once. Tarahum AI reads every fine, finds who had the van at that time and suggests the driver. You confirm before it goes on his record.')}</div></div>
      <div class="row"><button class="primary" id="fnPick">${tr('Choose screenshots')}</button><a class="btn" href="https://www.dubaipolice.gov.ae/" target="_blank" rel="noopener" title="${esc(tr('Services → Traffic Services → Fines Inquiry and Payment (sign in with UAE PASS)'))}">${tr('Dubai Police website')} ↗</a></div>
      <div class="small muted" style="flex-basis:100%">${tr('To check a fine there: Services → Traffic Services → Fines Inquiry and Payment, then search by the van\'s plate (sign in with UAE PASS). The Dubai Police app works the same way.')}</div>
      <input type="file" id="fnFiles" accept="image/*,.pdf" multiple hidden></div>
    <div class="seg pf-switch" style="margin:4px 0 12px"><button data-s="ToCheck">${tr('To confirm')}</button><button data-s="Confirmed">${tr('Confirmed')}</button><button data-s="Dismissed">${tr('Dismissed')}</button></div>
    <div id="fnList"></div>`;
  wireDriversSwitch(box);
  const when = (f) => f.occurred ? `${fmtDate(f.occurred)} ${fmtTime(f.occurred)}` : tr('date not read');
  const load = async () => {
    $$('[data-s]', box).forEach((b) => b.classList.toggle('on', b.dataset.s === view));
    $('#fnList', box).innerHTML = '<div class="fx-loading"><span class="spin"></span></div>';
    const list = await api('/api/fleet/fines?status=' + view);
    if (!list.length) { $('#fnList', box).innerHTML = `<div class="card"><div class="empty">${tr(view === 'ToCheck' ? 'No fines waiting. Upload screenshots above.' : 'Nothing here.')}</div></div>`; return; }
    if (view !== 'ToCheck') {
      $('#fnList', box).innerHTML = `<div class="card"><div class="table-wrap"><table><thead><tr><th>${tr('Date')}</th><th>${tr('Vehicle')}</th><th>${tr('Driver')}</th><th>${tr('Violation')}</th><th>${tr('Place')}</th><th>AED</th><th>${tr('Black points')}</th><th>${tr('Fine no.')}</th><th></th></tr></thead>
        <tbody>${list.map((f) => `<tr><td>${when(f)}</td><td>${esc(f.van || f.plateText || '')}</td><td>${esc(f.driverName || '—')}</td><td>${esc(f.violation || '')}</td><td class="small">${esc(f.place || '')}</td><td>${n0(f.amountAed)}</td><td>${f.blackPoints || 0}</td><td class="small">${esc(f.fineNo || '')}</td>
          <td>${f.hasPhoto ? `<a href="#" data-ph="${f.id}">${tr('Screenshot')}</a>` : ''}</td></tr>`).join('')}</tbody></table></div></div>`;
    } else {
      $('#fnList', box).innerHTML = list.map((f) => `<div class="card fn-card" data-id="${f.id}">
        <div class="fn-img">${f.hasPhoto ? `<img data-src="/api/fleet/fines/${f.id}/photo" alt="" data-ph="${f.id}">` : ''}</div>
        <div class="fn-body"><div class="form">
          ${field('Date and time', `<input type="datetime-local" name="occurred" value="${f.occurred ? new Date(new Date(f.occurred).getTime() + 4 * 3600e3).toISOString().slice(0, 16) : ''}">`)}
          ${field('Vehicle', `<select name="vehicleId" data-type="nullable"><option value="">${esc(f.plateText || tr('— choose —'))}</option>${vehOpts(f.vehicleId)}</select>`)}
          ${field('Violation', `<input name="violation" value="${esc(f.violation || '')}">`, 'full')}
          ${field('Place', `<input name="place" value="${esc(f.place || '')}">`)}
          ${field('Amount (AED)', `<input name="amountAed" data-type="number" type="number" value="${f.amountAed ?? ''}">`)}
          ${field('Black points', `<input name="blackPoints" data-type="number" type="number" min="0" value="${f.blackPoints ?? 0}">`)}
          ${field('Fine no.', `<input name="fineNo" value="${esc(f.fineNo || '')}">`)}</div>
          <div class="fn-sug ${f.suggestedDriverId ? 'ok' : 'warn'}">${f.suggestedDriverId ? '✦ ' : ''}${esc(f.suggestionNote || '')}</div>
          <div class="row fn-act"><label class="small muted">${tr('Driver')}</label><select class="fn-drv"><option value="">${tr('— choose —')}</option>${drvOpts(f.suggestedDriverId)}</select>
            <button class="primary" data-ok>${tr('Confirm and save on his record')}</button><button data-save>${tr('Save details')}</button><button class="danger" data-no>${tr('Dismiss')}</button></div></div></div>`).join('');
      loadPhotos($('#fnList', box));
      $$('.fn-card', box).forEach((c) => {
        const id = c.dataset.id;
        const save = async () => { const f = readForm(c); f.occurred = f.occurred || null; return api(`/api/fleet/fines/${id}`, { method: 'PUT', body: f }); };
        $('[data-save]', c).onclick = (e) => runBusy(e.currentTarget, async () => { await save(); toast(tr('Saved'), 'ok'); load(); });
        $('[data-ok]', c).onclick = (e) => runBusy(e.currentTarget, async () => {
          const dv = $('.fn-drv', c).value; if (!dv) return toast(tr('Choose the driver.'), 'bad');
          await save(); await api(`/api/fleet/fines/${id}/confirm`, { method: 'POST', body: { driverId: dv } });
          toast(tr('Fine saved on the driver\'s record'), 'ok'); load();
        });
        $('[data-no]', c).onclick = (e) => runBusy(e.currentTarget, async () => { await api(`/api/fleet/fines/${id}/dismiss`, { method: 'POST' }); load(); });
      });
    }
    $$('[data-ph]', box).forEach((a) => a.onclick = (e) => { e.preventDefault(); openDocument(`/api/fleet/fines/${a.dataset.ph}/photo`, tr('Fine')); });
  };
  $$('[data-s]', box).forEach((b) => b.onclick = () => { view = b.dataset.s; history.replaceState(null, '', `#/fleet?t=drivers&v=fines&s=${view}`); load(); });
  $('#fnPick', box).onclick = () => $('#fnFiles', box).click();
  $('#fnFiles', box).onchange = (e) => runBusy($('#fnPick', box), async () => {
    const fs = [...e.target.files]; if (!fs.length) return;
    const fd = new FormData(); fs.forEach((f) => fd.append('files', f));
    const r = await api('/api/fleet/fines/read', { method: 'POST', form: fd });
    toast(`${r.added} ${tr('fines read')}${r.duplicates ? ` · ${r.duplicates} ${tr('already saved')}` : ''}`, 'ok');
    if (r.problems.length) modal(tr('Some files could not be read'), `<ul class="small">${r.problems.map((p) => `<li>${esc(p)}</li>`).join('')}</ul>`, [{ label: 'OK', cls: 'primary' }]);
    e.target.value = ''; view = 'ToCheck'; load();
  });
  await load();
}

/** A helper's page (same layout as a driver's): attendance, loading speed, team result, ratings, history. */
/** v0.15.7/8: one appraisal section, drawn the same way for drivers and helpers */
function apSecHtml(s) {
  const tone = (t) => (t === 'good' ? '#16a34a' : t === 'ok' ? '#d97706' : t === 'bad' ? '#dc2626' : '#4f46e5');
  return `<div class="pf-sec"><h4>${esc(s.heading)}</h4>
    ${s.points ? `<ul class="pf-sum">${s.points.map((x) => `<li>${esc(x)}</li>`).join('')}</ul>` : ''}
    ${s.bars ? `<div class="ap-bars">${s.bars.map((b) => `<div class="ap-bar"><div class="ap-l"><b>${esc(b.label)}</b>${b.note ? `<small>${esc(b.note)}</small>` : ''}</div>
        <div class="ap-t"><i style="width:${Math.max(0, Math.min(100, b.pct))}%;background:${tone(b.tone)}"></i>${b.avgPct != null ? `<em style="inset-inline-start:${Math.max(0, Math.min(100, b.avgPct))}%"></em>` : ''}</div>
        <div class="ap-v"><b>${esc(b.value)}</b>${b.avg ? `<small>${esc(b.avg)}</small>` : ''}</div><div class="ap-c">${b.verdict ? `<span class="ap-vd ${b.tone}">${esc(b.verdict)}</span>` : ''}</div></div>`).join('')}</div>` : ''}
    ${s.columns ? `<div class="table-wrap"><table><thead><tr>${s.columns.map((c) => `<th class="${c.fmt && c.fmt !== 'text' ? 'num' : ''}">${esc(c.h)}</th>`).join('')}</tr></thead><tbody>${s.rows.map((x, k) => `<tr ${s.dayIds ? `class="click" data-day="${s.dayIds[k]}"` : ''}>${x.cells.map((v, i) => `<td class="${s.columns[i].fmt && s.columns[i].fmt !== 'text' ? 'num' : ''}">${esc(v == null ? '' : String(typeof v === 'number' ? n0(v) : v))}</td>`).join('')}</tr>`).join('') || `<tr><td colspan="${s.columns.length}" class="empty">${esc(s.empty || tr('Nothing in this period.'))}</td></tr>`}</tbody></table></div>` : ''}
    ${s.note ? `<div class="small muted" style="margin-top:6px">${esc(s.note)}</div>` : ''}</div>`;
}
const apDocSection = (s) => ({ heading: s.heading, points: s.points || null, note: s.note || null,
  bars: s.bars ? s.bars.map((b) => ({ label: b.label, value: b.value, pct: Math.max(0, Math.min(100, b.pct)), avgPct: b.avgPct, tone: b.tone, verdict: b.verdict || null, note: b.note || null, avg: b.avg || null })) : null,
  columns: s.columns || null, rows: s.rows || null });

/** v0.15.8 (agreed 25 Dec 2026): a helper's appraisal - loading measured against Tarahum AI's expected time for the work
 *  (weight, size, taking big items apart, the place), effort, attendance and ratings. Waiting for the donor never counts. */
function helperAppraisal(r) {
  const p = r.helper;
  const pl = (n, one, many) => `${n} ${n === 1 ? tr(one) : tr(many)}`;
  const word = { 3: tr('Good'), 2: tr('OK'), 1: tr('Poor') };
  const rateTxt = (x) => (x == null ? tr('no rating yet') : x >= 85 ? tr('Good') : x >= 55 ? tr('OK') : tr('Poor'));
  const rating = p.score == null ? tr('No score yet') : p.score >= 85 ? tr('Excellent') : p.score >= 75 ? tr('Good') : p.score >= 60 ? tr('Fair – can improve') : tr('Needs improvement');
  const sections = [{ heading: tr('Summary'), points: r.summary }];
  // v0.17.86: warehouse staff - stock-in work from Tarahum BMS and van items received
  const w = r.warehouse;
  if (w) sections.push({ heading: `${tr('Warehouse stock-in')} – ${w.score != null ? `${w.score} / 100` : tr('No score yet')}`, columns: [{ h: tr('What') }, { h: tr('Result') }, { h: tr('Meaning') }],
    rows: [[tr('Checked (already in stock)'), n0(w.checkedPieces), tr('Pieces checked in BMS Warehouse stock-in')], [tr('Added'), n0(w.addedPieces), tr('Pieces added to the stock in BMS')],
      [tr('Received from the vans'), n0(w.receivedPieces), tr('Collected items received at the warehouse')], [tr('Days with stock-in work'), `${w.workedDays} / ${w.days}`, tr('Working days in the role')],
      ...(w.parts || []).map((x) => [tr(x.label), x.points != null ? `${x.points} / 100` : tr('no data'), `${x.weight}% ${tr('of the warehouse score')}`])].map((c) => ({ cells: c })) });
  const PARTS = [['loading', 'Loading speed for the work', 30, 'Actual time against the time Tarahum AI expects'], ['effort', 'Loading work done', 20, 'Weight, big items, taking apart, hard places'],
    ['attendance', 'Attendance', 15, 'Days worked out of fleet working days'], ['rating', 'Ratings', 25, "Driver's and supervisor's ratings"], ['care', 'Vehicle care', 10, 'No damage found to be his fault at inspections']];
  sections.push({ heading: tr('How the score is made'), note: tr('Each part is out of 100. A part with no data this period is left out and the others count more.'),
    bars: PARTS.map(([k, l, w, n]) => { const v = p.parts?.[k]; return { label: tr(l), note: `${w}% · ${tr(n)}`, value: v == null ? tr('no data') : `${v} / 100`, pct: v || 0,
      tone: v == null ? 'info' : v >= 85 ? 'good' : v >= 60 ? 'ok' : 'bad', verdict: v == null ? '' : v >= 85 ? tr('Good') : v >= 60 ? tr('Fair') : tr('Low') }; }) });
  // the loading measure in plain words
  const sp = p.speedPct;
  const lb = [];
  if (sp != null) lb.push({ label: tr('Loading time'), note: tr('Only from "Loading" to "Done"; waiting for the donor is not counted'), value: `${n0(p.actualMin)} min`,
    avg: `${tr('expected')} ${n0(p.expectedMin)} min`, pct: Math.min(100, p.actualMin / Math.max(p.actualMin, p.expectedMin) / 1.2 * 100), avgPct: Math.min(100, p.expectedMin / Math.max(p.actualMin, p.expectedMin) / 1.2 * 100),
    tone: sp >= 95 ? 'good' : sp >= 75 ? 'ok' : 'bad', verdict: sp >= 105 ? tr('Faster than expected') : sp >= 95 ? tr('As expected') : sp >= 75 ? tr('A bit slow') : tr('Slow') });
  lb.push({ label: tr('Loading work per day'), note: tr('Minutes of work Tarahum AI expects per day'), value: `${n0(p.effortPerDay)} min`, avg: r.avgEffortPerDay ? `${tr('helpers')}: ${n0(r.avgEffortPerDay)} min` : '',
    ...(() => { const m = Math.max(p.effortPerDay, r.avgEffortPerDay || 0) * 1.3 || 1; return { pct: p.effortPerDay / m * 100, avgPct: r.avgEffortPerDay ? r.avgEffortPerDay / m * 100 : null }; })(),
    tone: !r.avgEffortPerDay ? 'info' : p.effortPerDay >= r.avgEffortPerDay * 0.95 ? 'good' : p.effortPerDay >= r.avgEffortPerDay * 0.75 ? 'ok' : 'bad',
    verdict: !r.avgEffortPerDay ? '' : p.effortPerDay >= r.avgEffortPerDay * 1.15 ? tr('More than most') : p.effortPerDay >= r.avgEffortPerDay * 0.85 ? tr('Like the others') : tr('Less than most') });
  sections.push({ heading: tr('Loading'), bars: lb, note: p.visitsWaiting ? `${tr('Tarahum AI is still estimating')} ${pl(p.visitsWaiting, 'visit', 'visits')}.` : tr("Grey mark = expected time / helpers' average.") });
  sections.push({ heading: tr('What the work was'), columns: [{ h: tr('What') }, { h: tr('Count') }, { h: tr('Meaning') }], rows: [
    [tr('Weight loaded'), `${n0(p.kg)} kg`, pl(p.items, 'item', 'items')],
    [tr('Heavy or two-person items'), p.heavyPieces, tr('40 kg or more, or carried by two')],
    [tr('Items taken apart'), p.takenApart, tr('Beds, wardrobes, cupboards that had to be dismantled')],
    [tr('Visits in hard places'), p.hardPlaces, tr('Basement, stairs, corridors or cluttered storage')],
    [tr('Waiting for donors'), `${n0(p.waitMin)} min`, tr('Not counted against him')]].map((c) => ({ cells: c })) });
  sections.push({ heading: tr('Attendance and ratings'), columns: [{ h: tr('What') }, { h: tr('Result') }, { h: tr('Meaning') }], rows: [
    [tr('Days worked'), `${p.days} / ${p.workingDays}`, tr('Days on a van out of fleet working days')],
    [tr("Driver's rating"), rateTxt(p.driverRating), tr('From the driver at the end of each day')],
    [tr("Supervisor's rating"), rateTxt(p.supervisorRating), tr('Monthly, from the supervisor')]].map((c) => ({ cells: c })) });
  // the visits behind it
  const PLACE = { 'villa / open area': tr('Villa / open area'), building: tr('Building'), corridor: tr('Long corridor'), 'basement / storage': tr('Basement / storage'), stairs: tr('Stairs'), 'cluttered room': tr('Cluttered room') };
  sections.push({ heading: tr('Donor visits'), empty: tr('No donors collected in this period.'),
    columns: [{ h: tr('Date') }, { h: tr('Donor') }, { h: tr('Place') }, { h: tr('Items'), fmt: 'int' }, { h: 'kg', fmt: 'int' }, { h: tr('Taken apart'), fmt: 'int' }, { h: tr('Expected') }, { h: tr('Took') }, { h: tr('Waited') }],
    rows: (r.visits || []).map((v) => ({ cells: [v.date ? fmtDate(v.date) : '', v.donorName || '', v.placeNote ? tr(v.placeNote) : v.siteKind ? PLACE[v.siteKind] || v.siteKind : '…', v.items, v.kg, v.takenApart,
      v.expectedMin != null ? `${n0(v.expectedMin)} min` : '…', v.actualMin != null ? `${n0(v.actualMin)} min` : '—', v.waitMin ? `${n0(v.waitMin)} min` : '—'] })) });
  sections.push({ heading: tr('Score, last 6 months'), bars: r.trend.map((t) => ({ label: new Date(t.month + '-15T00:00:00Z').toLocaleDateString(LANG === 'ar' ? 'ar-AE' : 'en-GB', { month: 'long', year: 'numeric' }),
    value: t.score != null ? `${t.score}` : '—', avg: t.days ? pl(t.days, 'day', 'days') : tr('not working'), pct: t.score || 0, tone: t.score == null ? 'info' : t.score >= 85 ? 'good' : t.score >= 60 ? 'ok' : 'bad' })) });
  sections.push({ heading: tr('Day by day'), dayIds: r.history.map((h) => h.id), empty: tr('No working days in this period.'),
    columns: [{ h: tr('Date') }, { h: tr('Van') }, { h: tr('Driver') }, { h: tr('Collected'), fmt: 'int' }, { h: tr('Items'), fmt: 'int' }, { h: 'kg', fmt: 'int' }, { h: tr('Loading') }, { h: tr("Driver's rating") }],
    rows: r.history.map((h) => ({ cells: [fmtDate(h.date + 'T08:00:00Z'), h.van || '', h.driver || '', h.collected, h.items, h.kg,
      h.expectedMin ? `${n0(h.actualMin)} / ${n0(h.expectedMin)} min` : '—', h.driverRating ? word[h.driverRating] : '—'] })) });
  const tiles = [{ label: tr('Attendance'), value: `${p.days} / ${p.workingDays}`, sub: tr('days') },
    { label: tr('Loading speed'), value: sp != null ? `${n0(sp)}%` : '…', sub: sp != null ? tr('of the expected pace') : tr('being estimated') },
    { label: tr('Weight loaded'), value: `${n0(p.kg)} kg`, sub: pl(p.items, 'item', 'items') },
    { label: tr('Donors collected'), value: `${p.collected}`, sub: p.takenApart ? `${p.takenApart} ${tr('taken apart')}` : '' }];
  return { rating, tiles, sections, word };
}

async function helperDetail(d, id, from, to, scoreCol, ini) {
  d.innerHTML = '<div class="fx-loading"><span class="spin"></span></div>';
  const r = await api(`/api/fleet/helpers-performance/${id}?from=${from}&to=${to}`);
  const p = r.helper;
  const A = helperAppraisal(r), word = A.word;
  const month = to.slice(0, 7);
  d.innerHTML = `<div class="pf-h"><span class="pf-av lg">${esc(ini(p.name))}</span><div style="flex:1"><h3>${esc(p.name)}</h3><div class="small muted">${tr('Helper')} · ${fmtDate(r.from + 'T08:00:00Z')} – ${fmtDate(r.to + 'T08:00:00Z')}</div></div>
      <span id="pExp"><button>${tr('Appraisal')}</button></span>
      <div class="pf-score" style="--c:${scoreCol(p.score)}"><b>${p.score ?? '—'}</b><span>${esc(A.rating)}</span></div></div>
    <div class="pf-sec"><div class="pf-ks">${A.tiles.map((t) => `<div class="pf-k"><span>${esc(t.label)}</span><b>${esc(t.value)}</b>${t.sub ? `<small>${esc(t.sub)}</small>` : ''}</div>`).join('')}</div></div>
    ${A.sections.slice(0, 5).map(apSecHtml).join('')}
    <div class="pf-sec"><h4>${tr("Supervisor's rating for")} ${esc(new Date(month + '-01T00:00:00').toLocaleDateString(LANG === 'ar' ? 'ar-AE' : 'en-GB', { month: 'long', year: 'numeric' }))}</h4>
      <div class="row" style="gap:8px;flex-wrap:wrap">${[3, 2, 1].map((n) => `<button data-rate="${n}" class="${r.monthly.find((m) => m.month === month)?.rating === n ? 'primary' : ''}">${word[n]}</button>`).join('')}
        <input id="rateNote" placeholder="${esc(tr('Note (optional)'))}" value="${esc(r.monthly.find((m) => m.month === month)?.note || '')}" style="flex:1;min-width:180px"></div></div>
    ${A.sections.slice(5).map(apSecHtml).join('')}`;
  $$('tr[data-day]', d).forEach((x) => x.onclick = () => (location.hash = `#/fleet?t=drivers&day=${x.dataset.day}`));
  $$('[data-rate]', d).forEach((b) => b.onclick = () => runBusy(b, async () => {
    await api(`/api/fleet/helpers/${id}/monthly-rating`, { method: 'POST', body: { month, rating: +b.dataset.rate, note: $('#rateNote', d).value || null } });
    toast(tr('Saved'), 'ok'); helperDetail(d, id, from, to, scoreCol, ini);
  }));
  exportButtons($('#pExp button', d), async () => ({
    title: `${tr('Helper appraisal')} – ${p.name}`, subtitle: `${fmtDate(r.from + 'T08:00:00Z')} – ${fmtDate(r.to + 'T08:00:00Z')}`, lang: LANG, fileName: `Appraisal ${p.name} ${r.from} to ${r.to}`,
    tiles: [{ label: tr('Score'), value: `${p.score ?? '—'} / 100`, sub: A.rating, hi: true }, ...A.tiles],
    sections: A.sections.map(apDocSection),
  }));
}


// ---------------------------------------------------------------- v0.17.45 (asked 29 Dec 2026): no fill is skipped – everything is shown
async function vipResult(r) {
  if (r.message) { modal('ENOC VIP statement', `<p>${esc(r.message)}</p>`, [{ label: 'OK', cls: 'primary' }]); return; }
  let refs = { vehicles: [] }; try { refs = await api('/api/care/vehicles/refs'); } catch { }
  const vOpt = `<option value="">${tr('— choose the vehicle —')}</option>` + refs.vehicles.map((v) => `<option value="${v.id}">${esc(v.plate)} · ${esc(v.name || '')}</option>`).join('');
  const notSaved = (r.problems || []).filter((p) => !p.saved && !p.summary), info = (r.problems || []).filter((p) => p.saved || p.summary);
  const m = modal('ENOC VIP statement', `<p><b>${r.added}</b> ${tr('new fills saved')} · <b>${r.alreadyIn}</b> ${tr('already uploaded before (not counted twice)')}${r.corrected ? ` · <b>${r.corrected}</b> ${tr('amounts corrected to include VAT')}` : ''}${r.relinked ? ` · <b>${r.relinked}</b> ${tr('earlier fills linked to their vehicle')}` : ''}.</p>
    ${notSaved.length ? `<div class="notice warn small"><b>${notSaved.length} ${tr('line(s) could not be saved – check them:')}</b>${notSaved.map((p) => `<div>${tr('Row')} ${p.row}: ${esc(p.why)}<br><span class="muted">${esc(p.text)}</span></div>`).join('')}</div>` : `<div class="notice small" style="background:#ecfdf5">✓ ${tr('Every fill in the statement is saved.')}</div>`}
    ${r.unmatched?.length ? `<h3 style="margin:14px 0 6px">${tr('Tags not on any vehicle yet')}</h3><p class="small muted">${tr('Their fills are saved. Choose the vehicle for each tag: all its fills are linked at once, and future statements too.')}</p>
      <div class="table-wrap"><table><tbody>${r.unmatched.map((u, i) => `<tr><td><b>${esc(u.tag)}</b><div class="small muted">${esc(u.plate || '')}</div></td><td class="num">${u.fills} ${tr('fills')}<div class="small muted">AED ${n0(u.aed)}</div></td><td><select data-vt="${i}">${vOpt}</select></td><td><button class="sm primary" data-va="${i}">${tr('Link')}</button></td></tr>`).join('')}</tbody></table></div>` : ''}
    ${info.length ? `<details class="small" style="margin-top:10px"><summary>${info.length} ${tr('other lines (top-ups, refunds…)')}</summary>${info.map((p) => `<div>${tr('Row')} ${p.row}: ${esc(p.why)} <span class="muted">${esc(p.text)}</span></div>`).join('')}</details>` : ''}
    <p class="small muted">${tr('Each vehicle\'s fuel figure is measured from these litres once it has 500 km of odometer readings.')}</p>`,
    [{ label: 'OK', cls: 'primary', onClick: async (mm, close) => { close(); route(); } }], { wide: true });
  // pre-choose the vehicle whose plate matches the plate on the statement
  (r.unmatched || []).forEach((u, i) => {
    const sel = $(`[data-vt="${i}"]`, m); const d = (u.plate || '').replace(/[^0-9]/g, '');
    const hit = d.length >= 4 && refs.vehicles.find((v) => v.plate.replace(/[^0-9]/g, '') === d);
    if (hit) sel.value = hit.id;
  });
  $$('[data-va]', m).forEach((b) => b.onclick = () => runBusy(b, async () => {
    const i = +b.dataset.va, sel = $(`[data-vt="${i}"]`, m);
    if (!sel.value) { toast(tr('Choose the vehicle first.'), 'err'); return; }
    const x = await api('/api/fleet/vip-statement/assign', { method: 'POST', body: { tag: r.unmatched[i].tag, vehicleId: sel.value } });
    b.closest('tr').innerHTML = `<td colspan="4" class="small">✓ ${esc(r.unmatched[i].tag)} → ${esc(sel.options[sel.selectedIndex].text)} · ${x.linked} ${tr('fills linked')}</td>`;
  }));
}


// ---------------------------------------------------------------- v0.17.47: ENOC fills on no vehicle yet - stays visible until each tag is linked
async function vipUnlinked(host) {
  if (!host) return;
  let rows = []; try { rows = await api('/api/fleet/vip-statement/unlinked'); } catch { return; }
  if (!rows.length) { host.innerHTML = ''; return; }
  let refs = { vehicles: [] }; try { refs = await api('/api/care/vehicles/refs'); } catch { }
  const vOpt = `<option value="">${tr('— choose the vehicle —')}</option>` + refs.vehicles.map((v) => `<option value="${v.id}">${esc(v.plate)} · ${esc(v.name || '')}</option>`).join('');
  host.innerHTML = `<div class="card" style="border:1px solid #f59e0b"><h2>⚠ ${tr('ENOC fills not on any vehicle yet')}</h2>
    <p class="small muted">${tr('These fills are saved but not counted on a vehicle, because their tag or plate matches no vehicle (for example the plate code differs). Choose the vehicle and press Link: all their fills move to it, and future statements too.')}</p>
    <div class="table-wrap"><table><thead><tr><th>${tr('Tag')}</th><th>${tr('Plate on the statement')}</th><th class="num">${tr('Fills')}</th><th class="num">${tr('Litres')}</th><th class="num">AED</th><th>${tr('Dates')}</th><th></th><th></th></tr></thead><tbody>
    ${rows.map((u, i) => `<tr><td><b>${esc(u.tag)}</b></td><td>${esc(u.plate || '—')}</td><td class="num">${u.fills}</td><td class="num">${n1(u.litres)}</td><td class="num"><b>${n0(u.aed)}</b></td><td class="small">${esc(u.from)} → ${esc(u.to)}</td><td><select data-ut="${i}">${vOpt}</select></td><td><button class="sm primary" data-ul="${i}">${tr('Link')}</button></td></tr>`).join('')}</tbody></table></div></div>`;
  rows.forEach((u, i) => { const d = (u.plate || '').replace(/[^0-9]/g, ''); const hit = d.length >= 4 && refs.vehicles.find((v) => v.plate.replace(/[^0-9]/g, '') === d); if (hit) $(`[data-ut="${i}"]`, host).value = hit.id; });
  $$('[data-ul]', host).forEach((b) => b.onclick = () => runBusy(b, async () => {
    const i = +b.dataset.ul, sel = $(`[data-ut="${i}"]`, host);
    if (!sel.value) { toast(tr('Choose the vehicle first.'), 'err'); return; }
    const x = await api('/api/fleet/vip-statement/assign', { method: 'POST', body: { tag: rows[i].tag, vehicleId: sel.value } });
    toast(`${x.linked} ${tr('fills linked')}`, 'ok'); route();
  }));
}


// ---------------------------------------------------------------- v0.17.48 (asked 29 Dec 2026): plate code and plate number edited separately
const EMIRATE_WORDS = ['DXB', 'DUBAI', 'AUH', 'ABUDHABI', 'SHJ', 'SHARJAH', 'AJM', 'AJMAN', 'RAK', 'FUJ', 'FUJAIRAH', 'UAQ'];
function plateSplit(p) {
  const parts = String(p || '').toUpperCase().match(/[A-Z]+|[0-9]+/g) || [];
  const rest = parts.filter((x) => !EMIRATE_WORDS.includes(x));
  const num = rest.filter((x) => /^[0-9]/.test(x)).sort((a, b) => b.length - a.length)[0] || '';
  const code = rest.find((x) => /^[A-Z]/.test(x) && x.length <= 3) || '';
  const emirate = parts.find((x) => EMIRATE_WORDS.includes(x)) || '';
  return { code, num, emirate };
}
function plateFields(plate) {
  const p = plateSplit(plate);
  return `${field(tr('Plate code'), `<input name="plateCode" value="${esc(p.code)}" maxlength="3" placeholder="K" style="text-transform:uppercase" data-nomic>`)}
    ${field(tr('Plate number'), `<input name="plateNum" value="${esc(p.num)}" inputmode="numeric" maxlength="6" placeholder="68005" data-nomic>`)}
    ${field(tr('Emirate / prefix (optional)'), `<input name="plateEmirate" value="${esc(p.emirate)}" maxlength="12" placeholder="DXB" style="text-transform:uppercase" data-nomic>`)}`;   // v0.17.55: can be changed or cleared
}
function plateJoin(f) {
  const code = String(f.plateCode || '').toUpperCase().replace(/[^A-Z]/g, ''), num = String(f.plateNum || '').replace(/[^0-9]/g, '');
  delete f.plateCode; delete f.plateNum; const em = String(f.plateEmirate || '').trim().toUpperCase(); delete f.plateEmirate;
  if (!num) return '';
  return (em ? em + ' ' + (code ? code + ' ' : '') : (code ? code + '-' : '')) + num;
}


// ---------------------------------------------------------------- v0.17.49 (agreed 29 Dec 2026): Falcon GPS tracker link (Settings)
async function falconCard(box) {
  let r; try { r = await api('/api/falcon/status'); } catch (e) { box.innerHTML = `<div class="notice warn">${esc(e.message)}</div>`; return; }
  const ok = r.lastOk ? new Date(r.lastOk) : null;
  const APIS = [['TravelUrl', 'Travel Summary (321)', 'km, odometer, driving, idling, speeding per day'], ['LiveUrl', 'Live / Object Status (323)', 'where each vehicle is now'],
    ['StopsUrl', 'Stops / Stoppage Detail (324)', 'real arrival at donors, unplanned stops'], ['EcoUrl', 'Eco Driving (325)', 'idling, speeding, harsh driving on the driver'],
    ['InactiveUrl', 'Inactive Summary (326)', 'trackers that stopped reporting'], ['SpeedUrl', 'Speed vs Distance (322)', 'km per speed band (later)']];
  const ago = (h) => h == null ? '—' : h < 1 ? `${Math.round(h * 60)} min ${tr('ago')}` : h < 48 ? `${Math.round(h)} h ${tr('ago')}` : `${Math.round(h / 24)} ${tr('days ago')}`;
  box.innerHTML = `<p class="muted small">${tr('Every 2 minutes the server collects from Falcon: each vehicle\'s position, km, odometer, stops and driving. The tracker km becomes the official km of a van\'s working day, the odometer photos are checked against it, real arrival times at donors are taken from the stops, and violations go on the driver who drove.')}</p>
    <div class="form"><div class="full"><b>${tr('Falcon login')}</b> <span class="small muted">– ${tr('Falcon gives a token for this username and password; it is sent with every report')}</span></div>
      ${field(tr('Falcon username'), `<input id="fcUser" value="${esc(r.username || '')}" autocomplete="off" data-nomic>`)}
      ${field(tr('Falcon password'), `<input id="fcPass" type="password" autocomplete="new-password" placeholder="${r.hasPassword ? esc(tr('Saved – type a new one only to replace it')) : ''}" data-nomic>`)}
      <div class="full">${field(tr('Login address'), `<input id="fcTok" value="${esc(r.tokenUrl || '')}" data-nomic>`)}</div>
      ${field(`${tr('Falcon frequency (seconds)')} <span class="small muted">– ${tr('as set in Falcon › Customize APIs (now 2 minutes = 120). If Falcon lowers it, type the new number here.')}</span>`, `<input id="fcFreq" type="number" min="2" max="3600" value="${esc(r.frequencySec || 120)}" style="max-width:120px" data-nomic>`)}
      <div class="full row" style="gap:8px"><button id="fcLogin">${tr('Test the login')}</button></div>
      ${APIS.map(([k, l, d]) => `<div class="full">${field(`${tr(l)} <span class="small muted">– ${tr(d)}</span>`, `<input data-fu="${k}" value="${esc(r.urls?.[k] || '')}" data-nomic>`)}</div>`).join('')}
      <div class="full row" style="gap:8px;flex-wrap:wrap"><button class="primary" id="fcSave">${tr('Save')}</button><button id="fcNow">${tr('Collect now')}</button>
        <span class="small ${r.lastError ? 'bad' : 'muted'}">${r.lastError ? '⚠ ' + esc(r.lastError) : ok ? tr('Last answer from Falcon') + ': ' + fmtDT(ok.toISOString()) : tr('Not connected yet')}</span></div>
      <div class="full small muted">${tr('Empty a box to switch that part off.')}</div></div>
    <h3 style="margin:14px 0 6px">${tr('Tracker IMEI of each vehicle')}</h3>
    <div class="table-wrap"><table><thead><tr><th>${tr('Vehicle')}</th><th>${tr('Tracker IMEI')}</th><th></th><th>${tr('Now')}</th><th class="num">${tr('Today')}</th></tr></thead><tbody>
    ${r.vehicles.map((v) => { const L = v.live; const silent = L && (L.silentHours >= 24 || L.inactiveDays >= 1);
      return `<tr><td><b>${esc(v.plate)}</b> <span class="small muted">${v.kind === 'car' ? tr('Tarahum car') : tr('Fleet')}</span></td>
      <td><input data-fi="${v.id}" value="${esc(v.imei || '')}" inputmode="numeric" maxlength="20" style="max-width:190px" data-nomic></td>
      <td><button class="sm" data-fs="${v.id}">${tr('Save')}</button> ${v.imei ? `<button class="sm ghost" data-ft="${v.imei}">${tr('Test')}</button>` : ''}</td>
      <td class="small">${L ? `<span class="chip ${silent ? 'bad' : L.ignition ? 'ok' : 'info'}">${silent ? tr('Silent') : L.ignition ? tr('Engine on') : tr('Parked')}</span> ${L.speedKmh ? n0(L.speedKmh) + ' km/h · ' : ''}${esc((L.place || '').split(',').slice(0, 2).join(','))}<div class="muted">${tr('last signal')} ${ago(L.silentHours)}</div>` : v.imei ? '—' : ''}</td>
      <td class="num small">${v.today ? `<b>${n1(v.today.runningKm)} km</b> · ${n0(v.today.runMin)} ${tr('min driving')}${v.today.speeding ? ` · ⚠ ${v.today.speeding}` : ''}` : v.imei ? '—' : ''}</td></tr>`; }).join('')}</tbody></table></div>`;
  $('#fcSave', box).onclick = (e) => runBusy(e.currentTarget, async () => { const urls = {}; $$('[data-fu]', box).forEach((i) => { urls[i.dataset.fu] = i.value; }); await api('/api/falcon/settings', { method: 'PUT', body: { urls, username: $('#fcUser', box).value, password: $('#fcPass', box).value, tokenUrl: $('#fcTok', box).value, frequencySec: Number($('#fcFreq', box).value) || null } }); toast(tr('Saved'), 'ok'); falconCard(box); });
  $('#fcLogin', box).onclick = (e) => runBusy(e.currentTarget, async () => { const urls = {}; $$('[data-fu]', box).forEach((i) => { urls[i.dataset.fu] = i.value; });
    await api('/api/falcon/settings', { method: 'PUT', body: { urls, username: $('#fcUser', box).value, password: $('#fcPass', box).value, tokenUrl: $('#fcTok', box).value, frequencySec: Number($('#fcFreq', box).value) || null } });
    try { const x = await api('/api/falcon/login-test', { method: 'POST' }); toast(x.message, 'ok'); } catch (err) { toast(err.message, 'err'); } });
  $('#fcNow', box).onclick = (e) => runBusy(e.currentTarget, async () => { await api('/api/falcon/sync', { method: 'POST' }); toast(tr('Collecting from Falcon now – the list updates in a few minutes'), 'ok'); setTimeout(() => falconCard(box), 60000); });
  $$('[data-fs]', box).forEach((b) => b.onclick = () => runBusy(b, async () => { await api('/api/falcon/imei', { method: 'PUT', body: { vehicleId: b.dataset.fs, imei: $(`[data-fi="${b.dataset.fs}"]`, box).value } }); toast(tr('Saved'), 'ok'); }));
  $$('[data-ft]', box).forEach((b) => b.onclick = () => runBusy(b, async () => {
    const x = await api('/api/falcon/test', { method: 'POST', body: { imei: b.dataset.ft } });
    modal(tr('Falcon answer'), x.length ? x.map((s) => `<p><b>${esc(s.plate || s.imei)}</b>: ${n1(s.runningKm)} km ${tr('today')} · ${tr('odometer')} ${n0(s.startOdo)} → ${n0(s.endOdo)} · ${tr('driving')} ${n0(s.runMin)} min · ${tr('idling')} ${n0(s.idleMin)} min · ${tr('top speed')} ${n0(s.maxKmh)} km/h · ${tr('speeding')} ${s.speeding}</p>`).join('') : `<p>${tr('Falcon answered, but sent nothing for this IMEI today.')}</p>`, [{ label: 'OK', cls: 'primary' }]);
  }));
}


/** v0.17.52: every stop the van's Falcon tracker recorded during the day, and what it was. */
function trackerStopsCard(d) {
  const st = d.trackerStops || [];
  if (!st.length) return '';
  const K = { donor: ['ok', 'At donor'], yard: ['info', 'Tarahum yard'], fuel: ['info', 'Fuel station'], other: ['warn', 'Not at a donor'] };
  return `<div class="card"><h2>📡 ${tr('Stops from the GPS tracker')}</h2><div class="table-wrap"><table><thead><tr><th>${tr('Arrived')}</th><th>${tr('Left')}</th><th class="num">${tr('Minutes')}</th><th>${tr('What')}</th><th>${tr('Place')}</th></tr></thead><tbody>
    ${st.map((s) => { const [c, l] = K[s.kind] || K.other; return `<tr><td>${fmtTime(s.arrivalUtc)}</td><td>${s.departUtc ? fmtTime(s.departUtc) : '—'}</td><td class="num">${n0(s.minutes)}${s.idleMin >= 3 ? `<div class="small muted">${tr('engine on')} ${n0(s.idleMin)}</div>` : ''}</td>
      <td><span class="chip ${c}">${tr(l)}</span>${s.jobName ? ` <b>${esc(s.jobName)}</b>` : ''}</td><td class="small">${esc((s.place || '').split(',').slice(0, 3).join(','))}${s.lat ? ` · <a href="https://www.google.com/maps?q=${s.lat},${s.lng}" target="_blank" rel="noopener">${tr('map')}</a>` : ''}</td></tr>`; }).join('')}</tbody></table></div>
    <div class="small muted">${tr('Arrival at a donor is taken from the tracker when the van parked within 300 m of the donor\'s pin.')}</div></div>`;
}


/** v0.17.55: who may delete collected items in the portal (office roles and super users). */
function canDelItems() { return !!(S.me && (S.me.isSuperUser || ['Admin', 'Manager', 'Developer'].includes(S.me.role) || S.me.fleetRole === 'Supervisor')); }
