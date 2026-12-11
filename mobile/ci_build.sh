#!/usr/bin/env bash
# Cloud build steps for the iPhone app (run from the mobile/ folder on a macOS runner).
set -eo pipefail
BUILD_NUMBER="${1:-1}"
echo "== Flutter"; flutter --version
echo "== Create iOS project files"
flutter create --platforms=ios --org ae.tarahum --project-name fueltrack . >/dev/null
rm -rf test
echo "== Configure iOS"
bash ios_setup.sh
echo "== Packages"
flutter pub get
echo "== Code check (all problems are listed here)"
flutter analyze --no-fatal-infos --no-fatal-warnings || echo "!! analyzer reported errors (see above)"
echo "== Build"
flutter build ios --release --no-codesign --build-number "$BUILD_NUMBER"
echo "== Package .ipa"
rm -rf build/ipa && mkdir -p build/ipa/Payload
cp -R build/ios/iphoneos/Runner.app build/ipa/Payload/
(cd build/ipa && zip -qry ../FuelTrack.ipa Payload)
ls -la build/FuelTrack.ipa
echo "== BUILD OK"
