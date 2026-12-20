#!/usr/bin/env bash
# Prepares the generated iOS project for Tarahum Logistics (run in the cloud build after `flutter create`).
set -euo pipefail
PL=ios/Runner/Info.plist
pb() { /usr/libexec/PlistBuddy -c "$1" "$PL"; }
del() { /usr/libexec/PlistBuddy -c "Delete :$1" "$PL" 2>/dev/null || true; }

for k in CFBundleDisplayName NSCameraUsageDescription NSLocationWhenInUseUsageDescription \
         NSLocationAlwaysAndWhenInUseUsageDescription NSLocationAlwaysUsageDescription UIBackgroundModes NSAppTransportSecurity NSLocalNetworkUsageDescription NSPhotoLibraryUsageDescription NSMicrophoneUsageDescription; do del "$k"; done

pb "Add :CFBundleDisplayName string Tarahum Logistics"
pb "Add :NSCameraUsageDescription string 'Tarahum Logistics uses the camera to read your odometer and fuel receipts.'"
pb "Add :NSMicrophoneUsageDescription string 'Hold the talk button to record a short voice note about a donor or an item, instead of typing.'"
pb "Add :NSPhotoLibraryUsageDescription string 'Tarahum Logistics lets you choose a photo of a fuel invoice or your car registration card.'"
pb "Add :NSLocationWhenInUseUsageDescription string 'Tarahum Logistics records the route of your work trips to calculate distance and fuel.'"
pb "Add :NSLocationAlwaysAndWhenInUseUsageDescription string 'Allow Always so Tarahum Logistics can keep recording your work trip while the phone is locked. Location is recorded only while a trip is running.'"
pb "Add :NSLocationAlwaysUsageDescription string 'Tarahum Logistics records your route only while a work trip is running.'"
pb "Add :UIBackgroundModes array"
pb "Add :UIBackgroundModes:0 string location"
pb "Add :UIBackgroundModes:1 string fetch"
pb "Add :NSLocalNetworkUsageDescription string 'Tarahum Logistics connects to your office Tarahum Logistics server on the local Wi-Fi to send trips and fuel bills.'"
# Office server is plain http on the local network
pb "Add :NSAppTransportSecurity dict"
pb "Add :NSAppTransportSecurity:NSAllowsArbitraryLoads bool true"
pb "Add :NSAppTransportSecurity:NSAllowsLocalNetworking bool true"

# Minimum iOS 14 (Apple Vision text recognition, camera & location plugins)
sed -i '' "s/^# platform :ios.*/platform :ios, '14.0'/" ios/Podfile || true
grep -q "^platform :ios" ios/Podfile || sed -i '' "1s/^/platform :ios, '14.0'\n/" ios/Podfile
sed -i '' -E "s/IPHONEOS_DEPLOYMENT_TARGET = [0-9.]+;/IPHONEOS_DEPLOYMENT_TARGET = 14.0;/g" ios/Runner.xcodeproj/project.pbxproj

# Tarahum app icon + launch screen emblem
rm -rf ios/Runner/Assets.xcassets/AppIcon.appiconset ios/Runner/Assets.xcassets/LaunchImage.imageset
cp -R ios_assets/AppIcon.appiconset ios/Runner/Assets.xcassets/
cp -R ios_assets/LaunchImage.imageset ios/Runner/Assets.xcassets/

# App version shown on the phone
echo "iOS project prepared."
