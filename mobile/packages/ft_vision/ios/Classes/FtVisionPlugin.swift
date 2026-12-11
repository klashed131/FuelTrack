import Flutter
import UIKit
import Vision

/// Apple Vision OCR. Reads text inside a region of a photo, entirely on the phone (no internet needed).
public class FtVisionPlugin: NSObject, FlutterPlugin {
  public static func register(with registrar: FlutterPluginRegistrar) {
    let channel = FlutterMethodChannel(name: "ft_vision", binaryMessenger: registrar.messenger())
    registrar.addMethodCallDelegate(FtVisionPlugin(), channel: channel)
  }

  public func handle(_ call: FlutterMethodCall, result: @escaping FlutterResult) {
    guard call.method == "recognize",
          let args = call.arguments as? [String: Any],
          let path = args["path"] as? String else {
      result(FlutterMethodNotImplemented)
      return
    }
    let x = args["x"] as? Double ?? 0
    let y = args["y"] as? Double ?? 0
    let w = args["w"] as? Double ?? 1
    let h = args["h"] as? Double ?? 1

    DispatchQueue.global(qos: .userInitiated).async {
      guard let image = UIImage(contentsOfFile: path), let cg = FtVisionPlugin.upright(image) else {
        DispatchQueue.main.async { result(FlutterError(code: "image", message: "Could not read the photo", details: nil)) }
        return
      }
      let W = CGFloat(cg.width), H = CGFloat(cg.height)
      let full = CGRect(x: 0, y: 0, width: W, height: H)
      let rect = CGRect(x: CGFloat(x) * W, y: CGFloat(y) * H, width: CGFloat(w) * W, height: CGFloat(h) * H).integral.intersection(full)
      let crop = (rect.width > 8 && rect.height > 8) ? (cg.cropping(to: rect) ?? cg) : cg

      let request = VNRecognizeTextRequest()
      request.recognitionLevel = .accurate
      request.usesLanguageCorrection = false   // numbers, not words
      request.minimumTextHeight = 0.05

      var out: [[String: Any]] = []
      do {
        try VNImageRequestHandler(cgImage: crop, options: [:]).perform([request])
        let observations = request.results ?? []
        for (line, obs) in observations.enumerated() {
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

  /// Photos from the camera carry an orientation flag; draw them upright so the region matches what the user saw.
  static func upright(_ img: UIImage) -> CGImage? {
    if img.imageOrientation == .up { return img.cgImage }
    let format = UIGraphicsImageRendererFormat()
    format.scale = img.scale
    let renderer = UIGraphicsImageRenderer(size: img.size, format: format)
    return renderer.image { _ in img.draw(in: CGRect(origin: .zero, size: img.size)) }.cgImage
  }
}
