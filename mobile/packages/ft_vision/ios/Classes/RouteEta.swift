// v0.13.53 (23 Dec 2026), agreed with Faraz Moula: driving time WITH LIVE TRAFFIC from the van to the donors, worked out on
// the iPhone by Apple Maps (part of iOS: free, no key). One request at a time, as Apple asks; Apple may refuse when asked
// too often, then the app keeps its last answer. (c) 2026 Faraz Moula. All rights reserved.
import Flutter
import MapKit

enum RouteEta {
  /// to: [{id, lat, lng}] -> [{id, km, min}] (only the ones Apple answered)
  static func run(fromLat: Double, fromLng: Double, to: [[String: Any]], result: @escaping FlutterResult) {
    var out: [[String: Any]] = []
    let from = MKMapItem(placemark: MKPlacemark(coordinate: CLLocationCoordinate2D(latitude: fromLat, longitude: fromLng)))
    func next(_ i: Int) {
      if i >= to.count { DispatchQueue.main.async { result(out) }; return }
      let t = to[i]
      guard let id = t["id"] as? String, let lat = t["lat"] as? Double, let lng = t["lng"] as? Double else { next(i + 1); return }
      let req = MKDirections.Request()
      req.source = from
      req.destination = MKMapItem(placemark: MKPlacemark(coordinate: CLLocationCoordinate2D(latitude: lat, longitude: lng)))
      req.transportType = .automobile
      req.departureDate = Date()   // now: Apple uses the live traffic
      MKDirections(request: req).calculateETA { resp, _ in
        if let r = resp {
          out.append(["id": id, "km": r.distance / 1000.0, "min": r.expectedTravelTime / 60.0])
        }
        next(i + 1)
      }
    }
    DispatchQueue.main.async { next(0) }
  }
}
