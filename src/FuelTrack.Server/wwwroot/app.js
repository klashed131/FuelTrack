/* FuelTrack dashboard — plain JavaScript, no build step. Served by the FuelTrack server from wwwroot. */
'use strict';
// v0.18.0 (asked by Faraz Moula, 1 Jan 2027): every setting lives in Tarahum Nexus Settings. Nexus shows the Logistics
// settings cards (and the Problems page) itself: ?nxembed=settings&sec=ai,pilot  - nothing else around them.
const NX_Q = new URLSearchParams(location.search);
const NX_EMBED = NX_Q.get('nxembed') || '';
// v0.20.0 (asked by Faraz Moula): ?nxembed=ai is Tarahum AI alone - exactly the Logistics assistant - shown over Tarahum BMS and
// Tarahum Nexus (the page around it shows only the part of this window the chat uses)
if (NX_EMBED === 'performance' || NX_EMBED === 'appraisals') document.documentElement.classList.add('nx-full');   // v0.20.2: a whole page inside Nexus (keeps its title)
if (NX_EMBED === 'ai') {
  document.documentElement.classList.add('nx-ai-host');
  const st = document.createElement('style');
  st.textContent = 'html.nx-ai-host,html.nx-ai-host body{background:transparent!important;min-height:0!important;overflow:hidden!important}'
    + 'html.nx-ai-host #app{visibility:hidden!important}html.nx-ai-host #taiBtn,html.nx-ai-host #taiPop,html.nx-ai-host #taiPanel,html.nx-ai-host #taiLiveOv,html.nx-ai-host .modal-back,html.nx-ai-host #toasts,html.nx-ai-host .doc-view{visibility:visible!important}';
  document.head.appendChild(st);
} else if (NX_EMBED) {
  document.documentElement.classList.add('nx-embed');
  const st = document.createElement('style');
  st.textContent = 'html.nx-embed .side,html.nx-embed .side-shade,html.nx-embed .topbar,html.nx-embed .app-foot,html.nx-embed .page-head>div:first-child,html.nx-embed #probBanner,html.nx-embed .nexus-home,html.nx-embed .print-only,html.nx-embed #taiBtn,html.nx-embed #taiPop,html.nx-embed #taiPanel,html.nx-embed .tai-btn,html.nx-embed .tai-pop,html.nx-embed #pilotBanner,html.nx-embed .pilot-banner,html.nx-embed #tourBtn{display:none!important}'
    + 'html.nx-embed.nx-full .page-head>div:first-child{display:block!important}'
    + 'html.nx-embed,html.nx-embed body{background:transparent!important;min-height:0!important}html.nx-embed .shell{display:block!important;min-height:0!important}html.nx-embed .main{margin:0!important;padding:0!important;min-height:0!important}'
    + 'html.nx-embed .content{padding:2px 2px 8px!important;max-width:none!important}html.nx-embed .page-head{margin:0 0 10px!important;min-height:0!important}html.nx-embed .grid.two{grid-template-columns:minmax(0,1fr)!important}';
  document.head.appendChild(st);
  const tell = () => { try { const c = document.getElementById('content'); parent.postMessage({ nxh: Math.ceil(c ? c.getBoundingClientRect().bottom + window.scrollY + 12 : document.documentElement.scrollHeight), nxid: NX_Q.get('nxid') || '' }, location.origin); } catch { /* ignore */ } };
  new ResizeObserver(tell).observe(document.documentElement); setInterval(tell, 1500);
}

// =====================================================================
// Core: state, API, formatting, UI helpers
// =====================================================================
// "Remember me": kept in localStorage (stays after closing the browser); otherwise sessionStorage (until the tab closes).
const authStore = () => (localStorage.getItem('ft_remember') === '0' ? sessionStorage : localStorage);
const S = {
  access: authStore().getItem('ft_access'),
  refresh: authStore().getItem('ft_refresh'),
  me: JSON.parse(authStore().getItem('ft_me') || 'null'),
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
  authStore().setItem('ft_access', S.access); authStore().setItem('ft_refresh', S.refresh);
}
function logout() {
  S.access = S.refresh = S.me = null; S.people = null; S.onb = null; S.tourShown = false;
  ['ft_access', 'ft_refresh', 'ft_me', 'ft_card_later'].forEach((k) => { localStorage.removeItem(k); sessionStorage.removeItem(k); });
  fetch('/api/nexus-home/session', { method: 'DELETE' }).catch(() => {});   // v0.17.88: signs out of Tarahum Nexus too
  if (location.pathname.startsWith('/logistics')) { location.href = '/nexus'; return; }   // v0.17.91: back to the Nexus sign-in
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

// v0.17.86 (asked 31 Dec 2026): pages ready before they are opened - the screens each person opens most are fetched in the
// background after sign-in (and every 3 minutes), so opening them shows at once. A prefetched answer is used once, within 90 s;
// any change (save, delete) throws the prefetched answers away.
const PF = new Map();
function pfNote(path) {
  try { const m = JSON.parse(localStorage.getItem('tl-pf') || '{}'); const e = m[path] || { n: 0 }; e.n++; e.t = Date.now(); m[path] = e;
    const keep = Object.entries(m).sort((a, b) => b[1].n - a[1].n).slice(0, 40); localStorage.setItem('tl-pf', JSON.stringify(Object.fromEntries(keep))); } catch { }
}
function prefetchPages() {
  if (!S.access || document.hidden) return;
  let m = {}; try { m = JSON.parse(localStorage.getItem('tl-pf') || '{}'); } catch { }
  const old = Date.now() - 14 * 864e5;
  Object.entries(m).filter(([, e]) => e.t > old).sort((a, b) => b[1].n - a[1].n).slice(0, 15).map(([p]) => p)
    .filter((p) => !/\/(live|map|ping|notifications|unread|photo|file|thumb|export|pdf|excel|download)/i.test(p))
    .forEach((p, i) => setTimeout(() => { if (PF.has(p)) return; const pr = apiNet(p).catch(() => null); PF.set(p, { t: Date.now(), pr }); }, 300 * i));
}
window.addEventListener('load', () => { setTimeout(prefetchPages, 1500); setInterval(prefetchPages, 180000); });
async function api(path, opts = {}) {
  const method = opts.method || 'GET';
  if (method !== 'GET') PF.clear();
  else if (!opts.raw && path.startsWith('/api/') && !path.startsWith('/api/auth')) {
    pfNote(path);
    const hit = PF.get(path);
    if (hit) { PF.delete(path); if (Date.now() - hit.t < 90000) { const v = await hit.pr; if (v != null) return v; } }
  }
  return apiNet(path, opts);
}
async function apiNet(path, { method = 'GET', body, raw = false, form } = {}) {
  const send = () => {
    const opt = { method, headers: { 'X-Lang': LANG } };
    if (S.access) opt.headers.Authorization = 'Bearer ' + S.access;
    if (form) opt.body = form;
    else if (body !== undefined) { opt.headers['Content-Type'] = 'application/json'; opt.body = JSON.stringify(body); }
    return fetch(path, opt);
  };
  let r = await send();
  // 401 = sign-in expired; 403 = the sign-in may carry an old role (e.g. just made admin / super user): refresh and retry once
  if ((r.status === 401 || r.status === 403) && S.refresh && !path.startsWith('/api/auth/')) {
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
const fmtDate = (s) => { const d = toDate(s); return d ? d.toLocaleDateString(LOCALE, { timeZone: TZ, day: '2-digit', month: 'short', year: 'numeric' }) : '—'; };
const fmtDT = (s) => { const d = toDate(s); return d ? d.toLocaleString(LOCALE, { timeZone: TZ, day: '2-digit', month: 'short', hour: '2-digit', minute: '2-digit', hour12: false }) : '—'; };
const fmtTime = (s) => { const d = toDate(s); return d ? d.toLocaleTimeString(LOCALE, { timeZone: TZ, hour: '2-digit', minute: '2-digit', hour12: false }) : '—'; };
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
const monthLabel = (ym) => { const [y, m] = ym.split('-').map(Number); return new Date(Date.UTC(y, m - 1, 15)).toLocaleDateString(LOCALE, { month: 'long', year: 'numeric', timeZone: 'UTC' }); };

// ----- numbers -----
const n0 = (v) => (v == null ? '—' : Number(v).toLocaleString('en-US', { maximumFractionDigits: 0 }));
const n1 = (v) => (v == null ? '—' : Number(v).toLocaleString('en-US', { minimumFractionDigits: 1, maximumFractionDigits: 1 }));
const aed = (v) => (v == null ? '—' : Number(v).toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 }));
const pct = (v) => (v == null ? '—' : `<span class="${v > 0 ? 'pos' : 'neg'}">${v > 0 ? '+' : ''}${Number(v).toFixed(0)}%</span>`);

// ----- labels -----
const GRADES = { EPlus91: 'E-Plus 91', Special95: 'Special 95', Super98: 'Super 98', Diesel: 'Diesel' };
const ROLES = ['Employee', 'Manager', 'ProcurementManager', 'Procurement', 'Finance', 'Admin', 'Developer'];
const FLEET_ROLE = { Driver: 'Fleet driver', Helper: 'Fleet helper', Supervisor: 'Fleet supervisor' };
const ROLE_LABEL = { Employee: 'Staff', Manager: 'Direct manager', ProcurementManager: 'Procurement manager', Procurement: 'Procurement (processes top-ups)', Finance: 'Finance (view)', Admin: 'Admin', Developer: 'Developer (super user)' };
const FLAG_NAMES = {
  OdometerGpsMismatch: 'Odometer ≠ GPS', OdometerWentBackwards: 'Odometer went backwards', GpsGap: 'GPS gap', MockLocation: 'Fake GPS',
  OutsideWorkHours: 'After hours', WeekendTrip: 'Weekend trip', TripAutoEnded: 'Auto-ended', OdometerEdited: 'Odometer corrected',
  RouteDetour: 'Detour', LowOcrConfidence: 'Unclear photo', DuplicateReceipt: 'Duplicate receipt', OverTankCapacity: 'More than tank',
  FuelGradeMismatch: 'Wrong fuel grade', PriceMismatch: 'Price mismatch', NoTripsAroundFill: 'No trips around fill',
  ReceiptEdited: 'Receipt corrected', ReceiptMathMismatch: 'Totals don’t add up', ReceiptVehicleMismatch: 'Receipt for another vehicle', ReceiptCustomerMismatch: 'Not a Tarahum card', ReceiptDetailsMismatch: 'Photo differs from bill', FrequentOdometerEdits: 'Frequent corrections',
  AiOdometerDiffers: '✦ Tarahum AI: odometer differs', AiPhotoSuspicious: '✦ Tarahum AI: suspicious photo', AiReceiptDiffers: '✦ Tarahum AI: bill differs',
  AiNotFuelReceipt: '✦ Tarahum AI: not a fuel receipt', AiRegistrationDiffers: '✦ Tarahum AI: registration differs',
  ConsumptionAboveNormal: 'High consumption', SpendAboveExpected: 'Spend above expected', EarlyTopUpRequest: 'Early top-up', FuelPriceMissing: 'Price missing',
};
const aiOdo = (st, km) => st === 'Match' ? `<span class="chip ok">✓ ${tr('Photo matches')}</span>` : st === 'Differs' ? `<span class="chip warn">${tr('Reads')} ${n0(km)} km</span>`
  : st === 'Suspicious' ? `<span class="chip bad">${tr('Photo of a screen or printout?')}</span>` : `<span class="chip info">${tr('Could not read the photo')}</span>`;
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
/** Fuel account tiles: Tarahum fuel in the car (with a gauge) and card fuel used for non-work driving. */
function fuelTiles(a) {
  const pctFull = a.tankLitres ? Math.max(0, Math.min(100, (a.inCarLitres / a.tankLitres) * 100)) : 0;
  return `<div class="tile"><div class="label">Tarahum fuel in car (est.)</div><div class="value">${n1(a.inCarLitres)} <small>L</small></div>
      <div class="gauge"><span style="width:${pctFull.toFixed(0)}%"></span></div>
      <div class="sub">≈ ${n0(a.workKmLeft)} km of work driving · full tank ${n0(a.tankLitres)} L ≈ ${n0(a.fullTankRangeKm)} km at ${n1(a.lPer100Km)} L/100 km</div></div>
    <div class="tile ${a.nonWorkAed > 50 ? 'bad' : 'ok'}"><div class="label">Non-work fuel (est.)</div><div class="value">${n1(a.nonWorkLitres)} <small>L</small></div>
      <div class="sub">${aed(a.nonWorkAed)} AED of card fuel used outside work trips and not paid back${a.repaidLitres ? ` · ${n1(a.repaidLitres)} L ${tr('paid back from own pocket')}` : ''}</div></div>
    ${a.personalInCarLitres || a.personalFilledLitres ? `<div class="tile info"><div class="label">Own fuel in car (est.)</div><div class="value">${n1(a.personalInCarLitres)} <small>L</small></div>
      <div class="sub">${n1(a.personalFilledLitres)} L ${tr('paid from own pocket')} · ${n1(a.personalUsedLitres)} L ${tr('used for personal driving')}</div></div>` : ''}`;
}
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

/** Loads protected photos (needs the login token, so a plain <img src> can't be used).
 *  v0.14.6: each photo is fetched once and kept (several items share one photo), at most 4 at a time, with one retry,
 *  so long lists also load inside the phone app. */
const PHOTO_CACHE = new Map();
let photoBusy = 0; const photoWait = [];
/** v0.15.1: 6 at a time; first = jump the queue (the photo the person opened) */
function photoUrl(src, first = false) {
  if (PHOTO_CACHE.has(src)) return PHOTO_CACHE.get(src);
  const p = new Promise((resolve, reject) => {
    const run = async () => {
      photoBusy++;
      try {
        let r;
        try { r = await api(src, { raw: true }); } catch { await new Promise((w) => setTimeout(w, 800)); r = await api(src, { raw: true }); }
        resolve(URL.createObjectURL(await r.blob()));
      } catch (e) { PHOTO_CACHE.delete(src); reject(e); }
      finally { photoBusy--; const nx = photoWait.shift(); if (nx) nx(); }
    };
    if (photoBusy < 4) run(); /* v0.15.5: 4, so buttons and pages always have a free connection */ else if (first) photoWait.unshift(run); else photoWait.push(run);
  });
  PHOTO_CACHE.set(src, p);
  return p;
}
/** v0.15.1: a photo is fetched only when it comes near the screen, so a list of thousands stays fast */
const photoSeen = 'IntersectionObserver' in window ? new IntersectionObserver((es) => es.forEach((e) => {
  if (!e.isIntersecting) return; photoSeen.unobserve(e.target); showPhoto(e.target);
}), { rootMargin: '400px' }) : null;
async function showPhoto(img) {
  const src = img.dataset.full;
  img.classList.add('ph-loading');
  try { img.src = await photoUrl(src); }
  catch { img.alt = 'No photo yet'; img.title = 'Photo not uploaded yet'; img.classList.add('ph-none'); }
  finally { img.classList.remove('ph-loading'); }
}
function loadPhotos(root = document) {
  $$('img[data-src]', root).forEach((img) => {
    const src = img.dataset.src; img.removeAttribute('data-src'); img.dataset.full = src;
    img.classList.add('ph-loading');
    if (photoSeen) photoSeen.observe(img); else showPhoto(img);
  });
}

/** v0.14.6: full-screen photo viewer with previous / next (buttons, swipe, arrow keys) and a caption per photo.
 *  list: [{ src, cap, sub }] */
function openGallery(list, start = 0) {
  if (!list.length) return;
  let i = Math.max(0, Math.min(start, list.length - 1));
  const g = document.createElement('div');
  g.className = 'gal';
  let whole = false;   // v0.15.2: an item cut out of a shared photo can show the whole photo for context
  g.innerHTML = `<div class="gal-top"><span class="gal-n"></span><span style="flex:1"></span><button class="gal-whole sm">${tr('Whole photo')}</button><button class="gal-x" aria-label="Close">✕</button></div>
    <div class="gal-stage"><button class="gal-nav prev" aria-label="Previous">‹</button><div class="gal-img"><img alt=""><span class="spin"></span></div><button class="gal-nav next" aria-label="Next">›</button></div>
    <div class="gal-cap"><b></b><div></div></div>
    <div class="gal-strip">${list.map((x, k) => `<button data-k="${k}"><img data-src="${esc(x.src)}${x.src.includes('/photo/item/') ? '?thumb=1' : ''}" alt=""></button>`).join('')}</div>`;
  document.body.appendChild(g);
  const img = $('.gal-img img', g), spin = $('.gal-img .spin', g);
  loadPhotos($('.gal-strip', g));
  const show = async () => {
    const x = list[i];
    const wb = $('.gal-whole', g); wb.style.display = x.crop ? '' : 'none'; wb.textContent = tr(whole ? 'This item' : 'Whole photo');
    const src = x.crop && whole ? x.src + '?whole=1' : x.src;
    $('.gal-n', g).textContent = `${i + 1} / ${list.length}`;
    $('.gal-cap b', g).textContent = x.cap || ''; $('.gal-cap div', g).textContent = x.sub || '';
    $('.prev', g).disabled = i === 0; $('.next', g).disabled = i === list.length - 1;
    $$('.gal-strip button', g).forEach((b) => b.classList.toggle('on', +b.dataset.k === i));
    $(`.gal-strip button[data-k="${i}"]`, g)?.scrollIntoView({ block: 'nearest', inline: 'center' });
    spin.style.display = ''; img.style.opacity = .25;
    const want = i;
    try { const u = await photoUrl(src, true); if (want === i) { img.src = u; img.style.opacity = 1; } } catch { if (want === i) img.alt = tr('No photo yet'); }
    finally { if (want === i) spin.style.display = 'none'; }
    [i - 1, i + 1].filter((k) => k >= 0 && k < list.length).forEach((k) => photoUrl(list[k].src).catch(() => {}));   // next ones ready
  };
  const go = (d) => { const n = i + d; if (n >= 0 && n < list.length) { i = n; show(); } };
  const close = () => { g.remove(); document.removeEventListener('keydown', key); };
  const key = (e) => { if (e.key === 'Escape') close(); else if (e.key === 'ArrowRight') go(document.dir === 'rtl' ? -1 : 1); else if (e.key === 'ArrowLeft') go(document.dir === 'rtl' ? 1 : -1); };
  document.addEventListener('keydown', key);
  $('.gal-x', g).onclick = close;
  $('.gal-whole', g).onclick = () => { whole = !whole; show(); };
  $('.prev', g).onclick = () => go(-1); $('.next', g).onclick = () => go(1);
  $$('.gal-strip button', g).forEach((b) => b.onclick = () => { i = +b.dataset.k; show(); });
  g.addEventListener('click', (e) => { if (e.target === g || e.target.classList.contains('gal-stage')) close(); });
  let x0 = null, y0 = null;
  const st = $('.gal-stage', g);
  st.addEventListener('touchstart', (e) => { x0 = e.touches[0].clientX; y0 = e.touches[0].clientY; }, { passive: true });
  st.addEventListener('touchend', (e) => {
    if (x0 == null) return;
    const dx = e.changedTouches[0].clientX - x0, dy = e.changedTouches[0].clientY - y0; x0 = null;
    if (Math.abs(dx) > 45 && Math.abs(dx) > Math.abs(dy)) go((dx < 0 ? 1 : -1) * (document.dir === 'rtl' ? -1 : 1));
    else if (dy > 90 && Math.abs(dy) > Math.abs(dx)) close();
  });
  show();
}

async function download(path, filename) {
  try {
    const r = await api(path, { raw: true });
    const url = URL.createObjectURL(await r.blob());
    const a = document.createElement('a'); a.href = url; a.download = filename; a.click();
    setTimeout(() => URL.revokeObjectURL(url), 2000);
  } catch (e) { fail(e); }
}

// =====================================================================
// v0.13.27: every report and document opens in a popup on the same page, with PDF and Excel downloads
// =====================================================================
function saveBlob(blob, name) {
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a'); a.href = url; a.download = String(name).replace(/[\\/:*?"<>|]/g, '-').replace(/\s+/g, ' ').trim();
  document.body.appendChild(a); a.click(); a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 4000);
}
async function fetchBlob(path, opts = {}) { const r = await api(path, { raw: true, ...opts }); return r.blob(); }
/** A document model (title, tiles, sections of tables) → the Tarahum page, PDF or Excel, made by the server. */
async function exportModel(model, format) { return fetchBlob('/api/export?format=' + format, { method: 'POST', body: model }); }
const modelPdf = (m) => pdfOr(() => exportModel(m, 'pdf'), () => exportModel(m, 'html'));
/**
 * v0.13.27: when the server cannot print (no working Edge / Chrome there, e.g. when it runs as a Windows service),
 * the PDF is made here in the browser from the same report page, so the download always works.
 */
const PDF_LIB_URL = 'https://cdnjs.cloudflare.com/ajax/libs/html2pdf.js/0.10.1/html2pdf.bundle.min.js';
async function clientPdf(html) {
  // the page is drawn inside its own hidden frame, with the PDF maker loaded in that frame (so nothing of the portal mixes in)
  const frame = document.createElement('iframe');
  frame.style.cssText = 'position:fixed;left:-10000px;top:0;width:794px;height:1123px;border:0';
  document.body.appendChild(frame);
  try {
    const doc = frame.contentDocument;
    doc.open();
    doc.write(html.replace(/<script[\s\S]*?<\/script>/gi, '').replace('</head>', '<style>@media screen{html{background:#fff!important}body{max-width:none!important;width:auto!important;min-width:0!important;margin:0!important;padding:0 4px!important;box-shadow:none!important;border-radius:0!important}}.wm{display:none!important}tr,.tile,h2{page-break-inside:avoid}</style></head>'));
    doc.close();
    const w = frame.contentWindow;
    // Arabic: each word gets its own box, so the PDF maker keeps the spaces the browser laid out between words
    if (doc.documentElement.dir === 'rtl' || /[\u0600-\u06FF]/.test(doc.body.textContent)) {
      const walker = doc.createTreeWalker(doc.body, NodeFilter.SHOW_TEXT);
      const nodes = [], latin = [];
      while (walker.nextNode()) {
        const v = walker.currentNode.nodeValue;
        if (!/\s/.test(v.trim())) continue;
        if (/[\u0600-\u06FF]/.test(v)) nodes.push(walker.currentNode); else if (doc.documentElement.dir === 'rtl') latin.push(walker.currentNode);
      }
      // numbers and English inside Arabic pages keep their own left-to-right order (e.g. "3 / 4")
      latin.forEach((n) => { const sp = doc.createElement('span'); sp.style.cssText = 'display:inline-block;direction:ltr;unicode-bidi:isolate'; sp.textContent = n.nodeValue.trim(); n.parentNode.replaceChild(sp, n); });
      nodes.forEach((n) => {
        const f = doc.createDocumentFragment();
        n.nodeValue.split(/(\s+)/).forEach((part) => {
          if (!part) return;
          if (/^\s+$/.test(part)) f.appendChild(doc.createTextNode(' '));
          else { const sp = doc.createElement('span'); sp.style.display = 'inline-block'; sp.textContent = part; f.appendChild(sp); }
        });
        n.parentNode.replaceChild(f, n);
      });
    }
    await new Promise((ok, no) => { const sc = doc.createElement('script'); sc.src = PDF_LIB_URL; sc.onload = ok; sc.onerror = () => no(new Error('The PDF maker could not be loaded. Check the internet connection.')); doc.head.appendChild(sc); });
    await Promise.all([...doc.images].map((im) => (im.complete ? 0 : new Promise((r) => { im.onload = im.onerror = r; }))));
    if (doc.fonts?.ready) await doc.fonts.ready;
    // the settings are made inside the frame (its own arrays and objects), as the PDF maker checks them there
    const opts = w.JSON.parse(JSON.stringify({ margin: [10, 9, 12, 9], image: { type: 'jpeg', quality: 0.9 }, html2canvas: { scale: 2, backgroundColor: '#ffffff', windowWidth: 794 },
      jsPDF: { unit: 'mm', format: 'a4', orientation: 'portrait' }, pagebreak: { mode: ['css', 'legacy'], avoid: ['tr', '.tile', 'h2'] } }));
    const pdf = await w.html2pdf().set(opts).from(doc.body).toPdf().get('pdf');
    // the Tarahum watermark in the middle of every page
    const wm = doc.querySelector('img.wm');
    if (wm?.src && wm.naturalWidth) {
      const ww = 120, wh = ww * wm.naturalHeight / wm.naturalWidth;
      for (let i = 1; i <= pdf.getNumberOfPages(); i++) {
        pdf.setPage(i);
        try { pdf.setGState(new pdf.GState({ opacity: 0.07 })); } catch { /* old viewer: no transparency */ }
        pdf.addImage(wm.src, 'PNG', (210 - ww) / 2, (297 - wh) / 2, ww, wh, 'wm', 'FAST');
        try { pdf.setGState(new pdf.GState({ opacity: 1 })); } catch { /* ignore */ }
      }
    }
    const out = pdf.output('blob');
    return new Blob([await out.arrayBuffer()], { type: 'application/pdf' });
  } finally { frame.remove(); }
}
/** The server's PDF, or - when the server cannot print - the same page turned into a PDF here. */
async function pdfOr(serverPdf, pageHtml) {
  try { return await serverPdf(); }
  catch (e) {
    if (e.status !== 503) throw e;
    const src = await pageHtml();
    return clientPdf(typeof src === 'string' ? src : await src.text());
  }
}

async function runBusy(btn, fn) {
  const label = btn?.innerHTML;
  if (btn) { btn.disabled = true; btn.innerHTML = '<span class="spin"></span>'; }
  try { await fn(); } catch (e) { fail(e); }
  if (btn) { btn.disabled = false; btn.innerHTML = label; }
}
const DL_ICON = '<svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 4v11m0 0-4-4m4 4 4-4M5 20h14"/></svg>';

/**
 * The popup: view(lang) → { url } (a page from the server), { html }, or { blob } (PDF or picture);
 * pdf(lang) / xlsx(lang) → { blob, name } (leave out to hide the button); langs: show the English / عربي switch.
 */
function docView({ title, view, pdf, xlsx, langs = false, lang, pdfLabel = 'PDF' }) {
  let cur = lang || (LANG === 'ar' ? 'ar' : 'en');
  const back = document.createElement('div');
  back.className = 'modal-back fx-rep-back';
  back.innerHTML = `<div class="fx-rep" role="dialog" aria-label="${esc(title)}"><header>
      ${langs ? `<div class="fx-seg"><button data-l="en">English</button><button data-l="ar">عربي</button></div>` : `<b class="fx-rep-t">${esc(title)}</b>`}
      <span class="fx-grow"></span>
      ${pdf ? `<button class="fx-b pri" data-dl="pdf">${DL_ICON} ${esc(pdfLabel)}</button>` : ''}${xlsx ? `<button class="fx-b xl" data-dl="xlsx">${DL_ICON} Excel</button>` : ''}
      <button class="fx-x" data-x aria-label="${esc(tr('Close'))}">✕</button></header>
    <div class="fx-rep-body"><div class="fx-loading"><span class="spin"></span></div></div></div>`;
  document.body.appendChild(back);
  const urls = [];
  const close = () => { back.remove(); document.removeEventListener('keydown', key); urls.forEach((u) => URL.revokeObjectURL(u)); };
  const key = (e) => { if (e.key === 'Escape') close(); };
  document.addEventListener('keydown', key);
  back.addEventListener('mousedown', (e) => { if (e.target === back) close(); });
  $('[data-x]', back).onclick = close;
  const show = async () => {
    $$('[data-l]', back).forEach((b) => b.classList.toggle('on', b.dataset.l === cur));
    const body = $('.fx-rep-body', back);
    body.innerHTML = '<div class="fx-loading"><span class="spin"></span></div>';
    try {
      const v = await view(cur);
      let blob = v.blob;
      if (v.url) blob = await fetchBlob(v.url);
      if (v.html != null) blob = new Blob([v.html], { type: 'text/html' });
      if (blob.type.startsWith('text/html')) blob = new Blob([await blob.text()], { type: 'text/html' });
      const url = URL.createObjectURL(blob); urls.push(url);
      body.innerHTML = blob.type.startsWith('image/') ? `<div class="fx-rep-img"><img src="${url}" alt=""></div>` : `<iframe title="${esc(title)}" src="${url}"></iframe>`;
    } catch (e) { body.innerHTML = `<div class="empty">${esc(e.message || tr('The report could not be opened.'))}</div>`; }
  };
  $$('[data-l]', back).forEach((b) => b.onclick = () => { cur = b.dataset.l; show(); });
  $$('[data-dl]', back).forEach((b) => b.onclick = () => runBusy(b, async () => {
    const r = await (b.dataset.dl === 'pdf' ? pdf : xlsx)(cur);
    saveBlob(r.blob, r.name);
  }));
  show();
  return { close };
}

