param([string]$Distribution = '')

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$required = @(
    'README.md',
    'LICENSE',
    'THIRD_PARTY_NOTICES.md',
    'Plugin.xml.fragment',
    'src\SDRSharp.NRSC5\SDRSharp.NRSC5.csproj',
    'src\SDRSharp.NRSC5\Nrsc5Plugin.cs',
    'src\SDRSharp.NRSC5\Nrsc5Engine.cs',
    'src\SDRSharp.NRSC5\Nrsc5Native.cs',
    'src\SDRSharp.NRSC5\Nrsc5Panel.cs',
    'src\SDRSharp.NRSC5\PolyphaseResampler.cs',
    'src\SDRSharp.NRSC5\PluginInfo.cs',
    'src\SDRSharp.NRSC5\StationFacts.cs',
    'src\SDRSharp.NRSC5\FccStationDirectory.cs',
    'src\SDRSharp.NRSC5\LookupCache.cs',
    'src\SDRSharp.NRSC5\ReverseGeocoder.cs',
    'src\SDRSharp.NRSC5\HereImages.cs',
    'src\SDRSharp.NRSC5\HereMapsForm.cs',
    'src\SDRSharp.NRSC5\IqMixer.cs',
    'src\SDRSharp.NRSC5\IqBlockQueue.cs',
    'src\SDRSharp.NRSC5\TrackPresentation.cs',
    'src\SDRSharp.NRSC5\MetadataTrace.cs',
    'src\SDRSharp.NRSC5\SidebandSelection.cs',
    'src\SDRSharp.NRSC5\SidebandOverlay.cs',
    'src\SDRSharp.NRSC5\SidebandOverlay.Geometry.cs',
    'native\patches\nrsc5-sidebands.patch',
    'scripts\Get-Dependencies.ps1',
    'scripts\Build.ps1',
    'scripts\Install.ps1'
)
foreach ($relative in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $root $relative))) { throw "Falta $relative" }
}

$source = (Get-ChildItem -LiteralPath (Join-Path $root 'src\SDRSharp.NRSC5') -Filter '*.cs' -File | ForEach-Object { Get-Content -Raw -LiteralPath $_.FullName }) -join [Environment]::NewLine
foreach ($token in 'ProcessorType.RawIQ','Nrsc5Native.NativeFmSampleRate','nrsc5_pipe_samples_cf32','ProcessAudio','SelectedProgram','Nrsc5Event.Lot','ReceiveLot','BitrateKbps','SignalProbeSamples','SyncLossGraceMs','ConfirmSyncLoss','_lastDigitalTicks','remainingMs','_lastFrequency','LayoutArtworkSquare','DecodeArtwork','DbmCalibrationOffset','BuildChannelSelector','PREVIOUS','NEXT  ▶','Synchronized HD','AutoScroll = false','RowStyle(SizeType.Percent','Dock = DockStyle.Fill',
    'PolyphaseResampler','IqMixer','BufferSeconds','BufferingEnabled','EnsureCapacityFrames',
    'Nrsc5Layout','Nrsc5Mime.StationLogo','RefreshArtwork','FindLogoLocked','FindReferencedLocked',
    'ReceiveSig','MarkProgramAvailable','StepProgram','ProgramMask','PanelFonts',
    'Nrsc5Event.StationSlogan','Nrsc5Event.StationId','Nrsc5Event.StationLocation',
    'StationFactsChanged','ResetStationFacts','BeginFccLookup','PiCodeFor','InfoCard',
    'PI CODE','LOCATION','POWER',
    'ReverseGeocoder','ParseCensus','ParseNominatim','BeginSiteLookup','SitePlace','IsPlausible',
    'SiteContradictsCallsign','CountryFromCallsign','EffectiveCountry',
    'Nrsc5Event.HereImage','Nrsc5Event.EmergencyAlert','ReceiveHereImage','ReceiveEmergencyAlert',
    'HereMapsForm','HereDataChanged','ResetHereData','Traffic map','Weather map',
    'IqBlockQueue','DecoderLoop','DecodeBlock','PresentDueTracks','ArtworkResolver','XhdrReference.FromNative',
    'Id3XhdrParam','_portProgram','TotalConsumedFrames','DecoderLoad') {
    if ($source -notmatch [regex]::Escape($token)) { throw "Falta integracion: $token" }
}

