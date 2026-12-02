// SPDX-License-Identifier: GPL-2.0-only
#include "rtw89_rx.h"
#include "rtw89_regs.h"

#include <algorithm>
#include <cstdio>

namespace rtw89 {
namespace {
using namespace rtw89_regs;

constexpr uint32_t kRxBdHeaderSize = sizeof(uint32_t);

std::optional<RxDescInfo> read_rxbd_descriptor(std::span<const uint8_t> written) {
    if (written.size() < kRxBdHeaderSize + sizeof(RxDescShortV2)) return std::nullopt;

    const auto w0 = read_le32(written.data() + kRxBdHeaderSize);
    const size_t desc_size = (w0 & kBeRxdLongRxd) ? sizeof(RxDescLongV2) : sizeof(RxDescShortV2);
    const size_t phy_size = bits_get(w0, kBeRxdPhyRptSzMask, 22) * 8;
    if (written.size() < kRxBdHeaderSize + desc_size + phy_size) return std::nullopt;

    return query_rxdesc_v2(written.data(), kRxBdHeaderSize);
}

MacAddress address_at(std::span<const uint8_t> bytes, size_t offset) {
    MacAddress address{};
    std::copy_n(bytes.data() + offset, address.size(), address.begin());
    return address;
}

std::optional<std::string> beacon_ssid(std::span<const uint8_t> ies) {
    while (ies.size() >= 2) {
        const size_t length = ies[1];
        if (length > ies.size() - 2) break;
        if (ies[0] == 0 && length <= 32)
            return std::string(reinterpret_cast<const char*>(ies.data() + 2), length);
        ies = ies.subspan(length + 2);
    }
    return std::nullopt;
}

} // namespace

std::optional<std::span<const uint8_t>> rpq_report_payload(std::span<const uint8_t> buffer,
                                                           uint32_t bd_info) {
    constexpr uint32_t single_segment = RTW89_PCI_RXBD_FS | RTW89_PCI_RXBD_LS;
    const size_t bytes = bd_info & RTW89_PCI_RXBD_WRITE_SIZE;
    // pci.c requires both flags on RPQ, even on chips that infer FS on RXQ.
    if ((bd_info & single_segment) != single_segment || bytes > buffer.size()) return std::nullopt;

    // pci.c: rtw89_pci_release_tx_skbs uses the BD write size and RXD offset.
    const auto desc = read_rxbd_descriptor(buffer.first(bytes));
    if (!desc) return std::nullopt;
    const size_t start = static_cast<size_t>(desc->offset) + desc->rxd_len;
    if (start >= bytes || (bytes - start) % sizeof(uint32_t)) return std::nullopt;
    return buffer.subspan(start, bytes - start);
}

RxQueueAssembler::Result RxQueueAssembler::push(std::span<const uint8_t> buffer, uint32_t bd_info) {
    const bool first = !continuation_; // RTL8922AE RXQ has no first-segment bit.
    const bool last = (bd_info & RTW89_PCI_RXBD_LS) != 0;
    const size_t bytes = bd_info & RTW89_PCI_RXBD_WRITE_SIZE;
    size_t offset = kRxBdHeaderSize;
    continuation_ = !last;

    if (first) {
        segments_.clear();
        const auto desc = bytes <= buffer.size() ? read_rxbd_descriptor(buffer.first(bytes)) : std::nullopt;
        discard_ = !desc || !desc->pkt_size;
        if (!discard_) {
            packet_ = *desc;
            offset = static_cast<size_t>(packet_.offset) + packet_.rxd_len;
        }
    }

    if (!discard_ && offset <= bytes && bytes <= buffer.size() &&
        segments_.size() <= packet_.pkt_size) {
        const size_t remain = packet_.pkt_size - segments_.size();
        const size_t available = bytes - offset;
        // pci.c: rtw89_skb_put_rx_data clips excess bytes on a complete
        // single-buffer packet. Excess bytes invalidate a segmented packet.
        if (available > remain && !(first && last)) {
            discard_ = true;
        } else {
            const auto data = buffer.subspan(offset, std::min(available, remain));
            if (last && data.size() != remain) {
                discard_ = true;
            } else if (first && last) {
                return {Status::Complete, data};
            } else {
                segments_.insert(segments_.end(), data.begin(), data.end());
                if (last) return {Status::Complete, segments_};
            }
        }
    } else {
        discard_ = true;
    }

    return {last ? Status::Malformed : Status::Incomplete};
}

std::optional<WifiAddresses> wifi_addresses(std::span<const uint8_t> frame) {
    if (frame.size() < 24 || (frame[0] & 3u)) return std::nullopt;
    const auto type = frame[0] & 0x0cu;
    if (type != 0 && type != 0x08u) return std::nullopt;
    const auto a1 = address_at(frame, 4);
    const auto a2 = address_at(frame, 10);
    const auto a3 = address_at(frame, 16);
    if (type == 0) return WifiAddresses{a1, a2, a1, a3};
    switch (frame[1] & 3u) {
    case 1: return WifiAddresses{a1, a2, a3, a1};
    case 2: return WifiAddresses{a1, a3, a1, a2};
    case 3:
        if (frame.size() < 30) return std::nullopt;
        return WifiAddresses{a1, address_at(frame, 24), a3, std::nullopt};
    default: return WifiAddresses{a1, a2, a1, a3};
    }
}

std::optional<MonitorFrame> decode_wifi(std::span<const uint8_t> payload,
                                        const RxDescInfo& descriptor, const Channel& channel,
                                        bool has_fcs) {
    if (has_fcs) {
        if (payload.size() < 4) return std::nullopt;
        payload = payload.first(payload.size() - 4);
    }
    if (payload.size() < 4 || descriptor.hdr_cnv_size || (payload[0] & 3))
        return std::nullopt;
    MonitorFrame frame;
    frame.frame_control = static_cast<uint16_t>(payload[0] | (payload[1] << 8));
    frame.type = static_cast<WifiFrameType>((frame.frame_control >> 2) & 3);
    frame.length = descriptor.pkt_size;
    frame.rate = descriptor.data_rate;
    frame.addr1_match = descriptor.addr1_match;
    frame.channel = channel.primary;  // core.c: default RX frequency is the tuned primary.
    // rtw8922a_phy_rpt_to_rssi: the BE descriptor reports quarter-dB units.
    if (descriptor.rssi > 1 && (descriptor.rssi >> 2) <= 110)
        frame.rssi_dbm = (descriptor.rssi >> 2) - 110;

    const auto subtype = (frame.frame_control >> 4) & 15;
    if (frame.type == WifiFrameType::Control) {
        if (payload.size() < 10) return std::nullopt;
        frame.receiver = address_at(payload, 4);
        frame.destination = frame.receiver;
        // CTS/ACK carry only RA. BAR, BA, PS-Poll, RTS and CF-End carry a second address.
        if (subtype == 2 || subtype == 4 || subtype == 5 ||
            (subtype >= 8 && subtype != 12 && subtype != 13)) {
            if (payload.size() < 16) return std::nullopt;
            frame.source = address_at(payload, 10);
            if (subtype == 10) frame.bssid = frame.destination;
            if (subtype == 14 || subtype == 15) frame.bssid = frame.source;
        }
        return frame;
    }
    if (frame.type == WifiFrameType::Extension) return frame;
    const auto addresses = wifi_addresses(payload);
    if (!addresses) return std::nullopt;
    frame.receiver = addresses->receiver;
    frame.destination = addresses->destination;
    frame.source = addresses->source;
    frame.bssid = addresses->bssid;
    if (frame.type == WifiFrameType::Management && (subtype == 5 || subtype == 8) &&
        payload.size() >= 36) {
        frame.ssid = beacon_ssid(payload.subspan(36));
    }
    return frame;
}

std::string format_mac_address(const MacAddress& address) {
    char text[18];
    std::snprintf(text, sizeof(text), "%02x:%02x:%02x:%02x:%02x:%02x",
                  unsigned(address[0]), unsigned(address[1]), unsigned(address[2]),
                  unsigned(address[3]), unsigned(address[4]), unsigned(address[5]));
    return text;
}

std::string format_rx_rate(uint16_t rate) {
    constexpr std::array legacy{"1", "2", "5.5", "11", "6", "9", "12", "18", "24", "36", "48", "54"};
    constexpr std::array mode_names{"Legacy", "HT", "VHT", "HE", "EHT"};
    const auto mode = static_cast<size_t>((rate >> 8) & 7);
    const auto mcs = rate & 31;
    if (mode == 0 && (rate & 15) < legacy.size())
        return std::string(legacy[rate & 15]) + " Mb/s";
    if (mode > 0 && mode < mode_names.size()) {
        std::string result = std::string(mode_names[mode]) + " MCS " + std::to_string(mcs);
        if (mode > 1) result += " NSS " + std::to_string(((rate >> 5) & 7) + 1);
        return result;
    }
    return "hardware rate " + std::to_string(rate);
}

} // namespace rtw89
