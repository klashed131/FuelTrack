// v0.13.52 (23 Dec 2026), agreed with Faraz Moula: fleet drivers' location in working hours keeps being recorded when the
// app was swiped away or closed by iOS. Apple's "significant location change" service wakes (or relaunches) the app in the
// background after the phone has moved about 500 m; the app then starts its normal location recording again.
// Needs location permission "Always". (c) 2026 Faraz Moula. All rights reserved.
import CoreLocation
import Flutter
import UIKit

final class DutyWake: NSObject, CLLocationManagerDelegate {
  static let shared = DutyWake()
  private let manager = CLLocationManager()
  private static let key = "ft_duty_wake"

  private override init() {
    super.init()
    manager.delegate = self
    manager.allowsBackgroundLocationUpdates = true
    manager.pausesLocationUpdatesAutomatically = false
  }

  /// Called when the plugin loads (also when iOS relaunches the app for a location event): keep watching if it was on.
  func resume() {
    if UserDefaults.standard.bool(forKey: DutyWake.key) { start() }
  }

  func set(_ on: Bool) {
    UserDefaults.standard.set(on, forKey: DutyWake.key)
    on ? start() : manager.stopMonitoringSignificantLocationChanges()
  }

  private func start() {
    guard CLLocationManager.significantLocationChangeMonitoringAvailable() else { return }
    manager.startMonitoringSignificantLocationChanges()
  }

  /// "Always", "WhenInUse", "Denied" or "NotDetermined".
  func permission() -> String {
    switch manager.authorizationStatus {
    case .authorizedAlways: return "Always"
    case .authorizedWhenInUse: return "WhenInUse"
    case .denied, .restricted: return "Denied"
    default: return "NotDetermined"
    }
  }

  func locationManager(_ manager: CLLocationManager, didUpdateLocations locations: [CLLocation]) {
    // nothing to do here: being woken is enough, the app's own recording takes the points
  }

  func locationManager(_ manager: CLLocationManager, didFailWithError error: Error) {}
}