# Las paginas de radio-locator.com y fmlist.org que traen eslogan, potencia y ubicacion
# estan prohibidas para clientes automaticos en sus robots.txt, asi que el plugin no las
# consulta: los datos salen de SIS y de la base publica de la FCC.
foreach ($forbidden in 'radio-locator','fmlist.org','cgi-bin/pat') {
    if ($source -match [regex]::Escape($forbidden)) {
        throw "El plugin no debe consultar ${forbidden}: su robots.txt lo prohibe."
    }
}
# Ninguna consulta de red puede bloquear el hilo del decodificador ni el de la interfaz.
if ($source -match '\.LookupAsync\([^)]*\)\.(Result|GetAwaiter)') {
    throw 'Las consultas de red deben esperarse con await, nunca bloqueando el hilo.'
}

# La cache en disco cambio de forma entre la 3.3 y la 3.3.1. Sin version en el fichero,
# la cache vieja se leia como "sin registro" y dejaba los campos vacios 30 dias.
$cache = Get-Content -Raw -LiteralPath (Join-Path $root 'src\SDRSharp.NRSC5\LookupCache.cs')
if ($cache -notmatch 'FormatVersion') {
    throw 'La cache en disco debe llevar version de formato para descartar la de builds anteriores.'
}

$panelSource = Get-Content -Raw -LiteralPath (Join-Path $root 'src\SDRSharp.NRSC5\Nrsc5Panel.cs')
# El mosaico se arma por las esquinas de cada tesela, no por su numero de pieza: el
# orden en que una emisora numera las nueve partes no esta documentado en ningun sitio.
$maps = Get-Content -Raw -LiteralPath (Join-Path $root 'src\SDRSharp.NRSC5\HereMapsForm.cs')
if ($maps -notmatch 'perDegreeX' -or $maps -notmatch 'perDegreeY') {
    throw 'Las teselas del mapa deben ubicarse por latitud y longitud, no por indice.'
}
# Sin propietario, la ventana de mapas se va detras de SDR# en cuanto este toma el foco.
if ($panelSource -notmatch '_maps\.Owner\s*=') {
    throw 'La ventana de mapas debe pertenecer a la ventana de SDR# para quedarse al frente.'
}
# Los mapas necesitan cientos de pixeles: no pueden vivir dentro del panel acoplado.
if ($panelSource -match 'PictureBox\s+_traffic|PictureBox\s+_weather') {
    throw 'Los mapas van en su propia ventana, no incrustados en el panel.'
}

# 4.0.0: libnrsc5 decodifica dentro de nrsc5_pipe_samples_cf32. Llamarla desde el callback
# IQ de SDR# le quita a SDR# unos 9 ms de cada bloque de 36 ms; va en el hilo del decodificador.
$engine = Get-Content -Raw -LiteralPath (Join-Path $root 'src\SDRSharp.NRSC5\Nrsc5Engine.cs')
$processIq = [regex]::Match($engine, 'public unsafe void ProcessIq[\s\S]*?\r?\n    \}').Value
if (-not $processIq) { throw 'No se pudo aislar ProcessIq para revisarlo.' }
if ($processIq -match 'nrsc5_pipe_samples_cf32|_resampler\.Process|_mixer\.Process') {
    throw 'ProcessIq corre en el hilo de SDR#: solo debe encolar el bloque, no mezclar, remuestrear ni decodificar.'
}

