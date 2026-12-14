import AVFoundation
import CoreImage
import Flutter
import UIKit
import Vision
import VisionKit

/// FuelTrack native vision:
///  • recognize      – Apple Vision OCR on a saved photo (optionally inside a region)
///  • scanOdometer   – live odometer scanner (own camera + Vision): reads the box ~5×/s in three image styles,
///                     uses the "km" label to find the odometer, captures once the same number is seen steadily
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
      // Own camera + Vision: works on every iPhone the app supports (iOS 14+)
      result(AVCaptureDevice.default(for: .video) != nil)
    case "scanOdometer":
      let vc = OdometerScannerController()
      vc.minDigits = args["minDigits"] as? Int ?? 4
      vc.maxDigits = args["maxDigits"] as? Int ?? 7
      vc.lastKm = args["lastKm"] as? Double
      vc.expectedKm = args["expectedKm"] as? Double
      vc.titleText = args["title"] as? String ?? "Odometer"
      vc.arabic = (args["lang"] as? String) == "ar"
      vc.style = args["style"] as? String ?? ""
      vc.completion = { res in result(res) }
      vc.modalPresentationStyle = .fullScreen
      AVCaptureDevice.requestAccess(for: .video) { granted in
        DispatchQueue.main.async {
          if granted { FtVisionPlugin.topController()?.present(vc, animated: true) }
          else { result(FlutterError(code: "camera", message: "Camera access is off. Open iPhone Settings → FuelTrack → Camera.", details: nil)) }
        }
      }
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

// MARK: - Odometer number picking (shared by the live scanner and "Take photo")

/// One line of text Vision found, with its alternatives and where it is (0..1, Vision coordinates).
struct OdoObs {
  let texts: [String]
  let conf: Float
  let box: CGRect
}

enum OdoParse {
  private static let unitRe = try! NSRegularExpression(pattern: "(?i)(^|[^A-Z])(KM|KMS|MI|MILES|ODO)(?![A-Z/])")
  private static let speedRe = try! NSRegularExpression(pattern: "(?i)(KM\\s*/\\s*H|KMH|MPH|KM/L|L/100|/H)")
  private static let rejectRe = try! NSRegularExpression(pattern: "(?i)(TRIP|RANGE|AVG|AVE|DTE|RANGE|FUEL|TEMP|°|%|:|ECO)")
  private static let fixes: [Character: Character] = ["O": "0", "D": "0", "Q": "0", "U": "0", "I": "1", "L": "1", "|": "1", "!": "1",
                                                       "S": "5", "B": "8", "Z": "2", "G": "6", "T": "7"]

  static func has(_ re: NSRegularExpression, _ s: String) -> Bool {
    re.firstMatch(in: s, range: NSRange(s.startIndex..., in: s)) != nil
  }

  /// Numbers in one piece of text that could be the odometer. Returns (value, unit written next to it).
  static func numbers(_ raw: String, minDigits: Int, maxDigits: Int) -> [(Int, Bool)] {
    var t = raw.uppercased()
    if has(speedRe, t) || has(rejectRe, t) { return [] }          // speed, trip meter, range, clock, temperature…
    let withUnit = has(unitRe, t)
    for w in ["ODOMETER", "ODO", "TOTAL", "KMS", "KM", "MILES", "MI"] { t = t.replacingOccurrences(of: w, with: " ") }
    // LCD digits are often read with gaps ("84 354"): join digits split by single spaces
    t = t.replacingOccurrences(of: "(?<=[0-9]) (?=[0-9])", with: "", options: .regularExpression)
    // look-alike letters only between / next to digits
    var chars = Array(t)
    for k in 0..<chars.count {
      guard let f = fixes[chars[k]] else { continue }
      let prevDigit = k > 0 && chars[k - 1].isNumber
      let nextDigit = k + 1 < chars.count && chars[k + 1].isNumber
      if prevDigit || nextDigit { chars[k] = f }
    }
    t = String(chars)
    var out: [(Int, Bool)] = []
    let re = try! NSRegularExpression(pattern: "[0-9]+(?:[.,][0-9]+)?")
    for m in re.matches(in: t, range: NSRange(t.startIndex..., in: t)) {
      guard let r = Range(m.range, in: t) else { continue }
      var n = String(t[r])
      if let sep = n.firstIndex(where: { $0 == "." || $0 == "," }) {
        let tail = n[n.index(after: sep)...]
        if tail.count == 3 { n = n.replacingOccurrences(of: ",", with: "").replacingOccurrences(of: ".", with: "") }  // 84,354
        else { continue }                                                                                              // 312.4 = trip meter
      }
      var digits = n
      while digits.count > maxDigits && digits.hasPrefix("0") { digits.removeFirst() }
      guard digits.count >= minDigits, digits.count <= maxDigits, let v = Int(digits) else { continue }
      out.append((v, withUnit))
    }
    return out
  }

