import AVFoundation
import CoreImage
import Flutter
import UIKit
import Vision
import VisionKit

/// FuelTrack native vision:
///  • recognize      – Apple Vision OCR on a saved photo (optionally inside a region)
///  • scanOdometer   – live odometer scanner (VisionKit DataScanner, iOS 16+): auto close-up focus,
///                     reads continuously and captures automatically once the same number is seen steadily
///  • scanDocument   – Apple document scanner for fuel receipts (edge detection, flattening, sharp focus)
public class FtVisionPlugin: NSObject, FlutterPlugin {
  public static func register(with registrar: FlutterPluginRegistrar) {
    let channel = FlutterMethodChannel(name: "ft_vision", binaryMessenger: registrar.messenger())
    registrar.addMethodCallDelegate(FtVisionPlugin(), channel: channel)
  }

  private var docDelegate: DocDelegate?

  public func handle(_ call: FlutterMethodCall, result: @escaping FlutterResult) {
    let args = call.arguments as? [String: Any] ?? [:]
    switch call.method {
    case "recognize":
      recognize(args, result)
    case "shrink":
      let path = args["path"] as? String ?? ""
      let maxSide = CGFloat(args["maxSide"] as? Int ?? 1600)
      DispatchQueue.global(qos: .utility).async {
        let out = FtVisionPlugin.shrink(path, maxSide: maxSide) ?? path
        DispatchQueue.main.async { result(out) }
      }
    case "scannerSupported", "scanOdometer", "scanDocument":
      // VisionKit / UIKit must be used on the main thread
      Task { @MainActor in self.handleUI(call.method, args, result) }
    default:
      result(FlutterMethodNotImplemented)
    }
  }

