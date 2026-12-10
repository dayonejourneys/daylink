====================================================================
DayLink for Mac
by DayOneJourneys  ·  daylink.brockbrown.org
====================================================================

Weather grounds the quad. It does not have to ground you.

That is why DayLink exists. When the wind picks up, the rain
moves in, the light goes early, or the quad is on the bench
waiting for parts, DayLink puts your simulator inside the
goggles you actually fly with. Same goggles, same view, same
muscle memory. You keep your edge through every stretch of bad
weather and walk back out to the field already warm.

DayLink sends your Mac screen, or just your simulator window, to
your DJI Goggles 3 over a USB cable: 1920x1080, up to 120 frames
per second, with latency low enough that it feels like flying,
not watching.

Welcome aboard. Let us get you in the air.


WHAT YOU NEED
--------------------------------------------------------------------
* A Mac with Apple Silicon (any M series chip)
* DJI Goggles 3 on firmware 01.00.1600, the version DayLink is
  tested with. The app shows your firmware and tells you plainly
  where you stand.
* A USB data cable. A charge only cable looks the same and will
  not work; if nothing connects, the cable is the first suspect.
* Xcode installed, or the Xcode Command Line Tools. The
  installer prefers full Xcode when it finds it.


SETTING UP
--------------------------------------------------------------------
1. Double click "Install-DayLink-Mac.command" in this folder.
   It builds DayLink on your Mac, places it in your
   Applications folder and on your Desktop, and opens it.
   Building takes a minute or two. That is normal.
2. If macOS calls the installer an unidentified developer,
   right click it, choose Open, then Open once more. macOS is
   cautious with software from small makers. That is us, for
   now. It only asks once.
3. DayLink asks for what it needs up front, in its "Before you
   connect" checklist: Screen Recording, with a button that
   asks macOS right there and another that opens the exact
   Settings pane. Grant it, come back, and tap Connect — no
   hunting through System Settings mid-stream.

DayLink carries its streaming core — DayLink StreamCore,
built on open source — inside the app itself: nothing else to
install, nothing downloads, no Homebrew and no Terminal.
StreamCore prepares your goggles to receive the stream; that
goggles setup is a one time step of about ten minutes, and
DayLink tells you plainly if a pair of goggles still needs it.

About the goggles, so there are no surprises: the setup wakes a
service mode that lasts until the goggles reboot, and places the
receiving files in the goggles' add on area only. Nothing about
the goggles' core system is ever touched. Reboot the goggles and
they behave completely stock, and everything added can be
removed.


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
   and kind to your Mac. 120 is there when you want to push.
   The bitrate sets itself.
5. Fly. The four tiles keep an eye on the stream for you:
   frames shown, response time, decode time, and queue.

Stop ends the stream and leaves the goggles ready. Disconnect &
Reboot also restarts the goggles back to stock, fresh for real
flying. The next Connect turns everything back on.


WHEN SOMETHING FEELS OFF
--------------------------------------------------------------------
* The goggles stay silent during Connect: power them off,
  leave the cable in, power them back on, wear them, and try
  again. If another app is holding the goggles, close it first.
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
  DayLink saw, step by step. Logs live in ~/Library/Logs/DayLink
  and only the newest 20 sessions are kept.


UNINSTALLING
--------------------------------------------------------------------
Drag DayLink from your Applications folder to the Trash and you
are done. For a spotless removal, run "Uninstall-DayLink.command"
in this folder instead: it removes the app from Applications and
the Desktop and clears its saved settings, and if you plug in
your goggles it can remove their receiving files too. Without
that step the goggles keep the files; they do nothing while the
goggles run stock, and a reboot always returns stock behavior.


A FEW PROMISES
--------------------------------------------------------------------
* No accounts. No telemetry. No analytics. DayLink talks to
  your goggles over your cable and to nothing else. Your
  flying stays yours.
* Your goggles stay yours too. Everything DayLink adds can be
  removed, and a reboot always brings back stock behavior.
* Small maker, straight answers. If something is experimental
  or untested, DayLink says so right in the app.


STAY IN THE LOOP
--------------------------------------------------------------------
New features land first on the DayOneJourneys YouTube channel,
@DayOneJourneys, and at daylink.brockbrown.org. Builds, flights,
and the occasional sunset included.

Thank you for flying DayLink. Look up, keep your eyes lifted,
and we will see you in the air.

  - DayOneJourneys

====================================================================
