# Licensing

DayLink is source-available, and its parts carry different licenses. This file is the map.

## DayLink's own code — PolyForm Noncommercial 1.0.0

The DayLink application code written by Brock Brown — the Mac app (Swift), the Windows app (C#), the installer scripts, and the artwork — is licensed under the **PolyForm Noncommercial License 1.0.0** (see LICENSE-POLYFORM.md). It is free for any noncommercial use. Commercial use requires Brock Brown's permission first.

## Upstream parts keep their own licenses

DayLink is built on other people's work, which this repository does not relicense:

- **suhocki's dji-goggles3-pc-display** (the capture helpers sckenc and the base of sckwin, and the eyepiece.py lineage) — MIT License, copyright suhocki. See LICENSE-MIT.
- **sckwin** is also published as its own project (https://github.com/brockbrownorg/sckwin), where it is dual licensed: suhocki's original code under MIT, Brock Brown's modifications under PolyForm Noncommercial 1.0.0. The copy under Mac/StreamCore carries those same terms.
- **toolya** and the **natartos** payload (grom-labs) — GNU AGPL-3.0. DayLink's build fetches the pinned StreamCore components at build time (see Mac/StreamCore/fetch-streamcore.sh and STREAMCORE-MANIFEST.json); they are not Brock Brown's code and are not covered by the PolyForm license. toolya — https://toolya.dev
- **The Eyepiece bridge** (zuim) — the bridge DayLink runs on the goggles, fetched with the StreamCore components under its author's terms.
- **ffmpeg, adb, and Python** are fetched or bundled at build time under their own terms (see Mac/THIRD-PARTY-NOTICES.txt and Mac/SOURCE-AVAILABILITY.md) and are not included in this repository.

If a file carries its own license header or notice, that notice governs the file.
