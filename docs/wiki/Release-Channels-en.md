# Updates and release channels

[简体中文](Release-Channels) · English

## Two channels

| Channel | What it is | Who it's for |
|---|---|---|
| **Stable** (marked Latest on GitHub) | A version that's been proven for a while and locked in. As of 2026-11-30 the stable release is **v2.4.2** | People who just want it to work |
| **Preview** (marked Pre-release on GitHub) | Built and released as fixes land: newest fixes and features, and possibly new problems | People waiting on a specific bug fix; people who want to help test |

Many fixes appear in a preview first. If a developer says in an issue "fixed in v2.4.6" while v2.4.6 is still a preview, you need the preview channel to get it.

What changed in each version is in the [changelog](https://github.com/zheznanohana/nekodrop/blob/main/CHANGELOG.md); each heading says Stable / 稳定版 or Preview / 预览版.

The GitHub Releases page keeps only the latest few previews plus the stable release; older versions remain available as Git tags.

## Choosing

In **Settings → About & updates**:

- **Include preview releases**: **on by default**, so you get previews too. Turn it off to get stable releases only.
- **Check for updates automatically**: on by default. Turn it off to stop automatic checks.
- **Check now**: check once by hand.
- **Delete the installer after installation**: removes the downloaded installer only after a successful install; it's kept after a failure or cancel so you can retry.
- **After an update**: open the **Main panel**, or start in the **Tray** only.

## How automatic updates work

- About a minute after nekodrop starts it checks GitHub for a new version, then every 6 hours. It uses the Windows system proxy; if `api.github.com` is unreachable or rate-limited, it falls back to GitHub's web pages.
- A new version shows a notification such as "Update available: v2.4.x" or "Preview available: v2.4.x".
- Click **Update**: the installer downloads (showing its speed) → it's checked against the SHA-256 GitHub publishes → the installer runs (Windows asks for administrator rights).
- **It never installs without you knowing.** Click **Later** and nothing is installed.
- AirDrop restarts for a moment during the update; you don't need to uninstall the old version first.

## When an automatic update fails

- "GitHub API rate-limited" or "automatic check failed": usually a proxy or shared network using up GitHub's quota. Try later, or click **Open Releases** and install by hand.
- Manual update: download the new `nekodrop-<version>-setup.exe` from [Releases](https://github.com/zheznanohana/nekodrop/releases) and run it over the existing install.

## Installer signing

From the v2.4.6 preview, release installers are signed by [SignPath Foundation](https://signpath.org) (with a test certificate for now, switching when the real one arrives). Earlier installers had no commercial code signature, so Windows SmartScreen may warn; click **More info → Run anyway**. All binaries are built from the open-source repository.