# Bandas laterales: las zonas verdes se pintan en el fondo del espectro, y la eleccion llega a
# libnrsc5 solo desde el hilo del decodificador, con la sesion viva y bajo _sessionGate.
foreach ($token in 'SpectrumAnalyzerBackgroundCustomPaint','SidebandSelection','SupportsSidebandSelection',
    'MarkSessionRestarted','OnStationChanged','InvalidateSpectrumGraphics','Lower sideband','Upper sideband') {
    if ($source -notmatch [regex]::Escape($token)) { throw "Falta integracion de bandas laterales: $token" }
}
if ($processIq -match 'nrsc5_set_sidebands|ApplySidebands') {
    throw 'ProcessIq no debe tocar libnrsc5: la eleccion de banda se aplica en el hilo del decodificador.'
}
if ($engine -notmatch 'lock \(_sessionGate\)\s*\{\s*if \(_session != IntPtr\.Zero\)\s*\{\s*ApplySidebands\(\);') {
    throw 'ApplySidebands debe llamarse dentro de lock (_sessionGate) y con la sesion abierta, antes de entregar las muestras.'
}
# El motor debe conocer la frecuencia de arranque: si no, el primer cambio de emisora cuenta
# como "primera sintonia" y una banda apagada sigue apagada en la emisora nueva.
$plugin = Get-Content -Raw -LiteralPath (Join-Path $root 'src\SDRSharp.NRSC5\Nrsc5Plugin.cs')
$initialize = [regex]::Match($plugin, 'public void Initialize\(ISharpControl control\)[\s\S]*?\r?\n    \}').Value
if ($initialize -notmatch '_engine\.SetInitialFrequency\(control\.Frequency\)') {
    throw 'Initialize debe pasar la frecuencia de arranque al motor (SetInitialFrequency) para distinguir el primer cambio de emisora.'
}
# SDR# guarda el fondo del espectro: las zonas solo se actualizan si el pintado lo vuelve a pedir
# cuando cambia el estado del decodificador (activar HD, sincronia, MER), no solo con las casillas.
$overlay = Get-Content -Raw -LiteralPath (Join-Path $root 'src\SDRSharp.NRSC5\SidebandOverlay.cs')
if ($overlay -notmatch '_engine\.StatusChanged \+=' -or $overlay -notmatch 'InvalidateSpectrumGraphics\(\)') {
    throw 'SidebandOverlay debe escuchar StatusChanged y pedir InvalidateSpectrumGraphics cuando cambia lo que dibuja.'
}
# Ni la grabacion de prueba (215 MB, por encima del limite de GitHub) ni lo que se compila o se
# copia en native deben llegar al repositorio; el parche y el commit 5fe1c3b bastan. Tampoco la
# muestra de nrsc5 (23 MB, no hace falta para compilar) ni la libnrsc5 de serie de referencia
# (la misma de FM-DX-Windows-Portable\runtime\nrsc5).
$gitignore = Get-Content -Raw -LiteralPath (Join-Path $root '.gitignore')
foreach ($pattern in '/tests/SidebandChecks/recordings/', '/native/build/', '/native/out/', '/native/nrsc5-pristine/', '/.superpowers/',
    '/native/reference/', '/native/nrsc5/support/sample.xz') {
    if ($gitignore -notmatch "(?m)^$([regex]::Escape($pattern))\r?$") { throw ".gitignore debe excluir $pattern, en una linea propia." }
}
# La libnrsc5.dll del paquete esta modificada: la GPLv3 pide decirlo y senalar la fuente.
foreach ($notice in 'THIRD_PARTY_NOTICES.md', 'THIRD_PARTY_NOTICES.es.md') {
    if (-not (Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root $notice)).Contains('nrsc5-sidebands.patch')) {
        throw "$notice debe decir que la libnrsc5.dll distribuida lleva native/patches/nrsc5-sidebands.patch."
    }
}
$sidebandCallers = @(Get-ChildItem -LiteralPath (Join-Path $root 'src\SDRSharp.NRSC5') -Filter '*.cs' -File |
    Where-Object { (Get-Content -Raw -LiteralPath $_.FullName) -match 'nrsc5_set_sidebands\s*\(' } |
    ForEach-Object { $_.Name } | Where-Object { $_ -notin 'Nrsc5Native.cs','Nrsc5Engine.cs' })
if ($sidebandCallers.Count -gt 0) {
    throw "nrsc5_set_sidebands solo puede usarse en Nrsc5Native.cs y Nrsc5Engine.cs, no en: $($sidebandCallers -join ', ')"
}
# El Artwork desfasado venia de mostrar la ultima imagen vista cuando faltaba la correcta.
if ($engine -match '_latestArtByProgram') {
    throw 'No debe volver el respaldo de "ultima imagen vista": muestra la portada de otra cancion.'
}

# Nominatim exige un User-Agent identificable y como mucho una peticion por segundo.
$geo = Get-Content -Raw -LiteralPath (Join-Path $root 'src\SDRSharp.NRSC5\ReverseGeocoder.cs')
foreach ($required in 'UserAgent','NominatimInterval') {
    if ($geo -notmatch [regex]::Escape($required)) {
        throw "El geocodificador debe respetar la politica de Nominatim: falta $required."
    }
}

# La regla es sobre el panel acoplado, no sobre cualquier ventana: la lista de alertas
# vive en un marco redimensionable y ahi el scroll es lo correcto.
if ($panelSource -match 'AutoScroll\s*=\s*true' -or $panelSource -match 'MinimumSize\s*=\s*new Size\(370, 700\)') {
    throw 'El panel no debe forzar scroll ni un tamaño rígido.'
}

