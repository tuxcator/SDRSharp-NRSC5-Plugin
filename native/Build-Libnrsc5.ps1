# Builds native\nrsc5 (theori-io/nrsc5 5fe1c3b + native\patches\nrsc5-sidebands.patch) the same way
# as the shipped libnrsc5.dll: same MSYS2/GCC 16.1 and the same CMake options as
# FM-DX-Windows-Portable\scripts\build-nrsc5-msys2.sh (see build-libnrsc5.sh). It links the patched
# faad2 that build already left in its .cache, so no network is needed. FM-DX-Windows-Portable is
# only read, never written.
param(
    [string]$Output = (Join-Path $PSScriptRoot 'out'),
    [string]$FmDxRoot = ''
)
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($FmDxRoot)) {
    # Next to the project, as scripts\Get-Dependencies.ps1 expects (the git repository), or one
    # level higher when the project sits inside a snapshot folder (SDRSharp-NRSC5-Dev-x\Codigo-fuente).
    $project = Split-Path $PSScriptRoot -Parent
    $candidates = @((Join-Path (Split-Path $project -Parent) 'FM-DX-Windows-Portable'),
                    (Join-Path (Split-Path (Split-Path $project -Parent) -Parent) 'FM-DX-Windows-Portable'))
    $FmDxRoot = @($candidates | Where-Object { Test-Path -LiteralPath $_ }) + $candidates | Select-Object -First 1
}
$FmDxRoot = (Resolve-Path -LiteralPath $FmDxRoot).Path
$bash = Join-Path $FmDxRoot '.cache\msys2\msys64\usr\bin\bash.exe'
$faad = Join-Path $FmDxRoot '.cache\nrsc5-build\faad2-prefix'
$source = Join-Path $PSScriptRoot 'nrsc5'
$build = Join-Path $PSScriptRoot 'build'
$shell = Join-Path $PSScriptRoot 'build-libnrsc5.sh'
foreach ($required in @($bash, $shell, (Join-Path $faad 'lib\libfaad_hdc.a'), (Join-Path $faad 'include\neaacdec.h'), (Join-Path $source 'CMakeLists.txt'))) {
    if (-not (Test-Path -LiteralPath $required)) { throw "Missing $required" }
}
New-Item -ItemType Directory -Force -Path $build, $Output | Out-Null

$names = 'MSYSTEM', 'CHERE_INVOKING', 'NRSC5_SRC', 'NRSC5_BUILD', 'NRSC5_FAAD'
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    $env:MSYSTEM = 'MINGW64'
    $env:CHERE_INVOKING = '1'
    $env:NRSC5_SRC = $source
    $env:NRSC5_BUILD = $build
    $env:NRSC5_FAAD = $faad
    & $bash -l $shell.Replace('\', '/')
    if ($LASTEXITCODE -ne 0) { throw "libnrsc5 build failed (exit $LASTEXITCODE)." }
} finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}

$dll = Join-Path $build 'src\libnrsc5.dll'
if (-not (Test-Path -LiteralPath $dll)) { throw "Build did not produce $dll" }
Copy-Item -LiteralPath $dll -Destination (Join-Path $Output 'libnrsc5.dll') -Force
Write-Host "libnrsc5.dll -> $Output"
