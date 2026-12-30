// v0.17.26 (agreed with Faraz Moula, 28 Dec 2026), v0.17.55: a mic on boxes for longer writing - speak any language; Tarahum AI writes it in English or
// Arabic, whichever language the screen is set to. Added to text boxes by itself as pages open. (c) 2026 Faraz Moula. All rights reserved.
'use strict';
(() => {
  const MIC = '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5 11a7 7 0 0014 0M12 18v3"/></svg>';
  const STOP = '<svg viewBox="0 0 24 24" width="14" height="14"><rect x="6" y="6" width="12" height="12" rx="2" fill="currentColor"/></svg>';
  const SKIP = 'input[type=password],input[type=number],input[type=date],input[type=time],input[type=email],input[type=tel],input[type=file],input[type=checkbox],input[type=radio],input[type=range],input[type=color],input[type=hidden],input[type=search]';
  let rec = null, chunks = [], busyBtn = null, stream = null;

  function want(el) {
    if (el.dataset.mic === 'no' || el.dataset.micDone || el.readOnly || el.disabled || el.hidden || el.type === 'hidden') return false;
    if (el.matches(SKIP) || el.hasAttribute('list')) return false;   // pick-lists (department, job) have no mic
    if (el.closest('.tai-in, .tai-panel, .lv, #login, .login, [data-nomic]')) return false;
    // v0.17.55 (asked 30 Dec 2026): the mic only where people write longer text - comments, notes, reasons, suggestions,
    // descriptions - not on short boxes (make, model, emirate, insurer, policy number, colour…)
    if (el.dataset.mic === 'yes') return true;
    if (el.tagName === 'TEXTAREA') return true;
    return /note|comment|reason|remark|suggest|descr|message|feedback|explain|story|summary|instruction|question|prompt|details/i.test(el.name || el.id || '');
  }

  function add(el) {
    if (!want(el)) return;
    el.dataset.micDone = '1';
    const cs = getComputedStyle(el);
    const wrap = document.createElement('div');
    wrap.className = 'mic-wrap' + (el.tagName === 'TEXTAREA' ? ' ta' : '');
    wrap.style.display = cs.display === 'inline' || cs.display === 'inline-block' ? (el.style.width || cs.width === 'auto' ? 'inline-block' : 'block') : 'block';
    el.parentNode.insertBefore(wrap, el); wrap.appendChild(el);
    const b = document.createElement('button');
    b.type = 'button'; b.className = 'mic-btn'; b.innerHTML = MIC; b.title = typeof tr === 'function' ? tr('Speak – it is written for you') : 'Speak';
    b.tabIndex = -1;
    b.onclick = (e) => { e.preventDefault(); e.stopPropagation(); toggle(b, el); };
    wrap.appendChild(b);
  }

  async function toggle(btn, el) {
    if (rec && busyBtn === btn) { rec.stop(); return; }
    if (rec) { try { rec.stop(); } catch { } }
    try { stream = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true } }); }
    catch { note(btn, typeof tr === 'function' ? tr('Allow the microphone to speak into the box.') : 'Allow the microphone.'); return; }
    const type = ['audio/webm;codecs=opus', 'audio/mp4', 'audio/webm', 'audio/ogg'].find((t) => window.MediaRecorder && MediaRecorder.isTypeSupported(t)) || '';
    rec = new MediaRecorder(stream, type ? { mimeType: type } : undefined); chunks = []; busyBtn = btn;
    rec.ondataavailable = (e) => e.data.size && chunks.push(e.data);
    rec.onstop = async () => {
      stream.getTracks().forEach((t) => t.stop());
      const blob = new Blob(chunks, { type: rec.mimeType || type || 'audio/webm' });
      rec = null; busyBtn = null;
      btn.classList.remove('rec'); btn.classList.add('wait'); btn.innerHTML = '<span class="spin"></span>';
      try {
        const b64 = await new Promise((ok, no) => { const r = new FileReader(); r.onload = () => ok(String(r.result).split(',')[1]); r.onerror = no; r.readAsDataURL(blob); });
        const res = await api('/api/assistant/dictate', { method: 'POST', body: { audio: b64, mime: blob.type, lang: typeof LANG === 'string' ? LANG : 'en' } });
        insert(el, res.text || '');
      } catch (e) { note(btn, e.message); }
      btn.classList.remove('wait'); btn.innerHTML = MIC;
    };
    rec.start(250);
    btn.classList.add('rec'); btn.innerHTML = STOP;
    setTimeout(() => { if (rec && busyBtn === btn) rec.stop(); }, 120000);   // at most 2 minutes
  }

  function insert(el, text) {
    if (!text) return;
    const v = el.value || '';
    const s = el.selectionStart ?? v.length, e = el.selectionEnd ?? v.length;
    const before = v.slice(0, s), after = v.slice(e);
    const sep = before && !/\s$/.test(before) ? ' ' : '';
    el.value = before + sep + text + after;
    el.dir = 'auto';
    el.dispatchEvent(new Event('input', { bubbles: true })); el.dispatchEvent(new Event('change', { bubbles: true }));
    el.focus();
    try { const p = (before + sep + text).length; el.setSelectionRange(p, p); } catch { }
  }
  function note(btn, msg) { if (typeof toast === 'function') toast(msg, 'err'); else alert(msg); }

  function scan(root) { (root.querySelectorAll ? root : document).querySelectorAll('textarea, input').forEach(add); }
  const obs = new MutationObserver((ms) => { for (const m of ms) for (const n of m.addedNodes) if (n.nodeType === 1) { if (n.matches?.('textarea, input')) add(n); else scan(n); } });
  const start = () => { scan(document); obs.observe(document.body, { childList: true, subtree: true }); };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
})();
