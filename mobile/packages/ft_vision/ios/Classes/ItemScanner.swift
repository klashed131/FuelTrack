// v0.13.14–16 (20 Dec 2026): live item camera, native for speed.
// • On the iPhone itself (Apple Vision, no internet): the items in view are found and named many times a second, and their
//   frames follow the camera. An item that leaves the view disappears at once, so names never stay behind.
// • Tarahum AI: when an item is held in view for a moment, only that item (cropped) is sent; its brand, condition and value
//   are added to its card a moment later and kept for as long as the item stays in view.
// • Tap an item: a sharp photo is taken and only that item is kept – on iOS 17+ the background is removed (white), on
//   older iPhones the photo is cropped to the item. The round button keeps the whole view. The camera stays open.
// v0.13.20 – live camera v4 (agreed 20 Dec 2026): like Google Lens. The item under the circle in the middle gets its exact
// glowing outline at once and, on iOS 27 iPhones with Apple Intelligence, an instant name from the iPhone itself; Tarahum AI
// (an open Gemini live session) adds brand, count, condition and price about a second later. A new reading starts as soon as
// a new item is in the middle – no waiting for the phone to turn far. Tap: the item is cut out along its exact outline.
// (c) 2026 Faraz Moula. All rights reserved.
import AVFoundation
import CoreImage
import Flutter
import UIKit
import Vision
import CoreMotion

final class ItemScannerController: UIViewController, AVCaptureVideoDataOutputSampleBufferDelegate, AVCapturePhotoCaptureDelegate {
  var baseUrl = ""
  var token = ""
  var arabic = false
  var onShot: (([String: Any]) -> Void)?
  var completion: ((Int) -> Void)?

  private struct Detail { let title: String; let line: String }
  private struct Found { let box: CGRect; let label: String; let count: Int; let conf: Float }
  private struct Shown { let id: Int; let box: CGRect; let title: String; let line: String; let focus: Bool; let hint: String; var live: String = "" }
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
    var lost = 0
    var title = ""
    var line = ""
    var tracker: VNTrackObjectRequest?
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
  private let sequence = VNSequenceRequestHandler()
  private let starter = VNSequenceRequestHandler()
  private let motion = CMMotionManager()
  private var scanning = false
  private var lastScan = Date.distantPast
  // v0.13.20: the item in the middle (Apple Vision outline), its on-device name, and reading bookkeeping
  private var centre: (box: CGRect, at: Date)?
  private var centreName: (box: CGRect, name: String)?
  private var naming = false
  private var segBusy = false
  private var lastSeg = Date.distantPast
  private var centreUnknownSince: Date?
  private var centreAtScan: CGRect?
  private var lastFailed = false
  private var speed: Double = 0
  private var lastTook = ""
  private var failText: String?
  // v0.13.23: items already read, recognised again by their look (Apple Vision feature print) – no tag-follower any more
  private struct Known { let print: VNFeaturePrintObservation; let title: String; let line: String; var set: CGRect? = nil; var live: String = "" }
  // v0.13.30: a furniture set (sectional sofa, bedroom set, dining set…) is one item: its whole area is outlined and captured
  private var setArea: (box: CGRect, title: String, line: String, at: Date, live: String)?
  private var known: [Known] = []
  private var centrePrint: VNFeaturePrintObservation?
  private var centreHit: Known?
  // v0.13.24: live prices paused by the server (Gemini allowance or credit used up, or switched off) – iPhone names only
  private var pausedUntil = Date.distantPast

