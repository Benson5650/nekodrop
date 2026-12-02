// SPDX-License-Identifier: GPL-2.0-only
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <timeapi.h>

#include "awdl_policy.h"
#include "pipe_server.h"
#include "radio_link.h"
#include "rtw8922a.h"
#include "rtw89_radiotap.h"

#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <cstring>
#include <deque>
#include <filesystem>
#include <limits>
#include <mutex>
#include <span>
#include <string>
#include <string_view>
#include <thread>
#include <vector>

namespace {

std::atomic<bool> g_stop{false};

bool service_stdin_available() {
    const HANDLE input = GetStdHandle(STD_INPUT_HANDLE);
    return input != nullptr && input != INVALID_HANDLE_VALUE &&
           GetFileType(input) == FILE_TYPE_PIPE;
}

void read_service_stdin() {
    const HANDLE input = GetStdHandle(STD_INPUT_HANDLE);
    std::string pending;
    std::array<char, 256> bytes{};
    while (!g_stop.load()) {
        DWORD available = 0;
        if (!PeekNamedPipe(input, nullptr, 0, nullptr, &available, nullptr)) break;
        if (available == 0) {
            Sleep(10);
            continue;
        }

        const DWORD requested = (std::min)(available, static_cast<DWORD>(bytes.size()));
        DWORD got = 0;
        if (!ReadFile(input, bytes.data(), requested, &got, nullptr) || got == 0) break;
        pending.append(bytes.data(), got);
        for (;;) {
            const size_t end = pending.find('\n');
            if (end == std::string::npos) break;
            std::string line = pending.substr(0, end);
            pending.erase(0, end + 1);
            if (!line.empty() && line.back() == '\r') line.pop_back();
            if (line == "quit") {
                g_stop.store(true);
                return;
            }
        }
    }
    // A service may close the redirected pipe immediately after writing a
    // command without a trailing newline.
    if (!pending.empty() && pending.back() == '\r') pending.pop_back();
    if (pending == "quit") g_stop.store(true);
}

BOOL WINAPI console_ctrl_handler(DWORD ctrl_type) {
    switch (ctrl_type) {
    case CTRL_C_EVENT:
    case CTRL_BREAK_EVENT:
    case CTRL_CLOSE_EVENT:
    case CTRL_LOGOFF_EVENT:
    case CTRL_SHUTDOWN_EVENT:
        g_stop.store(true);
        return TRUE;
    default:
        return FALSE;
    }
}

void log_line(const std::string& msg) {
    std::printf("radio: %s\n", msg.c_str());
    std::fflush(stdout);
}

int decimal_arg(const char* text) {
    if (!text || !*text) return -1;
    int value = 0;
    for (const char* p = text; *p; ++p) {
        if (*p < '0' || *p > '9') return -1;
        const int digit = *p - '0';
        if (value > ((std::numeric_limits<int>::max)() - digit) / 10) return -1;
        value = value * 10 + digit;
    }
    return value;
}

std::filesystem::path exe_directory() {
    wchar_t path[MAX_PATH]{};
    const DWORD len = GetModuleFileNameW(nullptr, path, MAX_PATH);
    if (len == 0 || len >= MAX_PATH) return L".";
    return std::filesystem::path(path).parent_path();
}

std::filesystem::path resolve_firmware_dir(const std::filesystem::path& explicit_dir) {
    if (!explicit_dir.empty()) return explicit_dir;
    const auto beside_exe = exe_directory() / L"firmware";
    std::error_code ec;
    if (std::filesystem::exists(beside_exe / L"rtw8922a_fw-4.bin", ec) ||
        std::filesystem::exists(beside_exe / L"rtw8922a_fw.bin", ec)) {
        return beside_exe;
    }
    return L"third_party/linux-firmware-rtw8922a";
}

uint64_t now_us() {
    static const auto start = std::chrono::steady_clock::now();
    return static_cast<uint64_t>(
        std::chrono::duration_cast<std::chrono::microseconds>(
            std::chrono::steady_clock::now() - start)
            .count());
}

struct PendingCmd {
    uint16_t type = 0;
    std::vector<uint8_t> payload;
    uint64_t at_us = 0;
};

constexpr size_t kMaxQueuedTx = 1024;

struct PeerSequenceObservation {
    rtw89::MacAddress source;
    std::array<uint8_t, 16> slots;

