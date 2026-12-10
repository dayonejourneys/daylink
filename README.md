# DayLink

*A DayOneJourneys project*

**Weather grounds the flight. It does not have to ground you.**

DayLink streams your computer screen, or a single app window like your flight simulator, to DJI Goggles 3 over a USB cable. Your screen at 1080p and a steady 60 fps, with the stream staying on the cable the whole way. Plug in. Power on. Hit Connect.

## An open source project, out in the open

DayLink is an open source project, and this repository is its home. The executables are here for anyone to download, and the full source code is here too, so you can read exactly what the app does, build it yourself, or take it somewhere new.

It stands on well known open source work, with full credit to suhocki for [dji-goggles3-pc-display](https://github.com/suhocki/dji-goggles3-pc-display). The Windows capture piece, sckwin, is open source as well, at [github.com/brockbrownorg/sckwin](https://github.com/brockbrownorg/sckwin).

## Why it exists

Weather grounds real flights. Wind, rain, early dark and cold take days off the calendar, and skills fade while the goggles sit in a case. The goal from the start: keep us flying, in the same DJI Goggles 3 we fly with outside, on the days the weather says no.

Those goggles are important, expensive equipment, and this app treats them that way. DayLink checks the firmware first and sets up on the goggles without ever writing to their system partition, and a plain reboot returns the goggles to stock.

Keep flying when the weather says no.

## Downloads

The current build is **DayLink 0.9 Preview**.

- **Mac:** [DayLink-0.9-Mac.pkg](https://github.com/brockbrownorg/daylink/releases/download/v0.9/DayLink-0.9-Mac.pkg), signed and notarized by Apple. The same download, with the steps written out, is on the [download page](https://getdaylink.com/buy/).
- **Windows:** in development. The Windows build is getting more testing before it joins the downloads. The Windows source is in this repository in the meantime.

## What you get

- **Send exactly what you want.** The whole screen, or one app window. Pick the simulator and nothing else on your desk goes to the goggles, and you can switch what you send mid-session without disconnecting.
- **One window, plain words.** Connect and Stop, a frame rate picker, five live numbers, and a session log that says what happened in words a person would use.
- **Setup that does itself.** The first connect sets everything up, about a minute. Later connects take seconds.
- **Installs like an app.** On the Mac, a standard installer package that puts DayLink in Applications and a shortcut on the Desktop. No tools to gather, nothing to build.
- **Your goggles stay your goggles.** Firmware checked first, nothing written to the goggles' system partition, and DayLink's files can be removed from the goggles completely.
- **Help from a person.** The help pages walk the whole thing, and support goes to the person who built it.

## Requirements

- DJI Goggles 3 on firmware **01.00.1600** (DayLink checks the firmware at Connect and will not start on an untested version)
- Mac: Apple Silicon (M1 or later), macOS 14 Sonoma or later
- Windows: Windows 10 or 11, 64-bit Intel or ARM
- A USB data cable for the goggles
- An FPV simulator installed. Uncrashed is the tested lead.

## Installing on a Mac

Download the package above and open it. The installer puts DayLink in your Applications folder and a shortcut on your Desktop. Open DayLink, plug the goggles in, power them on, and tap Connect. The first connect runs the one-time setup, about a minute; after that, connects take seconds.

## Building

- **Mac:** open the `Mac` folder and run `build-and-open.command`. It assembles the app, fetching the pinned StreamCore components on the way (see `Mac/StreamCore/fetch-streamcore.sh`).
- **Windows:** open the `Windows` folder and run `build.bat`.

## Help

The [help pages](https://getdaylink.com/help/) cover installing, connecting, and the fixes for the common snags, and the [support page](https://getdaylink.com/support/) reaches a person.

## License

Source-available. DayLink's own code is under the PolyForm Noncommercial License 1.0.0 — free for any noncommercial use; commercial use requires permission. The upstream parts DayLink builds on keep their own licenses. See LICENSING.md for the full map.

## Credits

DayLink stands on open source work by people who shared what they built. Thank you, all of you.

- **@suhocki** — [dji-goggles3-pc-display](https://github.com/suhocki/dji-goggles3-pc-display): the Mac sender that StreamCore grew from. Screen capture, hardware encoding, and the working path into the goggles started here.
- **@grom-labs** — [toolya](https://github.com/grom-labs/toolya) and [natartos](https://github.com/grom-labs/natartos): toolya opens the door to the Goggles 3 (ADB access, temporary until a reboot), and natartos is the mod framework that runs on the goggles.
- **@zuim** — the Eyepiece bridge in natartos, and [eyepiece-pc](https://github.com/zuim/eyepiece-pc): the bridge on the goggles that takes the stream in, decodes it, and puts it on the display.
- **Google** — [adb](https://developer.android.com/tools/adb), the Android Debug Bridge: the link between the computer and the goggles that all of this talks over.
- **The FFmpeg project** — [FFmpeg](https://ffmpeg.org): the video encoding workhorse bundled with DayLink.

---

DayLink is a [DayOneJourneys](https://www.youtube.com/@DayOneJourneys) project. Product site: [getdaylink.com](https://getdaylink.com)
