====================================================================
DayLink for Windows
by DayOneJourneys  ·  daylink.brockbrown.org
====================================================================

Weather grounds the quad. It does not have to ground you.

That is why DayLink exists. When the wind picks up, the rain
moves in, the light goes early, or the quad is on the bench
waiting for parts, DayLink puts your simulator inside the
goggles you actually fly with. Same goggles, same view, same
muscle memory. You keep your edge through every stretch of bad
weather and walk back out to the field already warm.

DayLink sends your PC screen, or just your simulator window, to
your DJI Goggles 3 over a USB cable: 1920x1080, up to 120 frames
per second, with latency low enough that it feels like flying,
not watching.

Welcome aboard. Let us get you in the air.


WHAT YOU NEED
--------------------------------------------------------------------
* A Windows 10 or Windows 11 PC (64 bit)
* DJI Goggles 3 on firmware 01.00.1600, the version DayLink is
  tested with. The app shows your firmware and tells you plainly
  where you stand.
* A USB data cable. A charge only cable looks the same and will
  not work; if nothing connects, the cable is the first suspect.
* An internet connection once, during setup, for the StreamCore
  download. After that, DayLink works fully offline.


SETTING UP
--------------------------------------------------------------------
1. Run DayLink-Setup-1.0.0.exe and follow the wizard. DayLink
   installs under your own user account. No administrator
   password, no fuss.
2. Leave the last checkbox ticked so setup can fetch the
   StreamCore tools and mod files. DayLink needs them to talk
   to your goggles.
3. If Windows shows a blue SmartScreen box, choose "More info",
   then "Run anyway". Windows is cautious with new software from
   small makers. That is us, for now. It only asks once.

THE ONE TIME GOGGLES SETUP
The first time, with your goggles plugged in and powered on, the
StreamCore setup prepares them to receive DayLink. It takes a few
minutes and happens once:

* It wakes up a service mode on the goggles that lasts until
  they reboot.
* It places the receiving files in the goggles' add on area
  only. Nothing about the goggles' core system is ever touched.
* Reboot the goggles and they behave completely stock. The
  files can be removed at any time, and DayLink's Disconnect &
  Reboot button does the reboot for you.

From then on, Connect just works.


YOUR FIRST FLIGHT
--------------------------------------------------------------------
1. Plug in the goggles, power them on, and put them on so they
   stay awake.
2. Open DayLink and tap Connect.
3. Choose what to send. Full Screen mirrors everything. App
   Window sends one app, and DayLink spots your simulators
   (Uncrashed, Liftoff, Velocidrone and more) and offers them
   as one tap choices.
4. Pick your frame rate. 100 fps is the proven setting, smooth
   and kind to your PC. 120 is there when you want to push.
   The bitrate sets itself.
5. Fly. The four tiles keep an eye on the stream for you:
   frames shown, response time, decode time, and queue.

Stop ends the stream and leaves the goggles ready. Disconnect &
Reboot also restarts the goggles back to stock, fresh for real
flying. The next Connect turns everything back on.


WHEN SOMETHING FEELS OFF
--------------------------------------------------------------------
* The goggles stay silent during setup: power them off, leave
  the cable in, power them back on, wear them, and try again.
  If another app is holding the goggles, close it first.
* DayLink warns the stream has no decoder: use Disconnect &
  Reboot, then Connect again so everything starts fresh.
* Nothing connects at all: try a different cable, then a
  different USB port.
* Your firmware is not 01.00.1600: DayLink will still try, and
  the verdict line in the app tells you honestly that the
  combination is untested.
* Still stuck: DayLink saves a session log for exactly this.
  Use "Open log folder" under the Session log in the app and
  send the newest file with your support email — it shows what
  DayLink saw, step by step. Logs live in
  %LOCALAPPDATA%\DayLink\Logs and only the newest 20 sessions
  are kept.


A FEW PROMISES
--------------------------------------------------------------------
* No accounts. No telemetry. No analytics. DayLink talks to
  your goggles over your cable and to nothing else. Your
  flying stays yours.
* Your goggles stay yours too. Everything DayLink adds can be
  removed, and a reboot always brings back stock behavior.
* Small maker, straight answers. If something is experimental
  or untested, DayLink says so right in the app.

Uninstall any time from Settings > Apps > DayLink. The StreamCore
files go with it.


STAY IN THE LOOP
--------------------------------------------------------------------
New features land first on the DayOneJourneys YouTube channel,
@DayOneJourneys, and at daylink.brockbrown.org. Builds, flights,
and the occasional sunset included.

Thank you for flying DayLink. Look up, keep your eyes lifted,
and we will see you in the air.

  - DayOneJourneys

Technical notices and third party licenses live in
THIRD-PARTY-NOTICES.txt, installed beside this file.

====================================================================
