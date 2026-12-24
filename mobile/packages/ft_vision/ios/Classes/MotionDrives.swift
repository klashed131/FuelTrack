// v0.15 (agreed with Faraz Moula, 24 Dec 2026): when the phone was in a vehicle, from the motion sensor only (no location).
// Used to remind staff to record a Tarahum trip they forgot. Nothing leaves the phone. (c) 2026 Faraz Moula. All rights reserved.
import CoreMotion
import Flutter

enum MotionDrives {
  private static let manager = CMMotionActivityManager()

  /// Drives between from and to: [{"from": ms, "to": ms}], at least 4 minutes, short stops (lights, traffic) joined.
  static func query(from: Date, to: Date, result: @escaping FlutterResult) {
    guard CMMotionActivityManager.isActivityAvailable() else { result([]); return }
    manager.queryActivityStarting(from: from, to: to, to: OperationQueue.main) { acts, _ in
      guard let acts = acts, !acts.isEmpty else { result([]); return }
      var segs: [(Date, Date)] = []
      var start: Date? = nil
      var lastAuto: Date? = nil
      for (i, a) in acts.enumerated() {
        let next = i + 1 < acts.count ? acts[i + 1].startDate : to
        let auto = a.automotive && a.confidence != .low
        if auto {
          if start == nil { start = a.startDate }
          lastAuto = next
        } else if let s = start {
          // walking / running / cycling, or still for more than 3 minutes: the drive ended
          let still = next.timeIntervalSince(a.startDate)
          if a.walking || a.running || a.cycling || still >= 180 {
            segs.append((s, lastAuto ?? a.startDate)); start = nil; lastAuto = nil
          }
        }
      }
      if let s = start { segs.append((s, lastAuto ?? to)) }
      let out = segs.filter { $0.1.timeIntervalSince($0.0) >= 240 }
        .map { ["from": $0.0.timeIntervalSince1970 * 1000, "to": $0.1.timeIntervalSince1970 * 1000] }
      result(out)
    }
  }
}