/** v0.13.27: a stored document (PDF or photo) opens in the popup, with a download of the original file. */
function openDocument(path, title) {
  let kept = null;
  return docView({ title, view: async () => { kept = await fetchBlob(path); return { blob: kept }; },
    pdfLabel: tr('Download'), pdf: async () => { const b = kept || await fetchBlob(path); return { blob: b, name: `${title}.${b.type.includes('pdf') ? 'pdf' : b.type.includes('png') ? 'png' : 'jpg'}` }; } });
}
/** Replaces an old "Download CSV" button with View · PDF · Excel for a table the page builds as a document model. */
function exportButtons(btn, getModel) {
  if (!btn) return;
  const box = document.createElement('span');
  box.className = 'fx-btns exp-btns';
  box.innerHTML = `<button class="fx-b" data-e="view">${tr('View')}</button><button class="fx-b pri" data-e="pdf">${DL_ICON} PDF</button><button class="fx-b xl" data-e="xlsx">${DL_ICON} Excel</button>`;
  btn.replaceWith(box);
  const name = (m) => (m.fileName || m.title);
  let cache = null;
  const model = async () => (cache ||= await getModel());
  $('[data-e="view"]', box).onclick = (e) => runBusy(e.currentTarget, async () => { const m0 = await model(); docView({ title: m0.title,
    view: async () => ({ blob: await exportModel(await model(), 'html') }),
    pdf: async () => { const m = await model(); return { blob: await modelPdf(m), name: name(m) + '.pdf' }; },
    xlsx: async () => { const m = await model(); return { blob: await exportModel(m, 'xlsx'), name: name(m) + '.xlsx' }; } }); });
  $('[data-e="pdf"]', box).onclick = (e) => runBusy(e.currentTarget, async () => { const m = await model(); saveBlob(await modelPdf(m), name(m) + '.pdf'); });
  $('[data-e="xlsx"]', box).onclick = (e) => runBusy(e.currentTarget, async () => { const m = await model(); saveBlob(await exportModel(m, 'xlsx'), name(m) + '.xlsx'); });
}

/** A CSV file from the server → document model (numbers detected per column). */
function csvModel(text, title, subtitle) {
  const rows = []; let row = [], cell = '', q = false;
  text = text.replace(/^\ufeff/, '');
  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    if (q) { if (ch === '"' && text[i + 1] === '"') { cell += '"'; i++; } else if (ch === '"') q = false; else cell += ch; }
    else if (ch === '"') q = true; else if (ch === ',') { row.push(cell); cell = ''; }
    else if (ch === '\n' || ch === '\r') { if (ch === '\r' && text[i + 1] === '\n') i++; row.push(cell); rows.push(row); row = []; cell = ''; }
    else cell += ch;
  }
  if (cell || row.length) { row.push(cell); rows.push(row); }
  const [head = [], ...body] = rows.filter((r) => r.some((c) => c !== ''));
  const isNum = (x) => x !== '' && !isNaN(Number(x));
  const fmts = head.map((_, i) => (body.some((r) => r[i] !== '' && r[i] != null) && body.every((r) => r[i] == null || r[i] === '' || isNum(r[i])) ? (body.some((r) => String(r[i]).includes('.')) ? 'aed' : 'int') : 'text'));
  return tableModel(title, subtitle, head.map((h, i) => [h, fmts[i]]), body.map((r) => head.map((_, i) => (fmts[i] !== 'text' && isNum(r[i]) ? Number(r[i]) : r[i] ?? ''))));
}

/** A simple table → document model. cols: [header, format] with format text | int | dec1 | aed. */
function tableModel(title, subtitle, cols, rows, extra = {}) {
  const ok = (v) => (v === undefined || v === '' ? null : v);
  return { title, subtitle, lang: LANG === 'ar' ? 'ar' : 'en', tiles: extra.tiles || null, fileName: extra.fileName || `${title} ${subtitle || ''}`.trim(),
    sections: [{ heading: extra.heading || '', columns: cols.map(([h, f]) => ({ h: tr(h), fmt: f || 'text' })),
      rows: rows.map((r) => ({ cells: r.cells ? r.cells.map(ok) : r.map(ok), style: r.style || null })) }, ...(extra.more || [])] };
}

const isRole = (...roles) => S.me && roles.includes(S.me.role);
const OFFICE = ['Manager', 'Finance', 'Admin', 'Procurement', 'ProcurementManager', 'Developer'];
const isDev = () => isRole('Developer') || !!(S.me && S.me.isSuperUser);   // super user: system settings
const isAdmin = () => isRole('Admin') || isDev();                            // everyone's data + setup
const canApprove = () => isRole('Manager', 'Finance', 'Admin', 'ProcurementManager', 'Procurement') || isDev();           // review trips & bills
const isOffice = () => isRole(...OFFICE);
/** Fleet planning and live view: fleet supervisor, managers, admin. */
const isFleetOffice = () => S.me?.fleetRole === 'Supervisor' || isRole('Manager') || isAdmin();                                 // sees other people's data
const isFinance = () => isRole('Finance', 'Admin', 'Developer', 'Procurement', 'ProcurementManager'); // full staff list & setup