# El underflow breve debe conservar armada la ruta HD.
if ($source -match 'else\s+if\s*\(available\s*<\s*required\)\s*\{\s*_hdAudioActive\s*=\s*false') {
    throw 'Un underflow breve no debe obligar a llenar otra vez todo el prebuffer HD.'
}
# Recentrar el espectro solo mueve el mezclador digital.
if ($source -match 'PropertyName\s+is\s+nameof\(ISharpControl\.Frequency\)\s+or\s+nameof\(ISharpControl\.CenterFrequency\)') {
    throw 'El recentrado del espectro no debe reiniciar el decodificador NRSC-5.'
}
if ($source -match 'ComputeSpectrum|SpectrumDisplay|NRSC-5 SPECTRUM') {
    throw 'El analizador FFT fue retirado para priorizar las metricas tecnicas y el Artwork.'
}
if ($source -match 'ComboBox\s+_program') {
    throw 'El selector desplegable de subcanales no debe regresar; use Previous/Next.'
}

# Los offsets del struct de eventos se derivan en Nrsc5Layout, no a mano en cada lectura.
if ($source -match 'IntPtr\.Size\s*==\s*8\s*\?\s*8\s*:\s*4') {
    throw 'Los offsets del evento nativo deben salir de Nrsc5Layout, no escribirse a mano.'
}

# El remuestreo debe filtrar antes de decimar.
if ($source -notmatch 'BuildBank' -or $source -notmatch 'KaiserBeta') {
    throw 'El remuestreador debe conservar el filtro anti-alias Kaiser.'
}

# _hdAudioActive se toca desde el hilo de audio y el de UI: siempre bajo _audioGate.
$processAudio = [regex]::Match($source, 'public unsafe void ProcessAudio[\s\S]*?\r?\n    \}').Value
if (-not $processAudio) { throw 'No se pudo aislar ProcessAudio para revisarlo.' }
if ($processAudio -match '_hdAudioActive[\s\S]*lock \(_audioGate\)') {
    throw '_hdAudioActive no debe leerse ni escribirse fuera de _audioGate.'
}
if ($processAudio -notmatch 'lock \(_audioGate\)[\s\S]*_hdAudioActive') {
    throw '_hdAudioActive debe manipularse dentro de _audioGate.'
}

# Las fuentes viven en PanelFonts; crearlas en cada control filtraba un handle GDI.
$panel = Get-Content -Raw -LiteralPath (Join-Path $root 'src\SDRSharp.NRSC5\Nrsc5Panel.cs')
if ($panel -match 'Font\s*=\s*new Font\(') {
    throw 'Las fuentes deben reutilizarse desde PanelFonts en lugar de crearse por control.'
}

if ($Distribution) {
    $nativeDlls = @(
        'libnrsc5.dll',
        'libfftw3f-3.dll',
        'libgcc_s_seh-1.dll',
        'libwinpthread-1.dll',
        'librtlsdr.dll',
        'libusb-1.0.dll'
    )
    foreach ($relative in 'SDRSharp.NRSC5.dll','README.md','LICENSE') {
        if (-not (Test-Path -LiteralPath (Join-Path $Distribution $relative))) { throw "Distribucion incompleta: $relative" }
    }
    foreach ($name in $nativeDlls) {
        $relative = Join-Path 'NRSC5Runtime' $name
        if (-not (Test-Path -LiteralPath (Join-Path $Distribution $relative))) { throw "Distribucion incompleta: $relative" }
    }
    $unexpected = Get-ChildItem -LiteralPath (Join-Path $Distribution 'NRSC5Runtime') -Filter '*.dll' -File |
        Where-Object { $_.Name -notin $nativeDlls }
    if ($unexpected) {
        throw "La distribucion contiene DLL nativas ajenas a NRSC5: $($unexpected.Name -join ', ')"
    }
    # Con la libnrsc5 de serie las casillas de bandas laterales saldrian deshabilitadas.
    $libnrsc5 = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes((Join-Path $Distribution 'NRSC5Runtime\libnrsc5.dll')))
    if (-not $libnrsc5.Contains('nrsc5_set_sidebands')) {
        throw 'La libnrsc5.dll de la distribucion no exporta nrsc5_set_sidebands: compilela con native\Build-Libnrsc5.ps1.'
    }
}

Write-Host 'Todas las pruebas del proyecto completadas correctamente.' -ForegroundColor Green
