#!/usr/bin/env bash
# Prepares the generated Android project for FuelTrack (run in the cloud build after `flutter create`).
# (c) 2026 Faraz Moula. All rights reserved. Signed with the permanent key from GitHub secrets.
set -euo pipefail
A=android/app
M=$A/src/main/AndroidManifest.xml

# Icons (app icon + white status-bar icon)
cp -R android_assets/res/. $A/src/main/res/

# Keeps the notification icon in release builds (it is only referenced by name)
mkdir -p $A/src/main/res/raw
cat > $A/src/main/res/raw/keep.xml <<'EOF'
<?xml version="1.0" encoding="utf-8"?>
<resources xmlns:tools="http://schemas.android.com/tools" tools:keep="@drawable/ic_stat_fueltrack,@mipmap/ic_launcher,@mipmap/ic_launcher_round" />
EOF

# Signing key. The permanent key comes from the GitHub secrets ANDROID_KEYSTORE_BASE64 + ANDROID_KEYSTORE_PASSWORD
# (same key every build, so new versions install over the old one). Without them a temporary key is made,
# and testers must uninstall the old build before installing a new one.
if [ -n "${ANDROID_KEYSTORE_BASE64:-}" ] && [ -n "${ANDROID_KEYSTORE_PASSWORD:-}" ]; then
  echo "$ANDROID_KEYSTORE_BASE64" | base64 -d > $A/fueltrack-release.jks
  PW="$ANDROID_KEYSTORE_PASSWORD"
  echo "Signing with the permanent FuelTrack key."
else
  PW=$(head -c 24 /dev/urandom | base64 | tr -dc 'A-Za-z0-9' | head -c 24)
  keytool -genkeypair -keystore $A/fueltrack-release.jks -storetype JKS -alias fueltrack -keyalg RSA -keysize 2048 -validity 10000 \
    -storepass "$PW" -keypass "$PW" -dname "CN=FuelTrack test, O=Tarahum Charity Foundation, C=AE" >/dev/null 2>&1
  echo "!! No permanent signing key set - using a temporary key (uninstall the old app before installing this build)."
fi
printf "storePassword=%s\nkeyPassword=%s\nkeyAlias=fueltrack\nstoreFile=fueltrack-release.jks\n" "$PW" "$PW" > android/key.properties

python3 - "$M" "$A" <<'PY'
import re, sys, pathlib
manifest, app = sys.argv[1], sys.argv[2]
m = pathlib.Path(manifest).read_text()
perms = """
    <uses-permission android:name="android.permission.INTERNET" />
    <uses-permission android:name="android.permission.ACCESS_NETWORK_STATE" />
    <uses-permission android:name="android.permission.ACCESS_FINE_LOCATION" />
    <uses-permission android:name="android.permission.ACCESS_COARSE_LOCATION" />
    <uses-permission android:name="android.permission.FOREGROUND_SERVICE" />
    <uses-permission android:name="android.permission.FOREGROUND_SERVICE_LOCATION" />
    <uses-permission android:name="android.permission.WAKE_LOCK" />
    <uses-permission android:name="android.permission.CAMERA" />
    <uses-permission android:name="android.permission.RECORD_AUDIO" />
    <uses-permission android:name="android.permission.POST_NOTIFICATIONS" />
    <uses-permission android:name="android.permission.RECEIVE_BOOT_COMPLETED" />
    <uses-permission android:name="android.permission.VIBRATE" />
    <uses-feature android:name="android.hardware.camera" android:required="false" />
"""
m = re.sub(r'(<manifest[^>]*>)', r'\1' + perms, m, count=1)
m = re.sub(r'android:label="[^"]*"', 'android:label="Tarahum Logistics"', m, count=1)
m = m.replace('android:icon="@mipmap/ic_launcher"',
              'android:icon="@mipmap/ic_launcher"\n        android:roundIcon="@mipmap/ic_launcher_round"\n        android:usesCleartextTraffic="true"', 1)
# Scheduled notifications (idle alert) survive a phone restart
receivers = """
        <receiver android:exported="false" android:name="com.dexterous.flutterlocalnotifications.ScheduledNotificationReceiver" />
        <receiver android:exported="false" android:name="com.dexterous.flutterlocalnotifications.ScheduledNotificationBootReceiver">
            <intent-filter>
                <action android:name="android.intent.action.BOOT_COMPLETED"/>
                <action android:name="android.intent.action.MY_PACKAGE_REPLACED"/>
                <action android:name="android.intent.action.QUICKBOOT_POWERON" />
                <action android:name="com.htc.intent.action.QUICKBOOT_POWERON"/>
            </intent-filter>
        </receiver>
"""
m = m.replace('</application>', receivers + '    </application>', 1)
# Links (maps, phone) open in other apps on Android 11+
if '<queries>' in m:
    m = m.replace('<queries>', '<queries>\n        <intent><action android:name="android.intent.action.VIEW" /><data android:scheme="https" /></intent>\n        <intent><action android:name="android.intent.action.VIEW" /><data android:scheme="geo" /></intent>', 1)
else:
    m = m.replace('</manifest>', '    <queries>\n        <intent><action android:name="android.intent.action.VIEW" /><data android:scheme="https" /></intent>\n        <intent><action android:name="android.intent.action.VIEW" /><data android:scheme="geo" /></intent>\n    </queries>\n</manifest>', 1)
pathlib.Path(manifest).write_text(m)

# ---- app/build.gradle (Groovy) or build.gradle.kts
g = pathlib.Path(app) / 'build.gradle'
kts = not g.exists()
if kts:
    g = pathlib.Path(app) / 'build.gradle.kts'
