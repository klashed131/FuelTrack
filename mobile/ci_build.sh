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
if ! flutter build ios --release --no-codesign --build-number "$BUILD_NUMBER" -v > /tmp/fb.log 2>&1; then
  grep -E "error:|error -|Signing|requires a development team|CODE_SIGN|\*\* BUILD FAILED|note: Building targets|Swift Compiler Error" /tmp/fb.log | grep -v "^\s*$" | head -80
  grep -niE "error|signing for|team" /tmp/fb.log | grep -viE "deprecat|warning|-Werror|export |GCC_TREAT|errors-only|_ERROR|DEBUG_INFORMATION|Make sure a|Building a deployable|ios-development-team|DEVELOPMENT_TEAM =" | cut -c1-400 | head -60
  exit 1
fi
echo "== Package .ipa"
rm -rf build/ipa && mkdir -p build/ipa/Payload
cp -R build/ios/iphoneos/Runner.app build/ipa/Payload/
(cd build/ipa && zip -qry ../TarahumNexus.ipa Payload)
ls -la build/TarahumNexus.ipa
echo "== BUILD OK"
