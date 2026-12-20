// v0.13.14–16 (20 Dec 2026): live item camera, native for speed.
// • On the iPhone itself (Apple Vision, no internet): the items in view are found and named many times a second, and their
//   frames follow the camera. An item that leaves the view disappears at once, so names never stay behind.
// • Tarahum AI: when an item is held in view for a moment, only that item (cropped) is sent; its brand, condition and value
//   are added to its card a moment later and kept for as long as the item stays in view.
// • Tap an item: a sharp photo is taken and only that item is kept – on iOS 17+ the background is removed (white), on
//   older iPhones the photo is cropped to the item. The round button keeps the whole view. The camera stays open.
// (c) 2026 Faraz Moula. All rights reserved.
import AVFoundation
import CoreImage
import Flutter
import UIKit
import Vision
import CoreML

final class ItemScannerController: UIViewController, AVCaptureVideoDataOutputSampleBufferDelegate, AVCapturePhotoCaptureDelegate {
  var baseUrl = ""
  var token = ""
  var arabic = false
  var onShot: (([String: Any]) -> Void)?
  var completion: ((Int) -> Void)?

  private struct Detail { let title: String; let line: String }
  private struct Found { let box: CGRect; let label: String; let count: Int; let conf: Float }
  private struct Shown { let id: Int; let box: CGRect; let title: String; let line: String; let focus: Bool; let hint: String }
  private final class Track {
    let id: Int
    var box: CGRect            // 0..1 of the upright frame, origin top-left
    var label: String
    var firstSeen: Date
    var lastSeen: Date
    var detail: Detail?
    var asked = false
    var count = 1
    var hits = 1
    init(id: Int, box: CGRect, label: String) { self.id = id; self.box = box; self.label = label; firstSeen = Date(); lastSeen = Date() }
    var name: String { count > 1 ? "\(label) ×\(count)" : label }
  }

  private let session = AVCaptureSession()
  private let output = AVCaptureVideoDataOutput()
  private let photoOut = AVCapturePhotoOutput()
  private var preview: AVCaptureVideoPreviewLayer?
  private let queue = DispatchQueue(label: "ft.items", qos: .userInitiated)
  private let ci = CIContext()

  // touched on `queue`
  private var busy = false
  private var lastRun = Date.distantPast
  private var tracks: [Track] = []
  private var nextId = 1
  private var frameSize = CGSize(width: 1080, height: 1920)
  private var asking = false
  private var lastAsk = Date.distantPast
  private var latestBuffer: CVPixelBuffer?
  private var viewSize: CGSize = .zero
  private var focusId: Int?
  /// v0.13.15: on-device item detector (YOLO-World with Tarahum's item list); nil = Apple's general detection
  private lazy var detector: VNCoreMLModel? = {
    let bundles = [Bundle(for: ItemScannerController.self), Bundle.main]
    for b in bundles {
      if let url = b.url(forResource: "ItemDetector", withExtension: "mlmodelc") {
        let cfg = MLModelConfiguration()
        cfg.computeUnits = .all
        if let m = try? MLModel(contentsOf: url, configuration: cfg), let vm = try? VNCoreMLModel(for: m) { return vm }
      }
    }
    return nil
  }()
  private static let groups: [String: String] = [
    "clothes": "Clothes", "hanging clothes": "Clothes", "folded clothes": "Clothes", "dress": "Clothes", "jacket": "Clothes",
    "shoes": "Shoes", "book": "Books", "plate": "Plates", "cup": "Cups", "bowl": "Bowls", "bottle": "Bottles",
    "toy": "Toys", "stuffed toy": "Toys", "pillow": "Pillows", "box": "Boxes", "cooking pot": "Pots and pans",
    "frying pan": "Pots and pans", "picture frame": "Picture frames", "chair": "Chairs",
  ]

  // main thread
  private var layers: [Int: (frame: CAShapeLayer, card: UIVisualEffectView, stack: UIStackView, title: UILabel, line: UILabel)] = [:]
  private var shown: [(id: Int, box: CGRect, title: String)] = []
  private var shownFrame = CGSize(width: 1080, height: 1920)
  private var shots = 0
  private var pendingShot: (box: CGRect?, title: String?)?
  private let shotLock = NSLock()
  // zoom
  private var device: AVCaptureDevice?
  private var wideFactor: CGFloat = 1      // zoom factor of the main (1×) lens
  private var pinchStart: CGFloat = 1
  private let zoomBar = UIStackView()
  private let torchButton = UIButton(type: .system)
  private var torchOn = false
  private let thumb = UIImageView()
  private let countLabel = UILabel()
  private let hint = UILabel()
  private let badge = UILabel()
  private let scanLine = CAGradientLayer()
  private let cyan = UIColor(red: 0.13, green: 0.83, blue: 0.93, alpha: 1)
  private let violet = UIColor(red: 0.55, green: 0.36, blue: 0.96, alpha: 1)
  private func L(_ en: String, _ ar: String) -> String { arabic ? ar : en }

  override var preferredStatusBarStyle: UIStatusBarStyle { .lightContent }

