// SPDX-License-Identifier: GPL-2.0-only
/* User-mode client for driver/regproxy's register window. */
#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <cfgmgr32.h>
#include <winioctl.h>

#include <cstdint>
#include <span>
#include <string>

/* Keep this include pointed at the driver-owned wire definition.  There must
 * not be a second, subtly different copy in the radio source tree. */
#include "../../driver/regproxy/regproxy_ioctl.h"

class Rtw89Proxy {
public:
  Rtw89Proxy() = default;
  ~Rtw89Proxy();
  Rtw89Proxy(const Rtw89Proxy &) = delete;
  Rtw89Proxy &operator=(const Rtw89Proxy &) = delete;

  bool open(std::string &error);
  void close();
  bool is_open() const { return _handle != nullptr; }

  uint16_t vendor() const { return _vendor; }
  uint16_t device() const { return _device; }
  uint16_t subsystem() const { return _subsystem; }
  uint32_t bar_len() const { return _bar_len; }
  bool failed() const { return _failed; }

  uint8_t read8(uint32_t offset);
  uint16_t read16(uint32_t offset);
  uint32_t read32(uint32_t offset);

  bool write8(uint32_t offset, uint8_t value);
  bool write16(uint32_t offset, uint16_t value);
  bool write32(uint32_t offset, uint32_t value);
  bool set8(uint32_t offset, uint8_t bits);
  bool set16(uint32_t offset, uint16_t bits);
  bool set32(uint32_t offset, uint32_t bits);
  bool clear8(uint32_t offset, uint8_t bits);
  bool clear16(uint32_t offset, uint16_t bits);
  bool clear32(uint32_t offset, uint32_t bits);

  /* Reads and writes are returned in-place in `ops`. */
  bool batch(std::span<REGPROXY_OP> ops);
  /* An empty span clears the driver's close-op list. */
  bool set_close_ops(std::span<const REGPROXY_OP> ops);

private:
  bool one(uint32_t offset, uint32_t value, uint8_t width, uint8_t kind,
           uint32_t *read_value);

  void *_handle = nullptr;
  uint16_t _vendor = 0;
  uint16_t _device = 0;
  uint16_t _subsystem = 0;
  uint32_t _bar_len = 0;
  bool _failed = false;
};
