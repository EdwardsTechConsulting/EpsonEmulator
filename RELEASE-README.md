# Epson Emulator Release Quick Start

## Launch

1. Extract `EpsonEmulator-win-x64.zip` to a writable folder.
2. Double-click `EpsonEmulator.exe`.
3. For Toast, select **Toast (TM-L90)** and follow the **Toast setup** tab. For another sender, use **General TCP** and choose its bind address and port. Choose the JSON output directory.
4. Click `Start` to listen for ESC/POS print jobs.

The default endpoint is `0.0.0.0:9100`, which listens on all IPv4 interfaces on the conventional raw printer socket port. Use `127.0.0.1` for local-only testing.

Toast mode locks the endpoint to all IPv4 interfaces on port 9100. Choose the restaurant LAN address from the setup tab and use **Copy IP** for Toastweb. Reserve that IP in DHCP or use a static address. If port 9100 is occupied, stop the other listener or use another PC; Toast does not offer an alternate port.

After Start, **Check local listener** verifies the four status replies without printing a ticket. Then run the copyable reachability command from a SECOND machine on the LAN and send one routed Toast item. A successful local check does not prove that a terminal can reach this PC. The setup tab includes the printer/prep-station/item-routing checklist and a firewall command to copy and run manually in Administrator PowerShell; the app does not change firewall rules. **Refresh** updates the IP list and reports when the selected address disappears.

## Output

Each received print job is saved as a JSON file in the configured output folder. The app also keeps an in-window receipt history, receipt preview, event list, and diagnostics for unsupported or unknown ESC/POS commands.

A job may contain multiple tickets. The history shows the ticket count, and the preview opens the first ticket. Use **Previous**, **Next**, or the selector to choose a ticket. Select **Whole job** to view all tickets with separators and all diagnostics. JSON retains the full job and adds ticket ranges; there is still one JSON file per received job. Empty cuts do not create extra tickets, and final content without a cut is retained.

Images sent with `ESC *` or `GS v 0` appear as dimension placeholders, with their binary payload excluded from ticket text. Positioning commands are recorded but do not reproduce dot-based placement in the preview. Truncated commands or invalid image/cut headers are flagged as errors, with original print bytes retained in JSON.

Stop and window close wait for buffered captures and JSON saving to finish. Saving does not depend on the receipt preview updating. Stop the listener before changing the output folder.

Orders appear after 1.5 seconds without new print data, even when the POS keeps its connection open. Jobs sent together without that gap are saved together. Status checks do not delay a pending chit or create empty receipts.

Use **Receive activity** to see connections, incoming bytes, status replies, and JSON save results. If the POS reports online but shows only status queries with zero print bytes, it has not sent an order. If no bytes arrive when sending an order, check the POS destination IP, port, and order routing. Set the POS to raw ESC/POS TCP using this computer's LAN IP and the selected port, normally 9100. HTTP ePOS-Print, SDK discovery, and model-specific SDK handshakes are not fully emulated.

The TCP listener replies immediately to ESC/POS `DLE EOT 1` through `DLE EOT 4` real-time status queries with an online, error-free, paper-present status byte (`0x12`).

Settings are persisted under the current Windows user profile in `%LOCALAPPDATA%\EpsonEmulator\settings.json`.

## Capture And Replay

On **Receipts**, enable **Save full captures** before Start when diagnosing a connection. Each connection writes an incoming `.bin`, a `.replies.bin`, and a standalone `.capture.jsonl` transcript under the output folder's `Captures` directory. These include status-only checks. Recording is incremental; turn it off after troubleshooting to avoid ongoing disk growth. Capture failures are reported while ordinary receipt processing continues.

Choose **Replay file** to open an incoming binary, capture transcript, or receipt JSON offline. Replayed jobs are marked **[Replay]** and use the same ticket preview/navigation. Transcript replay preserves recorded job boundaries; a plain binary is treated as one job containing one or more tickets. Replay does not send data to any printer and does not create duplicate receipt output files. Replaying status-only captures creates no receipts.

Replay supports files up to 64 MB and warns about incomplete transcripts. Stop the listener or close the sender connection before sharing a finished archive. Capture timestamps describe application reads/writes rather than individual network packets. Share the `.capture.jsonl` for timing and job boundaries, or the incoming `.bin` for raw ESC/POS analysis; `.replies.bin` is the status-reply stream.

## Build A Release

From the repository root, run:

```powershell
.\Publish-EpsonEmulator.ps1
```

The script restores project dependencies, builds the app, runs the existing tests, publishes the app, bundles the installed .NET 3.1 Windows Desktop runtime for app-local use, and creates `artifacts\release\EpsonEmulator-win-x64.zip`.

No Visual Studio installation is required. The release includes its own private runtime, so customers do not need to install .NET separately. Keep all extracted files together; `EpsonEmulator.exe` uses the bundled `shared` directory.

The build machine must have the matching .NET 3.1 Windows Desktop runtime (`3.1.8` by default). Pass `-RuntimeVersion` to select another installed 3.1 runtime.
