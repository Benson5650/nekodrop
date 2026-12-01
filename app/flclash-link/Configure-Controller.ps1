# SPDX-License-Identifier: GPL-2.0-only
[CmdletBinding(DefaultParameterSetName = 'Explicit')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Explicit')]
    [ValidateRange(1, 65535)]
    [int]$Port,
    [Parameter(Mandatory, ParameterSetName = 'Explicit')]
    [string]$CorePath,
    [Parameter(Mandatory, ParameterSetName = 'FlClash')]
    [switch]$FlClash
)

$ErrorActionPreference = 'Stop'
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$created = $false
$guard = [Threading.Mutex]::new($false, "Local\NekoDrop.FlClashLink.$sid", [ref]$created)
try {
    if (!$created) { throw 'Stop the watcher with --stop and wait for it to exit before changing controllers.' }
    $directory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'nekodrop\flclash-link'
    $config = Join-Path $directory 'controller.json'
    if ($FlClash) {
        if (Test-Path -LiteralPath $config) { Remove-Item -LiteralPath $config }
        return
    }

    $exe = Get-Item -LiteralPath $CorePath
    if ($exe -isnot [IO.FileInfo] -or $exe.Extension -ne '.exe' -or $exe.FullName.StartsWith('\\')) {
        throw 'CorePath must point to a local core executable.'
    }
    $secret = Read-Host 'External controller secret' -AsSecureString
    if (!$secret.Length) { throw 'An external controller secret is required.' }
    Add-Type -AssemblyName System.Security
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToGlobalAllocUnicode($secret)
    $clear = $null
    try {
        $value = [Runtime.InteropServices.Marshal]::PtrToStringUni($ptr)
        if ($value -match '[\s\p{Cc}]') { throw 'The controller secret must contain no whitespace or control characters.' }
        $clear = [Text.Encoding]::UTF8.GetBytes($value)
        $protected = [Security.Cryptography.ProtectedData]::Protect(
            $clear, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
    }
    finally {
        if ($null -ne $clear) { [Array]::Clear($clear, 0, $clear.Length) }
        [Runtime.InteropServices.Marshal]::ZeroFreeGlobalAllocUnicode($ptr)
        $secret.Dispose()
    }
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    $json = [ordered]@{ port = $Port; corePath = $exe.FullName; protectedSecret = [Convert]::ToBase64String($protected) } |
        ConvertTo-Json -Compress
    $temp = Join-Path $directory 'controller.json.tmp'
    [IO.File]::WriteAllText($temp, $json)
    if (Test-Path -LiteralPath $config) {
        [IO.File]::Replace($temp, $config, [NullString]::Value)
    } else {
        [IO.File]::Move($temp, $config)
    }
}
finally { $guard.Dispose() }
