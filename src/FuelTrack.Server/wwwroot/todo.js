// v0.17.3 (agreed with Faraz Moula, 26 Dec 2026): the fleet supervisors' to-do list and "Nearby donors" for planning a day.
// (c) 2026 Faraz Moula. All rights reserved.
ROUTES.todo = (el) => { location.hash = '#/fleet?t=todo'; };
const TODO_ICON = { Document: '📄', Licence: '🪪', Oil: '🛢️', Service: '🔧', Enoc: '⛽', Fines: '🚦', Plan: '🗓️', Inspection: '📷', Fix: '🧰', Papers: '🗂️' };

async function fleetTodo(box) {
  box.innerHTML = '<div class="fx-loading"><span class="spin"></span></div>';
  const r = await api('/api/todo?refresh=true');
  const due = (t) => t.kmLeft != null ? (t.kmLeft <= 0 ? `<span class="chip bad">${n0(-t.kmLeft)} km ${tr('overdue')}</span>` : `<span class="chip warn">${tr('in')} ${n0(t.kmLeft)} km</span>`)
    : t.daysLeft == null ? '' : t.daysLeft < 0 ? `<span class="chip bad">${-t.daysLeft} ${tr(-t.daysLeft === 1 ? 'day' : 'days')} ${tr('overdue')}</span>`
    : t.daysLeft === 0 ? `<span class="chip bad">${tr('Today')}</span>` : `<span class="chip ${t.daysLeft <= 7 ? 'warn' : 'info'}">${tr('in')} ${t.daysLeft} ${tr(t.daysLeft === 1 ? 'day' : 'days')}</span>`;
  const row = (t) => `<div class="todo ${t.overdue ? 'late' : ''} ${t.done ? 'done' : ''}" data-id="${t.id}">
      <div class="todo-ic">${TODO_ICON[t.kind] || '•'}</div>
      <div class="todo-main"><div class="row" style="justify-content:space-between;gap:6px;flex-wrap:wrap"><b>${esc(t.title)}</b>${t.done ? ((t.doneNote || '').startsWith('Missed') ? `<span class="chip bad">✗ ${esc(tr(t.doneNote))}</span>` : `<span class="chip ok">✓ ${esc(tr(t.doneNote || 'Done'))}</span>`) : due(t)}</div>
        <div class="small muted">${esc(t.body || '')}</div>${r.rolesSet && t.forWho && !t.mine ? `<div class="small" style="margin-top:2px">👤 ${tr('For')}: <b>${esc(tr(t.forWho))}</b></div>` : ''}
        ${t.done ? `<div class="small muted">${t.doneUtc ? fmtDate(t.doneUtc) : ''}${t.doneBy ? ' · ' + esc(t.doneBy) : ''}</div>` : `<div class="row" style="gap:6px;margin-top:6px">
          ${t.link ? `<button class="sm primary" data-go="${esc(t.link)}">${tr('Open')}</button>` : ''}
          ${t.canTick ? `<button class="sm" data-tick="${t.id}" data-kind="${t.kind}">${tr(t.kind === 'Fines' ? 'Checked, nothing new' : 'Mark done')}</button>` : ''}</div>`}</div></div>`;
  // v0.17.27: my own tasks first (vehicle work belongs to the primary inspector); everyone's tasks one tap away
  const show = box.dataset.all === '1' || !r.rolesSet ? r.open : r.open.filter((t) => t.mine);
  const others = r.open.length - r.open.filter((t) => t.mine).length;
  const teamCard = r.team ? `<div class="card"><h2 style="margin:0 0 8px">👥 ${tr('Team overview')}</h2><div class="table-wrap"><table><thead><tr><th>${tr('Name')}</th><th>${tr('Role')}</th><th class="num">${tr('Open')}</th><th class="num">${tr('Overdue')}</th><th class="num">${tr('Done this week')}</th><th class="num">${tr('Missed')}</th></tr></thead><tbody>
      ${r.team.map((m) => `<tr><td><b>${esc(m.name)}</b></td><td class="small">${esc(tr(m.role))}</td><td class="num">${m.open}</td><td class="num">${m.overdue ? `<span class="chip bad">${m.overdue}</span>` : '0'}</td><td class="num">${m.doneWeek}</td><td class="num">${m.missed || 0}</td></tr>`).join('')}</tbody></table></div>
      <div class="small muted" style="margin-top:6px">${tr('Late tasks come to you first after 3 days; you get a summary every Thursday afternoon.')}</div></div>` : '';
  box.innerHTML = `${teamCard}<div class="card"><div class="row" style="justify-content:space-between"><h2 style="margin:0">✅ ${tr(r.rolesSet && box.dataset.all !== '1' ? 'My to-do' : 'To-do')} <span class="chip ${show.some((t) => t.overdue) ? 'bad' : 'info'}">${show.length}</span></h2>
      ${r.rolesSet && others > 0 ? `<button class="sm" id="tdAll">${box.dataset.all === '1' ? tr('Only mine') : `${tr('Show everyone\'s')} (+${others})`}</button>` : ''}
      <span class="small muted">${tr('Reminded 30, 7 and 1 day before and every day when overdue. Items close by themselves when the upload is done.')}</span></div>
      ${show.length ? show.map(row).join('') : `<div class="empty">🎉 ${tr('Nothing to do right now.')}</div>`}</div>
    ${r.done.length ? `<div class="card"><h3>${tr('Done in the last 14 days')}</h3>${r.done.map(row).join('')}</div>` : ''}`;
  $$('[data-go]', box).forEach((b) => b.onclick = () => (location.hash = b.dataset.go));
  if ($('#tdAll', box)) $('#tdAll', box).onclick = () => { box.dataset.all = box.dataset.all === '1' ? '' : '1'; fleetTodo(box); };
  $$('[data-tick]', box).forEach((b) => b.onclick = () => {
    const isFines = b.dataset.kind === 'Fines';
    modal(tr(isFines ? 'Checked, nothing new' : 'Mark done'), `<label class="field full">${tr(isFines ? 'Note (optional)' : 'Why is it done?')}<input id="tdN" placeholder="${esc(tr(isFines ? 'e.g. checked RTA, Dubai Police and Salik' : 'e.g. no fills this month'))}"></label>`,
      [{ label: tr('Cancel') }, { label: tr('Done'), cls: 'primary', onClick: async (m, close) => { await api(`/api/todo/${b.dataset.tick}/done`, { method: 'POST', body: { note: $('#tdN', m).value } }); close(); toast(tr('Done'), 'ok'); fleetTodo(box); todoBadge(); } }]);
  });
}

