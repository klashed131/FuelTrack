/* FuelTrack dashboard — plain JavaScript, no build step. Served by the FuelTrack server from wwwroot. */
'use strict';

// =====================================================================
// Core: state, API, formatting, UI helpers
// =====================================================================
const S = {
  access: localStorage.getItem('ft_access'),
  refresh: localStorage.getItem('ft_refresh'),
  me: JSON.parse(localStorage.getItem('ft_me') || 'null'),
  people: null,          // cached employee list for filters
  brand: { organizationName: 'Tarahum Charity Foundation', hasLogo: false, copyright: '© ' + new Date().getFullYear() + ' Faraz Moula. All rights reserved.' },
};
const DEVELOPER = 'Faraz Moula';
const TZ = 'Asia/Dubai';
const app = document.getElementById('app');

const esc = (v) => String(v ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const $ = (sel, el = document) => el.querySelector(sel);
const $$ = (sel, el = document) => [...el.querySelectorAll(sel)];

function saveAuth(tokens) {
  S.access = tokens.accessToken; S.refresh = tokens.refreshToken;
  localStorage.setItem('ft_access', S.access); localStorage.setItem('ft_refresh', S.refresh);
}
function logout() {
  S.access = S.refresh = S.me = null; S.people = null;
  ['ft_access', 'ft_refresh', 'ft_me'].forEach((k) => localStorage.removeItem(k));
  location.hash = '#/login';
  route();
}

async function tryRefresh() {
  try {
    const r = await fetch('/api/auth/refresh', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ refreshToken: S.refresh }) });
    if (!r.ok) return false;
    saveAuth(await r.json());
    return true;
  } catch { return false; }
}

async function api(path, { method = 'GET', body, raw = false, form } = {}) {
  const send = () => {
    const opt = { method, headers: {} };
    if (S.access) opt.headers.Authorization = 'Bearer ' + S.access;
    if (form) opt.body = form;
    else if (body !== undefined) { opt.headers['Content-Type'] = 'application/json'; opt.body = JSON.stringify(body); }
    return fetch(path, opt);
  };
  let r = await send();
  if (r.status === 401 && S.refresh && !path.startsWith('/api/auth/login')) {
    if (await tryRefresh()) r = await send();
  }
  if (r.status === 401 && !path.startsWith('/api/auth/login')) { logout(); throw new Error('Your session expired. Please log in again.'); }
  if (!r.ok) {
    let msg = r.status === 403 ? 'You do not have permission for this.' : `Something went wrong (error ${r.status}).`;
    try {
      const j = await r.json();
      if (j.message) msg = j.message;
      else if (j.errors) msg = Object.values(j.errors).flat().join(' ');
      else if (j.title) msg = j.title;
    } catch { /* not JSON */ }
    const e = new Error(msg); e.status = r.status; throw e;
  }
  if (raw) return r;
  if (r.status === 204) return null;
  const ct = r.headers.get('content-type') || '';
  return ct.includes('json') ? r.json() : r.text();
}

// ----- dates (server stores UTC without "Z") -----
const toDate = (s) => (s ? new Date(/[zZ]|[+-]\d\d:\d\d$/.test(s) ? s : s + 'Z') : null);
const fmtDate = (s) => { const d = toDate(s); return d ? d.toLocaleDateString('en-GB', { timeZone: TZ, day: '2-digit', month: 'short', year: 'numeric' }) : '—'; };
const fmtDT = (s) => { const d = toDate(s); return d ? d.toLocaleString('en-GB', { timeZone: TZ, day: '2-digit', month: 'short', hour: '2-digit', minute: '2-digit', hour12: false }) : '—'; };
const fmtTime = (s) => { const d = toDate(s); return d ? d.toLocaleTimeString('en-GB', { timeZone: TZ, hour: '2-digit', minute: '2-digit', hour12: false }) : '—'; };
function thisMonth() {
  const p = new Intl.DateTimeFormat('en-CA', { timeZone: TZ, year: 'numeric', month: '2-digit' }).formatToParts(new Date());
  return `${p.find((x) => x.type === 'year').value}-${p.find((x) => x.type === 'month').value}`;
}
/** UAE month → UTC range as "yyyy-MM-ddTHH:mm:ss" (no Z, so the server compares with stored UTC values directly). */
function monthRange(ym) {
  const [y, m] = ym.split('-').map(Number);
  const from = new Date(Date.UTC(y, m - 1, 1) - 4 * 3600e3);
  const to = new Date(Date.UTC(y, m, 1) - 4 * 3600e3);
  const iso = (d) => d.toISOString().slice(0, 19);
  return { from: iso(from), to: iso(to) };
}
const monthLabel = (ym) => { const [y, m] = ym.split('-').map(Number); return new Date(Date.UTC(y, m - 1, 15)).toLocaleDateString('en-GB', { month: 'long', year: 'numeric', timeZone: 'UTC' }); };

// ----- numbers -----
const n0 = (v) => (v == null ? '—' : Number(v).toLocaleString('en-US', { maximumFractionDigits: 0 }));
const n1 = (v) => (v == null ? '—' : Number(v).toLocaleString('en-US', { minimumFractionDigits: 1, maximumFractionDigits: 1 }));
const aed = (v) => (v == null ? '—' : Number(v).toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 }));
const pct = (v) => (v == null ? '—' : `<span class="${v > 0 ? 'pos' : 'neg'}">${v > 0 ? '+' : ''}${Number(v).toFixed(0)}%</span>`);

// ----- labels -----
const GRADES = { EPlus91: 'E-Plus 91', Special95: 'Special 95', Super98: 'Super 98', Diesel: 'Diesel' };
const ROLES = ['Employee', 'Manager', 'ProcurementManager', 'Procurement', 'Finance', 'Admin'];
const ROLE_LABEL = { Employee: 'Staff', Manager: 'Direct manager', ProcurementManager: 'Procurement manager', Procurement: 'Procurement (processes top-ups)', Finance: 'Finance (view)', Admin: 'Admin' };
const FLAG_NAMES = {
  OdometerGpsMismatch: 'Odometer ≠ GPS', OdometerWentBackwards: 'Odometer went backwards', GpsGap: 'GPS gap', MockLocation: 'Fake GPS',
  OutsideWorkHours: 'After hours', WeekendTrip: 'Weekend trip', TripAutoEnded: 'Auto-ended', OdometerEdited: 'Odometer corrected',
  RouteDetour: 'Detour', LowOcrConfidence: 'Unclear photo', DuplicateReceipt: 'Duplicate receipt', OverTankCapacity: 'More than tank',
  FuelGradeMismatch: 'Wrong fuel grade', PriceMismatch: 'Price mismatch', NoTripsAroundFill: 'No trips around fill',
  ReceiptEdited: 'Receipt corrected', ReceiptMathMismatch: 'Totals don’t add up', FrequentOdometerEdits: 'Frequent corrections',
  ConsumptionAboveNormal: 'High consumption', SpendAboveExpected: 'Spend above expected', EarlyTopUpRequest: 'Early top-up', FuelPriceMissing: 'Price missing',
};
const sevChip = (s) => `<span class="chip ${s === 'Critical' ? 'bad' : s === 'Warning' ? 'warn' : 'info'}">${esc(s)}</span>`;
function statusChip(s) {
  const map = {
    'Needs attention': 'bad', 'Review recommended': 'warn', 'All clear': 'ok', 'No activity': 'info',
    Ok: 'ok', Flagged: 'warn', Reviewed: 'brand', Pending: 'info',
    Submitted: 'info', Verified: 'ok', Rejected: 'bad',
    PendingApproval: 'warn', PendingJustification: 'warn', InfoRequested: 'info', Approved: 'brand', ManagerApproved: 'warn', ToppedUp: 'ok',
    Completed: 'ok', AutoEnded: 'warn', Active: 'brand', Cancelled: 'info',
    Open: 'warn', Resolved: 'ok', Dismissed: 'info',
  };
  const label = { PendingApproval: 'With direct manager', ManagerApproved: 'With procurement manager', Approved: 'Ready to process', ToppedUp: 'Processed', PendingJustification: 'Explanation needed', InfoRequested: 'More info requested', AutoEnded: 'Auto-ended' }[s] || s;
  return `<span class="chip ${map[s] || 'info'}">${esc(label)}</span>`;
}

// ----- UI helpers -----
function toast(msg, kind = '') {
  const el = document.createElement('div');
  el.className = 'toast ' + kind; el.textContent = msg;
  $('#toasts').appendChild(el);
  setTimeout(() => el.remove(), kind === 'error' ? 6000 : 3500);
}
const fail = (e) => toast(e.message || String(e), 'error');

/** Opens a modal. actions: [{ label, cls, onClick: async (modalEl, close) => {} }] */
function modal(title, bodyHtml, actions = [], { wide = false } = {}) {
  const back = document.createElement('div');
  back.className = 'modal-back';
  back.innerHTML = `<div class="modal ${wide ? 'wide' : ''}"><header><h2>${esc(title)}</h2><button class="ghost" data-x>✕</button></header>
    <div class="body">${bodyHtml}</div>${actions.length ? '<footer></footer>' : ''}</div>`;
  const close = () => back.remove();
  back.addEventListener('mousedown', (e) => { if (e.target === back) close(); });
  $('[data-x]', back).onclick = close;
  const foot = $('footer', back);
  actions.forEach((a) => {
    const b = document.createElement('button');
    b.className = a.cls || ''; b.textContent = a.label;
    b.onclick = async () => {
      if (!a.onClick) return close();
      b.disabled = true;
      try { await a.onClick(back, close); } catch (e) { fail(e); } finally { b.disabled = false; }
    };
    foot.appendChild(b);
  });
  document.body.appendChild(back);
  return back;
}

/** Reads all [name] inputs inside el. data-type="number" | "bool" | "nullable". */
function readForm(el) {
  const o = {};
  $$('[name]', el).forEach((i) => {
    const t = i.dataset.type;
    if (i.type === 'checkbox') o[i.name] = i.checked;
    else if (t === 'number') o[i.name] = i.value === '' ? null : Number(i.value);
    else if (t === 'nullable') o[i.name] = i.value === '' ? null : i.value;
    else o[i.name] = i.value.trim();
  });
  return o;
}
const field = (label, input, cls = '') => `<label class="field ${cls}"><span>${esc(label)}</span>${input}</label>`;
const opt = (value, label, sel) => `<option value="${esc(value)}" ${String(sel) === String(value) ? 'selected' : ''}>${esc(label)}</option>`;

/** Loads protected photos (needs the login token, so a plain <img src> can't be used). */
function loadPhotos(root = document) {
  $$('img[data-src]', root).forEach(async (img) => {
    const src = img.dataset.src; img.removeAttribute('data-src');
    try {
      const r = await api(src, { raw: true });
      img.src = URL.createObjectURL(await r.blob());
    } catch { img.alt = 'No photo yet'; img.title = 'Photo not uploaded yet'; }
  });
}

async function download(path, filename) {
  try {
    const r = await api(path, { raw: true });
    const url = URL.createObjectURL(await r.blob());
    const a = document.createElement('a'); a.href = url; a.download = filename; a.click();
    setTimeout(() => URL.revokeObjectURL(url), 2000);
  } catch (e) { fail(e); }
}

const isRole = (...roles) => S.me && roles.includes(S.me.role);
const OFFICE = ['Manager', 'Finance', 'Admin', 'Procurement', 'ProcurementManager'];
const canApprove = () => isRole('Manager', 'Finance', 'Admin');           // review trips & bills
const isOffice = () => isRole(...OFFICE);                                 // sees other people's data
const isFinance = () => isRole('Finance', 'Admin', 'Procurement', 'ProcurementManager'); // full staff list & setup

/** Employees for filter dropdowns: full list for Finance/Admin, team from overview for Managers. */
async function getPeople() {
  if (S.people) return S.people;
  try {
    if (isFinance()) {
      S.people = (await api('/api/admin/employees')).map((e) => ({ id: e.id, name: e.fullName, isDriver: e.isDriver, role: e.role }));
    } else {
      const o = await api('/api/reports/overview');
      S.people = o.rows.map((r) => ({ id: r.employeeId, name: r.name, isDriver: true }));
    }
  } catch { S.people = []; }
  S.people.sort((a, b) => a.name.localeCompare(b.name));
  return S.people;
}

