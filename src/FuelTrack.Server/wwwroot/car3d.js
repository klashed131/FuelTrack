// v0.16.5 (agreed with Faraz Moula, 25 Dec 2026): the vehicle in 3D for inspections - made by the system for each vehicle
// from its body type, real size (length, width, height, wheelbase of that make and model, looked up by Tarahum AI) and its
// colour. Spin it 360°, zoom, tap to mark damage; damage Tarahum AI finds on the photos is placed on the right body part.
// Works with a finger (phone, iPad) or a mouse. (c) 2026 Faraz Moula. All rights reserved.
const CAR3D = { loaded: null };
function loadScriptOnce(src) {
  return new Promise((ok, no) => { if ($(`script[src="${src}"]`)) return ok(); const s = document.createElement('script'); s.src = src; s.onload = ok; s.onerror = () => no(new Error('Could not load ' + src)); document.head.appendChild(s); });
}
async function loadThree() {
  if (!CAR3D.loaded) CAR3D.loaded = (async () => { await loadScriptOnce('lib/three.min.js?v=128'); await Promise.all(['lib/OrbitControls.js?v=128', 'lib/GLTFLoader.js?v=128', 'lib/RoomEnvironment.js?v=128'].map(loadScriptOnce)); })();
  return CAR3D.loaded;
}
const SEV_COL = { minor: 0xf59e0b, medium: 0xea580c, major: 0xdc2626 };
const ZONE_LABEL = {
  'front-bumper': 'Front bumper', bonnet: 'Bonnet', windshield: 'Windscreen', roof: 'Roof', 'rear-bumper': 'Rear bumper', rear: 'Rear / tailgate', 'rear-window': 'Rear window',
  'left-front-door': 'Left front door', 'left-rear-door': 'Left rear door', 'left-front-fender': 'Left front wing', 'left-rear-side': 'Left rear side', 'left-mirror': 'Left mirror', 'left-sill': 'Left sill',
  'right-front-door': 'Right front door', 'right-rear-door': 'Right rear door', 'right-front-fender': 'Right front wing', 'right-rear-side': 'Right rear side', 'right-mirror': 'Right mirror', 'right-sill': 'Right sill',
  'left-headlight': 'Left headlight', 'right-headlight': 'Right headlight', 'left-taillight': 'Left tail light', 'right-taillight': 'Right tail light',
  'front-left-wheel': 'Front left wheel', 'front-right-wheel': 'Front right wheel', 'rear-left-wheel': 'Rear left wheel', 'rear-right-wheel': 'Rear right wheel',
  cargo: 'Cargo / bed', interior: 'Inside', ac: 'AC', other: 'Other',
};