  /// Scores every possible odometer value in one frame. Higher = more likely.
  /// How far the reading may be from "last reading + GPS km": GPS is off by a share of the trip, not of the odometer.
  static func tolerance(expected e: Double, lastKm: Double?) -> Double {
    guard let last = lastKm, last > 0, e >= last else { return 30 }
    return max(15, (e - last) * 0.2)
  }

  /// Digits that 7-segment LCDs and worn drums are commonly misread as each other.
  private static let lookAlike: [Character: [Character]] = ["1": ["7"], "7": ["1"], "0": ["8"], "8": ["0", "6", "9", "3"], "6": ["5", "8"], "5": ["6"], "9": ["8"], "3": ["8"]]

  /// Readings that differ by one look-alike digit (e.g. 84374 ↔ 84314), used only to match the expected value.
  static func oneDigitRepairs(_ v: Int) -> [Int] {
    let chars = Array(String(v))
    var out: [Int] = []
    for (k, c) in chars.enumerated() { for alt in lookAlike[c] ?? [] { var x = chars; x[k] = alt; if let n = Int(String(x)) { out.append(n) } } }
    return out
  }

  static func score(_ obs: [OdoObs], minDigits: Int, maxDigits: Int, lastKm: Double?, expected: Double?, style: String = "") -> [Int: Double] {
    let unitBoxes = obs.filter { o in o.texts.prefix(2).contains { has(unitRe, $0.uppercased()) && !has(speedRe, $0) } }.map { $0.box }
    var best: [Int: Double] = [:]
    for o in obs {
      for (rank, text) in o.texts.prefix(3).enumerated() {
        let w = [1.0, 0.6, 0.4][rank]
        var found: [(Int, Bool, Double)] = []          // value, unit beside it, penalty
        for (v, withUnit) in numbers(text, minDigits: minDigits, maxDigits: maxDigits + (style == "Mechanical" ? 1 : 0)) {
          found.append((v, withUnit, 0))
          // Rolling drums: the right-most (coloured) drum is tenths – also try the number without it
          if style == "Mechanical" && v >= 10 { found.append((v / 10, withUnit, 0.15)) }
        }
        // 7-segment / worn digit repair: only to land on the value the trip GPS expects
        if let e = expected {
          let tol = OdoParse.tolerance(expected: e, lastKm: lastKm)
          for (v, u, _) in found where abs(Double(v) - e) > tol {
            for r in oneDigitRepairs(v) where abs(Double(r) - e) <= tol { found.append((r, u, 0.35)) }
          }
        }
        for (v, withUnit, penalty) in found {
          let dv = Double(v)
          if let last = lastKm, last > 0 {
            if dv < last - 1 { continue }                       // an odometer never goes back
            if dv > last + 20000 { continue }                   // not plausible since the last reading
          }
          var s = Double(o.conf) * w
          if withUnit { s += 1.0 }
          // "km" written as a separate piece just right of (or under) the number
          if !withUnit && unitBoxes.contains(where: { u in
            let vOverlap = min(u.maxY, o.box.maxY) - max(u.minY, o.box.minY)
            let beside = vOverlap > min(u.height, o.box.height) * 0.4 && u.minX >= o.box.maxX - 0.03 && u.minX <= o.box.maxX + 0.35
            let below = u.maxY <= o.box.minY + 0.02 && u.maxY >= o.box.minY - 0.35 && abs(u.midX - o.box.midX) < 0.3
            return beside || below
          }) { s += 0.8 }
          if let e = expected {
            let tol = OdoParse.tolerance(expected: e, lastKm: lastKm)
            s += max(0, 1 - abs(dv - e) / (tol * 3)) * 1.2
          } else if let last = lastKm, last > 0 {
            s += max(0, 1 - (dv - last) / 3000) * 0.6          // small step from the last reading is most likely
          }
          s += min(Double(o.box.height) * 2, 0.3)               // the odometer is usually the biggest number
          s -= penalty
          if s > best[v] ?? -1 { best[v] = s }
        }
      }
    }
    return best
  }