    bool operator==(const PeerSequenceObservation&) const = default;
};

int default_width_for_channel(int ch) {
    if (ch <= 14) return 20;
    return 80;
}

std::string mac_string(const rtw89::MacAddress& mac) {
    return rtw89::format_mac_address(mac);
}

} // namespace

int main(int argc, char** argv) {
    if (argc < 2) {
        std::fputs("usage: nekodrop-radio-rtw89 <channel> [--width 20|40|80] [--country XX] [--fw-dir DIR]\n",
                   stderr);
        return 2;
    }

    const int initial_ch = decimal_arg(argv[1]);
    if (initial_ch <= 0 || initial_ch > 165) {
        std::fputs("nekodrop-radio-rtw89: invalid initial channel\n", stderr);
        return 2;
    }

    int width = default_width_for_channel(initial_ch);
    int width_5ghz = 80;
    std::string country;
    std::filesystem::path fw_dir_arg;
    for (int i = 2; i < argc; ++i) {
        const std::string_view arg(argv[i]);
        if (arg == "--width" && i + 1 < argc) {
            width = decimal_arg(argv[++i]);
            if (width != 20 && width != 40 && width != 80) {
                std::fputs("nekodrop-radio-rtw89: invalid --width\n", stderr);
                return 2;
            }
            width_5ghz = width;
        } else if (arg == "--country" && i + 1 < argc) {
            country = argv[++i];
            if (!rtw89::mac::valid_country_code(country)) {
                std::fputs("nekodrop-radio-rtw89: invalid --country\n", stderr);
                return 2;
            }
            for (char& c : country)
                if (c >= 'a' && c <= 'z') c = static_cast<char>(c - 'a' + 'A');
        } else if (arg == "--fw-dir" && i + 1 < argc) {
            fw_dir_arg = argv[++i];
        } else {
            std::fprintf(stderr, "nekodrop-radio-rtw89: unknown option %s\n", argv[i]);
            return 2;
        }
    }

    const auto band = initial_ch <= 13 ? rtw89::Band::Ghz2 : rtw89::Band::Ghz5;
    const auto init_chan = rtw89::make_channel(band, initial_ch, 0, width);
    if (!init_chan) {
        std::fputs("nekodrop-radio-rtw89: unsupported channel and width\n", stderr);
        return 2;
    }

    SetConsoleCtrlHandler(console_ctrl_handler, TRUE);
    const bool hires = timeBeginPeriod(1) == TIMERR_NOERROR;

    Rtw8922a device([](const std::string& s) { log_line(s); });
    std::thread service_reader;
    if (service_stdin_available()) service_reader = std::thread(read_service_stdin);
    auto shutdown = [&](bool failed) {
        g_stop.store(true);
        if (service_reader.joinable()) service_reader.join();
        std::string close_error;
        if (!device.close(close_error)) {
            log_line("cleanup failed: " + close_error);
            failed = true;
        }
        if (hires) timeEndPeriod(1);
        return failed ? 1 : 0;
    };

    const auto fw_dir = resolve_firmware_dir(fw_dir_arg);
    std::string err;
    if (!device.attach(err) ||
        !device.power_on_and_efuse(err) ||
        !device.init_dma(err) ||
        !device.load_firmware(fw_dir, err) ||
        !device.start_mac_phy(err) ||
        !device.set_regulatory_domain(rtw89::mac::regulatory_domain_for_country(country), err) ||
        !device.set_channel(init_chan->band, init_chan->primary, init_chan->center,
                            init_chan->width_mhz, err) ||
        !device.set_monitor_rx(true, err)) {
        log_line("bring-up failed: " + err);
        return shutdown(true);
    }

    // A service may request stop while the card is still being brought up,
    // before the named-pipe reader exists.
    if (g_stop.load()) return shutdown(false);

    if (!country.empty()) {
        log_line("event: country " + country);
    }

    auto stopping = []() -> bool { return g_stop.load(); };
    PipeServer pipe(RADIO_LINK_PIPE_NAME, stopping, 1u << 19);
    if (!pipe.valid()) {
        log_line("bring-up failed: cannot create named pipe " RADIO_LINK_PIPE_NAME);
        return shutdown(true);
    }

    // Synchronize HELLO and reconnects with the main loop's data-plane access.
    std::mutex pipe_mu;
    uint64_t pipe_session = 0;
    bool hello_sent = false;
    std::deque<PendingCmd> cmds;

    uint8_t active_ch = static_cast<uint8_t>(initial_ch);
    uint8_t active_width = static_cast<uint8_t>(width);
    rtw89::MacAddress own_mac = device.mac_address();
    rtw89::MacAddress bssid_filter{};
    bool filter_active = false;

    log_line("event: channel " + std::to_string(active_ch) + " active");
    log_line("ready on channel " + std::to_string(active_ch) + ", waiting for a client");

    std::thread reader([&]() {
        while (!stopping()) {
            if (!pipe.wait_for_client()) continue;
            {
                std::lock_guard lk(pipe_mu);
                const radio_link_hello hello{RADIO_LINK_VERSION, active_ch, active_width,
                                             {pipe.shm_cap_flag(), 0}};
                if (!pipe.send(RADIO_LINK_HELLO, {reinterpret_cast<const uint8_t*>(&hello), sizeof(hello)})) {
                    pipe.drop_client();
                    continue;
                }
                ++pipe_session;
                hello_sent = true;
                log_line("client connected (" + std::string(pipe.shm_cap_flag() ? "shm=1" : "shm=0") + ")");
            }

            while (!stopping() && pipe.connected()) {
                radio_link_header hdr{};
                if (!pipe.read_exact(&hdr, sizeof(hdr))) break;
                if (hdr.length > RADIO_LINK_MAX_PAYLOAD) break;
                std::vector<uint8_t> payload(hdr.length);
                if (hdr.length && !pipe.read_exact(payload.data(), hdr.length)) break;
                std::lock_guard lk(pipe_mu);
                if (cmds.size() == 4096) break;
                cmds.push_back({hdr.type, std::move(payload), now_us()});
            }
            {
                std::lock_guard lk(pipe_mu);
                hello_sent = false;
                cmds.clear();
                pipe.drop_client();
                log_line("client gone");
            }
        }
    });

    awdl::PeerCountry peer_country;
    std::array<uint8_t, 16> peer_seq{};
    unsigned peer_5g = 0;
    std::array<PeerSequenceObservation, 16> peer_observations{};
    size_t peer_observations_logged = 0;

    uint64_t rx_total = 0;
    uint64_t rx_self = 0;
    uint64_t rx_awdl = 0;
    uint64_t rx_data = 0;
    uint64_t rx_awdl_data = 0;
    uint64_t rx_awdl_group = 0;
    uint64_t rx_awdl_to_us = 0;
    uint64_t rx_awdl_a1_match = 0;
    uint64_t rx_to_us = 0;
    uint64_t rx_a1_match = 0;
    uint64_t rx_crc = 0;
    uint64_t rx_icv = 0;
    uint64_t rx_converted = 0;
    uint64_t tx_sent = 0;
    uint64_t tx_data_sent = 0;
    uint64_t tx_stale = 0;
    uint64_t tx_invalid = 0;

    std::deque<PendingCmd> tx_q;
    std::deque<PendingCmd> local_q;
    std::vector<uint8_t> rx_batch;
    auto last_report = std::chrono::steady_clock::now();
    uint64_t session = 0;
    bool client_address_set = false;
    bool failed = false;

    while (!stopping()) {
        local_q.clear();
        {
            std::lock_guard lk(pipe_mu);
            const uint64_t next_session = hello_sent ? pipe_session : 0;
            if (session != next_session) {
                session = next_session;
                tx_q.clear();
                client_address_set = false;
                filter_active = false;
            }
            local_q.swap(cmds);
        }

        for (auto& c : local_q) {
            if (c.type == RADIO_LINK_TX) {
                if (tx_q.size() < kMaxQueuedTx) tx_q.push_back(std::move(c));
            } else if (c.type == RADIO_LINK_SET_CHANNEL && c.payload.size() == 1) {
                const int next_ch = c.payload[0];
                // A zero AWDL schedule entry is idle, so stay on the current channel.
                if (next_ch != 0 && next_ch != active_ch) {
                    const int next_w = next_ch <= 13 ? 20 : width_5ghz;
                    const auto next_b = next_ch <= 13 ? rtw89::Band::Ghz2 : rtw89::Band::Ghz5;
                    if (const auto ch_obj = rtw89::make_channel(next_b, next_ch, 0, next_w)) {
                        if (!device.set_channel(ch_obj->band, ch_obj->primary, ch_obj->center,
                                                ch_obj->width_mhz, err)) {
                            log_line("channel move to " + std::to_string(next_ch) + " failed: " + err);
                            failed = true;
                            break;
                        } else {
                            tx_q.clear();
                            std::lock_guard lk(pipe_mu);
                            active_ch = static_cast<uint8_t>(next_ch);
                            active_width = static_cast<uint8_t>(next_w);
                            log_line("event: channel " + std::to_string(active_ch) + " active");
                        }
                    } else {
                        log_line("unsupported channel " + std::to_string(next_ch));
                    }
                }
            } else if (c.type == RADIO_LINK_SET_ADDRESS && c.payload.size() == own_mac.size()) {
                rtw89::MacAddress mac;
                std::ranges::copy(c.payload, mac.begin());
                if (!device.set_mac_address(mac, err)) {
                    log_line("set_mac_address failed: " + err);
                    failed = true;
                    break;
                }
                own_mac = mac;
                client_address_set = true;
                log_line("address set to " + mac_string(own_mac));
            } else if (c.type == RADIO_LINK_SET_BSSID_FILTER && c.payload.size() == bssid_filter.size()) {
                std::ranges::copy(c.payload, bssid_filter.begin());
                filter_active = std::any_of(bssid_filter.begin(), bssid_filter.end(),
                                            [](uint8_t b) { return b != 0; });
            }
        }
        if (failed) break;

        // awdld sends SET_ADDRESS over the pipe before it publishes TX in SHM.
        // Wait for the new MAC to take effect before sending that client's frames.
        if (client_address_set) {
            std::lock_guard lk(pipe_mu);
            if (hello_sent && session == pipe_session) {
                PendingCmd shm_tx{RADIO_LINK_TX, {}, now_us()};
                while (tx_q.size() < kMaxQueuedTx && pipe.pop_shm_tx(shm_tx.payload)) {
                    tx_q.push_back(std::move(shm_tx));
                    shm_tx.payload.clear();
                }
            }
        }

        const uint64_t now = now_us();
        const auto tuned = device.current_channel();
        while (client_address_set && !tx_q.empty()) {
            const auto& c = tx_q.front();
            std::span<const uint8_t> frame;
            rtw89::radiotap::TxParams tx_params{};
            if (rtw89::radiotap::parse_tx_radiotap(c.payload, frame, tx_params) &&
                frame.size() >= 24 &&
                std::memcmp(frame.data() + 10, own_mac.data(), own_mac.size()) == 0 &&
                tuned && tx_params.matches_primary(tuned->bw, tuned->primary_subband_index)) {
                const bool is_data = (frame[0] & 0x0cu) == 0x08u;
                if (!is_data && now > c.at_us && now - c.at_us > 40000) {
                    ++tx_stale;
                    tx_q.pop_front();
                    continue;
                }
                const auto rt_len = static_cast<uint16_t>(c.payload.size() - frame.size());
                const auto sent = device.transmit(frame, tx_params.hw_rate, tx_params.bw,
                                                  tx_params.no_ack, err, tx_params.gi_ltf, rt_len);
                if (sent == Rtw8922a::TxResult::Busy) break;
                if (sent == Rtw8922a::TxResult::Failed) {
                    log_line("TX failed: " + err);
                    failed = true;
                    break;
                }
                if (sent == Rtw8922a::TxResult::Submitted) {
                    ++tx_sent;
                    if (is_data) ++tx_data_sent;
                }
                if (sent == Rtw8922a::TxResult::InvalidFrame) ++tx_invalid;
            } else {
                ++tx_invalid;
            }
            tx_q.pop_front();
        }
        if (failed) break;

        rx_batch.clear();
        uint64_t got = 0;
        bool country_confirmed = false;
        const bool ok = device.poll_raw(
            [&](std::span<const uint8_t> raw, const rtw89::RxDescInfo& desc) {
                ++got;
                if (desc.crc32_err) { ++rx_crc; return; }
                if (desc.icv_err) { ++rx_icv; return; }
                if (desc.hdr_cnv_size) { ++rx_converted; return; }
                const auto f = rtw89::radiotap::strip_fcs(raw, true);
                if (f.size() < 10) return;

                ++rx_total;
                const auto addresses = rtw89::wifi_addresses(f);
                if (!addresses) return;
                const bool data = (f[0] & 0x0cu) == 0x08u;
                if (std::memcmp(f.data() + 10, own_mac.data(), own_mac.size()) == 0) {
                    ++rx_self;
                    return;
                }
                if (data) {
                    ++rx_data;
                    if (addresses->bssid == rtw89::kAwdlBssid) {
                        ++rx_awdl_data;
                        if (addresses->receiver[0] & 1u) ++rx_awdl_group;
                        if (addresses->receiver == own_mac) {
                            ++rx_awdl_to_us;
                            if (desc.addr1_match) ++rx_awdl_a1_match;
                        }
                    }
                    if (addresses->receiver == own_mac) {
                        ++rx_to_us;
                        if (desc.addr1_match) ++rx_a1_match;
                    }
                }
                if (filter_active && addresses->bssid != bssid_filter) return;
                if (awdl::is_awdl_action(f.data(), f.size())) {
                    ++rx_awdl;
                    PeerSequenceObservation observed{addresses->source, {}};
                    if (awdl::peer_sequence(f.data(), f.size(), observed.slots.data())) {
                        if (observed.slots != peer_seq) {
                            peer_seq = observed.slots;
                            const unsigned ch = awdl::peer_channel(peer_seq.data());
                            if (ch && ch != peer_5g) {
                                peer_5g = ch;
                                log_line("event: peer-channel " + std::to_string(ch));
                            }
                        }
                        const auto logged = std::span(peer_observations).first(peer_observations_logged);
                        if (peer_observations_logged < peer_observations.size() &&
                            std::ranges::find(logged, observed) == logged.end()) {
                            peer_observations[peer_observations_logged++] = observed;
                            std::string slots;
                            slots.reserve(47);
                            for (size_t i = 0; i < observed.slots.size(); ++i) {
                                if (i) slots += ',';
                                slots += std::to_string(observed.slots[i]);
                            }
                            const bool rssi_valid = desc.rssi > 1 && (desc.rssi >> 2) <= 110;
                            const std::string rssi = rssi_valid
                                ? std::to_string(static_cast<int>(desc.rssi >> 2) - 110)
                                : "unknown";
                            log_line("awdl-peer source=" + mac_string(observed.source) +
                                     " rx-channel=" + std::to_string(active_ch) +
                                     " slots=" + slots + " rssi=" + rssi +
                                     " hw-a1=" + std::to_string(desc.addr1_match ? 1 : 0) +
                                     " rate=" + rtw89::format_rx_rate(desc.data_rate));
                        }
                    }
                    char cc[3]{};
                    if (awdl::peer_country(f.data(), f.size(), cc) && peer_country.note(cc)) {
                        log_line("event: peer-country " + std::string(peer_country.confirmed));
                        country_confirmed = true;
                    }
                }
                if (!client_address_set) return;
                int dbm = -60;
                if (desc.rssi > 1 && (desc.rssi >> 2) <= 110) {
                    dbm = static_cast<int>(desc.rssi >> 2) - 110;
                }
                // Owl decodes A-MSDUs and uses each subframe's source and destination.
                rtw89::radiotap::append_rx_wire(f, static_cast<int8_t>(std::clamp(dbm, -110, 0)),
                                               active_ch, rx_batch);
            },
            err);
        if (!ok) {
            log_line("poll_raw failed: " + err);
            failed = true;
            break;
        }
        // Wait until poll_raw releases the RX ring before a power refresh drains pending TX.
        if (country.empty() && country_confirmed &&
            !device.set_regulatory_domain(
                rtw89::mac::regulatory_domain_for_country(peer_country.confirmed), err)) {
            log_line("TX power refresh failed: " + err);
            failed = true;
            break;
        }
        if (!rx_batch.empty()) {
            std::lock_guard lk(pipe_mu);
            if (hello_sent && session == pipe_session) pipe.send_raw(rx_batch);
        }

        const auto tp = std::chrono::steady_clock::now();
        if (tp - last_report >= std::chrono::seconds(5)) {
            const auto& st = device.tx_stats();
            std::printf("radio: rx: %llu frames (%llu self, %llu AWDL action, %llu data, "
                        "%llu AWDL data [%llu group, %llu to us, %llu AWDL hardware A1 matches]), "
                        "%llu addressed to us (%llu hardware A1 matches) "
                        "(tx %llu [%llu CH0 data], ok %llu [%llu ACK requested, %llu no ACK], retry_fail %llu, "
                        "drop %llu, invalid %llu, unexpected RPQ %llu, firmware halts %llu) "
                        "RX discarded [CRC %llu, ICV %llu, header conversion %llu]\n",
                        static_cast<unsigned long long>(rx_total),
                        static_cast<unsigned long long>(rx_self),
                        static_cast<unsigned long long>(rx_awdl),
                        static_cast<unsigned long long>(rx_data),
                        static_cast<unsigned long long>(rx_awdl_data),
                        static_cast<unsigned long long>(rx_awdl_group),
                        static_cast<unsigned long long>(rx_awdl_to_us),
                        static_cast<unsigned long long>(rx_awdl_a1_match),
                        static_cast<unsigned long long>(rx_to_us),
                        static_cast<unsigned long long>(rx_a1_match),
                        static_cast<unsigned long long>(tx_sent),
                        static_cast<unsigned long long>(tx_data_sent),
                        static_cast<unsigned long long>(st.ok),
                        static_cast<unsigned long long>(st.ack_requested_ok),
                        static_cast<unsigned long long>(st.no_ack_ok),
                        static_cast<unsigned long long>(st.retry_fail),
                        static_cast<unsigned long long>(st.lifetime_drop + st.macid_drop + st.other_fail + tx_stale),
                        static_cast<unsigned long long>(tx_invalid),
                        static_cast<unsigned long long>(st.unexpected_rpp),
                        static_cast<unsigned long long>(device.firmware_halt_reports()),
                        static_cast<unsigned long long>(rx_crc),
                        static_cast<unsigned long long>(rx_icv),
                        static_cast<unsigned long long>(rx_converted));
            std::fflush(stdout);
            last_report = tp;
        }

        if (got == 0) {
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        }
    }

    g_stop.store(true);
    if (reader.joinable()) reader.join();
    return shutdown(failed);
}
