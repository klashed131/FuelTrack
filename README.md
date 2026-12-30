# FuelTrack — Server + Web Dashboard (v0.3)

For **Tarahum Charity Foundation**. © Faraz Moula. All rights reserved.

Company fuel-card and trip tracking: staff log work trips from their phone (odometer photo + GPS),
submit fuel bills, and request card top-ups. The server checks everything, calculates fuel use and
cost, raises findings, and builds the justification for each top-up.

This package contains **the server, the database and rules, and the web dashboard** (in
`src/FuelTrack.Server/wwwroot`). The mobile app (iPhone/Android) connects to the same server.

## What's new in v0.12 (fleet collections)
- **Day trip and stops:** each stop shows driving, nearly there, waiting for the donor and loading,
  with the road distance, time and fuel to it. Calls to the donor are counted. The van's real
  stopping point becomes the donor's pin for next time. Stops can be ordered nearest or farthest
  first, the schedule can be uploaded from Excel, and the day ends only after the last stop.
- **Items:** the team photographs the items, the AI groups and counts them and suggests the
  condition (New, Excellent, Good, Rejected), and the driver confirms with taps. Rejections need a
  reason. Values are low-end estimates of UAE second-hand prices.
- **Voice notes:** drivers hold a button and speak in any language. Notes are saved in English and
  Arabic. No typing.
- **Reports:** a branded day report (English or Arabic, PDF when Edge or Chrome is on the server),
  collection summaries by area, driver, vehicle and donor, and the rejected-items list.
- **Fleet vehicles:** register details, renewals and service reminders, a timeline of every
  document (read by the AI and confirmed by a person), cost per km, market value estimate, a cost
  and history report, and a fleet cost report. ENOC VIP statements give the real litres.
- **Fuel calculation fixes:** three bugs found in the audit are fixed (unlogged km, fills without
  odometer, the distance used when odometer and GPS disagree). Each car's trips use the maker's
  official figure × 1.20 for UAE driving. The figure from the bills is shown only as a check.
  Changing a figure needs its source, is logged and recalculates trips from a chosen date.
- **Own-pocket fuel:** staff can mark a bill as paid from their own pocket. Those litres first pay
  back Tarahum fuel used for personal driving, and the rest is their own fuel, used first when
  they drive for themselves.
- **AI services (Settings):** an Anthropic key (photos, documents, prices, translation), an OpenAI
  key (voice to text) and an optional Google Maps key. Everything works without them, with the
  office filling in by hand.

## What's new in v0.3
- **Branding:** the organisation name and logo (Settings → Branding) appear on the login page,
  the dashboard and printed reports. The developer credit (© Faraz Moula, all rights reserved) is
  part of the software.
- **Top-up approval chain:** Staff → Direct manager → Procurement manager → Processed by
  procurement (card loaded). Any stage can ask the employee for more explanation or documents, and
  the reply returns the request to that stage.
- **Staff portal:** staff log in to *My dashboard* to see their card balance, trips, bills and items
  to explain, request top-ups, reply and upload documents.
- **Smarter findings:** only things that need verifying are counted. Minor context (weekend trip,
  auto-ended trip, higher fuel grade) is kept as a *note* that never blocks a top-up. Small
  differences are ignored (under 50 AED, under 3 km, fills under 10 L). All of these limits are in
  Settings.
- **Automatic fuel prices:** searches trusted UAE news outlets around the change of month and
  saves the prices only when two independent sources agree. Otherwise you get a one-click
  confirmation. Trips and bills are re-calculated when a price is saved.
- **Sync notifications:** when a phone sends data, the employee (and their manager) are notified
  of what arrived and whether anything needs checking.

## Roles
| Role | Can do |
|---|---|
| Staff | Own dashboard, trips, bills, top-up requests, replies and documents |
| Direct manager | Their team: review trips and bills, approve top-ups (stage 1) |
| Procurement manager | Everyone (view), approve top-ups (stage 2) |
| Procurement | Everyone (view), process approved top-ups (load the card and record a reference) |
| Finance | Everyone (view), cards, prices, reports |
| Admin | Everything, including employees, settings, branding and acting at any stage |