/** Employees for filter dropdowns: full list for Finance/Admin, team from overview for Managers. */
async function getPeople() {
  if (S.people) return S.people;
  try {
    if (isAdmin()) {
      S.people = (await api('/api/admin/employees')).map((e) => ({ id: e.id, name: e.fullName, isDriver: e.isDriver, role: e.role }));
    } else if (isOffice()) {
      // managers: their own staff; procurement / finance: everyone (from the team list, not the employee records)
      S.people = (await api('/api/reports/team')).map((e) => ({ id: e.id, name: e.fullName, isDriver: e.isDriver }));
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
  warehouse: '<path d="M3 21V9l9-6 9 6v12"/><path d="M7 21v-8h10v8M7 17h10"/>',
  reports: '<path d="M4 20V10M10 20V4M16 20v-7M22 20H2"/>',
  overview: '<path d="M3 3h7v9H3zM14 3h7v5h-7zM14 12h7v9h-7zM3 16h7v5H3z"/>',
  me: '<circle cx="12" cy="8" r="4"/><path d="M4 21a8 8 0 0 1 16 0"/>',
  work: '<path d="M9 5h6M9 3h6v4H9zM6 5H5a1 1 0 0 0-1 1v14a1 1 0 0 0 1 1h14a1 1 0 0 0 1-1V6a1 1 0 0 0-1-1h-1M8 13l3 3 5-6"/>',
  upload: '<path d="M12 16V4M7 9l5-5 5 5M4 20h16"/>',
  doc: '<path d="M14 3H6v18h12V7zM14 3v4h4M9 13h6M9 17h6"/>',
  trips: '<path d="M5 17h14M6 17l1.5-6h9L18 17M7 17v2M17 17v2M8.5 11 10 7h4l1.5 4"/><circle cx="8" cy="14.5" r=".5"/><circle cx="16" cy="14.5" r=".5"/>',
  bills: '<path d="M6 3h12v18l-3-2-3 2-3-2-3 2zM9 8h6M9 12h6"/>',
  places: '<path d="M12 21s-7-6.2-7-11a7 7 0 0 1 14 0c0 4.8-7 11-7 11z"/><circle cx="12" cy="10" r="2.5"/>',
  fleet: '<path d="M2 16V7h11v9M13 10h4l3 3v3h-7"/><circle cx="6" cy="17" r="2"/><circle cx="17" cy="17" r="2"/>',
  topups: '<rect x="3" y="6" width="18" height="12" rx="2"/><path d="M3 10h18M7 15h3"/>',
  findings: '<path d="M12 3 2 20h20zM12 10v4M12 17h.01"/>',
  employees: '<circle cx="9" cy="8" r="3.5"/><path d="M2.5 20a6.5 6.5 0 0 1 13 0M16 4.5a3.5 3.5 0 0 1 0 7M18 14a5.5 5.5 0 0 1 3.5 6"/>',
  cars: '<path d="M4 16V11l2-5h12l2 5v5zM4 16v3M20 16v3M7 13h.01M17 13h.01"/>',
  cards: '<rect x="2" y="5" width="20" height="14" rx="2"/><path d="M2 10h20"/>',
  prices: '<path d="M7 20V5a1 1 0 0 1 1-1h6a1 1 0 0 1 1 1v15M5 20h12M9 9h4M15 10l3 3v4a1.5 1.5 0 0 0 3 0V9l-3-3"/>',
  problems: '<path d="M12 9v4"/><path d="M12 17h.01"/><path d="M10.3 3.9 1.8 18a2 2 0 0 0 1.7 3h17a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0z"/>',
  cleanup: '<path d="M3 6h18"/><path d="M8 6V4h8v2"/><path d="M19 6l-1 14H6L5 6"/><path d="M10 11v6M14 11v6"/>',
  settings: '<circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.8-.3 1.7 1.7 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-1.1-1.5 1.7 1.7 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.8 1.7 1.7 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.5-1.1 1.7 1.7 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.8.3H9a1.7 1.7 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 1 1.5 1.7 1.7 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.8V9a1.7 1.7 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1z"/>',
  bell: '<path d="M6 8a6 6 0 1 1 12 0c0 7 3 9 3 9H3s3-2 3-9M10.3 21a1.9 1.9 0 0 0 3.4 0"/>',
};
const icon = (k) => `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">${ICON[k] || ''}</svg>`;

const SETUP = ['Admin', 'Developer'];   // Employees, Cars, Fuel cards, Fuel prices
const NAV = [
  { id: 'me', label: 'My dashboard' },
  { id: 'work', label: 'My daily work', show: () => !!S.me?.hasJobRoles },   // v0.17.32
  { id: 'overview', label: 'Overview', roles: OFFICE },
  { id: 'trips', label: 'Trips' },
  { id: 'bills', label: 'Fuel bills' },
  { id: 'topups', label: 'Top-up requests' },
  { id: 'findings', label: 'Findings' },
  { id: 'reports', label: 'Reports' },
  { id: 'warehouse', label: 'Warehouse', show: () => isFleetOffice() },   // v0.21.6 (asked 2 Jan 2027): its own page in the side menu, before Fleet
  { id: 'fleet', label: 'Fleet', show: () => isFleetOffice() || ['Driver', 'Helper'].includes(S.me?.fleetRole) },
  { section: 'Setup', roles: SETUP, inNexus: true },   // v0.19.0: Setup is in Tarahum Nexus Settings
  { id: 'places', label: 'Places', roles: OFFICE, inNexus: true },
  { id: 'employees', label: 'Employees', roles: SETUP, inNexus: true },
  { id: 'cars', label: 'Cars', roles: SETUP, inNexus: true },
  { id: 'cards', label: 'Fuel cards', roles: SETUP, inNexus: true },
  { id: 'prices', label: 'Fuel prices', roles: SETUP, inNexus: true },
  { id: 'settings', label: 'Settings', roles: ['Developer'], inNexus: true },   // v0.18.0: in Tarahum Nexus Settings
  { id: 'cleanup', label: 'Clean data', roles: ['Developer'], inNexus: true },
  { id: 'records', label: 'All records', show: () => isDev(), inNexus: true },   // v0.17.55: super user - find, change or delete any record
  { id: 'problems', label: 'Problems', roles: ['Admin', 'Developer'], inNexus: true },
];

// =====================================================================
// Router
// =====================================================================
const ROUTES = {
  me: pageMe, work: (el) => pageWork(el), overview: pageOverview, driver: pageDriver, trips: pageTrips, trip: pageTrip, bills: pageBills, topups: pageTopUps,
  findings: pageFindings, reports: pageReports, places: pagePlaces, fleet: pageFleet, warehouse: pageWarehouse, fleetday: pageFleetDay, fleetvehicle: pageFleetVehicle, employees: pageEmployees, cars: pageCars, cards: pageCards, prices: pagePrices, settings: pageSettings, cleanup: pageCleanup, problems: pageProblems, records: (el) => pageRecords(el),
};

function parseHash() {
  const raw = location.hash.replace(/^#\/?/, '');
  const [path, qs] = raw.split('?');
  const parts = path.split('/').filter(Boolean);
  return { page: parts[0] || '', id: parts[1], q: new URLSearchParams(qs || '') };
}

async function route() {
  if (S.access && !window.__tlpf && NX_EMBED !== 'ai') { window.__tlpf = 1; setTimeout(prefetchPages, 2000); }   // v0.17.86
  if (S.access && !window.__nxs) { window.__nxs = 1; api(`/api/nexus-home/session?remember=${localStorage.getItem('ft_remember') !== '0'}`, { method: 'POST' }).catch(() => {}); }   // v0.17.88: BMS through Nexus without a second sign-in
  // Signed in without the profile (e.g. opened from the phone app, which hands over only the sign-in): load it.
  if (S.access && !S.me) {
    try {
      S.me = await api('/api/auth/me');
      authStore().setItem('ft_me', JSON.stringify(S.me));
    } catch { /* the sign-in no longer works: the login page below */ }
  }
  if (!S.access || !S.me) return renderLogin();
  // First sign-in: agreement, then car registration (onboarding.js)
  if (NX_EMBED === 'ai') { $('#app').innerHTML = '<div id="content"></div>'; if (typeof afterRender === 'function') afterRender(); return; }   // v0.20.0: only Tarahum AI
  if (typeof onboardingGate === 'function' && !S.me.mustChangePassword && await onboardingGate()) return;
  const { page, id, q } = parseHash();
  // v0.18.0: Settings and Problems are in Tarahum Nexus Settings now (the pages stay only for Nexus to show)
  // v0.20.2: My performance and Performance records & appraisals open in Tarahum Nexus
  if (!NX_EMBED && (page === 'performance' || page === 'appraisals')) { const qs = (location.hash.split('?')[1] || ''); location.href = '/nexus#' + page + (qs ? '/' + encodeURIComponent(qs) : ''); return; }
  if (!NX_EMBED && (page === 'settings' || page === 'problems')) { location.href = page === 'problems' ? '/nexus#settings/health' : '/nexus#settings'; return; }
  // v0.17.29: a fleet supervisor opens on the Fleet dashboard (as in the app); My dashboard stays in the menu
  const home = isOffice() ? 'overview' : S.me?.fleetRole === 'Supervisor' ? 'fleet' : 'me';
  const fn = ROUTES[page];
  const allowed = NAV.find((n) => n.id === page);
  if (!fn || (allowed && allowed.show && !allowed.show()) || (allowed && allowed.roles && !isRole(...allowed.roles) && !isDev())) { location.hash = '#/' + home; return; }
  renderShell(page === 'driver' ? 'overview' : page === 'trip' ? 'trips' : page === 'fleetday' || page === 'fleetvehicle' || page === 'care' ? 'fleet' : page);
  const content = $('#content');
  content.innerHTML = '<div class="loading"><span class="spin"></span> Loading…</div>';
  try { await fn(content, id, q); } catch (e) { content.innerHTML = `<div class="notice warn">${esc(e.message)}</div>`; }
  if (typeof afterRender === 'function') afterRender();
  if (NX_EMBED) nxEmbedShow(content);
}
function nxEmbedShow(content) {
  const want = (NX_Q.get('sec') || '').split(',').filter(Boolean);
  if (NX_EMBED !== 'settings' || !want.length) return;
  // every settings card, also those added later (App downloads, About Tarahum): only the asked ones are shown
  const ids = { appFiles: 'apps', aboutCard: 'abouttarahum' };
  const apply = () => $$('.card', content).forEach((c) => { if (c.parentElement.closest('.card')) return; const k = c.dataset.sec || ids[c.id] || ''; c.style.display = want.includes(k) ? '' : 'none'; });
  apply();
  if (!content.__nxObs) { content.__nxObs = new MutationObserver(() => apply()); content.__nxObs.observe(content, { childList: true, subtree: true }); }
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
  document.title = 'Tarahum Logistics · ' + S.brand.organizationName;
}

function renderLogin() {
  // v0.19.0 (asked by Faraz Moula): one sign-in - Tarahum Nexus only (the phone apps keep their own sign-in with the same account)
  if (NX_EMBED === 'ai') { app.innerHTML = ''; return; }
  if (NX_EMBED) { app.innerHTML = '<div class="notice" style="margin:16px">Signed out – refresh Tarahum Nexus.</div>'; return; }
  location.replace('/nexus' + (location.pathname.startsWith('/logistics') ? '?next=/logistics/' : ''));
  return;
  app.innerHTML = `<div class="login2">
    <section class="login-hero">
      <img class="hero-logo" src="img/logo-white.png" alt="${esc(S.brand.organizationName)}">
      <div class="hero-text">
        <div class="eyebrow">${esc(S.brand.organizationName)}</div>
        <h1>Tarahum Logistics</h1>
        <p class="hero-sub">Fleet &amp; Fuel Management Portal</p>
      </div>
      <div class="hero-foot">${esc(S.brand.copyright)}</div>
    </section>
    <section class="login-panel"><div class="login-box">
      <div class="login-top">${langSwitch()}<img class="login-logo" src="img/logo.png" alt="${esc(S.brand.organizationName)}"></div>
      <h2>Welcome</h2><p class="muted">Sign in to continue.</p>
      <form id="lf">
        ${field('Username', '<input name="employeeNo" autocomplete="username" required autofocus autocapitalize="characters" placeholder="Your employee ID, e.g. TCF007">')}
        ${field('Password', '<input name="password" type="password" autocomplete="current-password" required placeholder="••••••••">')}
        <label class="check remember"><input type="checkbox" id="remember" ${localStorage.getItem('ft_remember') === '0' ? '' : 'checked'}> Remember me</label>
        <button class="primary big">Sign in</button>
        <div id="lerr" class="small" style="color:var(--bad)"></div>
      </form>
      <div class="rights">For authorised Tarahum Charity Foundation staff only.</div>
    </div></section></div>`;
  wireLangSwitch();
  $('#lf').onsubmit = async (e) => {
    e.preventDefault();
    const btn = $('button', e.target); btn.disabled = true; $('#lerr').textContent = '';
    localStorage.setItem('ft_remember', $('#remember').checked ? '1' : '0');
    try {
      const f = readForm(e.target); delete f[''];
      const tokens = await api('/api/auth/login', { method: 'POST', body: { employeeNo: f.employeeNo, password: f.password } });
      saveAuth(tokens);
      S.me = await api('/api/auth/me'); S.onb = null;
      authStore().setItem('ft_me', JSON.stringify(S.me));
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
      S.me.mustChangePassword = false; authStore().setItem('ft_me', JSON.stringify(S.me));
      toast('Password changed', 'ok'); close(); route();
    } },
  ]);
}

function renderShell(active) {
  const allowed = (n) => n.inNexus ? false : n.show ? n.show() : (!n.roles || isRole(...n.roles) || (isDev() && n.roles.some((r) => SETUP.includes(r) || r === 'Developer')));
  const supFirst = S.me?.fleetRole === 'Supervisor' && !isOffice();   // v0.17.29: Fleet first in the menu for a supervisor
  const nav = (supFirst ? [NAV.find((n) => n.id === 'fleet'), ...NAV.filter((n) => n.id !== 'fleet')] : NAV).filter(allowed).map((n) => n.section
    ? `<div class="nav-section">${n.section}</div>`
    : `<a href="#/${n.id}" class="${n.id === active ? 'active' : ''}">${icon(n.id)}<span>${n.label}</span>${n.id === 'topups' ? '<span class="badge" id="tbadge" hidden></span>' : ''}</a>`).join('');
  const initials = (S.me.fullName || '?').split(' ').map((w) => w[0]).slice(0, 2).join('').toUpperCase();
  app.innerHTML = `<div class="shell">
    <aside class="side">
      <div class="side-org"><img class="side-logo" src="img/logo-white.png" alt="${esc(S.brand.organizationName)}"><div class="app-name"><span>Tarahum Logistics</span>${tr('Fleet, fuel & collections')}</div></div>
      <nav class="nav">${nav}</nav>
      <div class="side-phone">
        <div class="side-me"><div class="avatar">${esc(initials)}</div><div><b>${esc(S.me.fullName)}</b><div class="small">${esc(S.me.employeeNo)}</div></div></div>
        <button class="side-act" id="pw2">Password</button><button class="side-act" id="tour2">Show the tour</button><button class="side-act" id="out2">Sign out</button>
      </div>
      <div class="side-foot">Signed in as ${esc(ROLE_LABEL[S.me.role] || S.me.role)}<br><span class="rights-side">${esc(S.brand.copyright)}</span></div>
    </aside>
    <div class="main">
      <div class="topbar">
        <button class="ghost menu-btn" id="menuBtn" aria-label="Menu"><svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 7h16M4 12h16M4 17h16"/></svg></button>
        <div class="tb-title"><div class="tb-page">${esc((NAV.find((n) => n.id === active) || {}).label || 'Tarahum Logistics')}</div>
          <div class="tb-date">${new Date().toLocaleDateString(LOCALE, { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' })}</div></div>
        <a class="nexus-home" href="/nexus" title="Tarahum Nexus"><img src="/img/nexus-mark.svg?v=3" alt=""><span>Tarahum Nexus</span></a>
        <div class="spacer"></div>
        ${langSwitch()}
        <button class="ghost bell" id="bell" title="Notifications">${icon('bell').replace('<svg', '<svg width="20" height="20"')}<span class="dot" id="bdot" hidden></span></button>
        <div class="user"><div class="avatar">${esc(initials)}</div>
          <div><div style="font-weight:600">${esc(S.me.fullName)}</div><div class="small muted">${esc(S.me.employeeNo)}</div></div></div>
        <button class="sm tb-pw" id="pw">Password</button><button class="sm tb-out" id="out">Sign out</button>
        <img class="tb-logo" src="img/logo.png" alt="${esc(S.brand.organizationName)}">
      </div>
      <div class="side-shade" id="shade"></div>
      <div class="print-only print-head"><div class="ph-text"><b>${esc(S.brand.organizationName)}</b> · Tarahum Logistics report</div>${brandLogo('print-logo')}</div><img class="print-only print-wm" src="img/emblem.png" alt="">
      <div class="content" id="content"></div>
      <footer class="app-foot">${esc(S.brand.copyright)} · Tarahum Logistics</footer>
    </div></div>`;
  wireLangSwitch(app);
  // Phone: the menu slides in from the side
  // iPhone Safari ignores overflow:hidden on the page, so the page is pinned in place while the menu is open
  const setMenu = (open) => {
    const b = document.body, was = b.classList.contains('menu-open');
    if (open === was) return;
    if (open) {
      b.dataset.scrollY = String(window.scrollY);
      b.style.position = 'fixed'; b.style.top = `-${window.scrollY}px`; b.style.left = '0'; b.style.right = '0';
      b.classList.add('menu-open'); document.documentElement.classList.add('menu-open');
      const side = $('.side'); if (side) side.scrollTop = 0;
    } else {
      b.classList.remove('menu-open'); document.documentElement.classList.remove('menu-open');
      b.style.position = ''; b.style.top = ''; b.style.left = ''; b.style.right = '';
      window.scrollTo(0, +(b.dataset.scrollY || 0));
    }
  };
  const closeMenu = () => setMenu(false);
  $('#menuBtn').onclick = () => setMenu(!document.body.classList.contains('menu-open'));
  $('#shade').onclick = closeMenu;
  $$('.nav a', app).forEach((a) => a.addEventListener('click', closeMenu));
  closeMenu();
  $('#out').onclick = logout;
  $('#pw').onclick = () => changePassword(false);
  $('#out2').onclick = logout;
  $('#pw2').onclick = () => { closeMenu(); changePassword(false); };
  $('#tour2').onclick = () => { closeMenu(); if (typeof startTour === 'function') startTour(); };
  $('#bell').onclick = toggleNotifications;
  refreshCounters();
}

let _topupsAt = 0;
async function refreshCounters() {
  if (document.visibilityState === 'hidden') return;   // v0.17.29: no checking while the tab is in the background
  try {
    const notes = await api('/api/notifications');
    const unread = notes.filter((n) => !n.isRead).length;
    const dot = $('#bdot'); if (dot) { dot.hidden = !unread; dot.textContent = unread; }
    if (Date.now() - _topupsAt < 300000) return;   // v0.17.29: the top-up list (heavy) every 5 minutes, not every minute
    _topupsAt = Date.now();
    const all = await api('/api/topups');
    const mine = all.filter((t) => t.canAct || (t.isMine && ['PendingJustification', 'InfoRequested'].includes(t.status))).length;
    const b = $('#tbadge'); if (b) { b.hidden = !mine; b.textContent = mine; }
  } catch { /* ignore */ }
  refreshProblemBadge();   // v0.15
}

async function toggleNotifications() {
  const existing = $('.dropdown'); if (existing) return existing.remove();
  const box = document.createElement('div'); box.className = 'dropdown';
  box.innerHTML = '<div class="loading"><span class="spin"></span></div>';
  $('.main').appendChild(box);
  const notes = await api('/api/notifications').catch(() => []);
  // v0.15.6: mark all read / clear the list
  const head = notes.length ? `<div class="nd-head"><b>${tr('Notifications')}</b><span style="flex:1"></span><button class="mini" id="ndRead">${tr('Mark all read')}</button><button class="mini" id="ndClear">${tr('Clear all')}</button></div>` : '';
  box.innerHTML = head + (notes.length ? notes.map((n) => `<div class="item ${n.isRead ? '' : 'unread'}" data-id="${n.id}" data-link="${esc(n.link || '')}">
      <div style="font-weight:600">${esc(n.title)}</div><div class="small muted">${esc(n.body)}</div><div class="small muted">${fmtDT(n.createdUtc)}</div></div>`).join('')
    : `<div class="empty">${tr('No notifications')}</div>`);
  if ($('#ndRead', box)) $('#ndRead', box).onclick = async (e) => { e.stopPropagation(); await api('/api/notifications/read-all', { method: 'POST' }).catch(fail); $$('.item.unread', box).forEach((x) => x.classList.remove('unread')); refreshCounters(); };
  if ($('#ndClear', box)) $('#ndClear', box).onclick = async (e) => { e.stopPropagation(); await api('/api/notifications/clear', { method: 'POST' }).catch(fail); box.innerHTML = `<div class="empty">${tr('No notifications')}</div>`; refreshCounters(); };
  $$('.item', box).forEach((it) => it.onclick = async () => {
    await api(`/api/notifications/${it.dataset.id}/read`, { method: 'POST' }).catch(() => {});
    box.remove();
    const link = it.dataset.link;
    if (link.startsWith('/topups')) location.hash = '#/topups?open=' + (link.split('/')[2] || '');
    else if (link.startsWith('fleet:day:')) location.hash = '#/fleet?t=drivers&day=' + link.slice(10);   // v0.15.7
    else if (link.startsWith('fleet:')) location.hash = '#/fleet';
    else if (link === '#/todo' || link === 'todo') location.hash = '#/fleet?t=todo';   // v0.17.3
    else if (link.startsWith('care:inspection:')) location.hash = '#/care?ins=' + link.slice(16);   // v0.16.5
    else if (link.startsWith('care:check:')) location.hash = '#/care?check=' + link.slice(11);   // v0.17.14
    else if (link.startsWith('care:')) location.hash = '#/care';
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
  const per = q.get('p') || 'month';
  const rng = per === 'month' ? (() => { const m = monthRange(month); return { from: m.from, to: m.to }; })() : periodRange(per);
  const [use, team] = await Promise.all([
    api(`/api/reports/usage?from=${encodeURIComponent(rng.from)}&to=${encodeURIComponent(rng.to)}`).catch(() => null),
    api('/api/reports/team').catch(() => []),
  ]);
  const outNow = team.filter((p) => p.live);
  el.innerHTML = `
    <div class="page-head"><div><h1>Overview</h1><div class="muted">${per === 'today' ? tr('Today') : per === 'week' ? tr('This week') : esc(o.period)} · ${tr('all staff you can see')}</div></div><div class="spacer"></div>
      <div class="seg">${[['today', 'Today'], ['week', 'This week'], ['month', 'This month']].map(([k, l]) => `<button data-p="${k}" class="${k === per ? 'on' : ''}">${l}</button>`).join('')}</div>
      ${per === 'month' ? `<input type="month" id="m" value="${month}">` : ''}</div>
    ${use ? usageTiles(use.summary, `<div class="tile ${t.needsAttention ? 'bad' : 'ok'}"><div class="label">To check</div><div class="value">${t.needsAttention}</div><div class="sub">${t.reviewRecommended} ${tr('to review')}</div></div>`) : ''}
    ${use ? `<div class="grid side-r" style="margin-top:16px">
      <div class="card"><div style="display:flex;justify-content:space-between;align-items:center"><h2 style="margin:0">Tarahum vs personal by staff</h2><a href="#/reports?type=driving&p=${per === 'today' ? 'today' : per}">Open report</a></div>
        <div class="table-wrap" style="margin-top:8px"><table><thead><tr><th>Staff</th><th style="width:34%">Split</th><th class="num">Tarahum</th><th class="num">Personal</th><th class="num">Litres</th><th>Driving</th></tr></thead>
        <tbody>${(use.byStaff || []).length ? use.byStaff.map((x) => `<tr class="click" data-id="${x.employeeId}"><td><b>${esc(x.name)}</b></td><td>${splitBar(x.summary.tarahumKm, x.summary.personalKm, 8)}</td>
          <td class="num">${n0(x.summary.tarahumKm)} km</td><td class="num">${n0(x.summary.personalKm)} km</td><td class="num">${n1(x.summary.litres)}</td><td>${ratingChip(x.summary.rating)}</td></tr>`).join('')
          : '<tr><td colspan="6" class="empty">No trips in this period.</td></tr>'}</tbody></table></div></div>
      <div style="display:grid;gap:16px;align-content:start">
        <div class="card"><h2>Out on trips now</h2>${outNow.length ? outNow.map((p) => `<div class="kvrow"><span><b>${esc(p.fullName)}</b></span><span class="${p.live.speedKmh > 5 ? 'ok-t' : 'muted'}">${p.live.speedKmh > 5 ? tr('driving') + ' ' + n0(p.live.speedKmh) + ' km/h' : tr('stopped')}</span></div>`).join('') : '<div class="muted">Nobody is on a trip right now.</div>'}
</div>
        <div class="card"><h2>Most visited places</h2>${use.places.length ? use.places.slice(0, 5).map((p) => `<div class="kvrow"><span>${esc(p.name)}</span><span class="muted">${p.visits} ${tr('visits')}${p.avgMinutes ? ' · ' + hm(p.avgMinutes) + ' ' + tr('avg') : ''}</span></div>`).join('') : '<div class="muted">Name places in the app (or Setup → Places) to see them here.</div>'}</div>
      </div></div>` : ''}
    <div class="tiles" style="margin-top:16px">
      <div class="tile"><div class="label">Drivers</div><div class="value">${t.drivers}</div></div>
      <div class="tile"><div class="label">Trips</div><div class="value">${n0(t.trips)}</div><div class="sub">${n0(t.km)} km</div></div>
      <div class="tile"><div class="label">Fuel the trips need</div><div class="value">${aed(t.expectedCostAed)}</div><div class="sub">AED</div></div>
      <div class="tile"><div class="label">Fuel bills</div><div class="value">${aed(t.receiptsAed)}</div><div class="sub">AED · ${n0(t.receipts ?? 0)} bills</div></div>
      <div class="tile"><div class="label">Card top-ups</div><div class="value">${aed(t.topUpsAed)}</div><div class="sub">AED</div></div>
      <div class="tile ${t.needsAttention ? 'bad' : 'ok'}"><div class="label">Needs attention</div><div class="value">${t.needsAttention}</div><div class="sub">${t.reviewRecommended} to review</div></div>
    </div>
    <div class="card"><h2>Drivers</h2><div class="table-wrap"><table>
      <thead><tr><th>Driver</th><th>Department</th><th class="num">Trips</th><th class="num">Km</th><th class="num">Trips need (AED)</th><th class="num">Bills (AED)</th><th class="num">Non-work fuel</th><th class="num">Top-ups</th><th class="num">Findings</th><th>Status</th></tr></thead>
      <tbody>${o.rows.length ? o.rows.map((r) => `<tr class="click" data-id="${r.employeeId}">
        <td><b>${esc(r.name)}</b><div class="small muted">${esc(r.employeeNo)}</div></td><td>${esc(r.department || '—')}</td>
        <td class="num">${r.trips}</td><td class="num">${n1(r.km)}</td><td class="num">${aed(r.expectedCostAed)}</td><td class="num">${aed(r.receiptsAed)}</td>
        <td class="num">${pct(r.variancePct)}</td><td class="num">${aed(r.topUpsAed)}</td>
        <td class="num">${r.openCritical ? `<span class="chip bad">${r.openCritical}</span> ` : ''}${r.openWarnings ? `<span class="chip warn">${r.openWarnings}</span>` : r.openCritical ? '' : '—'}</td>
        <td>${statusChip(r.status)}</td></tr>`).join('')
        : `<tr><td colspan="10" class="empty">No drivers yet. Add employees (tick “Uses the app / drives for work”) under Setup → Employees.</td></tr>`}</tbody></table></div></div>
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
  if ($('#m')) $('#m').onchange = (e) => (location.hash = '#/overview?month=' + e.target.value);
  $$('[data-p]', el).forEach((b) => (b.onclick = () => (location.hash = '#/overview?p=' + b.dataset.p + (b.dataset.p === 'month' ? '&month=' + month : ''))));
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
      ${s.account ? fuelTiles(s.account) : `<div class="tile ${variance > 15 ? 'bad' : 'ok'}"><div class="label">Difference</div><div class="value">${variance == null ? '—' : (variance > 0 ? '+' : '') + variance.toFixed(0) + '%'}</div><div class="sub">bills vs trips</div></div>`}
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

function flagList(flags, { resolvable = false, tripId = null } = {}) {
  if (!flags.every((f) => f.severity === 'Info')) flags = flags.filter((f) => f.severity !== 'Info'); // hide minor notes next to real findings
  if (!flags.length) return '<div class="muted">Nothing needs checking ✅</div>';
  return `<div class="flag-list">${flags.map((f) => `<div class="flag ${f.severity}">
    <div>${sevChip(f.severity)}</div>
    <div class="msg"><b>${esc(FLAG_NAMES[f.code] || f.code)}</b><div class="small">${esc(f.message)}</div>
      <div class="small muted">${f.employee ? esc(f.employee) + ' · ' : ''}${fmtDT(f.createdUtc)}
      ${f.tripId && f.tripId !== tripId ? ` · <a href="#/trip/${f.tripId}">${tr('open trip')}</a>` : f.tripId ? ` · <a href="#" data-tophotos>${tr('see the odometer photos')}</a>` : ''}${f.receiptId ? ` · <a href="#/bills?open=${f.receiptId}">open bill</a>` : ''}</div></div>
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
      <td>${t.isPersonal ? '<span class="chip warn">Personal</span>' : esc(t.purpose || '—')}<div class="small muted">${esc(t.destination || t.notes || t.clientOrProject || t.endPlace || '')}</div></td>
      <td class="num">${n1(t.finalDistanceKm)}${!t.isPersonal && t.personalKm > 0.05 ? `<div class="small" style="color:var(--warn,#b45309)">${n1(t.personalKm)} ${tr('personal')}</div>` : ''}</td><td class="small muted">${t.distanceSource === 'Odometer' ? 'Odometer' : t.distanceSource === 'Gps' ? 'GPS' : t.distanceSource === 'Route' ? tr('Road route') : '—'}</td>
      <td class="num">${n1(t.estimatedLitres)}</td><td class="num">${aed(t.estimatedCostAed)}</td>
      <td class="num nowrap">${t.maxSpeedKmh == null ? '—' : `${n0(t.maxSpeedKmh)} km/h${t.overSpeedMinutes > 0 ? ' <span class="chip bad">fast</span>' : ''}`}</td>
      <td>${t.openFlags ? `<span class="chip warn">${t.openFlags}</span>` : '—'}</td><td>${statusChip(t.reviewStatus)}</td></tr>`).join('')}
  </tbody></table></div>`;
}
// ---------- v0.17.4 (agreed 26 Dec 2026): ONE fuel card, same as the app: odometer → work / personal → fuel → result ----------
function fuelCard(s, opts = {}) {
  const r = s.result || {}; const ar = (S.lang || 'en') === 'ar';
  const owes = r.owedLitres > 0.5, review = r.needsReview;
  const mLabel = s.month ? monthLabel(s.month) : tr('So far');
  const head = review ? ['bad', tr('Needs an explanation'), `${n1(r.unexplainedLitres)} L ${tr('bought that the km cannot explain')}`]
    : owes ? ['warn', tr('You owe Tarahum'), `${n1(r.owedLitres)} L · ${aed(r.owedAed)} AED`]
    : r.started || s.broughtLitres ? ['ok', tr('All settled'), r.creditLitres > 0.5 ? `${n1(r.creditLitres)} L ${tr('of your own fuel not used yet')}` : '✓']
    : ['', tr('Not started'), tr('Take an odometer photo (a trip or a fuel bill) to start this month.')];
  const tot = (r.workKm || 0) + (r.personalKm || 0);
  const row = (a, b, cls = '') => `<tr class="${cls}"><td>${a}</td><td class="num">${b}</td></tr>`;
  return `<div class="card fcard" style="margin-top:16px">
    <div style="display:flex;justify-content:space-between;align-items:center;gap:8px"><h2 style="margin:0">⛽ ${opts.title || tr('My fuel')} · ${esc(mLabel)}</h2>${s.plate ? `<span class="small muted">${esc(s.plate)}</span>` : ''}</div>
    <div class="fc-res ${head[0]}"><div class="small">${head[1]}</div><div class="big">${head[2]}</div>${owes && !review ? `<div class="small">${tr('Taken off your next top-up, or fill with your own fuel')}</div>` : ''}</div>
    ${r.started ? `<div class="fc-step"><div class="fc-h">1 · ${tr('How far you drove (odometer)')}</div>
      <div style="display:flex;justify-content:space-between"><span>${n0(s.startOdometerKm)} → ${n0(s.latestOdometerKm)}</span><b>${n0(r.drivenKm)} km</b></div>
      <div class="fc-bar"><i style="flex:${tot ? r.workKm : 0}"></i><b style="flex:${tot ? r.personalKm : 1}"></b></div></div>
    <div class="fc-step"><div class="fc-h">2 · ${tr('Who pays for which km')}</div>
      <div class="grid two" style="gap:8px"><div class="fc-box w"><div class="small">${tr('Tarahum work')}</div><b>${n0(r.workKm)} km</b><div class="small">${tr('Tarahum pays')}</div></div>
      <div class="fc-box p"><div class="small">${tr('Personal')}</div><b>${n0(r.personalKm)} km</b><div class="small">${tr('You pay')}</div></div></div>
      ${s.workPending ? `<div class="small muted">⏳ ${s.workPending} ${tr('work trip(s) still being calculated')}</div>` : ''}</div>` : ''}
    <div class="fc-step"><div class="fc-h">${r.started ? '3 · ' : ''}${tr('Fuel for your personal km')}</div><table class="fc-t">
      ${r.started ? row(`${n0(r.personalKm)} km × ${n1(r.lPer100Km)} L/100 km`, `${n1(r.personalLitres)} L`) : ''}
      ${row(tr('Brought from last month'), `${s.broughtLitres < 0 ? '− ' : ''}${n1(Math.abs(s.broughtLitres || 0))} L`, 'muted')}
      ${row('− ' + tr('Your own fuel bills'), `${n1(r.ownLitres)} L`, 'muted')}
      ${row('− ' + tr('Already paid back'), `${n1(r.settledLitres)} L`, 'muted')}
      ${row(`<b>${owes ? tr('You owe') : tr('Balance')}</b>`, `<b>${owes ? n1(r.owedLitres) + ' L · ' + aed(r.owedAed) + ' AED' : r.creditLitres > 0.5 ? '+' + n1(r.creditLitres) + ' L' : '0 L'}</b>`, 'tot')}</table>
      ${r.started ? `<div class="small muted">${r.rateSource === 'provisional' ? tr('The fuel rate is temporary (maker\'s figure) until there are 2 full-tank bills.') : tr('The fuel rate is measured from your full-tank bills.')}</div>` : ''}</div>
    <div class="fc-say">💬 ${esc(ar ? s.sentenceAr || s.sentenceEn || '' : s.sentenceEn || '')}</div>
    <div class="small muted" style="margin-top:8px">🧾 ${tr('Bought on the Tarahum card this month')}: ${n1(r.cardLitres)} L · ${aed(s.cardAed)} AED</div></div>`;
}

async function usageBlock(month, employeeId) {
  if (employeeId) {
    const s = await api(`/api/fuel/statement/${employeeId}?month=${month}`).catch(() => null);
    if (!s || !s.vehicleId) return '';
    return fuelCard(s, { title: employeeId === S.me?.id ? tr('My fuel') : tr('Fuel') });
  }
  const rows = await api(`/api/fuel/statements?month=${month}`).catch(() => []);
  if (!rows.length) return '';
  return `<div class="card" style="margin-top:16px"><h2>⛽ ${tr('Fuel per person')} · ${monthLabel(month)}</h2>
    <div class="table-wrap"><table><thead><tr><th>${tr('Driver')}</th><th class="num">${tr('Odometer km')}</th><th class="num">${tr('Work km')}</th><th class="num">${tr('Personal km')}</th>
      <th class="num">L/100 km</th><th class="num">${tr('Personal L')}</th><th class="num">${tr('Brought')}</th><th class="num">${tr('Own + paid back')}</th><th class="num">${tr('Owes')}</th><th class="num">${tr('Tarahum card')}</th><th></th></tr></thead><tbody>
    ${rows.map((x) => { const r = x.result || {}; return `<tr><td>${esc(x.employee)}<div class="small muted">${esc(x.plate || '')}</div></td>
      <td class="num">${r.started ? n0(r.drivenKm) : '—'}</td><td class="num">${n0(r.workKm)}${x.workPending ? ' ⏳' : ''}</td><td class="num">${n0(r.personalKm)}</td>
      <td class="num nowrap">${n1(r.lPer100Km)} ${r.rateSource === 'provisional' ? `<span class="chip">${tr('temporary')}</span>` : `<span class="chip ok">${tr('measured')}</span>`}</td>
      <td class="num">${n1(r.personalLitres)}</td><td class="num">${n1(x.broughtLitres)}</td><td class="num">${n1((r.ownLitres || 0) + (r.settledLitres || 0))}</td>
      <td class="num">${r.owedLitres > 0.5 ? `<b>${n1(r.owedLitres)} L</b><div class="small">${aed(r.owedAed)} AED</div>` : '✓'}</td>
      <td class="num">${n1(r.cardLitres)} L<div class="small muted">${aed(x.cardAed)} AED</div></td>
      <td>${r.needsReview ? `<span class="chip bad">${tr('Review')}</span>` : ''}</td></tr>`; }).join('')}
    </tbody></table></div>
    <div class="small muted" style="margin-top:8px">${tr('Odometer km − recorded work trips = personal km. Personal km × the car\'s fuel rate − own fuel − paid back (+ last month\'s balance) = what is owed.')}</div></div>`;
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
    <div id="usage"></div>
    <div class="card" style="margin-top:16px">${tripsTable(data.items)}</div>`;
  usageBlock(month, emp || (isOffice() || isRole('Manager') ? '' : S.me.id)).then((h) => { const u = $('#usage', el); if (u) u.innerHTML = h; });
  const go = () => (location.hash = `#/trips?month=${$('#m').value}&emp=${$('#emp')?.value || ''}&review=${$('#rev').value}`);
  $('#m').onchange = go; $('#rev').onchange = go; if ($('#emp')) $('#emp').onchange = go;
  exportButtons($('#exp'), async () => csvModel(await (await api(`/api/reports/export/trips?from=${from}&to=${to}`, { raw: true })).text(), tr('Trips'), monthLabel(month)));
  wireTrips(el);
}

async function pageTrip(el, id) {
  const d = await api('/api/trips/' + id);
  S.aiRecord = { page: (location.hash || '#/').slice(2).split('?')[0], key: 'trip:' + id };   // v0.17.16
  const t = d.trip;
  const diff = t.gpsDistanceKm && t.odometerDistanceKm ? ((t.odometerDistanceKm - t.gpsDistanceKm) / Math.max(t.gpsDistanceKm, t.odometerDistanceKm)) * 100 : null;
  el.innerHTML = `
    <div class="crumb"><a href="#/trips">Trips</a> › Trip details</div>
    <div class="page-head"><div><h1>${esc(t.employee)} · ${esc(t.vehicle.plateNumber)}</h1>
      <div class="muted">${fmtDate(t.startUtc)}, ${fmtTime(t.startUtc)}–${fmtTime(t.endUtc)} · ${esc(t.purpose || 'No purpose given')}${t.clientOrProject ? ' · ' + esc(t.clientOrProject) : ''}</div>${t.notes ? `<div class="small" style="margin-top:4px"><b>Driver's note:</b> ${esc(t.notes)}</div>` : ''}</div>
      ${statusChip(t.status)} ${statusChip(t.reviewStatus)}<div class="spacer"></div>
      ${t.isManual ? '<span class="chip warn">Added later · no GPS</span>' : ''}
      ${canApprove() && t.employeeId !== S.me.id && t.status === 'PendingApproval' ? '<button id="query" class="danger">Reject</button><button id="accept" class="success">Approve as work trip</button>'
        : canApprove() && t.reviewStatus !== 'Reviewed' && t.status !== 'PendingApproval' && t.status !== 'Cancelled' ? '<button id="query" class="danger">Query driver</button><button id="accept" class="success">Mark as reviewed</button>' : ''}</div>
    ${t.isManual ? `<div class="notice ${t.status === 'PendingApproval' ? 'warn' : ''}" style="margin-bottom:14px"><b>Added later by the driver</b> — there is no GPS route, so the km were typed in.
      Reason given: “${esc(t.manualReason || '—')}”. ${t.status === 'PendingApproval' ? 'It does not count as work (fuel, top-ups) until you approve it.' : t.status === 'Cancelled' ? 'Rejected — not counted.' : 'Approved — counted as a work trip.'}</div>` : ''}
    <div class="tiles">
      <div class="tile"><div class="label">Distance used</div><div class="value">${n1(t.finalDistanceKm)} km</div><div class="sub">from ${t.distanceSource === 'Odometer' ? 'odometer' : t.distanceSource === 'Gps' ? 'GPS' : t.distanceSource === 'Route' ? tr('the road route (estimated)') : '—'}</div></div>
      <div class="tile"><div class="label">Odometer</div><div class="value">${n1(t.odometerDistanceKm)} km</div><div class="sub">${n0(t.startOdometerKm)} → ${n0(t.endOdometerKm)}</div></div>
      <div class="tile ${Math.abs(diff ?? 0) > 15 ? 'warn' : ''}"><div class="label">GPS track</div><div class="value">${n1(t.gpsDistanceKm)} km</div><div class="sub">${diff == null ? '' : (diff > 0 ? '+' : '') + diff.toFixed(0) + '% odometer vs GPS'}</div></div>
      <div class="tile"><div class="label">Fuel</div><div class="value">${n1(t.estimatedLitres)} L</div><div class="sub">at ${n1(t.lPer100KmUsed)} L/100 km</div></div>
      <div class="tile"><div class="label">Cost</div><div class="value">${aed(t.estimatedCostAed)}</div><div class="sub">AED · ${t.fuelPriceAed ? Number(t.fuelPriceAed).toFixed(2) : '—'} AED/L ${esc(GRADES[t.vehicle.fuelGrade] || '')}</div></div>
      <div class="tile ${t.overSpeedMinutes > 0 ? 'warn' : ''}"><div class="label">Speed</div><div class="value">${t.maxSpeedKmh == null ? '—' : n0(t.maxSpeedKmh) + ' km/h'}</div><div class="sub">top · average ${t.avgSpeedKmh == null ? '—' : n0(t.avgSpeedKmh) + ' km/h'}${t.overSpeedMinutes > 0 ? ` · <b>${n1(t.overSpeedMinutes)} min above the limit</b>` : ''}</div></div>
      <div class="tile ${t.gpsGapMinutes >= 3 ? 'warn' : ''}"><div class="label">GPS gaps</div><div class="value">${n0(t.gpsGapMinutes)} min</div><div class="sub">${t.idleAlertsCount} idle alerts</div></div>
    </div>
    <div class="tiles" style="margin-top:12px">
      <div class="tile"><div class="label">${tr('Tarahum work')}</div><div class="value">${n1(t.officialKm ?? (t.isPersonal ? 0 : t.finalDistanceKm))} km</div>
        <div class="sub">${n1(t.officialLitres ?? (t.isPersonal ? 0 : t.estimatedLitres))} L · ${aed(t.officialCostAed ?? (t.isPersonal ? 0 : t.estimatedCostAed))} AED</div></div>
      <div class="tile ${(t.personalKm ?? (t.isPersonal ? 1 : 0)) > 0.05 ? 'warn' : ''}"><div class="label">${tr('Personal')}</div><div class="value">${n1(t.personalKm ?? (t.isPersonal ? t.finalDistanceKm : 0))} km</div>
        <div class="sub">${n1(t.personalLitres ?? (t.isPersonal ? t.estimatedLitres : 0))} L · ${aed(t.personalCostAed ?? (t.isPersonal ? t.estimatedCostAed : 0))} AED</div></div>
      <div class="tile"><div class="label">${tr('Trip type')}</div><div class="value" style="font-size:18px">${t.isPersonal ? tr('Personal') : tr('Tarahum work')}</div>
        <div class="sub">${[t.startedFromHome ? tr('from home') : '', t.endedAtHome ? tr('to home') : '', t.awayChoice ? tr({ ToTarahum: 'back to Tarahum', WorkPlace: 'to another work place', NotWork: 'not work: way back to Tarahum covered' }[t.awayChoice]) : '', t.destination ? '→ ' + esc(t.destination) : ''].filter(Boolean).join(' · ') || '&nbsp;'}</div></div>
    </div>
    ${t.splitNote ? `<div class="notice" style="margin-top:10px;white-space:pre-line">${esc(t.splitNote)}</div>` : ''}
    ${t.stayBeforeMinutes ? `<div class="notice" style="margin-top:10px">🕒 ${tr('Before this trip: stayed at')} ${esc(t.stayPlace || tr('the start place'))} ${tr('for')} <b>${hm(t.stayBeforeMinutes)}</b></div>` : ''}
    ${t.drivingScore != null ? `<div class="tiles" style="margin-top:12px">
      <div class="tile"><div class="label">Driving</div><div class="value" style="font-size:18px">${ratingChip(t.drivingRating, t.drivingScore)}</div><div class="sub">${hm(t.drivingMinutes)} ${tr('moving')} · ${hm(t.idleMinutes)} ${tr('idle')}</div></div>
      <div class="tile ${t.over120Count ? 'warn' : ''}"><div class="label">Over 120 km/h</div><div class="value">${t.over120Count}</div><div class="sub">${hm(t.over120Minutes)}</div></div>
      <div class="tile ${t.harshBrakeCount ? 'warn' : ''}"><div class="label">Harsh braking</div><div class="value">${t.harshBrakeCount}</div><div class="sub">${t.harshAccelCount} ${tr('harsh acceleration')}</div></div>
      <div class="tile ${t.longIdleCount ? 'warn' : ''}"><div class="label">Idling over 5 minutes</div><div class="value">${t.longIdleCount}</div><div class="sub">${t.nightMinutes ? hm(t.nightMinutes) + ' ' + tr('after 10 pm') : '&nbsp;'}</div></div></div>` : ''}
    ${d.noKm || d.calcError ? `<div class="notice warn" style="margin-top:10px"><b>⚠️ ${tr(t.finalDistanceKm == null ? 'Why there are no km yet' : 'Note')}:</b> ${esc(d.calcError ? d.calcError + (d.noKm ? ' · ' : '') : '')}${esc(d.noKm || '')}</div>` : ''}
    <div class="notice" style="margin-top:10px"><b>${tr('How it was calculated')}:</b>
      ${n1(t.finalDistanceKm)} km × ${t.vehicle.measuredLPer100Km != null
        ? `${n1(t.vehicle.measuredLPer100Km)} L/100 km (${tr('measured from this car\'s bills')}: ${n1(t.vehicle.measuredLitres)} L ${tr('over')} ${n0(t.vehicle.measuredKm)} km)`
        : t.vehicle.learnedLPer100Km != null ? `${n1(t.vehicle.learnedLPer100Km)} L/100 km (${tr('full-tank bills')})`
        : `${n1(t.vehicle.ratedLPer100Km * (t.vehicle.cityFactor ?? 1))} L/100 km (${tr('provisional figure for')} ${esc(t.vehicle.make || '')} ${esc(t.vehicle.model || '')}${t.vehicle.engineLitres ? ' ' + Number(t.vehicle.engineLitres).toFixed(1) + ' L' : ''})`}
      × ${tr('traffic')} ${(() => { const b = t.vehicle.measuredLPer100Km ?? t.vehicle.learnedLPer100Km ?? t.vehicle.ratedLPer100Km * (t.vehicle.cityFactor ?? 1); return b && t.lPer100KmUsed ? (t.lPer100KmUsed / b).toFixed(2) : '1.00'; })()}
      = ${t.estimatedLitres == null ? '—' : Number(t.estimatedLitres).toFixed(2)} L × ${t.fuelPriceAed ? Number(t.fuelPriceAed).toFixed(2) : '—'} ${tr('AED/L')} = <b>${aed(t.estimatedCostAed)} ${tr('AED')}</b></div>
    <div class="grid side-r" style="margin-top:16px">
      <div class="card"><h2>Route</h2><div id="map"></div>
        <div class="small muted" style="margin-top:8px">🟢 ${esc(t.startPlace || 'Start')} → ${t.stops.map((s) => '📍 ' + esc(s.placeName || 'Stop')).join(' → ')} → 🔴 ${esc(t.endPlace || 'End')}</div></div>
      <div class="card"><h2>Findings</h2>${flagList(d.flags, { tripId: t.id })}
        ${t.reviewNote ? `<div class="notice" style="margin-top:12px"><b>Review note:</b> ${esc(t.reviewNote)}</div>` : ''}</div>
    </div>
    <div class="card" id="tripPhotos"><h2>Odometer photos</h2>${d.readings.length ? `<div class="readings">${d.readings.map((r) => `<div class="reading">
      ${r.photo ? `<img class="photo" data-src="${esc(r.photo)}" alt="Odometer photo">` : '<div class="photo empty">No photo uploaded</div>'}
      <div style="margin-top:8px"><b>${r.kind === 'TripStart' ? 'Start' : r.kind === 'TripEnd' ? 'End' : esc(r.kind)}</b> · ${fmtDT(r.capturedUtc)}</div>
      <dl class="kv small" style="margin:8px 0 0">
        <dt>Read by OCR</dt><dd>${n0(r.ocrValueKm)} km <span class="chip ${r.ocrConfidence === 'High' ? 'ok' : r.ocrConfidence === 'Medium' ? 'warn' : 'bad'}">${esc(r.ocrConfidence)}</span></dd>
        <dt>Confirmed</dt><dd>${n0(r.confirmedValueKm)} km ${r.wasEdited ? '<span class="chip warn">corrected by hand</span>' : ''}</dd>
        ${r.aiStatus ? `<dt><span class="ai-chip">✦ Tarahum AI</span></dt><dd>${aiOdo(r.aiStatus, r.aiValueKm)}${r.aiNote ? `<div class="small muted">${esc(r.aiNote)}</div>` : ''}</dd>` : ''}
        ${r.expectedValueKm ? `<dt>Expected</dt><dd>≈ ${n0(r.expectedValueKm)} km</dd>` : ''}
      </dl></div>`).join('')}</div>` : '<div class="muted">No odometer photos for this trip.</div>'}</div>`;
  loadPhotos(el);
  drawMap(d.track, t);
  const manual = t.status === 'PendingApproval';
  const review = (accept) => modal(manual ? (accept ? 'Approve as work trip' : 'Reject this trip') : accept ? 'Mark trip as reviewed' : 'Query this trip', `
      <p class="muted">${manual ? (accept ? 'The trip will count as work: its fuel is included in the next top-up check.' : 'The trip will not count. The driver sees your reason.')
        : accept ? 'This closes the open findings on this trip and locks it.' : 'The trip stays flagged. Your note is saved with the trip.'}</p>
      ${field('Note', `<textarea name="note" placeholder="${accept ? 'Optional note' : manual ? 'Reason for rejecting' : 'What should the driver explain?'}"></textarea>`)}`,
    [{ label: 'Cancel' }, { label: manual ? (accept ? 'Approve' : 'Reject') : accept ? 'Mark as reviewed' : 'Save query', cls: accept ? 'success' : manual ? 'danger' : 'primary', onClick: async (m, close) => {
      await api(`/api/trips/${id}/review`, { method: 'POST', body: { note: readForm(m).note || null, accept } });
      close(); toast('Saved', 'ok'); route();
    } }]);
  if ($('#accept')) { $('#accept').onclick = () => review(true); $('#query').onclick = () => review(false); }
}

function drawMap(track, t) {
  const box = $('#map');
  if (typeof L === 'undefined') { box.innerHTML = '<div class="empty">Map unavailable (no internet connection for map tiles).</div>'; return; }
  const map = L.map(box, { scrollWheelZoom: false });
  addBaseMap(map);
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
      <td class="nowrap">${esc(GRADES[r.fuelGrade] || r.fuelGrade || '—')}${r.isFullTank ? ' <span class="small muted">(full)</span>' : ''}${r.isPersonal ? ' <span class="chip info" title="Paid by the staff member. Repays Tarahum fuel used for personal driving first, the rest is their own fuel.">Own pocket</span>' : ''}</td>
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
        <dt>Total</dt><dd>${aed(r.totalAed)} AED${r.isPersonal ? ' <span class="chip info">Paid from own pocket</span>' : ''}</dd><dt>Odometer</dt><dd>${n0(r.odometerKm)} km</dd>
        <dt>Status</dt><dd>${statusChip(r.status)} ${r.wasEdited ? '<span class="chip warn">edited by hand</span>' : ''}</dd>
        ${r.aiStatus ? `<dt><span class="ai-chip">✦ Tarahum AI</span></dt><dd>${r.aiStatus === 'Match' ? `<span class="chip ok">${tr('Bill photo matches')}</span>`
          : r.aiStatus === 'Differs' ? `<span class="chip warn">${tr('Bill photo shows')}: ${n1(r.ai?.litres ?? r.ai?.Litres)} L · ${aed(r.ai?.totalAed ?? r.ai?.TotalAed)} AED</span>`
          : r.aiStatus === 'NotFuelReceipt' ? `<span class="chip bad">${tr('Not a fuel receipt')}</span>` : `<span class="chip info">${tr('Could not read the photo')}</span>`}</dd>` : ''}</dl>
        ${r.usage ? `<h3 style="margin-top:16px">Usage since the previous bill</h3><dl class="kv small">
          <dt>Km driven</dt><dd>${n0(r.usage.kmDriven)} km (${n0(r.usage.previousOdometerKm)} → ${n0(r.usage.odometerKm)}) in ${r.usage.days} days</dd>
          <dt>Work trips logged</dt><dd>${n0(r.usage.workKm)} km${r.usage.otherKm > 0 ? ` · <span class="chip ${r.usage.otherKm > r.usage.kmDriven * 0.3 ? 'warn' : 'info'}">${n0(r.usage.otherKm)} km not logged as work</span>` : ''}</dd>
          ${r.usage.lPer100Km != null ? `<dt>Consumption</dt><dd>${r.usage.lPer100Km} L/100 km <span class="muted">(normal ${r.usage.expectedLPer100Km})</span> · ${aed(r.usage.aedPerKm)} AED/km</dd>`
            : '<dt>Consumption</dt><dd class="muted">Shown when this and the previous bill are both full-tank fills</dd>'}
          </dl>` : ''}
        ${r.fromPhoto ? `<h3 style="margin-top:16px">Read from the receipt photo</h3><dl class="kv small">
          ${r.fromPhoto.plate ? `<dt>Plate on receipt</dt><dd>${esc(r.fromPhoto.plate)}</dd>` : ''}
          ${r.fromPhoto.customerName ? `<dt>Customer</dt><dd>${esc(r.fromPhoto.customerName)}</dd>` : ''}
          ${r.fromPhoto.receiptNumber ? `<dt>Sale transaction</dt><dd>${esc(r.fromPhoto.receiptNumber)}</dd>` : ''}
          ${r.fromPhoto.totalAed != null ? `<dt>Total</dt><dd>${aed(r.fromPhoto.totalAed)} AED${r.fromPhoto.litres ? ` · ${n1(r.fromPhoto.litres)} L × ${Number(r.fromPhoto.pricePerLitre || 0).toFixed(2)}` : ''}</dd>` : ''}
          ${r.fromPhoto.amountExVatAed != null ? `<dt>Amount before VAT</dt><dd>${aed(r.fromPhoto.amountExVatAed)} + VAT ${aed(r.fromPhoto.vatAed || 0)} AED</dd>` : ''}
          ${r.fromPhoto.siteNo || r.fromPhoto.pumpNo ? `<dt>Site / pump</dt><dd>${esc(r.fromPhoto.siteNo || '—')} / ${esc(r.fromPhoto.pumpNo || '—')}</dd>` : ''}
          ${r.fromPhoto.paymentMethod ? `<dt>Payment</dt><dd>${esc(r.fromPhoto.paymentMethod)}</dd>` : ''}
          ${r.fromPhoto.authCode ? `<dt>Auth code</dt><dd>${esc(r.fromPhoto.authCode)}</dd>` : ''}
          </dl>${r.fromPhoto.consistent ? '<div class="small" style="color:var(--ok,#059669)">✔ Receipt maths checks out</div>' : ''}` : ''}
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
  exportButtons($('#exp'), async () => csvModel(await (await api(`/api/reports/export/receipts?from=${from}&to=${to}`, { raw: true })).text(), tr('Fuel bills'), monthLabel(month)));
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

async function pageTopUps(el, _id, q, kind = 'TopUp') {
  const claims = kind === 'Reimbursement', base = claims ? 'reimbursements' : 'topups';
  const raw = await api('/api/topups');
  const all = raw.filter((t) => (t.kind || 'TopUp') === kind);
  const oid = q.get('open');
  if (oid && !all.some((t) => t.id === oid)) {
    const other = raw.find((t) => t.id === oid);
    if (other) { location.hash = `#/${other.kind === 'Reimbursement' ? 'reimbursements' : 'topups'}?open=${oid}`; return; }
  }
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
  const cardsMine = claims || (isRole('Admin', 'Developer', 'Finance') && !S.me.isDriver) ? [] : await myCards();
  el.innerHTML = `
    <div class="page-head"><div><h1>${claims ? 'Fuel reimbursements' : 'Top-up requests'}</h1><div class="muted">${claims
        ? 'Fuel paid by staff with their own money · claimed within 30 days with the tax invoice · same approvals as top-ups, then paid with salary'
        : 'Staff → Direct manager → Procurement manager → Processed by procurement'}</div></div>
      <div class="spacer"></div>${cardsMine.length ? '<button class="primary" id="newReq">+ Request a top-up</button>' : ''}${claims ? '<button class="primary" id="newClaim">+ New reimbursement claim</button>' : ''}</div>
    <div class="tabs" style="margin-bottom:16px">${tabs.map(([k, l, items]) => `<button data-tab="${k}" class="${k === tab ? 'active' : ''}">${l}${items.length && k !== 'all' ? ` <span class="count">${items.length}</span>` : ''}</button>`).join('')}</div>
    <div id="tlist">${list.length ? list.map(topUpCard).join('') : '<div class="card empty">Nothing here.</div>'}</div>`;
  $$('[data-tab]', el).forEach((b) => b.onclick = () => (location.hash = `#/${base}?tab=` + b.dataset.tab));
  if ($('#newReq')) $('#newReq').onclick = () => requestTopUp(cardsMine);
  if ($('#newClaim')) $('#newClaim').onclick = () => newClaim();
  wireTopUpCards(el, all);
  if (openId) { const c = $(`[data-req="${openId}"]`, el); if (c) { c.scrollIntoView({ behavior: 'smooth', block: 'start' }); c.classList.add('focus'); } }
}

/** Fuel reimbursement: the invoice photo, what was read from it, the reason, signature and the employee's claim history. */
function claimSection(t) {
  const c = t.claim;
  const invoice = t.documents.find((d) => /fuel invoice/i.test(d.name));
  const sign = t.documents.find((d) => /signature/i.test(d.name));
  return `<h3 class="sec">Fuel paid personally</h3>
    <div class="claim">
      <div class="claim-photo">${invoice ? `<img data-docimg="${t.id}" data-name="${esc(invoice.name)}" alt="Fuel invoice">` : '<div class="muted">No invoice photo</div>'}</div>
      <div>
        <dl class="kv small">
          <dt>Invoice date</dt><dd>${fmtDT(c.receiptUtc)} <span class="muted">(claimed ${c.daysAfterPurchase ?? '—'} days later, limit 30)</span></dd>
          <dt>Station</dt><dd>${esc(c.station || '—')}</dd>
          <dt>Invoice no.</dt><dd>${esc(c.receiptNumber || '—')}</dd>
          <dt>Fuel</dt><dd>${esc(GRADES[c.fuelGrade] || c.fuelGrade || '—')} · ${c.litres ? n1(c.litres) + ' L' : '—'}${c.pricePerLitre ? ' × ' + Number(c.pricePerLitre).toFixed(2) : ''}</dd>
          <dt>Plate on invoice</dt><dd>${esc(c.plate || '—')} ${c.plateMatches ? `<span class="chip ok">matches ${esc(c.registeredPlate || '')}</span>` : '<span class="chip bad">does not match</span>'}</dd>
          <dt>Reason card not used</dt><dd>${esc(c.reason || '—')}</dd>
          <dt>Terms accepted</dt><dd>${c.termsAcceptedUtc ? fmtDT(c.termsAcceptedUtc) : '—'}</dd>
          <dt>Signature</dt><dd>${sign ? `<img class="claim-sign" data-docimg="${t.id}" data-name="${esc(sign.name)}" alt="Signature">` : '—'}</dd>
        </dl>
        <div class="${c.historyCount >= 2 ? 'notice warn' : 'notice'}" style="margin-top:8px">
          <b>${c.historyCount === 0 ? 'First reimbursement claim in 12 months.' : `${c.historyCount} earlier claim${c.historyCount === 1 ? '' : 's'} in 12 months (${aed(c.historyAed)} AED).`}</b>
          ${c.historyCount >= 2 ? '<br>Reimbursement should be an exception: top-ups are not being requested in time.' : ''}
          ${c.history.length ? `<ul class="small">${c.history.map((h) => `<li>${fmtDT(h.createdUtc)} · ${aed(h.amountAed)} ${tr('AED')} · ${tr(h.status)}${h.reason ? ` · <span data-noi18n>“${esc(tr(h.reason))}”</span>` : ''}</li>`).join('')}</ul>` : ''}
        </div>
        ${c.processed ? `<div class="ok-box" style="margin-top:8px">✅ Processed for payment with salary by ${esc(c.processed.by || '')} on ${fmtDT(c.processed.utc)}</div>` : ''}
      </div>
    </div>`;
}

// v0.14.0: odometer-based statement at the time of the request + Tarahum AI's recommendation
function statementBlock(t) {
  const st = t.statement, r = st.result || {};
  if (!r.started) return `<h3 class="sec">Fuel statement</h3><div class="muted small">Not started yet (no odometer reading since the new fuel rules began).</div>`;
  const tile = (label, value, sub, cls = '') => `<div class="mini ${cls}"><div class="label">${label}</div><div class="value">${value}</div>${sub ? `<div class="sub">${sub}</div>` : ''}</div>`;
  const owes = (r.owedLitres || 0) > 0.5;
  return `<h3 class="sec">Fuel statement <span class="muted small">(odometer ${n0(st.startOdometerKm)} → ${n0(st.latestOdometerKm)}${st.plate ? ' · ' + esc(st.plate) : ''})</span></h3>
    <div class="minis">
      ${tile('Driven', n0(r.drivenKm) + ' <small>km</small>', `work ${n0(r.workKm)} · personal ${n0(r.personalKm)} km`)}
      ${tile('Personal fuel', n1(r.personalLitres) + ' <small>L</small>', `${n0(r.personalKm)} km × ${n1(r.lPer100Km)} L/100 km${r.rateSource === 'provisional' ? ' (provisional)' : ''}`)}
      ${tile('Covered', n1((r.ownLitres || 0) + (r.settledLitres || 0)) + ' <small>L</small>', `own bills ${n1(r.ownLitres)} · paid back ${n1(r.settledLitres)}`)}
      ${tile(owes ? 'Owes Tarahum' : 'Personal fuel', owes ? aed(r.owedAed) + ' <small>AED</small>' : 'Settled', owes ? `${n1(r.owedLitres)} L · ${t.owed?.method === 'OwnFuel' ? 'will fill own fuel' : 'taken off this top-up'}` : '', owes ? 'warn' : 'ok')}
      ${tile('To load', aed(t.loadAed) + ' <small>AED</small>', owes && t.owed?.method === 'ReduceTopUp' ? `requested ${aed(t.requestedAmountAed)} − ${aed(r.owedAed)}` : 'as requested')}
      ${tile('Fuel not explained by km', n1(r.unexplainedLitres) + ' <small>L</small>', `tolerance ${n1(r.toleranceLitres)} L`, r.needsReview ? 'bad' : 'ok')}
    </div>`;
}

const AI_AUTO_TRIED = new Set();
function aiBlock(t) {
  const needs = t.statement && ((t.statement.result || {}).needsReview || t.requiresJustification);
  if (!t.ai && !needs) return '';
  const rec = t.ai ? { Approve: ['ok', 'Recommends approve'], Reject: ['bad', 'Recommends reject'], AskMore: ['warn', 'Recommends asking for more'] }[t.ai.recommendation] || ['warn', t.ai.recommendation] : null;
  return `<h3 class="sec">Tarahum AI review <span class="muted small">(a recommendation – you decide)</span></h3>
    <div class="ai-rev ${rec ? rec[0] : ''}">
      ${t.ai ? `<div><span class="chip ${rec[0]}">${rec[1]}</span> <span class="chip">${esc(t.ai.confidence || '')} confidence</span></div>
        <ul>${(t.ai.reasons || []).map((x) => `<li>${esc(x)}</li>`).join('')}</ul>
        ${t.ai.askFor ? `<div class="small"><b>Ask for:</b> ${esc(t.ai.askFor)}</div>` : ''}
        <div class="small muted">Checked ${fmtDT(t.ai.utc)}</div>`
      : AI_AUTO_TRIED.has(t.id) ? `<div class="small muted">${tr('Tarahum AI found nothing it needs to review here.')}</div>`
      : `<div class="small muted" data-aiauto="${t.id}"><span class="spin"></span> ${tr('Tarahum AI is reading the request…')}</div>`}
      ${t.ai ? `<button class="sm" data-aireview="${t.id}" style="margin-top:8px">${tr('Review again')}</button>` : ''}
    </div>`;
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
      t.kind === 'Reimbursement' ? `<button class="sm success" data-reimb="${t.id}">Mark processed for payment</button>` : `<button class="sm success" data-load="${t.id}">Mark as processed</button>`);
  } else if (t.canAct) {
    actions.push(`<button class="sm" data-act="RequestInfo" data-id="${t.id}">Ask employee</button>`, `<button class="sm danger" data-act="Reject" data-id="${t.id}">Reject</button>`,
      `<button class="sm success" data-act="Approve" data-id="${t.id}">Approve</button>`);
  }
  if (t.isMine && ['PendingJustification', 'InfoRequested'].includes(t.status)) actions.push(`<button class="sm primary" data-justify="${t.id}">Reply / upload documents</button>`);
  else if (t.isMine && OPEN_TOPUP.includes(t.status)) actions.push(`<button class="sm" data-upload="${t.id}">Add document</button>`);

  return `<div class="card topup" data-req="${t.id}">
    <div class="t-head">
      <div><h2>${t.kind === 'Reimbursement' ? '<span class="chip warn">Fuel reimbursement</span> ' : ''}${esc(t.employee)} <span class="muted" style="font-weight:500">· ${aed(t.requestedAmountAed)} AED</span></h2>
        <div class="small muted">${esc(t.employeeNo || '')}${t.department ? ' · ' + esc(t.department) : ''} · Card ••${esc(t.cardLast4 || '')} · requested ${fmtDT(t.createdUtc)}</div></div>
      <div class="chips">${statusChip(t.status)} ${t.requiresJustification ? '<span class="chip warn">Above limits</span>' : '<span class="chip ok">Within limits</span>'}</div>
      <div class="spacer"></div><div class="actions">${actions.join('')}</div>
    </div>
    ${timeline}
    ${waiting ? `<div class="notice warn" style="margin-top:12px">⏳ ${waiting}.</div>` : ''}
    ${t.rejected ? `<div class="notice bad" style="margin-top:12px"><b>Rejected by ${esc(t.rejected.by || '')}</b> · ${fmtDT(t.rejected.utc)}${t.rejected.note ? `<br>${esc(t.rejected.note)}` : ''}</div>` : ''}
    ${t.claim ? claimSection(t) : ''}
    ${t.statement ? statementBlock(t) : ''}
    <h3 class="sec">Since the last top-up${t.periodStartUtc ? ` <span class="muted small">(${fmtDate(t.periodStartUtc)} → ${fmtDate(t.periodEndUtc)})</span>` : ''}</h3>
    <div class="minis">
      ${tile('Last top-up', aed(f.lastTopUpAed) + ' <small>AED</small>')}
      ${tile('Fuel bills', aed(f.receiptsTotalAed) + ' <small>AED</small>', n1(f.receiptsLitres) + ' L')}
      ${tile('Trips need', aed(f.expectedCostAed) + ' <small>AED</small>', `${f.tripsCount} trips · ${n0(f.tripsKm)} km · ${n1(f.expectedLitres)} L`)}
      ${f.fuelInCarLitres != null
        ? tile('Tarahum fuel in car (est.)', n1(f.fuelInCarLitres) + ' <small>L</small>', `≈ ${n0(f.workKmLeft)} km of work driving`)
          + tile('Non-work fuel (est.)', n1(f.nonWorkLitres) + ' <small>L</small>', aed(f.nonWorkAed) + ' AED since last top-up', over ? 'bad' : 'ok')
        : tile('Difference', (f.differenceAed > 0 ? '+' : '') + aed(f.differenceAed) + ' <small>AED</small>', f.variancePct == null ? '' : (f.variancePct > 0 ? '+' : '') + Number(f.variancePct).toFixed(0) + '%', over ? 'bad' : 'ok')}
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
        ${aiBlock(t)}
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
  { const first = $('[data-act]', el)?.dataset.id || all[0]?.id; if (first) S.aiRecord = { page: (location.hash || '#/').slice(2).split('?')[0], key: 'topup:' + first }; }   // v0.17.16: Tarahum AI knows the request on screen
  $$('[data-act]', el).forEach((b) => b.onclick = () => decideTopUp(byId[b.dataset.id], b.dataset.act));
  $$('[data-load]', el).forEach((b) => b.onclick = () => markLoaded(byId[b.dataset.load]));
  // v0.17.16 (agreed 27 Dec 2026): the review runs by itself when a request opens without one
  $$('[data-aiauto]', el).forEach(async (box) => {
    const id = box.dataset.aiauto; AI_AUTO_TRIED.add(id);
    try { await api(`/api/topups/${id}/ai-review`, { method: 'POST' }); route(); }
    catch (e) { box.innerHTML = `${esc(tr('Tarahum AI could not review it now'))}: ${esc(e.message)} <button class="sm" data-aireview="${id}">${tr('Try again')}</button>`;
      $('[data-aireview]', box).onclick = async () => { await api(`/api/topups/${id}/ai-review`, { method: 'POST' }); route(); }; }
  });
  $$('[data-aireview]', el).forEach((b) => b.onclick = async () => {
    b.disabled = true; b.textContent = 'Tarahum AI is reading…';
    try { await api(`/api/topups/${b.dataset.aireview}/ai-review`, { method: 'POST' }); route(); } catch (e) { toast(e.message, 'bad'); b.disabled = false; }
  });
  $$('[data-reimb]', el).forEach((b) => b.onclick = () => modal('Mark processed for payment', `
      <p class="muted">The claim goes to finance to be paid with the employee's next salary.</p>${field('Note (optional)', '<textarea name="note"></textarea>', 'full')}`,
    [{ label: 'Cancel' }, { label: 'Mark processed', cls: 'success', onClick: async (m, close) => {
      await api(`/api/reimbursements/${b.dataset.reimb}/processed`, { method: 'POST', body: { note: readForm(m).note || null } });
      close(); toast('Processed', 'ok'); route();
    } }]));
  // Invoice photo and signature shown inline (they need the sign-in token, so they are fetched)
  $$('[data-docimg]', el).forEach(async (img) => {
    try {
      const r = await api(`/api/topups/${img.dataset.docimg}/documents/${encodeURIComponent(img.dataset.name)}`, { raw: true });
      img.src = URL.createObjectURL(await r.blob());
      img.onclick = () => openDocument(`/api/topups/${img.dataset.docimg}/documents/${encodeURIComponent(img.dataset.name)}`, img.dataset.name || tr('Document'));
    } catch { /* ignore */ }
  });
  $$('[data-justify]', el).forEach((b) => b.onclick = () => justifyTopUp(byId[b.dataset.justify]));
  $$('[data-upload]', el).forEach((b) => b.onclick = () => justifyTopUp(byId[b.dataset.upload], true));
  $$('[data-doc]', el).forEach((a) => a.onclick = async (e) => {
    e.preventDefault();
    openDocument(`/api/topups/${a.dataset.doc}/documents/${encodeURIComponent(a.dataset.name)}`, a.dataset.name || tr('Document'));
  });
}