  @MainActor
  private func handleUI(_ method: String, _ args: [String: Any], _ result: @escaping FlutterResult) {
    switch method {
    case "scannerSupported":
      if #available(iOS 16.0, *) {
        result(DataScannerViewController.isSupported && DataScannerViewController.isAvailable)
      } else {
        result(false)
      }
    case "scanOdometer":
      guard #available(iOS 16.0, *) else { result(nil); return }
      let vc = OdometerScannerController()
      vc.minDigits = args["minDigits"] as? Int ?? 4
      vc.maxDigits = args["maxDigits"] as? Int ?? 7
      vc.lastKm = args["lastKm"] as? Double
      vc.expectedKm = args["expectedKm"] as? Double
      vc.titleText = args["title"] as? String ?? "Odometer"
      vc.completion = { res in result(res) }
      vc.modalPresentationStyle = .fullScreen
      FtVisionPlugin.topController()?.present(vc, animated: true)
    default: // scanDocument
      guard VNDocumentCameraViewController.isSupported else { result(nil); return }
      let vc = VNDocumentCameraViewController()
      let d = DocDelegate { [weak self] path in result(path); self?.docDelegate = nil }
      docDelegate = d
      vc.delegate = d
      FtVisionPlugin.topController()?.present(vc, animated: true)
    }
  }

  // MARK: - OCR on a saved photo

  private func recognize(_ args: [String: Any], _ result: @escaping FlutterResult) {
    guard let path = args["path"] as? String else { result(FlutterError(code: "args", message: "path missing", details: nil)); return }
    let x = args["x"] as? Double ?? 0, y = args["y"] as? Double ?? 0
    let w = args["w"] as? Double ?? 1, h = args["h"] as? Double ?? 1
    DispatchQueue.global(qos: .userInitiated).async {
      guard let image = UIImage(contentsOfFile: path), let cg = FtVisionPlugin.upright(image) else {
        DispatchQueue.main.async { result(FlutterError(code: "image", message: "Could not read the photo", details: nil)) }
        return
      }
      let W = CGFloat(cg.width), H = CGFloat(cg.height)
      let rect = CGRect(x: CGFloat(x) * W, y: CGFloat(y) * H, width: CGFloat(w) * W, height: CGFloat(h) * H)
        .integral.intersection(CGRect(x: 0, y: 0, width: W, height: H))
      let crop = (rect.width > 8 && rect.height > 8) ? (cg.cropping(to: rect) ?? cg) : cg
      let request = VNRecognizeTextRequest()
      request.recognitionLevel = .accurate
      request.usesLanguageCorrection = false
      var out: [[String: Any]] = []
      do {
        try VNImageRequestHandler(cgImage: crop, options: [:]).perform([request])
        for (line, obs) in (request.results ?? []).enumerated() {
          for (rank, cand) in obs.topCandidates(3).enumerated() {
            out.append(["text": cand.string, "confidence": Double(cand.confidence), "rank": rank, "line": line])
          }
        }
      } catch {
        DispatchQueue.main.async { result(FlutterError(code: "vision", message: error.localizedDescription, details: nil)) }
        return
      }
      DispatchQueue.main.async { result(out) }
    }
  }

  /// Reads an odometer photo several ways (normal, high-contrast grey, inverted for light-on-dark LCDs),
  /// on the whole photo and on the centre band where the scanner box was. Returns every text line found.
  static func odometerTexts(_ cg: CGImage) -> [String] {
    let W = CGFloat(cg.width), H = CGFloat(cg.height)
    var crops: [CGImage] = [cg]
    if let band = cg.cropping(to: CGRect(x: W * 0.04, y: H * 0.22, width: W * 0.92, height: H * 0.46).integral) { crops.append(band) }
    var out: [String] = []
    for c in crops {
      for v in variants(c) { out.append(contentsOf: ocr(v)) }
    }
    return out
  }

  static func variants(_ cg: CGImage) -> [CGImage] {
    var out = [cg]
    let ctx = CIContext(options: nil)
    let base = CIImage(cgImage: cg)
    guard let f = CIFilter(name: "CIColorControls") else { return out }
    f.setValue(base, forKey: kCIInputImageKey)
    f.setValue(0.0, forKey: kCIInputSaturationKey)
    f.setValue(1.9, forKey: kCIInputContrastKey)
    guard let grey = f.outputImage, let g = ctx.createCGImage(grey, from: grey.extent) else { return out }
    out.append(g)
    if let inv = CIFilter(name: "CIColorInvert") {
      inv.setValue(grey, forKey: kCIInputImageKey)
      if let io = inv.outputImage, let i = ctx.createCGImage(io, from: io.extent) { out.append(i) }
    }
    return out
  }

  static func ocr(_ cg: CGImage) -> [String] {
    let request = VNRecognizeTextRequest()
    request.recognitionLevel = .accurate
    request.usesLanguageCorrection = false
    request.minimumTextHeight = 0.015
    do { try VNImageRequestHandler(cgImage: cg, options: [:]).perform([request]) } catch { return [] }
    var out: [String] = []
    for obs in request.results ?? [] {
      for cand in obs.topCandidates(2) { out.append(cand.string) }
    }
    return out
  }

  static func upright(_ img: UIImage) -> CGImage? {
    if img.imageOrientation == .up { return img.cgImage }
    let format = UIGraphicsImageRendererFormat()
    format.scale = img.scale
    return UIGraphicsImageRenderer(size: img.size, format: format).image { _ in img.draw(in: CGRect(origin: .zero, size: img.size)) }.cgImage
  }

  /// Smaller copy of a photo for sending to the office (the original stays on the phone).
  /// Returns nil when the photo is already small.
  static func shrink(_ path: String, maxSide: CGFloat) -> String? {
    let size = (try? FileManager.default.attributesOfItem(atPath: path)[.size] as? NSNumber)?.intValue ?? 0
    guard size > 600_000, let img = UIImage(contentsOfFile: path) else { return nil }
    let longest = max(img.size.width, img.size.height)
    let scale = min(1, maxSide / longest)
    let target = CGSize(width: (img.size.width * scale).rounded(), height: (img.size.height * scale).rounded())
    let format = UIGraphicsImageRendererFormat()
    format.scale = 1
    let small = UIGraphicsImageRenderer(size: target, format: format).image { _ in img.draw(in: CGRect(origin: .zero, size: target)) }
    guard let data = small.jpegData(compressionQuality: 0.72) else { return nil }
    let url = FileManager.default.temporaryDirectory.appendingPathComponent("up-\(UUID().uuidString).jpg")
    do { try data.write(to: url); return url.path } catch { return nil }
  }

  static func savePhoto(_ img: UIImage, prefix: String) -> String? {
    guard let data = img.jpegData(compressionQuality: 0.85) else { return nil }
    let dir = FileManager.default.urls(for: .documentDirectory, in: .userDomainMask)[0].appendingPathComponent("photos", isDirectory: true)
    try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    let url = dir.appendingPathComponent("\(prefix)-\(Int(Date().timeIntervalSince1970 * 1000)).jpg")
    do { try data.write(to: url); return url.path } catch { return nil }
  }

  @MainActor
  static func topController() -> UIViewController? {
    let window = UIApplication.shared.connectedScenes
      .compactMap { $0 as? UIWindowScene }
      .flatMap { $0.windows }
      .first { $0.isKeyWindow }
    var top = window?.rootViewController
    while let p = top?.presentedViewController { top = p }
    return top
  }
}

