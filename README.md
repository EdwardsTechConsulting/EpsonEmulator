# Epson Emulator

A local Windows desktop utility that accepts raw Epson-compatible ESC/POS print jobs over TCP/IP and renders received receipts for inspection.

## Downloads

- [Windows x64 app ZIP](https://github.com/EdwardsTechConsulting/EpsonEmulator/releases/latest/download/EpsonEmulator-win-x64.zip)
- [Illustrated PDF setup guide](docs/Epson-Emulator-Toast-Setup-Guide.pdf)
- [Release downloads and notes](https://github.com/EdwardsTechConsulting/EpsonEmulator/releases/latest)

Extract the entire ZIP to a writable folder, then run `EpsonEmulator.exe`. Keep the included `shared` folder with the executable. For Toast, select **Toast (TM-L90)** and follow the **Toast setup** tab.

## Run

```powershell
dotnet run --project .\src\EpsonEmulator.App\EpsonEmulator.App.csproj
```

The default listener endpoint is `0.0.0.0:9100`, the conventional raw printer socket port. General TCP mode supports other ports. Toast requires 9100; if another process owns it, close that listener or use another PC.

The bind address is configurable and persisted with the port and output directory. Use `all`, `*`, or `0.0.0.0` for all IPv4 interfaces, `::` for all IPv6 interfaces, or a specific local IPv4/IPv6 address such as `127.0.0.1` or `::1`. The app validates the value before starting and shows the effective listening endpoint.

## Toast Setup

Select **Toast (TM-L90)** in the mode selector, or open **Toast setup** and choose **Use Toast settings**. This sets and locks the endpoint to `0.0.0.0:9100`, preventing a local-only bind or an alternate port. Stop the listener to change modes. The mode is saved with the other settings.

The setup tab lists usable IPv4 addresses and adapter names, with Copy IP and Refresh actions. Choose the address on the restaurant LAN; VPN and virtual adapters may also be listed. It excludes loopback, link-local/APIPA, unspecified, and multicast addresses. Refresh preserves the selected IP when available and reports when it disappears. Use a DHCP reservation or static address to keep Toastweb's destination valid.

Start the listener, then use **Check local listener** to send the four status probes to the selected IP. It checks all four online/ready replies with a three-second deadline and sends no print data. This local check cannot verify inbound firewall rules, network isolation, Toast configuration, or item routing. From a second machine on the LAN, run the copyable `Test-NetConnection` command, then send an actual routed item from Toast.

The tab includes the supplied guide's TM-L90 printer, prep-station, item-routing, terminal-sync, and first-ticket checklist. It also supplies a copyable Administrator PowerShell firewall command for inbound TCP 9100 on all profiles from the local subnet. Copying does not run the command or change firewall rules. Firewall syntax follows [Microsoft's Windows Firewall command-line documentation](https://learn.microsoft.com/en-us/windows/security/operating-system-security/network-security/windows-firewall/configure-with-command-line).

The stopped setup page reports an existing local IPv4 listener on 9100 when detectable; Start remains the definitive bind check. If that port is occupied, Toast mode explains why changing ports is not a solution. The **Receipts** tab retains receipt history, ticket navigation, and receive activity.

## Full Capture And Offline Replay

Before starting, open **Receipts** and enable **Save full captures** to record diagnostics under `<output>\Captures`. This option is off by default and is fixed for each listening session. It also records status-only connections, so turn it off when finished diagnosing a problem to avoid ongoing disk growth.

Each TCP connection gets a timestamp/GUID filename prefix and three files:

- `.bin`: every incoming application byte in order, including status probes.
- `.replies.bin`: status-reply bytes successfully written by the listener.
- `.capture.jsonl`: a standalone, incrementally flushed transcript containing both directions as base64, UTC timestamps, elapsed milliseconds, endpoints, job IDs/boundaries, and the connection completion reason.

The transcript records application reads/writes, not Ethernet packets or proof of remote receipt. Capture recording streams to disk without accumulating a connection's history in RAM. File creation/write failures disable diagnostics for that connection, appear in receive activity and receipt diagnostics, and allow ordinary receipt processing to continue. The full archive can include multiple receipt jobs on a persistent connection. Receipt JSON links to it through `ConnectionId` and `CapturePath`.

Use **Replay file** to inspect an incoming `.bin`, `.capture.jsonl`, or emulator receipt `.json` offline. Transcript replay restores recorded job boundaries; binary replay treats the file as one job and separates its tickets at cuts. Receipt JSON is reparsed from its print payload without filtering it again. Replayed jobs are marked **[Replay]**, carry `ReplaySourcePath` and (when available) `OriginalJobId`, receive fresh job IDs, and are not automatically saved or sent over the network. Incoming status queries are filtered during binary/transcript replay; reply-only binaries are rejected.

Replay reads a bounded snapshot of files up to 64 MB. An interrupted transcript can replay its valid prefix, with an explicit warning; raw input whose final job marker is missing is retained as `IncompleteCapture`. Close the sender connection or stop the listener before exporting a finished diagnostic archive. Files actively being written may replay as incomplete. This feature does not resend captured orders to a terminal or printer.

## Build And Test

```powershell
.\Build-EpsonEmulator.ps1
```

## Customer Release

```powershell
.\Publish-EpsonEmulator.ps1
```

This creates a self-contained Windows x64 distribution at `artifacts\release\EpsonEmulator-win-x64` and a zip at `artifacts\release\EpsonEmulator-win-x64.zip`. See `RELEASE-README.md` for customer launch instructions.

## Command Coverage

Implemented practical core:

- `ESC @` initialize/reset style state
- `LF`, `CR`, `FF` line and job boundaries
- `ESC a n` alignment
- `ESC E n` bold on/off
- `ESC - n` underline on/off
- `ESC M n` font A/B selection
- `ESC t n` common code page selection metadata
- `GS ! n` width/height text scaling
- `GS V` cut modes (including feed parameters), `ESC i`, `ESC m` paper cut events
- `ESC *` bit images and `GS v 0` raster images, consumed by payload length and shown as dimension placeholders
- `ESC $` absolute and `ESC \` relative position commands, recorded without leaking their parameters into text
- `GS k` common barcode payload forms, rendered as readable placeholders
- `GS ( k` QR-code store/print commands, rendered as readable placeholders when enough data is present
- `DLE EOT 1` through `DLE EOT 4` real-time status queries, answered immediately as online, error-free, and paper-present
- Unknown ESC/POS command diagnostics with byte offsets

Limitations:

- This is direct IP/TCP raw printer emulation, not an installed Windows printer driver.
- Code page decoding is intentionally conservative and maps printable ASCII plus a small CP437-compatible subset.
- Barcodes and QR codes are shown as placeholders with data rather than machine-scannable graphics.
- Images are placeholders rather than rendered graphics. Dot-based positioning is recorded in events but is not applied to the preview.
- Cash drawer pulses, NV graphics, status backchannels other than `DLE EOT 1` through `4`, and vendor-specific commands are logged as unsupported/unknown diagnostics.
- Invalid image/cut headers and truncated commands report `CompletedWithErrors`. Parsing stops at an invalid image/cut header rather than guessing where its payload ends; the raw print bytes remain available.

Image lengths and cut variants follow Epson's [ESC *](https://download4.epson.biz/sec_pubs/pos/reference_en/escpos/esc_asterisk.html), [GS v 0](https://download4.epson.biz/sec_pubs/pos/reference_en/escpos/gs_lv_0.html), and [GS V](https://download4.epson.biz/sec_pubs/pos/reference_en/escpos/gs_cv.html) definitions.

## JSON Output Schema

Each received job is written atomically as one collision-safe `.json` file in the configured output directory. The top-level schema is intentionally stable and uses `SchemaVersion: "1.0"`.

A job can contain several printed tickets. Valid `GS V`, `ESC i`, and `ESC m` cuts end a nonempty ticket; remaining content at the end of a job is retained as a final ticket. Cuts inside recognized image, barcode, or QR payloads are data, not ticket boundaries. Empty cuts and trailing commands do not create extra tickets. Printer state continues across cuts until a command changes it.

The history shows the number of tickets in each job. The preview initially opens the first ticket; use **Previous**, **Next**, or the ticket selector to navigate. **Whole job** shows all content with ticket separators and all job diagnostics. Selecting an individual ticket limits events and diagnostics to that ticket's byte range (JSON save, capture, and replay warnings remain visible).

Captures are saved on listener workers before the receipt history is updated. Stop and window close wait for active handlers, including pending JSON saves. The output folder is fixed for the listening session; stop the listener to change it. This drains bytes already read by the listener, not data still waiting to be sent by a terminal. Save failures are reported in receive activity and the receipt's diagnostics.

For integrations, `StopAsync()` waits for active handlers without blocking the caller; `Stop()` and `Dispose()` wait synchronously. Event handlers run on listener workers and must not synchronously stop/dispose their own listener or wait for the UI thread.

Applications can keep their TCP connection open between orders. The listener completes a job after 1.5 seconds without new print data, or when the connection closes. Status polling does not postpone completion or create empty chits. The idle gap is a job boundary heuristic: orders sent together without a gap are saved together, and a pause longer than 1.5 seconds within an order can split it. `CompletionReason` records `IdleTimeout`, `ConnectionClosed`, `ConnectionError`, or `ListenerStopped`.

The **Receive activity** panel shows connections, received byte counts, pending print bytes, answered status queries, a short hexadecimal sample, and JSON save results. A connection or status reply alone does not mean an order has arrived. Activity is limited to the latest 200 entries in the window; completed chits are saved to the configured JSON output folder.

If the POS reports online but no chit appears, send an order and check this panel. No received bytes means the sender has not delivered data to this listener. Only status queries with zero print bytes means the sender is checking the printer but has not sent a chit. Print bytes should produce a receipt and JSON file after the idle gap; save errors also appear in activity. Configure the sender for raw ESC/POS TCP to this computer's LAN IP and the selected port (normally 9100). This listener does not provide HTTP ePOS-Print, SDK discovery, or every model-specific SDK handshake.

- `JobId`, `ReceivedAt`, `SourceAddress`, `SourcePort`, `ByteCount`, `Status`, and `CompletionReason` describe the job.
- `RawBytesBase64` preserves the exact print payload after real-time status queries have been removed; it is not a complete wire capture.
- `SavedJsonPath` records where the JSON file was written.
- `Elements` is the ordered receipt content. Line elements contain `Alignment` and ordered `Spans`; each span includes text and a style snapshot.
- `Events` contains recognized printer events such as initialize, alignment, barcode, QR, and paper cut commands.
- `Diagnostics` contains unknown or unsupported commands with byte offsets and hex bytes.
- `Tickets` is additive metadata; the complete parent job, `Elements`, `Events`, and raw print bytes remain intact. Each ticket has a one-based `Number`, zero-based `StartOffset` and `ByteCount` into the decoded raw print payload, zero-based `ElementStartIndex` and `ElementCount` into the parent `Elements`, and a `CompletionReason` of `Cut` or `EndOfJob`. The byte range includes its terminating cut. Empty cuts and command-only tails may fall outside ticket ranges; they remain in the parent job. Content without a final cut is not proof that the terminal sent a complete order.
