# Tarahum BMS for Android — 1.0.0

A connected Android phone/tablet app for the existing Windows BMS server.
The app loads the current server interface; it does not contain a second set
of forms, accounts, eligibility rules, item lists or distribution records.

## Install and connect

1. Copy `Tarahum_BMS_Android_v1.0.0.apk` to the Android device and open it.
2. If Android requests it, allow the browser/Files app used for this installation
   to install this APK. Keep Play Protect and device security enabled.
3. Open **Tarahum BMS** and enter the same BMS server address as the iPad app,
   for example `http://192.168.1.20:8765`. The IP above is an example.
4. Connect to the office network, keep the Windows BMS server running, tap
   **Connect**, then sign in with the existing BMS username/password.
5. Test one device before distributing the APK to the rest of the team.

Supports Android 8.0 (API 26) or later. Keep Android System WebView updated.
No Apple account, Sideloadly, Google Play publishing or Play account is needed
for installing this signed APK directly.

## Included

- Configurable local server address with connection check.
- Existing BMS staff/admin permissions, Arabic/English pages, sections, eligibility,
  token rules, digital signatures, history, cancellation, corrections and reports.
- Native camera and image selection for both Emirates ID positions.
- Photo rotation/resizing and the existing authenticated Windows OCR service.
- Neutral 1st/2nd ID labels in the native scan prompt and scanner result review.
- PDF/JPG/report downloads with Android's Save dialog; server filenames retained.
- Merged PDF downloads handled as checked binary chunks rather than browser popups.
- Native JPG export, server refresh, eligibility self-check and back navigation.
- Save-aware refresh/navigation confirmations and a mobile Android heartbeat.
- Current forms are loaded from the server, avoiding an embedded outdated copy.
- Same-origin restrictions, SSL error cancellation, no broad file/storage permission,
  private temporary files, and disabled backup/device-transfer of app data.

## Operation and limitations

This is **Connected BMS mode**. The Windows server is required for login,
eligibility, OCR, saving and obtaining archived documents. It is not a separate
fully offline native database and does not implement iOS VisionKit automatic
card-edge cropping. Take a clear centred photo or select a clear saved image.
Existing BMS form/draft behaviour is provided by the server interface.

Use the latest server upgrade for the latest forms and session rules.
With the device-session upgrade installed, Android is a mobile session: signing
in with the same employee on Android replaces their prior iPad/phone session;
one desktop web session may remain active alongside it.

Do not uninstall the app just to install a future update. Preserve the signing
backup and increase `versionCode` when producing updates with the same key.

## Source and rebuilding

Open this folder in Android Studio with JDK 17 and Android SDK 35. The Gradle
wrapper is pinned to Gradle 8.11.1, and the Android plugin to 8.9.2.

To build a production-signed update, set environment variables locally:
`BMS_KEYSTORE_FILE` to your private PKCS12 signing file and
`BMS_KEYSTORE_PASSWORD` to its password. The alias is `tarahum-bms`.
Then run `gradlew.bat :app:assembleRelease` on Windows.

The private signing backup is supplied separately inside the source/backup ZIP.
It must not be uploaded to a public repository or shared with employees.

## Validation

Release compilation, Android lint, APK signature verification, server-address
origin checks, scanner/CSRF integration tests and binary download chunk tests
were run. Camera/gallery, OEM file pickers, physical-device signatures and the
real office Wi-Fi/server connection require on-device testing. No physical
Android device or emulator verification is claimed.
