# Installing FuelTrack on your iPhone from Windows (no Mac)

FuelTrack is built on a GitHub cloud Mac. You install it with **Sideloadly** using your normal Apple ID.

## One-time preparation (Windows PC)
1. Install **iTunes** and **iCloud** from apple.com. Use the downloads on Apple's website, not the Microsoft Store versions.
2. Install **Sideloadly** from sideloadly.io.
3. Connect the iPhone with its cable. When the iPhone asks "Trust this computer?", tap **Trust**.

## Get the app file
1. Open github.com → your **FuelTrack** repository → the **Actions** tab.
2. Click the newest green ✅ **iPhone app** run.
3. Under **Artifacts**, download **FuelTrack-iPhone-N** and unzip it. You get **FuelTrack.ipa**.

## Install
1. Open Sideloadly. Your iPhone should appear at the top.
2. Drag **FuelTrack.ipa** into Sideloadly.
3. Enter your **Apple ID** email and click **Start**. Enter your Apple ID password, and the 2-factor code if asked.
4. On the iPhone, open **Settings → General → VPN & Device Management**, tap your Apple ID, then tap **Trust**.
5. On iOS 16 or newer, also turn on **Settings → Privacy & Security → Developer Mode**. The iPhone restarts.
6. Open **FuelTrack**. Allow **Camera**, **Location → "Always"** and **Notifications**.

## First use
- **Server address:** use your PC's office network address, for example `192.168.1.20:5080`. To find it, run `ipconfig` on the server PC and look for "IPv4 Address".
- Log in with your employee number, set up your car, and mark the odometer on a photo.
- **Start trip:** photo of the odometer, then drive.
- **Stop trip:** photo of the odometer, then **Confirm**.

## The 7-day limit (free Apple ID)
Apps installed with a free Apple ID expire after 7 days. In Sideloadly, tick **Automatic refresh** (in the menu next to the IPA) so it renews the app when the iPhone is on the same Wi-Fi as the PC. Or simply reinstall it each week.

With a paid Apple Developer account, the same build can go to staff through **TestFlight**, without the 7-day limit.

© Faraz Moula. All rights reserved.
