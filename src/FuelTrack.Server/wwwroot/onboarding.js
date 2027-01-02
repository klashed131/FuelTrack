/* FuelTrack web: first sign-in (agreement + signature, car + registration card), guided tour,
   vehicle-use allowance and signed agreements. (c) 2026 Faraz Moula. All rights reserved. */
'use strict';

// ---------- small markdown reader for the agreement text (## headings, **bold**, tables, paragraphs) ----------
function mdToHtml(md) {
  const inline = (t) => esc(t).replace(/\*\*(.+?)\*\*/g, '<b>$1</b>');
  const lines = String(md || '').replace(/\r/g, '').split('\n');
  let html = '';
  for (let i = 0; i < lines.length; i++) {
    const l = lines[i].trim();
    if (!l) continue;
    if (l.startsWith('## ')) { html += `<h3>${inline(l.slice(3))}</h3>`; continue; }
    if (l.startsWith('|')) {
      const rows = [];
      while (i < lines.length && lines[i].trim().startsWith('|')) {
        const cells = lines[i].trim().replace(/^\||\|$/g, '').split('|').map((c) => c.trim());
        if (!cells.every((c) => /^:?-{3,}:?$/.test(c))) rows.push(cells);
        i++;
      }
      i--;
      html += '<div class="table-wrap"><table>' + rows.map((r, n) => '<tr>' + r.map((c) => (n ? `<td>${inline(c)}</td>` : `<th>${inline(c)}</th>`)).join('') + '</tr>').join('') + '</table></div>';
      continue;
    }
    html += `<p>${inline(l)}</p>`;
  }
  return html;
}

// ---------- gate: runs before every page ----------
S.onb = null;
async function onboardingGate() {
  // asked once per sign-in; a failed answer is remembered too, so pages don't wait on it again
  // v0.17.29: if the answer failed (slow line), it is asked again after 8 seconds and the agreement or tour then shows by itself
  if (S.onb === null) S.onb = await api('/api/onboarding').catch(() => {
    setTimeout(async () => { if (S.onb !== false || !S.access) return; S.onb = null; if (!(await onboardingGate()) && typeof afterRender === 'function') afterRender(); }, 8000);
    return false;
  });
  if (!S.onb) return false;
  if (S.onb.needsAgreement) { renderAgreement(); return true; }
  if (S.onb.needsCar && !S.onb.noCarForWork && !sessionStorage.getItem('ft_card_later')) { renderCarSetup(); return true; }
  return false;
}
async function refreshOnboarding() { S.onb = null; await onboardingGate() || route(); }

function onbFrame(inner) {
  app.innerHTML = `<div class="onb">
    <div class="onb-top"><img src="img/logo.png" alt="Tarahum Charity Foundation" class="onb-logo"><div class="spacer"></div>
      ${langSwitch()}<button class="sm" id="onbOut">Sign out</button></div>
    <div class="onb-card">${inner}</div>
    <div class="onb-foot">${esc(S.brand.copyright)}</div></div>`;
  wireLangSwitch(app);
  $('#onbOut').onclick = logout;
}

// ---------- signature pad ----------
function signaturePad(canvas) {
  const ctx = canvas.getContext('2d');
  const fit = () => {
    const r = canvas.getBoundingClientRect(), dpr = window.devicePixelRatio || 1;
    canvas.width = Math.round(r.width * dpr); canvas.height = Math.round(r.height * dpr);
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.lineWidth = 2.4; ctx.lineCap = 'round'; ctx.lineJoin = 'round'; ctx.strokeStyle = '#0b2a5b';
  };
  fit();
  let drawing = false, last = null, strokes = 0;
  const pos = (e) => { const r = canvas.getBoundingClientRect(); return { x: e.clientX - r.left, y: e.clientY - r.top }; };
  canvas.addEventListener('pointerdown', (e) => { drawing = true; last = pos(e); canvas.setPointerCapture(e.pointerId); e.preventDefault(); });
  canvas.addEventListener('pointermove', (e) => {
    if (!drawing) return;
    const p = pos(e);
    ctx.beginPath(); ctx.moveTo(last.x, last.y); ctx.lineTo(p.x, p.y); ctx.stroke();
    last = p; strokes++;
    canvas.dispatchEvent(new Event('signed'));
  });
  ['pointerup', 'pointercancel', 'pointerleave'].forEach((ev) => canvas.addEventListener(ev, () => { drawing = false; }));
  return {
    isEmpty: () => strokes < 8,
    clear: () => { ctx.clearRect(0, 0, canvas.width, canvas.height); strokes = 0; canvas.dispatchEvent(new Event('signed')); },
    png: () => canvas.toDataURL('image/png'),
  };
}