// v0.17.16 (agreed 27 Dec 2026): approve the amount to LOAD, worked out by the rules; only an admin or super user can go above it, with a reason
function topUpRule(t) {
  const deduct = t.owed && t.owed.method === 'ReduceTopUp' ? Number(t.owed.aed || 0) : 0;
  return { deduct, rule: Math.max(0, Math.round(Number(t.loadAed ?? (t.requestedAmountAed - deduct)))) };
}
function canOverrideTopUp() { return S.me?.role === 'Admin' || !!S.me?.isSuperUser; }
function approveAmountHtml(t) {
  const { deduct, rule } = topUpRule(t);
  const how = deduct > 0
    ? `${tr('Requested')} <b>${aed(t.requestedAmountAed)}</b> − <b>${aed(deduct)}</b> ${tr('Tarahum fuel used for personal km')} = <b>${aed(rule)} AED</b>`
    : `${tr('As requested')}: <b>${aed(rule)} AED</b>`;
  return `<div class="notice info full" style="margin-bottom:6px">✦ ${tr('Amount to load by the rules')}: <b style="font-size:16px">${aed(rule)} AED</b><div class="small" style="margin-top:4px">${how}</div></div>
    ${field(tr('Amount to load (AED)'), `<input name="amount" data-type="number" type="number" step="1" min="1" ${canOverrideTopUp() ? '' : `max="${rule}"`} value="${rule}">`)}
    <div class="small muted full">${canOverrideTopUp() ? tr('You can approve less. Approving more than the rules allow needs a reason in the note; it is saved in the audit log.') : tr('You can approve less, not more. Only an admin or super user can approve more than the rules allow.')}</div>`;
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
      ${action === 'Approve' ? approveAmountHtml(t) : ''}
      ${field(cfg.label, '<textarea name="note"></textarea>', 'full')}
    </div>`,
  [{ label: 'Cancel' }, { label: cfg.btn, cls: cfg.cls, onClick: async (m, close) => {
    const f = readForm(m);
    if (action === 'Approve' && f.amount != null) {
      const { rule } = topUpRule(t);
      if (f.amount > rule && !canOverrideTopUp()) { toast(tr('The most you can approve is') + ` ${aed(rule)} AED`, 'err'); return; }
      if (f.amount > rule && !f.note) { toast(tr('Write the reason for approving more than the rules allow.'), 'err'); return; }
    }
    await api(`/api/topups/${t.id}/decide`, { method: 'POST', body: { action, note: f.note || null, amount: f.amount ?? null } });
    close(); toast('Saved', 'ok'); route();
  } }]);
}

function markLoaded(t) {
  modal('Mark as processed (card loaded)', `
    <p class="muted">Load <b>${aed(t.loadAed ?? t.requestedAmountAed)} AED</b> on ENOC card ••${esc(t.cardLast4 || '')} for ${esc(t.employee)}, then record it here. This adds the amount to the card balance and closes the request.</p>
    ${t.owed && t.owed.method === 'ReduceTopUp' ? `<div class="notice warn" style="margin-bottom:10px">Requested ${aed(t.requestedAmountAed)} AED − ${aed(t.owed.aed)} AED of Tarahum fuel used for personal km = <b>${aed(t.loadAed)} AED</b>.</div>` : ''}
    <div class="form">
      ${field('Amount loaded (AED)', `<input name="amountAed" data-type="number" type="number" step="1" value="${Number(t.loadAed ?? t.requestedAmountAed)}">`)}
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
      ${s?.account ? fuelTiles(s.account) : `<div class="tile"><div class="label">Fuel your trips need</div><div class="value">${s ? aed(s.expectedCostAed) : '0.00'}</div><div class="sub">AED</div></div>`}
      <div class="tile"><div class="label">Fuel bills</div><div class="value">${s ? aed(s.receiptsAed) : '0.00'}</div><div class="sub">AED · ${s ? s.receipts : 0} bills</div></div>
      <div class="tile ${real.length ? 'warn' : 'ok'}"><div class="label">Items to explain</div><div class="value">${real.length}</div><div class="sub">${real.length ? 'see below' : 'all good'}</div></div>
    </div>
    <div id="usageMe"></div>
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
  usageBlock(month, S.me.id).then((h) => { const u = $('#usageMe', el); if (u) u.innerHTML = h; });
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
  const shown = list.filter((e) => !filter || (filter === 'drivers' ? e.isDriver : filter === 'fleet' ? (e.fleetRole && e.fleetRole !== 'None') : filter === 'inactive' ? !e.isActive : true));
  const byId = Object.fromEntries(list.map((e) => [e.id, e]));
  // v0.13.2: staff still on the old guessable first password (Tarahum@ + first name)
  if (isAdmin()) api('/api/admin/employees/old-first-passwords').then((o) => {
    if (!o.count || !$('#oldPw')) return;
    $('#oldPw').innerHTML = `<div class="card notice warn" style="display:flex;gap:10px;align-items:center;flex-wrap:wrap"><b>${o.count} ${tr('staff have not changed the old first password (Tarahum@ + first name), which anyone could guess.')}</b>
      <button class="primary" id="oldPwFix">${tr('Give them new random first passwords')}</button></div>`;
    $('#oldPwFix').onclick = async () => {
      if (!confirm(tr('Their old first passwords will stop working. You will get the list of new ones once - download it and give each person theirs. Continue?'))) return;
      try {
        const r = await api('/api/admin/employees/old-first-passwords/replace', { method: 'POST' });
        saveBlob(await exportModel(tableModel(tr('New first passwords'), fmtDate(new Date().toISOString()), [['Employee ID'], ['Name'], ['First password']],
          r.newPasswords.map((p) => [p.no, p.name, p.firstPassword])), 'xlsx'), 'New first passwords.xlsx');
        toast(`${r.count} ${tr('new first passwords made - the list was downloaded')}`, 'ok'); $('#oldPw').innerHTML = '';
      } catch (e) { fail(e); }
    };
  }).catch(() => {});
  el.innerHTML = `
    <div class="page-head"><div><h1>Employees</h1><div class="muted">${list.length} people · ${list.filter((e) => e.isDriver && e.isActive).length} drivers using the app</div></div>
      <div class="spacer"></div>${isAdmin() ? '<button id="imp">Import from Excel</button><button class="primary" id="add">+ Add employee</button>' : ''}</div>
    <div id="oldPw"></div>
    <div class="filters"><div class="tabs">${[['', 'All'], ['drivers', 'Drivers'], ['fleet', 'Fleet'], ['inactive', 'Inactive']].map(([k, l]) => `<button data-f="${k}" class="${k === filter ? 'active' : ''}">${l}</button>`).join('')}</div></div>
    <div class="card"><div class="table-wrap"><table><thead><tr><th>Name</th><th>Employee no.</th><th>Department / position</th><th>Role</th><th>Manager</th><th>Driver</th><th class="num">Cars</th><th>Last phone sync</th><th>Status</th></tr></thead>
    <tbody>${shown.length ? shown.map((e) => `<tr class="click" data-id="${e.id}"><td><b>${esc(e.fullName)}</b><div class="small muted">${esc(e.email || '')}</div></td>
      <td>${esc(e.employeeNo)}</td><td>${esc(e.department || '—')}<div class="small muted">${esc(e.jobTitle || '')}</div></td><td>${esc(ROLE_LABEL[e.role] || e.role)}${e.isSuperUser ? ' <span class="chip brand">Super user</span>' : ''}${e.fleetRole && e.fleetRole !== 'None' ? ` <span class="chip info">${esc(FLEET_ROLE[e.fleetRole])}</span>` : ''}</td><td>${esc(byId[e.managerId]?.fullName || '—')}</td>
      <td>${e.isDriver ? '✔' : ''}</td><td class="num">${e.vehicles}</td><td class="small">${e.lastSyncUtc ? fmtDT(e.lastSyncUtc) : '<span class="muted">never</span>'}</td>
      <td>${e.isActive ? '<span class="chip ok">Active</span>' : '<span class="chip info">Inactive</span>'}${e.lockedUntilUtc ? ' <span class="chip bad">Locked</span>' : ''}${e.isDriver && !e.locationConsentUtc ? ' <span class="chip warn" title="Has not accepted the location notice in the app yet">No consent yet</span>' : ''}</td></tr>`).join('')
      : '<tr><td colspan="9" class="empty">No employees.</td></tr>'}</tbody></table></div></div>`;
  $$('[data-f]', el).forEach((b) => b.onclick = () => (location.hash = '#/employees?f=' + b.dataset.f));
  const managers = list.filter((e) => e.role !== 'Employee' && e.isActive);
  const uniq = (k) => [...new Set(list.map((x) => (x[k] || '').trim()).filter(Boolean))].sort((a, b) => a.localeCompare(b));
  // Drop-down of the values already used, plus "Other…" to type a new one
  const pick = (name, label, values, cur) => field(label, `<select data-pick="${name}"><option value="">— none —</option>${values.map((v) => opt(v, v, cur)).join('')}
      ${cur && !values.includes(cur) ? opt(cur, cur, cur) : ''}<option value="__other">Other (type new)…</option></select>
      <input name="${name}" data-type="nullable" value="${esc(cur || '')}" hidden>`);
  const edit = async (e) => {
    const isNew = !e;
    e = e || { role: 'Employee', isActive: true, isDriver: true };
    const cards = isAdmin() ? await api('/api/admin/cards').catch(() => []) : [];
    const myCard = cards.find((c) => c.assignedEmployeeId === e.id && c.isActive);
    modal(isNew ? 'Add employee' : 'Edit ' + e.fullName, `<div class="form">
      ${e.lockedUntilUtc ? `<div class="notice warn full">Locked after 5 wrong passwords until ${fmtDT(e.lockedUntilUtc)}. Press Save to unlock now (reset the password too if they forgot it).</div>` : ''}
      ${e.locationConsentUtc ? `<div class="notice full">Accepted the location-tracking notice on ${fmtDT(e.locationConsentUtc)}.</div>` : ''}
      ${field('Full name', `<input name="fullName" value="${esc(e.fullName || '')}">`)}
      ${field('Employee number (used to log in)', `<input name="employeeNo" value="${esc(e.employeeNo || '')}">`)}
      ${field('Email', `<input name="email" data-type="nullable" value="${esc(e.email || '')}">`)}
      ${field('Mobile', `<input name="phone" data-type="nullable" value="${esc(e.phone || '')}">`)}
      ${pick('department', 'Department', uniq('department'), e.department)}
      ${pick('jobTitle', 'Job position', uniq('jobTitle'), e.jobTitle)}
      ${field('Role', `<select name="role">${ROLES.filter((r) => r !== 'Developer' || isDev() || e.role === 'Developer').map((r) => opt(r, ROLE_LABEL[r], e.role)).join('')}</select>`)}
      ${field('Fleet (vans / pickups)', `<select name="fleetRole">${[['None', 'Not in the fleet'], ['Driver', 'Driver'], ['Helper', 'Helper'], ['Supervisor', 'Fleet supervisor']].map(([v, l]) => opt(v, l, e.fleetRole || 'None')).join('')}</select>`)}
      ${field('Manager (approves their top-ups)', `<select name="managerId" data-type="nullable"><option value="">— none —</option>${managers.filter((m) => m.id !== e.id).map((m) => opt(m.id, m.fullName, e.managerId)).join('')}</select>`)}
      ${field(isNew ? 'First password – empty = TCF@ + first name (changed at first sign-in)' : 'Reset password (leave empty to keep)', `<div style="display:flex;gap:8px"><input name="newPassword" data-type="nullable" type="text" autocomplete="off" style="flex:1"><button type="button" class="sm" onclick="const f=this.closest('.form');const n=((f.querySelector('[name=fullName]')||{}).value||'').trim().split(/\\s+/)[0].replace(/[^A-Za-z\\u0600-\\u06FF]/g,'')||'Staff';this.previousElementSibling.value='TCF@'+n.charAt(0).toUpperCase()+n.slice(1).toLowerCase()">TCF@ + first name</button></div>`)}
      ${isAdmin() ? field('Fuel card', `<select name="cardId" data-type="nullable"><option value="">— no card —</option>${cards.filter((c) => c.isActive && (!c.assignedEmployeeId || c.assignedEmployeeId === e.id)).map((c) => opt(c.id, `${c.provider} ••${c.cardLast4}${c.label ? ' · ' + c.label : ''}`, myCard?.id)).join('')}</select>`) : ''}
      ${!isNew ? `<div class="field"><label>Staff agreement</label><div style="padding:8px 0">${e.signed ? '<span class="chip ok">Signed</span>' : '<span class="chip warn">Not signed yet</span>'}</div></div>` : ''}
      <label class="check full"><input type="checkbox" name="isDriver" ${e.isDriver ? 'checked' : ''}> Uses the app / drives for work</label>
      <label class="check full"><input type="checkbox" name="noCarForWork" ${e.noCarForWork ? 'checked' : ''}> Does not use own car for Tarahum work (no car registration needed)</label>
      ${isDev() ? `<label class="check full"><input type="checkbox" name="isSuperUser" ${e.isSuperUser ? 'checked' : ''}> Super user (developer access: settings, branding, system) — keeps the role above for approvals</label>` : ''}
      ${field(tr('Driving licence valid until'), `<input type="date" name="licenceExpiry" value="${e.licenceExpiry || ''}">`)}
      <label class="check full"><input type="checkbox" name="isVehicleInspector" ${e.isVehicleInspector ? 'checked' : ''}> ${tr('Vehicle inspector (weekly inspections and checklist)')}</label>
      <div class="full small muted" style="margin:-4px 0 4px 28px">👥 ${tr('Primary inspector, secondary inspector and head of supervisors are chosen in')} <a href="/nexus#settings/people" target="_top">${tr('Settings → Fleet roles')}</a>.</div>
      <label class="check full"><input type="checkbox" name="isActive" ${e.isActive ? 'checked' : ''}> Active</label></div>
      ${isAdmin() ? '' : '<div class="notice warn" style="margin-top:14px">Only the Admin account can change employee details. Sign in as admin to edit.</div>'}`,
    isAdmin() && ((e.role !== 'Developer' && !e.isSuperUser) || isDev()) ? [{ label: 'Cancel' }, { label: 'Save', cls: 'primary', onClick: async (m, close) => {
      const f = readForm(m);
      const cardId = f.cardId; delete f.cardId;
      let id = e.id;
      if (isNew) { const r = await api('/api/admin/employees', { method: 'POST', body: f }); id = r?.id || r; }
      else await api('/api/admin/employees/' + e.id, { method: 'PUT', body: f });
      // fuel card: move it to this employee (and free the old one)
      if (isAdmin() && id && typeof id === 'string' && (cardId || null) !== (myCard?.id || null)) {
        const put = (c, who) => api('/api/admin/cards/' + c.id, { method: 'PUT', body: { provider: c.provider, cardLast4: c.cardLast4, label: c.label || null,
          assignedEmployeeId: who, standardTopUpAed: c.standardTopUpAed, isActive: c.isActive } });
        if (myCard) await put(myCard, null);
        const nc = cards.find((c) => c.id === cardId);
        if (nc) await put(nc, id);
      }
      close(); toast('Saved', 'ok'); route();
    } }] : [{ label: 'Close' }]);
  };
  document.addEventListener('change', (ev) => {
    const sel = ev.target.closest?.('select[data-pick]'); if (!sel) return;
    const inp = sel.parentElement.querySelector(`input[name="${sel.dataset.pick}"]`);
    if (sel.value === '__other') { inp.hidden = false; inp.value = ''; inp.placeholder = tr('Type the new value'); inp.focus(); }
    else { inp.hidden = true; inp.value = sel.value; }
  });
  if ($('#add')) $('#add').onclick = () => edit(null);
  if ($('#imp')) $('#imp').onclick = () => importEmployees(list);
  $$('tr[data-id]', el).forEach((tr) => tr.onclick = () => edit(byId[tr.dataset.id]));
}