/** Builds the vehicle: x = length (front is +x), y = up, z = width (the driver's left is -z). Returns {group, anchors, size}. */
function buildVehicle(sh) {
  const T = THREE;
  const L = sh.lengthM || 5.2, W = sh.widthM || 1.8, H = sh.heightM || 1.8, WB = Math.min(sh.wheelbaseM || 3, L * 0.75);
  const body = (sh.body || 'pickup').toLowerCase();
  const g = H * 0.17;                                     // ground clearance (bottom of the body)
  const wr = Math.max(0.3, Math.min(0.55, H * 0.19));     // wheel radius
  const fAx = (L + WB) / 2, rAx = (L - WB) / 2;          // front and rear axle positions
  const col = new T.Color(sh.colorHex || '#ffffff');
  const paint = new T.MeshStandardMaterial({ color: col, metalness: 0.35, roughness: 0.45 });
  const glass = new T.MeshStandardMaterial({ color: 0x1e293b, metalness: 0.6, roughness: 0.15, transparent: true, opacity: 0.92 });
  const black = new T.MeshStandardMaterial({ color: 0x1f2937, roughness: 0.8 });
  const chrome = new T.MeshStandardMaterial({ color: 0xcbd5e1, metalness: 0.9, roughness: 0.25 });
  const lightF = new T.MeshStandardMaterial({ color: 0xf8fafc, emissive: 0x94a3b8, emissiveIntensity: 0.3 });
  const lightR = new T.MeshStandardMaterial({ color: 0xdc2626, emissive: 0x7f1d1d, emissiveIntensity: 0.4 });
  const group = new T.Group();
  const meshes = [];
  const extrude = (pts, depth, mat, z0) => {
    const s = new T.Shape(); pts.forEach(([x, y], i) => (i ? s.lineTo(x, y) : s.moveTo(x, y)));
    const geo = new T.ExtrudeGeometry(s, { depth, bevelEnabled: true, bevelThickness: 0.03, bevelSize: 0.03, bevelSegments: 2 });
    const m = new T.Mesh(geo, mat); m.position.z = z0; group.add(m); meshes.push(m); return m;
  };
  const box = (sx, sy, sz, x, y, z, mat) => { const m = new T.Mesh(new T.BoxGeometry(sx, sy, sz), mat); m.position.set(x, y, z); group.add(m); meshes.push(m); return m; };
  // side profile of the body (front at +x), by body type
  let prof, greenhouse, windFront, windRear, cargo = null, hoodY;
  if (body === 'pickup') {
    const cab = (sh.cab === 'single' ? 0.3 : 0.44) * L, bedEnd = L - cab - 0.05, bedTop = g + (H - g) * 0.5;
    hoodY = g + (H - g) * 0.52;
    const hood = 0.2 * L, wsx = L - hood, roofF = wsx - 0.1 * L, cabRear = L - cab;
    prof = [[cabRear, g], [L, g], [L, hoodY], [wsx, hoodY + 0.05], [roofF, H], [cabRear + 0.05, H], [cabRear, H - 0.1], [cabRear, g]];
    greenhouse = [[wsx - 0.04, hoodY + 0.12], [roofF + 0.03, H - 0.07], [cabRear + 0.1, H - 0.07], [cabRear + 0.08, hoodY + 0.12]];
    windFront = [[wsx, hoodY + 0.05], [roofF, H]]; windRear = null;
    extrude(prof, W, paint, -W / 2);
    // the open bed: floor, two sides and the tailgate
    box(bedEnd, 0.06, W - 0.04, bedEnd / 2, g + 0.12, 0, black);
    box(bedEnd, bedTop - g, 0.06, bedEnd / 2, (bedTop + g) / 2, W / 2 - 0.03, paint);
    box(bedEnd, bedTop - g, 0.06, bedEnd / 2, (bedTop + g) / 2, -W / 2 + 0.03, paint);
    box(0.06, bedTop - g, W, 0.03, (bedTop + g) / 2, 0, paint);
    box(0.06, bedTop - g, W, bedEnd, (bedTop + g) / 2, 0, paint);
    cargo = [bedEnd / 2, bedTop - 0.1, 0];
  } else if (body === 'truck') {
    const cab = 0.26 * L, cabRear = L - cab;
    hoodY = H * 0.55;
    prof = [[cabRear, g], [L, g], [L, H * 0.78], [L - 0.15, H * 0.98], [cabRear, H * 0.98], [cabRear, g]];
    greenhouse = [[L - 0.12, H * 0.62], [L - 0.2, H * 0.92], [cabRear + 0.25, H * 0.92], [cabRear + 0.25, H * 0.62]];
    windFront = [[L, H * 0.62], [L - 0.12, H * 0.92]]; windRear = null;
    extrude(prof, W, paint, -W / 2);
    const boxLen = cabRear - 0.15;
    box(boxLen, H - g - 0.1, W + 0.1, boxLen / 2, (H + g + 0.1) / 2, 0, new T.MeshStandardMaterial({ color: 0xf1f5f9, roughness: 0.6 }));
    cargo = [boxLen / 2, H * 0.6, 0];
  } else {
    const P = {
      sedan: { hood: 0.28, ws: 0.14, roofEnd: 0.3, deck: 0.1, deckY: 0.62, hoodY: 0.55 },
      hatchback: { hood: 0.25, ws: 0.15, roofEnd: 0.08, deck: 0.0, deckY: 0.6, hoodY: 0.55 },
      suv: { hood: 0.22, ws: 0.1, roofEnd: 0.03, deck: 0.0, deckY: 0.62, hoodY: 0.58 },
      van: { hood: 0.1, ws: 0.12, roofEnd: 0.0, deck: 0.0, deckY: 0.7, hoodY: 0.5 },
      minibus: { hood: 0.08, ws: 0.1, roofEnd: 0.0, deck: 0.0, deckY: 0.7, hoodY: 0.48 },
    }[body] || { hood: 0.22, ws: 0.1, roofEnd: 0.03, deck: 0.0, deckY: 0.62, hoodY: 0.58 };
    hoodY = g + (H - g) * P.hoodY;
    const wsx = L - P.hood * L, roofF = wsx - P.ws * L, roofR = P.roofEnd * L + (P.deck * L), deckY = g + (H - g) * P.deckY;
    prof = [[0, g], [L, g], [L, hoodY - 0.05], [L - 0.05, hoodY], [wsx, hoodY + 0.03], [roofF, H], [Math.max(roofR, 0.05), H],
      ...(P.deck > 0 ? [[P.deck * L, deckY], [0, deckY - 0.03]] : [[0.02, H - 0.08], [0, deckY]])];
    greenhouse = [[wsx - 0.06, hoodY + 0.12], [roofF + 0.03, H - 0.07], [Math.max(roofR, 0.05) + 0.06, H - 0.07], [Math.max(P.deck * L, 0.02) + 0.08, Math.max(deckY, hoodY) + 0.1]];
    windFront = [[wsx, hoodY + 0.03], [roofF, H]];
    windRear = P.deck > 0 ? [[roofR, H], [P.deck * L, deckY]] : [[0.02, H - 0.08], [0, deckY + 0.1]];
    extrude(prof, W, paint, -W / 2);
    if (body === 'van' || body === 'minibus') cargo = [L * 0.35, H * 0.55, 0];
  }
  // glass: side windows (a dark band slightly wider than the body) and the windscreen / rear window
  extrude(greenhouse, W + 0.04, glass, -W / 2 - 0.02);
  const slope = (a, b, mat) => { const [x1, y1] = a, [x2, y2] = b; const len = Math.hypot(x2 - x1, y2 - y1); const m = new T.Mesh(new T.BoxGeometry(len, 0.02, W - 0.22), mat); m.position.set((x1 + x2) / 2 + 0.03 * Math.sign(x1 - x2 || 1), (y1 + y2) / 2, 0); m.rotation.z = Math.atan2(y2 - y1, x2 - x1); group.add(m); meshes.push(m); };
  if (windFront) slope(windFront[0], windFront[1], glass);
  if (windRear) slope(windRear[0], windRear[1], glass);
  // bumpers, lights, grille, mirrors, door lines and wheels
  box(0.12, 0.18 * H, W + 0.04, L + 0.02, g + 0.09 * H, 0, black);
  box(0.12, 0.18 * H, W + 0.04, -0.02, g + 0.09 * H, 0, black);
  box(0.04, 0.1 * H, 0.5 * W, L + 0.035, hoodY - 0.12, 0, chrome);
  [-1, 1].forEach((s) => {
    box(0.06, 0.08 * H, 0.22 * W, L + 0.02, hoodY - 0.06, s * (W / 2 - 0.16 * W), lightF);
    box(0.06, 0.1 * H, 0.14 * W, body === 'pickup' || body === 'truck' ? 0.0 : -0.01, g + 0.32 * H, s * (W / 2 - 0.1 * W), lightR);
    const mx = windFront ? windFront[0][0] - 0.05 : L * 0.7;
    box(0.12, 0.1, 0.16, mx, hoodY + 0.12, s * (W / 2 + 0.1), black);
    // door lines (thin dark strips)
    const d1 = fAx - 0.45 * WB * 0.6, d2 = rAx + 0.5;
    if (body !== 'truck') { box(0.015, (hoodY - g) * 0.95, 0.01, d1, (hoodY + g) / 2, s * (W / 2 + 0.035), black); if (body !== 'pickup' || sh.cab !== 'single') box(0.015, (hoodY - g) * 0.95, 0.01, (d1 + d2) / 2 + 0.2, (hoodY + g) / 2, s * (W / 2 + 0.035), black); }
  });
  const tyre = new T.MeshStandardMaterial({ color: 0x111827, roughness: 0.9 }), rim = new T.MeshStandardMaterial({ color: 0x9ca3af, metalness: 0.8, roughness: 0.3 });
  [[fAx, -1], [fAx, 1], [rAx, -1], [rAx, 1]].forEach(([x, s]) => {
    const t = new T.Mesh(new T.CylinderGeometry(wr, wr, 0.26, 28), tyre); t.rotation.x = Math.PI / 2; t.position.set(x, wr, s * (W / 2 - 0.1)); group.add(t); meshes.push(t);
    const r = new T.Mesh(new T.CylinderGeometry(wr * 0.6, wr * 0.6, 0.27, 20), rim); r.rotation.x = Math.PI / 2; r.position.set(x, wr, s * (W / 2 - 0.09)); group.add(r);
  });
  // where each body part is (for the marks Tarahum AI finds on photos)
  const z = W / 2 + 0.04, mid = (hoodY + g) / 2;
  const A = {
    'front-bumper': [L + 0.1, g + 0.09 * H, 0], bonnet: [L - 0.1 * L, hoodY + 0.05, 0], windshield: windFront ? [(windFront[0][0] + windFront[1][0]) / 2 + 0.05, (windFront[0][1] + windFront[1][1]) / 2, 0] : [L - 0.1, H * 0.75, 0],
    roof: [body === 'pickup' ? L * 0.7 : L * 0.5, H + 0.03, 0], 'rear-bumper': [-0.1, g + 0.09 * H, 0], rear: [-0.04, H * 0.5, 0], 'rear-window': windRear ? [(windRear[0][0] + windRear[1][0]) / 2 - 0.05, (windRear[0][1] + windRear[1][1]) / 2, 0] : [body === 'pickup' ? L * 0.52 : 0.02, H * 0.8, 0],
    'left-front-door': [fAx - 0.25 * WB - 0.3, mid, -z], 'left-rear-door': [rAx + 0.35 * WB, mid, -z], 'left-front-fender': [fAx, hoodY - 0.08, -z], 'left-rear-side': [rAx, mid + 0.1, -z],
    'left-mirror': [(windFront ? windFront[0][0] - 0.05 : L * 0.7), hoodY + 0.12, -(W / 2 + 0.18)], 'left-sill': [L / 2, g + 0.04, -z],
    'left-headlight': [L + 0.06, hoodY - 0.06, -(W / 2 - 0.16 * W)], 'left-taillight': [-0.04, g + 0.32 * H, -(W / 2 - 0.1 * W)],
    'front-left-wheel': [fAx, wr, -(W / 2 + 0.05)], 'rear-left-wheel': [rAx, wr, -(W / 2 + 0.05)],
    cargo: cargo || [L * 0.3, H * 0.6, 0], interior: [L * 0.55, H * 0.6, 0], ac: [L * 0.62, hoodY + 0.15, 0], other: [L * 0.5, H + 0.25, 0],
  };
  Object.keys(A).filter((k) => k.startsWith('left') || k.includes('-left-')).forEach((k) => { const [x, y, zz] = A[k]; A[k.replace('left', 'right')] = [x, y, -zz]; });
  group.position.set(-L / 2, 0, 0);
  return { group, meshes, anchors: A, size: { L, W, H } };
}