// MARK: - Receipt scanner (VisionKit document camera)

class DocDelegate: NSObject, VNDocumentCameraViewControllerDelegate {
  let done: (String?) -> Void
  init(_ done: @escaping (String?) -> Void) { self.done = done }

  func documentCameraViewController(_ controller: VNDocumentCameraViewController, didFinishWith scan: VNDocumentCameraScan) {
    let path = scan.pageCount > 0 ? FtVisionPlugin.savePhoto(scan.imageOfPage(at: 0), prefix: "receipt") : nil
    controller.dismiss(animated: true) { self.done(path) }
  }
  func documentCameraViewControllerDidCancel(_ controller: VNDocumentCameraViewController) {
    controller.dismiss(animated: true) { self.done(nil) }
  }
  func documentCameraViewController(_ controller: VNDocumentCameraViewController, didFailWithError error: Error) {
    controller.dismiss(animated: true) { self.done(nil) }
  }
}

// MARK: - Live odometer scanner (VisionKit DataScanner, iOS 16+)

@available(iOS 16.0, *)
class OdometerScannerController: UIViewController, DataScannerViewControllerDelegate {
  var minDigits = 4, maxDigits = 7
  var lastKm: Double?
  var expectedKm: Double?
  var titleText = "Odometer"
  var completion: (([String: Any]?) -> Void)?

  private var scanner: DataScannerViewController!
  private let box = UIView()
  private let valueLabel = UILabel()
  private let hintLabel = UILabel()
  private let useButton = UIButton(type: .system)
  private var picks: [(Date, String?)] = []
  private var leader: String?
  private var latestTexts: [String] = []
  private var current: String?
  private var finished = false
  private var torchOn = false

  override func viewDidLoad() {
    super.viewDidLoad()
    view.backgroundColor = .black
    scanner = DataScannerViewController(
      recognizedDataTypes: [.text()],
      qualityLevel: .accurate,
      recognizesMultipleItems: true,
      isHighFrameRateTrackingEnabled: true,
      isPinchToZoomEnabled: true,
      isGuidanceEnabled: false,
      isHighlightingEnabled: false)
    scanner.delegate = self
    addChild(scanner)
    scanner.view.frame = view.bounds
    scanner.view.autoresizingMask = [.flexibleWidth, .flexibleHeight]
    view.addSubview(scanner.view)
    scanner.didMove(toParent: self)
    buildOverlay()
  }

  override func viewDidAppear(_ animated: Bool) {
    super.viewDidAppear(animated)
    scanner.regionOfInterest = box.frame
    try? scanner.startScanning()
  }

  override func viewDidLayoutSubviews() {
    super.viewDidLayoutSubviews()
    if scanner?.isScanning == true { scanner.regionOfInterest = box.frame }
  }

