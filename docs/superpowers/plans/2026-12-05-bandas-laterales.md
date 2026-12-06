# Desactivar banda lateral — plan de implementación

> **Para agentes:** SUB-SKILL REQUERIDA: usar superpowers:subagent-driven-development (recomendada) o
> superpowers:executing-plans para ejecutar este plan tarea por tarea. Los pasos usan casillas
> (`- [ ]`) para el seguimiento.

**Objetivo:** dos casillas que apagan la banda lateral inferior o la superior para que libnrsc5
decodifique y se sincronice solo con la otra, y las bandas en uso iluminadas en verde claro sobre el
espectro de SDR#.

**Arquitectura:** libnrsc5 gana `nrsc5_set_sidebands`. La banda apagada pone sus bits suaves a 0
(borrado) y sale de la sincronía gruesa, de la búsqueda de CFO y del seguimiento fino. El plugin
guarda la elección en una clase pura (`SidebandSelection`), la aplica en el hilo decodificador y la
pinta con `SpectrumAnalyzerBackgroundCustomPaint`.

**Tecnología:** C (GCC 16.1, MSYS2 MINGW64, CMake) para libnrsc5; C# .NET 9 / WinForms para el
plugin; consolas .NET 9 para las pruebas.

**Diseño:** `docs/superpowers/specs/2026-12-05-bandas-laterales-design.md`. Quien ejecute lee los
dos documentos.

## Restricciones globales

- Carpeta raíz: `C:\Users\Emmanuel\Documents\SDRSharp-NRSC5-Dev-4.0.0\Codigo-fuente` (rutas
  relativas a ella). Es una instantánea **sin git**: no hay commits. Antes de sobrescribir una DLL
  instalada se guarda copia.
- Fuente de libnrsc5: theori-io/nrsc5 `5fe1c3b6d15cc4924e3e1ac8e1b622be33510735`, copiada desde
  `C:\Users\Emmanuel\Documents\FM-DX-Windows-Portable\third_party\nrsc5`. **FM-DX-Windows-Portable
  no se modifica**: ni su fuente, ni su `.cache`, ni su `runtime`.
- Compilador: `C:\Users\Emmanuel\Documents\FM-DX-Windows-Portable\.cache\msys2\msys64` con
  `MSYSTEM=MINGW64`. Las opciones de CMake son las de `scripts\build-nrsc5-msys2.sh`:
  `-G "MSYS Makefiles" -D USE_STATIC=OFF -D USE_SYSTEM_LIBUSB=ON -D USE_SYSTEM_RTLSDR=ON
  -D USE_SYSTEM_LIBAO=ON -D USE_SYSTEM_FFTW=ON -D USE_SSE=ON -D CMAKE_BUILD_TYPE=Release`.
- faad2, sin red: `-D INSTALLED_FAAD_IS_PATCHED=ON`, con `FAAD2_INCLUDE_DIRS`, `FAAD2_LIBRARIES` y
  `FAAD2_LIBRARY` apuntando a
  `FM-DX-Windows-Portable\.cache\nrsc5-build\faad2-prefix\{include,lib\libfaad_hdc.a}` (solo
  lectura). Es la misma faad2 parcheada con la que se hizo la DLL distribuida.
- DLL distribuida de referencia: md5 `9221e16f40b60e7b62fe25e530345855`. Se guarda como
  `native\reference\libnrsc5-5fe1c3b.dll`.
- Frecuencias de las bandas principales: de VFO ± `129361` Hz a VFO ± `198402` Hz (356 y 546
  subportadoras × 744187,5 / 2048 Hz).
- Cambio de estación: `|f_nueva − f_anterior| > 50_000` Hz (`StationStepHz`).
- Textos de la UI en inglés: `Lower sideband`, `Upper sideband`.
- Hay que seguir pasando `tests\Test-Project.ps1`. Prohíbe, entre otras cosas, los textos
  `ComputeSpectrum`, `SpectrumDisplay` y `NRSC-5 SPECTRUM` en el código, y `new Font(` en el panel
  (se usa `PanelFonts`).
- Con las dos bandas activas, la DLL nueva produce el mismo PCM y los mismos eventos que la de
  referencia, byte a byte.

## Puntos de revisión

