# Third party components

*[Versión en español](THIRD_PARTY_NOTICES.es.md)*

- **nrsc5** — Copyright of its contributors; licensed under the GNU GPL v3 or later. The receiver and the API come from https://github.com/theori-io/nrsc5.
  The `libnrsc5.dll` in `NRSC5Runtime` is **modified** (2026-12-05): commit `5fe1c3b` plus
  `native/patches/nrsc5-sidebands.patch`, which adds `nrsc5_set_sidebands` so a sideband can be
  switched off. The patch and the modified source are in this project's repository, under `native/`.
- **SDR# Plugin SDK** — Airspy. Used only as a reference and to build the plugin. SDR#, its binaries and its reference assemblies are not redistributed with the source code.
- The helper DLLs copied by `Get-Dependencies.ps1` keep the original licences of the runtime they come from.

This project is not affiliated with, endorsed by, or published by iBiquity/Xperi or Airspy.