## Web dashboard

Start the server, then open **http://localhost:5080** in a browser. From another office PC, use
`http://<server-pc-name>:5080`. Log in with your admin account.

| Page | What it is for |
|---|---|
| Overview | All drivers for a month: trips, km, fuel the trips need, fuel bills, difference, findings, status |
| Driver report | One driver's month: plain-language summary, findings, trips, bills. Use **Print / Save as PDF** |
| Trips | Every trip, with a map of the route, odometer photos (OCR reading vs confirmed), findings and review |
| Fuel bills | Receipt photos and checks. Verify or reject |
| Top-up requests | The automatic justification and the employee's explanation. Approve, reject or ask for info |
| Findings | Every caution. Resolve or dismiss each one with a note |
| Setup | Employees, cars, ENOC cards (with top-ups), fuel prices, settings and limits |

**Demo data:** Settings → *Create demo data* adds 6 sample drivers, a manager, cars, cards, this
month's trips with GPS routes, bills and top-up requests, including some planted problems.
*Remove all demo data* deletes it all and leaves your real data untouched. Demo logins are
`DEMO-001`…`DEMO-006` and `DEMO-M01` (manager), password `Demo@1234`.

The map uses OpenStreetMap and needs internet access on the PC viewing the dashboard.

### One-click install / upgrade (recommended)
Every new version comes as **one file**: `FuelTrack-Upgrade-vX.bat`. Double-click it and click **Yes**
when Windows asks for permission. It does the rest:

1. Checks .NET 8, SQL Server and the database tool
2. Stops the running server
3. Backs up the code, the app and the **database** (keeps the last 10 backups in `C:\FuelTrack\backups`)
4. Installs the new code in `C:\FuelTrack\source`. Your settings (`appsettings.json`) and database
   history (`Migrations`) are never overwritten
5. Updates the database structure if the new version needs it
6. Builds and installs to `C:\FuelTrack\app`, as the Windows service **FuelTrack Server**. It starts
   with Windows, restarts itself if it crashes, and needs no PowerShell window
7. Starts it, checks it is healthy, and opens the dashboard. If the new version does not start, it
   **puts the previous version back** automatically

A log of every upgrade is saved in `C:\FuelTrack\logs`.

### Upgrading from v0.1 by hand (only if you are not using the one-click file)
1. Stop the server (**Ctrl + C** in its window).
2. Extract the new zip **over the existing folder** and choose *Replace* when asked. Your
   `Migrations` folder is kept. v0.2 has no database changes, so no new migration is needed.
3. Run `dotnet run` again in `src\FuelTrack.Server` and open http://localhost:5080

```
FuelTrack/
├─ src/FuelTrack.Core/          Business rules (no dependencies) — shared logic
│   ├─ Domain/                  Data model: employees, cars, cards, trips, GPS, odometer, bills, top-ups, flags
│   ├─ Calc/                    GPS distance clean-up, fuel/cost calculation, learned consumption
│   ├─ Ocr/OdometerReader.cs    Picks the odometer number out of OCR text (ignores trip meter/range, votes across frames)
│   ├─ Rules/                   Findings ("flags") and all adjustable thresholds
│   ├─ Reports/                 Top-up justification + driver monthly summary (plain language)
│   └─ Prices/                  Reads monthly UAE fuel prices from a web page
├─ src/FuelTrack.Server/        ASP.NET Core 8 API + SQL Server (runs as a Windows Service)
└─ tests/FuelTrack.Core.Tests/  Self-test of all rules (29 checks)
```

---

## 1. What you need on the Windows server

