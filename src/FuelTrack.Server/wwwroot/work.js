// v0.17.32 (agreed with Faraz Moula, 28 Dec 2026): job roles beyond the fleet - My daily work, the roles and KPIs in Settings,
// help assignments for the day, acting for someone on leave, and the supervisor's rating of section staff.
// (c) 2026 Faraz Moula. All rights reserved.

// ---------------------------------------------------------------- My daily work (also filled by Tarahum AI)
async function pageWork(el) {
  const q = new URLSearchParams(location.hash.split('?')[1] || '');
  const today = dubaiToday();
  let date = q.get('date') || today;
  const minD = (() => { const d = new Date(today + 'T08:00:00Z'); d.setUTCDate(d.getUTCDate() - 7); return d.toISOString().slice(0, 10); })();
  const draw = async () => {
    const [r, notes] = await Promise.all([api(`/api/work/day?date=${date}`), api('/api/work/notes').catch(() => [])]);
    const src = (k) => k.source === 'ai' ? `<span class="chip ai-chip">✦ ${tr('by Tarahum AI')}</span>` : k.source === 'auto' ? `<span class="chip">${tr('counted by the system')}</span>` : k.source === 'form' ? `<span class="chip ok">${tr('saved')}</span>` : '';
    const lbl = (k) => esc(LANG === 'ar' && k.labelAr ? k.labelAr : k.label);
    el.innerHTML = `<div class="page-head"><div><h1>${tr('My daily work')}</h1><div class="muted">${esc((r.roles || []).join(' · ') || tr('No job role on this day'))}</div></div>
        <div class="spacer"></div><label class="small muted">${tr('Day')} <input type="date" id="wkDate" value="${date}" min="${minD}" max="${today}"></label></div>
      <div class="notice info" style="margin-bottom:14px">✦ ${tr('Easiest: tell Tarahum AI what you did, e.g. "today I served 23 beneficiaries and the area is ready" or "14 calls, 10 accepted, 4 rejected". It fills this form for you. You only need to fill it yourself if you want to.')}
        <button class="sm" id="wkAi" style="margin-inline-start:8px">${tr('Tell Tarahum AI')}</button></div>
      ${r.kpis.length ? `<div class="card"><div class="form" id="wkForm">
        ${r.kpis.map((k) => k.kind === 'check'
          ? `<label class="field full wk-check"><input type="checkbox" name="${esc(k.key)}" ${k.value > 0 ? 'checked' : ''} style="width:auto"> <span><b>${lbl(k)}</b> ${src(k)}${k.hint ? `<div class="small muted">${esc(k.hint)}</div>` : ''}</span></label>`
          : `<label class="field"><span>${lbl(k)} ${src(k)}</span><input type="number" min="0" step="1" name="${esc(k.key)}" value="${k.value ?? ''}" ${k.kind === 'auto' ? 'readonly' : ''} placeholder="${k.target ? tr('target') + ' ' + k.target : ''}">${k.hint ? `<small class="muted">${esc(k.hint)}</small>` : ''}</label>`).join('')}
        ${field(tr('Note (optional)'), `<textarea name="note" rows="2">${esc(r.note || '')}</textarea>`, 'full')}
        <div class="full"><button class="primary" id="wkSave">${tr('Save')}</button></div></div></div>`
      : `<div class="card empty">${tr('You have no job role on this day. Your supervisor or the admin gives roles in Settings → Job roles.')}</div>`}
      <div class="card"><h2>⏰ ${tr('My reminders and notes')}</h2>
        ${notes.length ? `<ul class="wk-notes">${notes.map((n) => `<li><span>${n.remindUtc ? `<b>${fmtDT(n.remindUtc)}</b>${n.sentUtc ? ' ✓' : ''} · ` : '📝 '}${esc(n.text)}${n.onName ? ` · <span class="chip">${esc(n.onName)}</span>` : ''}</span><button class="sm ghost" data-ndone="${n.id}">${tr('Done')}</button></li>`).join('')}</ul>`
          : `<div class="small muted">${tr('Ask Tarahum AI: "remind me at 4 pm to call the donor" or "note on 37148: brake noise".')}</div>`}</div>`;
    $('#wkDate', el).onchange = (e) => { date = e.target.value || today; draw(); };
    $('#wkAi', el).onclick = () => openTarahumAi();
    $$('[data-ndone]', el).forEach((b) => b.onclick = async () => { await api(`/api/work/notes/${b.dataset.ndone}/done`, { method: 'POST' }); draw(); });
    const save = $('#wkSave', el);
    if (save) save.onclick = (e) => runBusy(e.currentTarget, async () => {
      const f = $('#wkForm', el), values = {};
      r.kpis.forEach((k) => {
        const i = $(`[name="${CSS.escape(k.key)}"]`, f); if (!i || i.readOnly) return;
        if (k.kind === 'check') values[k.key] = i.checked ? 1 : 0; else if (i.value !== '') values[k.key] = +i.value;
      });
      await api('/api/work/day', { method: 'PUT', body: { date, values, note: $('[name="note"]', f).value || null } });
      toast(tr('Saved'), 'ok'); draw();
    });
  };
  await draw();
}