/** Loads SheetJS (Excel reader) once, from the CDN. */
function loadXlsx() {
  if (window.XLSX) return Promise.resolve(window.XLSX);
  return new Promise((res, rej) => {
    const sc = document.createElement('script');
    sc.src = 'https://cdnjs.cloudflare.com/ajax/libs/xlsx/0.18.5/xlsx.full.min.js';
    sc.onload = () => res(window.XLSX); sc.onerror = () => rej(new Error('Could not load the Excel reader. Check the internet connection.'));
    document.head.appendChild(sc);
  });
}

/** HR employee list (Excel) -> preview -> import. Columns are found by their header names. */
function importEmployees(current) {
  const inp = document.createElement('input');
  inp.type = 'file'; inp.accept = '.xlsx,.xls,.csv';
  inp.onchange = async () => {
    const file = inp.files[0]; if (!file) return;
    try {
      const XLSX = await loadXlsx();
      const wb = XLSX.read(await file.arrayBuffer(), { type: 'array' });
      const raw = XLSX.utils.sheet_to_json(wb.Sheets[wb.SheetNames[0]], { defval: '' });
      const pick = (r, ...names) => {
        const k = Object.keys(r).find((h) => names.some((n) => h.trim().toLowerCase() === n));
        return k ? String(r[k]).trim() : '';
      };
      const rows = raw.map((r) => ({
        employeeNo: pick(r, 'employee id', 'employee no', 'employee number', 'staff no', 'id'),
        fullName: pick(r, 'employee name', 'name', 'full name'),
        department: pick(r, 'department'),
        jobTitle: pick(r, 'job position', 'position', 'job title'),
        managerName: pick(r, 'manager', 'direct manager', 'line manager'),
        email: pick(r, 'work email', 'email'),
      })).filter((r) => r.employeeNo && r.fullName);
      if (!rows.length) throw new Error('No employees found. The file needs the columns "Employee ID" and "Employee Name".');
      const known = new Set(current.map((e) => e.employeeNo.toUpperCase()));
      const newCount = rows.filter((r) => !known.has(r.employeeNo.toUpperCase())).length;
      const opts = rows.map((r) => `<option value="${esc(r.employeeNo)}">${esc(r.fullName)} (${esc(r.employeeNo)})</option>`).join('');
      const hasNo = (no) => rows.some((r) => r.employeeNo.toUpperCase() === no);
      const demo = await api('/api/admin/demo-data').catch(() => ({ exists: false }));
      modal('Import employees', `
        <p><b>${rows.length}</b> employees found in <b>${esc(file.name)}</b>: <b>${newCount}</b> new, <b>${rows.length - newCount}</b> already in Tarahum Logistics (their details will be updated).</p>
        <div class="form">
          ${field('Procurement manager (2nd approval)', `<select name="procurementManagerNo"><option value="">— none —</option>${opts}</select>`)}
          ${field('Procurement (loads the card)', `<select name="procurementNo"><option value="">— none —</option>${opts}</select>`)}
        </div>
        <div class="notice" style="margin-top:14px">Each person is linked to the manager named in the file, so their top-up requests go to that manager first.
          Each new person gets a random first password (shown after the import, download the list), and must choose their own password at first sign-in.</div>
        ${demo.exists ? '<label class="check" style="margin-top:12px"><input type="checkbox" name="removeDemo" data-type="bool" checked> Also remove the sample (demo) data</label>' : ''}`,
        [{ label: 'Cancel' }, { label: `Import ${rows.length} employees`, cls: 'primary', onClick: async (m, close) => {
          const f = readForm(m);
          if (f.removeDemo) await api('/api/admin/demo-data', { method: 'DELETE' });
          const r = await api('/api/admin/employees/import', { method: 'POST', body: { rows, procurementManagerNo: f.procurementManagerNo || null, procurementNo: f.procurementNo || null } });
          S.people = null;
          close();
          const csv = 'Employee ID,Name,First password\n' + r.newPasswords.map((p) => `${p.no},"${p.name}",${p.firstPassword}`).join('\n');
          modal('Import finished', `
            <p><b>${r.created}</b> added · <b>${r.updated}</b> updated · <b>${r.managers}</b> managers linked.</p>
            ${r.notFound.length ? `<div class="notice warn">Manager not found for:<br>${r.notFound.map(esc).join('<br>')}</div>` : '<div class="ok-box">Every employee is linked to their direct manager.</div>'}
            ${r.newPasswords.length ? '<p class="muted" style="margin-top:12px">Download the list of first passwords to give to new staff.</p>' : ''}`,
            [...(r.newPasswords.length ? [{ label: 'Download first passwords', onClick: async () => {
              saveBlob(await exportModel(tableModel(tr('First passwords'), fmtDate(new Date().toISOString()), [['Employee ID'], ['Name'], ['First password']],
                r.newPasswords.map((p) => [p.no, p.name, p.firstPassword])), 'xlsx'), 'First passwords.xlsx');
              return false;
            } }] : []), { label: 'Done', cls: 'primary', onClick: async (mm, c) => { c(); route(); } }]);
        } }]);
      const sel = (n, v) => { const x = $(`.modal [name=${n}]`); if (x && hasNo(v)) x.value = v; };
      sel('procurementManagerNo', 'TCF007'); sel('procurementNo', 'TCF023');
    } catch (e) { toast(e.message, 'error'); }
  };
  inp.click();
}

// =====================================================================
// Setup: cars
// =====================================================================
async function pageCars(el) {
  const [cars, emps] = await Promise.all([api('/api/admin/vehicles'), api('/api/admin/employees')]);
  const byId = Object.fromEntries(cars.map((c) => [c.id, c]));
  el.innerHTML = `
    <div class="page-head"><div><h1>Cars</h1><div class="muted">${cars.length} cars · staff can also add their own car from the app</div></div>
      <div class="spacer"></div><button id="impCars">📥 ${tr('Import vehicles from Excel')}</button><button class="primary" id="add">+ Add car</button></div>
    <div id="dupHost"></div>
    <div class="card"><div class="table-wrap"><table><thead><tr><th>Plate</th><th>Car</th><th>Owner / driver</th><th>Fuel</th><th class="num">Tank (L)</th>
      <th class="num">Maker's L/100</th><th class="num">Figure used</th><th class="num">Measured (check)</th><th class="num">Last odometer</th><th>Odometer camera</th><th>Status</th></tr></thead>
    <tbody>${cars.length ? cars.map((c) => `<tr class="click" data-id="${c.id}"><td><b>${esc(c.plateNumber)}</b>${carTypeChip(c)}</td><td>${esc(c.make)} ${esc(c.model)} ${c.year || ''}</td>
      <td>${esc(c.owner)}${c.holder ? `<div class="small muted">${tr('Now with')} ${esc(c.holder)}</div>` : ''}</td><td>${esc(GRADES[c.fuelGrade])}</td><td class="num">${n0(c.tankCapacityLitres)}</td><td class="num">${n1(c.ratedLPer100Km)}</td>
      <td class="num"><b>${n1(c.figureLPer100Km)}</b><div class="small muted">${esc(FIG_SRC[c.startingFigureSource] || c.startingFigureSource || '—')}</div></td>
      <td class="num">${c.measuredLPer100Km ? `${n1(c.measuredLPer100Km)}<div class="small muted">${n0(c.measuredKm)} km</div>` : '<span class="muted">not enough bills yet</span>'}</td><td class="num">${n0(c.lastOdometerKm)}</td>
      <td>${c.hasOdometerProfile ? '<span class="chip ok">Set up</span>' : '<span class="chip info">Not yet</span>'}</td>
      <td>${c.isActive ? '<span class="chip ok">Active</span>' : '<span class="chip info">Inactive</span>'}</td></tr>`).join('')
      : '<tr><td colspan="11" class="empty">No cars yet.</td></tr>'}</tbody></table></div></div>
    <div class="notice" style="margin-top:16px">💡 Every trip is costed at the <b>maker’s official figure × ${n1(1.2)}</b> for UAE driving (heat, air conditioning and traffic). The figure from the bills is shown only as a check and never changes the cost. Changing a car’s figure needs a source, is logged, and recalculates its trips from the date you choose.</div>`;
  const edit = (c) => {
    setTimeout(wireCarPickers, 0);
    const isNew = !c;
    c = c || { fuelGrade: 'Special95', tankCapacityLitres: 60, ratedLPer100Km: 8, cityFactor: 1.15, odometerDigitCount: 6, isActive: true };
    modal(isNew ? 'Add car' : 'Edit ' + c.plateNumber, `<div class="form">
      ${field('Owner / driver', `<select name="employeeId" data-type="nullable"><option value="">${tr('— no one —')}</option>${emps.filter((e) => e.isActive).map((e) => opt(e.id, e.fullName + ' (' + e.employeeNo + ')', c.employeeId)).join('')}</select>`, 'full')}
      ${field(tr('Car type'), `<select name="ownership">${[['Personal', tr('Personal (the employee’s own car)')], ['TarahumAssigned', tr('Tarahum car with a main user (also shared)')], ['TarahumPool', tr('Tarahum pool car (anyone takes it)')]].map(([k, l]) => opt(k, l, c.ownership || 'Personal')).join('')}</select>`, 'full')}
      ${c.registeredOwner ? `<div class="full small ${(c.registeredOwner === 'Tarahum') !== ['TarahumAssigned', 'TarahumPool'].includes(c.ownership) ? 'bad' : 'muted'}">${tr('Registration card owner (Tarahum AI)')}: ${tr(c.registeredOwner === 'Tarahum' ? 'Tarahum' : 'not Tarahum')}</div>` : ''}
      ${!isNew && ['TarahumAssigned', 'TarahumPool'].includes(c.ownership) ? `<div class="full"><button type="button" class="sm" id="carRep">${tr('Who drove it: custody and fuel check')}</button></div>` : ''}
      ${typeof plateFields === 'function' ? plateFields(c.plateNumber) : field('Plate number', `<input name="plateNumber" value="${esc(c.plateNumber || '')}" placeholder="DXB A 12345">`)}
      ${field('Fuel grade', `<select name="fuelGrade">${Object.entries(GRADES).map(([k, v]) => opt(k, v, c.fuelGrade)).join('')}</select>`)}
      ${field('Make', `<input name="make" id="carMake" list="carMakes" autocomplete="off" value="${esc(c.make || '')}" placeholder="Type to search, e.g. Toyota"><datalist id="carMakes"></datalist>`)}
      ${field('Model', `<input name="model" id="carModel" list="carModels" autocomplete="off" value="${esc(c.model || '')}" placeholder="Type to search, e.g. Corolla"><datalist id="carModels"></datalist>`)}
      ${field('Model year', `<select name="year" data-type="number"><option value="">— choose —</option>${carYears().map((y) => opt(y, y, c.year)).join('')}</select>`)}
      ${field('Tank size (litres)', `<input name="tankCapacityLitres" data-type="number" type="number" value="${c.tankCapacityLitres}">`)}
      ${field('Rated consumption (L/100 km)', `<input name="ratedLPer100Km" data-type="number" type="number" step="0.1" value="${c.ratedLPer100Km}">`)}
      ${field('Where the maker’s figure comes from (needed when you change it)', `<input name="figureSource" data-type="nullable" placeholder="e.g. Toyota UAE brochure 2024, page 12" value="">`, 'full')}
      ${field('Recalculate trips from (when the figure changes)', `<input name="figureFrom" data-type="nullable" type="date" value="${new Date(Date.now() + 4 * 3600000).toISOString().slice(0, 8)}01">`)}
      ${c.figureSourceNote ? `<div class="full small muted">${esc(c.figureSourceNote)}</div>` : ''}
      ${field('Odometer digits', `<input name="odometerDigitCount" data-type="number" type="number" min="4" max="7" value="${c.odometerDigitCount}">`)}
      ${!isNew ? field(tr('Falcon tracker IMEI'), `<input name="trackerImei" data-nomic inputmode="numeric" maxlength="20" value="${esc(c.trackerImei || '')}" placeholder="869066062147831">`) : ''}
      <label class="check"><input type="checkbox" name="isActive" ${c.isActive ? 'checked' : ''}> Active</label></div>`,
    [...(!isNew ? [{ label: '🗑 ' + tr('Delete'), cls: 'danger', onClick: async (m, close) => { close(); deleteVehicle(c.id, c.plateNumber); } }] : []),
     { label: 'Cancel' }, { label: 'Save', cls: 'primary', onClick: async (m, close) => {
      const f = readForm(m);
      if (typeof plateJoin === 'function' && 'plateNum' in f) f.plateNumber = plateJoin(f);   // v0.17.48: plate code + plate number
      const imeiNew = f.trackerImei; delete f.trackerImei;
      if (!isNew && imeiNew !== undefined && imeiNew !== (c.trackerImei || '')) await api('/api/falcon/imei', { method: 'PUT', body: { vehicleId: c.id, imei: imeiNew } });   // v0.17.49
      if (!f.plateNumber) throw new Error(tr('Plate number is needed.'));
      // v0.17.55: the owner / driver may be left empty; a super user is not stopped by the other checks
      if (!isDev() && (!f.make || !f.model)) throw new Error('Choose the make and model.');
      if (!isDev() && !isNew && f.make === c.make && f.model === c.model && Math.abs(f.ratedLPer100Km - c.ratedLPer100Km) > 0.05 && !f.figureSource) throw new Error(tr('Say where the new maker’s figure comes from.'));
      let r;
      if (isNew) r = await api('/api/admin/vehicles', { method: 'POST', body: f });
      else r = await api('/api/admin/vehicles/' + c.id, { method: 'PUT', body: f });
      close(); toast(r && r.recalculatedTrips ? `${tr('Saved')} · ${r.recalculatedTrips} ${tr('trips recalculated')}` : 'Saved', 'ok'); route();
    } }]);
  };
  $('#add').onclick = () => edit(null);
  if (typeof dupBanner === 'function') dupBanner($('#dupHost', el));   // v0.17.43: one plate = one vehicle
  { const want = new URLSearchParams((location.hash.split('?')[1]) || '').get('edit');   // v0.17.51: opened from Vehicles & costs
    if (want && byId[want]) { edit(byId[want]); setTimeout(() => { const b = $('#carRep'); if (b) b.onclick = () => carReport(want); }, 30); history.replaceState(null, '', '#/cars'); } }
  if ($('#impCars')) $('#impCars').onclick = () => (typeof vehicleImport === 'function' ? vehicleImport() : null);   // v0.17.16
  $$('tr[data-id]', el).forEach((tr) => tr.onclick = () => { edit(byId[tr.dataset.id]); setTimeout(() => { const b = $('#carRep'); if (b) b.onclick = () => carReport(tr.dataset.id); }, 30); });
}

/** v0.15: Tarahum car / personal car marker */
function carTypeChip(c) {
  if (c.ownership === 'TarahumAssigned') return ` <span class="chip info small">${tr('Tarahum · main user')}</span>`;
  if (c.ownership === 'TarahumPool') return ` <span class="chip info small">${tr('Tarahum · pool')}</span>`;
  return '';
}

/** v0.15 (agreed 24 Dec 2026): who had the Tarahum car, their km (work / personal), km nobody held, card fuel against the km */
async function carReport(id) {
  let r;
  try { r = await api(`/api/tarahum-cars/${id}/report`); } catch (e) { fail(e); return; }
  const rows = r.periods.map((p) => `<tr><td>${esc(p.employee || '—')}${p.assumed ? ` <span class="chip small">${tr('main user (nobody took it)')}</span>` : ''}</td>
    <td>${fmtDT(p.fromUtc)}</td><td>${p.toUtc ? fmtDT(p.toUtc) : `<b>${tr('now')}</b>`}</td><td class="num">${p.fromKm != null ? n0(p.fromKm) : '—'} → ${p.toKm != null ? n0(p.toKm) : '—'}</td>
    <td class="num"><b>${n1(p.km)}</b></td><td class="num">${n1(p.workKm)}</td><td class="num">${n1(p.personalKm)}</td></tr>`).join('');
  const gaps = (r.unassigned || []).map((g) => `<tr class="fx-low"><td><b>${tr('Nobody had the car')}</b></td><td>${fmtDT(g.fromUtc)}</td><td>${fmtDT(g.toUtc)}</td><td></td><td class="num"><b>${n1(g.km)}</b></td><td></td><td></td></tr>`).join('');
  modal(`${r.car.plate} · ${r.car.make} ${r.car.model}`, `
    <div class="small muted">${tr('Since')} ${fmtDate(r.fromUtc)} · ${tr(r.car.ownership === 'TarahumPool' ? 'Tarahum pool car' : 'Tarahum car with a main user')}${r.car.mainUser ? ` · ${tr('main user')} ${esc(r.car.mainUser)}` : ''}</div>
    <div class="tiles" style="margin:12px 0"><div class="tile"><div class="label">${tr('Driven')}</div><div class="value">${n0(r.totalKm)}</div><div class="sub">km</div></div>
      <div class="tile"><div class="label">${tr('Fuel the km needed')}</div><div class="value">${n1(r.neededLitres)}</div><div class="sub">L · ${n1(r.lPer100Km)} L/100 km</div></div>
      <div class="tile"><div class="label">${tr('Card fuel')}</div><div class="value">${n1(r.cardLitres)}</div><div class="sub">L · ${aed(r.cardAed)} AED</div></div>
      <div class="tile ${r.unexplainedLitres > 0 ? 'bad' : ''}"><div class="label">${tr('Not explained')}</div><div class="value">${n1(r.unexplainedLitres)}</div><div class="sub">L ${tr('beyond the km and one tank')}</div></div>
      ${r.unassignedKm > 0 ? `<div class="tile bad"><div class="label">${tr('Nobody had it')}</div><div class="value">${n0(r.unassignedKm)}</div><div class="sub">km</div></div>` : ''}</div>
    <div class="table-wrap"><table><thead><tr><th>${tr('Who')}</th><th>${tr('From')}</th><th>${tr('To')}</th><th class="num">${tr('Odometer')}</th><th class="num">km</th><th class="num">${tr('Work')}</th><th class="num">${tr('Personal')}</th></tr></thead>
    <tbody>${rows}${gaps}${!rows && !gaps ? `<tr><td colspan="7" class="empty">${tr('No one has taken this car yet.')}</td></tr>` : ''}</tbody></table></div>
    <div class="small muted" style="margin-top:10px">${tr('Home to office counts as personal. Own fuel put in is a credit for that person’s next personal km.')}</div>`, [{ label: tr('Close') }], { wide: true });
}

