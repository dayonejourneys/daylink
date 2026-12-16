<p align="center">
  <img src="https://getdaylink.com/assets/DayOneJourneysLogo.png" width="120" alt="The DayOneJourneys logo: a camel, pyramids, and the sun">
</p>

<h1 align="center">DayLink</h1>

<p align="center"><em>A DayOneJourneys project</em></p>

<h3 align="center">Weather grounds the flight. It does not have to ground you.</h3>

<p align="center">
  <img src="https://img.shields.io/badge/Version-0.9%20Preview-E8A33D?style=flat-square" alt="Version 0.9 Preview">
  <img src="https://img.shields.io/badge/Mac-Apple%20Silicon-00345C?style=flat-square" alt="Mac: Apple Silicon">
  <img src="https://img.shields.io/badge/Windows-10%20%26%2011-00345C?style=flat-square" alt="Windows: 10 and 11">
  <img src="https://img.shields.io/badge/License-AGPLv3-blue.svg" alt="License: AGPLv3">
</p>

<p align="center">
  DayLink streams your computer screen, or a single app window like your flight simulator, to DJI Goggles 3 over a USB cable. Your screen at 1080p and a steady 60 fps, with the stream staying on the cable the whole way. Plug in. Power on. Hit Connect.
</p>

<p align="center">
  <a href="https://beta.getdaylink.com"><img src="readme-assets/btn-download-mac.png" width="280" alt="Download for Mac"></a> <a href="https://beta.getdaylink.com"><img src="readme-assets/btn-download-windows.png" width="280" alt="Download for Windows"></a>
  <a href="#installing-on-a-mac"><img src="readme-assets/btn-how.png" width="280" alt="How it installs"></a>
</p>

<p align="center"><sub>The Mac and Windows builds are both public downloads. The source is in this repository.</sub></p>

<p align="center">
  <img src="https://getdaylink.com/assets/help-main.jpg" width="680" alt="The DayLink window on a Mac: what to send, Connect, the live numbers, and the session log">
  <br><sub>DayLink for Mac: the main window on macOS, with what to send, Connect, the live numbers, and the session log.</sub>
</p>

<p align="center">
  <img src="readme-assets/app-windows.jpg" width="680" alt="The DayLink window on Windows: what to send, Connect, the live numbers, and the session log">
  <br><sub>DayLink for Windows: the same window in its new Fluent design.</sub>
</p>

## Why it exists

Weather grounds real flights. Wind, rain, early dark and cold take days off the calendar, and skills fade while the goggles sit in a case. The goal from the start: keep us flying, in the same DJI Goggles 3 we fly with outside, on the days the weather says no.

Those goggles are important, expensive equipment, and this app treats them that way. DayLink checks the firmware first and sets up on the goggles without ever writing to their system partition, and a plain reboot returns the goggles to stock.

<p align="center">
  <img src="https://getdaylink.com/assets/video-poster.jpg" width="680" alt="Through the goggles: the simulator filling the view"><br>
  <sub>Your computer screen, right inside your goggles. The desk falls away, the simulator fills your view, and a grounded day opens into flight.</sub>
</p>

**Keep flying when the weather says no.**

## An open source project, out in the open

DayLink is an open source project, and this repository is its home. The executables are here for anyone to download, and the full source code is here too, so you can read exactly what the app does, build it yourself, or take it somewhere new.

