# DayLink

DayLink streams your computer screen — or a single app window, like your flight simulator — to DJI Goggles 3 over a USB cable. Weather grounds the flight. It does not have to ground you.

This repository holds the DayLink application source for Mac and Windows. Downloads and product information live at https://getdaylink.com.

## Requirements

- DJI Goggles 3 on firmware **01.00.1600** (DayLink checks the firmware at Connect and will not start on an untested version)
- Mac: Apple Silicon (M1 or later), macOS 14 Sonoma or later
- Windows: Windows 10 or 11, 64-bit Intel or ARM

## Building

- **Mac:** open the `Mac` folder and run `build-and-open.command`. It assembles the app, fetching the pinned StreamCore components on the way (see `Mac/StreamCore/fetch-streamcore.sh`).
- **Windows:** open the `Windows` folder and run `build.bat`.

## License

Source-available. DayLink's own code is under the PolyForm Noncommercial License 1.0.0 — free for any noncommercial use; commercial use requires permission. The upstream parts DayLink builds on keep their own licenses. See LICENSING.md for the full map.
