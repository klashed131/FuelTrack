#!/usr/bin/env bash
# Prepares the generated iOS project for Tarahum Logistics (run in the cloud build after `flutter create`).
set -euo pipefail
PL=ios/Runner/Info.plist
pb() { /usr/libexec/PlistBuddy -c "$1" "$PL"; }
del() { /usr/libexec/PlistBuddy -c "Delete :$1" "$PL" 2>/dev/null || true; }

for k in CFBundleDisplayName NSCameraUsageDescription NSLocationWhenInUseUsageDescription \
         NSLocationAlwaysAndWhenInUseUsageDescription NSLocationAlwaysUsageDescription UIBackgroundModes NSAppTransportSecurity NSLocalNetworkUsageDescription NSPhotoLibraryUsageDescription NSMicrophoneUsageDescription NSMotionUsageDescription; do del "$k"; done

pb "Add :CFBundleDisplayName string Tarahum Logistics"
pb "Add :NSCameraUsageDescription string 'Tarahum Logistics uses the camera to read your odometer and fuel receipts.'"
pb "Add :NSMicrophoneUsageDescription string 'Talk to Tarahum AI (live call or voice questions) and record short voice notes about donors or items.'"
pb "Add :NSPhotoLibraryUsageDescription string 'Tarahum Logistics lets you choose a photo of a fuel invoice or your car registration card.'"
pb "Add :NSLocationWhenInUseUsageDescription string 'Tarahum Logistics records the route of your work trips to calculate distance and fuel.'"
pb "Add :NSLocationAlwaysAndWhenInUseUsageDescription string 'Allow Always so Tarahum Logistics keeps recording while the phone is locked: during work trips, a collection day, or working hours while you have a Tarahum car (as your staff agreement says).'"
pb "Add :NSLocationAlwaysUsageDescription string 'Tarahum Logistics records your route during work trips, collection days, and working hours while you have a Tarahum car.'"
pb "Add :NSMotionUsageDescription string 'Tarahum Logistics uses motion (driving or not, no location) to remind you to record a Tarahum trip you forgot. It stays on your phone.'"
pb "Add :UIBackgroundModes array"
pb "Add :UIBackgroundModes:0 string location"
pb "Add :UIBackgroundModes:1 string fetch"
pb "Add :NSLocalNetworkUsageDescription string 'Tarahum Logistics connects to your office Tarahum Logistics server on the local Wi-Fi to send trips and fuel bills.'"
# Office server is plain http on the local network
pb "Add :NSAppTransportSecurity dict"
pb "Add :NSAppTransportSecurity:NSAllowsArbitraryLoads bool true"
pb "Add :NSAppTransportSecurity:NSAllowsLocalNetworking bool true"

# Minimum iOS 15 (Xcode 27 builds iOS 15 and newer; Apple Vision, camera & location plugins)
sed -i '' "s/^# platform :ios.*/platform :ios, '15.0'/" ios/Podfile || true
grep -q "^platform :ios" ios/Podfile || sed -i '' "1s/^/platform :ios, '15.0'\n/" ios/Podfile
sed -i '' -E "s/IPHONEOS_DEPLOYMENT_TARGET = [0-9.]+;/IPHONEOS_DEPLOYMENT_TARGET = 15.0;/g" ios/Runner.xcodeproj/project.pbxproj
sed -i '' -E "s/MinimumOSVersion<\/key>[[:space:]]*<string>[0-9.]+/MinimumOSVersion<\/key><string>15.0/" ios/Flutter/AppFrameworkInfo.plist || true
# every plugin (pod) too: older plugins ask for iOS 9 or 12, which Xcode 27 no longer builds
python3 - <<'PY'
p = 'ios/Podfile'
s = open(p).read()
hook = "    target.build_configurations.each { |c| c.build_settings['IPHONEOS_DEPLOYMENT_TARGET'] = '15.0' }\n"
key = "flutter_additional_ios_build_settings(target)\n"
if hook not in s:
    if key in s:
        s = s.replace(key, key + hook)
    else:
        s += "\npost_install do |installer|\n  installer.pods_project.targets.each do |target|\n" + hook + "  end\nend\n"
open(p, 'w').write(s)
PY

# Tarahum app icon + launch screen emblem
rm -rf ios/Runner/Assets.xcassets/AppIcon.appiconset ios/Runner/Assets.xcassets/LaunchImage.imageset
cp -R ios_assets/AppIcon.appiconset ios/Runner/Assets.xcassets/
cp -R ios_assets/LaunchImage.imageset ios/Runner/Assets.xcassets/

# App version shown on the phone
echo "iOS project prepared."