/** The number on the Fleet "To-do" tab and the sidebar. */
async function todoBadge() {
  if (typeof isFleetOffice !== 'function' || !isFleetOffice()) return;
  try {
    const c = await api('/api/todo/count');
    $$('.fx-tabs [data-t="todo"]').forEach((b) => b.innerHTML = `${tr('To-do')}${c.count ? ` <span class="todo-n ${c.overdue ? 'bad' : ''}">${c.count}</span>` : ''}`);
  } catch { }
}

/** Nearby donors: donors booked later or missed that are close to the ones already planned on a day. */
async function nearbyDialog(date, onDone) {
  const next = () => { let d = new Date(Date.now() + 4 * 3600000); do { d = new Date(d.getTime() + 864e5); } while ([0, 6].includes(d.getUTCDay())); return d.toISOString().slice(0, 10); };
  const m = modal(`💡 ${tr('Nearby donors')}`, `<div class="row" style="gap:8px;flex-wrap:wrap;align-items:end">
      <label class="small muted">${tr('Day')}<input type="date" id="nbD" value="${date || next()}"></label>
      <label class="small muted">${tr('Within')}<select id="nbK">${[1, 2, 3, 5, 8].map((k) => `<option value="${k}" ${k === 3 ? 'selected' : ''}>${k} km</option>`).join('')}</select></label></div>
    <p class="small muted">${tr('Donors booked for later days, or missed ones (not available, rescheduled without a date), close to a donor already planned on this day. Adding them saves a separate trip.')}</p>
    <div id="nbL"><div class="fx-loading"><span class="spin"></span></div></div>`, [{ label: tr('Close') }]);
  const load = async () => {
    const L = $('#nbL', m); L.innerHTML = '<div class="fx-loading"><span class="spin"></span></div>';
    const d = $('#nbD', m).value;
    const r = await api(`/api/fleet/plan/nearby?date=${d}&km=${$('#nbK', m).value}`).catch((e) => ({ items: [], message: e.message }));
    if (r.message) {
      L.innerHTML = `<div class="notice info">${esc(tr(r.message))}${r.days?.length ? `<div class="row" style="gap:6px;flex-wrap:wrap;margin-top:8px">${r.days.map((x) => `<button class="sm" data-day="${x.date}">${fmtDate(x.date + 'T08:00:00Z')} · ${x.count} ${tr('donors')}</button>`).join('')}</div>` : ''}</div>`;
      $$('[data-day]', L).forEach((b) => b.onclick = () => { $('#nbD', m).value = b.dataset.day; load(); });
      return;
    }
    const total = r.items.reduce((a, x) => a + x.savedKm, 0);
    L.innerHTML = r.items.length ? `<div class="dist-h"><b>${tr('Nearby donors')}</b><span class="small muted">${tr('Sorted by distance')}</span></div><div class="small" style="margin-bottom:6px"><b>${r.items.length}</b> ${tr('suggestions')} · ${tr('up to')} <b>${n0(total)} km</b> ${tr('saved if all are added')}</div>` + r.items.map((x, i) => `<div class="nb ${i === 0 ? 'closest' : ''}">
        <div><b>${esc(x.donorName)}</b> ${i === 0 ? `<span class="chip pill-closest">${tr('closest')}</span>` : ''} <span class="chip ${x.status === 'Pending' ? 'info' : 'warn'}">${esc(tr(x.why))} · ${fmtDate(x.date + 'T08:00:00Z')}</span>
          <div class="small muted">${x.address ? esc(x.address) + ' · ' : ''}<bdi dir="ltr">${esc(x.phone || '')}</bdi>${x.items ? ' · ' + esc(x.items) : ''}</div>
          <div class="small">📍 ${n1(x.nearKm)} km ${tr('from')} <b>${esc(x.nearTo)}</b> · ${tr('saves about')} <b>${n0(x.savedKm)} km</b></div></div>
        <div class="nb-b">${x.lat != null ? `<a class="sm btn-map" target="_blank" rel="noopener" href="https://www.google.com/maps/search/?api=1&query=${x.lat},${x.lng}">🗺 ${tr('View on map')}</a>` : ''}<button class="sm primary" data-add="${x.id}">${tr('Add to this day')}</button></div></div>`).join('')
      : `<div class="empty">${tr('No donors close to this day\'s route.')}</div>`;
    $$('[data-add]', L).forEach((b) => b.onclick = (e) => runBusy(e.currentTarget, async () => {
      await api('/api/fleet/plan/nearby/add', { method: 'POST', body: { jobId: b.dataset.add, date: d } });
      toast(tr('Added to the day – assign a driver'), 'ok'); b.closest('.nb').remove(); onDone && onDone();
    }));
  };
  $('#nbD', m).onchange = load; $('#nbK', m).onchange = load;
  load();
}