// ---------- step 1: the agreement ----------
function renderAgreement() {
  const a = S.onb.agreement;
  onbFrame(`
    <div class="onb-steps"><span class="on">1. Agreement</span><span>2. Your car</span><span>3. Start</span></div>
    <h1 data-noi18n>${esc(a.title)}</h1>
    <p class="muted">Version ${a.versionNo}.0 · Please read the agreement, tick each statement and sign at the end.</p>
    <table class="onb-who"><tr><th>Employee name</th><td data-noi18n>${esc(a.employee.fullName)}</td><th>Employee ID</th><td data-noi18n>${esc(a.employee.employeeNo)}</td></tr>
      <tr><th>Job title</th><td data-noi18n>${esc(a.employee.jobTitle || '—')}</td><th>Department</th><td data-noi18n>${esc(a.employee.department || '—')}</td></tr></table>
    <div class="agreement-text" data-noi18n dir="${a.language === 'ar' ? 'rtl' : 'ltr'}">${mdToHtml(a.body)}</div>
    <div class="agreement-statements" data-noi18n dir="${a.language === 'ar' ? 'rtl' : 'ltr'}">
      <label class="check all"><input type="checkbox" id="stAll"> <span><b>${a.language === 'ar' ? 'تحديد الكل: قرأت جميع البنود أدناه وأوافق عليها' : 'Select all: I have read and agree to all the statements below'}</b></span></label>
      ${a.statements.map((s, i) => `<label class="check"><input type="checkbox" class="st" data-i="${i}"> <span>${esc(s)}</span></label>`).join('')}
    </div>
    ${field('Declaration of interests (write "None" if there is nothing to declare)', '<textarea id="decl" rows="2" data-noi18n>' + (LANG === 'ar' ? 'لا يوجد' : 'None') + '</textarea>', 'full')}
    <div class="sig-box"><div class="sig-head"><b>Your signature</b><button class="sm ghost" id="sigClear">Clear</button></div>
      <canvas id="sig"></canvas><div class="small muted">Sign with your mouse or finger inside the box.</div></div>
    <div class="onb-actions"><button class="primary" id="signBtn" disabled>Sign and continue</button></div>`);
  const pad = signaturePad($('#sig'));
  const check = () => { $('#signBtn').disabled = $$('.st').some((c) => !c.checked) || pad.isEmpty(); };
  // v0.13.26: one tick for all statements (each one can still be ticked or unticked on its own)
  const all = $('#stAll');
  const syncAll = () => { const n = $$('.st').filter((c) => c.checked).length; all.checked = n === $$('.st').length; all.indeterminate = n > 0 && !all.checked; };
  all.addEventListener('change', () => { $$('.st').forEach((c) => { c.checked = all.checked; }); check(); });
  $$('.st').forEach((c) => c.addEventListener('change', () => { syncAll(); check(); }));
  $('#sig').addEventListener('signed', check);
  $('#sigClear').onclick = () => pad.clear();
  $('#signBtn').onclick = async () => {
    const b = $('#signBtn'); b.disabled = true; b.innerHTML = '<span class="spin"></span> Signing…';
    try {
      const r = await api('/api/onboarding/sign', { method: 'POST', body: {
        language: a.language, tickedCount: $$('.st').filter((c) => c.checked).length,
        declaration: $('#decl').value, signaturePng: pad.png(), device: 'Web · ' + navigator.userAgent.slice(0, 150) } });
      toast(`Signed · reference ${r.referenceNo}`, 'ok');
      await refreshOnboarding();
    } catch (e) { fail(e); b.disabled = false; b.textContent = 'Sign and continue'; }
  };
}

// ---------- step 2: car and registration card ----------
let CATALOG = null;
async function carCatalog() {
  if (!CATALOG) CATALOG = await fetch('car_catalog.json').then((r) => r.json()).catch(() => ({}));
  return CATALOG;
}

function shrinkImage(file, maxSide = 1600) {
  return new Promise((resolve, reject) => {
    const img = new Image();
    img.onload = () => {
      const k = Math.min(1, maxSide / Math.max(img.width, img.height));
      const c = document.createElement('canvas');
      c.width = Math.round(img.width * k); c.height = Math.round(img.height * k);
      c.getContext('2d').drawImage(img, 0, 0, c.width, c.height);
      resolve(c.toDataURL('image/jpeg', 0.85));
    };
    img.onerror = () => reject(new Error('This file is not a photo. Choose a JPG or PNG photo of the registration card.'));
    img.src = URL.createObjectURL(file);
  });
}

