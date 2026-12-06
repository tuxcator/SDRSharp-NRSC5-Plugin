# Runs the sideband acceptance matrix with SidebandChecks.exe and prints PASS/FAIL per check.
#   -Stage Baseline : the rebuilt DLL decodes the recording exactly like the shipped one.
#   -Stage Sidebands: nrsc5_set_sidebands behaves as the design asks, including against a
#                     synthetic FM station on the adjacent channel.
# Each DLL path must sit next to its dependencies (fftw, gcc, winpthread, rtlsdr).
param(
    [Parameter(Mandatory)] [string]$Reference,
    [Parameter(Mandatory)] [string]$Candidate,
    [string]$Wav = '',
    [double]$Offset = -100000,
    [ValidateSet('Baseline', 'Sidebands')] [string]$Stage = 'Sidebands',
    [int[]]$Levels = @(0, 5, 10, 15, 20, 25, 30)
)
$ErrorActionPreference = 'Stop'
if (-not $Wav) { $Wav = Join-Path $PSScriptRoot 'recordings\xhtkr-103700-center103800-1475k.wav' }
$exe =Join-Path $PSScriptRoot 'bin\Release\net9.0\SidebandChecks.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "Build the bench first: dotnet build -c Release ($exe)" }
$script:failures = 0

function Invoke-Bench([string]$dll, [string[]]$extra) {
    $line = & $exe --dll $dll --wav $Wav --offset $Offset @extra
    $code = $LASTEXITCODE
    $values = @{ exit = $code; line = "$line" }
    foreach ($pair in ("$line" -split '\s+')) {
        if ($pair -match '^([a-z0-9_]+)=(.*)$') { $values[$Matches[1]] = $Matches[2] }
    }
    return $values
}

function Num($values, [string]$key) { [double]::Parse($values[$key], [Globalization.CultureInfo]::InvariantCulture) }

function Check([bool]$ok, [string]$what) {
    if ($ok) { Write-Host "PASS  $what" } else { Write-Host "FAIL  $what"; $script:failures++ }
}

$base = Invoke-Bench $Reference @('--pcm-hash')
Write-Host "reference: $($base.line)"
$baseFrames = Num $base 'audio_frames'
$baseBer = Num $base 'ber'
Check ((Num $base 'sync') -ge 1 -and $baseFrames -gt 0) 'reference DLL synchronizes and plays HD1'

$same = Invoke-Bench $Candidate @('--pcm-hash')
Write-Host "candidate: $($same.line)"
Check ($same.pcm_sha256 -eq $base.pcm_sha256 -and $same.audio_frames -eq $base.audio_frames) 'candidate with both sidebands = reference, byte for byte'

$probe = & $exe --dll $Reference --probe
Check ("$probe" -eq 'sidebands=unsupported' -and $LASTEXITCODE -eq 0) 'reference DLL reports sidebands=unsupported without failing'

if ($Stage -eq 'Sidebands') {
    $probe = & $exe --dll $Candidate --probe
    Check ("$probe" -eq 'sidebands=supported') 'candidate DLL exports nrsc5_set_sidebands'

    # Allowed BER with one sideband: double the reference, but never below 0.1 %. The recording
    # decodes at BER 0, and counting the erased half as errors would read about 25 %.
    $berLimit = [Math]::Max(2 * $baseBer, 0.001)
    foreach ($side in @(@{ name = 'nrsc5 lower'; args = @('--lower', '0') }, @{ name = 'nrsc5 upper'; args = @('--upper', '0') })) {
        $r = Invoke-Bench $Candidate $side.args
        Write-Host "$($side.name) off: $($r.line)"
        Check ((Num $r 'sync') -ge 1) "$($side.name) sideband off: still synchronizes"
        Check ((Num $r 'audio_frames') -ge 0.8 * $baseFrames) "$($side.name) sideband off: HD1 keeps >= 80 % of its audio"
        Check ((Num $r 'ber') -le $berLimit) "$($side.name) sideband off: BER stays <= $berLimit (erasures not counted as errors)"
    }

    $both = Invoke-Bench $Candidate @('--try-both-off', '--pcm-hash')
    Write-Host "both off attempt: $($both.line)"
    Check ($both.both_off -eq '-1' -and $both.pcm_sha256 -eq $base.pcm_sha256) 'turning both off is refused and changes nothing'

    # NRSC-5 FM is spectrally inverted: the station above the carrier lands on what libnrsc5
    # (and the bench's --lower/--upper, which are the raw C API) calls the lower sideband.
    foreach ($case in @(@{ hz = 200000; off = @('--lower', '0'); label = 'RF-upper (nrsc5 lower)' }, @{ hz = -200000; off = @('--upper', '0'); label = 'RF-lower (nrsc5 upper)' })) {
        Write-Host ''
        Write-Host ("Interferer at {0:+0;-0} kHz            both on            {1} off" -f ($case.hz / 1000), $case.label)
        $broken = $null
        foreach ($level in $Levels) {
            $common = @('--interferer', "$($case.hz)", '--level', "$level")
            $on = Invoke-Bench $Candidate $common
            $off = Invoke-Bench $Candidate ($common + $case.off)
            $onPct = 100 * (Num $on 'audio_frames') / $baseFrames
            $offPct = 100 * (Num $off 'audio_frames') / $baseFrames
            Write-Host ("  {0,3} dB   HD1 {1,5:0.0} %  BER {2:0.0000}  MER {3}/{4}   |   HD1 {5,5:0.0} %  BER {6:0.0000}" -f `
                $level, $onPct, (Num $on 'ber'), $on.mer_l, $on.mer_u, $offPct, (Num $off 'ber'))
            if ($null -eq $broken -and $onPct -lt 50) { $broken = @{ level = $level; offPct = $offPct } }
        }
        if ($null -eq $broken) {
            Check $false "$($case.label): no tested level broke reception with both sidebands on; raise -Levels"
        } else {
            Check ($broken.offPct -ge 80) ("$($case.label): at $($broken.level) dB both-on falls under 50 %; with the $($case.label) sideband off HD1 keeps {0:0.0} %" -f $broken.offPct)
        }
    }
}

Write-Host ''
if ($script:failures -eq 0) { Write-Host 'ALL PASS'; exit 0 } else { Write-Host "$script:failures FAILED"; exit 1 }