  // main thread
  private var layers: [Int: (frame: CAShapeLayer, card: UIVisualEffectView, stack: UIStackView, title: UILabel, line: UILabel)] = [:]
  private var shown: [(id: Int, box: CGRect, title: String, live: String)] = []
  private var shownFrame = CGSize(width: 1080, height: 1920)
  private var shots = 0
  private var pendingShot: (box: CGRect?, title: String?, live: String)?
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
  private let glowLayer = CALayer()
  private let reticle = CAShapeLayer()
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
    CentreFocus.prepare()
  }

  override func viewWillDisappear(_ animated: Bool) {
    super.viewWillDisappear(animated)
    UIApplication.shared.isIdleTimerDisabled = false
  }

  override func viewDidAppear(_ animated: Bool) {
    UIApplication.shared.isIdleTimerDisabled = true   // v0.13.31: the screen stays on while the camera is open
    super.viewDidAppear(animated)
    if motion.isDeviceMotionAvailable { motion.deviceMotionUpdateInterval = 1.0 / 30; motion.startDeviceMotionUpdates() }
    queue.async { if !self.session.isRunning { self.session.startRunning() } }
  }

  override func viewDidLayoutSubviews() {
    super.viewDidLayoutSubviews()
    preview?.frame = view.bounds
    let size = view.bounds.size
    queue.async { self.viewSize = size }
    scanLine.frame = CGRect(x: 0, y: view.bounds.height * 0.15, width: view.bounds.width, height: 2)
    let c = CGPoint(x: view.bounds.midX, y: view.bounds.midY)
    reticle.frame = view.bounds
    let ring = UIBezierPath(arcCenter: c, radius: 26, startAngle: 0, endAngle: .pi * 2, clockwise: true)
    ring.append(UIBezierPath(arcCenter: c, radius: 3, startAngle: 0, endAngle: .pi * 2, clockwise: true))
    reticle.path = ring.cgPath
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
    glowLayer.contentsGravity = .resize
    glowLayer.isHidden = true
    view.layer.addSublayer(glowLayer)
    reticle.fillColor = UIColor.clear.cgColor
    reticle.strokeColor = UIColor.white.withAlphaComponent(0.75).cgColor
    reticle.lineWidth = 2
    reticle.shadowColor = cyan.cgColor; reticle.shadowRadius = 6; reticle.shadowOpacity = 0.9; reticle.shadowOffset = .zero
    view.layer.addSublayer(reticle)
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

  // MARK: live reading
  // v0.13.17: Tarahum AI (Gemini) finds, names and counts the items in view – the on-device guesses were too often wrong.
  // Between readings the iPhone keeps each tag locked on its item with Apple's object tracker (many times a second, offline),
  // so tags follow the camera. A new reading is made when the camera turns to something new, never more often than needed.

  /// Part of the camera frame (0..1) that is actually on the screen (the preview fills the screen and cuts the sides).
  private func visibleArea(_ frame: CGSize) -> CGRect {
    let W = viewSize.width, H = viewSize.height
    guard W > 0, H > 0, frame.width > 0, frame.height > 0 else { return CGRect(x: 0, y: 0, width: 1, height: 1) }
    let s = max(W / frame.width, H / frame.height)
    let vw = W / (frame.width * s), vh = H / (frame.height * s)
    return CGRect(x: (1 - vw) / 2, y: (1 - vh) / 2, width: vw, height: vh)
  }

  /// How much the phone has turned since the last reading (radians, from the gyroscope).
  private var turned: Double = 0
  private var scanAttitude: CMAttitude?
  private var untaggedSince: Date?

  func captureOutput(_ output: AVCaptureOutput, didOutput sampleBuffer: CMSampleBuffer, from connection: AVCaptureConnection) {
    guard let pb = CMSampleBufferGetImageBuffer(sampleBuffer) else { return }
    latestBuffer = pb
    if busy || Date().timeIntervalSince(lastRun) < 0.06 { return }
    busy = true
    lastRun = Date()
    frameSize = CGSize(width: CVPixelBufferGetWidth(pb), height: CVPixelBufferGetHeight(pb))
    defer { busy = false }
    let visible = visibleArea(frameSize)
    let now = Date()

    // how far the phone points away from where the last reading was made (not small shakes adding up)
    if let a = motion.deviceMotion?.attitude.copy() as? CMAttitude, let base = scanAttitude {
      a.multiply(byInverseOf: base)
      let w: Double = min(1, abs(a.quaternion.w))
      turned = 2 * acos(w)
    }

    // follow every tagged item
    if !tracks.isEmpty {
      let reqs = tracks.compactMap { $0.tracker }
      try? sequence.perform(reqs, on: pb, orientation: .up)
      for t in tracks {
        guard let req = t.tracker, let o = req.results?.first as? VNDetectedObjectObservation else { t.lost += 1; continue }
        req.inputObservation = o
        let b = o.boundingBox
        t.box = CGRect(x: b.minX, y: 1 - b.maxY, width: b.width, height: b.height)
        if o.confidence < 0.5 { t.lost += 1 } else { t.lost = 0; t.lastSeen = now }
      }
      // gone: lost by the tracker, or out of the screen
      tracks.removeAll { t in
        let inside = t.box.intersection(visible)
        let gone = t.lost > 4 || inside.isNull || inside.width * inside.height < t.box.width * t.box.height * 0.35
        if gone { t.tracker?.isLastFrame = true }
        return gone
      }
    }

    let centrePt = CGPoint(x: visible.midX, y: visible.midY)
    var still = true
    if let r = motion.deviceMotion?.rotationRate {
      let sp: Double = (r.x * r.x + r.y * r.y + r.z * r.z).squareRoot()
      speed = sp
      still = sp < 0.35
    }

    // v0.13.20: the exact outline of the item under the circle, about 5 times a second (on the iPhone, no internet)
    if !segBusy && now.timeIntervalSince(lastSeg) > 0.2 && speed < 1.2, let small = smallImage(pb, area: visible, maxSide: 384) {
      segBusy = true
      lastSeg = now
      let area = visible
      CentreFocus.object(in: small, at: CGPoint(x: 0.5, y: 0.5)) { [weak self] f in
        guard let self = self else { return }
        // a whole-screen "object" is the wall or the room, not an item
        let ok = f.map { $0.share > 0.004 && $0.share < 0.8 && $0.box.width < 0.97 } ?? false
        let glow = ok ? CentreFocus.glow(f!.mask, colour: self.cyan) : nil
        let print = ok ? ItemScannerController.printOf(small, box: f!.box) : nil
        self.queue.async {
          self.segBusy = false
          if ok, let f = f {
            let b = CGRect(x: area.minX + f.box.minX * area.width, y: area.minY + f.box.minY * area.height,
                           width: f.box.width * area.width, height: f.box.height * area.height)
            if let was = self.centre?.box, self.iou(was, b) > 0.5, print == nil {} else {
              self.centrePrint = print
              self.centreHit = print.flatMap { self.match($0) }
            }
            self.centre = (b, Date())
            self.nameCentre(small, box: f.box, frameBox: b)
          } else {
            self.centre = nil
            self.centrePrint = nil
            self.centreHit = nil
          }
          let fs = self.frameSize
          DispatchQueue.main.async { self.showGlow(glow, area: area, frame: fs) }
        }
      }
    }
    if let c = centre, now.timeIntervalSince(c.at) > 0.8 { centre = nil }

    // v0.13.23: the name is shown only on the outline under the circle (it can never drift onto another item); an item
    // read before is recognised by its look and shown again at once, without asking Tarahum AI again
    let centreKnown: Known? = centre != nil ? centreHit : nil
    if centre != nil && centreKnown == nil { if centreUnknownSince == nil { centreUnknownSince = now } } else { centreUnknownSince = nil }

    let sinceScan: Double = now.timeIntervalSince(lastScan)
    let unknownFor: Double = centreUnknownSince.map { now.timeIntervalSince($0) } ?? 0
    var newCentre = false
    if let c = centre, centreKnown == nil, unknownFor > 0.3 {
      if let was = centreAtScan { newCentre = iou(was, c.box) < 0.5 || turned > 0.15 } else { newCentre = true }
    }
    let retry: Bool = lastFailed && sinceScan > 2.5 && centre != nil && centreKnown == nil
    let paused = now < pausedUntil
    let ready: Bool = still && !scanning && sinceScan > 0.6 && !baseUrl.isEmpty && !paused
    if (newCentre || retry) && ready, let c = centre {
      // v0.13.30: Tarahum AI sees the whole view with the item marked, so it can tell when the item is part of a set
      let area = visible
      if let jpeg = markedJpeg(pb, area: area, mark: c.box, maxSide: 768) {
        scanning = true
        lastScan = now
        scanAttitude = motion.deviceMotion?.attitude.copy() as? CMAttitude
        turned = 0
        centreAtScan = c.box
        let sentPrint = centrePrint
        let box = c.box
        send(jpeg, single: true, marked: true) { [weak self] items in
          guard let self = self else { return }
          self.queue.async {
            self.scanning = false
            guard let items = items else { self.lastFailed = true; return }
            self.lastFailed = false
            self.failText = nil
            guard let first = items.first else { return }
            // the answer's box is on the sent view; a box clearly bigger than the outlined piece is the whole set
            let fb = CGRect(x: area.minX + first.box.minX * area.width, y: area.minY + first.box.minY * area.height,
                            width: first.box.width * area.width, height: first.box.height * area.height)
            let fbArea: CGFloat = fb.width * fb.height
            let boxArea: CGFloat = box.width * box.height
            let around: Bool = fb.insetBy(dx: -0.03, dy: -0.03).contains(CGPoint(x: box.midX, y: box.midY))
            let isSet: Bool = first.isSet || (fbArea > boxArea * 1.6 && around)
            var rel: CGRect? = nil
            if isSet && fb.width > 0.02 && box.width > 0 && box.height > 0 {
              let rx: CGFloat = (fb.minX - box.minX) / box.width
              let ry: CGFloat = (fb.minY - box.minY) / box.height
              rel = CGRect(x: rx, y: ry, width: fb.width / box.width, height: fb.height / box.height)
            }
            self.setArea = isSet ? (fb.union(box), first.title, first.line, Date(), first.live) : nil
            if let p = sentPrint {
              self.known.append(Known(print: p, title: first.title, line: first.line, set: rel, live: first.live))
              if self.known.count > 60 { self.known.removeFirst() }
            }
            // still the same item in the middle: show it now
            if let c = self.centre, self.iou(c.box, box) > 0.35 {
              self.centreHit = sentPrint.map { Known(print: $0, title: first.title, line: first.line, set: rel, live: first.live) }
                ?? self.centrePrint.map { Known(print: $0, title: first.title, line: first.line, set: rel, live: first.live) }
            }
          }
        }
      }
    }

    var snapshot: [Shown] = []
    // a set read a moment ago is still in view: its whole area keeps the name
    if let st = setArea, now.timeIntervalSince(st.at) > 45 || turned > 0.25 { setArea = nil }
    if let c = centre {
      let cpt = CGPoint(x: c.box.midX, y: c.box.midY)
      if let st = setArea, st.box.insetBy(dx: -0.02, dy: -0.02).contains(cpt) {
        snapshot = [Shown(id: -2, box: st.box, title: st.title, line: st.line, focus: true, hint: st.title, live: st.live)]
      } else if let k = centreKnown {
        if let r = k.set {
          let sx: CGFloat = c.box.minX + r.minX * c.box.width
          let sy: CGFloat = c.box.minY + r.minY * c.box.height
          let sb = CGRect(x: sx, y: sy, width: r.width * c.box.width, height: r.height * c.box.height).intersection(CGRect(x: 0, y: 0, width: 1, height: 1))
          snapshot = [Shown(id: -2, box: sb, title: k.title, line: k.line, focus: true, hint: k.title, live: k.live)]
        } else {
          snapshot = [Shown(id: -1, box: c.box, title: k.title, line: k.line, focus: true, hint: k.title, live: k.live)]
        }
      } else {
        let nm = centreName.flatMap { iou($0.box, c.box) > 0.4 ? $0.name : nil }
        if paused {
          // live prices paused: the iPhone's own name; brand, condition and price come when the item is captured
          snapshot = [Shown(id: -1, box: c.box, title: nm ?? L("Tap to capture this item", "اضغط لتصوير هذه المادة"),
                            line: L("✦ details from Tarahum AI when you tap", "✦ التفاصيل من ذكاء تراحم عند الضغط"), focus: true, hint: nm ?? "")]
        }
        let reading = !paused && (scanning || newCentre)
        let err = lastFailed ? failText : nil
        if !paused && (nm != nil || reading || err != nil) {
          snapshot = [Shown(id: -1, box: c.box, title: nm ?? L("✦ Tarahum AI is reading…", "✦ ذكاء تراحم يقرأ…"),
                            line: err.map { "⚠︎ " + $0 } ?? (nm != nil && reading ? L("✦ checking brand, condition and price…", "✦ جارٍ فحص العلامة والحالة والسعر…") : ""),
                            focus: true, hint: nm ?? "")]
        }
      }
    }
    let status: String? = centre == nil
      ? (scanning ? L("✦ Tarahum AI is reading…", "✦ ذكاء تراحم يقرأ…") : lastFailed && failText != nil ? "⚠︎ " + failText! : L("Point the circle at an item", "وجّه الدائرة إلى مادة")) : nil
    let fs = frameSize
    let moving = speed > 0.8
    DispatchQueue.main.async { self.draw(snapshot, frame: fs); self.showStatus(status); self.glowLayer.opacity = moving ? 0 : 1 }
  }

  /// iOS 27 with Apple Intelligence: the iPhone names a new item in the middle at once (Tarahum AI adds the details).
  private func nameCentre(_ small: CGImage, box: CGRect, frameBox: CGRect) {
    if naming { return }
    if let n = centreName, iou(n.box, frameBox) > 0.4 { return }
    if tracks.contains(where: { iou($0.box, frameBox) > 0.3 }) { return }
    let W = CGFloat(small.width), H = CGFloat(small.height)
    let r = CGRect(x: (box.minX - 0.03) * W, y: (box.minY - 0.03) * H, width: (box.width + 0.06) * W, height: (box.height + 0.06) * H)
      .intersection(CGRect(x: 0, y: 0, width: W, height: H)).integral
    guard r.width > 24, r.height > 24, let crop = small.cropping(to: r) else { return }
    naming = true
    CentreFocus.name(crop) { [weak self] name in
      guard let self = self else { return }
      self.queue.async {
        self.naming = false
        if let n = name { self.centreName = (frameBox, n) }
      }
    }
  }

  /// The visible part of the camera frame, small and upright, for Apple Vision.
  private func smallImage(_ pb: CVPixelBuffer, area: CGRect, maxSide: CGFloat) -> CGImage? {
    let img = CIImage(cvPixelBuffer: pb)
    let w = img.extent.width, h = img.extent.height
    let r = CGRect(x: area.minX * w, y: (1 - area.maxY) * h, width: area.width * w, height: area.height * h).intersection(img.extent)
    guard r.width > 20, r.height > 20 else { return nil }
    let s = min(1, maxSide / max(r.width, r.height))
    let part = img.cropped(to: r).transformed(by: CGAffineTransform(translationX: -r.minX, y: -r.minY)).transformed(by: CGAffineTransform(scaleX: s, y: s))
    return ci.createCGImage(part, from: part.extent)
  }

  private func showGlow(_ img: CGImage?, area: CGRect, frame: CGSize) {
    CATransaction.begin()
    CATransaction.setAnimationDuration(0.12)
    if let g = img {
      glowLayer.frame = viewRect(area, frame: frame)
      glowLayer.contents = g
      glowLayer.isHidden = false
      reticle.strokeColor = cyan.cgColor
    } else {
      glowLayer.isHidden = true
      reticle.strokeColor = UIColor.white.withAlphaComponent(0.75).cgColor
    }
    CATransaction.commit()
  }

  /// Items read by Tarahum AI become tags; one that is already tagged (same place) keeps its tag and gets the new details.
  /// A smaller copy of the camera frame (the tracker learns each item's look from the frame that was read).
  private func smallFrame(_ pb: CVPixelBuffer) -> CGImage? {
    let img = CIImage(cvPixelBuffer: pb)
    let s = min(1, 720 / img.extent.width)
    let small = img.transformed(by: CGAffineTransform(scaleX: s, y: s))
    return ci.createCGImage(small, from: small.extent)
  }

  /// v0.13.19: a new reading replaces the tags in the area it covered: the same item keeps its tag (moved to the new, exact
  /// place), tags Tarahum AI no longer sees there are removed, so tags never pile up or drift onto other things.
  private func adopt(_ items: [AiItem], area: CGRect, frame: CGImage?) {
    var keep = Set<Int>()
    for it in items {
      // the box is relative to the part of the frame that was sent (the visible area)
      let b = CGRect(x: area.minX + it.box.minX * area.width, y: area.minY + it.box.minY * area.height,
                     width: it.box.width * area.width, height: it.box.height * area.height)
      guard b.width > 0.02, b.height > 0.02 else { continue }
      let same = tracks.first { !keep.contains($0.id) && ($0.title.lowercased() == it.title.lowercased() || iou($0.box, b) > 0.3) }
      let t: Track
      if let s = same { t = s; t.tracker?.isLastFrame = true } else { t = Track(id: nextId, box: b, label: it.title); nextId += 1; tracks.append(t) }
      t.box = b; t.title = it.title; t.line = it.line; t.lost = 0
      let obs = VNDetectedObjectObservation(boundingBox: CGRect(x: b.minX, y: 1 - b.maxY, width: b.width, height: b.height))
      let req = VNTrackObjectRequest(detectedObjectObservation: obs)
      req.trackingLevel = .accurate
      if let f = frame {
        // learn the item on the frame that was read, then follow it on the live frames
        try? starter.perform([req], on: f, orientation: .up)
        if let o = req.results?.first as? VNDetectedObjectObservation { req.inputObservation = o }
      }
      t.tracker = req
      keep.insert(t.id)
    }
    // tags inside the read area that Tarahum AI did not confirm are removed
    tracks.removeAll { t in
      let drop = !keep.contains(t.id) && area.contains(CGPoint(x: t.box.midX, y: t.box.midY))
      if drop { t.tracker?.isLastFrame = true }
      return drop
    }
    // Apple's tracker follows up to about 10 items at once
    if tracks.count > 10 {
      for t in tracks.prefix(tracks.count - 10) { t.tracker?.isLastFrame = true }
      tracks.removeFirst(tracks.count - 10)
    }
  }

  /// v0.13.22: the item in the middle was read – it gets its tag (replacing any old tag on the same place).
  private func adoptOne(_ it: AiItem, box b: CGRect, frame: CGImage?) {
    tracks.removeAll { t in
      let drop = iou(t.box, b) > 0.3
      if drop { t.tracker?.isLastFrame = true }
      return drop
    }
    let t = Track(id: nextId, box: b, label: it.title)
    nextId += 1
    t.title = it.title; t.line = it.line
    let obs = VNDetectedObjectObservation(boundingBox: CGRect(x: b.minX, y: 1 - b.maxY, width: b.width, height: b.height))
    let req = VNTrackObjectRequest(detectedObjectObservation: obs)
    req.trackingLevel = .accurate
    if let f = frame {
      try? starter.perform([req], on: f, orientation: .up)
      if let o = req.results?.first as? VNDetectedObjectObservation { req.inputObservation = o }
    }
    t.tracker = req
    tracks.append(t)
    if tracks.count > 10 {
      for x in tracks.prefix(tracks.count - 10) { x.tracker?.isLastFrame = true }
      tracks.removeFirst(tracks.count - 10)
    }
  }

  /// Apple Vision's "look" of the item (works without internet, a few milliseconds).
  static func printOf(_ img: CGImage, box: CGRect) -> VNFeaturePrintObservation? {
    let W = CGFloat(img.width), H = CGFloat(img.height)
    let r = CGRect(x: (box.minX - 0.02) * W, y: (box.minY - 0.02) * H, width: (box.width + 0.04) * W, height: (box.height + 0.04) * H)
      .intersection(CGRect(x: 0, y: 0, width: W, height: H)).integral
    guard r.width > 16, r.height > 16, let crop = img.cropping(to: r) else { return nil }
    let req = VNGenerateImageFeaturePrintRequest()
    try? VNImageRequestHandler(cgImage: crop, options: [:]).perform([req])
    return req.results?.first as? VNFeaturePrintObservation
  }

  /// The item already read that looks like this one, if any.
  private func match(_ p: VNFeaturePrintObservation) -> Known? {
    var best: (Known, Float)?
    for k in known {
      var d: Float = 99
      if (try? k.print.computeDistance(&d, to: p)) != nil, d < (best?.1 ?? 0.5) { best = (k, d) }
    }
    return best?.0
  }

  private func iou(_ a: CGRect, _ b: CGRect) -> CGFloat {
    let i = a.intersection(b)
    if i.isNull { return 0 }
    let inter = i.width * i.height
    return inter / (a.width * a.height + b.width * b.height - inter)
  }

  private func cropJpeg(_ buffer: CVPixelBuffer, box: CGRect, maxSide: CGFloat) -> Data? {
    let img = CIImage(cvPixelBuffer: buffer)
    let w = img.extent.width, h = img.extent.height
    let r = CGRect(x: box.minX * w, y: (1 - box.maxY) * h, width: box.width * w, height: box.height * h).intersection(img.extent)
    guard r.width > 20, r.height > 20 else { return nil }
    let s = min(1, maxSide / max(r.width, r.height))
    let part = img.cropped(to: r).transformed(by: CGAffineTransform(translationX: -r.minX, y: -r.minY)).transformed(by: CGAffineTransform(scaleX: s, y: s))
    guard let cg = ci.createCGImage(part, from: part.extent) else { return nil }
    return UIImage(cgImage: cg).jpegData(compressionQuality: 0.8)
  }

  /// v0.13.30: the visible view with the outlined item marked by a cyan rectangle (Tarahum AI is told what the mark means).
  private func markedJpeg(_ buffer: CVPixelBuffer, area: CGRect, mark: CGRect, maxSide: CGFloat) -> Data? {
    guard let cg = smallImage(buffer, area: area, maxSide: maxSide) else { return nil }
    let W = CGFloat(cg.width), H = CGFloat(cg.height)
    let m = CGRect(x: (mark.minX - area.minX) / area.width * W, y: (mark.minY - area.minY) / area.height * H,
                   width: mark.width / area.width * W, height: mark.height / area.height * H).insetBy(dx: -4, dy: -4)
    let img = UIGraphicsImageRenderer(size: CGSize(width: W, height: H)).image { ctx in
      UIImage(cgImage: cg).draw(in: CGRect(x: 0, y: 0, width: W, height: H))
      ctx.cgContext.setStrokeColor(UIColor(red: 0, green: 0.9, blue: 1, alpha: 1).cgColor)
      ctx.cgContext.setLineWidth(max(3, W / 160))
      ctx.cgContext.stroke(m)
    }
    return img.jpegData(compressionQuality: 0.8)
  }

  private struct AiItem { let box: CGRect; let title: String; let line: String; var isSet: Bool = false; var live: String = "" }

  private func send(_ jpeg: Data, single: Bool = false, marked: Bool = false, done: @escaping ([AiItem]?) -> Void) {
    guard let url = URL(string: baseUrl + "/api/ai/live-scan" + (single ? "?single=true" : "") + (marked ? "&marked=true" : "")) else { done(nil); return }
    var req = URLRequest(url: url, timeoutInterval: 20)
    req.httpMethod = "POST"
    let boundary = "ft\(Int(Date().timeIntervalSince1970 * 1000))"
    req.setValue("multipart/form-data; boundary=\(boundary)", forHTTPHeaderField: "Content-Type")
    if !token.isEmpty { req.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization") }
    var body = Data()
    body.append("--\(boundary)\r\nContent-Disposition: form-data; name=\"frame\"; filename=\"view.jpg\"\r\nContent-Type: image/jpeg\r\n\r\n".data(using: .utf8)!)
    body.append(jpeg)
    body.append("\r\n--\(boundary)--\r\n".data(using: .utf8)!)
    req.httpBody = body
    URLSession.shared.dataTask(with: req) { data, resp, error in
      // v0.13.22: why a reading failed is shown on the screen (it was hidden before)
      func fail(_ m: String) { self.queue.async { self.failText = m }; done(nil) }
      if error != nil { fail(self.L("No connection to the server", "لا يوجد اتصال بالخادم")); return }
      guard let data = data, let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
        let code = (resp as? HTTPURLResponse)?.statusCode ?? 0
        fail(code == 429 ? self.L("Too many readings – wait a moment", "قراءات كثيرة – انتظر قليلاً") : self.L("Server error", "خطأ في الخادم") + " \(code)")
        return
      }
      if let took = (json["took"] as? NSNumber)?.doubleValue, took > 0 {
        let eng = json["engine"] as? String == "stream" ? " ⚡" : ""
        let t = String(format: "%.1f s", took / 1000) + eng
        DispatchQueue.main.async { self.setBadge(t) }
      }
      if json["ok"] as? Bool != true {
        if json["wait"] as? Bool == true { done(nil); return }
        if json["paused"] as? Bool == true {
          let secs = (json["retryIn"] as? NSNumber)?.doubleValue ?? 60
          self.queue.async { self.pausedUntil = Date().addingTimeInterval(max(15, secs)); self.failText = nil }
          DispatchQueue.main.async { self.setBadge(self.L("on-phone names", "أسماء من الهاتف")) }
          done([]); return
        }   // too soon after the last reading: simply tried again
        fail((json["message"] as? String) ?? (json["error"] as? String) ?? self.L("Tarahum AI did not answer", "لم يُجب ذكاء تراحم"))
        return
      }
      var out: [AiItem] = []
      for it in json["items"] as? [[String: Any]] ?? [] {
        guard let bx = it["box"] as? [NSNumber], bx.count == 4 else { continue }
        let y0 = CGFloat(bx[0].doubleValue) / 1000, x0 = CGFloat(bx[1].doubleValue) / 1000
        let y1 = CGFloat(bx[2].doubleValue) / 1000, x1 = CGFloat(bx[3].doubleValue) / 1000
        let type = it["type"] as? String ?? ""
        let brand = (it["brand"] as? String).flatMap { $0.isEmpty ? nil : $0 }
        let count = (it["count"] as? NSNumber)?.intValue ?? 1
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
        // v0.13.23: parts of the building and people are named but never offered for collection
        if type.lowercased().contains("(fixed)") || type.lowercased() == "person" {
          let name = type.replacingOccurrences(of: " (fixed)", with: "").replacingOccurrences(of: "(fixed)", with: "")
          out.append(AiItem(box: CGRect(x: 0, y: 0, width: 1, height: 1), title: name.prefix(1).uppercased() + name.dropFirst(),
                            line: type.lowercased() == "person" ? self.L("Not an item", "ليست مادة") : self.L("Part of the building – not collected", "جزء من المبنى – لا يُستلم")))
          continue
        }
        var title = brand == nil ? type : "\(type) · \(brand!)"
        if count > 1 { title += " ×\(count)" }
        // v0.13.31: the reading itself goes with the photo, so the saved item keeps the same name, brand, condition and value
        var raw = it; raw.removeValue(forKey: "box")
        let live = (try? JSONSerialization.data(withJSONObject: raw)).flatMap { String(data: $0, encoding: .utf8) } ?? ""
        out.append(AiItem(box: CGRect(x: min(x0, x1), y: min(y0, y1), width: abs(x1 - x0), height: abs(y1 - y0)), title: title,
                          line: parts.joined(separator: "  ·  "), isSet: it["set"] as? Bool == true, live: live))
      }
      done(out)
    }.resume()
  }

  private func setBadge(_ extra: String) {
    let text = "●  ✦ Tarahum AI · " + L("Live", "مباشر") + "  ·  " + extra
    let dot = NSMutableAttributedString(string: text)
    dot.addAttribute(.foregroundColor, value: UIColor(red: 0.2, green: 0.83, blue: 0.6, alpha: 1), range: NSRange(location: 0, length: 1))
    badge.attributedText = dot
  }

  private var statusPill: UIVisualEffectView?
  private func showStatus(_ text: String?) {
    if statusPill == nil {
      let p = glass()
      let l = UILabel(); l.tag = 5; l.textColor = .white; l.font = .systemFont(ofSize: 14, weight: .heavy); l.textAlignment = .center
      p.contentView.addSubview(l)
      p.isUserInteractionEnabled = false
      view.insertSubview(p, belowSubview: hint)
      statusPill = p
    }
    guard let p = statusPill, let l = p.contentView.viewWithTag(5) as? UILabel else { return }
    p.isHidden = text == nil
    l.text = text
    let w = min(view.bounds.width - 40, l.intrinsicContentSize.width + 32)
    p.frame = CGRect(x: (view.bounds.width - w) / 2, y: view.bounds.height * 0.45, width: w, height: 40)
    l.frame = p.contentView.bounds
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
    shown = items.map { (id: $0.id, box: $0.box, title: $0.hint, live: $0.live) }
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
      // the untagged item in the middle has its glowing outline instead of corners
      L1.frame.isHidden = it.id == -1   // a set (-2) shows corners around the whole set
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
    if let t = hit { capture(box: t.box, title: t.title, live: t.live); return }
    // v0.13.31: a tap while Tarahum AI is still reading captures the outlined item in the middle (it is read from the photo)
    queue.async {
      guard let c = self.centre else { return }
      let b = c.box
      DispatchQueue.main.async { self.capture(box: b, title: self.centreName?.name, live: "") }
    }
  }

  @objc private func onShutter() { capture(box: nil, title: nil, live: "") }

  @objc private func onDone() {
    motion.stopDeviceMotionUpdates()
    session.stopRunning()
    dismiss(animated: true) { self.completion?(self.shots) }
  }

  private func capture(box: CGRect?, title: String?, live: String) {
    shotLock.lock()
    if pendingShot != nil { shotLock.unlock(); return }
    pendingShot = (box, title, live)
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
    Task.detached(priority: .userInitiated) {
      var out = cg
      // v0.13.30: a clean, sharp crop of the item (or the whole set) with a margin - no background removal, which made
      // photos patchy and blurred
      if let b = shot?.box { out = ItemScannerController.cleanCrop(cg, box: b) }
      let img = UIImage(cgImage: out)
      guard let path = FtVisionPlugin.savePhoto(ItemScannerController.fit(img, maxSide: 1800), prefix: "item") else { return }
      DispatchQueue.main.async {
        self.shots += 1
        self.thumb.image = img
        self.countLabel.text = " \(self.shots) "
        self.countLabel.isHidden = false
        self.onShot?(["path": path, "title": shot?.title ?? "", "live": shot?.live ?? ""])
      }
    }
  }

  static func fit(_ img: UIImage, maxSide: CGFloat) -> UIImage {
    let s = min(1, maxSide / max(img.size.width, img.size.height))
    if s >= 1 { return img }
    let size = CGSize(width: img.size.width * s, height: img.size.height * s)
    return UIGraphicsImageRenderer(size: size).image { _ in img.draw(in: CGRect(origin: .zero, size: size)) }
  }

  /// The item with 10 % room around it (at least a fifth of the photo each way), straight from the full-size photo.
  static func cleanCrop(_ cg: CGImage, box: CGRect) -> CGImage {
    let W = CGFloat(cg.width), H = CGFloat(cg.height)
    var b = box.insetBy(dx: -box.width * 0.10, dy: -box.height * 0.10)
    if b.width < 0.2 { b = b.insetBy(dx: (b.width - 0.2) / 2, dy: 0) }
    if b.height < 0.2 { b = b.insetBy(dx: 0, dy: (b.height - 0.2) / 2) }
    let r = CGRect(x: b.minX * W, y: b.minY * H, width: b.width * W, height: b.height * H)
      .intersection(CGRect(x: 0, y: 0, width: W, height: H)).integral
    return r.width > 40 && r.height > 40 ? (cg.cropping(to: r) ?? cg) : cg
  }

  /// v0.13.20: iOS 27 cuts the item out along its exact outline; otherwise as before.
  static func isolateExact(_ cg: CGImage, box: CGRect) async -> CGImage {
    let W = CGFloat(cg.width), H = CGFloat(cg.height)
    let m: CGFloat = 0.04
    let crop = CGRect(x: (box.minX - box.width * m) * W, y: (box.minY - box.height * m) * H,
                      width: box.width * (1 + 2 * m) * W, height: box.height * (1 + 2 * m) * H)
      .intersection(CGRect(x: 0, y: 0, width: W, height: H)).integral
    if let cropped = cg.cropping(to: crop), let cut = await CentreFocus.cut(cropped) { return cut }
    return isolate(cg, box: box)
  }

  /// Keeps only the tapped item: background removed (iOS 17+), otherwise cropped to the item with a small margin.
  static func isolate(_ cg: CGImage, box: CGRect) -> CGImage {
    let W = CGFloat(cg.width), H = CGFloat(cg.height)
    let m: CGFloat = 0.04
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
    // v0.13.18: keep the object(s) that sit inside the tapped item's border; drop anything mostly outside it
    // (a monitor or a shelf next to the item). The crop has an 4% margin, so the item's own border is the inner part.
    var pick = IndexSet()
    let mask = obs.instanceMask
    CVPixelBufferLockBaseAddress(mask, .readOnly)
    if let base = CVPixelBufferGetBaseAddress(mask) {
      let w = CVPixelBufferGetWidth(mask), h = CVPixelBufferGetHeight(mask), row = CVPixelBufferGetBytesPerRow(mask)
      let inner = CGRect(x: CGFloat(w) * 0.04, y: CGFloat(h) * 0.04, width: CGFloat(w) * 0.92, height: CGFloat(h) * 0.92)
      var total: [Int: Int] = [:], inside: [Int: Int] = [:]
      let step = max(1, min(w, h) / 160)
      var y = 0
      while y < h {
        var x = 0
        while x < w {
          let v = Int(base.load(fromByteOffset: y * row + x, as: UInt8.self))
          if v != 0 {
            total[v, default: 0] += 1
            if inner.contains(CGPoint(x: x, y: y)) { inside[v, default: 0] += 1 }
          }
          x += step
        }
        y += step
      }
      let biggest = total.max { $0.value < $1.value }?.key
      for (k, n) in total where Double(inside[k] ?? 0) / Double(n) > 0.85 && n * 20 > (biggest.flatMap { total[$0] } ?? 0) { pick.insert(k) }
      if pick.isEmpty, let c = biggest { pick.insert(c) }
    }
    CVPixelBufferUnlockBaseAddress(mask, .readOnly)
    if pick.isEmpty { pick = obs.allInstances }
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