// ---------------------------------------------------------------- Settings: job roles, people in them, acting for someone on leave
async function workRolesCard(box) {
  let r;
  try { r = await api('/api/work/roles'); } catch (e) { box.innerHTML = `<div class="notice warn">${esc(e.message)}</div>`; return; }
  const nm = (id) => r.people.find((p) => p.id === id)?.fullName || '—';
  const pOpts = (sel) => r.people.map((p) => `<option value="${p.id}" ${p.id === sel ? 'selected' : ''}>${esc(p.fullName)}</option>`).join('');
  const rOpts = r.roles.filter((x) => x.isActive).map((x) => `<option value="${x.id}">${esc(x.name)}</option>`).join('');
  const KIND = { count: 'Number a day', check: 'Done each day', rating: 'Supervisor rating', auto: 'Counted by the system' };
  box.innerHTML = `<p class="muted small">${tr('Each role has its own duties and KPIs. Tick the people in a role and how much of their score it is (e.g. Furniture display 70% + Reception check 30%). For drivers, helpers and supervisors the rest of the score stays their fleet job. Staff tell Tarahum AI what they did each day, or fill My daily work.')}</p>
    <div class="wr-roles">${r.roles.map((x) => `<div class="wr-role ${x.isActive ? '' : 'off'}"><div class="row" style="align-items:center;gap:8px"><b>${esc(x.name)}</b>${x.isActive ? '' : `<span class="chip">${tr('off')}</span>`}<span class="spacer"></span><button class="sm" data-redit="${x.id}">${tr('Edit')}</button></div>
        <div class="small muted">${esc(x.description || '')}</div>
        <ul class="small wr-k">${x.kpis.map((k) => `<li>${esc(k.label)} <span class="muted">· ${tr(KIND[k.kind] || k.kind)}${k.target ? ` · ${tr('target')} ${k.target}` : ''} · ${k.weight}%</span></li>`).join('')}</ul>
        <div class="wr-ppl">${r.assignments.filter((a) => a.jobRoleId === x.id && !a.oneDay).map((a) => `<span class="chip">${esc(a.name || '')} · ${a.sharePct}%${a.to ? ` · ${tr('until')} ${fmtDate(a.to + 'T08:00:00Z')}` : ''} <button class="link" data-unas="${a.id}" aria-label="${esc(tr('Remove'))}">×</button></span>`).join('') || `<span class="small muted">${tr('Nobody yet')}</span>`}</div></div>`).join('')}</div>
    <div class="row" style="gap:8px;margin:10px 0 16px"><button class="sm" id="wrNew">+ ${tr('New role')}</button></div>
    <h3 style="margin:8px 0">${tr('Put someone in a role')}</h3>
    <div class="form" id="wrAs">${field(tr('Employee'), `<select name="employeeId"><option value="">…</option>${pOpts()}</select>`)}${field(tr('Role'), `<select name="jobRoleId">${rOpts}</select>`)}
      ${field(tr('Share of the score %'), '<input type="number" name="sharePct" value="100" min="1" max="100">')}${field(tr('From (optional)'), '<input type="date" name="from">')}${field(tr('Until (optional)'), '<input type="date" name="to">')}
      <div class="full"><button class="primary" id="wrAsSave">${tr('Add')}</button></div></div>
    <h3 style="margin:16px 0 8px">${tr('Acting for someone on leave')}</h3>
    <p class="muted small">${tr('E.g. Farid acts for Majid: for those days Farid gets Majid\'s tasks, reminders, team view and KPIs; Majid is not scored while on leave.')}</p>
    ${r.acting.length ? `<ul class="small">${r.acting.map((a) => `<li><b>${esc(a.name || '')}</b> ${tr('acts for')} <b>${esc(a.forName || '')}</b> · ${fmtDate(a.from + 'T08:00:00Z')} – ${fmtDate(a.to + 'T08:00:00Z')}${a.now ? ` <span class="chip ok">${tr('now')}</span>` : ''} <button class="link" data-actrm="${a.index}">${tr('Remove')}</button></li>`).join('')}</ul>` : ''}
    <div class="form" id="wrAct">${field(tr('Who acts'), `<select name="employeeId"><option value="">…</option>${pOpts()}</select>`)}${field(tr('For (on leave)'), `<select name="forId"><option value="">…</option>${pOpts()}</select>`)}
      ${field(tr('From'), '<input type="date" name="from">')}${field(tr('Until'), '<input type="date" name="to">')}<div class="full"><button class="primary" id="wrActSave">${tr('Save')}</button></div></div>`;
  const again = (x) => { r = x; workRolesCard(box); };
  $$('[data-unas]', box).forEach((b) => b.onclick = async () => { if (!confirm(tr('Remove this person from the role?'))) return; again(await api(`/api/work/assign/${b.dataset.unas}`, { method: 'DELETE' })); });
  $$('[data-actrm]', box).forEach((b) => b.onclick = async () => again(await api(`/api/work/acting/${b.dataset.actrm}`, { method: 'DELETE' })));
  $('#wrAsSave', box).onclick = (e) => runBusy(e.currentTarget, async () => {
    const f = readForm($('#wrAs', box)); if (!f.employeeId) throw new Error(tr('Choose the employee.'));
    again(await api('/api/work/assign', { method: 'POST', body: { employeeId: f.employeeId, jobRoleId: f.jobRoleId, sharePct: +f.sharePct || 100, from: f.from || null, to: f.to || null } }));
  });
  $('#wrActSave', box).onclick = (e) => runBusy(e.currentTarget, async () => {
    const f = readForm($('#wrAct', box)); if (!f.employeeId || !f.forId || !f.from || !f.to) throw new Error(tr('Choose both people and the dates.'));
    again(await api('/api/work/acting', { method: 'POST', body: f }));
  });
  const editRole = (role) => {
    const x = role || { name: '', nameAr: '', description: '', isActive: true, sortOrder: r.roles.length + 1, kpis: [{ key: '', label: '', kind: 'count', target: 10, weight: 50 }, { key: 'rating', label: 'Supervisor rating', kind: 'rating', target: 5, weight: 25 }] };
    const row = (k, i) => `<tr data-ki="${i}"><td><input data-k="label" value="${esc(k.label)}" placeholder="${esc(tr('What is measured'))}"></td>
      <td><select data-k="kind">${Object.entries(KIND).map(([v, l]) => `<option value="${v}" ${k.kind === v ? 'selected' : ''}>${tr(l)}</option>`).join('')}</select></td>
      <td><input data-k="target" type="number" min="0" value="${k.target}" style="width:80px" title="${esc(tr('Daily target (numbers)'))}"></td><td><input data-k="weight" type="number" min="0" max="100" value="${k.weight}" style="width:70px"></td>
      <td><input data-k="key" type="hidden" value="${esc(k.key)}"><button class="link" data-kdel="${i}">×</button></td></tr>`;
    modal(role ? tr('Edit role') : tr('New role'), `<div class="form">${field(tr('Name'), `<input name="name" value="${esc(x.name)}">`)}${field(tr('Name in Arabic'), `<input name="nameAr" value="${esc(x.nameAr || '')}" dir="rtl">`)}
        ${field(tr('Duties'), `<textarea name="description" rows="3">${esc(x.description || '')}</textarea>`, 'full')}
        <label class="field full"><span><input type="checkbox" name="isActive" ${x.isActive ? 'checked' : ''} style="width:auto"> ${tr('In use')}</span></label></div>
      <h4>${tr('KPIs')}</h4><div class="table-wrap"><table class="wr-kt"><thead><tr><th>${tr('KPI')}</th><th>${tr('How')}</th><th>${tr('Target a day')}</th><th>${tr('Weight %')}</th><th></th></tr></thead><tbody id="kRows">${x.kpis.map(row).join('')}</tbody></table></div>
      <button class="sm" id="kAdd">+ ${tr('KPI')}</button>
      <p class="small muted">${tr('"Counted by the system" works for: donors_added (donors he adds to the schedule), calls (accepted + rejected calls), items_received (items he receives at the warehouse). Weights are shares of this role.')}</p>`,
      [{ label: tr('Cancel') }, { label: tr('Save'), cls: 'primary', onClick: async (m, close) => {
        const f = readForm(m);
        const kpis = $$('#kRows tr', m).map((tr_) => { const g = (k) => $(`[data-k="${k}"]`, tr_).value; return { key: g('key'), label: g('label'), labelAr: null, kind: g('kind'), target: +g('target') || 0, weight: +g('weight') || 0, hint: null }; }).filter((k) => k.label);
        const res = await api('/api/work/roles', { method: 'POST', body: { id: role?.id || null, name: f.name, nameAr: f.nameAr || null, description: f.description || null, isActive: !!$('[name="isActive"]', m).checked, sortOrder: x.sortOrder || 0, kpis } });
        close(); again(res);
      } }], { wide: true });
    const m = document.querySelector('.modal:last-of-type') || document;
    const wire = () => $$('[data-kdel]', m).forEach((b) => b.onclick = () => { b.closest('tr').remove(); });
    wire();
    $('#kAdd', m).onclick = () => { $('#kRows', m).insertAdjacentHTML('beforeend', row({ key: '', label: '', kind: 'count', target: 10, weight: 20 }, Date.now())); wire(); };
  };
  $$('[data-redit]', box).forEach((b) => b.onclick = () => editRole(r.roles.find((x) => x.id === b.dataset.redit)));
  $('#wrNew', box).onclick = () => editRole(null);
}