It stands on well known open source work, with full credit to suhocki for [dji-goggles3-pc-display](https://github.com/suhocki/dji-goggles3-pc-display). The Windows capture piece, sckwin, is open source as well, at [github.com/brockbrownorg/sckwin](https://github.com/brockbrownorg/sckwin). Everyone behind the pieces is named in the [credits](#credits) at the bottom.

## What you get

|  |  |
| --- | --- |
| **Send exactly what you want.** The whole screen, or one app window. Pick the simulator and nothing else on your desk goes to the goggles, and you can switch what you send mid-session without disconnecting. | **One window, plain words.** Connect and Stop, a frame rate picker, five live numbers, and a session log that says what happened in words a person would use. |
| **Setup that does itself.** The first connect sets everything up, about a minute. Later connects take seconds. | **Installs like an app.** On the Mac, a standard installer package that puts DayLink in Applications and a shortcut on the Desktop. On Windows, a setup program that installs in your own user folder, with shortcuts on the Desktop and in the Start Menu. No tools to gather, nothing to build. |
| **Your goggles stay your goggles.** Firmware checked first, nothing written to the goggles' system partition, and DayLink's files can be removed from the goggles completely. | **Help from a person.** The help pages walk the whole thing, and support goes to the person who built it. |

## Downloads

The current build is **DayLink 0.9 Preview**.

| Mac | Windows |
| --- | --- |
| **PREVIEW BUILD** | **PREVIEW BUILD** |
| Apple Silicon (M1 or newer), macOS 14 or later. Signed and notarized by Apple. | Windows 10 or 11. |
| [DayLink-0.9-Mac.pkg](https://beta.getdaylink.com) | [DayLink-0.9-Windows.zip](https://beta.getdaylink.com) |

The same Mac download, with the steps written out, is on the [download page](https://getdaylink.com/buy/).

## Requirements

- DJI Goggles 3 on firmware **01.00.1600** (DayLink checks the firmware at Connect and will not start on an untested version)
- Mac: Apple Silicon (M1 or later), macOS 14 Sonoma or later
- Windows: Windows 10 or 11, 64-bit Intel or ARM
- A USB data cable for the goggles
- An FPV simulator installed. Uncrashed is the tested lead.

## Installing on a Mac

Download the package above and open it. The installer puts DayLink in your Applications folder and a shortcut on your Desktop. Open DayLink, plug the goggles in, power them on, and tap Connect. The first connect runs the one-time setup, about a minute; after that, connects take seconds.

## Installing on Windows

Download the zip above and open it. Inside are a README with instructions and the installer, DayLink-0.9-Windows.exe. Run the installer. If SmartScreen appears, choose More info, then Run anyway. It installs in your own user folder, no admin password needed. Open DayLink, plug the goggles in, power them on, and tap Connect. The first time, DayLink asks to set up the goggles connection: choose Set it up, then Yes on the Windows prompt.

## Building

- **Mac:** open the `Mac` folder and run `build-and-open.command`. It assembles the app, fetching the pinned StreamCore components on the way (see `Mac/StreamCore/fetch-streamcore.sh`).
- **Windows:** open the `Windows` folder and run `build.bat`.

## Help

The [help pages](https://getdaylink.com/help/) cover installing, connecting, and the fixes for the common snags, and the [support page](https://getdaylink.com/support/) reaches a person.

## License

Open source. DayLink's own code is under the GNU Affero General Public License 3.0 — free to use, study, modify, and share, including commercially, as long as derivatives stay open under the same license. The upstream parts DayLink builds on keep their own licenses. See LICENSING.md for the full map.

## Credits

DayLink stands on open source work by people who shared what they built. Thank you, all of you.

- **@suhocki** — [dji-goggles3-pc-display](https://github.com/suhocki/dji-goggles3-pc-display): the Mac sender that StreamCore grew from. Screen capture, hardware encoding, and the working path into the goggles all started here, and because he shared it openly under the MIT license, DayLink could grow from it. This project exists because he built that first and gave it away. Thank you, sincerely.
- **@grom-labs** — [toolya](https://github.com/grom-labs/toolya) and [natartos](https://github.com/grom-labs/natartos): toolya opens the door to the Goggles 3 (ADB access, temporary until a reboot), and natartos is the mod framework that runs on the goggles.
- **@zuim** — the Eyepiece bridge in natartos, and [eyepiece-pc](https://github.com/zuim/eyepiece-pc): the bridge on the goggles that takes the stream in, decodes it, and puts it on the display.
- **Google** — [adb](https://developer.android.com/tools/adb), the Android Debug Bridge: the link between the computer and the goggles that all of this talks over.
- **The FFmpeg project** — [FFmpeg](https://ffmpeg.org): the video encoding workhorse bundled with DayLink.

---

<p align="center">DayLink is a <a href="https://www.youtube.com/@DayOneJourneys">DayOneJourneys</a> project. Product site: <a href="https://getdaylink.com">getdaylink.com</a></p>
 
