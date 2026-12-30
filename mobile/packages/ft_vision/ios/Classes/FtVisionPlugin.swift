import AVFoundation
import CoreMotion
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
    FtVisionPlugin.channel = channel
    let instance = FtVisionPlugin()
    registrar.addMethodCallDelegate(instance, channel: channel)
    registrar.addApplicationDelegate(instance)   // v0.15: push token
    DutyWake.shared.resume()   // v0.13.52
  }

  private var docDelegate: DocDelegate?
  static var pushResult: FlutterResult?

  // v0.15: Apple gives the push token (or says no, e.g. a build without the push entitlement)
  public func application(_ application: UIApplication, didRegisterForRemoteNotificationsWithDeviceToken deviceToken: Data) {
    let hex = deviceToken.map { String(format: "%02x", $0) }.joined()
    if let r = FtVisionPlugin.pushResult { FtVisionPlugin.pushResult = nil; r(hex) }
  }
  public func application(_ application: UIApplication, didFailToRegisterForRemoteNotificationsWithError error: Error) {
    if let r = FtVisionPlugin.pushResult { FtVisionPlugin.pushResult = nil; r(nil) }
  }
  static var channel: FlutterMethodChannel?

  public func handle(_ call: FlutterMethodCall, result: @escaping FlutterResult) {
    let args = call.arguments as? [String: Any] ?? [:]
    switch call.method {
    case "eta":
      RouteEta.run(fromLat: args["fromLat"] as? Double ?? 0, fromLng: args["fromLng"] as? Double ?? 0,
                   to: args["to"] as? [[String: Any]] ?? [], result: result)
    case "dutyWake":
      DutyWake.shared.set(args["on"] as? Bool ?? false)
      result(DutyWake.shared.permission())
    case "locationPermission":
      result(DutyWake.shared.permission())
    case "motionDrives":   // v0.15: drives from the motion sensor (no location)
      MotionDrives.query(from: Date(timeIntervalSince1970: (args["fromMs"] as? Double ?? 0) / 1000),
                         to: Date(timeIntervalSince1970: (args["toMs"] as? Double ?? Date().timeIntervalSince1970 * 1000) / 1000), result: result)
    case "pushToken":   // v0.15: ask Apple for this phone's push token (only works in a build signed for push, e.g. TestFlight)
      FtVisionPlugin.pushResult = result
      DispatchQueue.main.async { UIApplication.shared.registerForRemoteNotifications() }
      DispatchQueue.main.asyncAfter(deadline: .now() + 10) {
        if let r = FtVisionPlugin.pushResult { FtVisionPlugin.pushResult = nil; r(nil) }
      }
    case "lowPower":   // v0.15: Low Power Mode slows background location
      result(ProcessInfo.processInfo.isLowPowerModeEnabled)
    case "recognize":
      recognize(args, result)
    case "shrink":
      let path = args["path"] as? String ?? ""
      let maxSide = CGFloat(args["maxSide"] as? Int ?? 1600)
      DispatchQueue.global(qos: .utility).async {
        let out = FtVisionPlugin.shrink(path, maxSide: maxSide) ?? path
        DispatchQueue.main.async { result(out) }
      }
    case "cropBox":
      let path = args["path"] as? String ?? ""
      let box = (args["box"] as? [NSNumber] ?? []).map { CGFloat(truncating: $0) }
      DispatchQueue.global(qos: .userInitiated).async {
        let out = FtVisionPlugin.cropBox(path, box)
        DispatchQueue.main.async { result(out) }
      }
    case "appInfo":
      result(FtVisionPlugin.appInfo())
    case "scannerSupported", "scanOdometer", "scanDocument", "scanItems":
      // VisionKit / UIKit must be used on the main thread
      Task { @MainActor in self.handleUI(call.method, args, result) }
    default:
      result(FlutterMethodNotImplemented)
    }
  }

  /// Version, build and — for apps installed with AltStore / Sideloadly — the date the signing runs out
  /// (read from the embedded provisioning profile; after that date iOS will not open the app until it is renewed).
  static func appInfo() -> [String: Any] {
    var out: [String: Any] = [
      "version": Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "",
      "build": Bundle.main.infoDictionary?["CFBundleVersion"] as? String ?? "",
      "bundleId": Bundle.main.bundleIdentifier ?? "",
    ]
    if let url = Bundle.main.url(forResource: "embedded", withExtension: "mobileprovision"),
       let data = try? Data(contentsOf: url) {
      // The profile is a signed container; the property list inside is plain text.
      let text = String(decoding: data, as: UTF8.self)
      if let k = text.range(of: "<key>ExpirationDate</key>"),
         let a = text.range(of: "<date>", range: k.upperBound..<text.endIndex),
         let b = text.range(of: "</date>", range: a.upperBound..<text.endIndex) {
        let raw = String(text[a.upperBound..<b.lowerBound]).trimmingCharacters(in: .whitespacesAndNewlines)
        if ISO8601DateFormatter().date(from: raw) != nil { out["expires"] = raw }
      }
    }
    return out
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
      vc.aiMode = args["ai"] as? Bool ?? false
      vc.completion = { res in result(res) }
      vc.modalPresentationStyle = .fullScreen
      AVCaptureDevice.requestAccess(for: .video) { granted in
        DispatchQueue.main.async {
          if granted { FtVisionPlugin.topController()?.present(vc, animated: true) }
          else { result(FlutterError(code: "camera", message: "Camera access is off. Open iPhone Settings → Tarahum Logistics → Camera.", details: nil)) }
        }
      }
    case "scanItems":
      // v0.13.14: live item camera; each photo is sent to Flutter at once ("itemShot"), the count when closed
      let vc = ItemScannerController()
      vc.baseUrl = args["baseUrl"] as? String ?? ""
      vc.token = args["token"] as? String ?? ""
      vc.arabic = (args["lang"] as? String) == "ar"
      vc.onShot = { info in FtVisionPlugin.channel?.invokeMethod("itemShot", arguments: info) }
      vc.completion = { n in result(n) }
      vc.modalPresentationStyle = .fullScreen
      AVCaptureDevice.requestAccess(for: .video) { granted in
        DispatchQueue.main.async {
          if granted { FtVisionPlugin.topController()?.present(vc, animated: true) }
          else { result(FlutterError(code: "camera", message: "Camera access is off. Open iPhone Settings → Tarahum Logistics → Camera.", details: nil)) }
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
  /// v0.17.55: crops the photo (drawn the right way up) to the odometer number Tarahum AI found:
  /// box = [ymin, xmin, ymax, xmax] on 0..1, with room around the number; small crops are enlarged to 1000 px wide.
  static func cropBox(_ path: String, _ b: [CGFloat]) -> String? {
    guard b.count == 4, let img = UIImage(contentsOfFile: path) else { return nil }
    let W = img.size.width, H = img.size.height
    var x0 = b[1] * W, y0 = b[0] * H, x1 = b[3] * W, y1 = b[2] * H
    let bw = x1 - x0, bh = y1 - y0
    guard bw >= 8, bh >= 4 else { return nil }
    let px = max(bw * 0.25, bh), py = bh * 0.9
    x0 -= px; x1 += px; y0 -= py; y1 += py
    if (x1 - x0) < (y1 - y0) * 2.2 { let add = ((y1 - y0) * 2.2 - (x1 - x0)) / 2; x0 -= add; x1 += add }
    x0 = max(0, x0); y0 = max(0, y0); x1 = min(W, x1); y1 = min(H, y1)
    let cw = x1 - x0, ch = y1 - y0
    guard cw > 2, ch > 2 else { return nil }
    let scale: CGFloat = cw < 1000 ? 1000 / cw : 1
    let target = CGSize(width: (cw * scale).rounded(), height: (ch * scale).rounded())
    let format = UIGraphicsImageRendererFormat()
    format.scale = 1
    let out = UIGraphicsImageRenderer(size: target, format: format).image { _ in
      img.draw(in: CGRect(x: -x0 * scale, y: -y0 * scale, width: W * scale, height: H * scale))
    }
    guard let data = out.jpegData(compressionQuality: 0.9) else { return nil }
    let url = URL(fileURLWithPath: path).deletingLastPathComponent().appendingPathComponent("odometer-\(UUID().uuidString).jpg")
    do { try data.write(to: url); return url.path } catch { return nil }
  }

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
          var s = Double(o.conf) * w
          if !plausible(dv, lastKm: lastKm) { s -= 1.0 }        // lower than the last reading or far above: shown, never auto-taken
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

  /// An odometer never goes back, and cannot jump more than 20,000 km between two readings.
  static func plausible(_ v: Double, lastKm: Double?) -> Bool {
    guard let last = lastKm, last > 0 else { return true }
    return v >= last - 1 && v <= last + 20000
  }

  /// A leading digit missed (e.g. the narrow "1" on rolling odometers): 44969 with the car last at 144,900 → 144969.
  static func restoreLeading(_ v: Int, lastKm: Double?) -> Int? {
    guard let lk = lastKm, lk > 0, v > 0 else { return nil }
    let last = Int(lk), dv = String(v).count
    guard String(last).count > dv else { return nil }
    let base = Int(pow(10.0, Double(dv)))
    for c in [(last / base) * base + v, (last / base + 1) * base + v] where plausible(Double(c), lastKm: lk) { return c }
    return nil
  }

  /// A "km" label in the box (not "km/h" on the speed dial).
  static func showsKm(_ obs: [OdoObs]) -> Bool {
    obs.contains { o in
      guard let t = o.texts.first?.lowercased() else { return false }
      return t.range(of: #"(^|[^a-z])km(?!\s*/\s*h)([^a-z]|$)"#, options: .regularExpression) != nil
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

  /// Keeps only text whose centre lies inside the drawn box. The area read is the box plus a margin
  /// (6% each side, 30% above and below); text that only sits in that margin – stickers, trip meter,
  /// clock, fuel range – is dropped so it can never be taken as the odometer.
  static func insideBox(_ obs: [OdoObs]) -> [OdoObs] {
    let inner = CGRect(x: 0.06 / 1.12, y: 0.3 / 1.6, width: 1.0 / 1.12, height: 1.0 / 1.6)
    return obs.filter { inner.contains(CGPoint(x: $0.box.midX, y: $0.box.midY)) }
  }

  /// LCD segment digits: a 7 whose thin top bar is faint reads as 1. When two readings differ only
  /// in one digit and it is 1 in one and 7 in the other, the 7 is the real digit.
  static func sevenNotOne(_ a: Int, _ b: Int) -> Int? {
    let x = Array(String(a)), y = Array(String(b))
    guard x.count == y.count else { return nil }
    var diff = -1
    for i in 0..<x.count where x[i] != y[i] { if diff >= 0 { return nil }; diff = i }
    guard diff >= 0 else { return nil }
    let pair = Set([x[diff], y[diff]])
    return pair == Set(["1", "7"]) ? (x[diff] == "7" ? a : b) : nil
  }

  /// The part of the frame kept as the odometer photo: the box plus a little around it.
  static func photoRect(_ e: CGRect, _ crop: CGRect) -> CGRect {
    crop.insetBy(dx: -crop.width * 0.06, dy: -crop.height * 0.25).intersection(e)
  }

  /// v0.17.39: finds the odometer number in the photo and crops to it (with room around it), so the
  /// saved picture shows the number big and clear instead of the whole instrument cluster.
  static func tighten(_ cg: CGImage, value: Int?) -> CGImage {
    let W = CGFloat(cg.width), H = CGFloat(cg.height)
    var obs = observe(cg)
    if obs.isEmpty, let inv = variant(CIImage(cgImage: cg), 2) { obs = observe(inv) }
    let want = value.map { String($0) }
    func digits(_ t: String) -> String { t.filter { $0.isNumber } }
    var pick: CGRect? = nil
    if let w = want { pick = obs.first { o in o.texts.contains { digits($0).contains(w) } }?.box }
    if pick == nil {
      // the longest run of digits (4 or more) is the odometer
      pick = obs.filter { o in digits(o.texts.first ?? "").count >= 4 }.max { digits($0.texts.first ?? "").count < digits($1.texts.first ?? "").count }?.box
    }
    guard let b = pick else { return cg }
    // Vision boxes are 0..1 with origin bottom-left; CGImage cropping is top-left
    var r = CGRect(x: b.minX * W, y: (1 - b.maxY) * H, width: b.width * W, height: b.height * H)
    r = r.insetBy(dx: -max(r.width * 0.35, r.height * 1.2), dy: -r.height * 1.1)
    // never narrower than 2.2 : 1 and never tiny
    if r.width < r.height * 2.2 { r = r.insetBy(dx: -(r.height * 2.2 - r.width) / 2, dy: 0) }
    r = r.intersection(CGRect(x: 0, y: 0, width: W, height: H)).integral
    guard r.width > 60, r.height > 24, r.width < W * 0.98 || r.height < H * 0.98 else { return cg }
    return cg.cropping(to: r) ?? cg
  }

  /// Done once when saving: enlarge and make the odometer photo clearer.
  static func enhance(_ cg: CGImage) -> CGImage {
    var out = CIImage(cgImage: cg)
    if out.extent.width < 1400 { let k = 1400 / out.extent.width; out = out.transformed(by: CGAffineTransform(scaleX: k, y: k)) }
    out = out.applyingFilter("CIColorControls", parameters: [kCIInputContrastKey: 1.15, kCIInputBrightnessKey: 0.02])
    out = out.applyingFilter("CISharpenLuminance", parameters: [kCIInputSharpnessKey: 0.5])
    return ci.createCGImage(out, from: out.extent) ?? cg
  }

  /// The odometer photo: the box area (plus a little around it), enlarged and made clearer.
  /// Only the odometer is kept, not the whole dashboard.
  static func photoArea(_ img: CIImage, _ crop: CGRect) -> CIImage {
    let e = img.extent
    let r = crop.insetBy(dx: -crop.width * 0.06, dy: -crop.height * 0.25).intersection(e)
    var out = img.cropped(to: r).transformed(by: CGAffineTransform(translationX: -r.minX, y: -r.minY))
    if r.width < 1400 { let k = 1400 / r.width; out = out.transformed(by: CGAffineTransform(scaleX: k, y: k)) }
    out = out.applyingFilter("CIColorControls", parameters: [kCIInputContrastKey: 1.15, kCIInputSaturationKey: 1.0, kCIInputBrightnessKey: 0.02])
    out = out.applyingFilter("CISharpenLuminance", parameters: [kCIInputSharpnessKey: 0.5])
    return out
  }

  /// How sharp a picture is (edge strength). Used to keep the clearest frame, not a shaky one.
  static func sharpness(_ img: CIImage) -> Double {
    let small = img.transformed(by: CGAffineTransform(scaleX: 0.5, y: 0.5))
    let edges = small.applyingFilter("CIEdges", parameters: [kCIInputIntensityKey: 4.0])
    let avg = edges.applyingFilter("CIAreaAverage", parameters: [kCIInputExtentKey: CIVector(cgRect: edges.extent)])
    var px = [UInt8](repeating: 0, count: 4)
    ci.render(avg, toBitmap: &px, rowBytes: 4, bounds: CGRect(x: 0, y: 0, width: 1, height: 1), format: .RGBA8, colorSpace: nil)
    return Double(px[0]) + Double(px[1]) + Double(px[2])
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

/// Reads the box several times a second and shows what it reads. Captures by itself once the same
/// plausible number is read twice in a row; the driver can also tap the number at any time.
class OdometerScannerController: UIViewController, AVCaptureVideoDataOutputSampleBufferDelegate, AVCapturePhotoCaptureDelegate, UIGestureRecognizerDelegate {
  var minDigits = 4, maxDigits = 7
  var lastKm: Double?
  var expectedKm: Double?
  var titleText = "Odometer"
  var arabic = false
  var style = ""                                // DigitalSegment | DigitalTft | Mechanical
  /// v0.17.40: one tap - the driver points and taps; the full photo goes to Tarahum AI, which finds and reads the ODO
  var aiMode = false
  var completion: (([String: Any]?) -> Void)?
  private func L(_ en: String, _ ar: String) -> String { arabic ? ar : en }

  // camera
  private let session = AVCaptureSession()
  private var device: AVCaptureDevice?
  private var preview: AVCaptureVideoPreviewLayer?
  private let output = AVCaptureVideoDataOutput()
  /// v0.17.39: a real full-resolution photo (multi-frame, stabilised) is taken for the odometer picture - not a video frame
  private let photoOut = AVCapturePhotoOutput()
  private var frameSize: CGSize = .zero
  private var stillValue: (value: Int?, steady: Bool, readPhoto: Bool)?
  private let queue = DispatchQueue(label: "ft.odometer", qos: .userInitiated)

  // screen
  private let box = UIView()
  private let dim = CAShapeLayer()
  private let corners = CAShapeLayer()
  private let statusPill = UIVisualEffectView(effect: UIBlurEffect(style: .systemThinMaterialDark))
  private let statusLabel = UILabel()
  private let readingCard = UIVisualEffectView(effect: UIBlurEffect(style: .systemThinMaterialDark))
  private let valueLabel = UILabel()
  private let seeingLabel = UILabel()
  private let useButton = UIButton(type: .system)
  private let shutter = UIButton(type: .custom)
  private let typeButton = UIButton(type: .system)
  private let torchButton = UIButton(type: .system)
  private let blue = UIColor(red: 0.22, green: 0.62, blue: 1.0, alpha: 1)
  private let green = UIColor(red: 0.13, green: 0.78, blue: 0.45, alpha: 1)

  // reading state (touched only on `queue`)
  private var busy = false
  private var frameNo = 0
  private var cropRect: CGRect = .zero          // upright frame pixels, origin bottom-left
  private var viewSize: CGSize = .zero
  private var boxFrame: CGRect = .zero
  private var latest: CIImage?
  /// A copy of the exact camera frame the current reading came from (camera buffers are reused, so it is copied at once)
  private var readFrame: CGImage?
  private var manual = false
  private var readValue: Int?
  /// Set when capture was pressed with no matching reading: the next camera frame is copied and used
  private var pending: (value: Int?, steady: Bool, readPhoto: Bool)?
  private var readMotion: Double = 99
  private let motion = CMMotionManager()
  /// How much the phone is turning right now (rad/s). Low = held still = sharp photo.
  private var shake: Double {
    guard let r = motion.gyroData?.rotationRate else { return 0 }
    return (r.x * r.x + r.y * r.y + r.z * r.z).squareRoot()
  }
  private let stillEnough = 0.35
  private var closed = false
  private var result: [String: Any]?
  private var seenTexts: [String] = []
  private var finished = false
  private var didFinishQ = false                // queue copy of didFinish (for the status text)
  private var emptyFrames = 0                   // frames where Vision found no text at all in the box
  private var useCropPath = false               // backup reading method (copy + enlarge the box)
  private var missStreak = 0
  private var useInverted = false
  private var tripFrames = 0
  private var milesSeen = false
  private var lastTop: Int?
  private var streak = 0
  /// The last few readings: a number seen twice among them is captured (a blurry frame in between doesn't reset it)
  private var recent: [Int?] = []
  private var statusAt = Date.distantPast
  private var statusText = ""

  // main thread
  private var current: Int?
  private var didFinish = false
  private var torchOn = false
  private var zoomStart: CGFloat = 1

  override var preferredStatusBarStyle: UIStatusBarStyle { .lightContent }

  override func viewDidLoad() {
    super.viewDidLoad()
    view.backgroundColor = .black
    setupCamera()
    buildScreen()
    let pinch = UIPinchGestureRecognizer(target: self, action: #selector(onPinch(_:)))
    let tap = UITapGestureRecognizer(target: self, action: #selector(onTapFocus(_:)))
    for gr in [pinch, tap] as [UIGestureRecognizer] {
      gr.delegate = self
      gr.cancelsTouchesInView = false        // never swallow taps meant for the buttons
      view.addGestureRecognizer(gr)
    }
  }

  /// Tap-to-focus and pinch only on the camera picture, never on the buttons or the bottom card.
  func gestureRecognizer(_ g: UIGestureRecognizer, shouldReceive touch: UITouch) -> Bool {
    guard let v = touch.view else { return true }
    if v is UIControl { return false }
    if v.isDescendant(of: readingCard) || v.isDescendant(of: statusPill) { return false }
    return true
  }

  override func viewDidAppear(_ animated: Bool) {
    super.viewDidAppear(animated)
    UIApplication.shared.isIdleTimerDisabled = true   // v0.13.34: the screen stays on while reading the odometer
    if motion.isGyroAvailable { motion.gyroUpdateInterval = 1.0 / 30; motion.startGyroUpdates() }
    queue.async { if !self.session.isRunning { self.session.startRunning() } }
  }

  override func viewDidLayoutSubviews() {
    super.viewDidLayoutSubviews()
    preview?.frame = view.bounds
    // dark surround with a clear window over the box
    let path = UIBezierPath(rect: view.bounds)
    path.append(UIBezierPath(roundedRect: box.frame, cornerRadius: 18))
    dim.path = path.cgPath
    dim.frame = view.bounds
    corners.frame = box.frame
    corners.path = cornerPath(box.bounds).cgPath
    let size = view.bounds.size, frame = box.frame
    queue.async { self.viewSize = size; self.boxFrame = frame; self.cropRect = .zero }
    focus(at: CGPoint(x: box.frame.midX, y: box.frame.midY))
  }

  private func cornerPath(_ r: CGRect) -> UIBezierPath {
    let p = UIBezierPath(), l: CGFloat = 28, k: CGFloat = 18
    p.move(to: CGPoint(x: r.minX, y: r.minY + l)); p.addLine(to: CGPoint(x: r.minX, y: r.minY + k))
    p.addQuadCurve(to: CGPoint(x: r.minX + k, y: r.minY), controlPoint: CGPoint(x: r.minX, y: r.minY)); p.addLine(to: CGPoint(x: r.minX + l, y: r.minY))
    p.move(to: CGPoint(x: r.maxX - l, y: r.minY)); p.addLine(to: CGPoint(x: r.maxX - k, y: r.minY))
    p.addQuadCurve(to: CGPoint(x: r.maxX, y: r.minY + k), controlPoint: CGPoint(x: r.maxX, y: r.minY)); p.addLine(to: CGPoint(x: r.maxX, y: r.minY + l))
    p.move(to: CGPoint(x: r.maxX, y: r.maxY - l)); p.addLine(to: CGPoint(x: r.maxX, y: r.maxY - k))
    p.addQuadCurve(to: CGPoint(x: r.maxX - k, y: r.maxY), controlPoint: CGPoint(x: r.maxX, y: r.maxY)); p.addLine(to: CGPoint(x: r.maxX - l, y: r.maxY))
    p.move(to: CGPoint(x: r.minX + l, y: r.maxY)); p.addLine(to: CGPoint(x: r.minX + k, y: r.maxY))
    p.addQuadCurve(to: CGPoint(x: r.minX, y: r.maxY - k), controlPoint: CGPoint(x: r.minX, y: r.maxY)); p.addLine(to: CGPoint(x: r.minX, y: r.maxY - l))
    return p
  }

  // MARK: camera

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
    if session.canAddOutput(photoOut) {
      session.addOutput(photoOut)
    }
    if let c = output.connection(with: .video), c.isVideoOrientationSupported { c.videoOrientation = .portrait }
    session.commitConfiguration()
    if session.outputs.contains(photoOut) {
      if #available(iOS 16.0, *) {
        if let m = d.activeFormat.supportedMaxPhotoDimensions.max(by: { $0.width * $0.height < $1.width * $1.height }) { photoOut.maxPhotoDimensions = m }
      } else { photoOut.isHighResolutionCaptureEnabled = true }
      photoOut.maxPhotoQualityPrioritization = .balanced
    }

    try? d.lockForConfiguration()
    // main lens slightly zoomed in; the iPhone switches to macro by itself when held close
    let switchOver = (d.virtualDeviceSwitchOverVideoZoomFactors.first?.doubleValue).map { CGFloat($0) } ?? 1
    d.videoZoomFactor = min(d.activeFormat.videoMaxZoomFactor, switchOver * 1.3)
    zoomStart = d.videoZoomFactor
    if d.isFocusModeSupported(.continuousAutoFocus) { d.focusMode = .continuousAutoFocus }
    if d.isAutoFocusRangeRestrictionSupported { d.autoFocusRangeRestriction = .near }
    if d.isSmoothAutoFocusSupported { d.isSmoothAutoFocusEnabled = false }
    if d.isExposureModeSupported(.continuousAutoExposure) { d.exposureMode = .continuousAutoExposure }
    // v0.17.39: lit displays glow and blur at night when the camera brightens the dark dashboard - expose for the digits
    if style != "Mechanical" { d.setExposureTargetBias(max(d.minExposureTargetBias, -0.7), completionHandler: nil) }
    if d.isLowLightBoostSupported { d.automaticallyEnablesLowLightBoostWhenAvailable = true }
    d.unlockForConfiguration()

    let pv = AVCaptureVideoPreviewLayer(session: session)
    pv.videoGravity = .resizeAspectFill
    pv.frame = view.bounds
    view.layer.addSublayer(pv)
    preview = pv
  }

  /// Box on screen → rectangle in the upright camera frame (with a margin). The preview fills the screen (aspect fill).
  private static func crop(for b0: CGRect, view: CGSize, frame: CGSize) -> CGRect {
    let W = view.width, H = view.height, fw = frame.width, fh = frame.height
    let s = max(W / fw, H / fh)
    let offX = (W - fw * s) / 2, offY = (H - fh * s) / 2
    let b = b0.insetBy(dx: -b0.width * 0.06, dy: -b0.height * 0.3)
    let x = (b.minX - offX) / s, yTop = (b.minY - offY) / s
    return CGRect(x: x, y: fh - yTop - b.height / s, width: b.width / s, height: b.height / s)
      .intersection(CGRect(x: 0, y: 0, width: fw, height: fh))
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

  // MARK: reading (camera queue)

  func captureOutput(_ output: AVCaptureOutput, didOutput sampleBuffer: CMSampleBuffer, from connection: AVCaptureConnection) {
    guard !finished, let pb = CMSampleBufferGetImageBuffer(sampleBuffer) else { return }
    if let p = pending {
      // capture pressed: use this fresh frame (copied now, while the buffer is still valid)
      pending = nil
      let img = CIImage(cvPixelBuffer: pb)
      complete(full: img, photo: nil, value: p.value, steady: p.steady, readPhoto: p.readPhoto)
      return
    }
    guard !busy else { return }
    let img = CIImage(cvPixelBuffer: pb)
    latest = img
    if cropRect.width <= 10 && boxFrame.width > 0 && viewSize.width > 0 {
      cropRect = OdometerScannerController.crop(for: boxFrame, view: viewSize, frame: img.extent.size)
      frameSize = img.extent.size
    }
    guard cropRect.width > 10 else { return }
    busy = true
    defer { busy = false }
    frameNo += 1

    var obs: [OdoObs] = []
    let probeInverted = useInverted || (missStreak >= 4 && frameNo % 4 == 0)
    if probeInverted || useCropPath {
      // backup method: copy the box, enlarge it, and (if needed) invert it for light digits on dark screens
      if let cg = OdoParse.variant(OdoParse.crop(img, cropRect), probeInverted ? 2 : 0) { obs = OdoParse.insideBox(OdoParse.observe(cg)) }
    } else {
      let fs = img.extent.size
      let roi = CGRect(x: cropRect.minX / fs.width, y: cropRect.minY / fs.height, width: cropRect.width / fs.width, height: cropRect.height / fs.height)
      obs = OdoParse.insideBox(OdoParse.observe(buffer: pb, roi: roi))
      // if the fast method sees nothing at all for a while, switch to the backup method for good
      emptyFrames = obs.isEmpty ? emptyFrames + 1 : 0
      if emptyFrames >= 5 { useCropPath = true }
    }

    let scores = OdoParse.score(obs, minDigits: minDigits, maxDigits: maxDigits, lastKm: lastKm, expected: expectedKm, style: style)
    var top = scores.max { $0.value < $1.value }?.key
    // LCD displays: read a second, high-contrast copy of the same frame. Faint segments (the top bar
    // of a 7) show clearly there. Only when both copies agree is the number trusted.
    var agree: Bool? = nil
    if isLcd && !probeInverted, let t = top, let cg2 = OdoParse.variant(OdoParse.crop(img, cropRect), 1) {
      let s2 = OdoParse.score(OdoParse.insideBox(OdoParse.observe(cg2)), minDigits: minDigits, maxDigits: maxDigits, lastKm: lastKm, expected: expectedKm, style: style)
      let t2 = s2.max { $0.value < $1.value }?.key
      if t2 == t { agree = true }
      else if let t2 = t2, let fixed = OdoParse.sevenNotOne(t, t2) { top = fixed; agree = true }
      else { agree = false }
    }
    // keep the frame this number was read from at the stillest moment, as the odometer photo (box area only)
    if let tv = top {
      let m = shake
      if tv != readValue || readFrame == nil || m < readMotion * 0.8 {
        readFrame = OdoParse.ci.createCGImage(img, from: OdoParse.photoRect(img.extent, cropRect))
        readValue = tv
        readMotion = m
      }
    }
    if top == nil { missStreak += 1 } else { missStreak = 0; if probeInverted { useInverted = true } }
    if OdoParse.showsMiles(obs) { milesSeen = true }
    tripFrames = (top == nil && OdoParse.tripShowing(obs)) ? tripFrames + 1 : 0
    for o in obs { if let t = o.texts.first, !seenTexts.contains(t) { seenTexts.append(t) } }
    if seenTexts.count > 60 { seenTexts.removeFirst(seenTexts.count - 60) }

    // "km" written in the same piece of text as the winning number
    var unit = false
    if let tv = top {
      for o in obs { if let f = o.texts.first { for (n, u) in OdoParse.numbers(f, minDigits: minDigits, maxDigits: maxDigits + 1) where n == tv && u { unit = true } } }
    }
    let seeing = obs.compactMap { $0.texts.first }.joined(separator: "  ")
    if !unit, top != nil, OdoParse.showsKm(obs) { unit = true }
    decide(top, unit: unit, seeing: seeing, agree: agree)
  }

  private var isLcd: Bool { style == "DigitalSegment" }

  /// No warnings about the car's last reading: the driver points, it captures, he confirms.
  /// Odd readings (another car, a big jump) are noted on the trip for the office instead.
  private func decide(_ raw: Int?, unit: Bool, seeing: String, agree: Bool? = nil) {
    var v = raw
    if let x = v, !OdoParse.plausible(Double(x), lastKm: lastKm), let fixed = OdoParse.restoreLeading(x, lastKm: lastKm) {
      v = fixed
      if let f = readFrame, readValue == x { readFrame = f; readValue = fixed }
    }
    // a reading the two LCD copies disagree on never counts towards capturing
    recent.append(agree == false ? nil : v)
    if recent.count > 6 { recent.removeFirst(recent.count - 6) }
    let votes = v.map { x in recent.filter { $0 == x }.count + (agree == true ? 1 : 0) } ?? 0
    if let v = v { streak = (v == lastTop) ? streak + 1 : 1; lastTop = v }
    let plausible = v.map { OdoParse.plausible(Double($0), lastKm: lastKm) } ?? false
    var sure = false
    let still = shake < stillEnough
    if let v = v, agree != false {
      // the same number twice (or both LCD copies agreeing) = sure, whatever the car's last reading
      sure = votes >= 2
      // one clear reading is enough when it also fits this car
      if !sure && plausible {
        if unit { sure = true }
        if !sure, let e = expectedKm, abs(Double(v) - e) <= OdoParse.tolerance(expected: e, lastKm: lastKm) { sure = true }
        if !sure, let last = lastKm, Double(v) >= last, Double(v) - last <= 1500 { sure = true }
      }
    }
    if v == nil {
      if tripFrames >= 6 {
        status(L("Trip meter showing – press the ODO/TRIP button until ODO shows", "عداد الرحلة ظاهر – اضغط ODO/TRIP حتى يظهر ODO"), important: true)
      } else {
        status(seeing.isEmpty ? L("Point the box at the odometer numbers", "وجّه المربع إلى أرقام العداد")
                              : L("Looking for the odometer number…", "جارٍ البحث عن رقم العداد…"))
      }
    } else {
      status(still ? L("Got it – hold still", "تمت القراءة – ثبّت الهاتف") : L("Hold the phone still…", "ثبّت الهاتف…"), important: true)
    }
    DispatchQueue.main.async {
      self.seeingLabel.text = seeing.isEmpty ? " " : self.L("Seeing: ", "المقروء: ") + seeing
      if self.aiMode { return }
      if let v = v, self.current != v {
        self.current = v
        self.showValue(v, plausible: true)
      }
      if sure && still, let v = v { self.finish(value: v, steady: true) }
    }
  }

  private func status(_ text0: String, important: Bool = false) {
    var text = text0
    if aiMode && !didFinishQ { text = tripFrames >= 6 ? text0 : L("Point at the odometer and tap the button", "وجّه الكاميرا إلى العداد واضغط الزر") }
    let now = Date()
    guard text != statusText, important || now.timeIntervalSince(statusAt) > 2 else { return }
    statusText = text
    statusAt = now
    DispatchQueue.main.async { self.statusLabel.text = text }
  }

  // MARK: screen

  private func showValue(_ v: Int, plausible: Bool) {
    valueLabel.text = "\(v)"
    valueLabel.textColor = plausible ? .white : UIColor(red: 1, green: 0.8, blue: 0.4, alpha: 1)
    useButton.isHidden = false
    UIView.performWithoutAnimation {
      useButton.setTitle(L("Use \(v) km", "استخدم \(v) كم"), for: .normal)
      useButton.layoutIfNeeded()
    }
    corners.strokeColor = (plausible ? green : UIColor.systemYellow).cgColor
    UISelectionFeedbackGenerator().selectionChanged()
  }

  private func buildScreen() {
    defer {
      if aiMode {
        useButton.isHidden = true
        seeingLabel.isHidden = true
        valueLabel.text = L("Tap to take the photo", "اضغط للتصوير")
        valueLabel.font = .systemFont(ofSize: 22, weight: .bold)
        valueLabel.textColor = UIColor(white: 1, alpha: 0.85)
      }
    }
    dim.fillRule = .evenOdd
    dim.fillColor = UIColor(white: 0, alpha: 0.55).cgColor
    view.layer.addSublayer(dim)
    corners.strokeColor = UIColor.white.cgColor
    corners.fillColor = UIColor.clear.cgColor
    corners.lineWidth = 5
    corners.lineCap = .round
    view.layer.addSublayer(corners)

    box.isUserInteractionEnabled = false
    box.translatesAutoresizingMaskIntoConstraints = false
    view.addSubview(box)

    // top bar
    let cancel = UIButton(type: .system)
    cancel.setTitle(L("Cancel", "إلغاء"), for: .normal)
    cancel.tintColor = .white
    cancel.titleLabel?.font = .systemFont(ofSize: 17, weight: .semibold)
    cancel.addTarget(self, action: #selector(onCancel), for: .touchUpInside)
    let title = UILabel()
    title.text = titleText
    title.textColor = .white
    title.font = .systemFont(ofSize: 17, weight: .bold)
    torchButton.setImage(UIImage(systemName: "flashlight.off.fill"), for: .normal)
    torchButton.tintColor = .white
    torchButton.addTarget(self, action: #selector(onTorch), for: .touchUpInside)

    // status pill under the box
    statusPill.layer.cornerRadius = 18
    statusPill.clipsToBounds = true
    statusLabel.textColor = .white
    statusLabel.font = .systemFont(ofSize: 15, weight: .semibold)
    statusLabel.numberOfLines = 2
    statusLabel.textAlignment = .center
    statusLabel.text = L("Point the box at the odometer numbers", "وجّه المربع إلى أرقام العداد")
    statusLabel.translatesAutoresizingMaskIntoConstraints = false
    statusPill.contentView.addSubview(statusLabel)

    // live reading card at the bottom
    readingCard.layer.cornerRadius = 26
    readingCard.layer.maskedCorners = [.layerMinXMinYCorner, .layerMaxXMinYCorner]
    readingCard.clipsToBounds = true
    let caption = UILabel()
    caption.text = L("ODOMETER READING", "قراءة العداد")
    caption.textColor = UIColor(white: 1, alpha: 0.6)
    caption.font = .systemFont(ofSize: 12, weight: .bold)
    valueLabel.text = "– – – – – –"
    valueLabel.textColor = UIColor(white: 1, alpha: 0.35)
    valueLabel.font = .monospacedDigitSystemFont(ofSize: 46, weight: .heavy)
    valueLabel.adjustsFontSizeToFitWidth = true
    valueLabel.minimumScaleFactor = 0.5
    let kmLabel = UILabel()
    kmLabel.text = L("km", "كم")
    kmLabel.textColor = UIColor(white: 1, alpha: 0.6)
    kmLabel.font = .systemFont(ofSize: 20, weight: .semibold)
    seeingLabel.text = " "
    seeingLabel.textColor = UIColor(white: 1, alpha: 0.55)
    seeingLabel.font = .systemFont(ofSize: 12)
    seeingLabel.lineBreakMode = .byTruncatingTail

    useButton.isHidden = true
    useButton.backgroundColor = green
    useButton.tintColor = .white
    useButton.setTitleColor(.white, for: .normal)
    useButton.setTitleColor(UIColor(white: 1, alpha: 0.7), for: .disabled)
    useButton.titleLabel?.font = .systemFont(ofSize: 19, weight: .bold)
    useButton.layer.cornerRadius = 16
    useButton.addTarget(self, action: #selector(onUse), for: .touchUpInside)

    shutter.backgroundColor = .white
    shutter.layer.cornerRadius = 34
    shutter.layer.borderColor = UIColor(white: 1, alpha: 0.35).cgColor
    shutter.layer.borderWidth = 6
    shutter.setImage(UIImage(systemName: "camera.fill"), for: .normal)
    shutter.tintColor = .black
    shutter.addTarget(self, action: #selector(onShutter), for: .touchUpInside)

    typeButton.setTitle(L("Type it", "اكتبه"), for: .normal)
    typeButton.setImage(UIImage(systemName: "keyboard"), for: .normal)
    typeButton.tintColor = .white
    typeButton.titleLabel?.font = .systemFont(ofSize: 15, weight: .semibold)
    typeButton.addTarget(self, action: #selector(onManual), for: .touchUpInside)

    let tips = UILabel()
    tips.text = style == "Mechanical"
      ? L("Fit all the number drums in the box · pinch to zoom · tap to focus", "اجعل كل الأسطوانات داخل المربع · قرّب بإصبعين · اضغط للتركيز")
      : L("Show ODO (not TRIP) · pinch to zoom · tap to focus", "اعرض ODO (وليس TRIP) · قرّب بإصبعين · اضغط للتركيز")
    if let v = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String { tips.text = (tips.text ?? "") + "  ·  v" + v }
    tips.textColor = UIColor(white: 1, alpha: 0.6)
    tips.font = .systemFont(ofSize: 12)
    tips.textAlignment = .center
    tips.numberOfLines = 2

    let numberRow = UIStackView(arrangedSubviews: [valueLabel, kmLabel])
    numberRow.axis = .horizontal
    numberRow.alignment = .lastBaseline
    numberRow.spacing = 8

    for v in [cancel, title, torchButton, statusPill, tips, readingCard] as [UIView] {
      v.translatesAutoresizingMaskIntoConstraints = false
      view.addSubview(v)
    }
    for v in [caption, numberRow, seeingLabel, useButton, shutter, typeButton] as [UIView] {
      v.translatesAutoresizingMaskIntoConstraints = false
      readingCard.contentView.addSubview(v)
    }
    let g = view.safeAreaLayoutGuide
    let c = readingCard.contentView
    NSLayoutConstraint.activate([
      cancel.topAnchor.constraint(equalTo: g.topAnchor, constant: 6),
      cancel.leadingAnchor.constraint(equalTo: g.leadingAnchor, constant: 16),
      title.centerYAnchor.constraint(equalTo: cancel.centerYAnchor),
      title.centerXAnchor.constraint(equalTo: view.centerXAnchor),
      torchButton.centerYAnchor.constraint(equalTo: cancel.centerYAnchor),
      torchButton.trailingAnchor.constraint(equalTo: g.trailingAnchor, constant: -16),
      torchButton.widthAnchor.constraint(equalToConstant: 44),
      torchButton.heightAnchor.constraint(equalToConstant: 44),

      box.centerXAnchor.constraint(equalTo: view.centerXAnchor),
      box.topAnchor.constraint(equalTo: g.topAnchor, constant: 110),
      box.widthAnchor.constraint(equalTo: view.widthAnchor, multiplier: 0.88),
      box.heightAnchor.constraint(equalToConstant: 128),

      statusPill.topAnchor.constraint(equalTo: box.bottomAnchor, constant: 16),
      statusPill.centerXAnchor.constraint(equalTo: view.centerXAnchor),
      statusPill.widthAnchor.constraint(lessThanOrEqualTo: view.widthAnchor, multiplier: 0.9),
      statusLabel.topAnchor.constraint(equalTo: statusPill.contentView.topAnchor, constant: 9),
      statusLabel.bottomAnchor.constraint(equalTo: statusPill.contentView.bottomAnchor, constant: -9),
      statusLabel.leadingAnchor.constraint(equalTo: statusPill.contentView.leadingAnchor, constant: 16),
      statusLabel.trailingAnchor.constraint(equalTo: statusPill.contentView.trailingAnchor, constant: -16),
      tips.topAnchor.constraint(equalTo: statusPill.bottomAnchor, constant: 10),
      tips.leadingAnchor.constraint(equalTo: g.leadingAnchor, constant: 24),
      tips.trailingAnchor.constraint(equalTo: g.trailingAnchor, constant: -24),

      readingCard.leadingAnchor.constraint(equalTo: view.leadingAnchor),
      readingCard.trailingAnchor.constraint(equalTo: view.trailingAnchor),
      readingCard.bottomAnchor.constraint(equalTo: view.bottomAnchor),
      caption.topAnchor.constraint(equalTo: c.topAnchor, constant: 18),
      caption.leadingAnchor.constraint(equalTo: c.leadingAnchor, constant: 24),
      numberRow.topAnchor.constraint(equalTo: caption.bottomAnchor, constant: 2),
      numberRow.leadingAnchor.constraint(equalTo: c.leadingAnchor, constant: 24),
      numberRow.trailingAnchor.constraint(lessThanOrEqualTo: c.trailingAnchor, constant: -24),
      seeingLabel.topAnchor.constraint(equalTo: numberRow.bottomAnchor, constant: 2),
      seeingLabel.leadingAnchor.constraint(equalTo: c.leadingAnchor, constant: 24),
      seeingLabel.trailingAnchor.constraint(equalTo: c.trailingAnchor, constant: -24),
      useButton.topAnchor.constraint(equalTo: seeingLabel.bottomAnchor, constant: 14),
      useButton.leadingAnchor.constraint(equalTo: c.leadingAnchor, constant: 20),
      useButton.trailingAnchor.constraint(equalTo: c.trailingAnchor, constant: -20),
      useButton.heightAnchor.constraint(equalToConstant: 56),
      shutter.topAnchor.constraint(equalTo: useButton.bottomAnchor, constant: 14),
      shutter.centerXAnchor.constraint(equalTo: c.centerXAnchor),
      shutter.widthAnchor.constraint(equalToConstant: 68),
      shutter.heightAnchor.constraint(equalToConstant: 68),
      shutter.bottomAnchor.constraint(equalTo: g.bottomAnchor, constant: -10),
      typeButton.centerYAnchor.constraint(equalTo: shutter.centerYAnchor),
      typeButton.leadingAnchor.constraint(equalTo: c.leadingAnchor, constant: 24),
    ])
  }

  // MARK: actions

  @objc private func onUse() { if let v = current { finish(value: v, steady: false) } }
  /// Shutter: the number on screen if there is one, otherwise one quick read of the current picture.
  @objc private func onShutter() { finish(value: current, steady: false) }
  // v0.13.27: "Type it" keeps a photo of what the camera sees now (as proof) and opens the number to type, keyboard ready
  @objc private func onManual() { manual = true; finish(value: nil, steady: false, readPhoto: false) }
  override func viewWillDisappear(_ animated: Bool) {
    super.viewWillDisappear(animated)
    UIApplication.shared.isIdleTimerDisabled = false
  }

  @objc private func onCancel() {
    queue.async { self.finished = true }
    motion.stopGyroUpdates()
    session.stopRunning()
    setTorch(false)
    dismiss(animated: true) { self.completion?(nil) }
  }

  @objc private func onTorch() {
    torchOn.toggle()
    setTorch(torchOn)
    torchButton.setImage(UIImage(systemName: torchOn ? "flashlight.on.fill" : "flashlight.off.fill"), for: .normal)
  }

  private func setTorch(_ on: Bool) {
    guard let d = device, d.hasTorch else { return }
    try? d.lockForConfiguration()
    d.torchMode = on ? .on : .off
    d.unlockForConfiguration()
  }

  private func finish(value: Int?, steady: Bool, readPhoto: Bool = true) {
    guard !didFinish else { return }
    didFinish = true
    UINotificationFeedbackGenerator().notificationOccurred(.success)
    corners.strokeColor = green.cgColor
    statusLabel.text = manual ? L("Got it", "تم") : L("Taking the photo – hold still", "جارٍ التصوير – ثبّت الهاتف")
    queue.async { self.didFinishQ = true }
    useButton.isEnabled = false
    shutter.isEnabled = false
    // v0.17.39: the screen stays open until the real photo is taken, so the phone is not lowered while it is shooting
    let started = Date()
    func shoot() {
      // wait (up to 0.8 s) for the hand to be still, then take a full-resolution photo
      if !self.aiMode && self.shake > self.stillEnough && Date().timeIntervalSince(started) < 0.8 {
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.05) { shoot() }; return
      }
      guard !manual || readPhoto, self.photoOut.connection(with: .video) != nil else {
        self.queue.async {
          if value == nil && (readPhoto || self.manual) { self.pending = (value, steady, readPhoto) }
          else { self.complete(full: nil, photo: self.readFrame, value: value, steady: steady, readPhoto: false) }
        }
        return
      }
      if let c = self.photoOut.connection(with: .video), c.isVideoOrientationSupported { c.videoOrientation = .portrait }
      let st = AVCapturePhotoSettings(format: [AVVideoCodecKey: AVVideoCodecType.jpeg])
      st.photoQualityPrioritization = .balanced
      if #available(iOS 16.0, *) { st.maxPhotoDimensions = self.photoOut.maxPhotoDimensions } else { st.isHighResolutionPhotoEnabled = true }
      st.flashMode = .off
      self.queue.async { self.stillValue = (value, steady, readPhoto) }
      self.photoOut.capturePhoto(with: st, delegate: self)
    }
    shoot()
    // safety net: never wait for ever - use the best video frame
    DispatchQueue.main.asyncAfter(deadline: .now() + 3.0) { [weak self] in
      guard let self = self else { return }
      self.queue.async {
        guard !self.finished else { return }
        self.pending = nil
        self.complete(full: nil, photo: self.readFrame, value: value, steady: steady, readPhoto: false)
      }
    }
  }

  /// The full-resolution photo arrived: cut out the box area (mapped from the live picture) and finish with it.
  func photoOutput(_ output: AVCapturePhotoOutput, didFinishProcessingPhoto photo: AVCapturePhoto, error: Error?) {
    let data = photo.fileDataRepresentation()
    queue.async {
      guard !self.finished, let sv = self.stillValue else { return }
      guard let d = data, let ui = UIImage(data: d), let cg = FtVisionPlugin.upright(ui) else {
        if sv.value == nil && sv.readPhoto { self.pending = sv } else { self.complete(full: nil, photo: self.readFrame, value: sv.value, steady: sv.steady, readPhoto: false) }
        return
      }
      let full = CIImage(cgImage: cg)
      var crop = self.cropRect
      let fw = self.frameSize.width, fh = self.frameSize.height
      if fw > 0 && fh > 0 && crop.width > 10 {
        // the live picture is the centre of the photo, at the same zoom
        let pw = full.extent.width, ph = full.extent.height
        let k = min(pw / fw, ph / fh)
        let ox = (pw - fw * k) / 2, oy = (ph - fh * k) / 2
        crop = CGRect(x: ox + crop.minX * k, y: oy + crop.minY * k, width: crop.width * k, height: crop.height * k).intersection(full.extent)
      }
      self.complete(full: full, photo: nil, value: sv.value, steady: sv.steady, readPhoto: sv.readPhoto, crop: crop)
    }
  }

  /// Hands the result to the app once the screen is closed and the photo is saved.
  private func deliver() {
    guard closed, let r = result else { return }
    result = nil
    completion?(r)
    completion = nil
  }

  /// Camera queue: save the photo (odometer area only), read it if no number was chosen, and hand the result back.
  private func complete(full: CIImage?, photo: CGImage?, value: Int?, steady: Bool, readPhoto: Bool, crop cropOverride: CGRect? = nil) {
    guard !finished else { return }
    finished = true
    let crop = cropOverride ?? cropRect
    var path: String? = nil
    var finalValue = value
    var photoTexts: [String] = []
    var cg = photo
    if let f = full {
      if crop.width > 10 {
        cg = OdoParse.ci.createCGImage(f, from: OdoParse.photoRect(f.extent, crop))
      } else {
        cg = OdoParse.ci.createCGImage(f, from: f.extent)
      }
      if finalValue == nil && readPhoto && crop.width > 10 {
        var obs: [OdoObs] = []
        let area = OdoParse.crop(f, crop)
        for k in [0, 1] { if let c = OdoParse.variant(area, k) { obs += OdoParse.insideBox(OdoParse.observe(c)) } }
        if obs.isEmpty, let c = OdoParse.variant(area, 2) { obs = OdoParse.insideBox(OdoParse.observe(c)) }
        photoTexts = obs.compactMap { $0.texts.first }
        let scores = OdoParse.score(obs, minDigits: minDigits, maxDigits: maxDigits, lastKm: lastKm, expected: expectedKm, style: style)
        finalValue = scores.max { $0.value < $1.value }?.key
        if OdoParse.showsMiles(obs) { milesSeen = true }
      }
    }
    // v0.17.39: keep only the odometer number (plus a little around it), not the whole dashboard
    if let c0 = cg { let tight = OdoParse.tighten(c0, value: finalValue); path = FtVisionPlugin.savePhoto(UIImage(cgImage: OdoParse.enhance(tight)), prefix: "odometer") }
    var res: [String: Any] = ["texts": seenTexts + photoTexts, "steady": steady, "miles": milesSeen, "manual": manual]
    if let p = path { res["path"] = p }
    // v0.17.40: the whole photo too, for Tarahum AI to find and read the ODO (the app crops it and deletes this one)
    if aiMode, let f = full {
      var img = f
      let side = max(f.extent.width, f.extent.height)
      if side > 2400 { let k = 2400 / side; img = f.transformed(by: CGAffineTransform(scaleX: k, y: k)) }
      if let cgf = OdoParse.ci.createCGImage(img, from: img.extent) { res["full"] = FtVisionPlugin.savePhoto(UIImage(cgImage: cgf), prefix: "odofull") }
    }
    if let v = finalValue { res["value"] = String(v) }
    session.stopRunning()
    motion.stopGyroUpdates()
    DispatchQueue.main.async {
      self.setTorch(false)
      self.result = res
      if self.closed { self.deliver() } else { self.dismiss(animated: true) { self.closed = true; self.deliver() } }
    }
  }
}