  private func buildOverlay() {
    let blue = UIColor(red: 0.22, green: 0.74, blue: 0.97, alpha: 1)
    box.layer.borderColor = blue.cgColor
    box.layer.borderWidth = 3
    box.layer.cornerRadius = 14
    box.isUserInteractionEnabled = false
    box.translatesAutoresizingMaskIntoConstraints = false
    view.addSubview(box)

    let title = UILabel()
    title.text = titleText
    title.textColor = .white
    title.font = .systemFont(ofSize: 18, weight: .bold)

    let cancel = UIButton(type: .system)
    cancel.setTitle("Cancel", for: .normal)
    cancel.tintColor = .white
    cancel.titleLabel?.font = .systemFont(ofSize: 17, weight: .semibold)
    cancel.addTarget(self, action: #selector(onCancel), for: .touchUpInside)

    let torch = UIButton(type: .system)
    torch.setImage(UIImage(systemName: "flashlight.off.fill"), for: .normal)
    torch.tintColor = .white
    torch.addTarget(self, action: #selector(onTorch(_:)), for: .touchUpInside)

    hintLabel.text = "Point at the odometer and keep the numbers inside the box"
    hintLabel.textColor = .white
    hintLabel.numberOfLines = 2
    hintLabel.textAlignment = .center
    hintLabel.font = .systemFont(ofSize: 15, weight: .medium)

    valueLabel.text = " "
    valueLabel.textColor = .white
    valueLabel.textAlignment = .center
    valueLabel.font = .monospacedDigitSystemFont(ofSize: 40, weight: .bold)

    useButton.setTitle("Take photo", for: .normal)
    useButton.backgroundColor = blue
    useButton.tintColor = .white
    useButton.titleLabel?.font = .systemFont(ofSize: 18, weight: .semibold)
    useButton.layer.cornerRadius = 14
    useButton.addTarget(self, action: #selector(onUse), for: .touchUpInside)

    let type = UIButton(type: .system)
    type.setTitle("Can't read it? Type the number", for: .normal)
    type.tintColor = UIColor(white: 1, alpha: 0.8)
    type.addTarget(self, action: #selector(onManual), for: .touchUpInside)

    let panel = UIView()
    panel.backgroundColor = UIColor(white: 0, alpha: 0.55)

    for v in [panel, title, cancel, torch, hintLabel, valueLabel, useButton, type] as [UIView] {
      v.translatesAutoresizingMaskIntoConstraints = false
      view.addSubview(v)
    }
    let g = view.safeAreaLayoutGuide
    NSLayoutConstraint.activate([
      cancel.topAnchor.constraint(equalTo: g.topAnchor, constant: 8),
      cancel.leadingAnchor.constraint(equalTo: g.leadingAnchor, constant: 16),
      title.centerYAnchor.constraint(equalTo: cancel.centerYAnchor),
      title.centerXAnchor.constraint(equalTo: view.centerXAnchor),
      torch.centerYAnchor.constraint(equalTo: cancel.centerYAnchor),
      torch.trailingAnchor.constraint(equalTo: g.trailingAnchor, constant: -16),

      box.centerXAnchor.constraint(equalTo: view.centerXAnchor),
      box.centerYAnchor.constraint(equalTo: view.centerYAnchor, constant: -60),
      box.widthAnchor.constraint(equalTo: view.widthAnchor, multiplier: 0.84),
      box.heightAnchor.constraint(equalToConstant: 120),

      hintLabel.topAnchor.constraint(equalTo: box.bottomAnchor, constant: 14),
      hintLabel.leadingAnchor.constraint(equalTo: g.leadingAnchor, constant: 24),
      hintLabel.trailingAnchor.constraint(equalTo: g.trailingAnchor, constant: -24),

      panel.leadingAnchor.constraint(equalTo: view.leadingAnchor),
      panel.trailingAnchor.constraint(equalTo: view.trailingAnchor),
      panel.bottomAnchor.constraint(equalTo: view.bottomAnchor),
      panel.topAnchor.constraint(equalTo: valueLabel.topAnchor, constant: -16),

      type.bottomAnchor.constraint(equalTo: g.bottomAnchor, constant: -8),
      type.centerXAnchor.constraint(equalTo: view.centerXAnchor),
      useButton.bottomAnchor.constraint(equalTo: type.topAnchor, constant: -8),
      useButton.leadingAnchor.constraint(equalTo: g.leadingAnchor, constant: 24),
      useButton.trailingAnchor.constraint(equalTo: g.trailingAnchor, constant: -24),
      useButton.heightAnchor.constraint(equalToConstant: 54),
      valueLabel.bottomAnchor.constraint(equalTo: useButton.topAnchor, constant: -10),
      valueLabel.leadingAnchor.constraint(equalTo: g.leadingAnchor, constant: 16),
      valueLabel.trailingAnchor.constraint(equalTo: g.trailingAnchor, constant: -16),
    ])
  }

  // MARK: reading

  func dataScanner(_ dataScanner: DataScannerViewController, didAdd addedItems: [RecognizedItem], allItems: [RecognizedItem]) { process(allItems) }
  func dataScanner(_ dataScanner: DataScannerViewController, didUpdate updatedItems: [RecognizedItem], allItems: [RecognizedItem]) { process(allItems) }
  func dataScanner(_ dataScanner: DataScannerViewController, didRemove removedItems: [RecognizedItem], allItems: [RecognizedItem]) { process(allItems) }

  private func process(_ items: [RecognizedItem]) {
    guard !finished else { return }
    var texts: [String] = []
    for item in items {
      if case .text(let t) = item { texts.append(t.transcript) }
    }
    latestTexts = texts
    // Vote over the last 2 seconds: one bad frame no longer resets the reading
    let now = Date()
    picks.append((now, pick(texts)))
    picks.removeAll { now.timeIntervalSince($0.0) > 2.0 }
    let valid = picks.compactMap { $0.1 }
    let counts = Dictionary(grouping: valid, by: { $0 }).mapValues { $0.count }
    guard let top = counts.max(by: { $0.value < $1.value }) else {
      if picks.count > 6 { leader = nil; current = nil; valueLabel.text = " "; useButton.setTitle("Take photo", for: .normal) }
      hintLabel.text = texts.isEmpty ? "Point at the odometer and keep the numbers inside the box" : "Move closer to the odometer numbers"
      return
    }
    if top.key != leader {
      leader = top.key
      current = top.key
      valueLabel.text = top.key + " km"
      useButton.setTitle("Use \(top.key)", for: .normal)
    }
    hintLabel.text = "Hold steady…"
    // Clear winner seen several times → capture automatically
    if top.value >= 4 && Double(top.value) >= Double(valid.count) * 0.6 {
      finish(value: top.key, steady: true)
    }
  }

  /// Picks the odometer from everything recognised in the box: ignores trip meters (decimals),
  /// fixes O→0 / S→5 / B→8 / I→1, requires the right number of digits, never below the last reading,
  /// and prefers the value closest to what is expected.
  private func pick(_ texts: [String]) -> String? {
    var candidates: [String] = []
    for raw in texts {
      var t = raw.uppercased()
      for unit in ["KM", "ODO", "TOTAL", "MI"] { t = t.replacingOccurrences(of: unit, with: " ") }
      if t.range(of: #"\d[.,]\d\s*$"#, options: .regularExpression) != nil { continue }   // trip meter like 312.4
      let digits = t.filter { $0.isNumber }.count
      let letters = t.filter { $0.isLetter }.count
      if digits == 0 || letters > digits { continue }
      let map: [Character: Character] = ["O": "0", "D": "0", "Q": "0", "I": "1", "L": "1", "|": "1", "S": "5", "B": "8", "Z": "2", "G": "6"]
      var s = ""
      for ch in t {
        if ch.isNumber { s.append(ch) } else if let m = map[ch] { s.append(m) }
      }
      while s.count > minDigits && s.hasPrefix("0") && s.count > maxDigits { s.removeFirst() }
      guard s.count >= minDigits && s.count <= maxDigits, let v = Double(s) else { continue }
      if let last = lastKm, v < last - 1 { continue }
      candidates.append(String(Int(v)))
    }
    if candidates.isEmpty { return nil }
    if let exp = expectedKm {
      return candidates.min { abs(Double($0)! - exp) < abs(Double($1)! - exp) }
    }
    return candidates.max { Double($0)! < Double($1)! }
  }

  // MARK: actions

  /// "Use 084354" when a reading is shown, otherwise "Take photo" (the photo is then read automatically)
  @objc private func onUse() { finish(value: current, steady: false) }
  @objc private func onManual() { finish(value: nil, steady: false, readPhoto: false) }
  @objc private func onCancel() {
    finished = true
    scanner.stopScanning()
    setTorch(false)
    dismiss(animated: true) { self.completion?(nil) }
  }

  @objc private func onTorch(_ sender: UIButton) {
    torchOn.toggle()
    setTorch(torchOn)
    sender.setImage(UIImage(systemName: torchOn ? "flashlight.on.fill" : "flashlight.off.fill"), for: .normal)
  }

  private func setTorch(_ on: Bool) {
    guard let d = AVCaptureDevice.default(for: .video), d.hasTorch else { return }
    try? d.lockForConfiguration()
    d.torchMode = on ? .on : .off
    d.unlockForConfiguration()
  }

  private func finish(value: String?, steady: Bool, readPhoto: Bool = true) {
    guard !finished else { return }
    finished = true
    UINotificationFeedbackGenerator().notificationOccurred(.success)
    hintLabel.text = value == nil ? "Reading the photo…" : "Got it"
    useButton.isEnabled = false
    Task { @MainActor in
      var path: String? = nil
      var photoTexts: [String] = []
      if let img = try? await scanner.capturePhoto() {
        path = FtVisionPlugin.savePhoto(img, prefix: "odometer")
        if readPhoto, let cg = FtVisionPlugin.upright(img) {
          photoTexts = await Task.detached(priority: .userInitiated) { FtVisionPlugin.odometerTexts(cg) }.value
        }
      }
      scanner.stopScanning()
      setTorch(false)
      var finalValue = value
      if finalValue == nil && !photoTexts.isEmpty { finalValue = pick(photoTexts) }
      var res: [String: Any] = ["texts": latestTexts + photoTexts, "steady": steady]
      if let p = path { res["path"] = p }
      if let v = finalValue { res["value"] = v }
      dismiss(animated: true) { self.completion?(res) }
    }
  }
}
