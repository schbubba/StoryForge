# Verify Android and iOS mobile shell pairing, pinning and QR scanning on devices

Status: open verification backlog. Archived from GitHub issue
[#674](https://github.com/schbubba/StoryForge/issues/674) on 2026-12-20.
Needs physical Android and iOS devices or working emulators and simulators; the
native projects are generated locally and are not built in CI.

## Gap

UI 11 (#654) verified the web UI build in headless Chrome and the connect flows
with jsdom tests, but could not verify the native mobile shell on real Android
or iOS devices. The native projects are generated locally and are not checked in
or built in CI.

## Affected flow

- Mobile shell launch, host probe, and navigation to the paired host origin.
- Native QR scanning through `@capacitor/barcode-scanner`, including camera
  permission denial and cancellation.
- Certificate pinning for `CapacitorHttp`, WebView navigation, EventSource
  stream handling on iOS, certificate mismatch recovery, and certificate
  rotation.

## Reproduction steps

1. Build the shell with `npm run build:shell`, generate the Android/iOS
   projects, and install on a device or emulator/simulator.
2. Connect to a local-CA StoryForge host through `/pair` or a one-time code.
3. Scan a pairing QR code, allow and deny camera access, cancel a scan, and
   paste a link manually.
4. Replace the host certificate and rotate it while the app is running; verify
   mismatch recovery and re-pairing.

## Expected contract

- The shell pins the confirmed host origin and leaf fingerprint and blocks
  mismatched certificates.
- QR scanning, manual link entry and one-time code pairing work with clear
  recovery for denied camera access and failures.
- Navigation to the host origin keeps one origin for relative `/api` calls and
  the EventSource stream works on iOS.

Found during #654. Parent: #644.
