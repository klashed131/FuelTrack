// v0.17.34 (agreed with Faraz Moula, 28 Dec 2026): many bills scanned into one PDF - Tarahum AI finds each bill, the person checks
// one card per bill (or submits as it is), and each bill is saved with its own pages, split by kind and between vehicles.
// Also: the bill details window (date, purpose, cost before opening; all details, download and correct when opened).
// (c) 2026 Faraz Moula. All rights reserved.

const BILL_LIBS = {
  pdfjs: 'https://cdnjs.cloudflare.com/ajax/libs/pdf.js/3.11.174/pdf.min.js',
  worker: 'https://cdnjs.cloudflare.com/ajax/libs/pdf.js/3.11.174/pdf.worker.min.js',
  pdflib: 'https://cdnjs.cloudflare.com/ajax/libs/pdf-lib/1.17.1/pdf-lib.min.js',
};
const BILL_KINDS = ['Service', 'Repair', 'Tyres', 'CarWash', 'Registration', 'Insurance', 'Permit', 'Fine', 'Accident', 'Fuel', 'Purchase', 'Other'];
function billLoad(src) { return new Promise((ok, no) => { if ([...document.scripts].some((s) => s.src === src)) return ok(); const s = document.createElement('script'); s.src = src; s.onload = ok; s.onerror = () => no(new Error('Could not load the PDF reader. Check the internet and try again.')); document.head.appendChild(s); }); }
async function billPdfLibs() {
  await billLoad(BILL_LIBS.pdfjs); window.pdfjsLib.GlobalWorkerOptions.workerSrc = BILL_LIBS.worker;
  await billLoad(BILL_LIBS.pdflib);
}
/** How many pages a PDF has (0 when it cannot be read). */
async function billPageCount(file) {
  try { await billPdfLibs(); const pdf = await window.pdfjsLib.getDocument({ data: await file.arrayBuffer() }).promise; return pdf.numPages; } catch { return 0; }
}