// =====================================================================
// Icons
// =====================================================================
const ICON = {
  overview: '<path d="M3 3h7v9H3zM14 3h7v5h-7zM14 12h7v9h-7zM3 16h7v5H3z"/>',
  me: '<circle cx="12" cy="8" r="4"/><path d="M4 21a8 8 0 0 1 16 0"/>',
  upload: '<path d="M12 16V4M7 9l5-5 5 5M4 20h16"/>',
  doc: '<path d="M14 3H6v18h12V7zM14 3v4h4M9 13h6M9 17h6"/>',
  trips: '<path d="M5 17h14M6 17l1.5-6h9L18 17M7 17v2M17 17v2M8.5 11 10 7h4l1.5 4"/><circle cx="8" cy="14.5" r=".5"/><circle cx="16" cy="14.5" r=".5"/>',
  bills: '<path d="M6 3h12v18l-3-2-3 2-3-2-3 2zM9 8h6M9 12h6"/>',
  topups: '<rect x="3" y="6" width="18" height="12" rx="2"/><path d="M3 10h18M7 15h3"/>',
  findings: '<path d="M12 3 2 20h20zM12 10v4M12 17h.01"/>',
  employees: '<circle cx="9" cy="8" r="3.5"/><path d="M2.5 20a6.5 6.5 0 0 1 13 0M16 4.5a3.5 3.5 0 0 1 0 7M18 14a5.5 5.5 0 0 1 3.5 6"/>',
  cars: '<path d="M4 16V11l2-5h12l2 5v5zM4 16v3M20 16v3M7 13h.01M17 13h.01"/>',
  cards: '<rect x="2" y="5" width="20" height="14" rx="2"/><path d="M2 10h20"/>',
  prices: '<path d="M7 20V5a1 1 0 0 1 1-1h6a1 1 0 0 1 1 1v15M5 20h12M9 9h4M15 10l3 3v4a1.5 1.5 0 0 0 3 0V9l-3-3"/>',
  settings: '<circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.8-.3 1.7 1.7 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-1.1-1.5 1.7 1.7 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.8 1.7 1.7 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.5-1.1 1.7 1.7 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.8.3H9a1.7 1.7 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 1 1.5 1.7 1.7 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.8V9a1.7 1.7 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1z"/>',
  bell: '<path d="M6 8a6 6 0 1 1 12 0c0 7 3 9 3 9H3s3-2 3-9M10.3 21a1.9 1.9 0 0 0 3.4 0"/>',
};
const icon = (k) => `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">${ICON[k] || ''}</svg>`;

const SETUP = ['Finance', 'Admin', 'Procurement', 'ProcurementManager'];
const NAV = [
  { id: 'me', label: 'My dashboard' },
  { id: 'overview', label: 'Overview', roles: OFFICE },
  { id: 'trips', label: 'Trips' },
  { id: 'bills', label: 'Fuel bills' },
  { id: 'topups', label: 'Top-up requests' },
  { id: 'findings', label: 'Findings' },
  { section: 'Setup', roles: SETUP },
  { id: 'employees', label: 'Employees', roles: SETUP },
  { id: 'cars', label: 'Cars', roles: SETUP },
  { id: 'cards', label: 'Fuel cards', roles: SETUP },
  { id: 'prices', label: 'Fuel prices', roles: SETUP },
  { id: 'settings', label: 'Settings', roles: ['Finance', 'Admin'] },
];

// =====================================================================
// Router
// =====================================================================
const ROUTES = {
  me: pageMe, overview: pageOverview, driver: pageDriver, trips: pageTrips, trip: pageTrip, bills: pageBills, topups: pageTopUps,
  findings: pageFindings, employees: pageEmployees, cars: pageCars, cards: pageCards, prices: pagePrices, settings: pageSettings,
};