/** The 3D viewer: returns {addMark, setMarks, views(), dispose()}. onPick(point, zone) is called when a body part is tapped. */
/** v0.16.6: the real model made by AI from the vehicle's photos (GLB), sized to the vehicle's real length, standing on the floor. */
async function loadRealModel(url) {
  // v0.16.9: the file needs the signed-in user's key (a plain loader can't send it), and Tripo's files may be compressed (Draco / meshopt)
  await Promise.all(['lib/DRACOLoader.js?v=128', 'lib/meshopt_decoder.js?v=128'].map(loadScriptOnce));
  const r = await api(url, { raw: true });
  const buf = await r.arrayBuffer();
  if (buf.byteLength < 1000) throw new Error('The 3D model file is empty');
  const loader = new THREE.GLTFLoader();
  const draco = new THREE.DRACOLoader(); draco.setDecoderPath('lib/draco/'); loader.setDRACOLoader(draco);
  if (window.MeshoptDecoder) loader.setMeshoptDecoder(window.MeshoptDecoder);
  return new Promise((ok, no) => loader.parse(buf, '', (g) => ok(g.scene), (e) => no(new Error('The 3D model file could not be opened: ' + (e?.message || e)))));
}

async function mountCar3D(host, shape, { onPick, onMarkTap, glbUrl } = {}) {
  CAR3D.lastError = null;
  await loadThree();
  if (CAR3D.current) { try { CAR3D.current.dispose(); } catch { } }
  const T = THREE;
  const w = host.clientWidth || 600, h = host.clientHeight || 380;
  const renderer = new T.WebGLRenderer({ antialias: true, preserveDrawingBuffer: true, alpha: true });
  renderer.setPixelRatio(Math.min(2, window.devicePixelRatio || 1)); renderer.setSize(w, h);
  host.innerHTML = ''; host.appendChild(renderer.domElement);
  const scene = new T.Scene();
  scene.add(new T.HemisphereLight(0xffffff, 0x64748b, 0.9));
  const sun = new T.DirectionalLight(0xffffff, 0.8); sun.position.set(5, 8, 6); scene.add(sun);
  const back = new T.DirectionalLight(0xffffff, 0.4); back.position.set(-6, 4, -5); scene.add(back);
  renderer.outputEncoding = T.sRGBEncoding; renderer.toneMapping = T.ACESFilmicToneMapping; renderer.toneMappingExposure = 0.85;
  scene.children.forEach((l) => { if (l.isLight) l.intensity *= 0.45; });
  try { const pm = new T.PMREMGenerator(renderer); scene.environment = pm.fromScene(new T.RoomEnvironment(), 0.04).texture; } catch { }
  const v = buildVehicle(shape);
  let real = null;
  if (glbUrl) {
    try {
      real = await loadRealModel(glbUrl);
      const b0 = new T.Box3().setFromObject(real), sz = b0.getSize(new T.Vector3());
      // the longest flat side is the length; Tripo sends it facing +x, but turn it if it came the other way round
      if (sz.z > sz.x * 1.15) real.rotation.y = -Math.PI / 2;
      let b = new T.Box3().setFromObject(real); const s1 = b.getSize(new T.Vector3());
      const k = (shape.lengthM || s1.x) / s1.x; real.scale.multiplyScalar(k);
      b = new T.Box3().setFromObject(real); const c = b.getCenter(new T.Vector3());
      real.position.x -= c.x; real.position.z -= c.z; real.position.y -= b.min.y;
      b = new T.Box3().setFromObject(real); const S = b.getSize(new T.Vector3());
      v.size = { L: S.x, W: S.z, H: S.y };
      // the drawn model's body-part positions, stretched to the real model's size
      const kx = S.x / (shape.lengthM || S.x), ky = S.y / (shape.heightM || S.y), kz = S.z / (shape.widthM || S.z);
      for (const k2 of Object.keys(v.anchors)) { const [x, y, z] = v.anchors[k2]; v.anchors[k2] = [(x + v.group.position.x) * kx - v.group.position.x, y * ky, z * kz]; }
      v.meshes.length = 0; real.traverse((o) => { if (o.isMesh) v.meshes.push(o); });
      scene.add(real);
    } catch (e) { real = null; CAR3D.lastError = e.message; console.warn(e); }
  }
  if (!real) scene.add(v.group);
  const floor = new T.Mesh(new T.CircleGeometry(Math.max(v.size.L, 4) * 0.85, 48), new T.MeshStandardMaterial({ color: 0xe2e8f0, roughness: 1 }));
  floor.rotation.x = -Math.PI / 2; floor.position.y = -0.001; scene.add(floor);
  const camera = new T.PerspectiveCamera(40, w / h, 0.1, 100);
  const R = Math.max(v.size.L, 4) * 0.95;
  camera.position.set(R * 0.75, v.size.H * 1.4, R * 0.75);
  const controls = new T.OrbitControls(camera, renderer.domElement);
  controls.target.set(0, v.size.H * 0.45, 0); controls.enablePan = false; controls.enableDamping = true;
  controls.minDistance = 2; controls.maxDistance = R * 2; controls.maxPolarAngle = Math.PI * 0.49; controls.update();
  const markGroup = new T.Group(); scene.add(markGroup);
  // v0.17.0: a numbered label beside each pin (number · damage · body part), placed on the screen each frame
  host.style.position = 'relative';
  const overlay = document.createElement('div'); overlay.className = 'c3d-labels'; host.appendChild(overlay);
  let pins = [];   // {p: Vector3, el, n, sev}
  const toWorld = (p) => new T.Vector3(p[0] + v.group.position.x, p[1], p[2]);
  let marks = [];
  // on the real model, a body-part pin goes onto its surface: a ray from outside towards the part, first point hit
  const snapRay = new T.Raycaster();
  const snap = (p, zone) => {
    if (!real || ['interior', 'ac', 'other'].includes(zone)) return p;
    const dir = zone === 'roof' ? new T.Vector3(0, 1, 0) : p.clone().sub(new T.Vector3(0, v.size.H * 0.45, 0)).setY(0).normalize();
    if (zone === 'roof' || zone === 'cargo') dir.set(0, 1, 0);
    snapRay.set(p.clone().addScaledVector(dir, 6), dir.clone().negate());
    const h = snapRay.intersectObjects(v.meshes, false)[0];
    return h ? h.point.clone().addScaledVector(dir, 0.02) : p;
  };
  const setMarks = (list) => {
    marks = list; markGroup.clear(); overlay.querySelectorAll('.c3d-label').forEach((x) => x.remove()); pins = [];
    const used = {};
    list.forEach((m, i) => {
      let p = m.x != null ? new T.Vector3(m.x, m.y, m.z) : snap(toWorld(v.anchors[m.zone] || v.anchors.other), m.zone);
      if (m.x == null) { const k = m.zone || 'other'; const n = (used[k] = (used[k] || 0) + 1) - 1; p = p.clone().add(new T.Vector3(n * 0.12, n * 0.06, 0)); }
      // v0.17.5: two marks on (almost) the same spot are set a little apart so both pins can be seen and tapped
      for (let k = 0; k < 6 && pins.some((o) => o.p.distanceTo(p) < 0.12); k++) p = p.clone().add(new T.Vector3(0, 0.13, 0));
      const s = new T.Mesh(new T.SphereGeometry(0.075, 18, 14), new T.MeshStandardMaterial({ color: SEV_COL[m.severity] || SEV_COL.minor, emissive: SEV_COL[m.severity] || SEV_COL.minor, emissiveIntensity: m.isNew ? 0.6 : 0.2 }));
      s.position.copy(p); s.userData.mark = i; markGroup.add(s);
      const ring = new T.Mesh(new T.TorusGeometry(0.11, 0.015, 8, 24), new T.MeshBasicMaterial({ color: m.source === 'ai' ? 0x4f46e5 : 0xffffff }));
      ring.position.copy(p); ring.lookAt(camera.position); ring.userData.mark = i; markGroup.add(ring);
      const el = document.createElement('div'); el.className = 'c3d-label sev-' + (m.severity || 'minor') + (m.isNew ? ' new' : '');
      el.innerHTML = `<b>${i + 1}</b><span>${m.label ? m.label.replace(/[<>&]/g, '') : ''}</span>`;
      el.onclick = () => onMarkTap && onMarkTap(i);
      overlay.appendChild(el); pins.push({ p: p.clone(), el, n: i + 1, sev: m.severity });
    });
  };
  // tap (not drag) = pick a body part or a mark
  const ray = new T.Raycaster(), ndc = new T.Vector2();
  let down = null;
  renderer.domElement.addEventListener('pointerdown', (e) => { down = [e.clientX, e.clientY]; });
  renderer.domElement.addEventListener('pointerup', (e) => {
    if (!down || Math.hypot(e.clientX - down[0], e.clientY - down[1]) > 6) return; down = null;
    const b = renderer.domElement.getBoundingClientRect();
    ndc.set(((e.clientX - b.left) / b.width) * 2 - 1, -((e.clientY - b.top) / b.height) * 2 + 1);
    ray.setFromCamera(ndc, camera);
    // v0.17.7: a pin on the far side (behind the body) can't be tapped through the vehicle: the body in front wins
    const hit = ray.intersectObjects(v.meshes, false)[0];
    const hm = ray.intersectObjects(markGroup.children, false)[0];
    if (hm && onMarkTap && (!hit || hm.distance <= hit.distance + 0.12)) return onMarkTap(hm.object.userData.mark);
    if (!hit || !onPick) return;
    // the nearest body part to the tapped point
    let best = 'other', bd = 1e9;
    for (const [k, a] of Object.entries(v.anchors)) { if (['other', 'interior', 'ac', 'cargo'].includes(k) && k !== 'cargo') continue; const d = toWorld(a).distanceTo(hit.point); if (d < bd) { bd = d; best = k; } }
    onPick({ x: +hit.point.x.toFixed(3), y: +hit.point.y.toFixed(3), z: +hit.point.z.toFixed(3) }, best);
  });
  let alive = true;
  const tmp = new T.Vector3(), mid = new T.Vector3(0, 0, 0);
  // v0.17.5: labels never sit on top of each other: each is placed beside its pin, and pushed down (with a thin line back to
  // its pin) when another label is already there; labels on the far side fade
  const leaders = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  leaders.setAttribute('class', 'c3d-leaders'); overlay.appendChild(leaders);
  // a pin hidden behind the body (checked a few times a second) is faded, so only the marks you can see stand out
  const occRay = new T.Raycaster(); let occTick = 0;
  const checkHidden = () => {
    for (const q of pins) {
      const dir = q.p.clone().sub(camera.position); const d = dir.length(); occRay.set(camera.position, dir.normalize());
      const h = occRay.intersectObjects(v.meshes, false)[0];
      q.hidden = !!h && h.distance < d - 0.08;
    }
  };
  const placeLabels = () => {
    if (occTick++ % 8 === 0) checkHidden();
    const w0 = renderer.domElement.clientWidth, h0 = renderer.domElement.clientHeight;
    const toCam = camera.position.clone().sub(controls.target).normalize();
    const flat = new T.Vector3(toCam.x, 0, toCam.z).normalize();
    const items = pins.map((q) => {
      tmp.copy(q.p).project(camera);
      mid.set(q.p.x, 0, q.p.z);
      const facing = mid.lengthSq() < 0.01 ? 1 : mid.normalize().dot(flat);
      return { q, x: (tmp.x + 1) / 2 * w0, y: (1 - tmp.y) / 2 * h0, facing: q.hidden ? -1 : facing, w: q.el.offsetWidth || 120, h: q.el.offsetHeight || 22 };
    }).sort((a, b) => (a.facing < -0.25) - (b.facing < -0.25) || a.y - b.y || a.x - b.x);
    const placed = [];
    let lines = '';
    for (const it of items) {
      let lx = it.x + 12, ly = it.y - it.h / 2;
      if (lx + it.w > w0 - 4) lx = it.x - 12 - it.w;   // no room on the right: put it on the left
      for (let guard = 0; guard < 30 && placed.some((r) => lx < r.x + r.w + 4 && lx + it.w + 4 > r.x && ly < r.y + r.h + 3 && ly + it.h + 3 > r.y); guard++) ly += it.h + 4;
      placed.push({ x: lx, y: ly, w: it.w, h: it.h });
      it.q.el.style.transform = `translate(${lx}px, ${ly}px)`;
      const far = it.facing < -0.25;
      it.q.el.style.opacity = far ? '0.25' : '1';
      it.q.el.style.pointerEvents = far ? 'none' : 'auto';
      it.q.el.classList.toggle('far', far);   // on the far side only the number shows, so it doesn't cover the side you are working on   // v0.17.7: a faded label never catches the tap meant for the body
      if (Math.abs(ly + it.h / 2 - it.y) > 4) lines += `<line x1="${it.x}" y1="${it.y}" x2="${lx < it.x ? lx + it.w : lx}" y2="${ly + it.h / 2}" opacity="${it.facing < -0.25 ? 0.25 : 1}"/>`;
    }
    leaders.innerHTML = lines;
  };
  const loop = () => { if (!alive) return; controls.update(); markGroup.children.forEach((c) => { if (c.geometry.type === 'TorusGeometry') c.lookAt(camera.position); }); renderer.render(scene, camera); placeLabels(); requestAnimationFrame(loop); };
  loop();
  const ro = new ResizeObserver(() => { const ww = host.clientWidth, hh = host.clientHeight; if (!ww || !hh) return; renderer.setSize(ww, hh); camera.aspect = ww / hh; camera.updateProjectionMatrix(); });
  ro.observe(host);
  /** Pictures of the model from four sides, for the report. */
  // v0.17.12: pictures for the report: large (1400 × 900) and framed so the vehicle fills the picture, with the mark numbers
  const views = () => {
    const keep = camera.position.clone(), keepT = controls.target.clone(); const out = [];
    const oldW = renderer.domElement.clientWidth, oldH = renderer.domElement.clientHeight, oldPR = renderer.getPixelRatio();
    const W0 = 1400, H0 = 900;
    renderer.setPixelRatio(1); renderer.setSize(W0, H0, false); camera.aspect = W0 / H0; camera.updateProjectionMatrix();
    const tanV = Math.tan((camera.fov / 2) * Math.PI / 180), tanH = tanV * camera.aspect;
    const { L, W, H } = v.size;
    const target = new T.Vector3(0, H * 0.48, 0); controls.target.copy(target);
    const dSide = Math.max((L / 2 * 1.08) / tanH, (H / 2 * 1.2) / tanV) + W / 2;
    const dEnd = Math.max((W / 2 * 1.15) / tanH, (H / 2 * 1.2) / tanV) + L / 2;
    const y = H * 0.62;
    for (const [name, p] of [['front', [dEnd, y, 0]], ['back', [-dEnd, y, 0]], ['left', [0, y, -dSide]], ['right', [0, y, dSide]]]) {
      camera.position.set(...p); camera.lookAt(target); markGroup.children.forEach((c) => { if (c.geometry.type === 'TorusGeometry') c.lookAt(camera.position); });
      checkHidden();
      renderer.render(scene, camera);
      const src = renderer.domElement, cv = document.createElement('canvas'); cv.width = W0; cv.height = H0;
      const g2 = cv.getContext('2d'); g2.drawImage(src, 0, 0, W0, H0);
      const k = W0 / 700;
      for (const q of pins) {
        if (q.hidden) continue;   // behind the body from this side
        tmp.copy(q.p).project(camera);
        const x = (tmp.x + 1) / 2 * W0, yy = (1 - tmp.y) / 2 * H0, r = 13 * k;
        g2.beginPath(); g2.arc(x + 16 * k, yy - 16 * k, r, 0, Math.PI * 2); g2.fillStyle = q.sev === 'major' ? '#dc2626' : q.sev === 'medium' ? '#ea580c' : '#f59e0b'; g2.fill();
        g2.lineWidth = 2 * k; g2.strokeStyle = '#fff'; g2.stroke();
        g2.fillStyle = '#fff'; g2.font = `bold ${15 * k}px sans-serif`; g2.textAlign = 'center'; g2.textBaseline = 'middle'; g2.fillText(String(q.n), x + 16 * k, yy - 15 * k);
      }
      out.push({ name, png: cv.toDataURL('image/png') });
    }
    renderer.setPixelRatio(oldPR); renderer.setSize(oldW, oldH); camera.aspect = oldW / oldH; camera.updateProjectionMatrix();
    camera.position.copy(keep); controls.target.copy(keepT); controls.update(); checkHidden();
    return out;
  };
  const home = new T.Vector3(0, v.size.H * 0.45, 0);
  // v0.17.5: smooth camera moves (to a side, or to a mark)
  let anim = null;
  const fly = (toPos, toTarget, ms = 650) => {
    const p0 = camera.position.clone(), t0 = controls.target.clone(), st = performance.now();
    const reduce = document.documentElement.hasAttribute('data-reduce-motion') || matchMedia('(prefers-reduced-motion: reduce)').matches;
    cancelAnimationFrame(anim);
    const step = (now) => {
      const k = reduce ? 1 : Math.min(1, (now - st) / ms), e = k < .5 ? 2 * k * k : 1 - Math.pow(-2 * k + 2, 2) / 2;
      camera.position.lerpVectors(p0, toPos, e); controls.target.lerpVectors(t0, toTarget, e); controls.update();
      if (k < 1) anim = requestAnimationFrame(step);
    };
    anim = requestAnimationFrame(step);
  };
  const turn = (side) => { const d = R * 1.1, y = v.size.H * 0.9; const p = { front: [d, y, 0], back: [-d, y, 0], left: [0, y, -d], right: [0, y, d] }[side]; if (p) fly(new T.Vector3(...p), home); };
  /** Turns the vehicle to face a mark and zooms in on it. */
  const focus = (i) => {
    const q = pins[i]; if (!q) return;
    const out = q.p.clone().sub(home); out.y *= 0.35;
    if (out.lengthSq() < 0.0001) out.set(1, 0.3, 0);
    out.normalize();
    const dist = Math.max(1.4, Math.max(v.size.L, 4) * 0.38);
    fly(q.p.clone().addScaledVector(out, dist).add(new T.Vector3(0, 0.35, 0)), q.p.clone());
    highlight(i);
    const s3 = markGroup.children.find((c) => c.userData.mark === i && c.geometry.type === 'SphereGeometry');
    if (s3) { const t1 = performance.now(); const pulse = (now) => { const k = (now - t1) / 900; s3.scale.setScalar(1 + 0.6 * Math.sin(Math.min(1, k) * Math.PI * 3) * (1 - Math.min(1, k))); if (k < 1) requestAnimationFrame(pulse); else s3.scale.setScalar(1); }; requestAnimationFrame(pulse); }
  };
  function highlight(i) { pins.forEach((q, k) => q.el.classList.toggle('hl', k === i)); }
  const api3 = { setMarks, views, turn, highlight, focus, real: !!real, dispose: () => { alive = false; ro.disconnect(); renderer.dispose(); } };
  CAR3D.current = api3;
  return api3;
}