/** One scan with many bills: read, check and save. */
async function billSplitFlow(file, out, vehicles, done, defaultVehicleId = null) {
  out.innerHTML = `<div class="notice"><span class="spin"></span> ${tr('Opening the scan…')}</div>`;
  await billPdfLibs();
  const bytes = new Uint8Array(await file.arrayBuffer());
  const pdf = await window.pdfjsLib.getDocument({ data: bytes.slice() }).promise;
  const pages = [];   // jpeg blobs + small previews
  for (let i = 1; i <= pdf.numPages; i++) {
    out.innerHTML = `<div class="notice"><span class="spin"></span> ${tr('Preparing page')} ${i} / ${pdf.numPages}…</div>`;
    const pg = await pdf.getPage(i);
    const vp0 = pg.getViewport({ scale: 1 }); const scale = Math.min(2.2, 1400 / vp0.width);
    const vp = pg.getViewport({ scale });
    const c = document.createElement('canvas'); c.width = vp.width; c.height = vp.height;
    await pg.render({ canvasContext: c.getContext('2d'), viewport: vp }).promise;
    // v0.17.36: each picture carries its page number, so Tarahum AI never mixes up pages
    const band = Math.round(c.width * 0.045), st = document.createElement('canvas'); st.width = c.width; st.height = c.height + band;
    const sx = st.getContext('2d'); sx.fillStyle = '#0f172a'; sx.fillRect(0, 0, st.width, band); sx.fillStyle = '#fff'; sx.font = `bold ${Math.round(band * 0.62)}px sans-serif`; sx.textBaseline = 'middle';
    sx.fillText(`PAGE ${i} OF ${pdf.numPages}`, band * 0.4, band / 2); sx.drawImage(c, 0, band);
    const blob = await new Promise((r) => st.toBlob(r, 'image/jpeg', 0.82));
    const t = document.createElement('canvas'); t.width = 180; t.height = Math.round(180 * vp.height / vp.width); t.getContext('2d').drawImage(c, 0, 0, t.width, t.height);
    pages.push({ blob, thumb: t.toDataURL('image/jpeg', 0.7), big: URL.createObjectURL(blob) });
  }
  out.innerHTML = `<div class="notice"><span class="spin"></span> ${tr('Tarahum AI is reading')} ${pages.length} ${tr('pages, finding each bill, its vehicle, date and cost… (about a minute)')}</div>`;
  const fd = new FormData(); pages.forEach((p, i) => fd.append('pages', p.blob, `p${i + 1}.jpg`));
  const r = await careJob('/api/care/bills/split/read', fd, out);   // v0.17.56: in the background (no error 524 on long scans)
  const docs = r.docs.map((d) => ({ ...d, skip: false,
    vehicles: d.vehicles.length ? d.vehicles.map((v) => ({ vehicleId: v.vehicleId || '', asked: v.asked, share: Math.round(10000 / d.vehicles.length) / 100 })) : [{ vehicleId: defaultVehicleId || '', asked: null, share: 100 }],   // no plate: the vehicle whose page it was uploaded on
    parts: d.byKind.length ? d.byKind.map((p) => ({ kind: p.kind, amountAed: p.amountAed })) : [{ kind: d.kind, amountAed: d.totalAed || 0 }] }));
  const vOpt = (sel) => `<option value="">${tr('— choose the vehicle —')}</option>` + r.vehicles.map((v) => `<option value="${v.id}" ${v.id === sel ? 'selected' : ''}>${esc(v.plate)} · ${esc(v.name || '')}</option>`).join('');
  const ST = { ok: ['ok', '✓ ' + tr('Matched')], check: ['warn', '⚠ ' + tr('Check')], noPlate: ['bad', '⚠ ' + tr('No plate')], otherPlate: ['bad', '⚠ ' + tr('Other plate')], duplicate: ['bad', '⚠ ' + tr('Already saved')] };
  const draw = () => {
    const n = { ok: docs.filter((d) => d.status === 'ok').length, attn: docs.filter((d) => d.status !== 'ok').length };
    out.innerHTML = `<div class="bs-head"><b>${docs.length} ${tr('documents found in')} ${pages.length} ${tr('pages')}</b> · <span class="chip ok">${n.ok} ${tr('matched')}</span> ${n.attn ? `<span class="chip warn">${n.attn} ${tr('need a look')}</span>` : ''}
        <span class="spacer"></span><button class="primary" id="bsSave">${tr('Save all')}</button></div>
      <p class="small muted">${tr('Correct what is marked, or press Save all to submit as it is: bills with a known vehicle are saved, the others wait under "Waiting for a check". Estimates are kept but not counted until approved; supporting papers have no cost of their own.')}</p>
      ${docs.map((d, i) => `<div class="bs-card ${d.skip ? 'skip' : ''} st-${d.status}" data-i="${i}">
        <div class="bs-pages">${d.pages.map((p) => `<img src="${pages[p - 1].thumb}" data-big="${p}" alt="${tr('Page')} ${p}" title="${tr('Page')} ${p}">`).join('')}<small>${tr('Page')} ${d.pages.join(', ')}</small></div>
        <div class="bs-body">
          <div class="row" style="gap:6px;flex-wrap:wrap;align-items:center"><span class="chip ${ST[d.status]?.[0] || 'info'}">${ST[d.status]?.[1] || d.status}</span>${d.isEstimate ? `<span class="chip warn">${tr('Estimate')}</span>` : ''}${d.supporting ? `<span class="chip">${tr('Supporting paper')}${d.supportsDoc != null ? ' · ' + tr('goes with') + ' #' + (d.supportsDoc + 1) : ''}</span>` : ''}
            <b>#${i + 1} ${esc(d.title)}</b><span class="spacer"></span><label class="small"><input type="checkbox" data-k="skip" ${d.skip ? 'checked' : ''} style="width:auto"> ${tr('Do not save')}</label></div>
          ${d.checks.length ? `<ul class="bs-checks">${d.checks.map((c) => `<li>${esc(c)}</li>`).join('')}</ul>` : ''}
          <div class="bs-g">
            <label>${tr('Date')}<input type="date" data-k="date" value="${d.date || ''}"></label>
            <label>${tr('Supplier')}<input data-k="supplier" value="${esc(d.supplier || '')}"></label>
            <label>${tr('Invoice no.')}<input data-k="invoiceNo" data-nomic value="${esc(d.invoiceNo || '')}"></label>
            <label style="grid-column:1/-1">${tr('Title')}<input data-k="title" value="${esc(d.title || '')}"></label></div>
          <div class="bs-sub"><b>${tr('Vehicle(s)')}</b>${d.vehicles.map((v, k) => `<div class="row" style="gap:6px;align-items:center;flex-wrap:wrap"><select data-v="${k}">${vOpt(v.vehicleId)}</select>${v.asked && !v.vehicleId ? `<small class="muted">${tr('on the bill')}: ${esc(v.asked)} – ${tr('not in the system')}</small> <button class="sm" data-vnew="${k}">➕ ${tr('Add as new vehicle')}</button>` : ''}${d.vehicles.length > 1 ? `<input type="number" step="0.01" data-vs="${k}" value="${v.share}" style="width:80px"> %` : ''}${d.vehicles.length > 1 ? `<button class="link" data-vrm="${k}">×</button>` : ''}</div>`).join('')}
            <button class="sm ghost" data-vadd>+ ${tr('Split with another vehicle')}</button></div>
          ${d.supporting ? `<div class="bs-sub"><span class="small muted">${tr('Supporting paper: no cost of its own')}${d.supportsDoc != null ? ` – ${tr('the cost is on bill')} #${d.supportsDoc + 1}` : ''}.</span>
            <label class="small"><input type="checkbox" data-k="supporting" checked style="width:auto"> ${tr('Supporting paper (no own cost)')}</label></div>` : `<div class="bs-sub"><b>${tr('Cost by kind (AED, with VAT)')}</b>${d.parts.map((p, k) => `<div class="row" style="gap:6px;align-items:center"><select data-pk="${k}">${BILL_KINDS.map((x) => `<option value="${x}" ${x === p.kind ? 'selected' : ''}>${esc(tr(KIND_LABEL?.[x] || x))}</option>`).join('')}</select><input type="number" step="0.01" data-pa="${k}" value="${p.amountAed ?? ''}" style="width:120px">${d.parts.length > 1 ? `<button class="link" data-prm="${k}">×</button>` : ''}</div>`).join('')}
            <button class="sm ghost" data-padd>+ ${tr('Another kind')}</button>
            ${d.lines.length ? `<details class="small"><summary>${d.lines.length} ${tr('lines on the bill')}</summary><ul>${d.lines.map((l) => `<li>${esc(l.description)} – <b>${l.amountAed ?? ''}</b> <span class="muted">${esc(tr(KIND_LABEL?.[l.kind] || l.kind))}</span></li>`).join('')}</ul></details>` : ''}
            <div class="row" style="gap:14px;margin-top:6px"><label class="small"><input type="checkbox" data-k="isEstimate" ${d.isEstimate ? 'checked' : ''} style="width:auto"> ${tr('Estimate (not counted until approved)')}</label>
              <label class="small"><input type="checkbox" data-k="supporting" ${d.supporting ? 'checked' : ''} style="width:auto"> ${tr('Supporting paper (no own cost)')}</label></div></div>`}
        </div></div>`).join('')}
      <div class="row" style="justify-content:flex-end;margin-top:10px"><button class="primary" id="bsSave2">${tr('Save all')}</button></div>`;
    $$('.bs-card', out).forEach((card) => {
      const d = docs[+card.dataset.i];
      $$('[data-k]', card).forEach((inp) => inp.onchange = () => { const k = inp.dataset.k; d[k] = inp.type === 'checkbox' ? inp.checked : inp.type === 'number' ? (inp.value === '' ? null : +inp.value) : inp.value; if (k === 'skip') card.classList.toggle('skip', d.skip); if (k === 'supporting') { if (!d.supporting && !d.parts.length) d.parts = [{ kind: d.kind, amountAed: d.totalAed || 0 }]; draw(); } });
      $$('[data-v]', card).forEach((s) => s.onchange = () => { d.vehicles[+s.dataset.v].vehicleId = s.value; });
      // v0.17.42: the plate on the bill is not in the system - add the vehicle here, the bill is filed on it
      $$('[data-vnew]', card).forEach((b) => b.onclick = async () => {
        const x = d.vehicles[+b.dataset.vnew]; const nv = await quickAddVehicle(x.asked);
        if (!nv) return;
        if (!r.vehicles.some((v) => v.id === nv.id)) r.vehicles.push({ id: nv.id, plate: nv.plate, name: nv.name });
        x.vehicleId = nv.id; draw();
      });
      $$('[data-vs]', card).forEach((s) => s.onchange = () => { d.vehicles[+s.dataset.vs].share = +s.value || 0; });
      $$('[data-vrm]', card).forEach((b) => b.onclick = () => { d.vehicles.splice(+b.dataset.vrm, 1); const e = Math.round(10000 / d.vehicles.length) / 100; d.vehicles.forEach((v) => (v.share = e)); draw(); });
      $('[data-vadd]', card).onclick = () => { d.vehicles.push({ vehicleId: '', share: 0 }); const e = Math.round(10000 / d.vehicles.length) / 100; d.vehicles.forEach((v) => (v.share = e)); draw(); };
      $$('[data-pk]', card).forEach((s) => s.onchange = () => { d.parts[+s.dataset.pk].kind = s.value; });
      $$('[data-pa]', card).forEach((s) => s.onchange = () => { d.parts[+s.dataset.pa].amountAed = +s.value || 0; });
      $$('[data-prm]', card).forEach((b) => b.onclick = () => { d.parts.splice(+b.dataset.prm, 1); draw(); });
      if ($('[data-padd]', card)) $('[data-padd]', card).onclick = () => { d.parts.push({ kind: 'Other', amountAed: 0 }); draw(); };
      $$('[data-big]', card).forEach((im) => im.onclick = () => modal(`${tr('Page')} ${im.dataset.big}`, `<img src="${pages[+im.dataset.big - 1].big}" style="width:100%;border-radius:8px" alt="">`, [{ label: tr('Close') }], { wide: true }));
    });
    const save = (e) => runBusy(e.currentTarget, async () => {
      const keep = docs.filter((d) => !d.skip);
      const form = new FormData();
      const src = await window.PDFLib.PDFDocument.load(bytes);
      for (const d of keep) {
        const one = await window.PDFLib.PDFDocument.create();
        (await one.copyPages(src, d.pages.map((p) => p - 1))).forEach((p) => one.addPage(p));
        form.append('doc' + d.index, new Blob([await one.save()], { type: 'application/pdf' }), `bill-${d.index + 1}.pdf`);
      }
      const json = keep.map((d) => ({ index: d.index, vehicles: d.vehicles.filter((v) => v.vehicleId).map((v) => ({ vehicleId: v.vehicleId, sharePct: v.share || 0 })),
        parts: d.supporting ? [{ kind: d.kind, amountAed: 0 }] : d.parts.map((p) => ({ kind: p.kind, amountAed: p.amountAed || 0 })), date: d.date || null, supplier: d.supplier || null, invoiceNo: d.invoiceNo || null, odometerKm: d.odometerKm ?? null,
        title: d.title || 'Bill', notes: d.notes || null, expiryDate: d.expiryDate || null, isEstimate: !!d.isEstimate, supporting: !!d.supporting, supportsDoc: d.supportsDoc ?? null,
        checks: d.checks, lines: d.lines.map((l) => ({ description: l.description, category: l.category, kind: l.kind, amountAed: l.amountAed })),
        oilChange: !!d.oilChange, nextServiceKm: d.nextServiceKm ?? null, nextServiceDate: d.nextServiceDate || null, confirm: true }));
      form.append('json', JSON.stringify(json));
      const res = await api('/api/care/bills/split/save', { method: 'POST', form });
      out.innerHTML = `<div class="notice ok">✓ ${res.saved} ${tr('records saved to the vehicles')}${res.waiting ? ` · ${res.waiting} ${tr('waiting for a check (no vehicle chosen)')}` : ''}. ${tr('The costs and Tarahum AI advice of these vehicles are updated.')}</div>`;
      done?.();
    });
    $('#bsSave', out).onclick = save; $('#bsSave2', out).onclick = save;
  };
  draw();
}

/** The bill details window: everything about the bill, the document, download and correct. */
async function billDetails(id, vehicles, after) {
  const r = await api(`/api/care/records/${id}/details`);
  const rows = [[tr('Vehicle'), `${esc(r.plate || tr('not chosen'))} ${r.vehicleName ? '· ' + esc(r.vehicleName) : ''}${r.sharePct ? ` · ${r.sharePct}% ${tr('of the bill')}` : ''}`],
    [tr('What'), esc(tr(KIND_LABEL?.[r.kind] || r.kind))], [tr('Date'), fmtDate(r.date + 'T08:00:00Z')], [tr('Supplier'), esc(r.workshop || '—')],
    [tr('Invoice no.'), esc(r.referenceNo || '—')], [tr('Cost'), r.costAed != null ? aedN(r.costAed) : r.estimateAed != null ? `${aedN(r.estimateAed)} <span class="chip warn">${tr('Estimate – not counted yet')}</span>` : r.supporting ? `<span class="chip">${tr('Supporting paper')}</span>` : '—'],
    [tr('Km'), r.odometerKm ? n0(r.odometerKm) + ' km' : '—'], ...(r.expiry ? [[tr('Valid until'), fmtDate(r.expiry + 'T08:00:00Z')]] : []), ...(r.oilChange ? [[tr('Oil change'), '✓' + (r.nextServiceKm ? ` · ${tr('next at')} ${n0(r.nextServiceKm)} km` : '')]] : [])];
  modal(r.title, `${r.warnings.length ? `<ul class="bs-checks">${r.warnings.map((w) => `<li>${esc(w)}</li>`).join('')}</ul>` : ''}
      <table class="kv"><tbody>${rows.map(([k, v]) => `<tr><th>${k}</th><td>${v}</td></tr>`).join('')}</tbody></table>
      ${r.details ? `<p class="small">${esc(r.details)}</p>` : ''}
      ${r.lines.length ? `<h4>${tr('Lines')}</h4><div class="table-wrap"><table><tbody>${r.lines.map((l) => `<tr><td>${esc(l.description)}</td><td class="small muted">${esc(String(l.category || '').split('|')[0])}</td><td class="num">${l.amountAed != null ? aedN(l.amountAed) : ''}</td></tr>`).join('')}</tbody></table></div>` : ''}
      ${r.parts.length ? `<h4>${tr('Other parts of the same bill')}</h4><ul class="small">${r.parts.map((p) => `<li>${esc(p.plate || '—')} · ${esc(tr(KIND_LABEL?.[p.kind] || p.kind))} · ${p.costAed != null ? aedN(p.costAed) : p.estimateAed != null ? aedN(p.estimateAed) + ' (' + tr('estimate') + ')' : tr('supporting')}</li>`).join('')}</ul>` : ''}`,
    [...(r.hasFile ? [{ label: tr('Open the document'), onClick: () => openDocument(`/api/care/records/${id}/file`, r.title) }] : []),
      ...(r.estimateAed != null && r.costAed == null ? [{ label: tr('Approved / paid – count it'), onClick: async (m, close) => { await api(`/api/care/records/${id}/approve-estimate`, { method: 'POST' }); close(); toast(tr('Counted in the vehicle cost'), 'ok'); after?.(); } }] : []),
      { label: tr('Correct'), onClick: (m, close) => { close(); billCorrect(r, vehicles, after); } },
      { label: tr('Close'), cls: 'primary' }]);
}
function billCorrect(r, vehicles, after) {
  modal(tr('Correct the bill'), `<div class="form">
      ${field(tr('Vehicle'), `<select name="vehicleId">${(vehicles || []).map((v) => `<option value="${v.id}" ${v.id === r.vehicleId ? 'selected' : ''}>${esc(v.plate)} · ${esc(v.name || '')}</option>`).join('')}</select>`)}
      ${field(tr('What'), `<select name="kind">${BILL_KINDS.map((k) => `<option value="${k}" ${k === r.kind ? 'selected' : ''}>${esc(tr(KIND_LABEL?.[k] || k))}</option>`).join('')}</select>`)}
      ${field(tr('Date'), `<input type="date" name="date" value="${r.date}">`)}${field(tr('Cost (AED)'), `<input type="number" step="0.01" name="costAed" value="${r.costAed ?? r.estimateAed ?? ''}">`)}
      ${field(tr('Km'), `<input type="number" name="odometerKm" value="${r.odometerKm ?? ''}">`)}${field(tr('Title'), `<input name="title" value="${esc(r.title)}">`, 'full')}</div>`,
    [{ label: tr('Cancel') }, { label: tr('Save'), cls: 'primary', onClick: async (m, close) => {
      const f = readForm(m);
      await api(`/api/care/bills/${r.id}/confirm`, { method: 'POST', body: { vehicleId: f.vehicleId || null, kind: f.kind, date: f.date, title: f.title, costAed: f.costAed === '' ? null : +f.costAed, odometerKm: f.odometerKm === '' ? null : +f.odometerKm } });
      close(); toast(tr('Saved'), 'ok'); after?.();
    } }]);
}


// ---------------------------------------------------------------- v0.17.42 (agreed 29 Dec 2026): add a vehicle from a bill's plate
let QV_PEOPLE = null;
async function quickAddVehicle(plate) {
  if (!QV_PEOPLE) { try { QV_PEOPLE = (await api('/api/care/vehicles/refs')).people; } catch { QV_PEOPLE = []; } }
  return new Promise((resolve) => {
    let done = false;
    const m = modal(tr('Add as new vehicle'), `<p class="small muted">${tr('This plate is not in the system yet. Add it, and the bill is filed on it and counted in its costs.')}</p>
      <div class="form">
        <label>${tr('Plate')}<input name="plate" value="${esc(plate || '')}" data-nomic></label>
        <label>${tr('Type')}<select name="kind"><option value="fleet|Van">${tr('Fleet van')}</option><option value="fleet|Pickup">${tr('Fleet pickup')}</option><option value="car|">${tr('Tarahum car')}</option><option value="private|">${tr('Private car (staff)')}</option></select></label>
        <label>${tr('Make')}<input name="make" placeholder="Toyota"></label>
        <label>${tr('Model')}<input name="model" placeholder="Hiace"></label>
        <label id="qvPerson" hidden>${tr('Whose car / main user')}<select name="employeeId"><option value="">${tr('— choose —')}</option>${QV_PEOPLE.map((p) => `<option value="${p.id}">${esc(p.fullName)}</option>`).join('')}</select></label>
      </div>`, [
      { label: tr('Cancel'), onClick: (mm, close) => { close(); } },
      { label: tr('Add vehicle'), cls: 'primary', onClick: async (mm, close) => {
        const f = readForm(mm); const [kind, type] = (f.kind || 'fleet|Van').split('|');
        try {
          const nv = await api('/api/care/vehicles/quick', { method: 'POST', body: { plate: f.plate, kind, type: type || null, make: f.make || null, model: f.model || null, employeeId: f.employeeId || null } });
          toast(nv.existed ? tr('This plate was already in the system - chosen.') : tr('Vehicle added'), 'ok');
          done = true; close(); resolve(nv);
        } catch (e) { toast(e.message, 'err'); }
      } }]);
    const sel = m.querySelector('[name="kind"]'), per = m.querySelector('#qvPerson');
    sel.onchange = () => { per.hidden = sel.value.startsWith('fleet'); };
    const obs = new MutationObserver(() => { if (!document.body.contains(m) && !done) { obs.disconnect(); resolve(null); } });
    obs.observe(document.body, { childList: true, subtree: true });
  });
}


// ---------------------------------------------------------------- v0.17.43 (asked 29 Dec 2026): one plate = one vehicle; join duplicates, delete vehicles
async function dupBanner(host) {
  if (!host) return;
  let groups = [];
  try { groups = await api('/api/care/vehicles/duplicates'); } catch { return; }
  if (!groups.length) { host.innerHTML = ''; return; }
  const KL = { fleet: tr('Fleet'), car: tr('Tarahum car'), private: tr('Private car') };
  host.innerHTML = `<div class="notice warn"><b>⚠ ${groups.length} ${tr('plate(s) entered more than once')}</b> – ${tr('one plate is one vehicle. Choose the one to keep; the others are joined into it (all their trips, bills and papers move to it).')}
    ${groups.map((g, i) => `<div class="card" style="margin:8px 0 0;padding:10px" data-dg="${i}">${g.map((v, k) => `<label class="row" style="gap:8px;align-items:center;margin:2px 0"><input type="radio" name="keep${i}" value="${v.id}" ${k === 0 ? 'checked' : ''} style="width:auto">
      <b>${esc(v.plate)}</b> <span class="chip">${esc(KL[v.kind] || v.kind)}</span> ${esc(v.name)}${v.owner ? ' · 👤 ' + esc(v.owner) : ''} <span class="small muted">${v.history} ${tr('records')}${v.active ? '' : ' · ' + tr('inactive')}</span></label>`).join('')}
      <button class="sm primary" data-join="${i}">${tr('Join into the chosen one')}</button></div>`).join('')}</div>`;
  $$('[data-join]', host).forEach((b) => b.onclick = () => {
    const g = groups[+b.dataset.join]; const keep = $(`input[name="keep${b.dataset.join}"]:checked`, host).value;
    const k = g.find((v) => v.id === keep);
    modal(tr('Join duplicates'), `<p>${tr('Keep')} <b>${esc(k.plate)}</b> (${esc(k.name)}). ${g.length - 1} ${tr('copy/copies will be removed and everything on them moves to it.')}</p><div class="form"><label>${tr('Type MERGE to confirm')}<input name="confirm" autocomplete="off"></label></div>`,
      [{ label: tr('Cancel') }, { label: tr('Join'), cls: 'primary', onClick: async (m, close) => {
        await api('/api/care/vehicles/merge', { method: 'POST', body: { keepId: keep, removeIds: g.filter((v) => v.id !== keep).map((v) => v.id), confirm: readForm(m).confirm } });
        close(); toast(tr('Joined'), 'ok'); route();
      } }]);
  });
}
function deleteVehicle(id, plate, done) {
  modal(tr('Delete vehicle'), `<p>${tr('Delete')} <b>${esc(plate)}</b>? ${tr('A vehicle with trips, bills or other history is made inactive instead, so its history stays.')}</p><div class="form"><label>${tr('Type DELETE to confirm')}<input name="confirm" autocomplete="off"></label></div>`,
    [{ label: tr('Cancel') }, { label: tr('Delete'), cls: 'danger', onClick: async (m, close) => {
      const r = await api(`/api/care/vehicles/${id}/delete`, { method: 'POST', body: { confirm: readForm(m).confirm } });
      close(); toast(r.deleted ? tr('Deleted') : r.message, r.deleted ? 'ok' : 'info'); done ? done() : route();
    } }]);
}


/** v0.17.56: sends an upload that Tarahum AI reads in the background, then asks every 3 seconds until the answer is ready.
 *  (Cloudflare stops waiting after 100 seconds - error 524 - so long reads no longer keep the request open.) */
async function careJob(url, fd, note) {
  const { jobId } = await api(url + (url.includes('?') ? '&' : '?') + 'async=1', { method: 'POST', form: fd });
  const t0 = Date.now();
  for (;;) {
    await new Promise((res) => setTimeout(res, 3000));
    let j;
    try { j = await api(`/api/care/bills/jobs/${jobId}`); } catch (e) { if (/no longer known/.test(e.message)) throw e; continue; }   // a short network hiccup: ask again
    if (j.done) {
      if (j.status >= 400) throw new Error((j.result && j.result.message) || `${tr('Something went wrong')} (${j.status})`);
      return j.result;
    }
    const sec = Math.round((Date.now() - t0) / 1000);
    const live = note && note.querySelector && note.querySelector('[data-job-sec]');
    if (live) live.textContent = ` · ${sec} s`;
    else if (note && note.querySelector && note.querySelector('.notice')) note.querySelector('.notice').insertAdjacentHTML('beforeend', `<span class="muted" data-job-sec> · ${sec} s</span>`);
    if (Date.now() - t0 > 20 * 60000) throw new Error(tr('Tarahum AI is taking too long. Try again, or upload fewer pages at a time.'));
  }
}