| Item | Notes |
|---|---|
| .NET 8 SDK | https://dotnet.microsoft.com/download/dotnet/8.0 (SDK to build; the runtime alone is enough to run a published build) |
| SQL Server 2019+ | **SQL Server Express** (free) is fine for 50+ staff |
| Disk space | Photos ≈ 0.3–0.5 MB each. 50 drivers × ~4 trips/day × 2 photos ≈ 2–3 GB per year |
| Open port | 5080 on the office LAN (Windows Firewall) |

## 2. First build and run

```powershell
cd FuelTrack
dotnet run --project tests\FuelTrack.Core.Tests      # should end with "29 passed, 0 failed"

# Create the database migration once (lets the database upgrade safely in future versions)
dotnet tool install --global dotnet-ef
cd src\FuelTrack.Server
dotnet ef migrations add Initial
dotnet run
```

Open http://localhost:5080/swagger to see and test every API call.

**Settings** are in `src/FuelTrack.Server/appsettings.json`:

- `ConnectionStrings:Default`: your SQL Server. The default is `localhost\SQLEXPRESS` with Windows login.
- `Storage:Root`: where photos and login keys are stored (default `C:\FuelTrackData`). Back this folder up.
- `Seed:AdminPassword`: the first admin password (user `admin`). You must change it on first login.
- `FuelPrices:SourceUrls`: web pages that announce the monthly UAE prices (see section 5).
- `Routing:OsrmBaseUrl`: optional road-route server for detour checks (see section 8).

## 3. Install as a Windows Service (always running)

```powershell
cd src\FuelTrack.Server
dotnet publish -c Release -o C:\FuelTrack\server
sc.exe create "FuelTrack Server" binPath= "C:\FuelTrack\server\FuelTrack.Server.exe" start= auto
sc.exe start "FuelTrack Server"
New-NetFirewallRule -DisplayName "FuelTrack 5080" -Direction Inbound -Protocol TCP -LocalPort 5080 -Action Allow
```

The service account must have access to SQL Server. Either give `NT AUTHORITY\SYSTEM` a SQL login,
or run the service under a domain or service account.

**To upgrade later:** stop the service, publish the new version into the same folder, then start it.
The database upgrades itself on start.

## 4. Phones syncing from outside the office (Cloudflare Tunnel, recommended)

On the office LAN, phones reach `http://<server-name>:5080` directly. From outside, use a
Cloudflare Tunnel. It opens no router ports and gives you HTTPS:

1. Create a free Cloudflare account and install `cloudflared` on the server as a service.
2. Create a tunnel that points to `http://localhost:5080`.
3. To start you can use a free `*.trycloudflare.com` address. When you get your own domain, point
   `fueltrack.yourcompany.ae` at the same tunnel.
4. Put both addresses in **Admin → Settings → ServerAddresses** (LAN first, internet second).
   Phones pick up the list on their next sync, so changing to a domain later needs no app update.

## 5. Fuel prices (automatic monthly check)

- November and December 2026 prices come pre-loaded (Special 95 = 3.16 AED/L for December).
- Every 6 hours the server checks whether this month's prices exist. If they don't, it reads the
  pages listed in `FuelPrices:SourceUrls`. It only accepts a page that names the current month and
  contains all three petrol grades. Choose 1–3 reliable pages that publish the monthly
  announcement and test them with **POST /api/admin/prices/check-now**.
- If the prices are still missing from the 2nd of the month, Admins get a notification and can
  enter them by hand (**POST /api/admin/prices**). Until then, calculations use last month's price.

## 6. Roles

| Role | Can do |
|---|---|
| Employee | Own trips, bills and top-up requests (mobile app) |
| Manager | Everything for their team: view, review trips and bills, approve top-ups |
| Finance | All employees: cards, top-ups, reports, exports, prices |
| Admin | Everything, plus employees, settings and the audit log |

Nobody can approve their own request. Every important action is written to the audit log.

## 7. How the main rules work

