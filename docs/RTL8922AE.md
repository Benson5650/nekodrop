# Realtek RTL8922AE (`10EC:8922`) — User-Mode Radio & Integration

Adds experimental **on-demand mode** AirDrop support on the **Realtek RTL8922AE** (`PCI\VEN_10EC&DEV_8922`, Wi-Fi 7 / `rtw89` BE architecture) via `rtw89radio/` (`nekodrop-radio-rtw89.exe`).

> Windows keeps its native `rtwlane711` driver whenever AirDrop is idle and reconnects automatically after AirDrop finishes.

---

## Hardware & Firmware Baseline

- **PCI ID:** `10EC:8922` (1 MiB `BAR0` mapped by `driver/regproxy/winawdl_regproxy.inf`)
- **Firmware (fetched by `scripts/fetch-deps.ps1` from `linux-firmware` commit `a1ebb5ad7eae3caca60b8b3db5792cf43339ba58`):**
  - `rtw89/rtw8922a_fw.bin` — SHA-256 `84458F2FA7C9A730FAE242D858A82814141421D66A1F672A10121982513DAF6D`
  - `rtw89/rtw8922a_fw-1.bin` — SHA-256 `4340BC322912F30F1793BB57A1747C23B15E40DB2DF628D6687D1DDF722F2828`
  - `rtw89/rtw8922a_fw-2.bin` — SHA-256 `9CA08CD3098B954CC0D44EDD5C0B079877E5DD9B98D55CFEC1C302B41475D88C`
  - `rtw89/rtw8922a_fw-3.bin` — SHA-256 `484F496BC149706B92C7352925FEF4155FECB60BC61EC0F5C55A3B651ED915F4`
  - `rtw89/rtw8922a_fw-4.bin` — SHA-256 `D11927F593C82879BD0437435475D7915A60932374747984B3DC906A23009DEA` (selected runtime firmware for CV 1, `0.35.80.3`)
  - `LICENCE.rtlwifi_firmware.txt` — SHA-256 `A61351665B4F264F6C631364F85B907D8F8F41F8B369533EF4021765F9F3B62E`

---

## Architecture (`rtw89radio/`)

- `src/rtw89_proxy.{h,cpp}` — `winawdl_regproxy` MMIO + `< 4 GiB` DMA pool client with HAXI shutdown `close_ops`.
- `src/rtw89_fw.{h,cpp}`, `src/rtw89_elm.{h,cpp}` — multi-firmware parser (`rtw8922a_fw-4.bin`), chunked FWDL + BBMCU0 download, H2C/C2H transport, and PHY ELM table selection (`rfe`, `cv`, `aid`).
- `src/rtw89_mac_phy.{h,cpp}`, `src/rtw89_phy_stage.{h,cpp}`, `src/rtw89_rfk.{h,cpp}` — `QTA_SCC` DMAC/CMAC0/HAXI init, PHY0 BB/RF/NCTL setup, late RFK (`PRE_NOTIFY_V2`, `MCC`, `DACK`, `RXDCK`), channel switching (6 / 44 / 149 at 20 / 40 / 80 MHz), regulatory TX power limits (`--country`), and 5 GHz Bluetooth coexistence grants (`R_BE_GNT_SW_CTRL = 0x017fffff`, `R_BTC_ZB_COEX_TBL_* = 0xffffffff` so shared combo BLE stays active alongside 5 GHz Wi-Fi).
- `src/rtw89_txrx.h`, `src/rtw89_rx.{h,cpp}`, `src/rtw8922a.{h,cpp}` — BE `TXWD`/`TXD`/`WP` descriptor encoding (`NAVUSEHDR` for `no_ack` frames, RTS disabled on injected AWDL frames), `ACH0` + `CH8` TX rings, `RPQ` release tracking, `ADDR_CAM_V0` spoofed-MAC setup, and `RXQ` reassembly.
- `src/radio_rtw89_main.cpp`, `src/probe_main.cpp` — `nekodrop-radio-rtw89.exe` daemon (`\\.\pipe\winawdl-radio`, `peer-channel` / `peer-country` events) and `rtw89probe.exe` hardware diagnostic CLI (`id`, `efuse`, `dma`, `fw`, `rx`, `tx`, `loopback`).

---

## Hardware Verification (`PCI\VEN_10EC&DEV_8922&SUBSYS_892210EC&REV_01`, CV 1, RFE 0x01)

- **Offline selftest & build:** `scripts\build-radio-rtw89.ps1` compiles cleanly with `/W4` (0 warnings) and `rtw89_selftest.exe` passes all firmware parsing, ELM/RFK, TX power, coex, and descriptor checks.
- **MAC loopback & OTA probe:**
  - `rtw89probe.exe loopback --ch 149 --width 80 --rate 12 --country CA`: **5/5 EXACT MATCH** (CH8 Action, CH0 multicast, CH0 unicast peer & self `addr1_match=1`), `unexpected_rts=0`.
  - `rtw89probe.exe tx --qos-null --ch 149 --width 80 --spoof-mac 02:11:22:33:44:55 --country CA`: **10/10** AP ACKs (`retry_fail=0`, `R_BE_GNT_SW_CTRL=0x17fffff`, `PTA_GNT_VAL=0x7ff`, `WCPU halt reports 0`).
  - `rtw89probe.exe tx --broadcast --ch 149 --width 80 --pad-len 302 --country CA`: `10` TX OK, `7` probe responses received.
- **Prototype two-way iPhone AirDrop (`ch 149`, 80 MHz, `--country CA`):** these runs used a prototype with a BLE v3 beacon and discovery keepalive. The focused on-demand build still needs a two-way transfer test.
  - **Receive (iPhone -> Windows):** `IMG_5575.HEIC` (`2,161,460` bytes) received via `awdld` + `engine.py` in ~1.14 s (~1.9 MB/s), `1719` AWDL HW A1 matches, `retry_fail=0`, `firmware halts=0`. Re-verified after the final 5 GHz BT coex fix.
  - **Send (Windows -> iPhone):** `nekodrop_rtl8922ae_test.txt` (`512` bytes) discovered over BLE + mDNS (`_airdrop._tcp.local`), accepted by iPhone, and delivered (`retry_fail=0`, `firmware halts=0`).
- **Bulk AirDrop with Block Ack (`ch 149`, 80 MHz):**
  - **Windows -> iPhone:** 23,020,032 bytes in 1.047 s (**22.0 MB/s**) and 176,356,864 bytes in 6.586 s (**26.8 MB/s**), from upload acceptance to the iPhone confirming receipt. Both runs used two-stream VHT80 and a 64-frame Block Ack window. The radio reported 137,140 acknowledged A-MPDU submissions and zero retry-limit failures across the two runs.
  - **iPhone -> Windows:** 176,252,614 wire bytes in 5.326 s (**33.1 MB/s**) from the first upload progress event to the file being stored. The same file averaged **4.49 MB/s** before receive Block Ack. The iPhone negotiated a 64-frame window with A-MSDU, and the radio reported HE MCS 10 with two spatial streams during the upload.
  - The transmit timings are from the transmit Block Ack build. The receive timing is from the follow-up build that adds the Linux `rtw89` receive BA CAM v1 command and uses the MediaTek reorder buffer. Transmit falls back to individual frames if its agreement cannot be established or maintained. `--no-rx-block-ack` disables receive Block Ack for comparison.