s = g.read_text()
if not kts:
    s = s.replace('android {', '''def keystoreProperties = new Properties()
def keystorePropertiesFile = rootProject.file('key.properties')
if (keystorePropertiesFile.exists()) { keystoreProperties.load(new FileInputStream(keystorePropertiesFile)) }

android {''', 1)
    s = re.sub(r'minSdk(Version)?\s*=?\s*flutter\.minSdkVersion', 'minSdk = 23', s)
    s = re.sub(r'compileSdk(Version)?\s*=?\s*flutter\.compileSdkVersion', 'compileSdk = 35', s)
    s = re.sub(r'targetSdk(Version)?\s*=?\s*flutter\.targetSdkVersion', 'targetSdk = 34', s)
    s = re.sub(r'applicationId\s*=?\s*"[^"]*"', 'applicationId = "ae.tarahum.fueltrack"', s)
    s = re.sub(r'compileOptions\s*\{', 'compileOptions {\n        coreLibraryDesugaringEnabled true', s, count=1)
    s = s.replace('    buildTypes {', '''    signingConfigs {
        release {
            keyAlias keystoreProperties['keyAlias']
            keyPassword keystoreProperties['keyPassword']
            storeFile keystoreProperties['storeFile'] ? file(keystoreProperties['storeFile']) : null
            storePassword keystoreProperties['storePassword']
        }
    }
    buildTypes {''', 1)
    s = s.replace('signingConfig = signingConfigs.debug', 'signingConfig = signingConfigs.release\n            minifyEnabled = false\n            shrinkResources = false')
    s = s.replace('signingConfig signingConfigs.debug', 'signingConfig signingConfigs.release\n            minifyEnabled false\n            shrinkResources false')
    if 'dependencies {' in s:
        s = s.replace('dependencies {', "dependencies {\n    coreLibraryDesugaring 'com.android.tools:desugar_jdk_libs:2.0.4'", 1)
    else:
        s += "\ndependencies {\n    coreLibraryDesugaring 'com.android.tools:desugar_jdk_libs:2.0.4'\n}\n"
else:
    # v0.13.30: newer Flutter makes a Kotlin build script (build.gradle.kts)
    s = 'import java.util.Properties\nimport java.io.FileInputStream\n' + s
    s = s.replace('android {', '''val keystoreProperties = Properties()
val keystorePropertiesFile = rootProject.file("key.properties")
if (keystorePropertiesFile.exists()) { keystoreProperties.load(FileInputStream(keystorePropertiesFile)) }

android {''', 1)
    s = re.sub(r'applicationId\s*=\s*"[^"]*"', 'applicationId = "ae.tarahum.fueltrack"', s)
    s = re.sub(r'compileOptions\s*\{', 'compileOptions {\n        isCoreLibraryDesugaringEnabled = true', s, count=1)
    s = s.replace('    buildTypes {', '''    signingConfigs {
        create("release") {
            keyAlias = keystoreProperties["keyAlias"] as String?
            keyPassword = keystoreProperties["keyPassword"] as String?
            storeFile = (keystoreProperties["storeFile"] as String?)?.let { file(it) }
            storePassword = keystoreProperties["storePassword"] as String?
        }
    }
    buildTypes {''', 1)
    s = s.replace('signingConfig = signingConfigs.getByName("debug")', 'signingConfig = signingConfigs.getByName("release")\n            isMinifyEnabled = false\n            isShrinkResources = false')
    if re.search(r'^dependencies\s*\{', s, re.M):
        s = re.sub(r'^dependencies\s*\{', 'dependencies {\n    coreLibraryDesugaring("com.android.tools:desugar_jdk_libs:2.1.4")', s, count=1, flags=re.M)
    else:
        s += '\ndependencies {\n    coreLibraryDesugaring("com.android.tools:desugar_jdk_libs:2.1.4")\n}\n'
g.write_text(s)
print(s)
PY

# Newer Kotlin / Android Gradle plugin needed by the camera, location and ML Kit libraries
S=android/settings.gradle
if [ -f "$S" ]; then
  OLD_TEMPLATE=1
  sed -i -E 's/id "org.jetbrains.kotlin.android" version "[0-9.]+"/id "org.jetbrains.kotlin.android" version "1.9.24"/' "$S"
  sed -i -E 's/id "com.android.application" version "[0-9.]+"/id "com.android.application" version "8.3.2"/' "$S"
  cat "$S"
fi
W=android/gradle/wrapper/gradle-wrapper.properties
[ -n "${OLD_TEMPLATE:-}" ] && sed -i -E 's#distributionUrl=.*#distributionUrl=https\\://services.gradle.org/distributions/gradle-8.4-all.zip#' "$W"
# Every plugin is compiled against Android 36 (some plugins still say 34, which newer Android libraries refuse)
RB=android/build.gradle.kts
if [ -f "$RB" ]; then
  python3 - "$RB" <<'PY2'
import sys, pathlib
p = pathlib.Path(sys.argv[1]); s = p.read_text()
block = """subprojects {
    afterEvaluate {
        (extensions.findByName("android") as? com.android.build.gradle.BaseExtension)?.compileSdkVersion(36)
    }
}
"""
i = s.find("subprojects {")
s = s[:i] + block + s[i:] if i >= 0 else s + "\n" + block
p.write_text(s)
print(s)
PY2
fi
grep -q "android.useAndroidX" android/gradle.properties || echo "android.useAndroidX=true" >> android/gradle.properties
echo "org.gradle.jvmargs=-Xmx4G -XX:+HeapDumpOnOutOfMemoryError" >> android/gradle.properties
echo "Android project prepared."