1. **Cambiar una casilla con la sesión cerrada o reiniciándose** (retune, "Restart decoder").
   Nunca se llama a libnrsc5 sin sesión, y la elección se aplica en cuanto la nueva sesión existe.
   Prueba: `SidebandSelection_ReappliesAfterSessionRestart` (Tarea 4).
2. **Cambio de estación con una banda apagada.** Las dos vuelven, y las casillas del panel lo
   reflejan aunque el aviso llegue desde otro hilo. Pruebas: `SidebandSelection_StationChange*`
   (Tarea 4) y verificación en vivo (Tarea 6).
3. **`libnrsc5.dll` antigua, sin la función.** Ninguna `EntryPointNotFoundException`, casillas
   deshabilitadas. Prueba: `SidebandChecks --dll native\reference\libnrsc5-5fe1c3b.dll` informa
   "unsupported" y termina con código 0 en el modo `--probe` (Tarea 2).
4. **Espectro con zoom o VFO cerca del borde**, con las bandas total o parcialmente fuera. No se
   dibuja fuera ni se lanza nada. Prueba: `SidebandOverlay_ClipsToVisibleWidth` (Tarea 5).
5. **BER con una banda apagada.** No debe saltar a ~25 % por contar los borrados como errores.
   Prueba: en el banco, BER con una banda ≤ 2 × BER con las dos, en la grabación limpia (Tarea 3).

---

### Tarea 1: Copia de libnrsc5 y compilación reproducible

