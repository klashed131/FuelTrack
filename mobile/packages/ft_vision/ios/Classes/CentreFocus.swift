// v0.13.20 (20 Dec 2026): live camera v4, agreed with Faraz Moula – the Google Lens part done on the iPhone itself.
// • The item under the circle in the middle of the screen gets its exact outline several times a second (Apple Vision,
//   no internet): on iOS 27 with Apple's new tap-to-segment model, on iOS 17–26 with the foreground-object cut-out.
// • iOS 27 iPhones with Apple Intelligence: Apple's on-device AI names the item at once, before Tarahum AI answers with
//   brand, condition and price.
// • A tapped item is cut out exactly along its outline (iOS 27), otherwise as before.
// (c) 2026 Faraz Moula. All rights reserved.
import CoreImage
import UIKit
import Vision
#if compiler(>=6.4) && canImport(FoundationModels)
import FoundationModels
#endif

final class CentreFocus {
  /// Mask of one object: white = the object. `box` is 0..1 of the image (origin top-left); `share` = part of the image covered.
  struct Found { let mask: CGImage; let box: CGRect; let share: CGFloat }

  private static let ci = CIContext(options: [.cacheIntermediates: false])
  private static var ready27 = false

  /// iOS 27: Apple's segmentation model is downloaded the first time (a few MB); until then the older cut-out is used.
  static func prepare() {
    #if compiler(>=6.4)
    if #available(iOS 27.0, *) {
      Task.detached(priority: .utility) {
        let r = GenerateIterativeSegmentationRequest(seedPoint: NormalizedPoint(x: 0.5, y: 0.5))
        switch await r.assetStatus {
        case .ready: ready27 = true
        case .notReady:
          do { try await r.downloadAssets(); ready27 = true } catch { ready27 = false }
        default: break
        }
      }
    }
    #endif
  }

  // MARK: live outline of the item in the middle

  /// The object at point `p` (0..1, origin top-left) of a small camera picture.
  static func object(in img: CGImage, at p: CGPoint, done: @escaping (Found?) -> Void) {
    #if compiler(>=6.4)
    if #available(iOS 27.0, *), ready27 {
      Task.detached(priority: .userInitiated) {
        var req = GenerateIterativeSegmentationRequest(seedPoint: NormalizedPoint(x: p.x, y: 1 - p.y))
        req.qualityLevel = .fast
        let obs = try? await ImageRequestHandler(img).perform(req)
        if let o = obs, let f = maskOf(o.pixelBuffer) { done(f); return }
        done(fallback(img, at: p))
      }
      return
    }
    #endif
    done(fallback(img, at: p))
  }

  /// iOS 17–26: Apple's foreground cut-out, keeping only the object at the point.
  private static func fallback(_ img: CGImage, at p: CGPoint) -> Found? {
    guard #available(iOS 17.0, *) else { return nil }
    let req = VNGenerateForegroundInstanceMaskRequest()
    let h = VNImageRequestHandler(cgImage: img, options: [:])
    guard (try? h.perform([req])) != nil, let obs = req.results?.first, !obs.allInstances.isEmpty else { return nil }
    let m = obs.instanceMask
    CVPixelBufferLockBaseAddress(m, .readOnly)
    var label = 0
    if let base = CVPixelBufferGetBaseAddress(m) {
      let w = CVPixelBufferGetWidth(m), hh = CVPixelBufferGetHeight(m), row = CVPixelBufferGetBytesPerRow(m)
      // the point itself, or the nearest object a little around it
      search: for r in stride(from: 0, through: min(w, hh) / 4, by: max(1, min(w, hh) / 60)) {   // v0.13.22: the nearest item around the circle too
        for (dx, dy) in [(0, 0), (r, 0), (-r, 0), (0, r), (0, -r), (r, r), (-r, -r), (r, -r), (-r, r)] {
          let x = min(w - 1, max(0, Int(p.x * CGFloat(w)) + dx)), y = min(hh - 1, max(0, Int(p.y * CGFloat(hh)) + dy))
          let v = Int(base.load(fromByteOffset: y * row + x, as: UInt8.self))
          if v != 0 { label = v; break search }
        }
      }
    }
    CVPixelBufferUnlockBaseAddress(m, .readOnly)
    guard label != 0, let scaled = try? obs.generateScaledMaskForImage(forInstances: IndexSet(integer: label), from: h) else { return nil }
    return maskOf(scaled)
  }

  private static func maskOf(_ b: CVPixelBuffer) -> Found? { gray(CIImage(cvPixelBuffer: b)) }
  #if compiler(>=6.4)
  @available(iOS 26.0, *)
  private static func maskOf(_ b: CVReadOnlyPixelBuffer) -> Found? { b.withUnsafeBuffer { gray(CIImage(cvPixelBuffer: $0)) } }
  #endif

  /// A small grey copy of the mask, with the object's box and size.
  private static func gray(_ m: CIImage) -> Found? {
    let e = m.extent
    guard e.width > 4, e.height > 4 else { return nil }
    let s = min(1, 256 / max(e.width, e.height))
    let W = max(8, Int(e.width * s)), H = max(8, Int(e.height * s))
    guard let cg = ci.createCGImage(m, from: e),
          let ctx = CGContext(data: nil, width: W, height: H, bitsPerComponent: 8, bytesPerRow: W, space: CGColorSpaceCreateDeviceGray(),
                              bitmapInfo: CGImageAlphaInfo.none.rawValue) else { return nil }
    ctx.interpolationQuality = .low
    ctx.draw(cg, in: CGRect(x: 0, y: 0, width: W, height: H))
    guard let data = ctx.data else { return nil }
    let px = data.bindMemory(to: UInt8.self, capacity: W * H)
    var minX = W, minY = H, maxX = -1, maxY = -1, n = 0
    for y in 0..<H {
      for x in 0..<W where px[y * W + x] > 127 {
        n += 1
        if x < minX { minX = x }; if x > maxX { maxX = x }
        if y < minY { minY = y }; if y > maxY { maxY = y }
      }
    }
    guard n > 0, let img = ctx.makeImage() else { return nil }
    // CGContext memory starts at the top row
    let box = CGRect(x: CGFloat(minX) / CGFloat(W), y: CGFloat(minY) / CGFloat(H),
                     width: CGFloat(maxX - minX + 1) / CGFloat(W), height: CGFloat(maxY - minY + 1) / CGFloat(H))
    return Found(mask: img, box: box, share: CGFloat(n) / CGFloat(W * H))
  }

  /// The glowing outline (and a faint fill) drawn over the camera picture.
  static func glow(_ mask: CGImage, colour: UIColor) -> CGImage? {
    var r: CGFloat = 0, g: CGFloat = 0, b: CGFloat = 0, a: CGFloat = 0
    colour.getRed(&r, green: &g, blue: &b, alpha: &a)
    let m = CIImage(cgImage: mask)
    func tint(_ img: CIImage, alpha: CGFloat) -> CIImage {
      img.applyingFilter("CIColorMatrix", parameters: [
        "inputRVector": CIVector(x: 0, y: 0, z: 0, w: 0), "inputGVector": CIVector(x: 0, y: 0, z: 0, w: 0),
        "inputBVector": CIVector(x: 0, y: 0, z: 0, w: 0), "inputAVector": CIVector(x: alpha, y: 0, z: 0, w: 0),
        "inputBiasVector": CIVector(x: r, y: g, z: b, w: 0)])
    }
    let edge = m.applyingFilter("CIMorphologyGradient", parameters: ["inputRadius": 1.5])
    let line = tint(edge, alpha: 1)
    let halo = tint(edge.applyingFilter("CIMorphologyMaximum", parameters: ["inputRadius": 3]), alpha: 0.35)
      .applyingGaussianBlur(sigma: 3).cropped(to: m.extent)
    let fill = tint(m, alpha: 0.13)
    let out = line.composited(over: halo.composited(over: fill))
    return ci.createCGImage(out, from: m.extent)
  }

  // MARK: on-device name (iOS 27, Apple Intelligence)

  static func name(_ img: CGImage, done: @escaping (String?) -> Void) {
    #if compiler(>=6.4) && canImport(FoundationModels)
    if #available(iOS 27.0, *) {
      Task.detached(priority: .userInitiated) { done(await name27(img)) }
      return
    }
    #endif
    done(nil)
  }

  #if compiler(>=6.4) && canImport(FoundationModels)
  @available(iOS 27.0, *)
  private static func name27(_ img: CGImage) async -> String? {
    guard SystemLanguageModel.default.isAvailable else { return nil }
    let session = LanguageModelSession(instructions: """
      You name household items for a charity collection team. Answer with the main item's name only: 1 to 4 English words,
      specific ("black leather handbag", "LED TV", "wooden wardrobe"), no sentence, no brand guess.
      """)
    let prompt = Prompt {
      "What is the main item in this photo?"
      Attachment(img)
    }
    guard let r = try? await session.respond(to: prompt) else { return nil }
    let t = r.content.trimmingCharacters(in: .whitespacesAndNewlines.union(CharacterSet(charactersIn: ".\"'")))
    guard !t.isEmpty, t.count <= 40, !t.contains("\n") else { return nil }
    return t.prefix(1).uppercased() + t.dropFirst()
  }
  #endif

  // MARK: exact cut-out of a tapped item (iOS 27)

  /// `img` is the photo cropped around the item with a 4% margin; the item is the inner part.
  static func cut(_ img: CGImage) async -> CGImage? {
    #if compiler(>=6.4)
    guard #available(iOS 27.0, *), ready27 else { return nil }
    let m: CGFloat = 0.04 / 1.08
    var req = GenerateIterativeSegmentationRequest(seedBox: NormalizedRect(x: m, y: m, width: 1 - 2 * m, height: 1 - 2 * m))
    req.qualityLevel = .accurate
    try? req.addIncludedPoint(NormalizedPoint(x: 0.5, y: 0.5))
    guard let o = try? await ImageRequestHandler(img).perform(req) else { return nil }
    return whiteBackground(img, o.pixelBuffer)
    #else
    return nil
    #endif
  }

  #if compiler(>=6.4)

  @available(iOS 27.0, *)
  private static func whiteBackground(_ img: CGImage, _ b: CVPixelBuffer) -> CGImage? { compose(img, CIImage(cvPixelBuffer: b)) }
  @available(iOS 27.0, *)
  private static func whiteBackground(_ img: CGImage, _ b: CVReadOnlyPixelBuffer) -> CGImage? { b.withUnsafeBuffer { compose(img, CIImage(cvPixelBuffer: $0)) } }

  #endif

  /// The item on white, cropped to the item with a small border.
  private static func compose(_ img: CGImage, _ mask: CIImage) -> CGImage? {
    let photo = CIImage(cgImage: img)
    let sx = photo.extent.width / mask.extent.width, sy = photo.extent.height / mask.extent.height
    let mk = mask.transformed(by: CGAffineTransform(scaleX: sx, y: sy))
    guard let f = gray(mask), f.share > 0.02 else { return nil }
    let white = CIImage(color: CIColor(red: 1, green: 1, blue: 1)).cropped(to: photo.extent)
    let item = photo.applyingFilter("CIBlendWithMask", parameters: [kCIInputBackgroundImageKey: white, kCIInputMaskImageKey: mk])
    // box is top-left based; CIImage is bottom-left based
    let W = photo.extent.width, H = photo.extent.height
    var r = CGRect(x: f.box.minX * W, y: (1 - f.box.maxY) * H, width: f.box.width * W, height: f.box.height * H)
    let pad = max(r.width, r.height) * 0.06
    r = r.insetBy(dx: -pad, dy: -pad)
    let canvas = white.cropped(to: r.union(photo.extent).intersection(r))
    return ci.createCGImage(item.composited(over: canvas), from: r.intersection(photo.extent).integral)
  }
}