  /// The display shows a trip meter (TRIP A/B, or only a number with one decimal) instead of the total.
  static func tripShowing(_ obs: [OdoObs]) -> Bool {
    obs.contains { o in
      guard let t = o.texts.first?.uppercased() else { return false }
      return t.contains("TRIP") || t.range(of: #"^\s*[0-9]{1,5}[.,][0-9]\s*(KM|MI)?\s*$"#, options: .regularExpression) != nil
    }
  }

  /// "mi" / "miles" beside the number: this car counts in miles.
  static func showsMiles(_ obs: [OdoObs]) -> Bool {
    obs.contains { o in
      guard let t = o.texts.first?.uppercased() else { return false }
      return t.range(of: #"[0-9 ]\s*(MI|MILES)\b"#, options: .regularExpression) != nil && !t.contains("MIN")
    }
  }

  /// Text lines in an image (any orientation already upright).
  static func observe(_ cg: CGImage, fast: Bool = false) -> [OdoObs] {
    let request = VNRecognizeTextRequest()
    request.recognitionLevel = fast ? .fast : .accurate
    request.usesLanguageCorrection = false
    request.recognitionLanguages = ["en-US"]
    do { try VNImageRequestHandler(cgImage: cg, options: [:]).perform([request]) } catch { return [] }
    return (request.results ?? []).map { o in
      let c = o.topCandidates(3)
      return OdoObs(texts: c.map { $0.string }, conf: c.first?.confidence ?? 0, box: o.boundingBox)
    }
  }

  /// Fast path: read straight from the camera buffer, only inside [roi] (0..1, origin bottom-left). No copying.
  static func observe(buffer: CVPixelBuffer, roi: CGRect) -> [OdoObs] {
    let request = VNRecognizeTextRequest()
    request.recognitionLevel = .accurate
    request.usesLanguageCorrection = false
    request.recognitionLanguages = ["en-US"]
    request.minimumTextHeight = 0.03
    request.regionOfInterest = roi
    do { try VNImageRequestHandler(cvPixelBuffer: buffer, orientation: .up, options: [:]).perform([request]) } catch { return [] }
    return (request.results ?? []).map { o in
      let c = o.topCandidates(3)
      return OdoObs(texts: c.map { $0.string }, conf: c.first?.confidence ?? 0, box: o.boundingBox)
    }
  }

  static let ci = CIContext(options: [.useSoftwareRenderer: false])

  /// The three ways a crop is read: as is, grey high-contrast, and inverted (light digits on a dark display).
  static func variant(_ img: CIImage, _ k: Int) -> CGImage? {
    var out = img
    if k > 0 {
      out = out.applyingFilter("CIColorControls", parameters: [kCIInputSaturationKey: 0.0, kCIInputContrastKey: 1.8, kCIInputBrightnessKey: 0.05])
      if k == 2 { out = out.applyingFilter("CIColorInvert") }
    }
    return ci.createCGImage(out, from: out.extent)
  }

  /// Upright crop of [rect] (CI coordinates), enlarged when small so the digits are big enough to read.
  static func crop(_ img: CIImage, _ rect: CGRect) -> CIImage {
    let r = rect.intersection(img.extent)
    var c = img.cropped(to: r).transformed(by: CGAffineTransform(translationX: -r.minX, y: -r.minY))
    if r.width < 1100 && r.width > 10 {
      let k = min(2.5, 1100 / r.width)
      c = c.transformed(by: CGAffineTransform(scaleX: k, y: k))
    }
    return c
  }

  /// Every way of reading one still image: three variants × (box area, whole image). Used by "Take photo".
  static func readStill(_ img: CIImage, box: CGRect?) -> [OdoObs] {
    var areas: [CIImage] = []
    if let b = box { areas.append(crop(img, b)) }
    areas.append(crop(img, img.extent))
    var all: [OdoObs] = []
    for a in areas { for k in 0..<3 { if let cg = variant(a, k) { all += observe(cg) } } }
    return all
  }
}

// MARK: - Live odometer scanner (own camera + Apple Vision, iOS 14+)

/// Reads the box about 5 times a second, alternating normal / high-contrast / inverted images,
/// keeps a short vote and captures as soon as the same number wins a few frames in a row.
class OdometerScannerController: UIViewController, AVCaptureVideoDataOutputSampleBufferDelegate {
  var minDigits = 4, maxDigits = 7
  var lastKm: Double?
  var expectedKm: Double?
  var titleText = "Odometer"
  var arabic = false
  var style = ""                                // DigitalSegment | DigitalTft | Mechanical
  private var tripFrames = 0
  private var missStreak = 0
  private var useInverted = false
  private var lastTop: Int?
  private var streak = 0
  private var hintShownAt = Date.distantPast
  private var hintText = ""
  private var milesSeen = false
  var completion: (([String: Any]?) -> Void)?
  private func L(_ en: String, _ ar: String) -> String { arabic ? ar : en }

  private let session = AVCaptureSession()
  private var device: AVCaptureDevice?
  private var preview: AVCaptureVideoPreviewLayer!
  private let output = AVCaptureVideoDataOutput()
  private let queue = DispatchQueue(label: "ft.odometer", qos: .userInitiated)

  private let box = UIView()
  private let valueLabel = UILabel()
  private let hintLabel = UILabel()
  private let useButton = UIButton(type: .system)

  // touched only on `queue`
  private var busy = false
  private var frameNo = 0
  private var cropRect: CGRect = .zero          // in upright frame pixels (CI coordinates, origin bottom-left)
  private var viewSize: CGSize = .zero          // screen size and box, copied from the main thread
  private var boxFrame: CGRect = .zero
  private var latest: CIImage?
  private var history: [(Date, Int?, Bool)] = [] // (time, top value, unit next to it)
  private var seenTexts: [String] = []
  private var finished = false
  private var torchOn = false
  private var current: Int?
  private var zoomStart: CGFloat = 1

  override var preferredStatusBarStyle: UIStatusBarStyle { .lightContent }

  override func viewDidLoad() {
    super.viewDidLoad()
    view.backgroundColor = .black
    setupCamera()
    buildOverlay()
    view.addGestureRecognizer(UIPinchGestureRecognizer(target: self, action: #selector(onPinch(_:))))
    view.addGestureRecognizer(UITapGestureRecognizer(target: self, action: #selector(onTapFocus(_:))))
  }

  override func viewDidAppear(_ animated: Bool) {
    super.viewDidAppear(animated)
    queue.async { if !self.session.isRunning { self.session.startRunning() } }
  }

  override func viewDidLayoutSubviews() {
    super.viewDidLayoutSubviews()
    preview?.frame = view.bounds
    updateCrop()
    focus(at: CGPoint(x: box.frame.midX, y: box.frame.midY))
  }

  private func setupCamera() {
    let types: [AVCaptureDevice.DeviceType] = [.builtInTripleCamera, .builtInDualWideCamera, .builtInWideAngleCamera]
    guard let d = AVCaptureDevice.DiscoverySession(deviceTypes: types, mediaType: .video, position: .back).devices.first,
          let input = try? AVCaptureDeviceInput(device: d) else { return }
    device = d
    session.beginConfiguration()
    if session.canSetSessionPreset(.hd1920x1080) { session.sessionPreset = .hd1920x1080 }
    if session.canAddInput(input) { session.addInput(input) }
    output.alwaysDiscardsLateVideoFrames = true
    output.videoSettings = [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA]
    output.setSampleBufferDelegate(self, queue: queue)
    if session.canAddOutput(output) { session.addOutput(output) }
    if let c = output.connection(with: .video), c.isVideoOrientationSupported { c.videoOrientation = .portrait }
    session.commitConfiguration()

    try? d.lockForConfiguration()
    // Start on the main lens slightly zoomed in; the phone switches to macro by itself when held close
    let switchOver = (d.virtualDeviceSwitchOverVideoZoomFactors.first?.doubleValue).map { CGFloat($0) } ?? 1
    d.videoZoomFactor = min(d.activeFormat.videoMaxZoomFactor, switchOver * 1.3)
    zoomStart = d.videoZoomFactor
    if d.isFocusModeSupported(.continuousAutoFocus) { d.focusMode = .continuousAutoFocus }
    if d.isAutoFocusRangeRestrictionSupported { d.autoFocusRangeRestriction = .near }
    if d.isSmoothAutoFocusSupported { d.isSmoothAutoFocusEnabled = false }
    if d.isExposureModeSupported(.continuousAutoExposure) { d.exposureMode = .continuousAutoExposure }
    d.unlockForConfiguration()

    preview = AVCaptureVideoPreviewLayer(session: session)
    preview.videoGravity = .resizeAspectFill
    preview.frame = view.bounds
    view.layer.addSublayer(preview)
  }

  private func updateCrop() {
    guard preview != nil, box.frame.width > 0 else { return }
    let size = view.bounds.size, frame = box.frame
    queue.async { self.viewSize = size; self.boxFrame = frame; self.cropRect = .zero }
  }

  /// Box on screen → rectangle in the upright camera frame (with a margin). The preview fills the screen (aspect fill).
  private static func crop(for b0: CGRect, view: CGSize, frame: CGSize) -> CGRect {
    let W = view.width, H = view.height, fw = frame.width, fh = frame.height
    let s = max(W / fw, H / fh)
    let offX = (W - fw * s) / 2, offY = (H - fh * s) / 2
    let b = b0.insetBy(dx: -b0.width * 0.06, dy: -b0.height * 0.35)
    let x = (b.minX - offX) / s, yTop = (b.minY - offY) / s
    return CGRect(x: x, y: fh - yTop - b.height / s, width: b.width / s, height: b.height / s)
  }

  private func focus(at p: CGPoint) {
    guard let d = device, let pv = preview else { return }
    let dp = pv.captureDevicePointConverted(fromLayerPoint: p)
    try? d.lockForConfiguration()
    if d.isFocusPointOfInterestSupported { d.focusPointOfInterest = dp; d.focusMode = .continuousAutoFocus }
    if d.isExposurePointOfInterestSupported { d.exposurePointOfInterest = dp; d.exposureMode = .continuousAutoExposure }
    d.unlockForConfiguration()
  }

  @objc private func onTapFocus(_ g: UITapGestureRecognizer) { focus(at: g.location(in: view)) }

  @objc private func onPinch(_ g: UIPinchGestureRecognizer) {
    guard let d = device else { return }
    if g.state == .began { zoomStart = d.videoZoomFactor }
    let z = max(d.minAvailableVideoZoomFactor, min(min(d.activeFormat.videoMaxZoomFactor, 10), zoomStart * g.scale))
    try? d.lockForConfiguration(); d.videoZoomFactor = z; d.unlockForConfiguration()
  }

  // MARK: frames

  func captureOutput(_ output: AVCaptureOutput, didOutput sampleBuffer: CMSampleBuffer, from connection: AVCaptureConnection) {
    guard !finished, !busy, let pb = CMSampleBufferGetImageBuffer(sampleBuffer) else { return }
    let img = CIImage(cvPixelBuffer: pb)
    latest = img
    if cropRect.width <= 10 && boxFrame.width > 0 && viewSize.width > 0 {
      cropRect = OdometerScannerController.crop(for: boxFrame, view: viewSize, frame: img.extent.size)
    }
    guard cropRect.width > 10 else { return }
    busy = true
    frameNo += 1
    let fs = img.extent.size
    let roi = CGRect(x: cropRect.minX / fs.width, y: cropRect.minY / fs.height,
                     width: cropRect.width / fs.width, height: cropRect.height / fs.height)
      .intersection(CGRect(x: 0, y: 0, width: 1, height: 1))
    // Normal image every frame. Every 4th frame (only while nothing is found) try the inverted image –
    // and if that is what reads this display, keep using it.
    let probe = useInverted || (missStreak >= 3 && frameNo % 4 == 0)
    var obs: [OdoObs] = []
    if probe, let cg = OdoParse.variant(OdoParse.crop(img, cropRect), 2) {
      obs = OdoParse.observe(cg)
    } else if roi.width > 0.02 {
      obs = OdoParse.observe(buffer: pb, roi: roi)
    }
    let scores = OdoParse.score(obs, minDigits: minDigits, maxDigits: maxDigits, lastKm: lastKm, expected: expectedKm, style: style)
    let top = scores.max { $0.value < $1.value }
    if top == nil { missStreak += 1 } else { missStreak = 0; if probe { useInverted = true } }
    if OdoParse.showsMiles(obs) { milesSeen = true }
    tripFrames = (top == nil && OdoParse.tripShowing(obs)) ? tripFrames + 1 : 0
    if tripFrames >= 6 {
      hint(L("This is the trip meter. Press the ODO/TRIP button until the total (ODO) shows.",
             "هذا عداد الرحلة. اضغط زر ODO/TRIP حتى يظهر العداد الكلي (ODO)."), important: true)
    }
    var unit = false
    if let tv = top?.key {
      for o in obs {
        guard let first = o.texts.first else { continue }
        for (n, u) in OdoParse.numbers(first, minDigits: minDigits, maxDigits: maxDigits) where n == tv && u { unit = true }
      }
    }
    for o in obs { if let t = o.texts.first, !seenTexts.contains(t) { seenTexts.append(t) } }
    if seenTexts.count > 60 { seenTexts.removeFirst(seenTexts.count - 60) }
    let now = Date()
    history.append((now, top?.key, unit))
    history.removeAll { now.timeIntervalSince($0.0) > 2.5 }
    decide()
    busy = false
  }

  /// Messages stay on screen at least 2.5 s so they can be read (an important one may replace a normal one).
  private func hint(_ text: String, important: Bool = false) {
    let now = Date()
    guard text != hintText, important || now.timeIntervalSince(hintShownAt) > 2.5 else { return }
    hintText = text
    hintShownAt = now
    DispatchQueue.main.async { self.hintLabel.text = text }
  }

  /// Same number in 2 readings in a row → done (about a third of a second). With "km" beside it and
  /// matching last reading + GPS, one clear reading is enough.
  private func decide() {
    let last = history.last
    let v = last?.1
    if let v = v { streak = (v == lastTop) ? streak + 1 : 1 } else { streak = 0 }
    lastTop = v ?? lastTop
    guard let value = v else {
      if tripFrames >= 6 { return }
      hint(seenTexts.isEmpty
           ? L("Point at the odometer and keep the numbers inside the box", "وجّه الكاميرا إلى العداد واجعل الأرقام داخل المربع")
           : L("Move closer so the odometer numbers fill the box", "اقترب حتى تملأ أرقام العداد المربع"))
      return
    }
    var sure = streak >= 2
    if !sure, last?.2 == true, let e = expectedKm, abs(Double(value) - e) <= OdoParse.tolerance(expected: e, lastKm: lastKm) { sure = true }
    DispatchQueue.main.async {
      if self.current != value {
        self.current = value
        self.valueLabel.text = self.L("\(value) km", "\(value) كم")
        self.useButton.setTitle(self.L("Use \(value)", "استخدم \(value)"), for: .normal)
      }
    }
    if sure { DispatchQueue.main.async { self.finish(value: value, steady: true) } }
  }

  // MARK: UI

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
    cancel.setTitle(self.L("Cancel", "إلغاء"), for: .normal)
    cancel.tintColor = .white
    cancel.titleLabel?.font = .systemFont(ofSize: 17, weight: .semibold)
    cancel.addTarget(self, action: #selector(onCancel), for: .touchUpInside)

    let torch = UIButton(type: .system)
    torch.setImage(UIImage(systemName: "flashlight.off.fill"), for: .normal)
    torch.tintColor = .white
    torch.addTarget(self, action: #selector(onTorch(_:)), for: .touchUpInside)

    hintLabel.text = self.L("Point at the odometer and keep the numbers inside the box", "وجّه الكاميرا إلى العداد واجعل الأرقام داخل المربع")
    hintLabel.textColor = .white
    hintLabel.numberOfLines = 2
    hintLabel.textAlignment = .center
    hintLabel.font = .systemFont(ofSize: 15, weight: .medium)
    hintLabel.layer.shadowColor = UIColor.black.cgColor
    hintLabel.layer.shadowOpacity = 0.8
    hintLabel.layer.shadowRadius = 3
    hintLabel.layer.shadowOffset = .zero

    let tip = UILabel()
    tip.text = style == "Mechanical"
      ? self.L("Fit all the number drums in the box (the coloured last drum is tenths, it is ignored). Pinch to zoom, tap to focus.",
               "اجعل كل أسطوانات الأرقام داخل المربع (الأسطوانة الملوّنة الأخيرة هي الأعشار ويتم تجاهلها). قرّب بإصبعين، واضغط للتركيز.")
      : self.L("Show ODO (not TRIP A/B) and include the “km” next to the numbers. Pinch to zoom, tap to focus.",
               "اعرض ODO (وليس TRIP A/B) واجعل «km» بجانب الأرقام. قرّب بإصبعين، واضغط للتركيز.")
    tip.textColor = UIColor(white: 1, alpha: 0.75)
    tip.numberOfLines = 2
    tip.textAlignment = .center
    tip.font = .systemFont(ofSize: 13)

    valueLabel.text = " "
    valueLabel.textColor = .white
    valueLabel.textAlignment = .center
    valueLabel.font = .monospacedDigitSystemFont(ofSize: 40, weight: .bold)

    useButton.setTitle(self.L("Take photo", "التقاط صورة"), for: .normal)
    useButton.backgroundColor = blue
    useButton.tintColor = .white
    useButton.titleLabel?.font = .systemFont(ofSize: 18, weight: .semibold)
    useButton.layer.cornerRadius = 14
    useButton.addTarget(self, action: #selector(onUse), for: .touchUpInside)

    let type = UIButton(type: .system)
    type.setTitle(self.L("Can't read it? Type the number", "لا يمكن قراءته؟ اكتب الرقم"), for: .normal)
    type.tintColor = UIColor(white: 1, alpha: 0.8)
    type.addTarget(self, action: #selector(onManual), for: .touchUpInside)

    let panel = UIView()
    panel.backgroundColor = UIColor(white: 0, alpha: 0.55)

    for v in [panel, title, cancel, torch, hintLabel, tip, valueLabel, useButton, type] as [UIView] {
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
      box.widthAnchor.constraint(equalTo: view.widthAnchor, multiplier: 0.86),
      box.heightAnchor.constraint(equalToConstant: 130),

      hintLabel.topAnchor.constraint(equalTo: box.bottomAnchor, constant: 14),
      hintLabel.leadingAnchor.constraint(equalTo: g.leadingAnchor, constant: 24),
      hintLabel.trailingAnchor.constraint(equalTo: g.trailingAnchor, constant: -24),
      tip.topAnchor.constraint(equalTo: hintLabel.bottomAnchor, constant: 6),
      tip.leadingAnchor.constraint(equalTo: g.leadingAnchor, constant: 24),
      tip.trailingAnchor.constraint(equalTo: g.trailingAnchor, constant: -24),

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

  // MARK: actions

  /// "Use 84354" when a reading is shown, otherwise self.L("Take photo", "التقاط صورة") (the current frame is then read every way possible)
  @objc private func onUse() { finish(value: current, steady: false) }
  @objc private func onManual() { finish(value: nil, steady: false, readPhoto: false) }
  @objc private func onCancel() {
    queue.async { self.finished = true }
    session.stopRunning()
    setTorch(false)
    dismiss(animated: true) { self.completion?(nil) }
  }

  @objc private func onTorch(_ sender: UIButton) {
    torchOn.toggle()
    setTorch(torchOn)
    sender.setImage(UIImage(systemName: torchOn ? "flashlight.on.fill" : "flashlight.off.fill"), for: .normal)
  }

  private func setTorch(_ on: Bool) {
    guard let d = device, d.hasTorch else { return }
    try? d.lockForConfiguration()
    d.torchMode = on ? .on : .off
    d.unlockForConfiguration()
  }

  private var didFinish = false

  private func finish(value: Int?, steady: Bool, readPhoto: Bool = true) {
    guard !didFinish else { return }
    didFinish = true
    UINotificationFeedbackGenerator().notificationOccurred(.success)
    hintLabel.text = value == nil && readPhoto ? self.L("Reading the photo…", "جارٍ قراءة الصورة…") : self.L("Got it", "تم")
    useButton.isEnabled = false
    queue.async {
      self.finished = true
      let frame = self.latest
      let crop = self.cropRect
      var path: String? = nil
      var finalValue = value
      var photoTexts: [String] = []
      if let f = frame, let cg = OdoParse.ci.createCGImage(f, from: f.extent) {
        path = FtVisionPlugin.savePhoto(UIImage(cgImage: cg), prefix: "odometer")
        if finalValue == nil && readPhoto {
          var obs: [OdoObs] = []
          if crop.width > 10 {
            let area = OdoParse.crop(f, crop)
            for k in [0, 2] { if let cg = OdoParse.variant(area, k) { obs += OdoParse.observe(cg) } }
          }
          if obs.isEmpty, let cg = OdoParse.variant(OdoParse.crop(f, f.extent), 0) { obs = OdoParse.observe(cg) }
          photoTexts = obs.compactMap { $0.texts.first }
          let scores = OdoParse.score(obs, minDigits: self.minDigits, maxDigits: self.maxDigits, lastKm: self.lastKm, expected: self.expectedKm, style: self.style)
          if OdoParse.showsMiles(obs) { self.milesSeen = true }
          finalValue = scores.max { $0.value < $1.value }?.key
        }
      }
      var res: [String: Any] = ["texts": self.seenTexts + photoTexts, "steady": steady, "miles": self.milesSeen]
      if let p = path { res["path"] = p }
      if let v = finalValue { res["value"] = String(v) }
      DispatchQueue.main.async {
        self.session.stopRunning()
        self.setTorch(false)
        self.dismiss(animated: true) { self.completion?(res) }
      }
    }
  }
}
