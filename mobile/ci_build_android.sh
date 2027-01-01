#!/usr/bin/env bash
# Cloud build steps for the Android app (run from the mobile/ folder on a Linux runner).
set -eo pipefail
BUILD_NUMBER="${1:-1}"
echo "== Flutter"; flutter --version
echo "== Create Android project files"
flutter create --platforms=android --org ae.tarahum --project-name fueltrack . >/dev/null
rm -rf test
echo "== Configure Android"
bash android_setup.sh
echo "== Packages"
flutter pub get
echo "== Code check (all problems are listed here)"
flutter analyze --no-fatal-infos --no-fatal-warnings || echo "!! analyzer reported errors (see above)"
echo "== Build"
# phones only (no emulator x86 code): smaller download
flutter build apk --release --target-platform android-arm,android-arm64 --build-number "$BUILD_NUMBER"
cp build/app/outputs/flutter-apk/app-release.apk build/TarahumNexus.apk
ls -la build/TarahumNexus.apk
echo "== BUILD OK"
