# SPDX-License-Identifier: GPL-3.0-only
"""nekodrop's stand-in for anDrop's received_files (macOS quarantine xattr)."""


def mark_download(path):
    # Windows has no quarantine attribute to set here; files keep the save
    # folder's own security and nekodrop never opens them on its own.
    return None
