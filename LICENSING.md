# Licensing

DayLink is open source, and its parts carry different licenses. This file is the map.

## DayLink's own code — GNU AGPL-3.0

The DayLink application code written by Brock Brown — the Mac app (Swift), the Windows app (C#), the installer scripts, and the artwork — is licensed under the **GNU Affero General Public License 3.0** (see LICENSE-AGPL.md). It is free to use, study, modify, and share, including commercially, as long as derivatives stay open under the same license. Components created later may carry a different license, stated in the component itself; everything published up to December 10, 2026 is AGPL-3.0 unless a file says otherwise.

Before December 10, 2026 this code was published under the PolyForm Noncommercial License 1.0.0, and copies obtained under those terms keep them.

## Upstream parts keep their own licenses

DayLink is built on other people's work, which this repository does not relicense:

- **suhocki's dji-goggles3-pc-display** (the capture helpers sckenc and the base of sckwin, and the eyepiece.py lineage) — MIT License, copyright suhocki. See LICENSE-MIT.
- **sckwin** is also published as its own project (https://github.com/dayonejourneys/sckwin), where it is dual licensed: suhocki's original code under MIT, Brock Brown's modifications under the GNU AGPL-3.0. The copy under Mac/StreamCore carries those same terms.
- **toolya** and the **natartos** payload (grom-labs) — GNU AGPL-3.0. DayLink's build fetches the pinned StreamCore components at build time (see Mac/StreamCore/fetch-streamcore.sh and STREAMCORE-MANIFEST.json); they are not Brock Brown's code and are not covered by the license above. toolya — https://toolya.dev
- **The Eyepiece bridge** (zuim) — the bridge DayLink runs on the goggles, fetched with the StreamCore components under its author's terms.
- **ffmpeg, adb, and Python** are fetched or bundled at build time under their own terms (see Mac/THIRD-PARTY-NOTICES.txt and Mac/SOURCE-AVAILABILITY.md) and are not included in this repository.

If a file carries its own license header or notice, that notice governs the file.
