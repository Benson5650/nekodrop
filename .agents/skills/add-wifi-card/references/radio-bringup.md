# Radio bring-up

Read this when the adapter needs radio code, additional firmware, or a new backend. Follow the requirements of the selected device and transport in the pinned upstream source.

## Backend and packaging

* Reuse a daemon that already speaks `\\.\pipe\winawdl-radio` when its hardware path matches, as in `scripts/build-radio-rtl.ps1`. Keep any build-time patches tied to the pinned source and make them fail if the expected source no longer matches. For a new daemon, the CMake/Ninja builds in `mtradio/` and `mtkradio/` show how to reuse the proxy and Windows platform code. Where `radio_backend.h` applies, declare `kCapabilities` and satisfy `check_backend_contract` for each advertised capability.
* Use the UMDF register-proxy route for compatible PCI devices. Its largest memory BAR must be at least 8 KiB, and the device profile may require a larger minimum. Keep UMDF 2.31 for the common proxy's Windows 10 support. `kdriver/` is experimental and outside the ordinary port path. Shared sources built by `scripts/build-kdriver.ps1` still need to compile under MSVC `/std:c++17 /W4 /WX`.
* Fetch redistributable firmware from a pinned source with per-file SHA-256 in `scripts/fetch-deps.ps1`. Stage it in `scripts/build-installer.ps1` with its license and record source attribution for ported code. Keep firmware blobs out of Git. A new firmware capability gate needs a test or evidence that it leaves already supported firmware on its existing path.

## Readiness and diagnostics

`app/service/Supervisor.cs` and `installer/report.ps1` are the source of truth for parsed messages. Follow the matching daemon's `radio: ` output contract when implementing equivalent events.

| Message after `radio: ` | Use |
|---|---|
| `ready on channel N, waiting for a client` | Marks the radio ready. |
| `bring-up failed: <why>` | Surfaces initialization failure. |
| `event: peer-channel N`, `event: peer-country XX`, `event: country XX` | Communicates the peer channel and regulatory country. |
| `event: channel N passive` or `active`, `transmitting allowed here` | Tracks channel state under the firmware and regulatory rules. |
| `rx: … N addressed to us` | Allows the service to defer channel changes during a transfer. |
| `event: wifi connected`, `event: bss …`, `event: scan-done N` | Reports station and scan events for Concurrent mode. |

Instrument the first failing stage. Distinguish driver handoff, BAR mapping, firmware/board data loading, radio readiness, AWDL frame exchange and application-layer transfer. If two explanations fit the log, collect the observation that distinguishes them before changing the hardware path.

## Lessons to apply when they match the device

* Check firmware notification groups and command versions against upstream. AX210-family `INIT_COMPLETE` arrives under a group that iwxradio normalizes. When gating Intel code by `IWL_UCODE_TLV_ENABLED_CAPABILITIES`, read the parser in `iwxradio/src/fw.cpp` and inspect the firmware files actually shipped for old profiles.
* Reserve DMA buffers before trimming the pool, and arm the proxy shutdown operations before the device can DMA. iwxradio's AX210-family ring sizing and PNVM allocation account for real machines with fragmented locked memory. Follow the device's documented lifecycle for shutdown and handback.
* Keep per-device initialization and transport quirks scoped. AX210-family initialization omits `nic_config`. AX211 API 68 omits `LOW_LATENCY_CMD`. Verify frame formatting too. Some AX210-family firmware appends an FCS that the backend strips before handing the frame to awdld.
* Preserve passive channel handling and the firmware's country/source semantics. Report peer channel changes so the service can coordinate 2.4 GHz discovery and 5 GHz transfers.
* Single-channel Concurrent backends need coordination between station Wi-Fi and AWDL. `mtradio/` implements channel time sharing for MT7902 and limits station Wi-Fi to the applicable band. [MT7902 backend notes](../../../../mtradio/README.md)