const FIG_SRC = { catalog: 'Maker’s figure (car list)', 'engine size': 'Estimate from engine size', manual: 'Set by the office' };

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
    <div class="notice" style="margin-bottom:16px">🔄 <b>Automatic:</b> the UAE announces next month’s prices on the last day of each month. Tarahum Logistics searches trusted UAE news outlets every hour around the change of month and saves the prices only when <b>two independent sources agree</b>. Otherwise it asks you to confirm below. Trips and bills are re-calculated automatically when a price is saved.</div>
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
        ${field('Month', `<select name="month" data-type="number">${Array.from({ length: 12 }, (_, i) => opt(i + 1, new Date(Date.UTC(2000, i, 1)).toLocaleString(LOCALE, { month: 'long', timeZone: 'UTC' }), now[1])).join('')}</select>`)}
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
// v0.14.2 Clean data (developer only): test donors, card balances, fresh start
// =====================================================================
async function pageCleanup(el) {
  const [donors, cards, counts] = await Promise.all([api('/api/admin/cleanup/donors'), api('/api/admin/cleanup/cards'), api('/api/admin/cleanup/counts')]);
  const picked = new Set(donors.filter((d) => d.looksTest).map((d) => d.key));
  el.innerHTML = `
    <div class="page-head"><div><h1>${tr('Clean data')}</h1><div class="muted">${tr('Remove test donors, set card balances, and start fresh when the system goes live')}</div></div></div>
    <div class="card"><h2>1 · ${tr('Test donors')}</h2>
      <div class="muted small">${tr('Donors with “test” in the name are ticked for you. Tick any other test donors yourself. Deleting removes the donor with all visits, pictures, items and voice notes.')}</div>
      <div class="cl-bar"><input id="clQ" placeholder="${esc(tr('Search name or phone'))}">
        <button class="sm" id="clAll">${tr('Tick shown')}</button><button class="sm" id="clNone">${tr('Untick all')}</button>
        <span class="grow"></span><button class="danger" id="clDel"></button></div>
      <div class="table-wrap"><table class="table cl-t"><thead><tr><th></th><th>${tr('Donor')}</th><th>${tr('Phone')}</th><th>${tr('Visits')}</th><th>${tr('Items')}</th><th>${tr('Pictures')}</th><th>${tr('Last visit')}</th></tr></thead>
        <tbody id="clRows"></tbody></table></div></div>
    <div class="card"><h2>2 · ${tr('Fuel card balances')}</h2>
      <div class="muted small">${tr('Type the real balance on each card (from ENOC). The app adds one “balance set” entry for the difference.')}</div>
      <div class="table-wrap"><table class="table"><thead><tr><th>${tr('Card')}</th><th>${tr('Holder')}</th><th>${tr('In the app now')}</th><th>${tr('Real balance (AED)')}</th></tr></thead><tbody>
      ${cards.map((c) => `<tr><td>${esc(c.provider)} ••${esc(c.cardLast4)}${c.label ? ` <span class="muted">${esc(c.label)}</span>` : ''}</td><td>${esc(c.holder || '—')}</td><td>${aed(c.balanceAed)}</td>
        <td><input type="number" step="0.01" min="0" class="cl-bal" data-card="${c.id}" placeholder="${aed(c.balanceAed)}" style="max-width:140px"></td></tr>`).join('') || `<tr><td colspan="4" class="muted">${tr('No active cards.')}</td></tr>`}
      </tbody></table></div>
      <div style="margin-top:10px"><button class="primary" id="clCards">${tr('Save balances')}</button></div></div>
    <div class="card cl-danger"><h2>3 · ${tr('Fresh start (go-live)')}</h2>
      <p>${tr('Tick what to delete. Everything else stays as it is.')}</p>
      <div class="cl-parts">${(counts.parts || []).map((p) => `<label class="cl-part"><input type="checkbox" class="cl-pk" value="${p.key}">
        <span><b>${esc(tr(p.label))}</b> <span class="chip ${p.count ? 'warn' : ''}">${n0(p.count)}</span><small>${esc(tr(p.detail))}</small></span></label>`).join('')}</div>
      <div class="row" style="gap:8px;margin:6px 0"><button class="sm" id="clPAll">${tr('Tick all')}</button><button class="sm" id="clPNone">${tr('Untick all')}</button></div>
      <p class="small"><b>${tr('Never deleted:')}</b> ${tr('settings and keys (AI, TomTom, Tripo), About Tarahum, staff accounts and passwords, vehicles and Tarahum cars, fuel cards, places, fuel prices, agreements.')}</p>
      <div class="notice">${tr('First a full backup is saved on the server (database and pictures). If the backup fails, nothing is deleted. Ask everyone to open the app and sync before you do this.')}</div>
      <div class="cl-bar"><input id="clConfirm" placeholder="${esc(tr('Type DELETE to confirm'))}" style="max-width:240px"><button class="danger" id="clFresh" disabled>${tr('Back up and start fresh')}</button></div>
      <div id="clOut"></div></div>`;
  const rows = $('#clRows', el), delB = $('#clDel', el);
  const shown = () => { const q = $('#clQ', el).value.trim().toLowerCase(); return donors.filter((d) => !q || (d.name || '').toLowerCase().includes(q) || (d.phone || '').includes(q)); };
  const paint = () => {
    rows.innerHTML = shown().map((d) => `<tr class="${picked.has(d.key) ? 'cl-on' : ''}"><td><input type="checkbox" data-k="${esc(d.key)}" ${picked.has(d.key) ? 'checked' : ''}></td>
      <td>${esc(d.name)}${d.looksTest ? ` <span class="badge warn">${tr('test')}</span>` : ''}<div class="small muted">${esc(d.address || '')}</div></td>
      <td>${esc(d.phone || '—')}</td><td>${d.visits}</td><td>${d.items}</td><td>${d.photos}</td><td>${fmtDate(d.last)}</td></tr>`).join('') || `<tr><td colspan="7" class="muted">${tr('No donors.')}</td></tr>`;
    $$('input[data-k]', rows).forEach((c) => c.onchange = () => { c.checked ? picked.add(c.dataset.k) : picked.delete(c.dataset.k); paint(); });
    delB.textContent = `${tr('Delete ticked donors')} (${picked.size})`; delB.disabled = picked.size === 0;
  };
  paint();
  $('#clQ', el).oninput = paint;
  $('#clAll', el).onclick = () => { shown().forEach((d) => picked.add(d.key)); paint(); };
  $('#clNone', el).onclick = () => { picked.clear(); paint(); };
  delB.onclick = async () => {
    const names = donors.filter((d) => picked.has(d.key)).map((d) => d.name);
    if (!confirm(`${tr('Delete these donors and everything about them? This cannot be undone.')}\n\n${names.slice(0, 15).join('\n')}${names.length > 15 ? `\n+ ${names.length - 15}` : ''}`)) return;
    delB.disabled = true; delB.innerHTML = '<span class="spin"></span>';
    try { const r = await api('/api/admin/cleanup/donors/delete', { method: 'POST', body: { keys: [...picked] } }); toast(r.message, 'ok'); route(); } catch (e) { fail(e); paint(); }
  };
  $('#clCards', el).onclick = async () => {
    const body = $$('.cl-bal', el).filter((i) => i.value !== '').map((i) => ({ cardId: i.dataset.card, balanceAed: +i.value }));
    if (!body.length) { toast(tr('Type at least one balance.'), 'bad'); return; }
    try { const r = await api('/api/admin/cleanup/cards', { method: 'POST', body }); toast(r.message, 'ok'); route(); } catch (e) { fail(e); }
  };
  const conf = $('#clConfirm', el), fresh = $('#clFresh', el);
  const parts = () => $$('.cl-pk', el).filter((c) => c.checked).map((c) => c.value);
  const upd = () => { fresh.disabled = conf.value.trim() !== 'DELETE' || !parts().length; fresh.textContent = `${tr('Back up and delete ticked')} (${parts().length})`; };
  conf.oninput = upd; $$('.cl-pk', el).forEach((c) => c.onchange = () => { c.closest('.cl-part').classList.toggle('on', c.checked); upd(); });
  $('#clPAll', el).onclick = () => { $$('.cl-pk', el).forEach((c) => { c.checked = true; c.closest('.cl-part').classList.add('on'); }); upd(); };
  $('#clPNone', el).onclick = () => { $$('.cl-pk', el).forEach((c) => { c.checked = false; c.closest('.cl-part').classList.remove('on'); }); upd(); };
  upd();
  fresh.onclick = async () => {
    const names = $$('.cl-pk', el).filter((c) => c.checked).map((c) => c.closest('.cl-part').querySelector('b').textContent);
    if (!confirm(`${tr('Last check: after the backup, delete these?')}\n\n${names.join('\n')}`)) return;
    fresh.disabled = true; fresh.innerHTML = `<span class="spin"></span> ${tr('Backing up and deleting… (a few minutes)')}`;
    try {
      const r = await api('/api/admin/cleanup/fresh-start', { method: 'POST', body: { confirm: conf.value.trim(), parts: parts() } });
      $('#clOut', el).innerHTML = `<div class="notice ok" style="margin-top:10px">${esc(r.message)}</div>`;
      toast(tr('Fresh start done'), 'ok');
      setTimeout(() => route(), 2500);
    } catch (e) { fail(e); upd(); }
  };
}

// =====================================================================
// Setup: settings (+ demo data)
// =====================================================================
async function pageSettings(el) {
  const [s, demo, bk] = await Promise.all([api('/api/admin/settings'), api('/api/admin/demo-data').catch(() => ({ exists: false })),
    api('/api/admin/backup').catch(() => null)]);
  const days = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'];
  const hhmm = (t) => (t || '').slice(0, 5);
  const num = (name, label, step = 1, hint = '') => field(label + (hint ? ` (${hint})` : ''), `<input name="${name}" data-type="number" type="number" step="${step}" value="${s[name]}">`);
  el.innerHTML = `
    <div class="page-head"><div><h1>Settings</h1><div class="muted">Limits used for findings and top-up checks</div></div></div>
    <div class="grid two">
      <div class="card" data-sec="checks"><h2>Checks &amp; limits</h2><div class="form" id="sf">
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
        <div class="full">${isDev() ? '<button class="primary" id="save">Save settings</button>' : '<span class="muted">Only the developer can change settings.</span>'}</div>
      </div></div>
      <div>
        ${isDev() ? `<div class="card" data-sec="branding"><h2>Branding</h2>
          <div class="brand-preview">${brandLogo('preview-logo') || '<div class="no-logo">No logo yet</div>'}<div><b>${esc(S.brand.organizationName)}</b><div class="small muted">${esc(S.brand.copyright)}</div></div></div>
          <div class="form" id="bf" style="margin-top:12px">
            ${field('Organisation name', `<input name="organizationName" value="${esc(S.brand.organizationName)}">`, 'full')}
            <div class="field full"><span>Logo (PNG with transparent background works best)</span><input type="file" id="logo" accept=".png,.jpg,.jpeg,.svg,.webp"></div>
            <div class="full"><button class="primary" id="saveBrand">Save branding</button></div></div>
          <p class="small muted" style="margin-top:10px">Shown on the login page, the dashboard and printed reports. The developer credit (${DEVELOPER}) is part of the software.</p></div>` : ''}
        ${bk ? `<div class="card" data-sec="backup"><h2>Daily backup</h2>
          <p class="muted">The database is backed up every night at 02:00 (the last 14 days are kept). Set a copy folder on another drive, a file server or a OneDrive folder so a copy is kept off this PC — photos and receipts are copied there too.</p>
          <dl class="kv small"><dt>Last backup</dt><dd>${bk.lastOkUtc ? fmtDT(bk.lastOkUtc) : '<span class="chip warn">not yet</span>'}</dd>
            <dt>Result</dt><dd>${bk.lastResult ? esc(bk.lastResult) : '—'}</dd><dt>Saved in</dt><dd>${esc(bk.folder)}</dd></dl>
          <div class="form" style="margin-top:10px">
            ${field('Off-site copy folder (OneDrive or Google Drive folder on this PC)', `<input id="bkFolder" placeholder="e.g. C:\\Users\\Faraz\\OneDrive - Tarahum\\FuelTrack backup" value="${esc(bk.copyFolder || '')}"><div id="bkFound" class="small" style="margin-top:6px"></div>`, 'full')}
            <div class="full small muted">${tr('Choose a folder inside OneDrive or Google Drive on the server PC: the drive app then uploads each night\'s copy (database and photos) to the cloud. If the folder is missing, it shows on the Problems page.')}</div>
            <div class="full" style="display:flex;gap:8px;flex-wrap:wrap"><button id="bkSave">Save folder</button><button class="primary" id="bkRun">Back up now</button></div></div>
          ${bk.files.length ? `<details style="margin-top:10px"><summary class="small">Backup files (${bk.files.length})</summary><ul class="small">${bk.files.map((f) => `<li>${esc(f.name)} · ${f.sizeMb} MB</li>`).join('')}</ul></details>` : ''}</div>` : ''}
        ${isAdmin() ? `<div class="card" data-sec="office"><h2>🏢 ${tr('Tarahum office location')}</h2>
          <p class="muted small">${tr('Shown on every map. A car or van within the radius is at the office (trips start and end there, unloading is noticed, stops there are not counted).')}</p>
          <div id="offMap" style="height:220px;border-radius:12px;margin:8px 0"></div>
          <div class="form" id="off">
            ${field('Google Maps link of the office', '<input id="offLink" placeholder="https://maps.app.goo.gl/…">', 'full')}
            ${field('At the office within (metres)', '<input id="offR" type="number" min="100" max="3000" step="50">')}
            ${field('Or type the coordinates (lat, lng)', '<input id="offLL" placeholder="25.23, 55.56">')}
            <div class="full small muted" id="offState">…</div>
            <div class="full"><button class="primary" id="offSave">${tr('Save office location')}</button></div></div></div>` : ''}
        ${isAdmin() ? `<div class="card" data-sec="fleetroles"><h2>👥 ${tr('Fleet roles')}</h2>
          <p class="muted small">${tr('The primary vehicle inspector gets all vehicle work (inspections, checklists, papers, renewals, oil and service, bills, ENOC and fines) - only he is reminded and scored on it. The secondary inspector only confirms (2nd signature). The head of supervisors gets late tasks first and a summary every Thursday.')}</p>
          <div class="form" id="frForm"><span class="spin"></span></div></div>` : ''}
        ${isAdmin() ? `<div class="card" id="wrCard" data-sec="jobroles"><h2>🧩 ${tr('Job roles and KPIs')}</h2><div id="wrBody"><span class="spin"></span></div></div>` : ''}
        ${isAdmin() ? `<div class="card" id="fcCard" data-sec="falcon"><h2>📡 ${tr('Falcon GPS tracker')}</h2><div id="fcBody"><span class="spin"></span></div></div>` : ''}
        ${isDev() ? `<div class="card" id="pilotCard" data-sec="pilot"><h2>🧪 ${tr('Pilot mode')}</h2><div id="pilotBody"><span class="spin"></span></div></div>` : ''}
        ${isDev() ? `<div class="card" id="nxCard" data-sec="bmslink"><h2>🔗 ${tr('Tarahum BMS link')}</h2><div id="nxBody"><span class="spin"></span></div></div>` : ''}
        ${isAdmin() ? `<div class="card" data-sec="ai"><h2><span class="ai-chip big">✦ Tarahum AI</span> ${tr('settings')}</h2>
          <p class="muted small">Used for item photos, reading vehicle documents, market values, translating notes and turning voice notes into text. Keys stay on this server and are never sent to the phones. Without them the app still works, and the office fills those details in by hand.</p>
          <div class="form" id="aif">
            ${field('Google Gemini API key (free — photos, voice notes, documents, translation)', '<input name="geminiApiKey" type="text" class="secret" autocomplete="off" autocapitalize="off" spellcheck="false" data-lpignore="true" data-1p-ignore id="aiK4">', 'full')}
            ${field('Gemini model (auto = newest and best)', '<input name="geminiModel" id="aiGM" placeholder="auto">')}
            ${field('Value of donated items (% of the estimate)', '<input name="valuePercent" id="aiVP" type="number" min="10" max="200" step="5">')}
            ${field('Tarahum AI quality', `<select name="quality" id="aiQ"><option value="smart">${tr('Smart mix – quick live camera, strongest model for kept photos and prices (recommended)')}</option><option value="economy">${tr('Economy – lowest cost')}</option><option value="balanced">${tr('Balanced')}</option><option value="best">${tr('Best accuracy – highest cost')}</option></select>`)}
            ${field('Live prices on the camera', `<select name="livePrices" id="aiLP"><option value="auto">${tr('Auto – while Gemini allows (recommended)')}</option><option value="on">${tr('Always')}</option><option value="off">${tr('Off – names on the iPhone, details when captured')}</option></select>`)}
            <div class="full small muted">${tr('Optional paid services (used instead of Gemini when set):')}</div>
            ${field('Anthropic (Claude) API key', '<input name="anthropicApiKey" type="text" class="secret" autocomplete="off" autocapitalize="off" spellcheck="false" data-lpignore="true" data-1p-ignore id="aiK1">', 'full')}
            ${field('Claude model', '<input name="model" id="aiM">')}
            ${field('Speech-to-text model', '<input name="transcribeModel" id="aiT">')}
            ${field('OpenAI API key (voice notes to text)', '<input name="openAiApiKey" type="text" class="secret" autocomplete="off" autocapitalize="off" spellcheck="false" data-lpignore="true" data-1p-ignore id="aiK2">', 'full')}
            ${field('Google Maps key (optional, road distances)', '<input name="googleMapsApiKey" type="text" class="secret" autocomplete="off" autocapitalize="off" spellcheck="false" data-lpignore="true" data-1p-ignore id="aiK3">', 'full')}
            ${field('TomTom key (free, live traffic for drivers: developer.tomtom.com)', '<input name="tomTomApiKey" type="text" class="secret" autocomplete="off" autocapitalize="off" spellcheck="false" data-lpignore="true" data-1p-ignore id="aiK5">', 'full')}
            ${field('Tripo3D key (real 3D model of each vehicle from its inspection photos: platform.tripo3d.ai)', '<input name="tripo3dApiKey" type="text" class="secret" autocomplete="off" autocapitalize="off" spellcheck="false" data-lpignore="true" data-1p-ignore id="aiK6">', 'full')}
            <div class="full small muted" id="aiState">…</div>
            <div class="full" style="display:flex;gap:8px;flex-wrap:wrap"><button class="primary" id="aiSave">Save AI settings</button><button id="aiTest">Test Tarahum AI</button><button id="aiTripoTest">${tr('Test the Tripo3D key')}</button></div>
            <div class="full small" id="aiTestOut"></div>
            <div class="full small" id="voiceState"></div></div></div>` : ''}
        ${isDev() && demo.exists ? `<div class="card" data-sec="sample"><h2>Sample data</h2>
          <p class="muted">Sample staff, cars, trips and bills from testing are still in the system. Remove them before real use. Your real staff and data are not touched.</p>
          <button class="danger" id="demoDel">Remove sample data</button></div>` : ''}
        <div class="card" data-sec="about"><h2>About</h2><dl class="kv small"><dt>Dashboard</dt><dd>v0.7</dd><dt>API</dt><dd><a href="/swagger" target="_blank">Swagger</a></dd><dt>Health</dt><dd id="health">…</dd></dl></div>
      </div>
    </div>`;
  api('/api/health').then((h) => ($('#health').textContent = `OK · server v${h.version}`)).catch(() => ($('#health').textContent = 'not reachable'));
  if ($('#saveBrand')) $('#saveBrand').onclick = async () => {
    const fd = new FormData();
    fd.append('organizationName', readForm($('#bf')).organizationName);
    const file = $('#logo').files[0]; if (file) fd.append('logo', file);
    try { await api('/api/branding', { method: 'POST', form: fd }); await loadBranding(); toast('Branding saved', 'ok'); route(); } catch (e) { fail(e); }
  };
  if ($('#wrBody') && typeof workRolesCard === 'function') workRolesCard($('#wrBody'));   // v0.17.32
  if ($('#fcBody') && typeof falconCard === 'function') falconCard($('#fcBody'));   // v0.17.49
  if ($('#nxBody')) nexusCard($('#nxBody'));   // v0.17.61
  if ($('#pilotBody')) pilotCard($('#pilotBody'));   // v0.17.66
  if ($('#frForm')) api('/api/fleet/roles').then((r) => {
    const f = $('#frForm');
    const sel = (k, label, list) => field(label, `<select name="${k}"><option value="">— ${tr('none')} —</option>${list.map((p) => `<option value="${p.id}" ${r[k] === p.id ? 'selected' : ''}>${esc(p.fullName)}${p.isVehicleInspector ? ' · ' + tr('inspector') : ''}</option>`).join('')}</select>`);
    const sup = r.people.filter((p) => p.fleetRole === 'Supervisor' || p.isVehicleInspector);
    f.innerHTML = sel('primaryInspectorId', 'Primary vehicle inspector', sup) + sel('secondInspectorId', 'Secondary inspector (confirms only)', sup) +
      sel('headSupervisorId', 'Head of supervisors', r.people.filter((p) => p.fleetRole === 'Supervisor')) +
      sel('warehouseReceiverId', 'Warehouse receiver (gets the receiving reminders)', r.people) + sel('warehouseBackupId', 'Warehouse receiver – backup', r.people) +
      field('A donor not reached by this time is late', `<input type="time" name="lateAt" value="${esc(r.lateAt || '13:30')}" style="max-width:160px">`) +
      `<div class="full"><button class="primary" id="frSave">${tr('Save fleet roles')}</button></div>`;
    $('#frSave').onclick = (e) => runBusy(e.currentTarget, async () => {
      const v = (k) => $(`[name="${k}"]`, f).value || null;
      try { await api('/api/admin/fleet/roles', { method: 'POST', body: { primaryInspectorId: v('primaryInspectorId'), secondInspectorId: v('secondInspectorId'), headSupervisorId: v('headSupervisorId'), warehouseReceiverId: v('warehouseReceiverId'), warehouseBackupId: v('warehouseBackupId'), lateAt: v('lateAt') } }); OFFICE_P = null; toast(tr('Fleet roles saved'), 'ok'); } catch (err) { fail(err); }
    });
  }).catch(() => { $('#frForm').innerHTML = ''; });
  if ($('#off')) {
    let offMap = null, offMk = null;
    const showOff = (o) => {
      $('#offLink').value = o.link || ''; $('#offR').value = Math.round(o.radiusM || 500);
      $('#offState').innerHTML = `${o.fromLink ? '✓ ' + tr('Read from the link') : tr('Set by hand')} · <a href="https://www.google.com/maps?q=${o.lat},${o.lng}" target="_blank" rel="noopener">${o.lat.toFixed(6)}, ${o.lng.toFixed(6)}</a>`;
      if (typeof L === 'undefined') return;
      if (!offMap) { offMap = L.map($('#offMap'), { scrollWheelZoom: false }); addBaseMap(offMap); }
      offMap.setView([o.lat, o.lng], 15);
      offMk?.remove(); offMk = L.circle([o.lat, o.lng], { radius: o.radiusM || 500, color: '#16a34a', weight: 2, fill: false }).addTo(offMap);
    };
    OFFICE_P = null;
    api('/api/office').then(showOff).catch(() => ($('#offState').textContent = ''));
    $('#offSave').onclick = (e) => runBusy(e.currentTarget, async () => {
      const ll = $('#offLL').value.split(/[,\s]+/).map(Number).filter((x) => !isNaN(x) && x);
      const body = { link: $('#offLink').value.trim() || null, radiusM: +$('#offR').value || null, lat: ll.length === 2 ? ll[0] : null, lng: ll.length === 2 ? ll[1] : null };
      try { const o = await api('/api/admin/office', { method: 'POST', body }); OFFICE_P = null; showOff(o); $('#offLL').value = ''; toast(tr('Office location saved'), 'ok'); } catch (err) { fail(err); }
    });
  }
  if ($('#save')) $('#save').onclick = async () => {
    const f = readForm($('#sf'));
    const body = { ...s, ...f,
      workDayStart: f.workDayStart + ':00', workDayEnd: f.workDayEnd + ':00',
      weekendDays: $$('[data-day]', el).filter((c) => c.checked).map((c) => c.dataset.day),
      serverAddresses: $('#addr').value.split('\n').map((x) => x.trim()).filter(Boolean) };
    try { await api('/api/admin/settings', { method: 'PUT', body }); toast('Settings saved', 'ok'); } catch (e) { fail(e); }
  };
  if ($('#aif')) {
    api('/api/fleet/ai-settings').then((a) => {
      $('#aiM').value = a.model || ''; $('#aiT').value = a.transcribeModel || ''; $('#aiGM').value = a.geminiModel || ''; $('#aiVP').value = a.valuePercent ?? 100; $('#aiLP').value = a.livePrices || 'auto'; $('#aiQ').value = a.quality || 'smart';
      $('#aiK4').placeholder = a.geminiKey || 'not set';
      $('#aiK1').placeholder = a.anthropicKey || 'not set'; $('#aiK2').placeholder = a.openAiKey || 'not set'; $('#aiK3').placeholder = a.googleMapsKey || 'not set'; $('#aiK5').placeholder = a.tomTomKey || 'not set'; $('#aiK6').placeholder = a.tripoKey || 'not set';
      // v0.15.11: each saved key can be removed (e.g. Claude with no credit, so Gemini answers straight away)
      const KEYS = [['Gemini', a.geminiKey, 'clearGemini'], ['Claude', a.anthropicKey, 'clearAnthropic'], ['OpenAI', a.openAiKey, 'clearOpenAi'], ['Google', a.googleMapsKey, 'clearGoogle'], ['TomTom', a.tomTomKey, 'clearTomTom'], ['Tripo3D', a.tripoKey, 'clearTripo']];
      $('#aiState').innerHTML = `${tr('Saved keys')}: ${KEYS.map(([n, k, c]) => `${n} ${k ? `✓${n === 'Claude' ? ' (' + esc(k) + ')' : ''} <a href="#" class="small bad" data-clr="${c}" data-nm="${n}">${tr('Remove')}</a>` : '—'}`).join(' · ')}. ${tr('Leave a key empty to keep the saved one.')}`;
      $$('[data-clr]', $('#aiState')).forEach((x) => x.onclick = async (e) => {
        e.preventDefault();
        if (!confirm(`${tr('Remove the saved key')}: ${x.dataset.nm}?`)) return;
        try { await api('/api/fleet/ai-settings', { method: 'PUT', body: { [x.dataset.clr]: true } }); toast(tr('Removed'), 'ok'); route(); } catch (err) { fail(err); }
      });
    }).catch(() => ($('#aiState').textContent = ''));
    const voiceState = async () => {
      try {
        const v = await api('/api/fleet/voice/waiting');
        $('#voiceState').innerHTML = v.waiting ? `${tr('Voice notes waiting for text')}: <b>${v.waiting}</b> <button id="vRetry">${tr('Turn them into text now')}</button> <span id="vOut"></span>` : `${tr('Voice notes: all turned into text.')}`;
        if ($('#vRetry')) $('#vRetry').onclick = async () => {
          const b = $('#vRetry'); b.disabled = true; b.innerHTML = '<span class="spin"></span>';
          try { const r = await api('/api/fleet/voice/retry', { method: 'POST' }); toast(r.message, r.left ? 'bad' : 'ok'); $('#vOut').textContent = r.message; if (!r.left) voiceState(); } catch (e) { fail(e); }
          b.disabled = false; b.textContent = tr('Turn them into text now');
        };
      } catch { $('#voiceState').textContent = ''; }
    };
    voiceState();
    $('#aiTest').onclick = async () => {
      const b = $('#aiTest'); b.disabled = true; b.innerHTML = '<span class="spin"></span>';
      try { const r = await api('/api/fleet/ai-settings/test', { method: 'POST' }); $('#aiTestOut').innerHTML = `<span class="chip ${r.ok ? 'ok' : 'bad'}">${esc(tr(r.ok ? 'Working' : 'Not working'))}</span> ${esc(r.message)}`; }
      catch (e) { fail(e); }
      b.disabled = false; b.textContent = tr('Test Tarahum AI');
    };
    // keys are sent only when typed or pasted by the person (never a value the browser filled in by itself)
    ['#aiK1', '#aiK2', '#aiK3', '#aiK4', '#aiK5', '#aiK6'].forEach((k) => { const i = $(k); i.value = ''; i.dataset.typed = ''; i.addEventListener('input', () => (i.dataset.typed = '1')); });
    $('#aiSave').onclick = async () => {
      const body = readForm($('#aif'));
      body.valuePercent = body.valuePercent ? Number(body.valuePercent) : undefined;
      for (const [k, n] of [['#aiK1', 'anthropicApiKey'], ['#aiK2', 'openAiApiKey'], ['#aiK3', 'googleMapsApiKey'], ['#aiK4', 'geminiApiKey'], ['#aiK5', 'tomTomApiKey'], ['#aiK6', 'tripo3dApiKey']]) if (!$(k).dataset.typed) delete body[n];
      if (body.geminiApiKey && (body.geminiApiKey.trim().length < 30 || /\s/.test(body.geminiApiKey.trim()))) { toast(tr('That does not look like a Gemini key (too short or has spaces). Copy it again from aistudio.google.com.'), 'bad'); return; }
      try {
        const x = await api('/api/fleet/ai-settings', { method: 'PUT', body });
        // v0.18.0: the same Google key is saved in Tarahum BMS too
        if (x && x.bms && x.bms !== 'saved') toast(`${tr('Saved here. Tarahum BMS could not take the key')}: ${x.bms}`, 'bad');
        else toast(x && x.bms === 'saved' ? tr('Saved – also in Tarahum BMS') : tr('Saved'), 'ok');
        route();
      } catch (e) { fail(e); }
    };
    // v0.17.81: asks Tripo3D directly whether the saved key is accepted, and shows its exact answer
    if ($('#aiTripoTest')) $('#aiTripoTest').onclick = (e) => runBusy(e.currentTarget, async () => {
      try { const r = await api('/api/fleet/ai-settings/tripo-test', { method: 'POST' }); modal(tr('Tripo3D key test'), `<p><b style="color:${r.ok ? '#166534' : '#991b1b'}">${r.ok ? tr('The key works.') : tr('Tripo3D does not accept this key.')}</b></p><pre style="white-space:pre-wrap;font-size:13px">${esc(r.message)}</pre>${r.ok ? '' : `<p class="small">${tr('Make a new key at platform.tripo3d.ai › API Keys, copy it the moment it is shown (it starts with tsk_), paste it here and save.')}</p>`}`, [{ label: tr('Close') }]); }
      catch (err) { toast(err.message, 'err'); }
    });
  }
  // v0.15.4: OneDrive / Google Drive folders on the server PC, one tap to use
  if ($('#bkFound')) api('/api/admin/backup/folders').then((list) => {
    if (!list || !list.length) { $('#bkFound').innerHTML = `<span class="muted">${tr('No OneDrive or Google Drive folder found on the server PC. Sign in to OneDrive on that PC first.')}</span>`; return; }
    $('#bkFound').innerHTML = `<span class="muted">${tr('Found on the server PC (tap to use):')}</span> ` + list.map((f) => `<button class="mini" data-bkf="${esc(f)}" style="margin:2px">${esc(f)}</button>`).join('');
    $$('[data-bkf]', $('#bkFound')).forEach((x) => x.onclick = () => { $('#bkFolder').value = x.dataset.bkf; });
  }).catch(() => {});
  if ($('#bkSave')) $('#bkSave').onclick = async () => {
    // v0.15.4: saving makes a backup straight away into the folder, and says so
    const b = $('#bkSave') || null; if (b) { b.disabled = true; }
    toast(tr('Saving and making a backup now…'), 'info');
    try { const r = await api('/api/admin/backup', { method: 'PUT', body: { copyFolder: $('#bkFolder').value } }); toast(r && r.message ? r.message : tr('Backup folder saved'), r && r.ok === false ? 'bad' : 'ok'); route(); }
    catch (e) { alert(e.message || e); } finally { if (b) b.disabled = false; }
  };
  if ($('#bkRun')) $('#bkRun').onclick = async () => {
    const b = $('#bkRun'); b.disabled = true; b.innerHTML = '<span class="spin"></span> Backing up…';
    try { const r = await api('/api/admin/backup/run', { method: 'POST' }); toast(r.message, 'ok'); route(); } catch (e) { fail(e); b.disabled = false; b.textContent = 'Back up now'; }
  };
  const demoAction = (method, btn, confirmText) => async () => {
    if (confirmText && !confirm(confirmText)) return;
    btn.disabled = true; btn.innerHTML = '<span class="spin"></span> Working… (up to a minute)';
    try { const r = await api('/api/admin/demo-data', { method }); S.people = null; toast(r.message, 'ok'); route(); }
    catch (e) { fail(e); btn.disabled = false; }
  };
  if (isDev()) pushSettingsCard(el);   // v0.15
  if ($('#demoAdd')) $('#demoAdd').onclick = demoAction('POST', $('#demoAdd'));
  if ($('#demoDel')) $('#demoDel').onclick = demoAction('DELETE', $('#demoDel'), 'Remove all sample staff, cars, cards, trips and bills? Your real data is not touched.');
}