// ---------------------------------------------------------------- Section staff (Fleet > Drivers > Section staff): rating and today's help
// v0.17.86 (asked 31 Dec 2026): a clearer bar on everyone's page - each star shows what it does to the score, an optional
// reason (up to 20 lines), and the rating is saved with "Save rating"
function workStaffTools(id) {
  return `<div class="card wk-tools" id="wkT">
    <div class="wk-blk"><div class="wk-h">⭐ ${tr('Rate this month')}</div>
      <div class="wk-row"><select id="wkRole" class="wk-sel"></select>
        <span class="wk-stars" id="wkStars">${[1, 2, 3, 4, 5].map((n) => `<button type="button" class="star" data-st="${n}" aria-label="${n}">★</button>`).join('')}</span>
        <span class="wk-lbl" id="wkLbl"></span></div>
      <div class="wk-hint" id="wkHint"></div>
      <textarea id="wkNote" rows="4" maxlength="2000" placeholder="${esc(tr('Why this rating? (optional, up to 20 lines)'))}"></textarea>
      <div class="wk-row" style="margin-top:6px"><button class="primary sm" id="wkSave" disabled>${tr('Save rating')}</button><span class="small muted" id="wkSaved"></span></div></div>
    <div class="wk-blk"><div class="wk-h">🤝 ${tr("Today's help")}</div>
      <div class="wk-row"><select id="wkHelp" class="wk-sel"><option value="">${tr('Choose the section…')}</option></select><button class="primary sm" id="wkHelpGo">${tr('Give')}</button></div>
      <div class="small muted" style="margin-top:6px">${tr('He helps that section today; its KPIs count for him on this day.')}</div></div>
  </div>`;
}
async function wireWorkStaffTools(d, id, reload) {
  const m0 = dubaiToday().slice(0, 8) + '01';
  const [r, cur, perf] = await Promise.all([api('/api/work/roles').catch(() => null), api(`/api/work/rating/${id}`).catch(() => ({ ratings: [] })),
    api(`/api/performance/person/${id}?from=${m0}&to=${dubaiToday()}`).catch(() => null)]);
  if (!r) { $('#wkT', d)?.remove(); return; }
  const WORD = ['', tr('Poor'), tr('Below expectations'), tr('Meets expectations'), tr('Very good'), tr('Excellent')];
  const mine = r.assignments.filter((a) => a.employeeId === id).map((a) => a.jobRoleId);
  const person = (r.people || []).find((x) => x.id === id);
  const fleetRole = person && person.fleetRole && person.fleetRole !== 'None' ? person.fleetRole : null;
  const roles = r.roles.filter((x) => mine.includes(x.id));
  const sel = $('#wkRole', d);
  sel.innerHTML = (fleetRole ? `<option value="">${tr('Fleet work')}</option>` : '') + roles.map((x) => `<option value="${x.id}">${esc(x.name)}</option>`).join('') || `<option value="">${tr('Overall work')}</option>`;
  sel.style.display = sel.options.length > 1 ? '' : 'none';
  $('#wkHelp', d).innerHTML += r.roles.filter((x) => x.isActive && !x.name.toLowerCase().includes('assist')).map((x) => `<option value="${x.id}">${esc(x.name)}</option>`).join('');
  const stars = $$('[data-st]', d), lbl = $('#wkLbl', d), hint = $('#wkHint', d), note = $('#wkNote', d), save = $('#wkSave', d);
  const saved = () => (cur.ratings || []).find((x) => (x.jobRoleId || '') === (sel.value || ''));
  let chosen = 0;
  // the rating part of his score for the chosen role, and what each star would make it
  const ratingPart = () => {
    const parts = perf?.parts || [];
    if (!sel.value) return fleetRole === 'Helper' ? parts.find((x) => x.key === 'rating') : null;
    const name = sel.selectedOptions[0]?.textContent || '';
    const rp = parts.filter((x) => x.key === 'job:rating');
    return rp.find((x) => x.label.startsWith(name)) || (rp.length === 1 ? rp[0] : null);
  };
  const pts = (n) => (!sel.value && fleetRole === 'Helper' ? [0, 25, 25, 65, 100, 100][n] : n * 20);
  const estimate = (n) => {
    const parts = (perf?.parts || []).filter((x) => x.weight > 0); const rp = ratingPart();
    if (!rp) return null;
    let S = 0, W = 0; parts.forEach((x) => { if (x.points != null) { S += x.points * x.weight; W += x.weight; } });
    if (rp.points != null) S -= rp.points * rp.weight; else W += rp.weight;
    S += pts(n) * rp.weight;
    return W > 0 ? Math.round(S / W) : null;
  };
  const hintFor = (n) => {
    if (!n) return tr('Choose the stars - each one shows what it does to his score.');
    const rp = ratingPart(), est = estimate(n);
    if (!rp) return `${'★'.repeat(n)} ${WORD[n]} · ${tr('kept on his record; it is not part of this score yet.')}`;
    return `${'★'.repeat(n)} ${WORD[n]} · ${tr('rating part')} ${pts(n)}/100 (${rp.weight}% ${tr('of his score')}) → ${tr('his score about')} <b>${est ?? '—'}</b>${perf?.score != null ? ` (${tr('now')} ${perf.score})` : ''}`;
  };
  const paint = (n, hover = false) => {
    stars.forEach((b) => b.classList.toggle('on', +b.dataset.st <= n));
    const sv = saved();
    lbl.textContent = n ? `${n}/5 · ${WORD[n]}` : sv ? '' : tr('Not rated this month'); lbl.classList.toggle('muted', !n);
    hint.innerHTML = hintFor(n);
    if (!hover) $('#wkSaved', d).textContent = sv ? `${tr('Saved this month')}: ${sv.stars}/5` : '';
  };
  const load = () => { const sv = saved(); chosen = sv?.stars || 0; note.value = sv?.note || ''; save.disabled = true; paint(chosen); };
  load();
  sel.onchange = load;
  note.oninput = () => { save.disabled = !chosen; };
  stars.forEach((b) => {
    b.onmouseenter = () => paint(+b.dataset.st, true);
    b.onmouseleave = () => paint(chosen);
    b.onclick = () => { chosen = +b.dataset.st; save.disabled = false; paint(chosen); note.focus(); };
  });
  save.onclick = (e) => runBusy(e.currentTarget, async () => {
    if (!chosen) throw new Error(tr('Choose the stars first.'));
    const lines = note.value.split('\n'); if (lines.length > 20) note.value = lines.slice(0, 20).join('\n');
    await api('/api/work/rate', { method: 'POST', body: { employeeId: id, jobRoleId: sel.value || null, stars: chosen, note: note.value.trim() || null } });
    cur.ratings = (cur.ratings || []).filter((x) => (x.jobRoleId || '') !== (sel.value || '')).concat([{ jobRoleId: sel.value || null, stars: chosen, note: note.value.trim() || null }]);
    const est = estimate(chosen);
    toast(`${tr('Rating saved')}: ${chosen}/5${est != null ? ` · ${tr('his score about')} ${est}` : ''}`, 'ok');
    save.disabled = true; paint(chosen);
    setTimeout(reload, 600);   // his page shows the new score
  });
  $('#wkHelpGo', d).onclick = (e) => runBusy(e.currentTarget, async () => {
    const roleId = $('#wkHelp', d).value; if (!roleId) throw new Error(tr('Choose the section.'));
    await api('/api/work/help', { method: 'POST', body: { employeeId: id, jobRoleId: roleId, date: dubaiToday() } });
    toast(tr('Given for today - he is told'), 'ok'); reload();
  });
}
