# Pinned, separate Python worker for the optional LAN Huawei Share transport.
# anDrop's Huawei runtime (https://github.com/TakeruF/androp, GPL-3.0-only)
# is staged unchanged; installer\huaweishare adds the Windows adaptation, the
# stand-ins for anDrop's macOS-only modules and the nekodrop bridge.
param(
  [Parameter(Mandatory)][string]$Stage,
  [Parameter(Mandatory)][string]$Downloads,
  [switch]$Offline
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$upstream = Join-Path $repo 'third_party\androp'
$pin = 'e16323d9adfc14af0683b5e8f602a14760516e45'
$commit = git -C $upstream rev-parse HEAD
if ($LASTEXITCODE -or "$commit" -ne $pin) { throw 'Run scripts\fetch-deps.ps1 to get the pinned anDrop Huawei runtime.' }
$changes = git -C $upstream status --porcelain
if ($LASTEXITCODE -or $changes) { throw 'anDrop checkout is not clean.' }
$stagePath = [IO.Path]::GetFullPath($Stage)
$dest = Join-Path $stagePath 'huaweishare'
$sources = Join-Path $dest 'androp\Sources'
$scripts = Join-Path $dest 'androp\scripts'
$wheels = Join-Path ([IO.Path]::GetFullPath($Downloads)) 'huaweishare-wheels'
$lock = Join-Path $PSScriptRoot 'huaweishare-wheels.txt'
New-Item -ItemType Directory -Force $dest, $sources, $scripts, $wheels | Out-Null
$target = @('--platform','win_amd64','--implementation','cp','--python-version','3.12',
            '--only-binary=:all:','--require-hashes','--no-deps','-r',$lock)
if (-not $Offline) {
  python -m pip download --disable-pip-version-check --dest $wheels @target
  if ($LASTEXITCODE) { throw 'Huawei Share wheel download failed.' }
}
python -m pip install --disable-pip-version-check --no-user --no-compile --no-index --find-links $wheels --target $dest @target
if ($LASTEXITCODE) { throw 'Huawei Share dependency staging failed.' }
# Only the Huawei runtime and its protocol modules; nothing of anDrop's macOS app.
foreach ($f in 'huawei_runtime.py', 'huawei_tcp.py') { Copy-Item -LiteralPath "$upstream\Sources\$f" -Destination $sources }
foreach ($n in 'transfer-probe', 'receive-probe', 'receive-channels', 'auth-probe', 'file-batch') {
  Copy-Item -LiteralPath "$upstream\scripts\huawei-$n.py" -Destination $scripts
}
# nekodrop's stand-ins for anDrop's engine, network_routes, received_files and motion_photos.
Copy-Item "$repo\installer\huaweishare\shims\*.py" -Destination $sources
Copy-Item -LiteralPath "$repo\installer\huaweishare\huaweishare-bridge.py", "$repo\installer\huaweishare\win_compat.py" -Destination $dest
Copy-Item -LiteralPath "$upstream\LICENSE" -Destination "$dest\LICENSE.androp.txt"
Copy-Item -LiteralPath "$upstream\NOTICE.en.md" -Destination "$dest\NOTICE.androp.md"
Set-Content -Encoding utf8 "$dest\SOURCE.txt" @"
Huawei Share worker for nekodrop (experimental, off by default).
Protocol code: anDrop by anDrop contributors, GPL-3.0-only
  https://github.com/TakeruF/androp/tree/$pin
  androp\Sources\huawei_runtime.py, huawei_tcp.py and androp\scripts\huawei-*.py are unmodified.
Windows adaptation, stand-in modules and bridge: nekodrop, GPL-3.0-only
  https://github.com/zheznanohana/nekodrop/tree/main/installer/huaweishare
This worker is a separate program that nekodrop starts and talks to over stdin/stdout.
"@
$py = Join-Path $stagePath 'python\python.exe'
& $py -I "$dest\huaweishare-bridge.py" --selftest
if ($LASTEXITCODE) { throw 'Huawei Share staged worker self-test failed.' }