**Trip distance.** The confirmed odometer (end − start) is the official distance. The GPS track is
cleaned up (inaccurate points, impossible jumps and parked "drift" are removed) and used as a
cross-check. A difference above **15%** raises a flag. With no odometer pair, GPS distance is used.

**Fuel and cost.** litres = km × the car's L/100 km. The rated figure × 1.15 (city factor) is used
until the car's real consumption is learned from full-tank fills. Cost = litres × the official
price for that month and the car's fuel grade.

**Odometer OCR (`OdometerReader`).** The phone reads 5–10 frames inside the car's marked area.
This logic then:
- fixes common OCR letter mix-ups (O→0, S→5, B→8)
- ignores trip meters (numbers with a decimal) and numbers with the wrong digit count
- rejects anything lower than the last reading
- picks the value closest to *last reading + GPS km*

It returns High, Medium or Low confidence. Staff confirm or correct the value, and corrections are
kept with the photo.

**Findings (flags):**
- odometer vs GPS mismatch
- odometer went backwards
- GPS gap while moving
- fake GPS
- weekend or after-hours trip
- trip auto-ended
- odometer corrected by hand
- detour
- duplicate receipt (same number or same photo)
- fill larger than the tank
- wrong fuel grade
- price ≠ official price
- litres × price ≠ total
- fuel bought with no trips logged

**Top-up request.** The employee previews the automatic justification: receipts since the last
top-up, compared with the fuel their logged trips need, plus the estimated card balance and open
findings. If spending is more than **15%** above expected, the card should still have money left,
or there are open findings, the employee must write a justification first. The manager or Finance
then approves, rejects, or asks for more information. Approval records the top-up on the card.

All thresholds can be changed in **Admin → Settings** (`GET`/`PUT /api/admin/settings`).

## 8. Optional: road-route check (detours)

To compare driven km with the expected road route, run an OSRM routing server with the UAE map,
for example in Docker on any PC, then set `Routing:OsrmBaseUrl` (such as `http://localhost:5000`).
Without it, everything else works normally and this one check is skipped.

## 9. API overview

| Area | Calls |
|---|---|
| Login | `POST /api/auth/login` → accessToken + refreshToken · `POST /api/auth/refresh` · `GET /api/auth/me` · `POST /api/auth/change-password` |
| Phone sync | `POST /api/sync/push` (trips, stops, GPS points, odometer readings, receipts; safe to repeat) · `GET /api/sync/pull` (cars, cards + balance, prices, settings, recent trips with findings, notifications) |
| Photos | `POST/GET /api/files/{odometer\|receipt\|odoref}/{id}` |
| Cars | `POST/PUT /api/vehicles` · `PUT /api/vehicles/{id}/odometer-profile` (marked area + display type) · `POST /api/vehicles/odometer-check` |
| Review | `GET /api/trips` · `GET /api/trips/{id}` (map track, photos, findings) · `POST /api/trips/{id}/review` · `GET /api/receipts` · `POST /api/receipts/{id}/review` · `GET /api/flags` · `POST /api/flags/{id}/resolve` |
| Top-ups | `POST /api/topups/preview` · `POST /api/topups` · `POST /api/topups/{id}/justify` · `GET /api/topups` · `POST /api/topups/{id}/decide` |
| Reports | `GET /api/reports/overview?month=2026-12` · `GET /api/reports/driver/{id}?month=2026-12` · `GET /api/reports/export/trips` · `GET /api/reports/export/receipts` (CSV for Excel) |
| Admin | employees, cards (+ manual top-ups), vehicles, prices, settings, devices (last sync per phone), audit log |

## 10. Next parts

1. **Mobile app (Flutter, iPhone first).** Login, car setup with the marked odometer area, guided
   odometer camera (Apple Vision OCR), start/stop trip with lock-screen Live Activity, idle alerts,
   receipt capture, offline storage, sync.
2. **Later.** Excel/PDF report files, email notifications, optional on-server AI summaries.