async function renderCarSetup() {
  const car = S.onb.car;
  const cat = await carCatalog();
  const makes = Object.keys(cat).sort();
  onbFrame(`
    <div class="onb-steps"><span class="done">1. Agreement ✓</span><span class="on">2. Your car</span><span>3. Start</span></div>
    <h1>Register your car</h1>
    <p class="muted">Enter the car you use for Tarahum work, and upload a clear photo of its registration card (Mulkiya). The fuel card is linked to this plate.</p>
    ${car ? `<div class="notice">Your car: <b>${esc(car.plateNumber)}</b> · ${esc(car.make)} ${esc(car.model)} ${car.year || ''}</div>` : `
    <div class="form">
      ${field('Plate number (e.g. DXB P 44291)', '<input id="plate" placeholder="DXB P 44291">')}
      ${field('Make', `<input id="make" list="makes"><datalist id="makes">${makes.map((m) => `<option value="${esc(m)}">`).join('')}</datalist>`)}
      ${field('Model', '<input id="model" list="models"><datalist id="models"></datalist>')}
      ${field('Year', '<input id="year" type="number" min="1990" max="2030" placeholder="2022">')}
      ${field('Fuel', `<select id="grade">${Object.entries(GRADES).map(([k, v]) => `<option value="${k}" ${k === 'Special95' ? 'selected' : ''}>${esc(v)}</option>`).join('')}</select>`)}
      ${field('Tank size (litres)', '<input id="tank" type="number" min="20" max="200" value="60">')}
      ${field('Fuel use (L/100 km, from the car model)', '<input id="l100" type="number" step="0.1" min="3" max="30" value="9">')}
    </div>`}
    <div class="upload-box">
      <b>Registration card (Mulkiya) photo</b>
      <input type="file" id="mulkiya" accept="image/*" capture="environment">
      <img id="mulkPrev" alt="" hidden>
    </div>
    <div class="onb-actions">
      <button class="ghost" id="noCar">I don't use my car for Tarahum work</button>
      <button id="cardLater">Add the registration card later</button>
      <button class="primary" id="saveCar">Save and continue</button></div>`);
  const fillModels = () => {
    const list = cat[$('#make')?.value] || [];
    $('#models').innerHTML = list.map((m) => `<option value="${esc(m.model)}">`).join('');
  };
  if (!car) {
    $('#make').addEventListener('input', fillModels);
    $('#model').addEventListener('change', () => {
      const m = (cat[$('#make').value] || []).find((x) => x.model === $('#model').value);
      if (m) { $('#tank').value = m.tank; $('#l100').value = m.l100; }
    });
  }
  let photo = null;
  $('#mulkiya').onchange = async (e) => {
    const f = e.target.files[0]; if (!f) return;
    try { photo = await shrinkImage(f); $('#mulkPrev').src = photo; $('#mulkPrev').hidden = false; } catch (err) { fail(err); }
  };
  $('#noCar').onclick = async () => {
    if (!confirm(tr('Without a registered car you cannot record trips or use a fuel card. Continue?'))) return;
    try { await api('/api/onboarding/no-car', { method: 'POST', body: { noCar: true } }); await refreshOnboarding(); } catch (e) { fail(e); }
  };
  $('#cardLater').onclick = async () => {
    // Save the car details if they were typed, then continue; trips stay blocked in the app until the card is uploaded
    try {
      const plate = $('#plate').value.trim(), make = $('#make').value.trim(), model = $('#model').value.trim();
      if (!car?.id && plate && make && model) {
        await api('/api/vehicles', { method: 'POST', body: {
          plateNumber: plate, make, model, year: Number($('#year').value) || null, fuelGrade: $('#grade').value,
          tankCapacityLitres: Number($('#tank').value) || 60, ratedLPer100Km: Number($('#l100').value) || 9, cityFactor: null } });
      }
    } catch (e) { fail(e); return; }
    sessionStorage.setItem('ft_card_later', '1');
    toast('You can upload the registration card later. Trips can only be recorded after it is uploaded.', 'ok');
    route();
  };
  $('#saveCar').onclick = async () => {
    const b = $('#saveCar');
    try {
      if (!photo) throw new Error('Add a photo of the registration card.');
      b.disabled = true; b.innerHTML = '<span class="spin"></span> Saving…';
      let id = car?.id;
      if (!id) {
        const plate = $('#plate').value.trim(), make = $('#make').value.trim(), model = $('#model').value.trim();
        if (!plate || !make || !model) throw new Error('Enter the plate number, make and model.');
        id = await api('/api/vehicles', { method: 'POST', body: {
          plateNumber: plate, make, model, year: Number($('#year').value) || null, fuelGrade: $('#grade').value,
          tankCapacityLitres: Number($('#tank').value) || 60, ratedLPer100Km: Number($('#l100').value) || 9, cityFactor: null } });
      }
      await api(`/api/vehicles/${id}/registration-card`, { method: 'POST', body: { photo, ocrText: null } });
      toast('Car registered', 'ok');
      await refreshOnboarding();
    } catch (e) { fail(e); b.disabled = false; b.textContent = 'Save and continue'; }
  };
}

// ---------- guided tour ----------
function tourSteps() {
  const office = isOffice();
  const steps = [
    { text: `Welcome to Tarahum Logistics, ${(S.me.fullName || '').split(' ')[0]}. This short tour shows where everything is.` },
    { sel: '.nav a[href="#/me"]', text: 'My dashboard: your trips, the Tarahum fuel in your car, your allowance and your requests at a glance.' },
  ];
  if (office) steps.push({ sel: '.nav a[href="#/overview"]', text: 'Overview: every driver you are responsible for, with anything that needs attention first.' });
  steps.push(
    { sel: '.nav a[href="#/trips"]', text: 'Trips: every work trip recorded in the app, with its route, distance and fuel.' },
    { sel: '.nav a[href="#/bills"]', text: 'Fuel bills: the receipts photographed in the app, with what was read from each one.' },
    { sel: '.nav a[href="#/topups"]', text: office
      ? 'Top-up requests: card top-ups and fuel reimbursements waiting for you. Open one to see the trips, bills, invoice and history before you decide.'
      : 'Top-up requests: ask for a card top-up and follow each approval step. Fuel you paid yourself is claimed in the app under Fuel reimbursement.' },
    { sel: '.nav a[href="#/allowance"]', text: office
      ? 'Vehicle allowance: AED 10 per qualifying work trip. Approve each person\'s monthly total here.'
      : 'Vehicle allowance: AED 10 for every qualifying work trip, paid monthly with your salary.' },
    { sel: '.nav a[href="#/findings"]', text: 'Findings: anything the system flagged that needs an explanation.' },
  );
  if (office) steps.push({ sel: '.nav a[href="#/reports"]', text: 'Reports: export trips, bills, work vs personal use, top-ups and the audit pack for any period.' });
  steps.push(
    { sel: '#bell', text: 'Notifications: approvals, top-ups and messages appear here.' },
    { sel: '.topbar .lang-switch', text: 'Switch between English and Arabic at any time.' },
    { sel: '#tourBtn', text: 'You are ready. Record trips and fuel bills with the Tarahum Logistics app on your phone. Press ? to see this tour again.' },
  );
  return steps;
}

