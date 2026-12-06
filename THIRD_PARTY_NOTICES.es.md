# Componentes de terceros

*[English version](THIRD_PARTY_NOTICES.md)*

- **nrsc5** — Copyright de sus colaboradores; licencia GNU GPL v3 o posterior. El receptor y la API provienen de https://github.com/theori-io/nrsc5.
  La `libnrsc5.dll` de `NRSC5Runtime` está **modificada** (2026-12-05): commit `5fe1c3b` más
  `native/patches/nrsc5-sidebands.patch`, que añade `nrsc5_set_sidebands` para poder apagar una
  banda lateral. El parche y la fuente modificada están en el repositorio de este proyecto, en `native/`.
- **SDR# Plugin SDK** — Airspy. Se usa únicamente como referencia y para compilar el plugin. SDR#, sus binarios y sus ensamblados de referencia no se redistribuyen con el código fuente.
- Las DLL auxiliares copiadas por `Get-Dependencies.ps1` conservan sus licencias originales dentro del runtime de origen.

Este proyecto no está afiliado, respaldado ni publicado por iBiquity/Xperi ni por Airspy.
