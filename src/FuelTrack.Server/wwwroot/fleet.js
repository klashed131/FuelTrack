// Tarahum FuelTrack — Fleet (vans / pickups), v0.10 step A.
// Supervisor / manager / admin: live vehicles, donors per driver and day, working-day logs, vehicles.
// Fleet drivers and helpers: their own schedule (today, past, future) and their working days.
// (c) 2026 Faraz Moula. All rights reserved.

const JOB_STATUS = {
  Pending: ['info', 'Planned'], Arrived: ['warn', 'At donor now'], Collected: ['ok', 'Collected'],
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
    ? [['live', 'Live'], ['schedule', 'Donors / schedule'], ['days', 'Working days'], ['vehicles', 'Vehicles']]
    : [['schedule', 'My schedule'], ['days', 'My working days']];
  el.innerHTML = `<div class="page-head"><div><h1>Fleet</h1><div class="muted">${office ? 'Vans and pickups: live view, donor collections and daily logs' : 'Your donor collections and working days'}</div></div></div>
    <div class="filters"><div class="tabs">${tabs.map(([k, l]) => `<button data-t="${k}" class="${k === tab ? 'active' : ''}">${l}</button>`).join('')}</div></div>
    <div id="ftab"></div>`;
  $$('[data-t]', el).forEach((b) => b.onclick = () => (location.hash = '#/fleet?t=' + b.dataset.t));
  const box = $('#ftab', el);
  if (tab === 'live' && office) return fleetLive(box);
  if (tab === 'vehicles' && office) return fleetVehicles(box);
  if (tab === 'days') return fleetDays(box, q, office);
  return fleetSchedule(box, q, office);
}