// =====================================================================
// Start
// =====================================================================
loadBranding().then(route);
setInterval(() => { if (S.access && $('#bell')) refreshCounters(); }, 60000);


// =====================================================================
// Reports: any period, all staff or one person; view, Excel (CSV), print/PDF, bills pack for accounts
// =====================================================================
const REPORT_TYPES = [
  ['driving', 'Usage & driving'], ['summary', 'Staff summary'], ['usage', 'Work vs personal use'], ['trips', 'Trips'], ['bills', 'Fuel bills (audit)'], ['findings', 'Findings'],
  ['topups', 'Top-up history'], ['cards', 'Card balances'],
];
const PERIODS = [
  ['today', 'Today'], ['yesterday', 'Yesterday'], ['week', 'This week'], ['lastweek', 'Last week'], ['month', 'This month'], ['lastmonth', 'Last month'],
  ['quarter', 'Last 3 months'], ['year', 'This year'], ['lastyear', 'Last year'], ['custom', 'Custom dates'],
];

/** Period in UAE time -> { from, to } as UTC ISO strings and a label. */
function periodRange(p, f, t) {
  const now = new Date(Date.now() + 4 * 3600e3); // UAE "local" clock
  const ymd = (y, m, d) => new Date(Date.UTC(y, m, d) - 4 * 3600e3);
  const y = now.getUTCFullYear(), m = now.getUTCMonth(), d = now.getUTCDate();
  const dow = (now.getUTCDay() + 6) % 7; // Monday = 0
  let a, b;
  switch (p) {
    case 'today': a = ymd(y, m, d); b = ymd(y, m, d + 1); break;
    case 'yesterday': a = ymd(y, m, d - 1); b = ymd(y, m, d); break;
    case 'week': a = ymd(y, m, d - dow); b = ymd(y, m, d - dow + 7); break;
    case 'lastweek': a = ymd(y, m, d - dow - 7); b = ymd(y, m, d - dow); break;
    case 'lastmonth': a = ymd(y, m - 1, 1); b = ymd(y, m, 1); break;
    case 'quarter': a = ymd(y, m - 2, 1); b = ymd(y, m + 1, 1); break;
    case 'year': a = ymd(y, 0, 1); b = ymd(y + 1, 0, 1); break;
    case 'lastyear': a = ymd(y - 1, 0, 1); b = ymd(y, 0, 1); break;
    case 'custom': {
      const [fy, fm, fd] = (f || '').split('-').map(Number), [ty, tm, td] = (t || '').split('-').map(Number);
      a = fy ? ymd(fy, fm - 1, fd) : ymd(y, m, 1); b = ty ? ymd(ty, tm - 1, td + 1) : ymd(y, m, d + 1); break;
    }
    default: a = ymd(y, m, 1); b = ymd(y, m + 1, 1);
  }
  const lab = `${fmtDate(a.toISOString())} – ${fmtDate(new Date(b - 1).toISOString())}`;
  return { from: a.toISOString(), to: b.toISOString(), label: lab };
}

const RPT_COLS = {
  summary: [
    ['Employee', (r) => `<b>${esc(r.employee)}</b><div class="small muted">${esc(r.employeeNo)}${r.jobTitle ? ' · ' + esc(r.jobTitle) : ''}</div>`, '', (r) => r.employee],
    ['Employee ID', null, 'csv', (r) => r.employeeNo], ['Department', (r) => esc(r.department || '—'), 'small', (r) => r.department],
    ['Trips', (r) => r.trips, 'num', (r) => r.trips, 'sum'], ['Km', (r) => n1(r.km), 'num', (r) => r.km, 'sum'],
    ['Trips need (AED)', (r) => aed(r.tripsCostAed), 'num', (r) => r.tripsCostAed, 'sum'],
    ['Bills', (r) => r.bills, 'num', (r) => r.bills, 'sum'], ['Bills (AED)', (r) => aed(r.billsAed), 'num', (r) => r.billsAed, 'sum'],
    ['Tarahum fuel in car (L)', (r) => (r.fuelInCarLitres == null ? '—' : `${n1(r.fuelInCarLitres)}<div class="small muted">≈ ${n0(r.workKmLeft)} km</div>`), 'num', (r) => r.fuelInCarLitres],
    ['Non-work fuel (AED)', (r) => `<span class="${r.differenceAed > 0 ? 'pos' : 'neg'}">${aed(r.differenceAed)}</span>${r.nonWorkLitres ? `<div class="small muted">${n1(r.nonWorkLitres)} L</div>` : ''}`, 'num', (r) => r.differenceAed, 'sum'],
    ['Top-ups (AED)', (r) => aed(r.topUpsAed), 'num', (r) => r.topUpsAed, 'sum'],
    ['Top speed', (r) => (r.maxSpeedKmh ? n0(r.maxSpeedKmh) + ' km/h' : '—'), 'num', (r) => r.maxSpeedKmh],
    ['Open findings', (r) => (r.openFindings ? `<span class="chip warn">${r.openFindings}</span>` : '—'), 'num', (r) => r.openFindings, 'sum'],
    ['Resolved (OK)', (r) => r.resolvedFindings || '—', 'num', (r) => r.resolvedFindings, 'sum'],
    ['Result', (r) => statusChip(r.result), '', (r) => r.result],
  ],
  usage: [
    ['Employee', (r) => `<b>${esc(r.employee)}</b><div class="small muted">${esc(r.employeeNo)}</div>`, '', (r) => r.employee],
    ['Employee ID', null, 'csv', (r) => r.employeeNo],
    ['Total km (odometer)', (r) => (r.totalKm == null ? '—' : n0(r.totalKm)), 'num', (r) => r.totalKm, 'sum'],
    ['Work km', (r) => n1(r.workKm) + (r.pendingKm ? `<div class="small muted">+${n1(r.pendingKm)} awaiting approval</div>` : ''), 'num', (r) => r.workKm, 'sum'],
    ['Personal km', (r) => (r.personalKm == null ? '—' : n0(r.personalKm)), 'num', (r) => r.personalKm, 'sum'],
    ['Work share', (r) => (r.workSharePct == null ? '—' : r.workSharePct + '%'), 'num', (r) => r.workSharePct],
    ['Added later', (r) => r.addedLater || '—', 'num', (r) => r.addedLater, 'sum'],
    ['Fuel bought (AED)', (r) => aed(r.fuelBoughtAed), 'num', (r) => r.fuelBoughtAed, 'sum'],
    ['Fuel for work (AED)', (r) => aed(r.fuelForWorkAed), 'num', (r) => r.fuelForWorkAed, 'sum'],
    ['Difference (AED)', (r) => `<span class="${r.differenceAed > 0 ? 'pos' : 'neg'}">${aed(r.differenceAed)}</span>`, 'num', (r) => r.differenceAed, 'sum'],
    ['Result', (r) => (r.note === 'OK' ? '<span class="chip ok">OK</span>' : `<span class="chip ${r.note.startsWith('Card') ? 'warn' : 'info'}">${esc(r.note)}</span>`), '', (r) => r.note],
  ],
  trips: [
    ['Date', (r) => `${fmtDate(r.startUtc)}<div class="small muted">${fmtTime(r.startUtc)}–${fmtTime(r.endUtc)}</div>`, 'nowrap', (r) => fmtDT(r.startUtc)],
    ['Employee', (r) => `${esc(r.employee)}<div class="small muted">${esc(r.employeeNo)}</div>`, '', (r) => r.employee],
    ['Employee ID', null, 'csv', (r) => r.employeeNo], ['Car', (r) => esc(r.plate), 'nowrap', (r) => r.plate],
    ['From → to', (r) => `${esc(r.startPlace || '—')} → ${esc(r.endPlace || '—')}<div class="small muted">${esc(r.purpose || '')}</div>`, '', (r) => `${r.startPlace || ''} → ${r.endPlace || ''}`],
    ['Purpose', null, 'csv', (r) => r.purpose], ['Km', (r) => n1(r.km), 'num', (r) => r.km, 'sum'],
    ['Litres', (r) => n1(r.litres), 'num', (r) => r.litres, 'sum'], ['Cost (AED)', (r) => aed(r.costAed), 'num', (r) => r.costAed, 'sum'],
    ['Top speed', (r) => (r.maxSpeedKmh ? n0(r.maxSpeedKmh) : '—'), 'num', (r) => r.maxSpeedKmh],
    ['Findings', (r) => (r.openFlags ? `<span class="chip warn">${r.openFlags}</span>` : '—'), 'num', (r) => r.openFlags, 'sum'],
    ['Status', (r) => (r.addedLater ? `<span class="chip warn">Added later</span> ` : '') + statusChip(r.status === 'PendingApproval' || r.status === 'Cancelled' ? r.status : r.reviewStatus), '', (r) => (r.addedLater ? 'Added later · ' : '') + (r.status === 'PendingApproval' || r.status === 'Cancelled' ? r.status : r.reviewStatus)],
  ],
  bills: [
    ['Date', (r) => fmtDT(r.receiptUtc), 'nowrap', (r) => fmtDT(r.receiptUtc)],
    ['Employee', (r) => `${esc(r.employee)}<div class="small muted">${esc(r.employeeNo)}${r.card ? ' · ••' + esc(r.card) : ''}</div>`, '', (r) => r.employee],
    ['Employee ID', null, 'csv', (r) => r.employeeNo], ['Card', null, 'csv', (r) => (r.card ? '••' + r.card : '')],
    ['Station / receipt', (r) => `${esc(r.station || '—')}<div class="small muted">${esc(r.receiptNumber || '')}</div>`, '', (r) => r.station],
    ['Receipt no.', null, 'csv', (r) => r.receiptNumber], ['Fuel', (r) => esc(GRADES[r.fuelGrade] || r.fuelGrade || '—'), 'small', (r) => GRADES[r.fuelGrade] || r.fuelGrade],
    ['Litres', (r) => n1(r.litres), 'num', (r) => r.litres, 'sum'],
    ['AED/L', (r) => `${aed(r.pricePerLitre)}<div class="small muted">${r.officialPrice != null ? 'official ' + aed(r.officialPrice) : ''}</div>`, 'num', (r) => r.pricePerLitre],
    ['Official AED/L', null, 'csv', (r) => r.officialPrice], ['Total (AED)', (r) => `<b>${aed(r.totalAed)}</b>`, 'num', (r) => r.totalAed, 'sum'],
    ['Photo check (OCR)', (r) => `<span class="chip ${r.ocrCheck === 'Matches photo' ? 'ok' : r.ocrCheck === 'Differs from photo' ? 'bad' : 'info'}">${esc(r.ocrCheck)}</span>${r.ocrTotalAed != null ? `<div class="small muted">photo: ${aed(r.ocrTotalAed)} AED</div>` : ''}`, '', (r) => r.ocrCheck],
    ['OCR total (AED)', null, 'csv', (r) => r.ocrTotalAed],
    ['Rule checks', (r) => `<span class="small">${esc(r.checks)}</span>`, '', (r) => r.checks],
    ['Result', (r) => `<span class="chip ${r.result === 'OK' ? 'ok' : r.result === 'Rejected' ? 'bad' : 'warn'}">${esc(r.result)}</span>`, '', (r) => r.result],
  ],
  findings: [
    ['Date', (r) => fmtDT(r.createdUtc), 'nowrap', (r) => fmtDT(r.createdUtc)],
    ['Employee', (r) => `${esc(r.employee)}<div class="small muted">${esc(r.employeeNo)}</div>`, '', (r) => r.employee],
    ['Employee ID', null, 'csv', (r) => r.employeeNo],
    ['Finding', (r) => `<b>${esc(FLAG_NAMES[r.code] || r.code)}</b><div class="small">${esc(r.message)}</div>`, '', (r) => FLAG_NAMES[r.code] || r.code],
    ['Details', null, 'csv', (r) => r.message],
    ['Severity', (r) => `<span class="chip ${r.severity === 'Critical' ? 'bad' : r.severity === 'Warning' ? 'warn' : 'info'}">${esc(r.severity)}</span>`, '', (r) => r.severity],
    ['Status', (r) => statusChip(r.status), '', (r) => r.status],
    ['Resolution note', (r) => esc(r.resolutionNote || '—'), 'small', (r) => r.resolutionNote],
  ],
  topups: [
    ['Date', (r) => fmtDT(r.dateUtc), 'nowrap', (r) => fmtDT(r.dateUtc)],
    ['Employee', (r) => `${esc(r.employee)}<div class="small muted">${esc(r.employeeNo)}${r.card ? ' · ••' + esc(r.card) : ''}</div>`, '', (r) => r.employee],
    ['Employee ID', null, 'csv', (r) => r.employeeNo], ['Card', null, 'csv', (r) => (r.card ? '••' + r.card : '')],
    ['Requested (AED)', (r) => (r.requestedAed != null ? aed(r.requestedAed) : '—'), 'num', (r) => r.requestedAed, 'sum'],
    ['Loaded (AED)', (r) => (r.loadedAed != null ? `<b>${aed(r.loadedAed)}</b><div class="small muted">${fmtDate(r.loadedUtc)}</div>` : '—'), 'num', (r) => r.loadedAed, 'sum'],
    ['Status', (r) => (r.status === 'ManualLoad' ? '<span class="chip info">Recorded load</span>' : statusChip(r.status)), '', (r) => r.status],
    ['Above limits', (r) => (r.requiresJustification ? `<span class="chip warn">${r.variancePct != null ? '+' + n0(r.variancePct) + '%' : 'Yes'}</span>` : '—'), '', (r) => (r.requiresJustification ? 'Yes' : 'No')],
    ['Direct manager', (r) => `${esc(r.managerApproval || '—')}<div class="small muted">${r.managerUtc ? fmtDate(r.managerUtc) : ''}</div>`, '', (r) => r.managerApproval],
    ['Procurement manager', (r) => `${esc(r.procurementApproval || '—')}<div class="small muted">${r.procurementManagerUtc ? fmtDate(r.procurementManagerUtc) : ''}</div>`, '', (r) => r.procurementApproval],
    ['Note', (r) => `<span class="small">${esc(r.note || '')}</span>`, '', (r) => r.note],
  ],
  cards: [
    ['Employee', (r) => `${esc(r.employee)}<div class="small muted">${esc(r.employeeNo || '')}</div>`, '', (r) => r.employee],
    ['Card', (r) => `${esc(r.provider)} ••${esc(r.cardLast4)}`, '', (r) => '••' + r.cardLast4],
    ['Last top-up', (r) => `${aed(r.lastTopUpAed)}<div class="small muted">${r.lastTopUpUtc ? fmtDate(r.lastTopUpUtc) : '—'}</div>`, 'num', (r) => r.lastTopUpAed],
    ['Used by trips since', (r) => aed(r.tripCostSinceTopUpAed), 'num', (r) => r.tripCostSinceTopUpAed, 'sum'],
    ['Fuel bills since', (r) => aed(r.billsSinceTopUpAed), 'num', (r) => r.billsSinceTopUpAed, 'sum'],
    ['Card balance', (r) => `<b>${aed(r.balanceAed)}</b>`, 'num', (r) => r.balanceAed, 'sum'],
    ['This month used', (r) => aed(r.monthCostAed), 'num', (r) => r.monthCostAed, 'sum'],
    ['Status', (r) => (r.lowBalance ? '<span class="chip bad">Low balance</span>' : '<span class="chip ok">OK</span>'), '', (r) => (r.lowBalance ? 'Low balance' : 'OK')],
  ],
};

async function pageReports(el, _id, q) {
  const type = q.get('type') || 'driving', per = q.get('p') || 'month', emp = q.get('emp') || '', st = q.get('st') || '', dep = q.get('dep') || '';
  const people = isOffice() ? await getPeople() : [];
  const { from, to, label } = periodRange(per, q.get('f'), q.get('t'));
  const statusOpts = type === 'findings'
    ? [['', 'All findings'], ['open', 'Open (need checking)'], ['ok', 'Resolved (OK)'], ['critical', 'Critical only'], ['notes', 'Minor notes']]
    : type === 'topups' ? [['', 'All top-ups'], ['ToppedUp', 'Processed'], ['PendingApproval', 'With direct manager'], ['ManagerApproved', 'With procurement manager'], ['Approved', 'Ready to process'], ['Rejected', 'Rejected']] : null;
  const typeLabel = (REPORT_TYPES.find((x) => x[0] === type) || [])[1] || '';
  el.innerHTML = `
    <div class="page-head"><div><h1>Reports</h1><div class="muted">${esc(typeLabel)} · ${type === 'cards' ? 'current balances' : esc(label)}</div></div>
      <div class="spacer"></div>
      <button id="csv">Export</button>
      ${type === 'bills' ? '<button class="primary" id="pack">Download bills pack (photos + audit)</button>' : ''}</div>
    <div class="card no-print">
      <div class="rpt-types">${REPORT_TYPES.map(([k, l]) => `<button data-type="${k}" class="${k === type ? 'on' : ''}">${l}</button>`).join('')}</div>
      <div class="filters" style="margin:14px 0 0">
        ${type !== 'cards' ? `<select id="per">${PERIODS.map(([k, l]) => opt(k, l, per)).join('')}</select>` : ''}
        ${per === 'custom' && type !== 'cards' ? `<input type="date" id="f" value="${esc(q.get('f') || '')}"><input type="date" id="t" value="${esc(q.get('t') || '')}">` : ''}
        ${isOffice() ? `<select id="emp"><option value="">All staff</option>${people.map((p) => opt(p.id, p.name, emp)).join('')}</select>` : ''}
        ${statusOpts ? `<select id="st">${statusOpts.map(([k, l]) => opt(k, l, st)).join('')}</select>` : ''}
      </div>
    </div>
    <div class="print-only rpt-print"><b>${esc(typeLabel)}</b> · ${type === 'cards' ? '' : esc(label)}${emp ? ' · ' + esc((people.find((p) => p.id === emp) || {}).name || '') : ''}</div>
    <div class="card" id="rpt"><div class="loading"><span class="spin"></span> Loading…</div></div>`;
  const go = (patch) => {
    const v = { type, p: per, emp, st, f: q.get('f') || '', t: q.get('t') || '', ...patch };
    location.hash = '#/reports?' + new URLSearchParams(Object.entries(v).filter(([, x]) => x)).toString();
  };
  $$('[data-type]', el).forEach((b) => (b.onclick = () => go({ type: b.dataset.type, st: '' })));
  if ($('#per')) $('#per').onchange = (e) => go({ p: e.target.value });
  if ($('#f')) $('#f').onchange = (e) => go({ f: e.target.value });
  if ($('#t')) $('#t').onchange = (e) => go({ t: e.target.value });
  if ($('#emp')) $('#emp').onchange = (e) => go({ emp: e.target.value });
  if ($('#st')) $('#st').onchange = (e) => go({ st: e.target.value });
  const qs = new URLSearchParams({ type, from, to, ...(emp ? { employeeId: emp } : {}), ...(st ? { status: st } : {}), ...(dep ? { department: dep } : {}) });
  if ($('#pack')) $('#pack').onclick = async () => {
    const b = $('#pack'); b.disabled = true; b.innerHTML = '<span class="spin"></span> Preparing…';
    await download('/api/reports/bills-pack?' + new URLSearchParams({ from, to, ...(emp ? { employeeId: emp } : {}) }), `Tarahum Logistics bills ${label}.zip`);
    b.disabled = false; b.textContent = tr('Download bills pack (photos + audit)');
  };
  if (type === 'driving') return usageReport($('#rpt'), from, to, emp, label, people);
  const rows = await api('/api/reports/table?' + qs.toString());
  const cols = RPT_COLS[type];
  const shown = cols.filter((c) => c[1]);
  const sums = shown.map((c) => (c[4] === 'sum' ? rows.reduce((t, r) => t + (Number(c[3](r)) || 0), 0) : null));
  const fmtSum = (c, v) => (v == null ? '' : /AED|Difference|balance|used|since|Requested|Loaded/i.test(c[0]) ? aed(v) : /Km|Litres/.test(c[0]) ? n1(v) : n0(v));
  $('#rpt').innerHTML = rows.length
    ? `<div class="table-wrap"><table class="rpt"><thead><tr>${shown.map((c) => `<th class="${c[2].includes('num') ? 'num' : ''}">${c[0]}</th>`).join('')}</tr></thead>
      <tbody>${rows.map((r, i) => `<tr data-ri="${i}">${shown.map((c) => `<td class="${c[2]}">${c[1](r) ?? ''}</td>`).join('')}</tr>`).join('')}</tbody>
      ${sums.some((x) => x != null) ? `<tfoot><tr>${shown.map((c, i) => `<td class="${c[2]}">${i === 0 ? `<b>Total · ${rows.length}</b>` : sums[i] != null ? `<b>${fmtSum(c, sums[i])}</b>` : ''}</td>`).join('')}</tr></tfoot>` : ''}
      </table></div>`
    : '<div class="empty">Nothing in this period.</div>';
  // v0.17.17 (asked 27 Dec 2026): each row opens what it is about (the trip, the finding's trip or bill, the request, the person)
  const target = (r) => type === 'trips' && r.id ? '#/trip/' + r.id
    : type === 'findings' ? (r.tripId ? '#/trip/' + r.tripId : r.receiptId ? '#/bills' : r.topUpRequestId ? '#/topups?open=' + r.topUpRequestId : null)
    : type === 'topups' && r.id ? '#/topups?open=' + r.id
    : type === 'bills' && (r.tripId || r.id) ? (r.tripId ? '#/trip/' + r.tripId : '#/bills')
    : r.employeeId ? '#/driver/' + r.employeeId : null;
  $$('#rpt tr[data-ri]').forEach((tr0) => { const go2 = target(rows[+tr0.dataset.ri]); if (!go2) return; tr0.classList.add('click', 'drill'); tr0.title = tr('Open'); tr0.onclick = (e) => { if (e.target.closest('a,button')) return; location.hash = go2; }; });
  // v0.13.27: View · PDF · Excel (the same table, Tarahum page, logo top right)
  exportButtons($('#csv'), () => {
    const csvCols = cols.filter((c) => c[3]);
    const fmtOf = (c) => (!c[2].includes('num') && !c[4] ? 'text' : /AED|Difference|balance|used|since|Requested|Loaded/i.test(c[0]) ? 'aed' : /Km|Litres|\(L\)/.test(c[0]) ? 'dec1' : 'int');
    const body = rows.map((r) => csvCols.map((c) => { const v = c[3](r); return fmtOf(c) === 'text' ? tr(String(v ?? '')) : v; }));
    const totals = csvCols.map((c, i) => (i === 0 ? `${tr('Total')} · ${rows.length}` : c[4] === 'sum' ? rows.reduce((t, r) => t + (Number(c[3](r)) || 0), 0) : null));
    return tableModel(typeLabel, type === 'cards' ? fmtDate(new Date().toISOString()) : label + (emp ? ' · ' + ((people.find((p) => p.id === emp) || {}).name || '') : ''),
      csvCols.map((c) => [c[0], fmtOf(c)]), [...body, ...(csvCols.some((c) => c[4] === 'sum') ? [{ cells: totals, style: 'total' }] : [])],
      { fileName: `Tarahum Logistics ${typeLabel} ${type === 'cards' ? '' : label}` });
  });
}


// =====================================================================
// v0.11: Usage & driving (report + dashboard pieces)
// =====================================================================
const hm = (m) => (m == null ? '—' : m >= 60 ? `${Math.floor(m / 60)} h ${String(Math.round(m % 60)).padStart(2, '0')} m` : `${Math.round(m)} m`);
const splitBar = (a, b, h = 12) => { const t = (a || 0) + (b || 0); const w = t > 0 ? (a / t) * 100 : 0;
  return `<div class="split" style="height:${h}px">${t > 0 ? `<div class="s-off" style="width:${w}%"></div><div class="s-per" style="width:${100 - w}%"></div>` : ''}</div>`; };
const ratingChip = (r, sc) => (r == null ? '<span class="muted">—</span>' : `<span class="chip ${r === 'Good' ? 'ok' : r === 'Fair' ? 'warn' : 'bad'}">${esc(tr(r))}${sc != null ? ' · ' + sc : ''}</span>`);

function usageTiles(u, extra = '') {
  return `<div class="tiles">
    <div class="tile" data-drill="work"><div class="label" style="color:#1d4ed8">Tarahum use</div><div class="value">${n0(u.tarahumKm)} km</div><div class="sub">AED ${aed(u.tarahumAed)} · ${n1(u.tarahumLitres)} L</div></div>
    <div class="tile" data-drill="personal"><div class="label" style="color:#9a3412">Personal use</div><div class="value">${n0(u.personalKm)} km</div><div class="sub">AED ${aed(u.personalAed)} · ${n1(u.personalLitres)} L</div></div>
    <div class="tile" data-drill="fuel"><div class="label">Petrol used</div><div class="value">${n1(u.litres)} L</div><div class="sub">${u.lPer100 != null ? n1(u.lPer100) + ' L / 100 km' : '—'} · AED ${aed(u.costAed)}</div></div>
    <div class="tile" data-drill="speed"><div class="label">Average speed</div><div class="value">${u.avgSpeedKmh != null ? n0(u.avgSpeedKmh) + ' km/h' : '—'}</div><div class="sub">while moving · top ${u.topSpeedKmh != null ? n0(u.topSpeedKmh) : '—'}</div></div>
    <div class="tile" data-drill="time"><div class="label">Driving time</div><div class="value">${hm(u.drivingMinutes)}</div><div class="sub">${n0(u.trips)} trips · + ${hm(u.idleMinutes)} idling</div></div>
    ${extra}</div>`;
}

function behaviourCard(u) {
  return `<div class="card"><div style="display:flex;justify-content:space-between;align-items:center;gap:8px"><h2 style="margin:0">Driving behaviour</h2>${ratingChip(u.rating, u.score != null ? u.score + ' / 100' : null)}</div>
    <table class="kv" style="margin-top:8px">
      <tr data-drill="over120"><td>Over 120 km/h</td><td class="num"><b>${u.over120Count}</b> ${tr('times')} · ${hm(u.over120Minutes)}</td></tr>
      <tr data-drill="brakes"><td>Harsh braking</td><td class="num"><b>${u.harshBrakes}</b> ${tr('times')}</td></tr>
      <tr data-drill="accels"><td>Harsh acceleration</td><td class="num"><b>${u.harshAccels}</b> ${tr('times')}</td></tr>
      <tr data-drill="idle"><td>Idling over 5 minutes</td><td class="num"><b>${u.longIdles}</b> ${tr('times')} · ${hm(u.idleMinutes)}</td></tr>
      <tr data-drill="night"><td>Driving after 10 pm</td><td class="num">${hm(u.nightMinutes)}</td></tr></table>
    <div class="small muted" style="margin-top:8px">From the phone's GPS. Speeding, idling and night driving are measured; harsh braking and acceleration are estimates.</div></div>`;
}

function splitCard(u) {
  return `<div class="card"><h2>Tarahum vs personal</h2>${splitBar(u.tarahumKm, u.personalKm, 14)}
    <div class="grid two" style="margin-top:12px;gap:12px">
      <div data-drill="work"><div class="small" style="color:#1d4ed8;font-weight:700">Tarahum</div><div style="font-size:20px;font-weight:800">${n1(u.tarahumKm)} km</div><div class="small muted">${n1(u.tarahumLitres)} L · AED ${aed(u.tarahumAed)}</div></div>
      <div data-drill="personal"><div class="small" style="color:#9a3412;font-weight:700">Personal</div><div style="font-size:20px;font-weight:800">${n1(u.personalKm)} km</div><div class="small muted">${n1(u.personalLitres)} L · AED ${aed(u.personalAed)}</div></div></div>
    <div class="small muted" style="margin-top:10px;border-top:1px solid var(--line);padding-top:8px">${tr('Allowance')}: ${u.allowanceTrips} ${tr('qualifying trips (10 km or more)')} · AED ${aed(u.allowanceTrips * u.allowancePerTripAed)}</div></div>`;
}