**Archivos:**
- Crear: `native\nrsc5\` (copia de `third_party\nrsc5` sin `.git`)
- Crear: `native\nrsc5-pristine\` (segunda copia intacta, solo para generar el parche)
- Crear: `native\Build-Libnrsc5.ps1`
- Crear: `native\reference\libnrsc5-5fe1c3b.dll` (copia de `vendor\nrsc5\win-x64\libnrsc5.dll`)

**Interfaces:**
- Produce: `native\Build-Libnrsc5.ps1 [-Output <dir>]`. Compila `native\nrsc5` en
  `native\build` y copia `libnrsc5.dll` a `-Output` (por defecto `native\out`). Termina con
  código ≠ 0 si falla.

- [ ] **Paso 1:** copiar las dos carpetas y la DLL de referencia, y comprobar el md5 de esta.
- [ ] **Paso 2:** escribir `Build-Libnrsc5.ps1`. Ejecuta `msys64\usr\bin\bash.exe -lc` con
  `MSYSTEM=MINGW64` y `CHERE_INVOKING=1`, y lanza `cmake` (configure y build) con las opciones de
  las restricciones globales. Se compila solo el objetivo de la librería (`--target nrsc5_shared`
  o el nombre que defina `src\CMakeLists.txt`), no las herramientas.
- [ ] **Paso 3:** compilar la copia intacta.
  Ejecutar: `powershell -File native\Build-Libnrsc5.ps1`
  Esperado: `native\out\libnrsc5.dll` existe, y `objdump -p` exporta los mismos símbolos
  `nrsc5_*` que la DLL de referencia.
- [ ] **Paso 4:** pasar `tests\NativeSmoke` con la DLL nueva en lugar de la de `vendor`, copiada
  temporalmente a su `bin`.
  Esperado: todas las líneas `[OK]`.

### Tarea 2: Banco de pruebas y grabación de referencia

**Archivos:**
- Crear: `tests\SidebandChecks\SidebandChecks.csproj` (net9.0, x64, unsafe). Incluye
  `..\..\src\SDRSharp.NRSC5\{IqMixer,PolyphaseResampler,Nrsc5Native}.cs`.
- Crear: `tests\SidebandChecks\Program.cs`, `WavIq.cs`, `FmInterferer.cs`
- Crear: `tests\SidebandChecks\recordings\` (WAV de unos 30 s; fuera de cualquier paquete)

**Interfaces:**
- Produce la CLI `SidebandChecks --dll <ruta> --wav <ruta> --offset <Hz> [--lower 0|1] [--upper 0|1]
  [--interferer <+Hz|-Hz> --level <dB>] [--probe] [--pcm-hash] [--try-both-off]`.
  `--try-both-off` llama a `nrsc5_set_sidebands(st, 0, 0)` tras abrir la sesión, imprime su valor
  de retorno (`both_off=<n>`) y luego decodifica normalmente. Imprime una línea por ejecución:
  `sync=<n> lost=<n> audio_frames=<n> ber=<media> mer_l=<media> mer_u=<media> pcm_sha256=<hex>`.
- Carga la DLL con `NativeLibrary.Load(ruta)` y punteros a función, como `tests\NativeSmoke`. Una
  DLL por proceso.
- `--probe`: imprime `sidebands=supported` o `sidebands=unsupported`, según
  `NativeLibrary.TryGetExport(h, "nrsc5_set_sidebands")`, y sale con 0.
- `--lower/--upper` con DLL sin soporte: imprime `unsupported` y sale con 2.
- `WavIq.Read(string path)` → `(float[] iq, int rate)`. Acepta WAV de 2 canales PCM16 o float32,
  normalizado a ±1.
- `FmInterferer.Add(float[] iq, int rate, double offsetHz, double levelDb, int seed)`. Suma una FM
  con desviación de 75 kHz, modulada por ruido filtrado a 15 kHz (semilla fija). `levelDb` es la
  potencia relativa a la de la grabación medida en la banda de 129–198 kHz del lado afectado.

- [ ] **Paso 1:** grabar 30 s de una estación HD local con el grabador de banda base de SDR#
  (Automatización de UI, como en las pruebas en vivo anteriores; HD1 sincronizado y MER ≥ 12 dB).
  Anotar la frecuencia del VFO, la central y la frecuencia de muestreo.
- [ ] **Paso 2:** escribir el banco. Mezcla con `IqMixer`, remuestrea a 744187,5 con
  `PolyphaseResampler`, entrega a `nrsc5_pipe_samples_cf32` en bloques de 32768 muestras y cuenta
  los eventos SYNC, LOST_SYNC, AUDIO (programa 0), BER y MER. Los offsets salen de `Nrsc5Layout`.
- [ ] **Paso 3:** ejecutar con la DLL de referencia y con la de la Tarea 1, las dos bandas, con
  `--pcm-hash`.
  Esperado: `sync ≥ 1`, `audio_frames > 0`, y las dos líneas idénticas. Esta es la línea base de
  "mismo comportamiento".
- [ ] **Paso 4:** ejecutar `--probe` con la DLL de referencia.
  Esperado: `sidebands=unsupported` y código 0. Con `--upper 0`: `unsupported` y código 2. Es la
  prueba que falla hasta la Tarea 3.

### Tarea 3: `nrsc5_set_sidebands` en libnrsc5

**Archivos:**
- Modificar: `native\nrsc5\include\nrsc5.h` (declaración documentada junto a `nrsc5_set_mode`)
- Modificar: `native\nrsc5\src\libnrsc5.sym` (`_nrsc5_set_sidebands`) y `src\libnrsc5.map`
  (`nrsc5_set_sidebands;`)
- Modificar: `native\nrsc5\src\nrsc5.c` (la función)
- Modificar: `native\nrsc5\src\sync.h` (`int use_lower; int use_upper;` en `sync_t`) y
  `src\sync.c`
- Modificar: `native\nrsc5\src\decode.c` (BER)
- Crear: `native\patches\nrsc5-sidebands.patch`
  (`diff -ruN native\nrsc5-pristine native\nrsc5`)

**Interfaces:**
- Produce: `NRSC5_API int nrsc5_set_sidebands(nrsc5_t *st, int lower, int upper);`. Devuelve 0 si
  aplica, o -1 si `lower == 0 && upper == 0` (sin cambiar nada). Cualquier valor ≠ 0 cuenta como
  activo. Escribe `st->input.sync.use_lower/use_upper`.

- [ ] **Paso 1: pruebas que fallan.** El banco con la DLL de la Tarea 1 y `--upper 0` sale con
  `unsupported` (código 2).
- [ ] **Paso 2:** implementar la función y los campos. `sync_init` los pone a 1 y `sync_reset` no
  los toca.
- [ ] **Paso 3: cambios en `sync_process_fm`.**
  - Bits suaves: si el lado está apagado, se escribe 0 en lugar de
    `demod(...)` en sus PM, PX1 y PX2.
  - `decode_ref_fm` y `detect_cfo` solo suman (`good_refs`, `seen_*`, `offset_count`) las
    referencias del lado activo. Los lazos de Costas (`adjust_ref` / `reset_ref`) siguen corriendo
    en los dos lados.
  - `samperr`: la suma de `phase_diff` solo del lado activo, dividida por
    `partitions_per_band * lados_activos`.
  - Pendiente y ángulo: solo referencias del lado activo, con `n` = número de referencias usadas.
    `angle = Σy / n`. Pendiente `= (Σxy − n·x̄·ȳ) / (Σx² − n·x̄²)`. Con los dos lados, x̄ es 0 en
    exacto, así que la pendiente coincide con la `Σxy / Σx²` actual.
  - La corrección `costas_freq -= angle` se sigue aplicando a todas las referencias.
  - El cálculo y la publicación del MER de las dos bandas no cambian.
- [ ] **Paso 4: BER en `decode_process_p1`.** Si algún lado está apagado, usar una variante de
  `bit_errors` que salta los `coded[j] == 0` y divide por los bits no borrados. Con los dos lados,
  se deja la llamada actual sin tocar.
- [ ] **Paso 5:** compilar (`native\Build-Libnrsc5.ps1`) y generar el parche.
- [ ] **Paso 6: verificar con el banco, grabación limpia.**
  - Las dos bandas, `--pcm-hash`: igual byte a byte a la línea base de la Tarea 2, paso 3.
  - `--lower 0` y `--upper 0`, por separado: `sync ≥ 1`, `audio_frames` ≥ 80 % de la línea base,
    y BER ≤ 2 × BER de la línea base (punto de revisión 5).
  - `nrsc5_set_sidebands(st, 0, 0)` devuelve -1, y a continuación las dos bandas siguen activas
    (el PCM coincide con la línea base). Se comprueba con la opción `--try-both-off` del banco.
- [ ] **Paso 7: verificar con interferencia sintética.** `--interferer +200000` subiendo
  `--level` de 0 a +30 dB en pasos de 5 dB:
  - Con las dos bandas, `audio_frames` cae por debajo del 50 % de la línea base a algún nivel L.
  - A ese nivel, con `--upper 0`, `audio_frames` ≥ 80 % de la línea base.
  - Lo mismo, en espejo, con `-200000` y `--lower 0`.
  - Imprimir la tabla completa para la documentación.

### Tarea 4: Elección de banda en el motor

**Archivos:**
- Crear: `src\SDRSharp.NRSC5\SidebandSelection.cs`
- Modificar: `src\SDRSharp.NRSC5\Nrsc5Native.cs` (P/Invoke y `SupportsSidebandSelection`)
- Modificar: `src\SDRSharp.NRSC5\Nrsc5Engine.cs` (`Start`, `DecodeBlock`, `NotifyFrequencyChanged`)
- Modificar: `tests\NativeSmoke\NativeSmoke.csproj` (incluir `SidebandSelection.cs`) y
  `tests\NativeSmoke\Program.cs` (`VerifySidebandSelection`)

**Interfaces:**
- Produce `internal sealed class SidebandSelection`, segura entre hilos con `lock` interno:
  - `bool Lower { get; }`, `bool Upper { get; }`. Las dos `true` al crearse.
  - `bool TrySet(bool lower, bool upper)`: `false` sin cambiar nada si las dos vienen a `false`;
    `true` en otro caso.
  - `bool OnStationChanged(long previousHz, long newHz)`: si `previousHz != 0` y
    `|newHz − previousHz| > 50_000`, vuelve a las dos y devuelve `true` cuando algo cambió.
  - `void MarkSessionRestarted()`: marca la elección como pendiente de aplicar.
  - `bool TakePending(out bool lower, out bool upper)`: `true` una sola vez tras cada cambio o
    reinicio de sesión.
  - `event Action? Changed`: se lanza tras `TrySet` u `OnStationChanged` cuando el valor cambió.
- Produce en `Nrsc5Native`:
  - `[DllImport] internal static extern int nrsc5_set_sidebands(IntPtr state, int lower, int upper);`
  - `internal static bool SupportsSidebandSelection { get; }`, calculado una vez con
    `NativeLibrary.TryGetExport`.
- Produce en `Nrsc5Engine`: `public SidebandSelection Sidebands { get; }`.

- [ ] **Paso 1: pruebas que fallan, en `VerifySidebandSelection`:**
  ```csharp
  var s = new SidebandSelection();
  Check(s.Lower && s.Upper, "Arranca con las dos bandas");
  Check(s.TrySet(false, true) && !s.Lower && s.Upper, "Apaga la inferior");
  Check(!s.TrySet(false, false) && !s.Lower && s.Upper, "Rechaza apagar las dos");
  Check(s.TakePending(out var l, out var u) && !l && u, "Pendiente tras el cambio");
  Check(!s.TakePending(out _, out _), "Solo una vez");
  s.MarkSessionRestarted();                                   // SidebandSelection_ReappliesAfterSessionRestart
  Check(s.TakePending(out l, out u) && !l && u, "Se reaplica tras reiniciar la sesión");
  Check(!s.OnStationChanged(103_700_000, 103_740_000) && !s.Lower, "Sintonía fina: se queda");   // SidebandSelection_StationChangeFineTune
  Check(s.OnStationChanged(103_700_000, 103_900_000) && s.Lower && s.Upper, "Otra estación: vuelven las dos"); // SidebandSelection_StationChangeResets
  Check(!s.OnStationChanged(0, 103_900_000), "Primera sintonía no cuenta como cambio");
  ```
- [ ] **Paso 2:** ejecutar `dotnet run --project tests\NativeSmoke`.
  Esperado: falla al compilar, porque `SidebandSelection` no existe.
- [ ] **Paso 3:** implementar `SidebandSelection` y los añadidos de `Nrsc5Native`.
- [ ] **Paso 4: integrar en el motor.**
  - `Start()` llama a `Sidebands.MarkSessionRestarted()` tras crear la sesión.
  - En `DecodeBlock`, dentro de `lock (_sessionGate)` y con `_session != IntPtr.Zero`, antes de
    `nrsc5_pipe_samples_cf32`: si `SupportsSidebandSelection && Sidebands.TakePending(out l, out u)`,
    llamar a `nrsc5_set_sidebands(_session, l ? 1 : 0, u ? 1 : 0)` y escribir en la traza
    `SIDE lower=on|off upper=on|off`.
  - `NotifyFrequencyChanged` llama a `Sidebands.OnStationChanged(previous, frequency)` con el mismo
    `previous` que ya usa para el subcanal.
  - `ProcessIq` no toca nada de esto: lo comprueba `Test-Project.ps1`.
- [ ] **Paso 5:** ejecutar `NativeSmoke`, `tests\Test-Project.ps1` y
  `dotnet build src\SDRSharp.NRSC5\SDRSharp.NRSC5.csproj -c Release`.
  Esperado: todo `[OK]`, y la compilación sin errores ni avisos nuevos.

### Tarea 5: Casillas en el panel y verde en el espectro

**Archivos:**
- Crear: `src\SDRSharp.NRSC5\SidebandOverlay.cs` (pintado; usa SDR# y WinForms)
- Crear: `src\SDRSharp.NRSC5\SidebandOverlay.Geometry.cs` (parte pura: constantes y `ClipSpan`)
- Modificar: `src\SDRSharp.NRSC5\Nrsc5Panel.cs` (fila nueva bajo `BuildMetrics`)
- Modificar: `src\SDRSharp.NRSC5\Nrsc5Plugin.cs` (suscribir y desuscribir el pintado)
- Modificar: `tests\NativeSmoke\*` (incluir `SidebandOverlay.cs` y añadir `VerifySidebandOverlay`)
- Modificar: `tests\Test-Project.ps1` (comprobaciones de integración)

**Interfaces:**
- Consume: `Nrsc5Engine.Sidebands`, `Nrsc5Engine.Enabled`, `Nrsc5Native.SupportsSidebandSelection`.
- Produce en `SidebandOverlay`:
  - `const long InnerHz = 129_361, OuterHz = 198_402`.
  - `static (float Left, float Right)? ClipSpan(float x1, float x2, float width)`: ordena,
    recorta a `[0, width]` y devuelve `null` si queda vacío o es NaN. La parte pura que se prueba.
  - `SidebandOverlay(ISharpControl control, Nrsc5Engine engine)`, con `Attach()` y `Detach()`.
  - `void OnBackgroundPaint(object sender, CustomPaintEventArgs e)`. Solo dibuja si
    `engine.Enabled` y `sender is SpectrumAnalyzer`. Calcula x con
    `FrequencyToPoint(long)`. Banda activa: relleno `Color.FromArgb(70, 144, 238, 144)`. Banda
    apagada: gris translúcido `HatchBrush(HatchStyle.BackwardDiagonal, …)` con la palabra `OFF`
    (`PanelFonts.Small`).
- Las casillas del panel (`_lowerSideband`, `_upperSideband`, con `NewCheckBox("Lower sideband",
  true)` y `NewCheckBox("Upper sideband", true)`):
  - `CheckedChanged` llama a `TrySet`. Si devuelve `false`, la casilla se vuelve a marcar.
  - `Sidebands.Changed` actualiza las casillas con `BeginInvoke` si hace falta, e invalida el
    espectro con `control.InvalidateSpectrumGraphics()`.
  - Sin `SupportsSidebandSelection`: `Enabled = false` y la explicación
    `"This libnrsc5.dll cannot switch sidebands off; install the one shipped with this plugin."`.
- Fila nueva: absoluta de 20 px, justo tras la de métricas, con `RowCount` +1. Explicación al
  pasar el ratón:
  `"Turn off the sideband a foreign station on the adjacent channel is covering (tropo, E-skip). HD1 keeps playing from the other one; HD2/HD3 carried in the extended partitions need both. Both come back when you tune another station."`

- [ ] **Paso 1: prueba que falla, `VerifySidebandOverlay`:**
  ```csharp
  Check(SidebandOverlay.ClipSpan(10, 50, 100) == (10f, 50f), "Dentro");
  Check(SidebandOverlay.ClipSpan(50, 10, 100) == (10f, 50f), "Ordena");
  Check(SidebandOverlay.ClipSpan(-30, 40, 100) == (0f, 40f), "Recorta por la izquierda");      // SidebandOverlay_ClipsToVisibleWidth
  Check(SidebandOverlay.ClipSpan(120, 300, 100) is null, "Fuera por la derecha");
  Check(SidebandOverlay.ClipSpan(float.NaN, 40, 100) is null, "NaN");
  ```
  `NativeSmoke` no referencia WinForms ni SDR#. `ClipSpan` y las constantes van en una clase
  parcial (`SidebandOverlay.Geometry.cs`) que no los usa, y `NativeSmoke` solo incluye ese
  archivo.
- [ ] **Paso 2:** ejecutar NativeSmoke. Esperado: falla al compilar.
- [ ] **Paso 3:** implementar la geometría, el pintado, las casillas y el cableado en
  `Nrsc5Plugin.Initialize` / `Close`.
- [ ] **Paso 4:** añadir a `Test-Project.ps1`:
  - `SpectrumAnalyzerBackgroundCustomPaint` debe aparecer en el código.
  - `ProcessIq` no debe contener `nrsc5_set_sidebands`.
  - `nrsc5_set_sidebands` solo puede aparecer en `Nrsc5Native.cs` y en `Nrsc5Engine.cs`.
- [ ] **Paso 5:** ejecutar NativeSmoke, `Test-Project.ps1`, `DspChecks` y la compilación Release.
  Esperado: todo pasa.

### Tarea 6: Instalación, prueba en vivo y documentación

**Archivos:**
- Modificar: `vendor\nrsc5\win-x64\libnrsc5.dll` (la nueva)
- Instalar en `..\SDRSharp-x64\NRSC5Runtime\libnrsc5.dll` y
  `..\SDRSharp-x64\Plugins\SDRSharp-NRSC5-Plugin\SDRSharp.NRSC5.dll` (+ `.pdb`), con copias de
  seguridad `*.antes-bandas`
- Modificar: `CHANGELOG.es.md`, `CHANGELOG.md` (sección "Sin publicar" / "Unreleased"),
  `README.md` y `docs\INSTALACION.md` / `docs\INSTALLATION.md` (una sección breve sobre la función)
- Modificar: el diseño, con "Estado: implementado" y la tabla de la Tarea 3, paso 7

- [ ] **Paso 1:** cerrar SDR#, copiar las copias de seguridad, instalar.
- [ ] **Paso 2: en vivo,** con Automatización de UI y la traza:
  - HD1 sincroniza con las dos bandas.
  - Al desmarcar "Upper sideband" aparece `SIDE lower=on upper=off` en la traza, HD1 sigue
    sincronizado y el MER superior se sigue mostrando.
  - El espectro muestra verde a la izquierda y gris con `OFF` a la derecha. Se comprueba con una
    captura de la ventana.
  - Desmarcar también la inferior: se rechaza.
  - Cambiar a otra estación (> 50 kHz): las dos casillas vuelven a marcarse.
- [ ] **Paso 3:** escribir la documentación con los números medidos.