function parseHash() {
  const raw = location.hash.replace(/^#\/?/, '');
  const [path, qs] = raw.split('?');
  const parts = path.split('/').filter(Boolean);
  return { page: parts[0] || '', id: parts[1], q: new URLSearchParams(qs || '') };
}

async function route() {
  if (!S.access || !S.me) return renderLogin();
  const { page, id, q } = parseHash();
  const home = isOffice() ? 'overview' : 'me';
  const fn = ROUTES[page];
  const allowed = NAV.find((n) => n.id === page);
  if (!fn || (allowed && allowed.roles && !isRole(...allowed.roles))) { location.hash = '#/' + home; return; }
  renderShell(page === 'driver' ? 'overview' : page === 'trip' ? 'trips' : page);
  const content = $('#content');
  content.innerHTML = '<div class="loading"><span class="spin"></span> Loading…</div>';
  try { await fn(content, id, q); } catch (e) { content.innerHTML = `<div class="notice warn">${esc(e.message)}</div>`; }
}
window.addEventListener('hashchange', route);

// =====================================================================
// Login & shell
// =====================================================================
/** Organisation logo: the uploaded one (Settings → Branding) or the built-in Tarahum logo. */
function brandLogo(cls = 'org-logo', dark = false) {
  const src = S.brand.hasLogo ? `/api/branding/logo?v=${S.brand.v || 1}` : dark ? 'img/logo-white.png' : 'img/logo.png';
  return `<img class="${cls}${S.brand.hasLogo && dark ? ' on-dark' : ''}" src="${src}" alt="${esc(S.brand.organizationName)}">`;
}
async function loadBranding() {
  try { const b = await (await fetch('/api/branding')).json(); S.brand = { ...S.brand, ...b, v: Date.now() }; } catch { /* keep defaults */ }
  document.title = 'FuelTrack · ' + S.brand.organizationName;
}

function renderLogin() {
  app.innerHTML = `<div class="login2">
    <section class="login-hero">
      ${brandLogo('hero-logo', true)}
      <div class="hero-text">
        <div class="eyebrow">FuelTrack</div>
        <h1>Fuel cards &amp; work trips,<br>clear and accountable.</h1>
        <p>Odometer scans, GPS routes, fuel bills and top-up approvals for every driver, in one place.</p>
        <ul class="hero-points">
          <li><span>${icon('trips')}</span>Every trip measured by odometer and GPS</li>
          <li><span>${icon('cards')}</span>Card balance and usage after every top-up</li>
          <li><span>${icon('topups')}</span>Top-ups approved step by step, with documents</li>
        </ul>
      </div>
      <div class="hero-foot">${esc(S.brand.copyright)} · Developed by ${DEVELOPER}</div>
    </section>
    <section class="login-panel"><div class="login-box">
      ${brandLogo('login-logo')}
      <h2>Sign in</h2><p class="muted">Use your employee number and password.</p>
      <form id="lf">
        ${field('Employee number', '<input name="employeeNo" autocomplete="username" required autofocus placeholder="e.g. 1024">')}
        ${field('Password', '<input name="password" type="password" autocomplete="current-password" required placeholder="••••••••">')}
        <button class="primary big">Sign in</button>
        <div id="lerr" class="small" style="color:var(--bad)"></div>
      </form>
      <div class="rights">${esc(S.brand.organizationName)}</div>
    </div></section></div>`;
  $('#lf').onsubmit = async (e) => {
    e.preventDefault();
    const btn = $('button', e.target); btn.disabled = true; $('#lerr').textContent = '';
    try {
      const tokens = await api('/api/auth/login', { method: 'POST', body: readForm(e.target) });
      saveAuth(tokens);
      S.me = await api('/api/auth/me');
      localStorage.setItem('ft_me', JSON.stringify(S.me));
      if (S.me.mustChangePassword) changePassword(true);
      if (!location.hash || location.hash === '#/login') location.hash = isOffice() ? '#/overview' : '#/me';
      route();
    } catch (err) { $('#lerr').textContent = err.message; btn.disabled = false; }
  };
}

function changePassword(forced = false) {
  modal(forced ? 'Please set your own password' : 'Change password', `
    ${forced ? '<p class="notice">For security, choose a new password before continuing.</p>' : ''}
    <div class="form" style="margin-top:12px">
      ${field('Current password', '<input name="currentPassword" type="password">', 'full')}
      ${field('New password (min 8 characters)', '<input name="newPassword" type="password">')}
      ${field('Repeat new password', '<input name="repeat" type="password">')}
    </div>`, [
    ...(forced ? [] : [{ label: 'Cancel' }]),
    { label: 'Save password', cls: 'primary', onClick: async (m, close) => {
      const f = readForm(m);
      if (f.newPassword !== f.repeat) throw new Error('The two new passwords do not match.');
      await api('/api/auth/change-password', { method: 'POST', body: { currentPassword: f.currentPassword, newPassword: f.newPassword } });
      S.me.mustChangePassword = false; localStorage.setItem('ft_me', JSON.stringify(S.me));
      toast('Password changed', 'ok'); close();
    } },
  ]);
}

function renderShell(active) {
  const nav = NAV.filter((n) => !n.roles || isRole(...n.roles)).map((n) => n.section
    ? `<div class="nav-section">${n.section}</div>`
    : `<a href="#/${n.id}" class="${n.id === active ? 'active' : ''}">${icon(n.id)}<span>${n.label}</span>${n.id === 'topups' ? '<span class="badge" id="tbadge" hidden></span>' : ''}</a>`).join('');
  const initials = (S.me.fullName || '?').split(' ').map((w) => w[0]).slice(0, 2).join('').toUpperCase();
  app.innerHTML = `<div class="shell">
    <aside class="side">
      <div class="side-org">${brandLogo('side-logo', true)}<div class="app-name"><span>FuelTrack</span>Fuel &amp; trip control</div></div>
      <nav class="nav">${nav}</nav>
      <div class="side-foot">Signed in as ${esc(ROLE_LABEL[S.me.role] || S.me.role)}<br><span class="rights-side">${esc(S.brand.copyright)}</span></div>
    </aside>
    <div class="main">
      <div class="topbar">
        <div class="tb-title"><div class="tb-page">${esc((NAV.find((n) => n.id === active) || {}).label || 'FuelTrack')}</div>
          <div class="tb-date">${new Date().toLocaleDateString('en-GB', { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' })}</div></div>
        <div class="spacer"></div>
        <button class="ghost bell" id="bell" title="Notifications">${icon('bell').replace('<svg', '<svg width="20" height="20"')}<span class="dot" id="bdot" hidden></span></button>
        <div class="user"><div class="avatar">${esc(initials)}</div>
          <div><div style="font-weight:600">${esc(S.me.fullName)}</div><div class="small muted">${esc(S.me.employeeNo)}</div></div></div>
        <button class="sm" id="pw">Password</button><button class="sm" id="out">Sign out</button>
      </div>
      <div class="print-only print-head">${brandLogo('print-logo')}<b>${esc(S.brand.organizationName)}</b> · FuelTrack report</div>
      <div class="content" id="content"></div>
      <footer class="app-foot">${esc(S.brand.copyright)} · FuelTrack, developed by ${DEVELOPER}</footer>
    </div></div>`;
  $('#out').onclick = logout;
  $('#pw').onclick = () => changePassword(false);
  $('#bell').onclick = toggleNotifications;
  refreshCounters();
}

async function refreshCounters() {
  try {
    const notes = await api('/api/notifications');
    const unread = notes.filter((n) => !n.isRead).length;
    const dot = $('#bdot'); if (dot) { dot.hidden = !unread; dot.textContent = unread; }
    const all = await api('/api/topups');
    const mine = all.filter((t) => t.canAct || (t.isMine && ['PendingJustification', 'InfoRequested'].includes(t.status))).length;
    const b = $('#tbadge'); if (b) { b.hidden = !mine; b.textContent = mine; }
  } catch { /* ignore */ }
}

async function toggleNotifications() {
  const existing = $('.dropdown'); if (existing) return existing.remove();
  const box = document.createElement('div'); box.className = 'dropdown';
  box.innerHTML = '<div class="loading"><span class="spin"></span></div>';
  $('.main').appendChild(box);
  const notes = await api('/api/notifications').catch(() => []);
  box.innerHTML = notes.length ? notes.map((n) => `<div class="item ${n.isRead ? '' : 'unread'}" data-id="${n.id}" data-link="${esc(n.link || '')}">
      <div style="font-weight:600">${esc(n.title)}</div><div class="small muted">${esc(n.body)}</div><div class="small muted">${fmtDT(n.createdUtc)}</div></div>`).join('')
    : '<div class="empty">No notifications</div>';
  $$('.item', box).forEach((it) => it.onclick = async () => {
    await api(`/api/notifications/${it.dataset.id}/read`, { method: 'POST' }).catch(() => {});
    box.remove();
    const link = it.dataset.link;
    if (link.startsWith('/topups')) location.hash = '#/topups?open=' + (link.split('/')[2] || '');
    else if (link) location.hash = '#' + link;
    refreshCounters();
  });
  setTimeout(() => document.addEventListener('click', function off(e) { if (!box.contains(e.target) && e.target.closest('#bell') == null) { box.remove(); document.removeEventListener('click', off); } }), 0);
}

// =====================================================================
// Overview
// =====================================================================
async function pageOverview(el, _id, q) {
  const month = q.get('month') || thisMonth();
  const o = await api('/api/reports/overview?month=' + month);
  const t = o.totals;
  const variance = t.expectedCostAed > 0 ? ((t.receiptsAed - t.expectedCostAed) / t.expectedCostAed) * 100 : null;
  const cardStat = await api('/api/reports/cards').catch(() => []);
  el.innerHTML = `
    <div class="page-head"><div><h1>Overview</h1><div class="muted">${esc(o.period)} · all drivers you can see</div></div><div class="spacer"></div>
      <input type="month" id="m" value="${month}"></div>
    <div class="tiles">
      <div class="tile"><div class="label">Drivers</div><div class="value">${t.drivers}</div></div>
      <div class="tile"><div class="label">Trips</div><div class="value">${n0(t.trips)}</div><div class="sub">${n0(t.km)} km</div></div>
      <div class="tile"><div class="label">Fuel the trips need</div><div class="value">${aed(t.expectedCostAed)}</div><div class="sub">AED</div></div>
      <div class="tile"><div class="label">Fuel bills</div><div class="value">${aed(t.receiptsAed)}</div><div class="sub">AED · ${variance == null ? '—' : (variance > 0 ? '+' : '') + variance.toFixed(0) + '% vs trips'}</div></div>
      <div class="tile"><div class="label">Card top-ups</div><div class="value">${aed(t.topUpsAed)}</div><div class="sub">AED</div></div>
      <div class="tile ${t.needsAttention ? 'bad' : 'ok'}"><div class="label">Needs attention</div><div class="value">${t.needsAttention}</div><div class="sub">${t.reviewRecommended} to review</div></div>
    </div>
    <div class="card"><h2>Drivers</h2><div class="table-wrap"><table>
      <thead><tr><th>Driver</th><th>Department</th><th class="num">Trips</th><th class="num">Km</th><th class="num">Trips need (AED)</th><th class="num">Bills (AED)</th><th class="num">Difference</th><th class="num">Top-ups</th><th class="num">Findings</th><th>Status</th></tr></thead>
      <tbody>${o.rows.length ? o.rows.map((r) => `<tr class="click" data-id="${r.employeeId}">
        <td><b>${esc(r.name)}</b><div class="small muted">${esc(r.employeeNo)}</div></td><td>${esc(r.department || '—')}</td>
        <td class="num">${r.trips}</td><td class="num">${n1(r.km)}</td><td class="num">${aed(r.expectedCostAed)}</td><td class="num">${aed(r.receiptsAed)}</td>
        <td class="num">${pct(r.variancePct)}</td><td class="num">${aed(r.topUpsAed)}</td>
        <td class="num">${r.openCritical ? `<span class="chip bad">${r.openCritical}</span> ` : ''}${r.openWarnings ? `<span class="chip warn">${r.openWarnings}</span>` : r.openCritical ? '' : '—'}</td>
        <td>${statusChip(r.status)}</td></tr>`).join('')
        : `<tr><td colspan="10" class="empty">No drivers yet. Add employees (tick “Uses the app / drives for work”) under Setup → Employees${isRole('Admin') ? ', or create demo data under Settings' : ''}.</td></tr>`}</tbody></table></div></div>
    <div class="card"><h2>Fuel cards — balance &amp; usage</h2>${cardStat.length ? `<div class="table-wrap"><table>
      <thead><tr><th>Driver</th><th>Card</th><th class="num">Last top-up</th><th class="num">Used by trips since</th><th class="num">Fuel bills since</th><th class="num">Card balance</th><th class="num">This month used</th><th></th></tr></thead>
      <tbody>${cardStat.map((c) => `<tr class="click" data-id="${c.employeeId}">
        <td><b>${esc(c.employee)}</b><div class="small muted">${esc(c.employeeNo || '')}</div></td><td>${esc(c.provider)} ••${esc(c.cardLast4)}</td>
        <td class="num">${aed(c.lastTopUpAed)}<div class="small muted">${c.lastTopUpUtc ? fmtDate(c.lastTopUpUtc) : '—'}</div></td>
        <td class="num"><b>${aed(c.tripCostSinceTopUpAed)}</b><div class="small muted">${c.tripsSinceTopUp} trips · ${n0(c.kmSinceTopUp)} km</div></td>
        <td class="num">${aed(c.billsSinceTopUpAed)}</td>
        <td class="num"><b>${aed(c.balanceAed)}</b></td>
        <td class="num">${aed(c.monthCostAed)}<div class="small muted">${n0(c.monthKm)} km · ${n1(c.monthLitres)} L</div></td>
        <td>${c.lowBalance ? '<span class="chip bad">Low</span>' : '<span class="chip ok">OK</span>'}</td></tr>`).join('')}</tbody></table></div>`
      : '<div class="empty">No fuel cards assigned yet (Setup → Fuel cards).</div>'}</div>`;
  $('#m').onchange = (e) => (location.hash = '#/overview?month=' + e.target.value);
  $$('tr.click', el).forEach((tr) => tr.onclick = () => (location.hash = `#/driver/${tr.dataset.id}?month=${month}`));
}

// =====================================================================
// Driver report
// =====================================================================
async function pageDriver(el, id, q) {
  const month = q.get('month') || thisMonth();
  const { from, to } = monthRange(month);
  const [rep, flags, trips, bills] = await Promise.all([
    api(`/api/reports/driver/${id}?month=${month}`),
    api(`/api/flags?employeeId=${id}`),
    api(`/api/trips?employeeId=${id}&from=${from}&to=${to}&pageSize=200`),
    api(`/api/receipts?employeeId=${id}&from=${from}&to=${to}`),
  ]);
  const s = rep.stats;
  const variance = s.expectedCostAed > 0 ? ((s.receiptsAed - s.expectedCostAed) / s.expectedCostAed) * 100 : null;
  el.innerHTML = `
    <div class="crumb no-print"><a href="#/overview?month=${month}">Overview</a> › Driver report</div>
    <div class="page-head"><div><h1>${esc(s.employeeName)}</h1><div class="muted">${esc(s.periodLabel)}</div></div>${statusChip(rep.status)}
      <div class="spacer"></div><input type="month" id="m" value="${month}" class="no-print"><button id="print" class="no-print">Print / Save as PDF</button></div>
    <div class="tiles">
      <div class="tile"><div class="label">Trips</div><div class="value">${s.trips}</div><div class="sub">${n1(s.km)} km</div></div>
      <div class="tile"><div class="label">Trips need</div><div class="value">${n1(s.expectedLitres)} L</div><div class="sub">${aed(s.expectedCostAed)} AED</div></div>
      <div class="tile"><div class="label">Fuel bills</div><div class="value">${n1(s.receiptLitres)} L</div><div class="sub">${aed(s.receiptsAed)} AED · ${s.receipts} bills</div></div>
      <div class="tile ${variance > 15 ? 'bad' : 'ok'}"><div class="label">Difference</div><div class="value">${variance == null ? '—' : (variance > 0 ? '+' : '') + variance.toFixed(0) + '%'}</div><div class="sub">bills vs trips</div></div>
      <div class="tile"><div class="label">Top-ups</div><div class="value">${aed(s.topUpsAed)}</div><div class="sub">AED</div></div>
      <div class="tile"><div class="label">Car consumption</div><div class="value">${s.carLearnedLPer100 ? n1(s.carLearnedLPer100) : n1(s.carRatedLPer100)}</div><div class="sub">L/100 km ${s.carLearnedLPer100 ? '(learned)' : '(rated × city)'}</div></div>
    </div>
    <div class="grid side-r" style="margin-top:16px">
      <div class="card"><h2>Summary</h2><div class="pre">${esc(rep.text)}</div></div>
      <div class="card"><h2>Open findings (${flags.length})</h2>${flagList(flags)}</div>
    </div>
    <div class="card"><h2>Trips (${trips.items.length})</h2>${tripsTable(trips.items, false)}</div>
    <div class="card"><h2>Fuel bills (${bills.length})</h2>${billsTable(bills, false)}</div>`;
  $('#m').onchange = (e) => (location.hash = `#/driver/${id}?month=${e.target.value}`);
  $('#print').onclick = () => window.print();
  wireTrips(el); wireBills(el, () => pageDriver(el, id, q));
}

function flagList(flags, { resolvable = false } = {}) {
  if (!flags.every((f) => f.severity === 'Info')) flags = flags.filter((f) => f.severity !== 'Info'); // hide minor notes next to real findings
  if (!flags.length) return '<div class="muted">Nothing needs checking ✅</div>';
  return `<div class="flag-list">${flags.map((f) => `<div class="flag ${f.severity}">
    <div>${sevChip(f.severity)}</div>
    <div class="msg"><b>${esc(FLAG_NAMES[f.code] || f.code)}</b><div class="small">${esc(f.message)}</div>
      <div class="small muted">${f.employee ? esc(f.employee) + ' · ' : ''}${fmtDT(f.createdUtc)}
      ${f.tripId ? ` · <a href="#/trip/${f.tripId}">open trip</a>` : ''}${f.receiptId ? ` · <a href="#/bills?open=${f.receiptId}">open bill</a>` : ''}</div></div>
    ${resolvable && f.status === 'Open' ? `<div class="no-print"><button class="sm" data-resolve="${f.id}">Resolve</button></div>` : ''}
  </div>`).join('')}</div>`;
}

// =====================================================================
// Trips
// =====================================================================
function tripsTable(items, showDriver = true) {
  if (!items.length) return '<div class="empty">No trips in this period.</div>';
  return `<div class="table-wrap"><table><thead><tr><th>Date</th>${showDriver ? '<th>Driver</th>' : ''}<th>Car</th><th>Purpose / destination</th>
    <th class="num">Km</th><th>Source</th><th class="num">Litres</th><th class="num">Cost (AED)</th><th class="num">Top speed</th><th>Findings</th><th>Status</th></tr></thead><tbody>
    ${items.map((t) => `<tr class="click" data-trip="${t.id}">
      <td class="nowrap">${fmtDate(t.startUtc)}<div class="small muted">${fmtTime(t.startUtc)}–${fmtTime(t.endUtc)}</div></td>
      ${showDriver ? `<td>${esc(t.employee)}</td>` : ''}<td class="nowrap">${esc(t.plate)}</td>
      <td>${esc(t.purpose || '—')}<div class="small muted">${esc(t.clientOrProject || t.endPlace || '')}</div></td>
      <td class="num">${n1(t.finalDistanceKm)}</td><td class="small muted">${t.distanceSource === 'Odometer' ? 'Odometer' : t.distanceSource === 'Gps' ? 'GPS' : '—'}</td>
      <td class="num">${n1(t.estimatedLitres)}</td><td class="num">${aed(t.estimatedCostAed)}</td>
      <td class="num nowrap">${t.maxSpeedKmh == null ? '—' : `${n0(t.maxSpeedKmh)} km/h${t.overSpeedMinutes > 0 ? ' <span class="chip bad">fast</span>' : ''}`}</td>
      <td>${t.openFlags ? `<span class="chip warn">${t.openFlags}</span>` : '—'}</td><td>${statusChip(t.reviewStatus)}</td></tr>`).join('')}
  </tbody></table></div>`;
}
const wireTrips = (el) => $$('tr[data-trip]', el).forEach((tr) => tr.onclick = () => (location.hash = '#/trip/' + tr.dataset.trip));

async function pageTrips(el, _id, q) {
  const month = q.get('month') || thisMonth();
  const emp = q.get('emp') || '';
  const review = q.get('review') || '';
  const people = isOffice() ? await getPeople() : [];
  const { from, to } = monthRange(month);
  const data = await api(`/api/trips?from=${from}&to=${to}&pageSize=200${emp ? '&employeeId=' + emp : ''}${review ? '&review=' + review : ''}`);
  el.innerHTML = `
    <div class="page-head"><div><h1>Trips</h1><div class="muted">${monthLabel(month)} · ${data.total} trip${data.total === 1 ? '' : 's'}${data.total > data.items.length ? ` (showing ${data.items.length})` : ''}</div></div>
      <div class="spacer"></div><button id="exp">Export to Excel (CSV)</button></div>
    <div class="filters">
      <input type="month" id="m" value="${month}">
      ${isOffice() ? `<select id="emp"><option value="">All drivers</option>${people.filter((p) => p.isDriver).map((p) => opt(p.id, p.name, emp)).join('')}</select>` : ''}
      <select id="rev"><option value="">Any status</option>${['Flagged', 'Ok', 'Reviewed', 'Pending'].map((s) => opt(s, s === 'Flagged' ? 'Flagged (needs review)' : s, review)).join('')}</select>
    </div>
    <div class="card">${tripsTable(data.items)}</div>`;
  const go = () => (location.hash = `#/trips?month=${$('#m').value}&emp=${$('#emp')?.value || ''}&review=${$('#rev').value}`);
  $('#m').onchange = go; $('#rev').onchange = go; if ($('#emp')) $('#emp').onchange = go;
  $('#exp').onclick = () => download(`/api/reports/export/trips?from=${from}&to=${to}`, `trips-${month}.csv`);
  wireTrips(el);
}

async function pageTrip(el, id) {
  const d = await api('/api/trips/' + id);
  const t = d.trip;
  const diff = t.gpsDistanceKm && t.odometerDistanceKm ? ((t.odometerDistanceKm - t.gpsDistanceKm) / Math.max(t.gpsDistanceKm, t.odometerDistanceKm)) * 100 : null;
  el.innerHTML = `
    <div class="crumb"><a href="#/trips">Trips</a> › Trip details</div>
    <div class="page-head"><div><h1>${esc(t.employee)} · ${esc(t.vehicle.plateNumber)}</h1>
      <div class="muted">${fmtDate(t.startUtc)}, ${fmtTime(t.startUtc)}–${fmtTime(t.endUtc)} · ${esc(t.purpose || 'No purpose given')}${t.clientOrProject ? ' · ' + esc(t.clientOrProject) : ''}</div></div>
      ${statusChip(t.status)} ${statusChip(t.reviewStatus)}<div class="spacer"></div>
      ${canApprove() && t.reviewStatus !== 'Reviewed' ? '<button id="query" class="danger">Query driver</button><button id="accept" class="success">Mark as reviewed</button>' : ''}</div>
    <div class="tiles">
      <div class="tile"><div class="label">Distance used</div><div class="value">${n1(t.finalDistanceKm)} km</div><div class="sub">from ${t.distanceSource === 'Odometer' ? 'odometer' : t.distanceSource === 'Gps' ? 'GPS' : '—'}</div></div>
      <div class="tile"><div class="label">Odometer</div><div class="value">${n1(t.odometerDistanceKm)} km</div><div class="sub">${n0(t.startOdometerKm)} → ${n0(t.endOdometerKm)}</div></div>
      <div class="tile ${Math.abs(diff ?? 0) > 15 ? 'warn' : ''}"><div class="label">GPS track</div><div class="value">${n1(t.gpsDistanceKm)} km</div><div class="sub">${diff == null ? '' : (diff > 0 ? '+' : '') + diff.toFixed(0) + '% odometer vs GPS'}</div></div>
      <div class="tile"><div class="label">Fuel</div><div class="value">${n1(t.estimatedLitres)} L</div><div class="sub">at ${n1(t.lPer100KmUsed)} L/100 km</div></div>
      <div class="tile"><div class="label">Cost</div><div class="value">${aed(t.estimatedCostAed)}</div><div class="sub">AED · ${t.fuelPriceAed ? Number(t.fuelPriceAed).toFixed(2) : '—'} AED/L ${esc(GRADES[t.vehicle.fuelGrade] || '')}</div></div>
      <div class="tile ${t.overSpeedMinutes > 0 ? 'warn' : ''}"><div class="label">Speed</div><div class="value">${t.maxSpeedKmh == null ? '—' : n0(t.maxSpeedKmh) + ' km/h'}</div><div class="sub">top · average ${t.avgSpeedKmh == null ? '—' : n0(t.avgSpeedKmh) + ' km/h'}${t.overSpeedMinutes > 0 ? ` · <b>${n1(t.overSpeedMinutes)} min above the limit</b>` : ''}</div></div>
      <div class="tile ${t.gpsGapMinutes >= 3 ? 'warn' : ''}"><div class="label">GPS gaps</div><div class="value">${n0(t.gpsGapMinutes)} min</div><div class="sub">${t.idleAlertsCount} idle alerts</div></div>
    </div>
    <div class="grid side-r" style="margin-top:16px">
      <div class="card"><h2>Route</h2><div id="map"></div>
        <div class="small muted" style="margin-top:8px">🟢 ${esc(t.startPlace || 'Start')} → ${t.stops.map((s) => '📍 ' + esc(s.placeName || 'Stop')).join(' → ')} → 🔴 ${esc(t.endPlace || 'End')}</div></div>
      <div class="card"><h2>Findings</h2>${flagList(d.flags)}
        ${t.reviewNote ? `<div class="notice" style="margin-top:12px"><b>Review note:</b> ${esc(t.reviewNote)}</div>` : ''}</div>
    </div>
    <div class="card"><h2>Odometer photos</h2>${d.readings.length ? `<div class="readings">${d.readings.map((r) => `<div class="reading">
      ${r.photo ? `<img class="photo" data-src="${esc(r.photo)}" alt="Odometer photo">` : '<div class="photo empty">No photo uploaded</div>'}
      <div style="margin-top:8px"><b>${r.kind === 'TripStart' ? 'Start' : r.kind === 'TripEnd' ? 'End' : esc(r.kind)}</b> · ${fmtDT(r.capturedUtc)}</div>
      <dl class="kv small" style="margin:8px 0 0">
        <dt>Read by OCR</dt><dd>${n0(r.ocrValueKm)} km <span class="chip ${r.ocrConfidence === 'High' ? 'ok' : r.ocrConfidence === 'Medium' ? 'warn' : 'bad'}">${esc(r.ocrConfidence)}</span></dd>
        <dt>Confirmed</dt><dd>${n0(r.confirmedValueKm)} km ${r.wasEdited ? '<span class="chip warn">corrected by hand</span>' : ''}</dd>
        ${r.expectedValueKm ? `<dt>Expected</dt><dd>≈ ${n0(r.expectedValueKm)} km</dd>` : ''}
      </dl></div>`).join('')}</div>` : '<div class="muted">No odometer photos for this trip.</div>'}</div>`;
  loadPhotos(el);
  drawMap(d.track, t);
  const review = (accept) => modal(accept ? 'Mark trip as reviewed' : 'Query this trip', `
      <p class="muted">${accept ? 'This closes the open findings on this trip and locks it.' : 'The trip stays flagged. Your note is saved with the trip.'}</p>
      ${field('Note', `<textarea name="note" placeholder="${accept ? 'Optional note' : 'What should the driver explain?'}"></textarea>`)}`,
    [{ label: 'Cancel' }, { label: accept ? 'Mark as reviewed' : 'Save query', cls: accept ? 'success' : 'primary', onClick: async (m, close) => {
      await api(`/api/trips/${id}/review`, { method: 'POST', body: { note: readForm(m).note || null, accept } });
      close(); toast('Saved', 'ok'); route();
    } }]);
  if ($('#accept')) { $('#accept').onclick = () => review(true); $('#query').onclick = () => review(false); }
}

function drawMap(track, t) {
  const box = $('#map');
  if (typeof L === 'undefined') { box.innerHTML = '<div class="empty">Map unavailable (no internet connection for map tiles).</div>'; return; }
  const map = L.map(box, { scrollWheelZoom: false });
  L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', { maxZoom: 19, attribution: '© OpenStreetMap contributors' }).addTo(map);
  const pts = track.map((p) => [p.lat, p.lng]);
  const dot = (color) => ({ radius: 8, color: '#fff', weight: 2, fillColor: color, fillOpacity: 1 });
  if (pts.length > 1) {
    const line = L.polyline(pts, { color: '#2563eb', weight: 4, opacity: 0.85 }).addTo(map);
    map.fitBounds(line.getBounds(), { padding: [30, 30] });
  } else {
    map.setView([t.startLat || 25.2, t.startLng || 55.27], 12);
  }
  L.circleMarker([t.startLat, t.startLng], dot('#059669')).addTo(map).bindPopup('Start: ' + esc(t.startPlace || '') + '<br>' + fmtDT(t.startUtc));
  if (t.endLat) L.circleMarker([t.endLat, t.endLng], dot('#dc2626')).addTo(map).bindPopup('End: ' + esc(t.endPlace || '') + '<br>' + fmtDT(t.endUtc));
  t.stops.forEach((s) => L.circleMarker([s.lat, s.lng], dot('#f59e0b')).addTo(map)
    .bindPopup(`<b>${esc(s.placeName || 'Stop')}</b><br>${fmtTime(s.arrivedUtc)}–${fmtTime(s.leftUtc)}`));
}

// =====================================================================
// Fuel bills
// =====================================================================
function billsTable(items, showDriver = true) {
  if (!items.length) return '<div class="empty">No fuel bills in this period.</div>';
  return `<div class="table-wrap"><table><thead><tr><th></th><th>Date</th>${showDriver ? '<th>Driver</th>' : ''}<th>Station</th><th>Fuel</th>
    <th class="num">Litres</th><th class="num">AED/L</th><th class="num">Total (AED)</th><th>Findings</th><th>Status</th></tr></thead><tbody>
    ${items.map((r) => `<tr class="click" data-bill="${r.id}">
      <td>${r.photo ? `<img class="thumb" data-src="${esc(r.photo)}" alt="">` : '<div class="thumb"></div>'}</td>
      <td class="nowrap">${fmtDT(r.receiptUtc)}</td>${showDriver ? `<td>${esc(r.employee)}</td>` : ''}
      <td>${esc(r.stationName || '—')}<div class="small muted">No. ${esc(r.receiptNumber || '—')}</div></td>
      <td class="nowrap">${esc(GRADES[r.fuelGrade] || r.fuelGrade || '—')}${r.isFullTank ? ' <span class="small muted">(full)</span>' : ''}</td>
      <td class="num">${n1(r.litres)}</td><td class="num">${Number(r.pricePerLitre).toFixed(2)}</td><td class="num"><b>${aed(r.totalAed)}</b></td>
      <td>${r.flags.length ? r.flags.map((f) => `<span class="chip ${f.severity === 'Critical' ? 'bad' : f.severity === 'Warning' ? 'warn' : 'info'}" title="${esc(f.message)}">${esc(FLAG_NAMES[f.code] || f.code)}</span>`).join(' ') : '—'}</td>
      <td>${statusChip(r.status)}</td></tr>`).join('')}
  </tbody></table></div>`;
}

function wireBills(el, reload, items) {
  loadPhotos(el);
  $$('tr[data-bill]', el).forEach((tr) => tr.onclick = () => openBill(tr.dataset.bill, reload, items));
}

async function openBill(id, reload, items) {
  let r = items?.find((x) => x.id === id);
  if (!r) { const all = await api('/api/receipts'); r = all.find((x) => x.id === id); }
  if (!r) return toast('Bill not found', 'error');
  const actions = canApprove() && r.status === 'Submitted' ? [
    { label: 'Reject', cls: 'danger', onClick: async (m, close) => { await reviewBill(r.id, false, readForm(m).note); close(); reload(); } },
    { label: 'Verify', cls: 'success', onClick: async (m, close) => { await reviewBill(r.id, true, readForm(m).note); close(); reload(); } },
  ] : [{ label: 'Close' }];
  const m = modal(`Fuel bill · ${r.employee}`, `<div class="grid two">
      <div>${r.photo ? `<img class="photo" data-src="${esc(r.photo)}" alt="Receipt photo">` : '<div class="photo empty">No photo uploaded yet</div>'}</div>
      <div><dl class="kv">
        <dt>Date</dt><dd>${fmtDT(r.receiptUtc)}</dd><dt>Station</dt><dd>${esc(r.stationName || '—')}</dd>
        <dt>Receipt no.</dt><dd>${esc(r.receiptNumber || '—')}</dd><dt>Fuel</dt><dd>${esc(GRADES[r.fuelGrade] || '—')}</dd>
        <dt>Litres</dt><dd>${n1(r.litres)} L ${r.isFullTank ? '(full tank)' : ''}</dd><dt>Price</dt><dd>${Number(r.pricePerLitre).toFixed(2)} AED/L</dd>
        <dt>Total</dt><dd>${aed(r.totalAed)} AED</dd><dt>Odometer</dt><dd>${n0(r.odometerKm)} km</dd>
        <dt>Status</dt><dd>${statusChip(r.status)} ${r.wasEdited ? '<span class="chip warn">edited by hand</span>' : ''}</dd></dl>
        <h3 style="margin-top:16px">Findings</h3>
        ${r.flags.length ? `<div class="flag-list">${r.flags.map((f) => `<div class="flag ${f.severity}">${sevChip(f.severity)}<div class="msg small">${esc(f.message)}</div></div>`).join('')}</div>` : '<div class="muted">None ✅</div>'}
        ${actions.length > 1 ? field('Note (optional)', '<textarea name="note"></textarea>') : ''}
      </div></div>`, actions, { wide: true });
  loadPhotos(m);
}
const reviewBill = (id, accept, note) => api(`/api/receipts/${id}/review`, { method: 'POST', body: { accept, note: note || null } }).then(() => toast(accept ? 'Bill verified' : 'Bill rejected', 'ok'));

async function pageBills(el, _id, q) {
  const month = q.get('month') || thisMonth();
  const emp = q.get('emp') || '';
  const status = q.get('status') || '';
  const people = isOffice() ? await getPeople() : [];
  const { from, to } = monthRange(month);
  const items = await api(`/api/receipts?from=${from}&to=${to}${emp ? '&employeeId=' + emp : ''}${status ? '&status=' + status : ''}`);
  const total = items.filter((r) => r.status !== 'Rejected').reduce((s, r) => s + Number(r.totalAed), 0);
  el.innerHTML = `
    <div class="page-head"><div><h1>Fuel bills</h1><div class="muted">${monthLabel(month)} · ${items.length} bills · ${aed(total)} AED</div></div>
      <div class="spacer"></div><button id="exp">Export to Excel (CSV)</button></div>
    <div class="filters"><input type="month" id="m" value="${month}">
      ${isOffice() ? `<select id="emp"><option value="">All drivers</option>${people.filter((p) => p.isDriver).map((p) => opt(p.id, p.name, emp)).join('')}</select>` : ''}
      <select id="st"><option value="">Any status</option>${['Submitted', 'Verified', 'Rejected'].map((s) => opt(s, s === 'Submitted' ? 'Waiting for check' : s, status)).join('')}</select></div>
    <div class="card">${billsTable(items)}</div>`;
  const go = () => (location.hash = `#/bills?month=${$('#m').value}&emp=${$('#emp')?.value || ''}&status=${$('#st').value}`);
  $('#m').onchange = go; $('#st').onchange = go; if ($('#emp')) $('#emp').onchange = go;
  $('#exp').onclick = () => download(`/api/reports/export/receipts?from=${from}&to=${to}`, `fuel-bills-${month}.csv`);
  wireBills(el, () => route(), items);
  if (q.get('open')) openBill(q.get('open'), () => route(), items);
}

/** My cards with balance & usage (flattened for the pages below). */
async function myCards() {
  const list = await api('/api/topups/cards').catch(() => []);
  return list.map((x) => ({ ...x.card, openRequest: x.openRequest }));
}

/** Small card-status block used on the staff portal and overview. */
function cardUsageHtml(c) {
  const usedPct = c.lastTopUpAed > 0 ? Math.min(100, (c.tripCostSinceTopUpAed / c.lastTopUpAed) * 100) : 0;
  return `<div class="cardbox ${c.lowBalance ? 'low' : ''}">
    <div class="cb-top"><span>${esc(c.provider)} ••${esc(c.cardLast4)}</span>${c.lowBalance ? '<span class="chip bad">Low balance</span>' : ''}</div>
    <div class="cb-bal">${aed(c.balanceAed)} <small>AED balance</small></div>
    <div class="cb-bar"><div style="width:${usedPct.toFixed(0)}%"></div></div>
    <div class="cb-rows">
      <div><span>Last top-up</span><b>${aed(c.lastTopUpAed)} AED</b><small>${c.lastTopUpUtc ? fmtDate(c.lastTopUpUtc) : '—'}</small></div>
      <div><span>Used by trips since</span><b>${aed(c.tripCostSinceTopUpAed)} AED</b><small>${c.tripsSinceTopUp} trips · ${n0(c.kmSinceTopUp)} km · ${n1(c.litresSinceTopUp)} L</small></div>
      <div><span>Fuel bills since</span><b>${aed(c.billsSinceTopUpAed)} AED</b><small>paid with the card</small></div>
      <div><span>This month</span><b>${aed(c.monthCostAed)} AED</b><small>${c.monthTrips} trips · ${n0(c.monthKm)} km · ${n1(c.monthLitres)} L</small></div>
    </div></div>`;
}

// =====================================================================
// Top-up requests  (Staff → Direct manager → Procurement manager → Processed)
// =====================================================================
const OPEN_TOPUP = ['PendingJustification', 'PendingApproval', 'InfoRequested', 'ManagerApproved', 'Approved'];

async function pageTopUps(el, _id, q) {
  const all = await api('/api/topups');
  const needsMe = (t) => t.canAct || (t.isMine && ['PendingJustification', 'InfoRequested'].includes(t.status));
  const tabs = [
    ['action', 'Needs my action', all.filter(needsMe)],
    ['progress', 'In progress', all.filter((t) => OPEN_TOPUP.includes(t.status))],
    ['done', 'Processed', all.filter((t) => t.status === 'ToppedUp')],
    ['rejected', 'Rejected', all.filter((t) => t.status === 'Rejected')],
    ['all', 'All', all],
  ];
  const openId = q.get('open');
  let tab = q.get('tab') || (openId ? 'all' : (tabs[0][2].length ? 'action' : 'progress'));
  const list = (tabs.find((t) => t[0] === tab) || tabs[4])[2];
  const cardsMine = isRole('Admin', 'Finance') && !S.me.isDriver ? [] : await myCards();
  el.innerHTML = `
    <div class="page-head"><div><h1>Top-up requests</h1><div class="muted">Staff → Direct manager → Procurement manager → Processed by procurement</div></div>
      <div class="spacer"></div>${cardsMine.length ? '<button class="primary" id="newReq">+ Request a top-up</button>' : ''}</div>
    <div class="tabs" style="margin-bottom:16px">${tabs.map(([k, l, items]) => `<button data-tab="${k}" class="${k === tab ? 'active' : ''}">${l}${items.length && k !== 'all' ? ` <span class="count">${items.length}</span>` : ''}</button>`).join('')}</div>
    <div id="tlist">${list.length ? list.map(topUpCard).join('') : '<div class="card empty">Nothing here.</div>'}</div>`;
  $$('[data-tab]', el).forEach((b) => b.onclick = () => (location.hash = '#/topups?tab=' + b.dataset.tab));
  if ($('#newReq')) $('#newReq').onclick = () => requestTopUp(cardsMine);
  wireTopUpCards(el, all);
  if (openId) { const c = $(`[data-req="${openId}"]`, el); if (c) { c.scrollIntoView({ behavior: 'smooth', block: 'start' }); c.classList.add('focus'); } }
}

function topUpCard(t) {
  const f = t.figures;
  const over = f.variancePct != null && t.reasons.some((r) => r.kind === 'overspend');
  const stageIcon = (s) => s.state === 'done' ? '✓' : s.state === 'current' ? '•' : '';
  const waiting = t.status === 'InfoRequested' ? 'Waiting for the employee to reply' : t.status === 'PendingJustification' ? 'Waiting for the employee’s explanation' : '';
  const timeline = `<div class="timeline ${t.status === 'Rejected' ? 'rejected' : ''}">${t.stages.map((s) => `
      <div class="stage ${s.state}"><div class="dot">${stageIcon(s)}</div><div class="s-label">${esc(s.label)}</div>
        <div class="s-who">${esc(s.who || (s.state === 'waiting' ? '—' : ''))}</div>
        <div class="s-when">${s.utc ? fmtDT(s.utc) : s.state === 'current' ? 'Now' : ''}</div>
        ${s.note ? `<div class="s-note" title="${esc(s.note)}">“${esc(s.note)}”</div>` : ''}</div>`).join('')}</div>`;
  const tile = (label, value, sub, cls = '') => `<div class="mini ${cls}"><div class="label">${label}</div><div class="value">${value}</div>${sub ? `<div class="sub">${sub}</div>` : ''}</div>`;
  const actions = [];
  if (t.canAct && t.status === 'Approved') {
    actions.push(`<button class="sm" data-act="RequestInfo" data-id="${t.id}">Ask employee</button>`, `<button class="sm danger" data-act="Reject" data-id="${t.id}">Reject</button>`,
      `<button class="sm success" data-load="${t.id}">Mark as processed</button>`);
  } else if (t.canAct) {
    actions.push(`<button class="sm" data-act="RequestInfo" data-id="${t.id}">Ask employee</button>`, `<button class="sm danger" data-act="Reject" data-id="${t.id}">Reject</button>`,
      `<button class="sm success" data-act="Approve" data-id="${t.id}">Approve</button>`);
  }
  if (t.isMine && ['PendingJustification', 'InfoRequested'].includes(t.status)) actions.push(`<button class="sm primary" data-justify="${t.id}">Reply / upload documents</button>`);
  else if (t.isMine && OPEN_TOPUP.includes(t.status)) actions.push(`<button class="sm" data-upload="${t.id}">Add document</button>`);

  return `<div class="card topup" data-req="${t.id}">
    <div class="t-head">
      <div><h2>${esc(t.employee)} <span class="muted" style="font-weight:500">· ${aed(t.requestedAmountAed)} AED</span></h2>
        <div class="small muted">${esc(t.employeeNo || '')}${t.department ? ' · ' + esc(t.department) : ''} · Card ••${esc(t.cardLast4 || '')} · requested ${fmtDT(t.createdUtc)}</div></div>
      <div class="chips">${statusChip(t.status)} ${t.requiresJustification ? '<span class="chip warn">Above limits</span>' : '<span class="chip ok">Within limits</span>'}</div>
      <div class="spacer"></div><div class="actions">${actions.join('')}</div>
    </div>
    ${timeline}
    ${waiting ? `<div class="notice warn" style="margin-top:12px">⏳ ${waiting}.</div>` : ''}
    ${t.rejected ? `<div class="notice bad" style="margin-top:12px"><b>Rejected by ${esc(t.rejected.by || '')}</b> · ${fmtDT(t.rejected.utc)}${t.rejected.note ? `<br>${esc(t.rejected.note)}` : ''}</div>` : ''}
    <h3 class="sec">Since the last top-up${t.periodStartUtc ? ` <span class="muted small">(${fmtDate(t.periodStartUtc)} → ${fmtDate(t.periodEndUtc)})</span>` : ''}</h3>
    <div class="minis">
      ${tile('Last top-up', aed(f.lastTopUpAed) + ' <small>AED</small>')}
      ${tile('Fuel bills', aed(f.receiptsTotalAed) + ' <small>AED</small>', n1(f.receiptsLitres) + ' L')}
      ${tile('Trips need', aed(f.expectedCostAed) + ' <small>AED</small>', `${f.tripsCount} trips · ${n0(f.tripsKm)} km · ${n1(f.expectedLitres)} L`)}
      ${tile('Difference', (f.differenceAed > 0 ? '+' : '') + aed(f.differenceAed) + ' <small>AED</small>', f.variancePct == null ? '' : (f.variancePct > 0 ? '+' : '') + Number(f.variancePct).toFixed(0) + '%', over ? 'bad' : 'ok')}
      ${tile('Card balance', aed(f.estimatedCardBalanceAed) + ' <small>AED</small>', 'estimated')}
      ${tile('Open findings', f.openFlagsCount, f.openFlagsCount ? 'need explanation' : 'none', f.openFlagsCount ? 'warn' : 'ok')}
    </div>
    <div class="grid two" style="margin-top:14px">
      <div>
        <h3 class="sec">${t.reasons.length ? 'Why this needs a check' : 'Automatic check'}</h3>
        ${t.reasons.length ? `<ul class="reasons">${t.reasons.map((r) => `<li class="${r.kind}">${esc(r.text)}</li>`).join('')}</ul>`
          : '<div class="ok-box">✅ Fuel bills match the logged trips and there are no open findings.</div>'}
        ${t.findings.length ? `<h3 class="sec">Open findings</h3><div class="flag-list">${t.findings.map((x) => `<div class="flag ${x.severity}">${sevChip(x.severity)}<div class="msg small"><b>${esc(FLAG_NAMES[x.code] || x.code)}</b> — ${esc(x.message)}
          ${x.tripId ? ` <a href="#/trip/${x.tripId}">trip →</a>` : ''}${x.receiptId ? ` <a href="#/bills?open=${x.receiptId}">bill →</a>` : ''}</div></div>`).join('')}</div>` : ''}
      </div>
      <div>
        ${t.infoRequest ? `<h3 class="sec">Question from ${esc(t.infoRequest.by || '')}</h3><div class="quote ask">${esc(t.infoRequest.note || '')}<div class="small muted">${fmtDT(t.infoRequest.utc)}</div></div>` : ''}
        <h3 class="sec">Employee’s explanation</h3>
        ${t.justification ? `<div class="quote">${esc(t.justification)}</div>` : `<div class="muted small">${t.requiresJustification ? 'Not written yet.' : 'Not needed — within limits.'}</div>`}
        <h3 class="sec">Supporting documents</h3>
        ${t.documents.length ? `<div class="docs">${t.documents.map((d) => `<a href="#" class="doc" data-doc="${t.id}" data-name="${esc(d.name)}">${icon('doc')}<span>${esc(d.name.replace(/^\d{8}-\d{6} /, ''))}</span><small>${d.sizeKb} KB</small></a>`).join('')}</div>` : '<div class="muted small">None uploaded.</div>'}
        ${t.loaded ? `<div class="ok-box" style="margin-top:12px">✅ Loaded <b>${aed(t.loaded.amountAed)} AED</b> by ${esc(t.loaded.by || '')} on ${fmtDT(t.loaded.utc)}${t.loaded.notes ? ` · ${esc(t.loaded.notes)}` : ''}</div>` : ''}
        <div style="margin-top:12px"><a href="#/driver/${t.employeeId}">Open ${esc(t.employee)}’s monthly report →</a></div>
      </div>
    </div>
  </div>`;
}

function wireTopUpCards(el, all) {
  const byId = Object.fromEntries(all.map((t) => [t.id, t]));
  $$('[data-act]', el).forEach((b) => b.onclick = () => decideTopUp(byId[b.dataset.id], b.dataset.act));
  $$('[data-load]', el).forEach((b) => b.onclick = () => markLoaded(byId[b.dataset.load]));
  $$('[data-justify]', el).forEach((b) => b.onclick = () => justifyTopUp(byId[b.dataset.justify]));
  $$('[data-upload]', el).forEach((b) => b.onclick = () => justifyTopUp(byId[b.dataset.upload], true));
  $$('[data-doc]', el).forEach((a) => a.onclick = async (e) => {
    e.preventDefault();
    try {
      const r = await api(`/api/topups/${a.dataset.doc}/documents/${encodeURIComponent(a.dataset.name)}`, { raw: true });
      window.open(URL.createObjectURL(await r.blob()), '_blank');
    } catch (err) { fail(err); }
  });
}

function decideTopUp(t, action) {
  const stage = t.status === 'PendingApproval' ? 'direct manager' : t.status === 'ManagerApproved' ? 'procurement manager' : 'procurement';
  const cfg = {
    Approve: { title: `Approve as ${stage}`, btn: 'Approve', cls: 'success', label: 'Note (optional)' },
    Reject: { title: 'Reject top-up request', btn: 'Reject', cls: 'danger', label: 'Reason for rejecting (the employee will see this)' },
    RequestInfo: { title: 'Ask the employee for more information', btn: 'Send request', cls: 'primary', label: 'What should the employee explain or upload?' },
  }[action];
  modal(cfg.title, `
    ${action === 'Approve' && t.requiresJustification && !t.justification ? '<div class="notice warn" style="margin-bottom:12px">This request is above the limits and has no explanation. Please write why you approve it.</div>' : ''}
    ${action === 'RequestInfo' ? '<p class="muted">The request goes back to the employee. When they reply or upload documents, it comes back to you.</p>' : ''}
    ${action === 'Approve' && t.status === 'PendingApproval' ? '<p class="muted">After your approval it goes to the procurement manager.</p>' : ''}
    ${action === 'Approve' && t.status === 'ManagerApproved' ? '<p class="muted">After your approval, procurement will load the card.</p>' : ''}
    <div class="form">
      ${action === 'Approve' ? field('Amount (AED)', `<input name="amount" data-type="number" type="number" step="1" value="${Number(t.requestedAmountAed)}">`) : ''}
      ${field(cfg.label, '<textarea name="note"></textarea>', 'full')}
    </div>`,
  [{ label: 'Cancel' }, { label: cfg.btn, cls: cfg.cls, onClick: async (m, close) => {
    const f = readForm(m);
    await api(`/api/topups/${t.id}/decide`, { method: 'POST', body: { action, note: f.note || null, amount: f.amount ?? null } });
    close(); toast('Saved', 'ok'); route();
  } }]);
}

function markLoaded(t) {
  modal('Mark as processed (card loaded)', `
    <p class="muted">Load <b>${aed(t.requestedAmountAed)} AED</b> on ENOC card ••${esc(t.cardLast4 || '')} for ${esc(t.employee)}, then record it here. This adds the amount to the card balance and closes the request.</p>
    <div class="form">
      ${field('Amount loaded (AED)', `<input name="amountAed" data-type="number" type="number" step="1" value="${Number(t.requestedAmountAed)}">`)}
      ${field('Reference (ENOC transaction / PO no.)', '<input name="reference" data-type="nullable">')}
      ${field('Note (optional)', '<textarea name="note" data-type="nullable"></textarea>', 'full')}
    </div>`,
  [{ label: 'Cancel' }, { label: 'Mark as processed', cls: 'success', onClick: async (m, close) => {
    await api(`/api/topups/${t.id}/loaded`, { method: 'POST', body: readForm(m) });
    close(); toast('Recorded — the employee has been notified', 'ok'); route();
  } }]);
}

function justifyTopUp(t, uploadOnly = false) {
  const m = modal(uploadOnly ? 'Add a supporting document' : 'Reply and upload documents', `
    ${t.infoRequest && t.infoRequest.open ? `<div class="quote ask" style="margin-bottom:14px"><b>${esc(t.infoRequest.by || '')} asks:</b><br>${esc(t.infoRequest.note || '')}</div>` : ''}
    ${!uploadOnly && t.reasons.length ? `<div class="notice warn" style="margin-bottom:14px"><b>Please explain:</b><ul style="margin:6px 0 0 18px;padding:0">${t.reasons.map((r) => `<li>${esc(r.text)}</li>`).join('')}</ul></div>` : ''}
    ${uploadOnly ? '' : field('Your explanation', '<textarea name="justification" placeholder="e.g. Visited the Jebel Ali site 3 times this week; forgot to start the trip on 4 Dec…" style="min-height:110px"></textarea>')}
    <div class="field" style="margin-top:12px"><span>Documents (photos or PDF — receipts, approvals, emails)</span>
      <input type="file" id="docs" multiple accept="image/*,.pdf"></div>`,
  [{ label: 'Cancel' }, { label: uploadOnly ? 'Upload' : 'Send reply', cls: 'primary', onClick: async (mm, close) => {
    const files = $('#docs', mm).files;
    for (const file of files) {
      const fd = new FormData(); fd.append('file', file);
      await api(`/api/topups/${t.id}/documents`, { method: 'POST', form: fd });
    }
    if (!uploadOnly) {
      const text = readForm(mm).justification;
      if (!text || text.length < 10) throw new Error('Please write a short explanation (at least 10 characters).');
      await api(`/api/topups/${t.id}/justify`, { method: 'POST', body: { justification: text } });
    }
    close(); toast(uploadOnly ? 'Uploaded' : 'Reply sent — the request is back with the approver', 'ok'); route();
  } }]);
  return m;
}

async function requestTopUp(cards) {
  const card = cards.find((c) => !c.openRequest) || cards[0];
  if (card.openRequest) return toast('You already have an open top-up request for this card.', 'error');
  const p = await api('/api/topups/preview', { method: 'POST', body: { fuelCardId: card.id } });
  const j = p.justification, x = p.input;
  const m = modal('Request a fuel card top-up', `
    <p class="muted">This is the automatic check your manager and procurement will see.</p>
    <div class="minis" style="margin-bottom:14px">
      <div class="mini"><div class="label">Card</div><div class="value">••${esc(card.cardLast4)}</div><div class="sub">balance ≈ ${aed(card.balanceAed)} AED</div></div>
      <div class="mini"><div class="label">Fuel bills</div><div class="value">${aed(x.receiptsSinceAed)}</div><div class="sub">${x.receiptsSinceCount} bills</div></div>
      <div class="mini"><div class="label">Trips need</div><div class="value">${aed(x.expectedCostAed)}</div><div class="sub">${x.tripsSinceCount} trips · ${n0(x.tripsSinceKm)} km</div></div>
    </div>
    ${j.requiresJustification ? `<div class="notice warn"><b>An explanation is needed:</b><ul style="margin:6px 0 0 18px;padding:0">${j.reasons.map((r) => `<li>${esc(r)}</li>`).join('')}</ul></div>`
      : '<div class="ok-box">✅ Everything is within limits.</div>'}
    <div class="form" style="margin-top:14px">
      ${field('Amount (AED)', `<input name="amount" data-type="number" type="number" value="${card.standardTopUpAed}">`)}
      ${field(j.requiresJustification ? 'Your explanation (required)' : 'Note (optional)', '<textarea name="justification"></textarea>', 'full')}
      <div class="field full"><span>Supporting documents (optional)</span><input type="file" id="docs" multiple accept="image/*,.pdf"></div>
    </div>`,
  [{ label: 'Cancel' }, { label: 'Submit request', cls: 'primary', onClick: async (mm, close) => {
    const f = readForm(mm);
    if (j.requiresJustification && (!f.justification || f.justification.length < 10)) throw new Error('Please write a short explanation (at least 10 characters).');
    const r = await api('/api/topups', { method: 'POST', body: { fuelCardId: card.id, amount: f.amount || card.standardTopUpAed, justification: f.justification || null } });
    for (const file of $('#docs', mm).files) { const fd = new FormData(); fd.append('file', file); await api(`/api/topups/${r.id}/documents`, { method: 'POST', form: fd }); }
    close(); toast('Request submitted — your manager has been notified', 'ok'); location.hash = '#/topups?tab=progress';
  } }]);
  return m;
}

// =====================================================================
// Staff portal: My dashboard
// =====================================================================
async function pageMe(el) {
  const month = thisMonth();
  const { from, to } = monthRange(month);
  const [rep, cards, mineReq, flags, trips, notes] = await Promise.all([
    api(`/api/reports/driver/${S.me.id}?month=${month}`).catch(() => null),
    myCards(),
    api(`/api/topups?employeeId=${S.me.id}`).catch(() => []),
    api(`/api/flags?employeeId=${S.me.id}`).catch(() => []),
    api(`/api/trips?employeeId=${S.me.id}&from=${from}&to=${to}&pageSize=10`).catch(() => ({ items: [] })),
    api('/api/notifications').catch(() => []),
  ]);
  const s = rep?.stats;
  const open = mineReq.filter((t) => OPEN_TOPUP.includes(t.status));
  const toReply = open.filter((t) => ['PendingJustification', 'InfoRequested'].includes(t.status));
  const real = flags.filter((f) => f.severity !== 'Info');
  el.innerHTML = `
    <div class="page-head"><div><h1>Hello, ${esc((S.me.fullName || '').split(' ')[0])}</h1><div class="muted">${monthLabel(month)} · your trips, fuel and requests</div></div>
      <div class="spacer"></div>${cards.length ? '<button class="primary" id="newReq">+ Request a top-up</button>' : ''}</div>
    ${toReply.length ? `<div class="notice warn" style="margin-bottom:16px">⚠ ${toReply.length} top-up request${toReply.length > 1 ? 's need' : ' needs'} your reply. <a href="#/topups?tab=action">Open →</a></div>` : ''}
    <div class="tiles">
      <div class="tile"><div class="label">Trips this month</div><div class="value">${s ? s.trips : 0}</div><div class="sub">${s ? n1(s.km) : 0} km</div></div>
      <div class="tile"><div class="label">Fuel your trips need</div><div class="value">${s ? aed(s.expectedCostAed) : '0.00'}</div><div class="sub">AED</div></div>
      <div class="tile"><div class="label">Fuel bills</div><div class="value">${s ? aed(s.receiptsAed) : '0.00'}</div><div class="sub">AED · ${s ? s.receipts : 0} bills</div></div>
      <div class="tile ${real.length ? 'warn' : 'ok'}"><div class="label">Items to explain</div><div class="value">${real.length}</div><div class="sub">${real.length ? 'see below' : 'all good'}</div></div>
    </div>
    ${cards.length ? `<div class="card"><h2>My fuel card</h2><div class="cardgrid">${cards.map(cardUsageHtml).join('')}</div></div>` : ''}
    <div class="grid two" style="margin-top:16px">
      <div class="card"><h2>My top-up requests</h2>${mineReq.length ? `<div class="mini-list">${mineReq.slice(0, 6).map((t) => `<a class="row" href="#/topups?open=${t.id}">
          <div><b>${aed(t.requestedAmountAed)} AED</b><div class="small muted">${fmtDT(t.createdUtc)}</div></div>${statusChip(t.status)}</a>`).join('')}</div>` : '<div class="muted">No requests yet.</div>'}</div>
      <div class="card"><h2>Items to explain</h2>${real.length ? flagList(real) : '<div class="muted">Nothing — all your trips and bills checked OK ✅</div>'}</div>
    </div>
    <div class="grid two">
      <div class="card"><h2>Recent trips</h2>${tripsTable(trips.items, false)}</div>
      <div class="card"><h2>Updates</h2>${notes.length ? notes.slice(0, 8).map((n) => `<div class="update ${n.isRead ? '' : 'unread'}"><b>${esc(n.title)}</b><div class="small">${esc(n.body)}</div><div class="small muted">${fmtDT(n.createdUtc)}</div></div>`).join('') : '<div class="muted">No updates.</div>'}</div>
    </div>`;
  if ($('#newReq')) $('#newReq').onclick = () => requestTopUp(cards);
  wireTrips(el);
}

// =====================================================================
// Findings
// =====================================================================
async function pageFindings(el, _id, q) {
  const status = q.get('status') || 'Open';
  const emp = q.get('emp') || '';
  const kind = q.get('kind') || 'check';
  const people = isOffice() ? await getPeople() : [];
  const all = await api(`/api/flags?status=${status}${emp ? '&employeeId=' + emp : ''}`);
  const notes = all.filter((f) => f.severity === 'Info');
  const items = kind === 'notes' ? notes : all.filter((f) => f.severity !== 'Info');
  const crit = items.filter((f) => f.severity === 'Critical').length;
  const warn = items.filter((f) => f.severity === 'Warning').length;
  el.innerHTML = `
    <div class="page-head"><div><h1>Findings</h1><div class="muted">${crit} critical · ${warn} need checking · ${notes.length} minor notes (not counted)</div></div></div>
    <div class="filters"><div class="tabs"><button data-kind="check" class="${kind === 'check' ? 'active' : ''}">Needs checking</button><button data-kind="notes" class="${kind === 'notes' ? 'active' : ''}">Minor notes</button></div>
      <div class="tabs">${['Open', 'Resolved', 'Dismissed'].map((s) => `<button data-st="${s}" class="${s === status ? 'active' : ''}">${s}</button>`).join('')}</div>
      ${isOffice() ? `<select id="emp"><option value="">All drivers</option>${people.filter((p) => p.isDriver).map((p) => opt(p.id, p.name, emp)).join('')}</select>` : ''}</div>
    ${kind === 'notes' ? '<div class="notice" style="margin-bottom:14px">Minor notes are context only (weekend trip, auto-ended trip, higher fuel grade…). They are not counted as findings and never block a top-up.</div>' : ''}
    <div class="card">${items.length ? flagList(items, { resolvable: canApprove() }) : `<div class="empty">${kind === 'notes' ? 'No notes.' : 'Nothing needs checking ✅'}</div>`}</div>`;
  const go = (k = kind, st = status) => (location.hash = `#/findings?kind=${k}&status=${st}&emp=${$('#emp')?.value || ''}`);
  $$('[data-kind]', el).forEach((b) => b.onclick = () => go(b.dataset.kind));
  $$('[data-st]', el).forEach((b) => b.onclick = () => go(kind, b.dataset.st));
  if ($('#emp')) $('#emp').onchange = () => go();
  $$('[data-resolve]', el).forEach((b) => b.onclick = () => modal('Resolve finding', field('Note (what was the explanation?)', '<textarea name="note"></textarea>'), [
    { label: 'Cancel' },
    { label: 'Dismiss (not a problem)', onClick: async (m, close) => { await api(`/api/flags/${b.dataset.resolve}/resolve`, { method: 'POST', body: { dismiss: true, note: readForm(m).note || null } }); close(); route(); } },
    { label: 'Resolved', cls: 'success', onClick: async (m, close) => { await api(`/api/flags/${b.dataset.resolve}/resolve`, { method: 'POST', body: { dismiss: false, note: readForm(m).note || null } }); close(); route(); } },
  ]));
}

// =====================================================================
// Setup: employees
// =====================================================================
async function pageEmployees(el, _id, q) {
  const list = await api('/api/admin/employees');
  S.people = null;
  const filter = q.get('f') || '';
  const shown = list.filter((e) => !filter || (filter === 'drivers' ? e.isDriver : filter === 'inactive' ? !e.isActive : true));
  const byId = Object.fromEntries(list.map((e) => [e.id, e]));
  el.innerHTML = `
    <div class="page-head"><div><h1>Employees</h1><div class="muted">${list.length} people · ${list.filter((e) => e.isDriver && e.isActive).length} drivers using the app</div></div>
      <div class="spacer"></div>${isRole('Admin') ? '<button class="primary" id="add">+ Add employee</button>' : ''}</div>
    <div class="filters"><div class="tabs">${[['', 'All'], ['drivers', 'Drivers'], ['inactive', 'Inactive']].map(([k, l]) => `<button data-f="${k}" class="${k === filter ? 'active' : ''}">${l}</button>`).join('')}</div></div>
    <div class="card"><div class="table-wrap"><table><thead><tr><th>Name</th><th>Employee no.</th><th>Department</th><th>Role</th><th>Manager</th><th>Driver</th><th class="num">Cars</th><th>Last phone sync</th><th>Status</th></tr></thead>
    <tbody>${shown.length ? shown.map((e) => `<tr class="click" data-id="${e.id}"><td><b>${esc(e.fullName)}</b><div class="small muted">${esc(e.email || '')}</div></td>
      <td>${esc(e.employeeNo)}</td><td>${esc(e.department || '—')}</td><td>${esc(ROLE_LABEL[e.role] || e.role)}</td><td>${esc(byId[e.managerId]?.fullName || '—')}</td>
      <td>${e.isDriver ? '✔' : ''}</td><td class="num">${e.vehicles}</td><td class="small">${e.lastSyncUtc ? fmtDT(e.lastSyncUtc) : '<span class="muted">never</span>'}</td>
      <td>${e.isActive ? '<span class="chip ok">Active</span>' : '<span class="chip info">Inactive</span>'}</td></tr>`).join('')
      : '<tr><td colspan="9" class="empty">No employees.</td></tr>'}</tbody></table></div></div>`;
  $$('[data-f]', el).forEach((b) => b.onclick = () => (location.hash = '#/employees?f=' + b.dataset.f));
  const managers = list.filter((e) => e.role !== 'Employee' && e.isActive);
  const edit = (e) => {
    const isNew = !e;
    e = e || { role: 'Employee', isActive: true, isDriver: true };
    modal(isNew ? 'Add employee' : 'Edit ' + e.fullName, `<div class="form">
      ${field('Full name', `<input name="fullName" value="${esc(e.fullName || '')}">`)}
      ${field('Employee number (used to log in)', `<input name="employeeNo" value="${esc(e.employeeNo || '')}">`)}
      ${field('Email', `<input name="email" data-type="nullable" value="${esc(e.email || '')}">`)}
      ${field('Mobile', `<input name="phone" data-type="nullable" value="${esc(e.phone || '')}">`)}
      ${field('Department', `<input name="department" data-type="nullable" value="${esc(e.department || '')}">`)}
      ${field('Role', `<select name="role">${ROLES.map((r) => opt(r, ROLE_LABEL[r], e.role)).join('')}</select>`)}
      ${field('Manager (approves their top-ups)', `<select name="managerId" data-type="nullable"><option value="">— none —</option>${managers.filter((m) => m.id !== e.id).map((m) => opt(m.id, m.fullName, e.managerId)).join('')}</select>`)}
      ${field(isNew ? 'First password (they change it on first login)' : 'Reset password (leave empty to keep)', '<input name="newPassword" data-type="nullable" type="text" autocomplete="off">')}
      <label class="check full"><input type="checkbox" name="isDriver" ${e.isDriver ? 'checked' : ''}> Uses the app / drives for work</label>
      <label class="check full"><input type="checkbox" name="isActive" ${e.isActive ? 'checked' : ''}> Active</label></div>`,
    isRole('Admin') ? [{ label: 'Cancel' }, { label: 'Save', cls: 'primary', onClick: async (m, close) => {
      const f = readForm(m);
      if (isNew) await api('/api/admin/employees', { method: 'POST', body: f });
      else await api('/api/admin/employees/' + e.id, { method: 'PUT', body: f });
      close(); toast('Saved', 'ok'); route();
    } }] : [{ label: 'Close' }]);
  };
  if ($('#add')) $('#add').onclick = () => edit(null);
  $$('tr[data-id]', el).forEach((tr) => tr.onclick = () => edit(byId[tr.dataset.id]));
}

// =====================================================================
// Setup: cars
// =====================================================================
async function pageCars(el) {
  const [cars, emps] = await Promise.all([api('/api/admin/vehicles'), api('/api/admin/employees')]);
  const byId = Object.fromEntries(cars.map((c) => [c.id, c]));
  el.innerHTML = `
    <div class="page-head"><div><h1>Cars</h1><div class="muted">${cars.length} cars · staff can also add their own car from the app</div></div>
      <div class="spacer"></div><button class="primary" id="add">+ Add car</button></div>
    <div class="card"><div class="table-wrap"><table><thead><tr><th>Plate</th><th>Car</th><th>Owner / driver</th><th>Fuel</th><th class="num">Tank (L)</th>
      <th class="num">Rated L/100</th><th class="num">Real L/100</th><th class="num">Last odometer</th><th>Odometer camera</th><th>Status</th></tr></thead>
    <tbody>${cars.length ? cars.map((c) => `<tr class="click" data-id="${c.id}"><td><b>${esc(c.plateNumber)}</b></td><td>${esc(c.make)} ${esc(c.model)} ${c.year || ''}</td>
      <td>${esc(c.owner)}</td><td>${esc(GRADES[c.fuelGrade])}</td><td class="num">${n0(c.tankCapacityLitres)}</td><td class="num">${n1(c.ratedLPer100Km)}</td>
      <td class="num">${c.learnedLPer100Km ? n1(c.learnedLPer100Km) : '<span class="muted">learning…</span>'}</td><td class="num">${n0(c.lastOdometerKm)}</td>
      <td>${c.hasOdometerProfile ? '<span class="chip ok">Set up</span>' : '<span class="chip info">Not yet</span>'}</td>
      <td>${c.isActive ? '<span class="chip ok">Active</span>' : '<span class="chip info">Inactive</span>'}</td></tr>`).join('')
      : '<tr><td colspan="10" class="empty">No cars yet.</td></tr>'}</tbody></table></div></div>
    <div class="notice" style="margin-top:16px">💡 <b>Rated L/100 km</b> is the manufacturer’s figure; the system adds 15% for city driving until it learns the car’s <b>real</b> consumption from full-tank fills.</div>`;
  const edit = (c) => {
    setTimeout(wireCarPickers, 0);
    const isNew = !c;
    c = c || { fuelGrade: 'Special95', tankCapacityLitres: 60, ratedLPer100Km: 8, cityFactor: 1.15, odometerDigitCount: 6, isActive: true };
    modal(isNew ? 'Add car' : 'Edit ' + c.plateNumber, `<div class="form">
      ${field('Owner / driver', `<select name="employeeId"><option value="">— choose —</option>${emps.filter((e) => e.isActive).map((e) => opt(e.id, e.fullName + ' (' + e.employeeNo + ')', c.employeeId)).join('')}</select>`, 'full')}
      ${field('Plate number', `<input name="plateNumber" value="${esc(c.plateNumber || '')}" placeholder="DXB A 12345">`)}
      ${field('Fuel grade', `<select name="fuelGrade">${Object.entries(GRADES).map(([k, v]) => opt(k, v, c.fuelGrade)).join('')}</select>`)}
      ${field('Make', `<input name="make" id="carMake" list="carMakes" autocomplete="off" value="${esc(c.make || '')}" placeholder="Type to search, e.g. Toyota"><datalist id="carMakes"></datalist>`)}
      ${field('Model', `<input name="model" id="carModel" list="carModels" autocomplete="off" value="${esc(c.model || '')}" placeholder="Type to search, e.g. Corolla"><datalist id="carModels"></datalist>`)}
      ${field('Model year', `<select name="year" data-type="number"><option value="">— choose —</option>${carYears().map((y) => opt(y, y, c.year)).join('')}</select>`)}
      ${field('Tank size (litres)', `<input name="tankCapacityLitres" data-type="number" type="number" value="${c.tankCapacityLitres}">`)}
      ${field('Rated consumption (L/100 km)', `<input name="ratedLPer100Km" data-type="number" type="number" step="0.1" value="${c.ratedLPer100Km}">`)}
      ${field('City driving factor', `<input name="cityFactor" data-type="number" type="number" step="0.05" value="${c.cityFactor}">`)}
      ${field('Odometer digits', `<input name="odometerDigitCount" data-type="number" type="number" min="4" max="7" value="${c.odometerDigitCount}">`)}
      <label class="check"><input type="checkbox" name="isActive" ${c.isActive ? 'checked' : ''}> Active</label></div>`,
    [{ label: 'Cancel' }, { label: 'Save', cls: 'primary', onClick: async (m, close) => {
      const f = readForm(m);
      if (!f.employeeId) throw new Error('Choose the owner / driver.');
      if (!f.make || !f.model) throw new Error('Choose the make and model.');
      if (isNew) await api('/api/admin/vehicles', { method: 'POST', body: f });
      else await api('/api/admin/vehicles/' + c.id, { method: 'PUT', body: f });
      close(); toast('Saved', 'ok'); route();
    } }]);
  };
  $('#add').onclick = () => edit(null);
  $$('tr[data-id]', el).forEach((tr) => tr.onclick = () => edit(byId[tr.dataset.id]));
}

// Built-in list of makes/models common in the UAE (typical L/100 km and tank size to pre-fill).
let CAR_CATALOG = null;
const carYears = () => { const ys = []; for (let y = new Date().getFullYear() + 1; y >= 1995; y--) ys.push(y); return ys; };
async function wireCarPickers() {
  if (!CAR_CATALOG) CAR_CATALOG = await fetch('/car-catalog.json').then((r) => r.json()).catch(() => ({}));
  const make = $('#carMake'), model = $('#carModel');
  if (!make || !model) return;
  const findMake = () => Object.keys(CAR_CATALOG).find((k) => k.toLowerCase() === make.value.trim().toLowerCase());
  $('#carMakes').innerHTML = Object.keys(CAR_CATALOG).map((k) => `<option value="${esc(k)}">`).join('');
  const fillModels = () => {
    const mk = findMake();
    $('#carModels').innerHTML = (mk ? CAR_CATALOG[mk] : []).map((m) => `<option value="${esc(m.model)}">${m.l100 ? `about ${m.l100} L/100 km` : ''}</option>`).join('');
  };
  fillModels();
  make.addEventListener('input', fillModels);
  make.addEventListener('change', () => { const mk = findMake(); if (mk) make.value = mk; fillModels(); });
  model.addEventListener('change', () => {
    const mk = findMake();
    const m = mk && CAR_CATALOG[mk].find((x) => x.model.toLowerCase() === model.value.trim().toLowerCase());
    if (!m) return;
    model.value = m.model;
    const form = model.closest('.form');
    if (m.l100) form.querySelector('[name=ratedLPer100Km]').value = m.l100;
    if (m.tank) form.querySelector('[name=tankCapacityLitres]').value = m.tank;
    toast(`Typical figures for ${mk} ${m.model} filled in — change them if the car is different.`);
  });
}

// =====================================================================
// Setup: fuel cards
// =====================================================================
async function pageCards(el) {
  const [cards, emps, stat] = await Promise.all([api('/api/admin/cards'), api('/api/admin/employees'), api('/api/reports/cards').catch(() => [])]);
  const statById = Object.fromEntries(stat.map((c) => [c.id, c]));
  const byId = Object.fromEntries(cards.map((c) => [c.id, c]));
  el.innerHTML = `
    <div class="page-head"><div><h1>Fuel cards</h1><div class="muted">${cards.length} cards · only the last 4 digits are stored</div></div>
      <div class="spacer"></div><button class="primary" id="add">+ Add card</button></div>
    <div class="card"><div class="table-wrap"><table><thead><tr><th>Card</th><th>Assigned to</th><th class="num">Standard top-up</th><th class="num">Total loaded</th>
      <th class="num">Spent (bills)</th><th class="num">Est. balance</th><th class="num">Used by trips since top-up</th><th>Last top-up</th><th>Status</th><th></th></tr></thead>
    <tbody>${cards.length ? cards.map((c) => `<tr data-id="${c.id}"><td><b>${esc(c.provider)} ••${esc(c.cardLast4)}</b><div class="small muted">${esc(c.label || '')}</div></td>
      <td>${esc(c.assignedTo || '—')}</td><td class="num">${aed(c.standardTopUpAed)}</td><td class="num">${aed(c.topUpsAed)}</td><td class="num">${aed(c.spentAed)}</td>
      <td class="num"><b>${aed(Math.max(0, c.topUpsAed - c.spentAed))}</b></td>
      <td class="num">${statById[c.id] ? `${aed(statById[c.id].tripCostSinceTopUpAed)}<div class="small muted">${statById[c.id].tripsSinceTopUp} trips · ${n0(statById[c.id].kmSinceTopUp)} km</div>` : '—'}</td>
      <td class="small">${c.lastTopUpUtc ? fmtDate(c.lastTopUpUtc) : '—'}</td>
      <td>${c.isActive ? '<span class="chip ok">Active</span>' : '<span class="chip info">Inactive</span>'}</td>
      <td class="nowrap"><button class="sm" data-top="${c.id}">Record top-up</button> <button class="sm" data-edit="${c.id}">Edit</button></td></tr>`).join('')
      : '<tr><td colspan="10" class="empty">No cards yet. Add each ENOC card and assign it to an employee.</td></tr>'}</tbody></table></div></div>`;
  const edit = (c) => {
    const isNew = !c;
    c = c || { provider: 'ENOC', standardTopUpAed: 500, isActive: true };
    modal(isNew ? 'Add fuel card' : 'Edit card ••' + c.cardLast4, `<div class="form">
      ${field('Provider', `<input name="provider" value="${esc(c.provider)}">`)}
      ${field('Last 4 digits of the card', `<input name="cardLast4" maxlength="4" inputmode="numeric" value="${esc(c.cardLast4 || '')}">`)}
      ${field('Label (optional)', `<input name="label" data-type="nullable" value="${esc(c.label || '')}">`, 'full')}
      ${field('Assigned to', `<select name="assignedEmployeeId" data-type="nullable"><option value="">— not assigned —</option>${emps.filter((e) => e.isActive).map((e) => opt(e.id, e.fullName, c.assignedEmployeeId)).join('')}</select>`)}
      ${field('Standard top-up (AED)', `<input name="standardTopUpAed" data-type="number" type="number" value="${c.standardTopUpAed}">`)}
      <label class="check"><input type="checkbox" name="isActive" ${c.isActive ? 'checked' : ''}> Active</label></div>`,
    [{ label: 'Cancel' }, { label: 'Save', cls: 'primary', onClick: async (m, close) => {
      const f = readForm(m);
      if (isNew) await api('/api/admin/cards', { method: 'POST', body: f });
      else await api('/api/admin/cards/' + c.id, { method: 'PUT', body: f });
      close(); toast('Saved', 'ok'); route();
    } }]);
  };
  $('#add').onclick = () => edit(null);
  $$('[data-edit]', el).forEach((b) => b.onclick = () => edit(byId[b.dataset.edit]));
  $$('[data-top]', el).forEach((b) => b.onclick = () => {
    const c = byId[b.dataset.top];
    modal('Record top-up · ••' + c.cardLast4, `<p class="muted">Use this for loads outside the request flow, e.g. the first ${aed(c.standardTopUpAed)} AED.</p><div class="form">
      ${field('Amount (AED)', `<input name="amountAed" data-type="number" type="number" value="${c.standardTopUpAed}">`)}
      ${field('Notes', '<input name="notes" data-type="nullable">')}</div>`,
    [{ label: 'Cancel' }, { label: 'Record top-up', cls: 'primary', onClick: async (m, close) => {
      await api(`/api/admin/cards/${c.id}/topups`, { method: 'POST', body: readForm(m) });
      close(); toast('Top-up recorded', 'ok'); route();
    } }]);
  });
}

// =====================================================================
// Setup: fuel prices
// =====================================================================
async function pagePrices(el) {
  const [rows, sugg] = await Promise.all([api('/api/admin/prices'), api('/api/admin/prices/suggestions').catch(() => [])]);
  const months = [...new Set(rows.map((r) => r.month))].sort().reverse();
  const get = (m, g) => rows.find((r) => r.month === m && r.grade === g);
  const now = thisMonth().split('-').map(Number);
  el.innerHTML = `
    <div class="page-head"><div><h1>Fuel prices</h1><div class="muted">Official UAE prices in AED per litre · checked automatically each month</div></div>
      <div class="spacer"></div><button id="check">Check online now</button></div>
    <div class="notice" style="margin-bottom:16px">🔄 <b>Automatic:</b> the UAE announces next month’s prices on the last day of each month. FuelTrack searches trusted UAE news outlets every hour around the change of month and saves the prices only when <b>two independent sources agree</b>. Otherwise it asks you to confirm below. Trips and bills are re-calculated automatically when a price is saved.</div>
    ${sugg.map((g) => `<div class="card sugg"><h2>Please confirm prices for ${monthLabel(g.month)}</h2>
      <p class="muted">Found online but not confirmed by two sources:</p><ul>${g.sources.map((x) => `<li>${esc(x)}</li>`).join('')}</ul>
      <div class="form" data-sugg="${g.month}">${Object.entries(GRADES).map(([k, v]) => field(v, `<input name="${k}" data-type="number" type="number" step="0.01" value="${g.prices[k] ?? ''}">`)).join('')}</div>
      <div style="margin-top:12px"><button class="primary" data-confirm="${g.month}">Confirm these prices</button></div></div>`).join('')}
    <div class="grid side-r" style="margin-top:16px">
      <div class="card"><div class="table-wrap"><table><thead><tr><th>Month</th>${Object.values(GRADES).map((g) => `<th class="num">${g}</th>`).join('')}<th>Source</th></tr></thead>
        <tbody>${months.map((m) => `<tr><td><b>${monthLabel(m.slice(0, 7))}</b></td>${Object.keys(GRADES).map((g) => `<td class="num">${get(m, g) ? Number(get(m, g).priceAed).toFixed(2) : '—'}</td>`).join('')}
          <td class="small muted">${esc([...new Set(rows.filter((r) => r.month === m).map((r) => r.source))].join(', '))}</td></tr>`).join('') || '<tr><td colspan="6" class="empty">No prices.</td></tr>'}</tbody></table></div></div>
      <div class="card"><h2>Set a price by hand</h2><div class="form" id="pf">
        ${field('Year', `<input name="year" data-type="number" type="number" value="${now[0]}">`)}
        ${field('Month', `<select name="month" data-type="number">${Array.from({ length: 12 }, (_, i) => opt(i + 1, new Date(Date.UTC(2000, i, 1)).toLocaleString('en-GB', { month: 'long', timeZone: 'UTC' }), now[1])).join('')}</select>`)}
        ${field('Fuel', `<select name="grade">${Object.entries(GRADES).map(([k, v]) => opt(k, v, 'Special95')).join('')}</select>`)}
        ${field('Price (AED/L)', '<input name="priceAed" data-type="number" type="number" step="0.01" placeholder="3.16">')}
        <div class="full"><button class="primary" id="save">Save price</button></div></div>
        <p class="small muted" style="margin-top:14px">Trips use the price of the month they happened in. If a month’s price is missing, last month’s price is used until it is entered.</p></div>
    </div>`;
  $('#save').onclick = async () => {
    const f = readForm($('#pf'));
    if (!f.priceAed) return toast('Enter the price', 'error');
    try { const r = await api('/api/admin/prices', { method: 'POST', body: f }); toast(`Price saved · ${r.recalculated} trips/bills re-calculated`, 'ok'); route(); } catch (e) { fail(e); }
  };
  $('#check').onclick = async (e) => {
    e.target.disabled = true; e.target.innerHTML = '<span class="spin"></span> Searching…';
    try {
      const results = await api('/api/admin/prices/check-now', { method: 'POST' });
      modal('Online price check', results.map((r) => `<div class="flag ${r.complete ? '' : 'Warning'}" style="margin-bottom:8px">${r.complete ? '✅' : '⚠'}<div class="msg">${esc(r.message)}</div></div>`).join(''), [{ label: 'OK', onClick: async (m, close) => { close(); route(); } }]);
    } catch (err) { fail(err); } finally { e.target.disabled = false; e.target.textContent = 'Check online now'; }
  };
  $$('[data-confirm]', el).forEach((b) => b.onclick = async () => {
    const vals = readForm($(`[data-sugg="${b.dataset.confirm}"]`, el));
    const prices = Object.fromEntries(Object.entries(vals).filter(([, v]) => v));
    try { await api('/api/admin/prices/confirm/' + b.dataset.confirm, { method: 'POST', body: prices }); toast('Prices confirmed and trips re-calculated', 'ok'); route(); } catch (e) { fail(e); }
  });
}

// =====================================================================
// Setup: settings (+ demo data)
// =====================================================================
async function pageSettings(el) {
  const [s, demo] = await Promise.all([api('/api/admin/settings'), api('/api/admin/demo-data').catch(() => ({ exists: false }))]);
  const days = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'];
  const hhmm = (t) => (t || '').slice(0, 5);
  const num = (name, label, step = 1, hint = '') => field(label + (hint ? ` <span class="muted">${hint}</span>` : ''), `<input name="${name}" data-type="number" type="number" step="${step}" value="${s[name]}">`);
  el.innerHTML = `
    <div class="page-head"><div><h1>Settings</h1><div class="muted">Limits used for findings and top-up checks</div></div></div>
    <div class="grid two">
      <div class="card"><h2>Checks &amp; limits</h2><div class="form" id="sf">
        ${num('odometerGpsTolerancePct', 'Odometer vs GPS difference allowed', 1, '%')}
        ${num('spendVarianceThresholdPct', 'Bills vs trips difference before justification', 1, '%')}
        ${num('idleAlertMinutes', 'Idle alert after', 1, 'minutes')}
        ${num('gpsGapMinutes', 'GPS gap counts after', 1, 'minutes')}
        ${num('routeDetourPct', 'Detour allowed vs road route', 1, '%')}
        ${num('priceToleranceAed', 'Receipt price tolerance', 0.01, 'AED/L')}
        ${num('frequentEditPct', 'Odometer corrections flagged above', 1, '%')}
        ${num('consumptionAbovePct', 'High consumption flagged above', 1, '%')}
        ${num('earlyTopUpRemainingPct', 'Early top-up if card still has more than', 1, '% of last load')}
        ${num('minVarianceAed', 'Ignore money differences below', 1, 'AED')}
        ${num('minOdometerGapKm', 'Ignore odometer vs GPS differences below', 0.5, 'km')}
        ${num('minFillLitresToCheck', 'Ignore small fills below', 1, 'litres')}
        ${num('speedLimitKmh', 'Speed shown as “above limit” over', 5, 'km/h')}
        <label class="check full"><input type="checkbox" name="notifyManagersOnSync" ${s.notifyManagersOnSync ? 'checked' : ''}> Notify direct managers each time an employee’s phone sends new trips or bills</label>
        ${field('Work day starts', `<input name="workDayStart" type="time" value="${hhmm(s.workDayStart)}">`)}
        ${field('Work day ends', `<input name="workDayEnd" type="time" value="${hhmm(s.workDayEnd)}">`)}
        <div class="field full"><span>Weekend days</span><div style="display:flex;gap:12px;flex-wrap:wrap">${days.map((d) => `<label class="check"><input type="checkbox" data-day="${d}" ${(s.weekendDays || []).includes(d) ? 'checked' : ''}> ${d.slice(0, 3)}</label>`).join('')}</div></div>
        ${field('Server addresses for the phone app (one per line, office first)', `<textarea id="addr">${esc((s.serverAddresses || []).join('\n'))}</textarea>`, 'full')}
        <div class="full">${isRole('Admin') ? '<button class="primary" id="save">Save settings</button>' : '<span class="muted">Only Admin can change settings.</span>'}</div>
      </div></div>
      <div>
        ${isRole('Admin') ? `<div class="card"><h2>Branding</h2>
          <div class="brand-preview">${brandLogo('preview-logo') || '<div class="no-logo">No logo yet</div>'}<div><b>${esc(S.brand.organizationName)}</b><div class="small muted">${esc(S.brand.copyright)}</div></div></div>
          <div class="form" id="bf" style="margin-top:12px">
            ${field('Organisation name', `<input name="organizationName" value="${esc(S.brand.organizationName)}">`, 'full')}
            <div class="field full"><span>Logo (PNG with transparent background works best)</span><input type="file" id="logo" accept=".png,.jpg,.jpeg,.svg,.webp"></div>
            <div class="full"><button class="primary" id="saveBrand">Save branding</button></div></div>
          <p class="small muted" style="margin-top:10px">Shown on the login page, the dashboard and printed reports. The developer credit (${DEVELOPER}) is part of the software.</p></div>` : ''}
        ${isRole('Admin') ? `<div class="card"><h2>Demo data</h2>
          <p class="muted">Fill the dashboard with 6 sample drivers, a manager, cars, cards, this month’s trips with GPS routes, fuel bills and top-up requests, including some planted problems, so you can try every screen before the mobile app is ready.</p>
          <p class="small muted">Demo logins (password <b>Demo@1234</b>): staff <b>DEMO-001</b>…<b>DEMO-006</b>, direct manager <b>DEMO-M01</b>, procurement manager <b>DEMO-PM1</b>, procurement <b>DEMO-P01</b>.</p>
          ${demo.exists ? '<div class="notice" style="margin-bottom:12px">Demo data is loaded.</div><button class="danger" id="demoDel">Remove all demo data</button>'
                       : '<button class="primary" id="demoAdd">Create demo data</button>'}</div>` : ''}
        <div class="card"><h2>About</h2><dl class="kv small"><dt>Dashboard</dt><dd>v0.5</dd><dt>Developed by</dt><dd>${DEVELOPER}</dd><dt>API</dt><dd><a href="/swagger" target="_blank">Swagger</a></dd><dt>Health</dt><dd id="health">…</dd></dl></div>
      </div>
    </div>`;
  api('/api/health').then((h) => ($('#health').textContent = `OK · server v${h.version}`)).catch(() => ($('#health').textContent = 'not reachable'));
  if ($('#saveBrand')) $('#saveBrand').onclick = async () => {
    const fd = new FormData();
    fd.append('organizationName', readForm($('#bf')).organizationName);
    const file = $('#logo').files[0]; if (file) fd.append('logo', file);
    try { await api('/api/branding', { method: 'POST', form: fd }); await loadBranding(); toast('Branding saved', 'ok'); route(); } catch (e) { fail(e); }
  };
  if ($('#save')) $('#save').onclick = async () => {
    const f = readForm($('#sf'));
    const body = { ...s, ...f,
      workDayStart: f.workDayStart + ':00', workDayEnd: f.workDayEnd + ':00',
      weekendDays: $$('[data-day]', el).filter((c) => c.checked).map((c) => c.dataset.day),
      serverAddresses: $('#addr').value.split('\n').map((x) => x.trim()).filter(Boolean) };
    try { await api('/api/admin/settings', { method: 'PUT', body }); toast('Settings saved', 'ok'); } catch (e) { fail(e); }
  };
  const demoAction = (method, btn, confirmText) => async () => {
    if (confirmText && !confirm(confirmText)) return;
    btn.disabled = true; btn.innerHTML = '<span class="spin"></span> Working… (up to a minute)';
    try { const r = await api('/api/admin/demo-data', { method }); S.people = null; toast(r.message, 'ok'); route(); }
    catch (e) { fail(e); btn.disabled = false; }
  };
  if ($('#demoAdd')) $('#demoAdd').onclick = demoAction('POST', $('#demoAdd'));
  if ($('#demoDel')) $('#demoDel').onclick = demoAction('DELETE', $('#demoDel'), 'Remove all demo staff, cars, cards, trips and bills? Your real data is not touched.');
}

// =====================================================================
// Start
// =====================================================================
loadBranding().then(route);
setInterval(() => { if (S.access && $('#bell')) refreshCounters(); }, 60000);
