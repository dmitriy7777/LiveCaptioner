[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$runtime = Join-Path $PSScriptRoot 'tinyasr'
$source = Join-Path $runtime 'source'
$revision = '39021c5372df3d311c9968583c60331e03ab097b'
$toolchains = Join-Path $PSScriptRoot 'toolchains'

function Invoke-Checked {
    param([string]$Command, [string[]]$Arguments)
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command failed ($LASTEXITCODE)." }
}

function Expand-VerifiedModel {
    param([string]$Name, [string]$Hash)
    $compressed = Join-Path $source "models/$Name.gz"
    if ((Get-FileHash -LiteralPath $compressed -Algorithm SHA256).Hash -ne $Hash) {
        throw "Checksum mismatch: $Name.gz"
    }
    $destination = Join-Path $projectRoot "Models/TinyASR/$Name"
    $temporary = "$destination.partial"
    $inputStream = [IO.File]::OpenRead($compressed)
    try {
        $gzip = [IO.Compression.GZipStream]::new($inputStream, [IO.Compression.CompressionMode]::Decompress)
        try {
            $outputStream = [IO.File]::Create($temporary)
            try { $gzip.CopyTo($outputStream) } finally { $outputStream.Dispose() }
        } finally { $gzip.Dispose() }
    } finally { $inputStream.Dispose() }
    Move-Item -LiteralPath $temporary -Destination $destination -Force
}

New-Item -ItemType Directory -Path $runtime, (Join-Path $projectRoot 'Models/TinyASR') -Force | Out-Null
if (-not (Test-Path -LiteralPath (Join-Path $source '.git'))) {
    Invoke-Checked git @('clone', '--filter=blob:none', '--no-checkout', 'https://github.com/dkaraush/tinyasr.git', $source)
}
Invoke-Checked git @('-C', $source, 'fetch', '--depth=1', '--filter=blob:none', 'origin', $revision)
Invoke-Checked git @('-C', $source, 'sparse-checkout', 'set', '--no-cone', '/src/', '/include/', '/Cargo.toml',
    '/Cargo.lock', '/LICENSE', '/README.md', '/models/en-ru-uk.tzf.gz', '/models/silero_vad.onnx.gz', '/models/tinylid.bin.gz')
Invoke-Checked git @('-C', $source, 'checkout', '--detach', $revision)

# Keep Rust entirely inside the ignored project toolchain directory; no machine PATH changes.
$previousCargo = $env:CARGO_HOME
$previousRustup = $env:RUSTUP_HOME
try {
    $env:CARGO_HOME = Join-Path $toolchains 'cargo'
    $env:RUSTUP_HOME = Join-Path $toolchains 'rustup'
    $cargo = Join-Path $env:CARGO_HOME 'bin/cargo.exe'
    if (-not (Test-Path -LiteralPath $cargo)) {
        New-Item -ItemType Directory -Path $toolchains -Force | Out-Null
        $installer = Join-Path $toolchains 'rustup-init.exe'
        Invoke-WebRequest 'https://static.rust-lang.org/rustup/dist/x86_64-pc-windows-gnu/rustup-init.exe' -OutFile $installer
        Invoke-Checked $installer @('-y', '--no-modify-path', '--profile', 'minimal', '--default-host',
            'x86_64-pc-windows-gnu', '--default-toolchain', '1.101.0')
    }
    Push-Location $source
    try {
        # Self-contained GNU linker avoids requiring Visual C++ Build Tools or a separate GCC installation.
        Invoke-Checked $cargo @('rustc', '--release', '--features', 'c-api', '--crate-type', 'cdylib', '--',
            '-C', 'linker=rust-lld', '-C', 'link-self-contained=yes')
    } finally { Pop-Location }
} finally {
    $env:CARGO_HOME = $previousCargo
    $env:RUSTUP_HOME = $previousRustup
}

$builtLibrary = Join-Path $source 'target/release/tinyasr.dll'
$installedLibrary = Join-Path $runtime 'tinyasr.dll'
# A model-only update should work even when the identical native DLL is already loaded by the app.
if (-not (Test-Path -LiteralPath $installedLibrary) -or
    (Get-FileHash -LiteralPath $builtLibrary).Hash -ne (Get-FileHash -LiteralPath $installedLibrary).Hash) {
    Copy-Item -LiteralPath $builtLibrary -Destination $installedLibrary -Force
}
Copy-Item -LiteralPath (Join-Path $source 'LICENSE') -Destination (Join-Path $runtime 'LICENSE.txt') -Force
Expand-VerifiedModel 'en-ru-uk.tzf' '5215D4E6C90B9C119F1267862D83833BA5B6EA9C28C5DF4EBEFE4265E26F2F53'
Expand-VerifiedModel 'silero_vad.onnx' '4F4FD094F7D05A852D037C5C190C91FD2C0B87047F4F788DA63AD7322E7FBC13'
Expand-VerifiedModel 'tinylid.bin' '3C5A84E8EF21C8245F07A9FE1F3EA2C0BF1366B2A2DB7ECC26668D491ECF8E79'
Write-Output "TinyASR ready: $runtime (source $revision). Run dotnet build."