const DRILL = {
  all: ['Trips', (t) => true, null, ['km', 'workKm', 'personalKm', 'aed']],
  work: ['Tarahum (work) trips', (t) => t.workKm > 0, 'workKm', ['workKm', 'workAed']],
  personal: ['Personal trips', (t) => t.personalKm > 0, 'personalKm', ['personalKm', 'personalAed']],
  fuel: ['Petrol used by trip', (t) => true, 'litres', ['km', 'litres', 'aed']],
  speed: ['Speed by trip (fastest first)', (t) => t.top != null, 'top', ['km', 'avg', 'top']],
  time: ['Driving time by trip', (t) => t.driving != null, 'driving', ['km', 'driving', 'idle']],
  over120: ['Trips over 120 km/h', (t) => t.over120 > 0, 'over120Min', ['top', 'over120', 'over120Min']],
  brakes: ['Trips with harsh braking', (t) => t.brakes > 0, 'brakes', ['km', 'brakes', 'top']],
  accels: ['Trips with harsh acceleration', (t) => t.accels > 0, 'accels', ['km', 'accels', 'top']],
  idle: ['Trips with idling over 5 minutes', (t) => t.longIdles > 0, 'idle', ['longIdles', 'idle']],
  night: ['Trips driven after 10 pm', (t) => t.night > 0, 'night', ['km', 'night']],
  behaviour: ['Driving by trip (lowest score first)', (t) => t.score != null, 'score', ['top', 'over120', 'brakes', 'accels', 'score']],
};
const DRILL_COL = { km: ['Km', (t) => n1(t.km)], workKm: ['Tarahum km', (t) => n1(t.workKm)], personalKm: ['Personal km', (t) => n1(t.personalKm)], litres: ['Litres', (t) => n1(t.litres)],
  aed: ['AED', (t) => aed(t.aed)], workAed: ['Tarahum AED', (t) => aed(t.workAed)], personalAed: ['Personal AED', (t) => aed(t.personalAed)],
  avg: ['Avg km/h', (t) => t.avg != null ? n0(t.avg) : '—'], top: ['Top km/h', (t) => t.top != null ? `<b class="${t.top > 120 ? 'bad-t' : ''}">${n0(t.top)}</b>` : '—'],
  driving: ['Driving', (t) => hm(t.driving)], idle: ['Idling', (t) => hm(t.idle)], over120: ['Times over 120', (t) => t.over120], over120Min: ['Time over 120', (t) => hm(t.over120Min)],
  brakes: ['Harsh braking', (t) => t.brakes], accels: ['Harsh acceleration', (t) => t.accels], longIdles: ['Long idles', (t) => t.longIdles], night: ['After 10 pm', (t) => hm(t.night)],
  score: ['Driving score', (t) => t.score ?? '—'] };
function usageDrill(trips, kind, emp, day, label) {
  const [title, keep, sortBy, cols] = DRILL[kind] || DRILL.all;
  let list = trips.filter((t) => keep(t) && (!emp || t.employeeId === emp) && (!day || t.day === day));
  if (sortBy) list = list.sort((a, b) => kind === 'behaviour' ? (a.score ?? 999) - (b.score ?? 999) : (b[sortBy] ?? 0) - (a[sortBy] ?? 0));
  const who = emp ? (trips.find((t) => t.employeeId === emp) || {}).name : null;
  const sub = [who, day ? fmtDate(day + 'T08:00:00Z') : label].filter(Boolean).join(' · ');
  const showName = true;   // v0.17.18: the driver and the plate always show
  const m = modal(tr(title), `<div class="muted" style="margin-bottom:8px">${esc(sub)} · <b>${list.length}</b> ${tr('trips')} <span class="small">· ${tr('click a trip to open it')}</span></div>
    ${list.length ? `<div class="table-wrap" style="max-height:62vh"><table><thead><tr><th>${tr('Date')}</th>${showName ? `<th>${tr('Driver')}</th><th>${tr('Plate')}</th>` : ''}<th>${tr('From → To')}</th>${cols.map((c) => `<th class="num">${tr(DRILL_COL[c][0])}</th>`).join('')}</tr></thead>
    <tbody>${list.map((t) => `<tr class="click" data-trip="${t.id}"><td>${fmtDT(t.utc)}</td>${showName ? `<td><b>${esc(t.name)}</b></td><td class="nowrap">${esc(t.plate || '—')}</td>` : ''}<td class="small">${esc(t.from || '—')} → ${esc(t.to || '—')}${t.personal ? ` <span class="chip warn">${tr('personal')}</span>` : ''}</td>
      ${cols.map((c) => `<td class="num">${DRILL_COL[c][1](t)}</td>`).join('')}</tr>`).join('')}</tbody></table></div>` : `<div class="empty">${tr('No trips for this.')}</div>`}`,
    [{ label: tr('Close') }], { wide: true });
  m.querySelector('.modal')?.classList.add('xl');
  $$('[data-trip]', m).forEach((r) => r.onclick = () => { m.remove?.(); document.querySelectorAll('.modal-back').forEach((b) => b.remove()); location.hash = '#/trip/' + r.dataset.trip; });
}

async function usageReport(box, from, to, emp, label, people) {
  const r = await api(`/api/reports/usage?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}${emp ? '&employeeId=' + emp : ''}`);
  const u = r.summary;
  const who = emp ? (people.find((p) => p.id === emp) || {}).name || S.me?.fullName : tr('All staff');
  box.classList.remove('card');
  box.innerHTML = `<div class="print-only" style="display:none"></div>
    <div class="stmt-head"><h2 style="margin:0">${esc(who)}</h2><div class="muted">${esc(label)}</div></div>
    ${u.trips ? usageTiles(u) : ''}
    ${u.trips ? `<div class="grid two" style="margin-top:16px">${splitCard(u)}${behaviourCard(u)}</div>` : '<div class="card"><div class="empty">No trips in this period.</div></div>'}
    ${r.byStaff && r.byStaff.length ? `<div class="card"><h2>By staff</h2><div class="table-wrap"><table>
      <thead><tr><th>Staff</th><th style="width:26%">Split</th><th class="num">Trips</th><th class="num">Tarahum km</th><th class="num">Personal km</th><th class="num">Litres</th><th class="num">AED</th><th class="num">Avg km/h</th><th>Driving</th></tr></thead>
      <tbody>${r.byStaff.map((x) => `<tr class="click" data-emp="${x.employeeId}"><td><b>${esc(x.name)}</b></td><td>${splitBar(x.summary.tarahumKm, x.summary.personalKm, 8)}</td>
        <td class="num" data-drill="all" data-e="${x.employeeId}">${x.summary.trips}</td><td class="num" data-drill="work" data-e="${x.employeeId}">${n1(x.summary.tarahumKm)}</td><td class="num" data-drill="personal" data-e="${x.employeeId}">${n1(x.summary.personalKm)}</td><td class="num" data-drill="fuel" data-e="${x.employeeId}">${n1(x.summary.litres)}</td>
        <td class="num" data-drill="fuel" data-e="${x.employeeId}">${aed(x.summary.costAed)}</td><td class="num" data-drill="speed" data-e="${x.employeeId}">${x.summary.avgSpeedKmh != null ? n0(x.summary.avgSpeedKmh) : '—'}</td><td data-drill="behaviour" data-e="${x.employeeId}">${ratingChip(x.summary.rating, x.summary.score)}</td></tr>`).join('')}</tbody></table></div></div>` : ''}
    ${r.byDay.length ? `<div class="card"><h2>Day by day</h2><div class="table-wrap"><table>
      <thead><tr><th>Day</th><th class="num">Trips</th><th class="num">Km</th><th class="num">Tarahum</th><th class="num">Personal</th><th class="num">Litres</th><th class="num">Avg km/h</th><th class="num">Driving</th><th>Places (time there)</th></tr></thead>
      <tbody>${r.byDay.map((d) => `<tr class="click" data-drill="all" data-d="${d.day}"><td>${fmtDate(d.day + 'T08:00:00Z')}</td><td class="num">${d.summary.trips}</td><td class="num">${n1(d.summary.km)}</td><td class="num">${n1(d.summary.tarahumKm)}</td>
        <td class="num">${n1(d.summary.personalKm)}</td><td class="num">${n1(d.summary.litres)}</td><td class="num">${d.summary.avgSpeedKmh != null ? n0(d.summary.avgSpeedKmh) : '—'}</td><td class="num">${hm(d.summary.drivingMinutes)}</td>
        <td class="small">${d.places.length ? d.places.map((p) => `${esc(p.name)} (${hm(p.minutes)})`).join(', ') : '<span class="muted">—</span>'}</td></tr>`).join('')}</tbody></table></div></div>` : ''}
    ${r.places.length ? `<div class="card"><h2>Most visited places</h2><div class="table-wrap"><table><thead><tr><th>Place</th><th class="num">Visits</th><th class="num">Average time there</th></tr></thead>
      <tbody>${r.places.map((p) => `<tr><td>${esc(p.name)}</td><td class="num">${p.visits}</td><td class="num">${p.avgMinutes ? hm(p.avgMinutes) : '—'}</td></tr>`).join('')}</tbody></table></div></div>` : ''}`;
  $$('tr[data-emp]', box).forEach((t) => (t.onclick = (e) => { if (e.target.closest('[data-drill]')) return; const h = new URLSearchParams(location.hash.split('?')[1] || ''); h.set('emp', t.dataset.emp); location.hash = '#/reports?' + h.toString(); }));
  // v0.17.17 (asked 27 Dec 2026): every figure opens the trips behind it
  $$('[data-drill]', box).forEach((x) => { x.classList.add('drill'); x.title = tr('Show the trips behind this'); x.onclick = (e) => { e.stopPropagation(); usageDrill(r.trips || [], x.dataset.drill, x.dataset.e, x.dataset.d, label); }; });
  exportButtons($('#csv'), () => {
    const head = [['Day'], ['Trips', 'int'], ['Km', 'dec1'], ['Tarahum km', 'dec1'], ['Personal km', 'dec1'], ['Litres', 'dec1'], ['AED', 'aed'], ['Tarahum AED', 'aed'], ['Personal AED', 'aed'],
      ['Avg km/h', 'int'], ['Top km/h', 'int'], ['Driving min', 'int'], ['Idle min', 'int'], ['Over 120 (times)', 'int'], ['Harsh braking', 'int'], ['Harsh acceleration', 'int'], ['Night min', 'int'], ['Driving score', 'int'], ['Places']];
    const row = (d, x) => [d, x.trips, x.km, x.tarahumKm, x.personalKm, x.litres, x.costAed, x.tarahumAed, x.personalAed, x.avgSpeedKmh, x.topSpeedKmh, x.drivingMinutes, x.idleMinutes,
      x.over120Count, x.harshBrakes, x.harshAccels, x.nightMinutes, x.score];
    const m = tableModel(tr('Usage and driving'), `${who} · ${label}`, head,
      [...r.byDay.map((d) => [...row(fmtDate(d.day + 'T08:00:00Z'), d.summary), d.places.map((p) => `${p.name} (${p.minutes} min)`).join('; ')]), { cells: [...row(tr('Total'), u), ''], style: 'total' }],
      { heading: tr('Day by day'), tiles: [{ label: tr('Tarahum use'), value: `${n0(u.tarahumKm)} km`, sub: `AED ${aed(u.tarahumAed)}` }, { label: tr('Personal use'), value: `${n0(u.personalKm)} km`, sub: `AED ${aed(u.personalAed)}` },
        { label: tr('Petrol used'), value: `${n1(u.litres)} L`, sub: `AED ${aed(u.costAed)}` }, { label: tr('Driving time'), value: hm(u.drivingMinutes), sub: `${n0(u.trips)} ${tr('trips')}` },
        { label: tr('Driving behaviour'), value: u.rating ? tr(u.rating) : '—', sub: u.score != null ? String(u.score) : null, hi: true }],
        fileName: `Tarahum Logistics usage ${who} ${label}` });
    if (r.byStaff) m.sections.push({ heading: tr('By staff'), columns: [['Staff'], ...head.slice(1, 18)].map(([h, f]) => ({ h: tr(h), fmt: f || 'text' })), rows: r.byStaff.map((x) => ({ cells: row(x.name, x.summary) })) });
    return m;
  });
}


// =====================================================================
// v0.11: named places (shared) — Setup → Places
// =====================================================================
async function pagePlaces(el) {
  const list = await api('/api/places');
  el.innerHTML = `<div class="page-head"><div><h1>Places</h1><div class="muted">Named places show on trips and reports instead of coordinates. Staff can also name them in the app.</div></div>
      <div class="spacer"></div><button class="primary" id="add">+ Add place</button></div>
    <div class="card"><div class="table-wrap"><table><thead><tr><th>Name</th><th>Location</th><th class="num">Radius</th><th></th></tr></thead>
      <tbody>${list.length ? list.map((p) => `<tr><td><b>${esc(p.name)}</b></td><td><a href="https://www.google.com/maps?q=${p.lat},${p.lng}" target="_blank" rel="noopener">${p.lat.toFixed(5)}, ${p.lng.toFixed(5)}</a></td>
        <td class="num">${n0(p.radiusM)} m</td><td class="num"><button data-edit="${p.id}">Edit</button> <button data-del="${p.id}" class="danger">Remove</button></td></tr>`).join('')
        : '<tr><td colspan="4" class="empty">No places yet.</td></tr>'}</tbody></table></div></div>`;
  const byId = Object.fromEntries(list.map((p) => [p.id, p]));
  const edit = (p) => {
    const isNew = !p; p = p || { radiusM: 150 };
    modal(isNew ? 'Add place' : 'Edit ' + p.name, `<div class="form">
      ${field('Name', `<input name="name" value="${esc(p.name || '')}" placeholder="e.g. Dubai Radio">`, 'full')}
      ${field('Google Maps link or "lat, lng"', `<input name="loc" value="${p.lat != null ? p.lat + ', ' + p.lng : ''}">`, 'full')}
      ${field('Radius (m)', `<input name="radiusM" data-type="number" type="number" min="50" max="1000" value="${p.radiusM}">`)}</div>`,
      [{ label: 'Cancel' }, { label: 'Save', cls: 'primary', onClick: async (m, close) => {
        const f = readForm(m);
        const mm = /!3d(-?\d+\.\d+)!4d(-?\d+\.\d+)/.exec(f.loc) || /@(-?\d+\.\d+),(-?\d+\.\d+)/.exec(f.loc) || /(-?\d+\.\d+)\s*(?:,|%2C)\s*(-?\d+\.\d+)/.exec(f.loc || '');
        if (!f.name || !mm) throw new Error(tr('Give a name and a location.'));
        const body = { name: f.name, lat: Number(mm[1]), lng: Number(mm[2]), radiusM: f.radiusM };
        await api(isNew ? '/api/places' : '/api/places/' + p.id, { method: isNew ? 'POST' : 'PUT', body });
        close(); toast('Saved', 'ok'); route();
      } }]);
  };
  $('#add').onclick = () => edit(null);
  $$('[data-edit]', el).forEach((b) => (b.onclick = () => edit(byId[b.dataset.edit])));
  $$('[data-del]', el).forEach((b) => (b.onclick = async () => { if (!confirm(tr('Remove this place?'))) return; await api('/api/places/' + b.dataset.del, { method: 'DELETE' }); route(); }));
}

// v0.17.27: on a trip's own page its findings point to its odometer photos (the "open trip" link there went nowhere)
document.addEventListener('click', (e) => {
  const a = e.target.closest('[data-tophotos]'); if (!a) return;
  e.preventDefault();
  const c = document.getElementById('tripPhotos');
  if (c) { c.scrollIntoView({ behavior: 'smooth', block: 'start' }); c.classList.add('flash'); setTimeout(() => c.classList.remove('flash'), 1600); }
});


// ---------------------------------------------------------------- v0.17.55 (asked 30 Dec 2026): super user - every record
async function pageRecords(el) {
  if (!isDev()) { el.innerHTML = `<div class="notice warn">${tr('Only a super user can open this page.')}</div>`; return; }
  const tables = await api('/api/super/data/tables');
  const st = { table: sessionStorage.getItem('recTable') || 'FleetItem', q: '', skip: 0 };
  el.innerHTML = `<div class="page-head"><div><h1>${tr('All records')}</h1><div class="sub">${tr('Super user: find, change or delete any record. Every change and delete is in the audit log; a deleted record is also kept as a copy on the server.')}</div></div></div>
    <div class="card"><div class="row" style="gap:8px;flex-wrap:wrap;align-items:center">
      <select id="recT" style="max-width:280px">${tables.map((t) => `<option value="${esc(t.name)}" ${t.name === st.table ? 'selected' : ''}>${esc(t.name)} (${n0(t.count)})</option>`).join('')}</select>
      <input id="recQ" placeholder="${esc(tr('Search any text, or paste an Id'))}" style="max-width:320px" data-nomic>
      <button class="primary" id="recGo">${tr('Search')}</button><span class="small muted" id="recN"></span></div>
      <div id="recBody" style="margin-top:12px"></div></div>`;
  const load = async () => {
    const b = $('#recBody', el); b.innerHTML = '<div class="muted">…</div>';
    let r; try { r = await api(`/api/super/data/${encodeURIComponent(st.table)}?q=${encodeURIComponent(st.q)}&skip=${st.skip}`); } catch (e) { b.innerHTML = `<div class="notice warn">${esc(e.message)}</div>`; return; }
    $('#recN', el).textContent = `${n0(r.total)} ${tr('records')}`;
    const cols = r.columns.filter((c) => !['UpdatedUtc'].includes(c)).slice(0, 9);
    const cell = (v) => { const s = v == null ? '' : typeof v === 'object' ? JSON.stringify(v) : String(v); return esc(s.length > 60 ? s.slice(0, 60) + '…' : s); };
    b.innerHTML = `<div class="table-wrap"><table><thead><tr><th></th>${cols.map((c) => `<th>${esc(c)}</th>`).join('')}</tr></thead><tbody>
      ${r.rows.map((x) => `<tr><td style="white-space:nowrap"><button class="sm" data-rec-ed="${x.Id}">${tr('Edit')}</button> <button class="sm ghost" style="color:var(--bad)" data-rec-del="${x.Id}">🗑</button></td>${cols.map((c) => `<td class="small">${cell(x[c])}</td>`).join('')}</tr>`).join('') || `<tr><td colspan="${cols.length + 1}" class="empty">${tr('Nothing found.')}</td></tr>`}</tbody></table></div>
      <div class="row" style="gap:8px;margin-top:8px">${st.skip > 0 ? `<button class="sm" id="recPrev">← ${tr('Newer')}</button>` : ''}${st.skip + 50 < r.total ? `<button class="sm" id="recNext">${tr('Older')} →</button>` : ''}</div>`;
    if ($('#recPrev', el)) $('#recPrev', el).onclick = () => { st.skip = Math.max(0, st.skip - 50); load(); };
    if ($('#recNext', el)) $('#recNext', el).onclick = () => { st.skip += 50; load(); };
    $$('[data-rec-ed]', el).forEach((btn) => btn.onclick = () => recEdit(st.table, btn.dataset.recEd, load));
    $$('[data-rec-del]', el).forEach((btn) => btn.onclick = () => recDelete(st.table, btn.dataset.recDel, load));
  };
  $('#recT', el).onchange = (e) => { st.table = e.target.value; st.skip = 0; sessionStorage.setItem('recTable', st.table); load(); };
  $('#recGo', el).onclick = () => { st.q = $('#recQ', el).value.trim(); st.skip = 0; load(); };
  $('#recQ', el).onkeydown = (e) => { if (e.key === 'Enter') $('#recGo', el).click(); };
  load();
}

async function recEdit(table, id, done) {
  let r; try { r = await api(`/api/super/data/${encodeURIComponent(table)}/${id}`); } catch (e) { fail(e); return; }
  const v = r.values;
  const input = (f) => {
    const val = v[f.name]; const dis = f.editable ? '' : 'disabled';
    if (f.type === 'enum') return `<select data-rf="${f.name}" ${dis}>${f.nullable ? '<option value="">—</option>' : ''}${f.options.map((o) => `<option ${o === val ? 'selected' : ''}>${esc(o)}</option>`).join('')}</select>`;
    if (f.type === 'Boolean') return `<select data-rf="${f.name}" data-bool ${dis}>${f.nullable ? '<option value="">—</option>' : ''}<option value="true" ${val === true ? 'selected' : ''}>${tr('Yes')}</option><option value="false" ${val === false ? 'selected' : ''}>${tr('No')}</option></select>`;
    const s = val == null ? '' : String(val);
    return s.length > 80 ? `<textarea data-rf="${f.name}" rows="3" ${dis} data-nomic>${esc(s)}</textarea>` : `<input data-rf="${f.name}" value="${esc(s)}" ${dis} data-nomic>`;
  };
  modal(`${tr('Edit')} ${table}`, `<div class="small muted" style="margin-bottom:8px">${tr('Leave a box empty to clear it. Saved without checks – you decide.')}</div><div class="form">${r.fields.map((f) => field(`${esc(f.name)} <span class="small muted">${esc(f.type)}${f.nullable ? '' : ' *'}</span>`, input(f))).join('')}</div>`,
    [{ label: tr('Cancel') }, { label: tr('Save'), cls: 'primary', onClick: async (m, close) => {
      const out = {};
      $$('[data-rf]', m).forEach((i) => {
        if (i.disabled) return;
        const f = r.fields.find((x) => x.name === i.dataset.rf);
        const was = v[f.name] == null ? '' : String(v[f.name]);
        if (i.value === was) return;
        out[f.name] = i.value === '' ? null : i.hasAttribute('data-bool') ? i.value === 'true' : i.value;
      });
      if (!Object.keys(out).length) { close(); return; }
      const x = await api(`/api/super/data/${encodeURIComponent(table)}/${id}`, { method: 'PUT', body: out });
      close(); toast(`${tr('Saved')} · ${x.changed}`, 'ok'); done();
    } }], { wide: true });
}

function recDelete(table, id, done) {
  modal(tr('Delete record'), `<p>${esc(table)} <code>${esc(id)}</code></p><p>${tr('The record is deleted. A copy is kept on the server and the delete is in the audit log.')}</p>${field(tr('Type DELETE to confirm'), '<input name="confirm" autocomplete="off" data-nomic>', 'full')}`,
    [{ label: tr('Cancel') }, { label: tr('Delete'), cls: 'danger', onClick: async (m, close) => {
      await api(`/api/super/data/${encodeURIComponent(table)}/${id}/delete`, { method: 'POST', body: { confirm: readForm(m).confirm } });
      close(); toast(tr('Deleted'), 'ok'); done();
    } }]);
}


// ---------------------------------------------------------------- v0.17.61 (Tarahum Nexus): the link key for Tarahum BMS
async function nexusCard(box) {
  let r; try { r = await api('/api/nexus/link'); } catch (e) { box.innerHTML = `<div class="notice warn">${esc(e.message)}</div>`; return; }
  box.innerHTML = `<p class="muted small">${tr('Tarahum BMS uses Tarahum AI from here to read Emirates ID photos: it finds the card, crops and straightens it and reads the number, name, dates and nationality. BMS proves who it is with a link key. Make a key here, then paste it in BMS → Settings → Tarahum AI. The photos are not kept here.')}</p>
    <div class="row" style="gap:10px;flex-wrap:wrap;align-items:center">
      <span class="chip ${r.hasKey ? 'ok' : 'info'}">${r.hasKey ? tr('Link key made') : tr('No link key yet')}</span>
      ${r.aiReady ? '' : `<span class="chip bad">${tr('Tarahum AI is not set up')}</span>`}
      ${r.lastUsed ? `<span class="small muted">${tr('Last used')}: ${fmtDT(r.lastUsed)} · ${n0(r.reads)} ${tr('IDs read')}</span>` : ''}
      <button id="nxNew" class="${r.hasKey ? '' : 'primary'}">${r.hasKey ? tr('Make a new key (the old one stops)') : tr('Make the link key')}</button></div>
    <div id="nxShow" style="margin-top:10px"></div>`;
  $('#nxNew', box).onclick = (e) => runBusy(e.currentTarget, async () => {
    if (r.hasKey && !confirm(tr('Make a new key? The old key stops working. The new key is put into Tarahum BMS by itself.'))) return;
    const x = await api('/api/nexus/link/new', { method: 'POST' });
    // v0.18.0: the key goes into BMS by itself; only if BMS can't be reached is it shown to copy by hand
    if (x.sentToBms) { $('#nxShow', box).innerHTML = `<div class="notice ok">✓ ${tr('New link key made and saved in Tarahum BMS. Nothing to copy.')}</div>`; return; }
    $('#nxShow', box).innerHTML = `<div class="notice warn">${esc(x.bmsMessage || '')}</div>`;
    $('#nxShow', box).innerHTML += `<div class="notice"><b>${tr('Copy this key now – it is shown only once:')}</b>
      <div class="row" style="gap:8px;margin-top:6px"><input id="nxKey" value="${esc(x.key)}" readonly style="font-family:monospace" data-nomic><button id="nxCopy">${tr('Copy')}</button></div>
      <div class="small muted" style="margin-top:6px">${tr('Paste it in Nexus Settings → Tarahum AI, in the Tarahum BMS card, with this address:')} <b>${esc(location.origin)}</b></div></div>`;
    $('#nxCopy', box).onclick = async () => { try { await navigator.clipboard.writeText(x.key); toast(tr('Copied'), 'ok'); } catch { $('#nxKey', box).select(); } };
  });
}


// ---------------------------------------------------------------------------------------------------------------
// v0.17.66 (asked by Faraz Moula, 30 Dec 2026): pilot mode - an orange banner for pilot users, and the switch in Settings
let pilotSeen = null;
async function pilotBanner() {
  if (!S.access) return;
  try {
    const p = await api('/api/pilot');
    let b = document.getElementById('pilotBanner');
    if (p.on && p.me) {
      if (!b) { b = document.createElement('div'); b.id = 'pilotBanner'; b.style.cssText = 'position:sticky;top:0;z-index:9999;background:#ea580c;color:#fff;font-weight:700;text-align:center;padding:8px 12px;font-size:14px'; document.body.prepend(b); }
      b.textContent = '🧪 ' + tr('PILOT MODE – test data. Everything you do now is removed when pilot mode is switched off.');
    } else if (b) b.remove();
    pilotSeen = p;
  } catch { }
}
setInterval(pilotBanner, 60000);
document.addEventListener('DOMContentLoaded', () => setTimeout(pilotBanner, 1500));
window.addEventListener('hashchange', () => { if (!pilotSeen) pilotBanner(); });

async function pilotCard(box) {
  const p = await api('/api/pilot');
  const people = await api('/api/admin/employees').catch(() => []);
  const on = p.on;
  box.innerHTML = `<p class="muted">${tr('For testing: everything the pilot users do while pilot mode is on (here and in Tarahum BMS) is removed when you switch it off. Real work by everyone else is never touched.')}</p>
    <div class="tile" style="margin:8px 0;background:${on ? '#fff7ed' : '#f1f5f9'}"><div class="label">${tr('Pilot mode')}</div><div class="value" style="color:${on ? '#ea580c' : '#475569'}">${on ? tr('ON') : tr('OFF')}</div>
      <div class="sub">${on ? `${tr('since')} ${fmtDT(p.since)} · ${n0(p.changes)} ${tr('pilot changes so far')}` : ''}</div></div>
    <div class="small" style="margin:8px 0 4px;font-weight:700">${tr('Pilot users')}</div>
    <div id="pilotUsers" style="max-height:220px;overflow:auto;border:1px solid var(--line,#e5e7eb);border-radius:10px;padding:8px">${people.filter((e) => e.isActive !== false).map((e) => `<label style="display:flex;gap:8px;align-items:center;padding:3px 0"><input type="checkbox" value="${e.id}" ${p.users.includes(e.id) || e.id === S.me?.id ? 'checked' : ''} style="width:auto"> ${esc(e.fullName)}</label>`).join('')}</div>
    <div style="margin-top:10px;display:flex;gap:10px;flex-wrap:wrap">${on ? `<button class="primary" id="pilotSave">${tr('Save pilot users')}</button><button class="danger" id="pilotOff">${tr('Switch off and REMOVE all pilot work')}</button>` : `<button class="primary" id="pilotOn">${tr('Switch pilot mode ON')}</button>`}</div>
    <p class="small muted">${tr('Tarahum BMS follows this switch within a minute. Pick the BMS pilot users in the BMS card beside this one.')}</p>`;
  const users = () => [...box.querySelectorAll('#pilotUsers input:checked')].map((c) => c.value);
  const onBtn = box.querySelector('#pilotOn'), save = box.querySelector('#pilotSave'), off = box.querySelector('#pilotOff');
  if (onBtn) onBtn.onclick = (e) => runBusy(e.currentTarget, async () => { await api('/api/pilot/on', { method: 'POST', body: { users: users() } }); toast(tr('Pilot mode is ON'), 'ok'); pilotCard(box); pilotBanner(); });
  if (save) save.onclick = (e) => runBusy(e.currentTarget, async () => { await api('/api/pilot/on', { method: 'POST', body: { users: users() } }); toast(tr('Saved'), 'ok'); pilotCard(box); });
  if (off) off.onclick = () => modal(tr('Switch pilot mode off'), `<p>${tr('Everything the pilot users did since pilot mode was switched on is removed from Tarahum Logistics (and Tarahum BMS removes its own). A copy is kept.')}</p><label class="field"><span>${tr('Type REMOVE to confirm')}</span><input name="c"></label>`,
    [{ label: tr('Cancel') }, { label: tr('Remove pilot work'), cls: 'danger', onClick: async (m, close) => {
      const c = m.querySelector('[name=c]').value.trim();
      const r = await api('/api/pilot/off', { method: 'POST', body: { confirm: c } });
      close(); toast(`${tr('Pilot mode off')} – ${n0(r.removed)} ${tr('pilot changes taken back')}`, 'ok'); pilotCard(box); pilotBanner();
    } }]);
}
