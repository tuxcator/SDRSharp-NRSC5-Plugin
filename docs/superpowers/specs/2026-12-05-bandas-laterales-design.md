# Desactivar la banda lateral inferior o superior — diseño

Fecha: 2026-12-05. Estado: aprobado por el usuario el 2026-12-05 e implementado el mismo día;
plan en `docs/superpowers/plans/2026-12-05-bandas-laterales.md`. Lo que cambió respecto a este
diseño y las medidas están en [Resultado](#resultado-implementado-el-2026-12-05), al final.

## Para qué

Con tropo o E-skip entra a veces una estación foránea en el canal adyacente (±200 kHz) y cae
encima de una de las dos bandas laterales digitales de la estación local. Hoy esa banda
contaminada arrastra a la buena y se pierde el HD de una estación que llega bien. Se quiere poder
apagar a mano la banda lateral afectada (inferior o superior) para que el decodificador viva solo
de la otra, y ver en el espectro de SDR# qué bandas están en uso.

## Objetivos

- Dos casillas en el panel, una por banda lateral, marcadas por defecto.
- Las bandas laterales en uso se iluminan en verde claro sobre el espectro de SDR#.
- Con una banda apagada, libnrsc5 no la usa ni para decodificar ni para mantener la sincronía, y
  HD1 sigue sonando con la otra.
- **Opción a (elegida por el usuario):** la elección vale para la estación sintonizada. Al cambiar
  de estación vuelven las dos bandas y no se guarda nada entre sesiones.
- Con las dos bandas activas, el comportamiento es idéntico al actual, bit a bit.

## No objetivos

- Modo automático que detecte la banda mala y la apague solo.
- Filtrar la banda apagada en la adquisición inicial (`acquire.c`). Solo se revisa si la prueba en
  vivo muestra que cuesta engancharse con interferencia. *(Se cumplió esa condición en el banco y
  se hizo: ver Resultado.)*
- Modo AM (HD en onda media).
- Iluminar las particiones extendidas: se ilumina la zona principal, de 129,4 a 198,4 kHz.
- Actualizar los paquetes `Plugin\` y `dist\` o subir `DevelopmentVersion`.

## Anti-objetivos (fallaría aunque funcione)

- Que se puedan apagar las dos bandas.
- Que una banda quede apagada sin que se note. Por eso el verde es visible y todo se reinicia al
  cambiar de estación.
- Que el plugin deje de cargar con la `libnrsc5.dll` anterior. Sin la función nueva, las casillas
  aparecen deshabilitadas, con una explicación al pasar el ratón.
- Que el BER del panel se dispare de forma engañosa al apagar una banda.

## Restricciones

- La `libnrsc5.dll` distribuida es exactamente la compilación de theori-io/nrsc5, commit
  `5fe1c3b6`, sin parches en C (md5 `9221e16f40b60e7b62fe25e530345855`, igual en `NRSC5Runtime`,
  `vendor` y FM-DX-Windows-Portable).
- Se compila con el MSYS2 autocontenido (GCC 16.1) de
  `FM-DX-Windows-Portable\.cache\msys2\msys64`, con las mismas opciones de CMake que
  `scripts\build-nrsc5-msys2.sh`. faad2 se toma de la copia ya descargada en
  `.cache\nrsc5-build\faad2-prefix`, sin red.
- FM-DX-Windows-Portable es otro proyecto: no se modifica. La fuente modificada vive en este.
- libnrsc5 no es segura entre hilos. Todo cambio se aplica desde el hilo `NRSC-5 decoder`, entre
  dos llamadas a `nrsc5_pipe_samples_cf32`.
- El canal P3 (HD2/HD3 en particiones extendidas, modos MP2, MP3 y MP11) va a tasa 1/2 y necesita
  las dos bandas: con una sola se pierde. P1 (HD1 y lo que viaje con él) va a tasa 2/5, se decodifica
  a 4/5 con una sola banda, y PIDS (nombre de la estación) también se mantiene.
- SDR# ofrece `ISharpControl.SpectrumAnalyzerBackgroundCustomPaint` para pintar detrás de la traza
  del espectro.

## Enfoques considerados

| Enfoque | Qué hace | Por qué sí o no |
|---|---|---|
| **A. libnrsc5 + plugin (elegido)** | libnrsc5 borra los bits de la banda apagada y la saca del seguimiento de tiempo y frecuencia. El plugin pone las casillas y el verde. | Es el único que quita el daño de verdad. Obliga a recompilar `libnrsc5.dll`. |
| B. Filtrar en el plugin | Elimina la banda del IQ antes de libnrsc5. | Descartado al diseñar: se suponía que libnrsc5 seguiría siguiendo las portadoras de referencia de ese lado, ya vacías, y que el tiempo y la frecuencia se degradarían igual que con la interferencia. **Las medidas no lo confirman** (ver Resultado): B, que es lo que hace SDRust, recibe igual que A. A se mantiene por BER, MER y CPU. |
| C. Solo borrar bits en libnrsc5 | Pone a cero los bits de la banda apagada. | Descartado: arregla la mitad, porque el lado contaminado seguiría arrastrando la sincronía. |

Contexto que motivó A: libnrsc5 ya pondera cada banda por su MER (multiplicador de 1 a 127). Pero
`sync_process_fm` promedia las referencias de los dos lados para el error de muestreo (`samperr`),
la pendiente de frecuencia y el ángulo común, así que una banda con interferencia los corrompe
para las dos.

## Diseño

### libnrsc5 (C)

- **Función nueva:** `int nrsc5_set_sidebands(nrsc5_t *st, int lower, int upper)`. Devuelve 0, o -1
  si las dos vienen a 0 (en ese caso no cambia nada). Se exporta (`libnrsc5.sym` / `.map`) y se
  declara en `include/nrsc5.h`.
- **Estado:** `use_lower` y `use_upper` en `sync_t`, a 1 en `sync_init`. `sync_reset` no los toca,
  así que duran toda la sesión.
- **Cambios en `sync_process_fm`:**
  - Los bits suaves de la banda apagada se escriben como 0 (borrado), tanto en las particiones
    principales (PM) como en las extendidas (PX1/PX2) de ese lado. El Viterbi ya trata el 0 como
    "no sé".
  - Sincronía gruesa (`decode_ref_fm`) y búsqueda de CFO (`detect_cfo`): solo cuentan las
    referencias del lado activo. Los umbrales actuales (4 y 3) se alcanzan con las 11 referencias
    de un lado.
  - Seguimiento fino: `samperr`, la pendiente de frecuencia y el ángulo común se calculan solo con
    el lado activo. La pendiente pasa a una regresión con término independiente, que da el mismo
    número que la actual cuando están los dos lados (Σx = 0, exacto en coma flotante).
  - Los lazos de Costas de los dos lados siguen corriendo, y el MER de las dos bandas se sigue
    calculando y publicando. Así se ve cuándo se va la foránea.
- **BER (`decode.c`):** con una banda apagada, los errores se cuentan solo sobre los bits no
  borrados y se dividen por cuántos son. Con las dos activas se mantiene la fórmula actual.
- **Fuente y compilación:** copia de `third_party\nrsc5` (5fe1c3b) en `Codigo-fuente\native\nrsc5`,
  con el cambio también guardado como `native\patches\nrsc5-sidebands.patch`. Un script
  `native\Build-Libnrsc5.ps1` compila con el MSYS2 de FM-DX y deja la DLL en
  `vendor\nrsc5\win-x64`. Se guarda copia de la DLL anterior.

### Plugin (C#)

- **`Nrsc5Native`:** declaración de `nrsc5_set_sidebands`, más `SupportsSidebandSelection`
  comprobado con `NativeLibrary.TryGetExport`.
- **`Nrsc5Engine`:**
  - `LowerSidebandEnabled` y `UpperSidebandEnabled`, de lectura y escritura desde la UI.
  - El hilo decodificador aplica el valor cuando cambia, y tras cada (re)inicio de la sesión
    nativa.
  - En `NotifyFrequencyChanged`, un cambio de estación (más de `StationStepHz`, 50 kHz, la misma
    regla que devuelve el subcanal a HD1) vuelve a poner las dos bandas y avisa al panel con un
    evento. La sintonía fina no las toca.
  - Una línea en la traza: `SIDE lower=on upper=off`.
- **`Nrsc5Panel`:**
  - Una fila bajo las métricas, junto a "MER L / U": `☑ Lower sideband   ☑ Upper sideband`, en
    inglés como el resto del panel, con explicación al pasar el ratón.
  - Desmarcar la única que queda se rechaza: la casilla vuelve a marcarse.
  - Si la DLL no tiene la función, las dos casillas se deshabilitan y lo dicen al pasar el ratón.
- **Iluminado en el espectro:**
  - Con "Enable HD decoding" activo, se pinta detrás de la traza un rectángulo verde claro
    translúcido de VFO ± 129,4 a 198,4 kHz por cada banda en uso.
  - Una banda apagada se muestra en gris translúcido rayado con "OFF".
  - Se redibuja con `InvalidateSpectrumGraphics` al cambiar las casillas. La cascada no se toca.

### Pruebas

1. **Grabación de referencia:** unos 30 s de IQ de una estación HD local con el grabador de banda
   base de SDR# (WAV).
2. **Banco de pruebas (`tests\SidebandChecks`):** pasa la grabación por el mezclador y el
   remuestreador del plugin y la entrega a libnrsc5:
   - Dos bandas activas, DLL nueva frente a la anterior: mismos eventos y PCM byte a byte.
   - Solo la inferior y solo la superior: HD1 se sincroniza y da audio.
   - Interferencia sintética: una FM fuerte a +200 kHz (y otra a −200 kHz) sumada a la grabación.
     Se compara el audio recibido (paquetes buenos, pérdidas, BER) con las dos bandas frente a la
     banda afectada apagada. Se espera mejora clara.
   - `nrsc5_set_sidebands(st, 0, 0)` devuelve -1 y no cambia nada.
3. **Comprobaciones actuales:** `Test-Project.ps1` y `DspChecks` siguen pasando.
4. **En vivo:** en SDR#, alternar las casillas, ver el verde, comprobar que se mantiene HD1 y que
   todo vuelve a las dos bandas al cambiar de estación.

## Decisiones tomadas por mí (para revisar)

- La UI va en inglés, como el resto del panel.
- Las casillas van bajo las métricas de señal, cerca de "MER L / U".
- El verde va solo en el espectro, no en la cascada. Una banda apagada se ve en gris rayado con
  "OFF".
- El MER de la banda apagada se sigue mostrando.
- En v1 no se filtra la banda apagada en la adquisición inicial.
- La fuente modificada de libnrsc5 vive en `Codigo-fuente\native`, con el cambio también como
  parche.

## Lo que queda a quien lo construya

Tonos exactos y transparencia del verde y el gris; textos de ayuda; nombres de carpetas de
compilación; la forma de reutilizar faad2 sin red; la estructura interna del banco de pruebas y la
intensidad de la interferencia sintética.

## Resultado (implementado el 2026-12-05)

Las decisiones de la ejecución, con su motivo y su coste si fueran un error, están en el registro
`.superpowers/sdd/2026-12-05-bandas-laterales/progress.md`. Lo que cambió respecto al diseño:

- **Inversión espectral.** En la FM de NRSC-5 la banda «inferior» de libnrsc5 es la que está
  **por encima** de la portadora. La API C conserva los términos de libnrsc5. El plugin trabaja en
  términos de RF (inferior = a la izquierda en el espectro de SDR#) y traduce con
  `SidebandSelection.ToNative` y `MerToRf`, fijadas por pruebas. La tarjeta «MER L / U» también
  pasó a términos de RF.
- **Adquisición inicial.** Sin filtrarla, una FM a −200 kHz capturaba la correlación del prefijo
  cíclico de `acquire.c` antes de que `sync.c` viera un símbolo (a 25 dB, 0,3 % de tramas con la banda
  apagada). Con una sola banda activa, `acquire.c` usa la versión analítica, de un solo lado, del
  mismo filtro de 31 coeficientes y el mismo retardo: −72 dB en el otro lado a 164 kHz. Con las dos
  bandas sigue el filtro original, así que ese camino es idéntico bit a bit.
- **Motor.** En vez de `LowerSidebandEnabled`/`UpperSidebandEnabled`, una clase
  `SidebandSelection` (`TrySet`, `OnStationChanged`, evento `Changed`). El motor conoce la
  frecuencia de arranque (`SetInitialFrequency`); sin eso, el primer cambio de emisora no
  devolvía las bandas.
- **Panel.** La tarjeta MER muestra el MER de la banda apagada entre paréntesis
  («18.0 / (17.1) dB»), como pide este diseño. Con el enfoque A libnrsc5 la sigue midiendo:
  17–18 dB en limpio, −13 dB con la extranjera encima. El SNR del panel sale solo de la banda en
  uso. Como una casilla deshabilitada no enseña su tooltip, la explicación va también en la fila.
  *(Una primera versión mostraba «off», porque se creía que ese número no significaba nada; la
  revisión final lo corrigió con los registros del banco.)*
- **Cambio de estación.** Los 50 kHz se miden desde la frecuencia donde se apagó la banda, no
  desde el aviso anterior. Así también cuenta llegar a otra emisora en pasos de 10 kHz.
- **Espectro.** Cada zona lleva un rótulo con su MER («HD lower · 18.1 dB», «HD upper · OFF · 17.1 dB»),
  como los chips de SDRust, en dos líneas si no cabe en una. Las zonas se recortan a la cuadrícula
  (`Waterfall.AxisMargin`), para no tapar los ejes ni el RDS. Se pintan también con el panel
  cerrado.
  SDR# guarda el fondo del espectro y solo lo vuelve a pedir cuando cambia su propio estado, así
  que el overlay escucha el estado del decodificador y pide repintar cuando cambia lo que dibuja
  (activar HD, sincronía, MER redondeado). Sin eso, las zonas no aparecían hasta tocar una casilla
  y el rótulo de MER se congelaba (lo descubrió la prueba en vivo tras la revisión).
- **Compilación.** `native\Build-Libnrsc5.ps1` deja la DLL en `native\out`.
  `scripts\Get-Dependencies.ps1` la copia encima de la de serie. `Test-Project.ps1 -Distribution`
  rechaza un paquete cuya libnrsc5 no exporte `nrsc5_set_sidebands`.

### Medidas

Grabación de XHTKR 103,7 MHz (Airspy HF+, 1475 kS/s, 38 s, 770 tramas). La FM es sintética, y su
nivel es la potencia sobre la de la banda lateral de ese lado. Porcentaje de tramas HD1 (BER):

| Interferente | 0 dB | 5 dB | 10 dB | 15 dB | 20 dB | 25 dB | 30 dB |
|---|---|---|---|---|---|---|---|
| +200 kHz, dos bandas | 100 | 100 | 100 | 87,5 | 16,9 | 0 | 0 |
| +200 kHz, superior RF apagada | 100 (0) | 100 (0) | 100 (0) | 100 (0) | 100 (0) | 100 (0) | 100 (0) |
| −200 kHz, dos bandas | 100 | 100 | 91,7 | 79,2 | 87,5 | 0 | 4,4 |
| −200 kHz, inferior RF apagada | 100 (0) | 100 (0) | 100 (0) | 100 (0) | 100 (0) | 100 (0) | 100 (0) |

- **Sin interferencia.** Cada banda sola da 770/770 tramas de HD1, HD2 y HD3, con BER 0. El MER RF
  es 18,1 abajo y 17,1 arriba. Con las dos bandas, el PCM es idéntico al de la DLL de serie.
- **Con interferencia de 15 a 40 dB, a ±200 kHz.** La banda limpia sola da 770/770 en los tres
  programas.
- **Umbral con ruido blanco por banda.** La superior RF sola da 770 tramas a 9 dB, 706 a 8,5 y 8 dB, y 0
  a 7,5 dB. La inferior RF sola da 770 hasta 7,5 dB. Con las dos, 770 hasta 5 dB.
- **En vivo (Airspy HF+, XHTKR).** HD1 sincroniza en unos 2 s, con MER RF de 18,1–18,3 abajo y
  16,9–17,2 arriba; SDRust da 18,1 y 16,7. Al apagar la superior sigue sincronizado, con BER 0.
  Al cambiar de emisora vuelven las dos bandas.

### Enfoque B, medido

B quita la banda del IQ antes de una libnrsc5 sin cambios. Es lo que hace SDRust: un paso banda
complejo de 99 a 203 kHz con 191 coeficientes. Se añadió al banco como `--iq-keep`.

| Aspecto | B frente a A |
|---|---|
| Recepción con interferencia | La misma: 770/770 de 15 a 40 dB |
| Recepción con ruido | Los mismos umbrales, trama por trama |
| BER que informa libnrsc5 | ~25 %, porque cuenta la banda vacía como errores |
| MER de la banda que queda | De 0,2 a 1 dB más bajo |
| CPU | Un FIR complejo de 191 coeficientes a 744 kS/s |

El argumento del diseño contra B no se sostiene. A se mantiene porque ya está hecho y probado,
muestra BER y MER correctos y no gasta CPU. Pasar a B solo cambiaría cómo aplica el motor la
selección. Las casillas, el verde y `SidebandSelection` servirían igual.