function startTour() {
  // leave out steps for buttons that are not on screen (on phones some live in the menu)
  const steps = tourSteps().filter((st) => !st.sel || st.sel.startsWith('.nav') || ($(st.sel) && $(st.sel).getBoundingClientRect().width > 0));
  let i = 0;
  const layer = document.createElement('div');
  layer.className = 'tour-layer';
  layer.innerHTML = '<div class="tour-hole"></div><div class="tour-tip" role="dialog"><div class="tour-text"></div><div class="tour-nav"><span class="tour-count"></span><div class="spacer"></div><button class="sm ghost" data-a="skip">Skip</button><button class="sm" data-a="back">Back</button><button class="sm primary" data-a="next">Next</button></div></div>';
  document.body.appendChild(layer);
  const hole = $('.tour-hole', layer), tip = $('.tour-tip', layer);
  const finish = () => {
    layer.remove(); document.body.classList.remove('menu-open');
    if (S.onb) S.onb.tourWebDone = true;
    api('/api/onboarding/tour', { method: 'POST', body: { where: 'web' } }).catch(() => {});
  };
  const show = () => {
    const st = steps[i];
    const phone = window.matchMedia('(max-width: 900px)').matches;
    if (phone) document.body.classList.toggle('menu-open', !!(st.sel && st.sel.startsWith('.nav')));
    setTimeout(() => {
      const el = st.sel ? $(st.sel) : null;
      $('.tour-text', tip).textContent = tr(st.text);
      $('.tour-count', tip).textContent = `${i + 1} / ${steps.length}`;
      $('[data-a="back"]', tip).disabled = i === 0;
      $('[data-a="next"]', tip).textContent = tr(i === steps.length - 1 ? 'Finish' : 'Next');
      if (el && el.getBoundingClientRect().width) {
        const r = el.getBoundingClientRect(), pad = 6;
        Object.assign(hole.style, { display: 'block', left: r.left - pad + 'px', top: r.top - pad + 'px', width: r.width + pad * 2 + 'px', height: r.height + pad * 2 + 'px' });
        const below = r.bottom + 190 < window.innerHeight;
        const left = Math.min(Math.max(12, r.left), window.innerWidth - 332);
        Object.assign(tip.style, { left: left + 'px', top: (below ? r.bottom + 14 : Math.max(12, r.top - 14 - tip.offsetHeight)) + 'px', transform: 'none' });
      } else {
        hole.style.display = 'none';
        Object.assign(tip.style, { left: '50%', top: '40%', transform: 'translate(-50%, -50%)' });
      }
    }, phone ? 260 : 0);
  };
  tip.addEventListener('click', (e) => {
    const a = e.target.dataset.a;
    if (a === 'skip') return finish();
    if (a === 'back' && i > 0) { i--; show(); }
    if (a === 'next') { if (i < steps.length - 1) { i++; show(); } else finish(); }
  });
  window.addEventListener('resize', show, { once: true });
  show();
}