  override func viewDidLoad() {
    super.viewDidLoad()
    view.backgroundColor = .black
    setupCamera()
    buildScreen()
    view.addGestureRecognizer(UITapGestureRecognizer(target: self, action: #selector(onTap(_:))))
    view.addGestureRecognizer(UIPinchGestureRecognizer(target: self, action: #selector(onPinch(_:))))
  }

  override func viewDidAppear(_ animated: Bool) {
    super.viewDidAppear(animated)
    queue.async { if !self.session.isRunning { self.session.startRunning() } }
  }

  override func viewDidLayoutSubviews() {
    super.viewDidLayoutSubviews()
    preview?.frame = view.bounds
    let size = view.bounds.size
    queue.async { self.viewSize = size }
    scanLine.frame = CGRect(x: 0, y: view.bounds.height * 0.15, width: view.bounds.width, height: 2)
  }

  // MARK: camera

  private func setupCamera() {
    let types: [AVCaptureDevice.DeviceType] = [.builtInDualWideCamera, .builtInWideAngleCamera]
    guard let d = AVCaptureDevice.DiscoverySession(deviceTypes: types, mediaType: .video, position: .back).devices.first,
          let input = try? AVCaptureDeviceInput(device: d) else { return }
    session.beginConfiguration()
    device = d
    if session.canSetSessionPreset(.photo) { session.sessionPreset = .photo }
    if session.canAddInput(input) { session.addInput(input) }
    output.alwaysDiscardsLateVideoFrames = true
    output.videoSettings = [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA]
    output.setSampleBufferDelegate(self, queue: queue)
    if session.canAddOutput(output) { session.addOutput(output) }
    if session.canAddOutput(photoOut) { session.addOutput(photoOut) }
    if #available(iOS 13.0, *) { photoOut.maxPhotoQualityPrioritization = .quality }   // the iPhone's best processing (also in the dark)
    if let c = output.connection(with: .video), c.isVideoOrientationSupported { c.videoOrientation = .portrait }
    if let c = photoOut.connection(with: .video), c.isVideoOrientationSupported { c.videoOrientation = .portrait }
    session.commitConfiguration()
    try? d.lockForConfiguration()
    if d.isFocusModeSupported(.continuousAutoFocus) { d.focusMode = .continuousAutoFocus }
    if d.isExposureModeSupported(.continuousAutoExposure) { d.exposureMode = .continuousAutoExposure }
    // dark rooms: brighter live picture when the iPhone supports it
    if d.isLowLightBoostSupported { d.automaticallyEnablesLowLightBoostWhenAvailable = true }
    // dual-wide camera: factor 1 is the 0.5× lens, the main lens starts at the first switch-over
    wideFactor = (d.virtualDeviceSwitchOverVideoZoomFactors.first?.doubleValue).map { CGFloat($0) } ?? 1
    d.videoZoomFactor = wideFactor   // always opens at 1×
    d.unlockForConfiguration()
    let pv = AVCaptureVideoPreviewLayer(session: session)
    pv.videoGravity = .resizeAspectFill
    pv.frame = view.bounds
    view.layer.addSublayer(pv)
    preview = pv
  }

  // MARK: screen

  private func glass() -> UIVisualEffectView {
    let v = UIVisualEffectView(effect: UIBlurEffect(style: .systemUltraThinMaterialDark))
    v.layer.cornerRadius = 14
    v.clipsToBounds = true
    v.layer.borderWidth = 1
    v.layer.borderColor = cyan.withAlphaComponent(0.55).cgColor
    return v
  }

  private func buildScreen() {
    scanLine.colors = [UIColor.clear.cgColor, cyan.withAlphaComponent(0.9).cgColor, UIColor.clear.cgColor]
    scanLine.startPoint = CGPoint(x: 0, y: 0.5); scanLine.endPoint = CGPoint(x: 1, y: 0.5)
    scanLine.shadowColor = cyan.cgColor; scanLine.shadowRadius = 8; scanLine.shadowOpacity = 0.9; scanLine.shadowOffset = .zero
    view.layer.addSublayer(scanLine)
    let move = CABasicAnimation(keyPath: "position.y")
    move.fromValue = UIScreen.main.bounds.height * 0.15
    move.toValue = UIScreen.main.bounds.height * 0.8
    move.duration = 2.2; move.autoreverses = true; move.repeatCount = .infinity
    scanLine.add(move, forKey: "scan")

    let top = glass()
    top.translatesAutoresizingMaskIntoConstraints = false
    view.addSubview(top)
    badge.text = "●  ✦ Tarahum AI · " + L("Live", "مباشر")
    badge.textColor = .white
    badge.font = .systemFont(ofSize: 16, weight: .heavy)
    let dot = NSMutableAttributedString(string: badge.text ?? "")
    dot.addAttribute(.foregroundColor, value: UIColor(red: 0.2, green: 0.83, blue: 0.6, alpha: 1), range: NSRange(location: 0, length: 1))
    badge.attributedText = dot
    badge.translatesAutoresizingMaskIntoConstraints = false
    top.contentView.addSubview(badge)

    torchButton.translatesAutoresizingMaskIntoConstraints = false
    torchButton.setImage(UIImage(systemName: "flashlight.off.fill"), for: .normal)
    torchButton.tintColor = .white
    torchButton.backgroundColor = UIColor.black.withAlphaComponent(0.45)
    torchButton.layer.cornerRadius = 22
    torchButton.layer.borderWidth = 1
    torchButton.layer.borderColor = cyan.withAlphaComponent(0.55).cgColor
    torchButton.addTarget(self, action: #selector(onTorch), for: .touchUpInside)
    view.addSubview(torchButton)

    let bottom = UIView()
    bottom.translatesAutoresizingMaskIntoConstraints = false
    let grad = CAGradientLayer()
    grad.colors = [UIColor.clear.cgColor, UIColor.black.withAlphaComponent(0.8).cgColor]
    grad.frame = CGRect(x: 0, y: 0, width: UIScreen.main.bounds.width, height: 220)
    bottom.layer.addSublayer(grad)
    view.addSubview(bottom)

    hint.text = L("Tap an item to capture only that item. The round button keeps the whole view.",
                  "اضغط على المادة لالتقاطها وحدها. الزر الدائري يلتقط المشهد كاملاً.")
    hint.textColor = UIColor.white.withAlphaComponent(0.8)
    hint.font = .systemFont(ofSize: 13)
    hint.numberOfLines = 2
    hint.textAlignment = .center
    hint.translatesAutoresizingMaskIntoConstraints = false
    view.addSubview(hint)

    let shutter = UIButton(type: .custom)
    shutter.translatesAutoresizingMaskIntoConstraints = false
    shutter.layer.cornerRadius = 39
    shutter.layer.borderWidth = 4
    shutter.layer.borderColor = UIColor.white.cgColor
    shutter.layer.shadowColor = cyan.cgColor; shutter.layer.shadowRadius = 16; shutter.layer.shadowOpacity = 0.8; shutter.layer.shadowOffset = .zero
    let inner = CAGradientLayer()
    inner.colors = [violet.cgColor, cyan.cgColor]
    inner.startPoint = CGPoint(x: 0, y: 0); inner.endPoint = CGPoint(x: 1, y: 1)
    inner.frame = CGRect(x: 8, y: 8, width: 62, height: 62)
    inner.cornerRadius = 31
    shutter.layer.addSublayer(inner)
    shutter.addTarget(self, action: #selector(onShutter), for: .touchUpInside)
    view.addSubview(shutter)

    let done = UIButton(type: .system)
    done.translatesAutoresizingMaskIntoConstraints = false
    done.setTitle(L("Done", "تم"), for: .normal)
    done.titleLabel?.font = .systemFont(ofSize: 18, weight: .heavy)
    done.setTitleColor(.white, for: .normal)
    done.addTarget(self, action: #selector(onDone), for: .touchUpInside)
    view.addSubview(done)

    thumb.translatesAutoresizingMaskIntoConstraints = false
    thumb.contentMode = .scaleAspectFill
    thumb.clipsToBounds = true
    thumb.layer.cornerRadius = 12
    thumb.layer.borderWidth = 1
    thumb.layer.borderColor = cyan.withAlphaComponent(0.6).cgColor
    thumb.backgroundColor = UIColor.white.withAlphaComponent(0.08)
    view.addSubview(thumb)
    countLabel.translatesAutoresizingMaskIntoConstraints = false
    countLabel.font = .systemFont(ofSize: 13, weight: .heavy)
    countLabel.textColor = .white
    countLabel.textAlignment = .center
    countLabel.backgroundColor = violet
    countLabel.layer.cornerRadius = 11
    countLabel.clipsToBounds = true
    countLabel.isHidden = true
    view.addSubview(countLabel)

    zoomBar.axis = .horizontal
    zoomBar.spacing = 8
    zoomBar.translatesAutoresizingMaskIntoConstraints = false
    var steps: [CGFloat] = wideFactor > 1 ? [0.5, 1, 2, 3] : [1, 2, 3]
    if let d = device { steps = steps.filter { $0 * wideFactor <= d.activeFormat.videoMaxZoomFactor } }
    for z in steps {
      let b = UIButton(type: .system)
      b.setTitle(z == 0.5 ? ".5×" : "\(Int(z))×", for: .normal)
      b.titleLabel?.font = .systemFont(ofSize: 13, weight: .heavy)
      b.setTitleColor(.white, for: .normal)
      b.backgroundColor = UIColor.black.withAlphaComponent(0.45)
      b.layer.cornerRadius = 18
      b.layer.borderWidth = 1
      b.layer.borderColor = cyan.withAlphaComponent(0.5).cgColor
      b.tag = Int(z * 10)
      b.widthAnchor.constraint(equalToConstant: 44).isActive = true
      b.heightAnchor.constraint(equalToConstant: 36).isActive = true
      b.addTarget(self, action: #selector(onZoomButton(_:)), for: .touchUpInside)
      zoomBar.addArrangedSubview(b)
    }
    view.addSubview(zoomBar)
    markZoom(1)

    let g = view.safeAreaLayoutGuide
    NSLayoutConstraint.activate([
      zoomBar.centerXAnchor.constraint(equalTo: view.centerXAnchor),
      zoomBar.bottomAnchor.constraint(equalTo: hint.topAnchor, constant: -12),
      top.topAnchor.constraint(equalTo: g.topAnchor, constant: 8),
      top.leadingAnchor.constraint(equalTo: g.leadingAnchor, constant: 14),
      torchButton.centerYAnchor.constraint(equalTo: top.centerYAnchor),
      torchButton.trailingAnchor.constraint(equalTo: g.trailingAnchor, constant: -14),
      torchButton.widthAnchor.constraint(equalToConstant: 44),
      torchButton.heightAnchor.constraint(equalToConstant: 44),
      badge.topAnchor.constraint(equalTo: top.contentView.topAnchor, constant: 10),
      badge.bottomAnchor.constraint(equalTo: top.contentView.bottomAnchor, constant: -10),
      badge.leadingAnchor.constraint(equalTo: top.contentView.leadingAnchor, constant: 14),
      badge.trailingAnchor.constraint(equalTo: top.contentView.trailingAnchor, constant: -14),
      bottom.leadingAnchor.constraint(equalTo: view.leadingAnchor),
      bottom.trailingAnchor.constraint(equalTo: view.trailingAnchor),
      bottom.bottomAnchor.constraint(equalTo: view.bottomAnchor),
      bottom.heightAnchor.constraint(equalToConstant: 220),
      shutter.centerXAnchor.constraint(equalTo: view.centerXAnchor),
      shutter.bottomAnchor.constraint(equalTo: g.bottomAnchor, constant: -12),
      shutter.widthAnchor.constraint(equalToConstant: 78),
      shutter.heightAnchor.constraint(equalToConstant: 78),
      hint.bottomAnchor.constraint(equalTo: shutter.topAnchor, constant: -14),
      hint.leadingAnchor.constraint(equalTo: g.leadingAnchor, constant: 24),
      hint.trailingAnchor.constraint(equalTo: g.trailingAnchor, constant: -24),
      done.centerYAnchor.constraint(equalTo: shutter.centerYAnchor),
      done.trailingAnchor.constraint(equalTo: g.trailingAnchor, constant: -22),
      thumb.centerYAnchor.constraint(equalTo: shutter.centerYAnchor),
      thumb.leadingAnchor.constraint(equalTo: g.leadingAnchor, constant: 22),
      thumb.widthAnchor.constraint(equalToConstant: 60),
      thumb.heightAnchor.constraint(equalToConstant: 60),
      countLabel.topAnchor.constraint(equalTo: thumb.topAnchor, constant: -8),
      countLabel.trailingAnchor.constraint(equalTo: thumb.trailingAnchor, constant: 8),
      countLabel.heightAnchor.constraint(equalToConstant: 22),
      countLabel.widthAnchor.constraint(greaterThanOrEqualToConstant: 22),
    ])
  }

  // MARK: live detection (on the iPhone)
  // v0.13.16: only what is visible on the screen, only steady and confident items, one full card (the item in the middle,
  // like Google Lens), small name dots for the rest, groups only for items close together, Tarahum AI only for the middle item.

  private static let ignore: Set<String> = ["indoor", "structure", "room", "interior_room", "wall", "floor", "wood_processed", "furniture",
    "material", "textile", "machine", "consumer_electronics", "container", "people", "adult", "ceiling", "office_supplies", "housewares", "tableware",
    // background words in the detector's list: they absorb false guesses and are never shown
    "door", "window", "wall socket", "light switch", "ceiling light", "person", "hand", "clothes hanger"]

  private static func pretty(_ id: String) -> String {
    let s = id.replacingOccurrences(of: "_", with: " ")
    return s.prefix(1).uppercased() + s.dropFirst()
  }

  /// Part of the camera frame (0..1) that is actually on the screen (the preview fills the screen and cuts the sides).
  private func visibleArea(_ frame: CGSize) -> CGRect {
    let W = viewSize.width, H = viewSize.height
    guard W > 0, H > 0, frame.width > 0, frame.height > 0 else { return CGRect(x: 0, y: 0, width: 1, height: 1) }
    let s = max(W / frame.width, H / frame.height)
    let vw = W / (frame.width * s), vh = H / (frame.height * s)
    return CGRect(x: (1 - vw) / 2, y: (1 - vh) / 2, width: vw, height: vh)
  }

  func captureOutput(_ output: AVCaptureOutput, didOutput sampleBuffer: CMSampleBuffer, from connection: AVCaptureConnection) {
    guard let pb = CMSampleBufferGetImageBuffer(sampleBuffer) else { return }
    latestBuffer = pb
    if busy || Date().timeIntervalSince(lastRun) < 0.1 { return }
    busy = true
    lastRun = Date()
    frameSize = CGSize(width: CVPixelBufferGetWidth(pb), height: CVPixelBufferGetHeight(pb))
    defer { busy = false }
    let visible = visibleArea(frameSize)

    let handler = VNImageRequestHandler(cvPixelBuffer: pb, orientation: .up, options: [:])
    var raw: [(box: CGRect, label: String, conf: Float)] = []
    if let model = detector {
      let req = VNCoreMLRequest(model: model)
      req.imageCropAndScaleOption = .scaleFill    // the model takes the same 3:4 shape as the frame: nothing is squashed
      try? handler.perform([req])
      for o in (req.results as? [VNRecognizedObjectObservation] ?? []) {
        guard let top = o.labels.first, top.confidence >= 0.45, !ItemScannerController.ignore.contains(top.identifier) else { continue }
        let b = o.boundingBox
        raw.append((CGRect(x: b.minX, y: 1 - b.maxY, width: b.width, height: b.height), top.identifier, top.confidence))
      }
    } else {
      let sal = VNGenerateObjectnessBasedSaliencyImageRequest()
      try? handler.perform([sal])
      if let r = sal.results?.first as? VNSaliencyImageObservation, let objs = r.salientObjects {
        for o in objs.prefix(2) {
          let b = o.boundingBox
          raw.append((CGRect(x: b.minX, y: 1 - b.maxY, width: b.width, height: b.height), "item", 0.5))
        }
      }
    }

    // only what is on the screen: mostly inside the visible part, clipped to it
    var onScreen: [(box: CGRect, label: String, conf: Float)] = []
    for r in raw {
      let inside = r.box.intersection(visible)
      guard !inside.isNull, inside.width * inside.height >= r.box.width * r.box.height * 0.6, visible.contains(CGPoint(x: r.box.midX, y: r.box.midY)) else { continue }
      onScreen.append((inside, r.label, r.conf))
    }

    // groups (clothes, plates, toys …): only items close to each other are joined and counted
    var found: [Found] = []
    var groups: [String: [CGRect]] = [:]
    for r in onScreen {
      if let g = ItemScannerController.groups[r.label] { groups[g, default: []].append(r.box) }
      else { found.append(Found(box: r.box, label: ItemScannerController.pretty(r.label), count: 1, conf: r.conf)) }
    }
    for (g, boxes) in groups {
      var clusters: [[CGRect]] = []
      for b in boxes {
        let near = b.insetBy(dx: -max(0.04, b.width * 0.5), dy: -max(0.04, b.height * 0.3))
        if let i = clusters.firstIndex(where: { $0.contains { $0.intersects(near) } }) { clusters[i].append(b) } else { clusters.append([b]) }
      }
      for c in clusters {
        let u = c.dropFirst().reduce(c[0]) { $0.union($1) }
        found.append(Found(box: u, label: g, count: c.count, conf: 0.6))
      }
    }
    update(found, buffer: pb, visible: visible)
  }

  private func iou(_ a: CGRect, _ b: CGRect) -> CGFloat {
    let i = a.intersection(b)
    if i.isNull { return 0 }
    let inter = i.width * i.height
    return inter / (a.width * a.height + b.width * b.height - inter)
  }

  /// Each found item continues the track of the same item (same name, overlapping). Tracks are shown only once steady.
  private func update(_ found: [Found], buffer: CVPixelBuffer, visible: CGRect) {
    let now = Date()
    var used = Set<Int>()
    for f in found {
      let candidates = tracks.filter { !used.contains($0.id) && ($0.label == f.label || ($0.detail != nil && iou($0.box, f.box) > 0.55)) }
      if let t = candidates.max(by: { iou($0.box, f.box) < iou($1.box, f.box) }), iou(t.box, f.box) > 0.3 {
        t.box = CGRect(x: t.box.minX * 0.5 + f.box.minX * 0.5, y: t.box.minY * 0.5 + f.box.minY * 0.5,
                       width: t.box.width * 0.5 + f.box.width * 0.5, height: t.box.height * 0.5 + f.box.height * 0.5)
        t.count = f.count
        t.lastSeen = now
        t.hits += 1
        used.insert(t.id)
      } else {
        let t = Track(id: nextId, box: f.box, label: f.label)
        t.count = f.count
        nextId += 1
        tracks.append(t)
        used.insert(t.id)
      }
    }
    tracks.removeAll { now.timeIntervalSince($0.lastSeen) > 0.5 }
    let steady = tracks.filter { $0.hits >= 3 && now.timeIntervalSince($0.firstSeen) > 0.35 }

    // the item in the middle of the screen gets the full card (kept unless another one is clearly more central)
    let centre = CGPoint(x: visible.midX, y: visible.midY)
    func dist(_ t: Track) -> CGFloat { hypot(t.box.midX - centre.x, t.box.midY - centre.y) }
    var focus = steady.first { $0.id == focusId }
    if let best = steady.min(by: { dist($0) < dist($1) }), focus == nil || dist(best) < dist(focus!) - 0.08 { focus = best }
    focusId = focus?.id

    if let f = focus { askDetails(f, buffer) }
    let snapshot: [Shown] = steady.prefix(8).map { t in
      let isFocus = t.id == focus?.id
      let title = t.detail.map { t.count > 1 ? "\($0.title) ×\(t.count)" : $0.title } ?? (isFocus ? L("✦ Scanning…", "✦ جارٍ الفحص…") : t.name)
      return Shown(id: t.id, box: t.box, title: title, line: isFocus ? (t.detail?.line ?? "") : "", focus: isFocus,
                   hint: t.detail.map { t.count > 1 ? "\($0.title) ×\(t.count)" : $0.title } ?? t.name)
    }
    let fs = frameSize
    DispatchQueue.main.async { self.draw(snapshot, frame: fs) }
  }

  // MARK: Tarahum AI for the item in the middle

  private func askDetails(_ t: Track, _ buffer: CVPixelBuffer) {
    guard t.detail == nil, !t.asked, !asking, Date().timeIntervalSince(lastAsk) > 1.1, !baseUrl.isEmpty,
          let jpeg = cropJpeg(buffer, box: t.box, maxSide: 768) else { return }
    asking = true
    lastAsk = Date()
    t.asked = true
    let id = t.id
    send(jpeg) { [weak self] detail in
      guard let self = self else { return }
      self.queue.async {
        self.asking = false
        if let tr = self.tracks.first(where: { $0.id == id }) {
          if let d = detail { tr.detail = d } else { tr.asked = false }
        }
      }
    }
  }

  private func cropJpeg(_ buffer: CVPixelBuffer, box: CGRect, maxSide: CGFloat) -> Data? {
    let img = CIImage(cvPixelBuffer: buffer)
    let w = img.extent.width, h = img.extent.height
    let m: CGFloat = 0.06
    let r = CGRect(x: (box.minX - box.width * m) * w, y: (1 - box.maxY - box.height * m) * h,
                   width: box.width * (1 + 2 * m) * w, height: box.height * (1 + 2 * m) * h).intersection(img.extent)
    guard r.width > 20, r.height > 20 else { return nil }
    let s = min(1, maxSide / max(r.width, r.height))
    let part = img.cropped(to: r).transformed(by: CGAffineTransform(translationX: -r.minX, y: -r.minY)).transformed(by: CGAffineTransform(scaleX: s, y: s))
    guard let cg = ci.createCGImage(part, from: part.extent) else { return nil }
    return UIImage(cgImage: cg).jpegData(compressionQuality: 0.75)
  }

  private func send(_ jpeg: Data, done: @escaping (Detail?) -> Void) {
    guard let url = URL(string: baseUrl + "/api/ai/live-scan?single=true") else { done(nil); return }
    var req = URLRequest(url: url, timeoutInterval: 15)
    req.httpMethod = "POST"
    let boundary = "ft\(Int(Date().timeIntervalSince1970 * 1000))"
    req.setValue("multipart/form-data; boundary=\(boundary)", forHTTPHeaderField: "Content-Type")
    if !token.isEmpty { req.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization") }
    var body = Data()
    body.append("--\(boundary)\r\nContent-Disposition: form-data; name=\"frame\"; filename=\"item.jpg\"\r\nContent-Type: image/jpeg\r\n\r\n".data(using: .utf8)!)
    body.append(jpeg)
    body.append("\r\n--\(boundary)--\r\n".data(using: .utf8)!)
    req.httpBody = body
    URLSession.shared.dataTask(with: req) { data, _, _ in
      guard let data = data, let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
            json["ok"] as? Bool == true, let items = json["items"] as? [[String: Any]], let it = items.first else { done(nil); return }
      let type = it["type"] as? String ?? ""
      let brand = (it["brand"] as? String).flatMap { $0.isEmpty ? nil : $0 }
      var parts: [String] = []
      let score = (it["score"] as? NSNumber)?.intValue
      if let s = score { parts.append(self.L("Condition", "الحالة") + " \(s)%") }
      if let s = score, s < 65 {
        parts.append(self.L("Not fit to collect", "غير صالح للاستلام"))
      } else {
        let lo = (it["valueLowAed"] as? NSNumber)?.intValue, hi = (it["valueHighAed"] as? NSNumber)?.intValue
        if let lo = lo { parts.append(hi != nil && hi != lo ? "\(lo)–\(hi!) AED" : "\(lo) AED") }
      }
      if it["branded"] as? Bool == true { parts.append(self.L("authenticity not checked", "لم يتم التحقق من الأصالة")) }
      done(Detail(title: brand == nil ? type : "\(type) · \(brand!)", line: parts.joined(separator: "  ·  ")))
    }.resume()
  }

  // MARK: drawing

  private func viewRect(_ b: CGRect, frame: CGSize) -> CGRect {
    let W = view.bounds.width, H = view.bounds.height
    let s = max(W / frame.width, H / frame.height)
    let offX = (W - frame.width * s) / 2, offY = (H - frame.height * s) / 2
    return CGRect(x: offX + b.minX * frame.width * s, y: offY + b.minY * frame.height * s, width: b.width * frame.width * s, height: b.height * frame.height * s)
  }

  private func corners(_ r: CGRect) -> UIBezierPath {
    let p = UIBezierPath(), l = min(26, min(r.width, r.height) / 3)
    p.move(to: CGPoint(x: 0, y: l)); p.addLine(to: .zero); p.addLine(to: CGPoint(x: l, y: 0))
    p.move(to: CGPoint(x: r.width - l, y: 0)); p.addLine(to: CGPoint(x: r.width, y: 0)); p.addLine(to: CGPoint(x: r.width, y: l))
    p.move(to: CGPoint(x: r.width, y: r.height - l)); p.addLine(to: CGPoint(x: r.width, y: r.height)); p.addLine(to: CGPoint(x: r.width - l, y: r.height))
    p.move(to: CGPoint(x: l, y: r.height)); p.addLine(to: CGPoint(x: 0, y: r.height)); p.addLine(to: CGPoint(x: 0, y: r.height - l))
    return p
  }

  private func draw(_ items: [Shown], frame: CGSize) {
    CATransaction.begin()
    CATransaction.setAnimationDuration(0.12)
    let ids = Set(items.map { $0.id })
    for (id, l) in layers where !ids.contains(id) { l.frame.removeFromSuperlayer(); l.card.removeFromSuperview(); layers[id] = nil }
    shown = items.map { (id: $0.id, box: $0.box, title: $0.hint) }
    shownFrame = frame
    // the area between the top bar and the zoom buttons: nothing is drawn outside it
    let area = CGRect(x: 0, y: view.safeAreaInsets.top + 60, width: view.bounds.width,
                      height: view.bounds.height - view.safeAreaInsets.top - 60 - view.safeAreaInsets.bottom - 250)
    var taken: [CGRect] = []
    // the full card first, then the small names
    for it in items.sorted(by: { $0.focus && !$1.focus }) {
      let r = viewRect(it.box, frame: frame).intersection(area)
      var l = layers[it.id]
      if l == nil {
        let f = CAShapeLayer()
        f.fillColor = UIColor.clear.cgColor; f.lineCap = .round
        f.shadowColor = cyan.cgColor; f.shadowOffset = .zero
        view.layer.insertSublayer(f, above: preview)
        let card = glass()
        let t = UILabel(); t.textColor = .white
        let s = UILabel(); s.font = .systemFont(ofSize: 12, weight: .bold); s.textColor = cyan
        let stack = UIStackView(arrangedSubviews: [t, s]); stack.axis = .vertical; stack.spacing = 1
        card.contentView.addSubview(stack)
        card.isUserInteractionEnabled = false
        view.insertSubview(card, belowSubview: hint)
        l = (f, card, stack, t, s)
        layers[it.id] = l
      }
      guard let L1 = l else { continue }
      if r.isNull || r.width < 8 || r.height < 8 { L1.frame.isHidden = true; L1.card.isHidden = true; continue }
      // border: bright for the item in the middle, faint for the others
      L1.frame.isHidden = false
      L1.frame.frame = r
      L1.frame.path = corners(r).cgPath
      L1.frame.strokeColor = (it.focus ? cyan : cyan.withAlphaComponent(0.45)).cgColor
      L1.frame.lineWidth = it.focus ? 3 : 1.5
      L1.frame.shadowRadius = it.focus ? 7 : 0; L1.frame.shadowOpacity = it.focus ? 0.9 : 0
      L1.title.font = .systemFont(ofSize: it.focus ? 15 : 12, weight: .heavy)
      L1.title.text = it.focus ? it.title : "● " + it.title
      L1.line.text = it.line
      L1.line.isHidden = it.line.isEmpty
      let tw = max(L1.title.intrinsicContentSize.width, L1.line.isHidden ? 0 : L1.line.intrinsicContentSize.width) + 20
      let th: CGFloat = L1.line.isHidden ? (it.focus ? 32 : 26) : 48
      let w = min(max(it.focus ? 140 : 60, tw), view.bounds.width - 20)
      var y = r.minY - th - 6
      if y < area.minY { y = r.minY + 6 }
      y = min(y, area.maxY - th)
      let x = min(max(10, r.minX), view.bounds.width - w - 10)
      let cardRect = CGRect(x: x, y: y, width: w, height: th)
      // never on top of another name: a small name that would overlap is left out (its border stays)
      if !it.focus && taken.contains(where: { $0.insetBy(dx: -4, dy: -4).intersects(cardRect) }) { L1.card.isHidden = true; continue }
      L1.card.isHidden = false
      L1.card.alpha = it.focus ? 1 : 0.85
      L1.card.frame = cardRect
      L1.stack.frame = CGRect(x: 10, y: 4, width: w - 20, height: th - 8)
      taken.append(cardRect)
    }
    CATransaction.commit()
  }

  // MARK: zoom

  /// Zoom as people know it on the iPhone (0.5×, 1×, 2×…); pinch for anything in between.
  private func setZoom(_ shown: CGFloat, animated: Bool) {
    guard let d = device else { return }
    let f = max(d.minAvailableVideoZoomFactor, min(min(d.activeFormat.videoMaxZoomFactor, wideFactor * 10), shown * wideFactor))
    try? d.lockForConfiguration()
    if animated { d.ramp(toVideoZoomFactor: f, withRate: 8) } else { d.videoZoomFactor = f }
    d.unlockForConfiguration()
    markZoom(f / wideFactor)
  }

  private func markZoom(_ shown: CGFloat) {
    for case let b as UIButton in zoomBar.arrangedSubviews {
      let z = CGFloat(b.tag) / 10
      let on = abs(z - shown) < 0.15
      b.backgroundColor = on ? cyan.withAlphaComponent(0.85) : UIColor.black.withAlphaComponent(0.45)
      b.setTitleColor(on ? .black : .white, for: .normal)
    }
  }

  @objc private func onTorch() {
    guard let d = device, d.hasTorch else { return }
    torchOn.toggle()
    try? d.lockForConfiguration()
    d.torchMode = torchOn ? .on : .off
    d.unlockForConfiguration()
    torchButton.setImage(UIImage(systemName: torchOn ? "flashlight.on.fill" : "flashlight.off.fill"), for: .normal)
    torchButton.tintColor = torchOn ? .black : .white
    torchButton.backgroundColor = torchOn ? cyan : UIColor.black.withAlphaComponent(0.45)
  }

  @objc private func onZoomButton(_ b: UIButton) { setZoom(CGFloat(b.tag) / 10, animated: true) }

  @objc private func onPinch(_ g: UIPinchGestureRecognizer) {
    guard let d = device else { return }
    if g.state == .began { pinchStart = d.videoZoomFactor / wideFactor }
    setZoom(pinchStart * g.scale, animated: false)
  }

  // MARK: capture

  @objc private func onTap(_ g: UITapGestureRecognizer) {
    let p = g.location(in: view)
    let hit = shown.filter { viewRect($0.box, frame: shownFrame).contains(p) }
      .min { $0.box.width * $0.box.height < $1.box.width * $1.box.height }
    guard let t = hit else { return }
    capture(box: t.box, title: t.title)
  }

  @objc private func onShutter() { capture(box: nil, title: nil) }

  @objc private func onDone() {
    session.stopRunning()
    dismiss(animated: true) { self.completion?(self.shots) }
  }

  private func capture(box: CGRect?, title: String?) {
    shotLock.lock()
    if pendingShot != nil { shotLock.unlock(); return }
    pendingShot = (box, title)
    shotLock.unlock()
    let flash = UIView(frame: view.bounds)
    flash.backgroundColor = .white
    flash.alpha = 0.45
    view.addSubview(flash)
    UIView.animate(withDuration: 0.35, animations: { flash.alpha = 0 }) { _ in flash.removeFromSuperview() }
    UIImpactFeedbackGenerator(style: .medium).impactOccurred()
    let settings = AVCapturePhotoSettings()
    if #available(iOS 13.0, *) { settings.photoQualityPrioritization = .quality }
    if photoOut.supportedFlashModes.contains(.auto) && !torchOn { settings.flashMode = .auto }
    photoOut.capturePhoto(with: settings, delegate: self)
  }

  func photoOutput(_ output: AVCapturePhotoOutput, didFinishProcessingPhoto photo: AVCapturePhoto, error: Error?) {
    shotLock.lock(); let shot = pendingShot; pendingShot = nil; shotLock.unlock()
    guard let data = photo.fileDataRepresentation(), let ui = UIImage(data: data), let cg = FtVisionPlugin.upright(ui) else { return }
    DispatchQueue.global(qos: .userInitiated).async {
      var out = cg
      if let b = shot?.box { out = ItemScannerController.isolate(cg, box: b) }
      let img = UIImage(cgImage: out)
      guard let path = FtVisionPlugin.savePhoto(ItemScannerController.fit(img, maxSide: 1800), prefix: "item") else { return }
      DispatchQueue.main.async {
        self.shots += 1
        self.thumb.image = img
        self.countLabel.text = " \(self.shots) "
        self.countLabel.isHidden = false
        self.onShot?(["path": path, "title": shot?.title ?? ""])
      }
    }
  }

  static func fit(_ img: UIImage, maxSide: CGFloat) -> UIImage {
    let s = min(1, maxSide / max(img.size.width, img.size.height))
    if s >= 1 { return img }
    let size = CGSize(width: img.size.width * s, height: img.size.height * s)
    return UIGraphicsImageRenderer(size: size).image { _ in img.draw(in: CGRect(origin: .zero, size: size)) }
  }

  /// Keeps only the tapped item: background removed (iOS 17+), otherwise cropped to the item with a small margin.
  static func isolate(_ cg: CGImage, box: CGRect) -> CGImage {
    let W = CGFloat(cg.width), H = CGFloat(cg.height)
    let m: CGFloat = 0.08
    let crop = CGRect(x: (box.minX - box.width * m) * W, y: (box.minY - box.height * m) * H,
                      width: box.width * (1 + 2 * m) * W, height: box.height * (1 + 2 * m) * H)
      .intersection(CGRect(x: 0, y: 0, width: W, height: H)).integral
    guard let cropped = cg.cropping(to: crop) else { return cg }
    if #available(iOS 17.0, *) {
      if let cut = removeBackground(cropped) { return cut }
    }
    return cropped
  }

  @available(iOS 17.0, *)
  static func removeBackground(_ cg: CGImage) -> CGImage? {
    let req = VNGenerateForegroundInstanceMaskRequest()
    let handler = VNImageRequestHandler(cgImage: cg, options: [:])
    guard (try? handler.perform([req])) != nil, let obs = req.results?.first, !obs.allInstances.isEmpty else { return nil }
    // the instance in the middle of the crop is the tapped item; if the middle is background, take all found objects
    var pick = obs.allInstances
    let mask = obs.instanceMask
    CVPixelBufferLockBaseAddress(mask, .readOnly)
    if let base = CVPixelBufferGetBaseAddress(mask) {
      let w = CVPixelBufferGetWidth(mask), h = CVPixelBufferGetHeight(mask), row = CVPixelBufferGetBytesPerRow(mask)
      let v = base.load(fromByteOffset: (h / 2) * row + (w / 2), as: UInt8.self)
      if v != 0 { pick = IndexSet(integer: Int(v)) }
    }
    CVPixelBufferUnlockBaseAddress(mask, .readOnly)
    guard let masked = try? obs.generateMaskedImage(ofInstances: pick, from: handler, croppedToInstancesExtent: true) else { return nil }
    let item = CIImage(cvPixelBuffer: masked)
    // white background with a small border around the item
    let pad: CGFloat = max(item.extent.width, item.extent.height) * 0.06
    let canvas = item.extent.insetBy(dx: -pad, dy: -pad)
    let white = CIImage(color: CIColor(red: 1, green: 1, blue: 1)).cropped(to: canvas)
    let out = item.composited(over: white)
    return CIContext().createCGImage(out, from: canvas)
  }
}
