# PlayAsTV

## PC playback in this fork

**GTA VI cloud streaming is still unavailable on PC.** This fork displays
`DeviceTypeNotAllowed` when Xbox rejects a session. The status bar then offers
**Remote Play from your Xbox**. The browser only opens when you choose it.

To play GTA VI from your own Xbox Series X|S, install the game on the console
and [enable remote features](https://news.xbox.com/en-us/2026/11/23/grand-theft-auto-vi-xbox-cloud-and-remote-play/).
Open [Xbox Remote Play](https://play.xbox.com/remoteplay) or run
`PlayAsTV.exe --remote-play`. This switch opens Microsoft's page in your
default browser and exits before loading the client profile, WebView2 or logging.
Your console runs the game and sends the video to your PC.

## Upstream project

[![CI](https://github.com/Ayremback/PlayAsTV/actions/workflows/build.yml/badge.svg)](https://github.com/Ayremback/PlayAsTV/actions/workflows/build.yml)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/download/dotnet/8.0)
[![Platform](https://img.shields.io/badge/platform-Windows%20x64-blue)](#build--run)
[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](LICENSE)
[![Release](https://img.shields.io/github/v/release/Ayremback/PlayAsTV?include_prereleases)](https://github.com/Ayremback/PlayAsTV/releases)
[![Status](https://img.shields.io/badge/GTA%20VI%20cloud-blocked-red)](#honest-status)
[![Status](https://img.shields.io/badge/Fortnite%20cloud-works-success)](#honest-status)

**TL;DR:** PlayAsTV is a Windows **WebView2 research client** that opens Xbox Cloud
Gaming as a **Samsung Tizen TV**. **Fortnite cloud works.** **GTA VI cloud does
not** — Xbox returns `DeviceTypeNotAllowed` because the title only allows attested
`XBOXONE` / `SCARLETT` / `SAMSUNGTV`. Spoofing UA / Tizen JS / headers cannot mint
those device types. This repo exists so others **reuse the probe** and **skip the
dead ends**.

> Not a GTA VI unlocker. Not a hardware-attestation bypass.

## Honest status

| Title | Result |
| --- | --- |
| **Fortnite** (cloud) | **Works** — session + video stream (`/stream/` + `<video>`) |
| **GTA VI** (cloud, product `9NL3WWNZLZZN`) | **Does not work** — `DeviceTypeNotAllowed` |

| People often try | What we proved |
| --- | --- |
| “Just use a Tizen User-Agent” | UI can look like a TV; session still refused |
| Fake `SAMSUNGTV` on `device.auth` | **400** empty body (not forgeable) |
| TV offerings (`xgputv`, …) | **403** `OfferingAccessDenied` |
| Perfect Tizen JS bridge | Page launches `org.tizen.xbox.Service`, then still **400** |
| Patch session body `deviceType` | Ignored; same `DeviceTypeNotAllowed` |

GTA VI only allows attested device types:

```json
"allowedDeviceTypes": ["XBOXONE", "SCARLETT", "SAMSUNGTV"]
```

A WebView2 spoof on Windows **cannot** mint those types.

Captured UI message (French locale):

> Ce jeu n'est pas disponible sur cet appareil. Impossible de démarrer votre session de streaming de jeu.

API body:

```json
{
  "code": "DeviceTypeNotAllowed",
  "statusCode": 400,
  "message": "User is not allowed to play title GRANDTHEFTAUTOVI. Auth Status Code: DeviceTypeNotAllowed"
}
```

Full lab notes: [`RESEARCH.md`](RESEARCH.md) · French original: [`ESSAIS.md`](ESSAIS.md) ·  
Community thread: [Findings & discussion (#1)](https://github.com/Ayremback/PlayAsTV/issues/1) ·  
Download: [Releases](https://github.com/Ayremback/PlayAsTV/releases)

---

## Table of contents

1. [The real gate](#the-real-gate)
2. [Do not retest — proven dead ends](#do-not-retest--proven-dead-ends)
3. [What works](#what-works)
4. [Reproduce the GTA VI refusal](#reproduce-the-gta-vi-refusal)
5. [Build & run](#build--run)
6. [App reference](#app-reference)
7. [Repository layout](#repository-layout)
8. [Auth chain (removed from code)](#auth-chain-removed-from-code)
9. [On-screen status bars](#on-screen-status-bars)
10. [Controllers](#controllers)
11. [Privacy](#privacy)
12. [Open vs closed paths](#open-vs-closed-paths)
13. [Screenshots](#screenshots)
14. [Contributing](#contributing)
15. [License](#license)

---

## The real gate

There are **two** “TV” layers. Only one decides streaming.

```mermaid
flowchart TB
  subgraph A["Layer A — Front (WebView2)"]
    UA["Tizen UA / js_env / X-MS-Device-Info"]
    Bridge["Tizen JS bridge"]
    UI["Page may look like a supported TV"]
  end
  subgraph B["Layer B — GSSV service (authority)"]
    DA["device.auth"]
    XSTS["user.auth → XSTS → login/user"]
    GS["gsToken with signed devicetype"]
    SESS["/v5/sessions/cloud/play"]
  end
  A -->|"does not decide title auth"| B
  DA --> XSTS --> GS --> SESS
  SESS -->|"GTA VI"| DENY["400 DeviceTypeNotAllowed"]
```

**Golden rule:** if your idea only changes Layer A, it will not unlock GTA VI.
If it cannot produce an **attested** `devicetype` inside `gsToken` (Layer B),
you get the same error.

---

## Do not retest — proven dead ends

| # | Tempting idea | Observed result | Why it fails |
| --- | --- | --- | --- |
| 1 | Tizen UA + GUID + TV cookie / `simulateTV` | TV-looking UI, no GTA stream | Front classification ≠ service auth |
| 2 | Replay page `XBL3.0` as a user token | `XErr 2148916262` | After `;` it is already an XSTS bound to another device proof |
| 3 | `DeviceType: SAMSUNGTV` / `SCARLETT` / `XBOXONE` on PoP `device.auth` | **400** empty body | Not in the public enum for that branch |
| 4 | Console `SP_JWT` + fake attestation / BootLog / cert | **400** empty body | Real hardware attestation required |
| 5 | Only change `x-ms-device-info` | Still `DeviceTypeNotAllowed` | Descriptive header, not the signed type |
| 6 | Add `deviceType` / `deviceTypes` to session body | Ignored / same 400 | Server does not trust client fields for this |
| 7 | Offerings `xgputv` / `xgpusamsungtv` / `samsungtv` | **403** `OfferingAccessDenied` | Reserved to provisioned TV/console apps |
| 8 | Offering `xgpuconsole` | login 200, still Android `devicetype` → session 400 | Offering does not relax title allow-list |
| 9 | “Perfect” Tizen bridge (`org.tizen.xbox` + `.Service`) | Service launches, then session **400** | JS is satisfied; GSSV still refuses |
| 10 | Profile `xsts_token` replacement on `login/user` | Useless without an attested token | You cannot invent a valid `SAMSUNGTV` XSTS |

**Spoof ≠ attestation.**

---

## What works

| Area | Status |
| --- | --- |
| Microsoft sign-in in WebView2 | OK (cookies in local WebView2 profile) |
| Tizen 8 spoof (UA, `js_env`, headers) | OK for UI “TV” behaviour |
| Tizen bridge (`js_bridge`) | OK — resolves `tizen.*` / `webapis.*`; launches `org.tizen.xbox.Service` |
| Fortnite cloud | OK |
| Diagnostics | OK — `session-app`, `message-ui`, GSSV events (secrets redacted on write) |
| DualSense | OK via DS4Windows → virtual Xbox 360 (XInput) |

Internal “stream started” rule (avoid false positives on home pages):

```text
location.href contains "/stream/"  AND  document.querySelectorAll("video").length > 0
```

---

## Reproduce the GTA VI refusal

### Prerequisites

- Windows 10/11 x64  
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)  
- [WebView2 Evergreen](https://developer.microsoft.com/microsoft-edge/webview2/)  
- A Microsoft / Xbox account that can play the title **on an allowed device** (so you do not confuse entitlement issues with `DeviceTypeNotAllowed`)

### Steps

```powershell
dotnet build -c Release
dotnet run -c Release -- --profil=gta
```

1. Sign in if needed (or use `--profil=connexion` once, spoof off).  
2. Start GTA VI cloud (URL is in the profile).  
3. Click **Play** / **Jouer** (no auto-click in current build).  
4. Open diagnostics (**F12**) and/or read logs next to the executable.

### Expected signals

- `session-app` with **status 400**  
- Body containing `DeviceTypeNotAllowed`  
- Optional `message-ui` with the French refusal text above  

### Sanity check

```powershell
dotnet run -c Release -- --profil=fortnite
```

If Fortnite streams and GTA refuses, you are looking at the **title / device-type** wall — not a generic client bug.

---

## Build & run

Run the offline playback tests on Windows with `dotnet test tests/PlayAsTV.Tests.csproj -c Release`.
The tests use synthetic session responses and video states. They require no Xbox account.

```powershell
dotnet build -c Release
dotnet run -c Release                          # config.json (Fortnite by default)
dotnet run -c Release -- --profil=fortnite
dotnet run -c Release -- --profil=gta
```

Optional: `--cookies-tiers=autoriser` for third-party cookies during auth.

### Profiles

| Profile | Role |
| --- | --- |
| `fortnite` | Positive control — cloud title that **works** |
| `gta` | GTA VI + Tizen spoof + bridge — expected refusal |
| `gta-token` | Same as `gta` + empty `xsts_token` hook |
| `tizen8-console` | Tizen UA + spoof GUID + bridge — reference refusal run |
| `gta-sans-spoof` | Same title, **no** spoof — control |
| `connexion` | Spoof off — clean sign-in |
| `tizen7` / `tizen8` | UA variants |

See [App reference](#app-reference) for the full JSON field list. Starter file:
[`config.example.json`](config.example.json).

Publish (single-file, framework-dependent):

```powershell
dotnet publish -c Release -o .\publish
```

---

## App reference

### Window & defaults

- Borderless, maximized (no Windows title bar).
- **F12 diagnostics panel starts closed.** It does **not** auto-open on page
  errors or `login_required` signals (those go to logs only).
- Thin status bars stay visible (top = video probe, bottom = Xbox cookies).
  **F11** hides them for a clean view.
- Microsoft OAuth may open a separate **Xbox sign-in** window (same WebView2 profile).
- In-app chrome is English; Xbox/Microsoft pages follow your account locale.

### CLI

| Argument | Meaning |
| --- | --- |
| *(none)* | Load `config.json` next to the exe |
| `--profil=name` | Load `profils\name.json` next to the exe |
| `--cookies-tiers=autoriser` | Relax third-party cookie partitioning (helps some auth flows) |

### Keyboard shortcuts

| Key | Action |
| --- | --- |
| **Esc** | Quit |
| **F2** | Game page (`fiche_url`, else `stream_url`) |
| **F6** | Library (`bibliotheque_url`; default FR Xbox Play hub if omitted) |
| **F7** | Launch URL (`lancement_url`) + start 90 s video probe |
| **F8** | Mark error / capture page into session log |
| **F11** | Screenshot mode — hide status bars + ensure F12 closed |
| **F12** | Toggle diagnostics panel |

Blocked so they do not fight the host: **F5**, **Ctrl+R**, **Ctrl+W**, **Ctrl+P**, **Ctrl+F**.

### F12 panel (manual only)

- Live journal + JS probe (UA / platform / screen vs profile; OK/DIFF)
- Gamepad list from the page Gamepad API
- **Export report** → `%LOCALAPPDATA%\PlayAsTV\rapport-*.txt`
- **Clear cookies** → wipes WebView2 profile cookies (sign-out)
- **Set current page as game / library page** → writes `fiche_url` /
  `bibliotheque_url` into the **active** JSON profile on disk
- **Copy current URL** / **Capture current page**

### Profile JSON fields

| Field | Required | Notes |
| --- | --- | --- |
| `stream_url` | yes | Absolute http(s) start URL |
| `collect_mode` | yes | `complet` (log requests), `redirections`, or `silence` |
| `spoof` | yes | `false` = stock WebView2 UA, no headers, no JS inject |
| `user_agent` + `ua_suffix_token` | if spoof | Concatenated; also passed as Chromium `--user-agent` |
| `headers` | if spoof | e.g. `X-MS-Device-Info` |
| `headers_scope` | if spoof | `all` = every request; `document` = device-info on document only |
| `js_env` | if spoof | `screen_width/height`, `platform`, `max_touch_points`, `device_pixel_ratio`, `ua_brands[]` |
| `js_bridge` | no (default false) | Inject Tizen/`webapis` bridge |
| `auto_retour` | no (default true) | After leaving auth domains, navigate back toward the stream |
| `lancement_url` | no | Official launch page (F7) |
| `fiche_url` | no | Game page (F2); can be set from F12 |
| `bibliotheque_url` | no | Library (F6); default FR Play hub if omitted |
| `xsts_token` | no | If non-empty, replaces `token` on `POST …/v2/login/user` |

### Local data (`%LOCALAPPDATA%\PlayAsTV\`)

| Path | Purpose |
| --- | --- |
| `webview2\` | WebView2 user data (cookies / sign-in) |
| `session.log` | Human-readable run path |
| `journal-requetes.log` | Request journal (`collect_mode=complet`) |
| `journal-auth.log` | Auth navigations / page text |
| `journal-flux.log` | Video probe |
| `journal-cibles.log` | Marked AUTH/SAMSUNG-style lines |
| `cookies-releve.json` | Cookie presence snapshot (no values logged in UI) |
| `analyse\` | Per-launch diagnostic dumps |
| `rapport-*.txt` | F12 export |

Older builds used `%LOCALAPPDATA%\XboxTVClient\` — ignore or delete if present.
**Never commit** this folder.

When spoofing, the effective UA is also applied via Chromium
`--user-agent=…` in WebView2 environment options.

---

## Repository layout

```text
Program.cs / MainForm.cs     WebView2 host, F12 panel, gamepads
ConfigurationClient.cs       config.json + profils/*.json
Spoof.cs + Inject.js         UA / headers / JS env when spoof=true
PontTizen.cs                 tizen/webapis bridge when js_bridge=true
ObservateurRequetes.cs       WebView2 network observation
CollecteDiagnostic.cs        Run events: GSSV, session, message-ui, …
SecuriteJournal.cs           Redacts emails / passwords / Authorization
RESEARCH.md                  English lab notes (dead ends + HTTP table)
ESSAIS.md                    French original lab notes
docs/                        Anonymized sample log + screenshot placeholders
```

---

## Auth chain (removed from code)

A full C# chain was implemented once, **succeeded HTTP-wise**, and **proved** the
wall. It was removed in cleanup (it cannot mint `SAMSUNGTV` / console types).
Contract observed:

| Step | Notes | Result |
| --- | --- | --- |
| `device.auth` PoP | EC P-256, public `DeviceType` | 200 device JWE |
| MSA v2 | Needs `Origin: https://www.xbox.com` | 200 |
| `user/authenticate` | `RpsTicket=d=<access>` | 200 |
| `xsts/authorize` | RP `http://gssv.xboxlive.com/` | 200 |
| `login/user` CLOUDGAMING | Readable `devicetype` | 200, **`Android`** in our runs |
| `/v5/sessions/cloud/play` (GTA VI) | — | **400** `DeviceTypeNotAllowed` |

Useful for titles whose allow-list includes a **forgeable** type (`Android`,
`Win32`, `iOS`, …). Useless for forcing GTA VI without real attestation.

---

## On-screen status bars

Two always-visible bars explain probe state (not Xbox marketing UI):

| Bar | Meaning |
| --- | --- |
| **Top — stream status** | The 90-second check looks for active video on a stream page. Paused, ended, seeking and errored videos do not count. An explicit device refusal takes precedence in both the status bar and the final report. Green indicates video activity only. It cannot identify the game. |
| **Bottom — `Xbox web session: …`** | Whether WebView2 has **site cookies** on `play.xbox.com` / `xboxlive.com`. Present ≈ browser looks signed in; absent ≈ sign in (e.g. `--profil=connexion`). This is **not** GSSV `devicetype` attestation and does **not** mean cloud streaming is allowed for a restricted title. |

In-app chrome (bars, F12 panel, dialogs) is **English**. Xbox / Microsoft pages keep whatever locale your account uses (often French).

Colors: green = positive for that bar’s criterion; amber = waiting; red = failure / block / error text.

## Controllers

WebView2 Gamepad API often **misses** a raw DualSense HID device. Validated path:

1. ViGEmBus + DS4Windows (or equivalent)  
2. Map DualSense → virtual Xbox 360 (XInput)  
3. Confirm the pad appears in page / F12  

---

## Privacy

This repository **must not** contain:

- gamertag, email, XUID  
- cookies / WebView2 user-data folders  
- MSA / XSTS / `gsToken` values  
- personal run logs (`*.log`, `run-*.txt`)

`profils/gta-token.json` keeps `"xsts_token": ""` — leave it empty in git.
See [`.gitignore`](.gitignore).

`SecuriteJournal` redacts emails, URL passwords, and `Authorization` headers;
cookies are logged by **name** only. Local runs may still hold truncated previews
— **never commit those files**.

No Microsoft account is embedded in the app. Sign-in happens in WebView2 on
**your** machine only. Cloning PlayAsTV does not include anyone else’s session.

The GUID in the `tizen8-console` UA is a **spoof config value**, not an Xbox
account id.

---

## Open vs closed paths

### Closed (do not reopen without new vendor policy)

- Pure client spoof (UA, headers, Tizen JS, TV cookies)  
- Forging `SAMSUNGTV` / `SCARLETT` / `XBOXONE` via public `device.auth`  
- TV offerings without a provisioned app  
- Patching `/v5/sessions/cloud/play` body fields  

### Still legitimate

| Path | Note |
| --- | --- |
| Real Samsung TV 2021+ with Xbox Cloud app | Realistic `SAMSUNGTV` path |
| Xbox console | In the allow-list |
| Publisher policy change | If allow-list gains `Win32` / `Android` / `iOS` |
| Other cloud titles | Reuse this client as a probe |
| Tooling | UX, anonymized exports, automated Fortnite vs GTA checks |

**Nothing else unlocks GTA VI here** except attested hardware or a title policy change.

---

## Screenshots

Optional. If you add any later, put them in [`docs/screenshots/`](docs/screenshots/)
(Fortnite playing + GTA VI `DeviceTypeNotAllowed` refusal). Never include gamertag
or email.

---

## Contributing

Please read [`CONTRIBUTING.md`](CONTRIBUTING.md) before opening a PR that claims
to “force `SAMSUNGTV`”. Reproduce § [Reproduce the GTA VI refusal](#reproduce-the-gta-vi-refusal) first.

---

## License

MIT — see [`LICENSE`](LICENSE).

Respect Microsoft, Rockstar, Epic, and platform terms of use. This project ships
**no** hardware-attestation bypass — that absence **is** the finding.