// ---------------------------------------------------------------- live
async function fleetLive(box) {
  const days = await api('/api/fleet/live');
  box.innerHTML = `<div class="tiles">
      <div class="tile"><div class="label">Vehicles out now</div><div class="value">${days.length}</div></div>
      <div class="tile"><div class="label">Donors done today</div><div class="value">${days.reduce((a, d) => a + d.jobsDone, 0)} / ${days.reduce((a, d) => a + d.jobsTotal, 0)}</div></div>
      <div class="tile"><div class="label">Collected</div><div class="value">${days.reduce((a, d) => a + d.collected, 0)}</div></div></div>
    <div class="card"><h2>Where they are</h2><div id="map" style="height:440px"></div><div class="small muted" style="margin-top:6px">Updates every minute. Grey = no signal for over 10 minutes.</div></div>
    <div class="card"><div class="table-wrap"><table><thead><tr><th>Driver / helpers</th><th>Vehicle</th><th>Out since</th><th>Now</th><th>Donors</th><th class="num">GPS km</th><th>Last seen</th></tr></thead>
    <tbody>${days.length ? days.map((d) => `<tr class="click" data-day="${d.id}"><td><b>${esc(d.driverName)}</b><div class="small muted">${d.helpers.map((h) => esc(h.name)).join(', ') || 'no helpers'}</div></td>
      <td>${esc(d.vehicle?.plateNo || '')}<div class="small muted">${esc(d.vehicle?.name || '')}</div></td><td>${fmtTime(d.startUtc)}<div class="small muted">${n0(d.startOdometerKm)} km out</div></td>
      <td>${d.atDonor ? `<span class="chip warn">At ${esc(d.atDonor)}</span>` : d.last && d.last.speedKmh > 5 ? `<span class="chip ok">Driving ${n0(d.last.speedKmh)} km/h</span>` : '<span class="chip info">Stopped</span>'}</td>
      <td>${d.jobsDone} / ${d.jobsTotal}</td><td class="num">${n1(d.gpsKm)}</td><td class="small">${d.last ? `${d.last.minutesAgo < 1 ? 'just now' : n0(d.last.minutesAgo) + ' min ago'}` : '—'}</td></tr>`).join('')
      : '<tr><td colspan="7" class="empty">No vehicle is out right now.</td></tr>'}</tbody></table></div></div>`;
  $$('tr[data-day]', box).forEach((r) => r.onclick = () => (location.hash = '#/fleetday/' + r.dataset.day));
  if (typeof L === 'undefined') { $('#map').innerHTML = '<div class="empty">Map unavailable.</div>'; return; }
  const map = L.map($('#map'), { scrollWheelZoom: false });
  L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', { maxZoom: 19, attribution: '© OpenStreetMap contributors' }).addTo(map);
  const pts = [];
  days.filter((d) => d.last).forEach((d) => {
    const old = d.last.minutesAgo > 10;
    const icon = L.divIcon({ className: '', iconSize: null, html: `<div class="fleet-pin ${old ? 'old' : ''}">${esc(d.vehicle?.plateNo || '')}</div>` });
    L.marker([d.last.lat, d.last.lng], { icon }).addTo(map)
      .bindPopup(`<b>${esc(d.driverName)}</b><br>${esc(d.vehicle?.name || '')}<br>${d.atDonor ? 'At ' + esc(d.atDonor) + '<br>' : ''}Last seen ${fmtTime(d.last.utc)}`);
    pts.push([d.last.lat, d.last.lng]);
  });
  if (pts.length) map.fitBounds(pts, { padding: [40, 40], maxZoom: 14 }); else map.setView([25.2321, 55.5612], 11);
  const again = setTimeout(() => { if (location.hash.startsWith('#/fleet') && (location.hash.includes('t=live') || !location.hash.includes('t='))) route(); }, 60000);
  window.addEventListener('hashchange', () => clearTimeout(again), { once: true });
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
      ${office ? `<select id="drv"><option value="">All drivers</option>${drivers.map((d) => opt(d.id, d.fullName, driver)).join('')}</select><div class="spacer"></div><button class="primary" id="addJob">+ Add donor</button>` : ''}
    </div></div>
    <div class="card"><div class="table-wrap"><table><thead><tr><th>#</th><th>Donor</th><th>Items</th>${office ? '<th>Driver</th>' : ''}<th>Status</th><th>Arrived</th><th>Time there</th><th>Note</th></tr></thead>
    <tbody>${res.jobs.length ? res.jobs.map((j, i) => `<tr class="${office ? 'click' : ''}" data-job="${j.id}"><td>${i + 1}</td>
      <td><b>${esc(j.donorName)}</b><div class="small muted"><bdi dir="ltr">${esc(j.donorPhone || '')}</bdi> ${j.address ? '· ' + esc(j.address) : ''}</div>${j.mapLink ? `<a class="small" href="${esc(j.mapLink)}" target="_blank" rel="noopener" onclick="event.stopPropagation()">Map</a>` : ''}</td>
      <td class="small">${esc(j.items || '—')}</td>${office ? `<td>${esc(j.driverName || '— not assigned —')}</td>` : ''}
      <td>${jobChip(j.status)}${j.vehicleFull === true ? ' <span class="chip bad">Vehicle full</span>' : ''}${j.rescheduleDate ? `<div class="small muted">to ${esc(j.rescheduleDate)}</div>` : ''}</td>
      <td class="small">${j.arrivedUtc ? fmtTime(j.arrivedUtc) + (j.arrivedDistanceM != null ? `<div class="${j.arrivedDistanceM > 300 ? 'bad' : 'muted'}">${n0(j.arrivedDistanceM)} m from donor</div>` : '') : '—'}</td>
      <td>${mins(j.minutesThere)}</td><td class="small">${esc(j.outcomeNote || j.notes || '')}${j.hasPhoto ? ` <a href="#" data-ph="${j.id}">Photo</a>` : ''}</td></tr>`).join('')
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
  const byId = Object.fromEntries(res.jobs.map((j) => [j.id, j]));
  $$('tr[data-job]', box).forEach((r) => r.onclick = () => edit(byId[r.dataset.job]));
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
      <div class="tile"><div class="label">Km (odometer)</div><div class="value">${n0(sum('odometerKm'))}</div></div>
      <div class="tile"><div class="label">Driving time</div><div class="value">${mins(sum('drivingMinutes'))}</div></div>
      <div class="tile"><div class="label">Donors collected</div><div class="value">${sum('collected')}</div></div>
      <div class="tile"><div class="label">Fuel (est.)</div><div class="value">${aed(sum('fuelCostAed'))}</div><div class="sub">AED · ${n1(sum('litres'))} L</div></div></div>
    <div class="card"><div class="table-wrap"><table><thead><tr><th>Day</th><th>Driver / helpers</th><th>Vehicle</th><th>Time out → in</th><th>Km out → in</th><th class="num">Km</th><th>Driving / stopped</th><th>Donors</th><th class="num">Fuel AED</th></tr></thead>
    <tbody>${days.length ? days.map((d) => `<tr class="click" data-day="${d.id}"><td>${fmtDate(d.startUtc)}${d.status === 'Active' ? ' <span class="chip ok">Out now</span>' : ''}</td>
      <td><b>${esc(d.driverName)}</b><div class="small muted">${d.helpers.map((h) => esc(h.name)).join(', ')}</div></td><td>${esc(d.vehicle?.plateNo || '')}</td>
      <td>${fmtTime(d.startUtc)} → ${d.endUtc ? fmtTime(d.endUtc) : '…'}</td><td>${n0(d.startOdometerKm)} → ${d.endOdometerKm != null ? n0(d.endOdometerKm) : '…'}</td>
      <td class="num">${d.odometerKm != null ? n1(d.odometerKm) : n1(d.gpsKm)}</td><td>${mins(d.drivingMinutes)} / ${mins(d.stoppedMinutes)}</td>
      <td>${d.collected} collected / ${d.jobsTotal}</td><td class="num">${aed(d.fuelCostAed)}</td></tr>`).join('')
      : '<tr><td colspan="9" class="empty">No working days in this period.</td></tr>'}</tbody></table></div></div>`;
  const go = () => (location.hash = `#/fleet?t=days&from=${$('#f1').value}&to=${$('#f2').value}`);
  $('#f1', box).onchange = go; $('#f2', box).onchange = go;
  $$('tr[data-day]', box).forEach((r) => r.onclick = () => (location.hash = '#/fleetday/' + r.dataset.day));
}

async function pageFleetDay(el, id) {
  const d = await api('/api/fleet/days/' + id);
  el.innerHTML = `<div class="page-head"><div><a href="#/fleet?t=days" class="small">‹ Working days</a><h1>${esc(d.driverName)} · ${fmtDate(d.startUtc)}</h1>
      <div class="muted">${esc(d.vehicle?.plateNo || '')} ${esc(d.vehicle?.name || '')} · helpers: ${d.helpers.map((h) => esc(h.name)).join(', ') || 'none'}</div></div>
      <div class="spacer"></div>${d.status === 'Active' ? '<span class="chip ok">Out now</span>' : '<span class="chip info">Finished</span>'}</div>
    <div class="tiles">
      <div class="tile"><div class="label">Time out → in</div><div class="value">${fmtTime(d.startUtc)} → ${d.endUtc ? fmtTime(d.endUtc) : '…'}</div><div class="sub">${mins(d.totalMinutes)} in total</div></div>
      <div class="tile"><div class="label">Km out → in</div><div class="value">${n0(d.startOdometerKm)} → ${d.endOdometerKm != null ? n0(d.endOdometerKm) : '…'}</div><div class="sub">${d.odometerKm != null ? n1(d.odometerKm) + ' km' : ''} · GPS ${n1(d.gpsKm)} km</div></div>
      <div class="tile"><div class="label">Driving</div><div class="value">${mins(d.drivingMinutes)}</div></div>
      <div class="tile"><div class="label">Stopped</div><div class="value">${mins(d.stoppedMinutes)}</div><div class="sub">${d.stopCount} stops</div></div>
      <div class="tile"><div class="label">Fuel (est.)</div><div class="value">${aed(d.fuelCostAed)}</div><div class="sub">AED · ${n1(d.litres)} L ${esc(d.vehicle?.fuel || '')}</div></div></div>
    <div class="grid two" style="margin-top:16px">
      ${d.hasStartPhoto ? `<div class="card"><h2>Odometer out</h2><img data-src="/api/fleet/photo/start/${d.id}" style="width:100%;border-radius:10px"></div>` : ''}
      ${d.hasEndPhoto ? `<div class="card"><h2>Odometer in</h2><img data-src="/api/fleet/photo/end/${d.id}" style="width:100%;border-radius:10px"></div>` : ''}</div>
    <div class="card"><h2>Route and stops</h2><div id="map"></div></div>
    <div class="card"><h2>Donors</h2><div class="table-wrap"><table><thead><tr><th>Donor</th><th>Status</th><th>Arrived</th><th>Time there</th><th>Note</th></tr></thead>
      <tbody>${d.jobs.length ? d.jobs.map((j) => `<tr><td><b>${esc(j.donorName)}</b><div class="small muted">${esc(j.items || '')}</div></td><td>${jobChip(j.status)}${j.vehicleFull === true ? ' <span class="chip bad">Vehicle full</span>' : ''}</td>
        <td>${j.arrivedUtc ? fmtTime(j.arrivedUtc) : '—'}</td><td>${mins(j.minutesThere)}</td><td class="small">${esc(j.outcomeNote || '')}${j.hasPhoto ? ` <a href="#" data-ph="${j.id}">Photo</a>` : ''}</td></tr>`).join('')
        : '<tr><td colspan="5" class="empty">No donors on this day.</td></tr>'}</tbody></table></div></div>
    <div class="card"><h2>All stops</h2><div class="table-wrap"><table><thead><tr><th>From</th><th>To</th><th>Stopped</th><th>Where</th></tr></thead>
      <tbody>${(d.stops || []).length ? d.stops.map((s) => `<tr><td>${fmtTime(s.fromUtc)}</td><td>${fmtTime(s.toUtc)}</td><td>${mins(s.minutes)}</td>
        <td>${s.donor ? `<b>${esc(s.donor)}</b>` : '<span class="muted">Not at a donor</span>'} <a class="small" href="https://www.google.com/maps?q=${s.lat},${s.lng}" target="_blank" rel="noopener">map</a></td></tr>`).join('')
        : `<tr><td colspan="4" class="empty">${d.status === 'Active' ? 'Stops are worked out when the day ends.' : 'No stops.'}</td></tr>`}</tbody></table></div></div>`;
  loadPhotos(el);
  $$('[data-ph]', el).forEach((a) => a.onclick = (e) => { e.preventDefault(); fleetPhoto('job', a.dataset.ph); });
  if (typeof L === 'undefined') return;
  const map = L.map($('#map'), { scrollWheelZoom: false });
  L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', { maxZoom: 19, attribution: '© OpenStreetMap contributors' }).addTo(map);
  const pts = (d.route || []).map((p) => [p.lat, p.lng]);
  const dot = (c) => ({ radius: 8, color: '#fff', weight: 2, fillColor: c, fillOpacity: 1 });
  if (pts.length > 1) map.fitBounds(L.polyline(pts, { color: '#2563eb', weight: 4, opacity: .85 }).addTo(map).getBounds(), { padding: [30, 30] });
  else map.setView([25.2321, 55.5612], 11);
  (d.stops || []).forEach((s) => L.circleMarker([s.lat, s.lng], dot(s.donor ? '#f59e0b' : '#94a3b8')).addTo(map)
    .bindPopup(`<b>${esc(s.donor || 'Stop')}</b><br>${fmtTime(s.fromUtc)}–${fmtTime(s.toUtc)} (${mins(s.minutes)})`));
  d.jobs.filter((j) => j.lat).forEach((j) => L.circleMarker([j.lat, j.lng], { ...dot('#7c3aed'), radius: 6 }).addTo(map).bindPopup('Donor: ' + esc(j.donorName)));
}

// ---------------------------------------------------------------- vehicles
async function fleetVehicles(box) {
  const list = await api('/api/fleet/vehicles?all=true');
  box.innerHTML = `<div class="card"><div class="filters" style="margin:0"><div class="muted">${list.length} vehicles</div><div class="spacer"></div><button class="primary" id="addV">+ Add vehicle</button></div>
    <div class="table-wrap"><table><thead><tr><th>Plate</th><th>Vehicle</th><th>Type</th><th>Capacity</th><th>Cargo (L × W × H m)</th><th>Fuel</th><th>VIP tag</th><th class="num">Last km</th><th>Status</th></tr></thead>
    <tbody>${list.length ? list.map((v) => `<tr class="click" data-v="${v.id}"><td><b>${esc(v.plateNo)}</b></td><td>${esc(v.name)}</td><td>${esc(v.type)}</td><td>${v.capacityTons ? n1(v.capacityTons) + ' t' : '—'}</td>
      <td>${v.cargoLengthM ? `${v.cargoLengthM} × ${v.cargoWidthM ?? '?'} × ${v.cargoHeightM ?? '?'}` : '—'}</td><td>${esc(v.fuel)}</td><td>${esc(v.vipTagNo || '—')}</td><td class="num">${n0(v.lastOdometerKm)}</td>
      <td>${v.isActive ? (v.inUseBy ? `<span class="chip ok">Out with ${esc(v.inUseBy)}</span>` : '<span class="chip info">Available</span>') : '<span class="chip">Inactive</span>'}</td></tr>`).join('')
      : '<tr><td colspan="9" class="empty">No vehicles yet. Add the vans and pickups.</td></tr>'}</tbody></table></div></div>`;
  const byId = Object.fromEntries(list.map((v) => [v.id, v]));
  const edit = (v) => {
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
      ${field('Fuel use L/100 km (until measured)', `<input name="lPer100Km" data-type="number" type="number" step="0.1" value="${v.lPer100Km ?? ''}" placeholder="pickup ~15">`)}
      ${field('Odometer digits', `<input name="odometerDigitCount" data-type="number" type="number" min="4" max="8" value="${v.odometerDigitCount ?? 6}">`)}
      ${field('Odometer display', `<select name="odometerDisplayType" data-type="nullable">${[['', 'Not sure'], ['DigitalSegment', 'LCD (segment digits)'], ['DigitalTft', 'Screen (TFT)'], ['Mechanical', 'Rolling numbers']].map(([k, l]) => opt(k, l, v.odometerDisplayType || '')).join('')}</select>`)}
      <label class="check full"><input type="checkbox" name="isActive" ${v.isActive ? 'checked' : ''}> Active</label></div>`,
      [{ label: 'Cancel' }, { label: 'Save', cls: 'primary', onClick: async (m, close) => {
        const f = readForm(m);
        if (!f.plateNo) throw new Error(tr('Plate number is needed.'));
        await api(isNew ? '/api/fleet/vehicles' : '/api/fleet/vehicles/' + v.id, { method: isNew ? 'POST' : 'PUT', body: f });
        close(); toast('Saved', 'ok'); route();
      } }]);
  };
  $('#addV', box).onclick = () => edit(null);
  $$('tr[data-v]', box).forEach((r) => r.onclick = () => edit(byId[r.dataset.v]));
}