function afterRender() {
  const tb = $('.topbar');
  if (tb && !$('#tourBtn')) {
    const b = document.createElement('button');
    b.id = 'tourBtn'; b.className = 'ghost tour-btn'; b.title = tr('Show the tour'); b.textContent = '?';
    b.onclick = startTour;
    $('#bell').before(b);
  }
  if (S.onb && !S.onb.tourWebDone && !S.tourShown && !NX_EMBED) { S.tourShown = true; setTimeout(startTour, 500); }
  if (['settings'].includes(location.hash.replace(/^#\/?/, '').split(/[/?]/)[0]) && isAdmin() && !$('#appFiles')) appFilesCard();
  // Registration card postponed: a reminder button on My dashboard
  if (S.onb?.needsCar && !S.onb.noCarForWork && (location.hash.replace(/^#\/?/, '').split(/[/?]/)[0] || 'me') === 'me' && !$('#addCard')) {
    const host = $('#content .page-head');
    if (host) {
      const b = document.createElement('button');
      b.id = 'addCard'; b.className = 'primary sm'; b.style.margin = '8px 8px 0 0';
      b.textContent = tr('Upload registration card (needed before trips)');
      b.onclick = () => { sessionStorage.removeItem('ft_card_later'); renderCarSetup(); };
      host.after(b);
    }
  }
  // "My signed agreement" on My dashboard
  const sig = S.onb?.signature;
  const page = (location.hash.replace(/^#\/?/, '').split(/[/?]/)[0]) || 'me';
  if (sig && page === 'me' && !$('#mySig')) {
    const host = $('#content .page-head');
    if (host) {
      const b = document.createElement('button');
      b.id = 'mySig'; b.className = 'sm'; b.style.marginTop = '8px';
      b.textContent = `${tr('My signed agreement')} · ${sig.referenceNo}`;
      b.onclick = () => openForm(sig.id);
      host.after(b);
    }
  }
}

// ---------- vehicle-use allowance ----------
async function pageAllowance(el, _id, q) {
  const month = q?.month || thisMonth();
  const data = await api(`/api/allowance?month=${month}`);
  const me = isOffice() ? null : await api('/api/allowance/mine').catch(() => null);
  const total = data.rows.reduce((t, r) => t + (r.amountAed || 0), 0);
  el.innerHTML = `
    <div class="page-head"><div><h1>Vehicle allowance</h1>
      <div class="muted">AED ${n0(data.perTripAed)} per qualifying work trip (at least 10 km, max 4 a day), approved monthly by the direct manager.</div></div>
      <div class="spacer"></div><input type="month" id="m" value="${month}">
      ${isRole('Finance', 'Admin', 'Developer') ? '<button id="paid">Mark approved as paid</button>' : ''}<button id="csv">Export (CSV)</button></div>
    ${me ? `<div class="tiles"><div class="tile"><div class="label">This month so far</div><div class="value">${me.trips}</div><div class="sub">qualifying trips · AED ${aed(me.amountAed)}</div></div>
      ${me.waiting ? `<div class="tile warn"><div class="label">Waiting</div><div class="value">${me.waiting}</div><div class="sub">trips with an open finding</div></div>` : ''}</div>` : ''}
    <div class="card"><div class="table-wrap"><table>
      <thead><tr><th>Employee</th><th>Department</th><th class="num">Eligible trips</th><th class="num">Amount (AED)</th><th class="num">Waiting</th><th class="num">Not eligible</th><th>Status</th><th></th></tr></thead>
      <tbody>${data.rows.length ? data.rows.map((r) => `<tr>
        <td><b>${esc(r.employee)}</b><div class="small muted">${esc(r.employeeNo)}</div></td><td>${esc(r.department || '—')}</td>
        <td class="num">${r.trips}</td><td class="num">${aed(r.amountAed)}</td><td class="num">${r.waiting || '—'}</td><td class="num">${r.notEligible || '—'}</td>
        <td>${r.approved ? `<span class="chip ok">Approved</span> <span class="small muted">${esc(r.approved.by || '')} · ${fmtDT(r.approved.utc)}</span>${r.approved.paidUtc ? ' <span class="chip info">Paid</span>' : ''}` : '<span class="chip warn">Not approved</span>'}</td>
        <td class="row-actions"><button class="sm" data-trips="${r.employeeId}" data-name="${esc(r.employee)}">Trips</button>
          ${r.canApprove ? `<button class="sm success" data-approve="${r.employeeId}">Approve</button>` : ''}</td></tr>`).join('')
        : '<tr><td colspan="8" class="empty">No trips for this month.</td></tr>'}</tbody>
      ${data.rows.length ? `<tfoot><tr><th colspan="3">Total</th><th class="num">${aed(total)}</th><th colspan="4"></th></tr></tfoot>` : ''}</table></div></div>
    <div id="tripChecks"></div>`;
  const showTrips = async (empId, name) => {
    const box = $('#tripChecks');
    box.innerHTML = '<div class="card"><div class="loading"><span class="spin"></span> Loading…</div></div>';
    try {
      const d = await api(`/api/allowance/trips?month=${month}${empId ? `&employeeId=${empId}` : ''}`);
      const chip = (st) => ({ eligible: '<span class="chip ok">Eligible</span>', paid: '<span class="chip info">Approved</span>',
        waiting: '<span class="chip warn">Waiting</span>', not_eligible: '<span class="chip bad">Not eligible</span>' })[st] || esc(st);
      const row = (t) => `<tr><td>${fmtDT(t.startUtc)}</td><td>${esc(t.purpose || '—')}${t.manual ? ' <span class="small muted">(added later)</span>' : ''}</td>
        <td class="num">${t.km}</td><td>${chip(t.state)}</td><td>${esc(tr(t.reason))}</td><td class="num">${t.amountAed ? aed(t.amountAed) : '—'}</td>
        <td><a href="#/trip/${t.id}">open</a></td></tr>`;
      box.innerHTML = `<div class="card"><h2 class="card-title">${esc(name || '')} · ${monthLabel(month)}</h2>
        <div class="muted small" style="margin:-4px 0 10px">${d.eligible} eligible (not yet approved) · ${d.waiting} waiting · ${d.notEligible} not eligible · ${d.paid} already approved</div>
        <div class="table-wrap"><table><thead><tr><th>Date</th><th>Purpose</th><th class="num">km</th><th>Allowance</th><th>Reason</th><th class="num">AED</th><th></th></tr></thead>
        <tbody>${d.trips.length ? d.trips.map(row).join('') : '<tr><td colspan="7" class="empty">No trips this month.</td></tr>'}
        ${d.olderUnpaid.length ? `<tr><th colspan="7">Earlier eligible trips not yet approved (included in this month's approval)</th></tr>${d.olderUnpaid.map(row).join('')}` : ''}</tbody></table></div></div>`;
      box.scrollIntoView({ behavior: 'smooth', block: 'start' });
    } catch (e) { box.innerHTML = ''; fail(e); }
  };
  $$('[data-trips]', el).forEach((b) => b.onclick = () => showTrips(b.dataset.trips, b.dataset.name));
  if (!isOffice()) showTrips(null, S.me.fullName);
  $('#m').onchange = (e) => { location.hash = `#/allowance?month=${e.target.value}`; };
  $$('[data-approve]', el).forEach((b) => b.onclick = async () => {
    b.disabled = true;
    try { await api('/api/allowance/approve', { method: 'POST', body: { employeeId: b.dataset.approve, month } }); toast('Approved', 'ok'); route(); }
    catch (e) { fail(e); b.disabled = false; }
  });
  if ($('#paid')) $('#paid').onclick = async () => {
    try { const r = await api('/api/allowance/paid', { method: 'POST', body: { month } }); toast(`${r.count} marked as paid`, 'ok'); route(); } catch (e) { fail(e); }
  };
  exportButtons($('#csv'), () => tableModel(tr('Vehicle allowance'), monthLabel(month),
    [['Employee'], ['Employee ID'], ['Department'], ['Trips', 'int'], ['Amount AED', 'aed'], ['Approved by'], ['Approved'], ['Paid']],
    [...data.rows.map((r) => [r.employee, r.employeeNo, r.department || '', r.trips, r.amountAed, r.approved?.by || '', r.approved ? fmtDT(r.approved.utc) : '', r.approved?.paidUtc ? fmtDT(r.approved.paidUtc) : '']),
      { cells: [tr('Total'), '', '', data.rows.reduce((t, r) => t + (r.trips || 0), 0), data.rows.reduce((t, r) => t + (r.amountAed || 0), 0), '', '', ''], style: 'total' }],
    { fileName: `Vehicle allowance ${month}` }));
}

// ---------- signed agreements (HR / admin) ----------
/** v0.13.27: the signed agreement opens in the popup; it downloads as a PDF only (no Excel for agreements). */
function openForm(id) {
  docView({ title: tr('Signed agreement'), view: () => ({ url: `/api/onboarding/signatures/${id}/form?format=html` }),
    pdf: async () => {
      let name = 'Signed agreement.pdf';
      const blob = await pdfOr(async () => { const r = await api(`/api/onboarding/signatures/${id}/pdf`, { raw: true });
        name = decodeURIComponent((r.headers.get('content-disposition') || '').match(/filename="?([^";]+)/)?.[1] || name); return r.blob(); },
      () => fetchBlob(`/api/onboarding/signatures/${id}/form?format=html`));
      return { blob, name }; } });
}

async function pageAgreements(el) {
  const d = await api('/api/onboarding/signatures');
  const signed = d.people.filter((p) => p.signed).length;
  el.innerHTML = `
    <div class="page-head"><div><h1>Staff agreements</h1><div class="muted">Version ${d.currentVersion}.0 · ${signed} of ${d.people.length} signed</div></div>
      <div class="spacer"></div><button id="edit">Edit and publish a new version</button></div>
    <div class="card"><div class="table-wrap"><table>
      <thead><tr><th>Employee</th><th>Department</th><th>Status</th><th>Reference</th><th>HR verified</th><th></th></tr></thead>
      <tbody>${d.people.map((p) => `<tr>
        <td><b>${esc(p.fullName)}</b><div class="small muted">${esc(p.employeeNo)}</div></td><td>${esc(p.department || '—')}</td>
        <td>${p.signed ? `<span class="chip ok">Signed</span> <span class="small muted">${fmtDT(p.signature.signedUtc)}</span>` : '<span class="chip warn">Not signed yet</span>'}</td>
        <td>${p.signed ? esc(p.signature.referenceNo) : '—'}</td>
        <td>${p.signed ? (p.signature.hrAckUtc ? `<span class="chip ok">Verified</span>` : `<button class="sm" data-ack="${p.signature.id}">Verify</button>`) : '—'}</td>
        <td>${p.signed ? `<button class="sm" data-form="${p.signature.id}">Open signed form</button>` : ''}</td></tr>`).join('')}</tbody></table></div></div>`;
  $$('[data-form]', el).forEach((b) => b.onclick = () => openForm(b.dataset.form));
  $$('[data-ack]', el).forEach((b) => b.onclick = async () => {
    b.disabled = true;
    try { await api(`/api/onboarding/signatures/${b.dataset.ack}/ack`, { method: 'POST' }); toast('Verified', 'ok'); route(); } catch (e) { fail(e); b.disabled = false; }
  });
  $('#edit').onclick = async () => {
    const v = await api('/api/onboarding/agreement');
    modal(`Publish version ${v.versionNo + 1}.0`, `
      <p class="notice warn">Publishing a new version asks every employee to read and sign it again at their next sign-in.</p>
      ${v.bodyEn.includes('7.1A') ? '' : `<div class="notice" style="margin-bottom:10px"><b>${tr('Location update (v0.15)')}</b>: ${tr('Tarahum cars (location in work hours while someone has the car) and drive reminders from the motion sensor need clause 7.1A and its statement. Add them, read them, then publish. They only start for each person after they sign.')}
        <div style="margin-top:8px"><button type="button" class="sm" id="add71a">${tr('Add clause 7.1A and its statement')}</button></div></div>`}
      <div class="form">
        ${field('Agreement text (English)', `<textarea name="bodyEn" rows="12" data-noi18n>${esc(v.bodyEn)}</textarea>`, 'full')}
        ${field('Agreement text (Arabic)', `<textarea name="bodyAr" rows="12" dir="rtl" data-noi18n>${esc(v.bodyAr)}</textarea>`, 'full')}
        ${field('Statements to tick (English, one per line)', `<textarea name="statementsEn" rows="8" data-noi18n>${esc(v.statementsEn)}</textarea>`, 'full')}
        ${field('Statements to tick (Arabic, one per line)', `<textarea name="statementsAr" rows="8" dir="rtl" data-noi18n>${esc(v.statementsAr)}</textarea>`, 'full')}
      </div>`, [{ label: 'Cancel' }, { label: 'Publish new version', cls: 'primary', onClick: async (m, close) => {
        const r = await api('/api/onboarding/agreement', { method: 'POST', body: readForm(m) });
        toast(`Version ${r.versionNo}.0 published`, 'ok'); close(); route();
      } }], { wide: true });
    const add = $('#add71a');
    if (add) add.onclick = async () => {
      const u = await api('/api/onboarding/agreement/location-update');
      const put = (name, text, after) => { const t = $(`textarea[name=${name}]`); if (!t || t.value.includes(text.slice(0, 20))) return;
        const i = after ? t.value.indexOf(after) : -1;
        if (i >= 0) { const end = t.value.indexOf('\n\n', i); t.value = end >= 0 ? t.value.slice(0, end) + '\n\n' + text + t.value.slice(end) : t.value + '\n\n' + text; }
        else t.value = t.value.trimEnd() + '\n\n' + text; };
      put('bodyEn', u.clauseEn, '7.1 '); put('bodyAr', u.clauseAr, '7.1 ');
      const st = (name, text) => { const t = $(`textarea[name=${name}]`); if (t && !t.value.includes(text.slice(0, 20))) t.value = t.value.trimEnd() + '\n' + text; };
      st('statementsEn', u.statementEn); st('statementsAr', u.statementAr);
      add.disabled = true; add.textContent = tr('Added - read it, then publish');
    };
  };
}

// ---------- fuel reimbursement claim (website) ----------
async function newClaim() {
  const st = await api('/api/onboarding').catch(() => null);
  const car = st?.car;
  if (!car) { toast('Register your car first (My dashboard).', 'error'); return; }
  const today = new Date(Date.now() - new Date().getTimezoneOffset() * 60000).toISOString().slice(0, 16);
  modal('New fuel reimbursement claim', `
    <div class="notice warn">Only for fuel for your registered car (<b data-noi18n>${esc(car.plateNumber)}</b>) that you paid with your own money because the card could not be used.
      Claim within 30 days with the original tax invoice from ENOC or another licensed UAE fuel station. The plate on the invoice must match your car.</div>
    <div class="form" style="margin-top:12px">
      <div class="upload-box full"><b>Tax invoice photo</b><input type="file" id="inv" accept="image/*"><img id="invPrev" style="max-height:160px;display:none;margin-top:8px;border-radius:8px"></div>
      ${field('Invoice date and time', `<input type="datetime-local" name="when" value="${today}" max="${today}">`)}
      ${field('Plate number on the invoice', `<input name="plate" value="${esc(car.plateNumber)}">`)}
      ${field('Station', '<input name="station" data-type="nullable">')}
      ${field('Invoice / transaction number', '<input name="receiptNumber" data-type="nullable">')}
      ${field('Litres', '<input name="litres" type="number" step="0.01" data-type="number">')}
      ${field('Price per litre', '<input name="pricePerLitre" type="number" step="0.01" data-type="number">')}
      ${field('Total incl. VAT (AED)', '<input name="totalAed" type="number" step="0.01" data-type="number">')}
      ${field('Why was the fuel card not used?', '<textarea name="reason" rows="2"></textarea>', 'full')}
      <label class="check full"><input type="checkbox" name="terms"> I confirm this fuel was for my registered car for Tarahum work, the invoice is original and not claimed before, and I accept clauses 4.9 to 4.14 of the agreement. Repeated claims are recorded and may be refused.</label>
      <div class="full"><div style="display:flex;align-items:center"><b>Your signature</b><span class="spacer" style="flex:1"></span><button type="button" class="sm ghost" id="clr">Clear</button></div>
        <canvas id="csig" style="width:100%;height:150px;border:2px dashed #b7c4dc;border-radius:12px;background:#fff;touch-action:none"></canvas></div>
    </div>`,
  [{ label: 'Cancel' }, { label: 'Submit for approval', cls: 'primary', onClick: async (m, close) => {
    const f = readForm(m);
    const file = $('#inv', m).files[0];
    if (!file) throw new Error('Take a photo of the fuel tax invoice.');
    if (!f.totalAed) throw new Error('Enter the total amount.');
    if (!f.reason || f.reason.length < 5) throw new Error('Explain why the fuel card was not used.');
    if (!f.terms) throw new Error('Accept the terms to continue.');
    if (pad.isEmpty()) throw new Error('Please sign inside the box.');
    const photo = await shrinkImage(file, 1600);
    await api('/api/reimbursements', { method: 'POST', body: {
      clientId: crypto.randomUUID ? crypto.randomUUID() : null, receiptUtc: new Date(f.when).toISOString(), station: f.station, receiptNumber: f.receiptNumber,
      litres: f.litres, pricePerLitre: f.pricePerLitre, totalAed: f.totalAed, fuelGrade: null, plate: f.plate, ocrText: null,
      reason: f.reason, acceptTerms: true, photo, signature: pad.png() } });
    close(); toast('Claim sent for approval. You will be notified of each step.', 'ok'); route();
  } }], { wide: true });
  const pad = signaturePad($('#csig'));
  $('#clr').onclick = () => pad.clear && pad.clear();
  $('#inv').onchange = (e) => { const fl = e.target.files[0]; if (fl) { const im = $('#invPrev'); im.src = URL.createObjectURL(fl); im.style.display = 'block'; } };
}

// ---------- app downloads (Settings) ----------
async function appFilesCard() {
  const host = $('#content'); if (!host) return;
  const box = document.createElement('div');
  box.className = 'card'; box.id = 'appFiles'; box.style.marginTop = '16px';
  host.appendChild(box);
  const link = location.origin + '/app';
  const draw = async () => {
    const i = await api('/api/admin/app-files').catch(() => null);
    if (!i) { box.remove(); return; }
    box.innerHTML = `<h2>App downloads</h2>
      <div class="muted small" style="margin-bottom:10px">Public page where staff and reviewers download the apps:
        <a href="${link}" target="_blank" data-noi18n>${esc(link)}</a> <button class="sm ghost" id="copyApp">Copy link</button></div>
      <div class="form">
        <div class="field full"><span>Android app</span>
          <div>${i.android ? `<span class="chip ok">Available</span> ${esc(i.androidVersion || '')} · ${i.androidMb} MB · ${fmtDT(i.androidUtc)}` : '<span class="chip warn">Not uploaded yet</span>'}</div></div>
        ${field('New Android file (FuelTrack.apk from the latest GitHub release)', '<input type="file" id="apk" accept=".apk,application/vnd.android.package-archive">', 'full')}
        ${field('Version (staff see "New version available" when it is newer than theirs)', `<input id="apkVer" placeholder="e.g. 0.9.3" value="${esc(i.androidVersion || '')}">`)}
        <div class="field"><span>&nbsp;</span><button class="primary" id="upApk">Upload Android app</button></div>
        <div class="muted small full">Files over 100 MB must be uploaded from the server PC (open http://localhost:5080/?local=1 there), or copied into <code data-noi18n>${esc(i.folder)}\\FuelTrack.apk</code>.</div>
        <div class="field full" style="border-top:1px solid var(--line,#e5e7eb);padding-top:12px"><span>iPhone app (installed with AltStore)</span>
          <div>${i.ios ? `<span class="chip ok">Available</span> <span data-noi18n>${esc(i.iosVersion || '')} (${esc(i.iosBuild || '')})</span> · ${i.iosMb} MB · ${fmtDT(i.iosUtc)}` : '<span class="chip warn">Not uploaded yet</span>'}</div></div>
        ${field('New iPhone file (FuelTrack.ipa from the latest GitHub release). The version is read from the file.', '<input type="file" id="ipa" accept=".ipa">', 'full')}
        <div class="field"><button class="primary" id="upIpa">Upload iPhone app</button></div>
        <div class="field full"><span>AltStore updates list address (add once in AltStore → Sources on each iPhone)</span>
          <div><code data-noi18n>${esc(i.source || '')}</code> <button class="sm ghost" id="copySrc">Copy</button></div></div>
        ${field('iPhone link (Apple TestFlight public link, when available)', `<input id="ipLink" value="${esc(i.iphoneLink || '')}" placeholder="https://testflight.apple.com/join/…">`, 'full')}
        ${field('iPhone note shown on the page (optional)', `<input id="ipNote" value="${esc(i.iphoneNote || '')}">`, 'full')}
        <div class="field"><button id="saveIp">Save iPhone details</button></div>
      </div>`;
    $('#copyApp').onclick = () => { navigator.clipboard?.writeText(link); toast('Link copied', 'ok'); };
    $('#upApk').onclick = async () => {
      const f = $('#apk').files[0];
      if (!f) { toast('Choose the FuelTrack.apk file first', 'error'); return; }
      const fd = new FormData(); fd.append('file', f); fd.append('version', $('#apkVer').value || '');
      const b = $('#upApk'); b.disabled = true; b.textContent = tr('Uploading…');
      try {
        const r = await fetch('/api/admin/app-files/android', { method: 'POST', body: fd, headers: { Authorization: 'Bearer ' + S.access } });
        if (!r.ok) throw new Error((await r.json().catch(() => ({}))).message || (r.status === 413 ? 'File too large for the internet route – upload from the server PC.' : 'Upload failed (' + r.status + ')'));
        toast('Android app uploaded', 'ok'); draw();
      } catch (e) { fail(e); b.disabled = false; b.textContent = tr('Upload Android app'); }
    };
    $('#copySrc').onclick = () => { navigator.clipboard?.writeText(i.source || ''); toast('Link copied', 'ok'); };
    $('#upIpa').onclick = async () => {
      const f = $('#ipa').files[0];
      if (!f) { toast('Choose the FuelTrack.ipa file first', 'error'); return; }
      const fd = new FormData(); fd.append('file', f);
      const b = $('#upIpa'); b.disabled = true; b.textContent = tr('Uploading…');
      try {
        const r = await fetch('/api/admin/app-files/ios', { method: 'POST', body: fd, headers: { Authorization: 'Bearer ' + S.access } });
        const j = await r.json().catch(() => ({}));
        if (!r.ok) throw new Error(j.message || (r.status === 413 ? 'File too large for the internet route – upload from the server PC.' : 'Upload failed (' + r.status + ')'));
        toast(`${tr('iPhone app uploaded')}: ${j.version} (${j.build})`, 'ok'); draw();
      } catch (e) { fail(e); b.disabled = false; b.textContent = tr('Upload iPhone app'); }
    };
    $('#saveIp').onclick = async () => {
      try { await api('/api/admin/app-files/iphone', { method: 'POST', body: { link: $('#ipLink').value, note: $('#ipNote').value } }); toast('Saved', 'ok'); }
      catch (e) { fail(e); }
    };
  };
  draw();
}

// ---------- register pages ----------
ROUTES.reimbursements = (el, id, q) => pageTopUps(el, id, q, 'Reimbursement');
NAV.splice(NAV.findIndex((n) => n.id === 'topups') + 1, 0, { id: 'reimbursements', label: 'Fuel reimbursements' });
ICON.reimbursements = '<path d="M4 3h12l4 4v14H4z"/><path d="M8 12h8M8 16h5M12 6v3"/>';
ROUTES.allowance = pageAllowance;
ROUTES.agreements = pageAgreements;
NAV.splice(NAV.findIndex((n) => n.id === 'findings'), 0, { id: 'allowance', label: 'Vehicle allowance' });
NAV.splice(NAV.findIndex((n) => n.id === 'cars'), 0, { id: 'agreements', label: 'Agreements', roles: SETUP, inNexus: true });
ICON.allowance = '<circle cx="12" cy="12" r="9"/><path d="M14.5 9.5c-.5-1-1.5-1.5-2.5-1.5-1.5 0-2.5.8-2.5 2s1 1.7 2.5 2 2.5.8 2.5 2-1 2-2.5 2c-1 0-2-.5-2.5-1.5M12 6.5v1.5M12 16v1.5"/>';
ICON.agreements = '<path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z"/><path d="M14 3v5h5M9 13h6M9 17h3"/>';
