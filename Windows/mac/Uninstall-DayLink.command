#!/bin/zsh
# Remove DayLink from this Mac, cleanly.
#   - quits DayLink if it is running
#   - removes the app from /Applications and the Desktop
#   - clears DayLink's saved settings
#   - optionally removes the natartos mod files from a pair of
#     goggles, using the engine's toolya while it is still around
echo "DayLink uninstaller"
echo

pkill -x DayLink 2>/dev/null

rm -rf /Applications/DayLink.app
rm -rf "$HOME/Desktop/DayLink.app"
defaults delete org.brockbrown.daylink 2>/dev/null
echo "DayLink is removed from Applications, the Desktop, and its settings are cleared."

ENGINE="$HOME/vibe-apps/dji-goggles3-pc-display"
if [ -x "$ENGINE/bin/toolya" ]; then
  echo
  echo "Also remove the DayLink mod files from a pair of Goggles 3?"
  echo "Plug them in by USB data cable and power them on, then press Return. Any other key skips it."
  read -k 1 reply
  echo
  if [[ "$reply" == $'\n' || "$reply" == $'\r' ]]; then
    "$ENGINE/bin/toolya" natartos uninstall
    echo "Mod files removed. Reboot the goggles and they are fully stock."
  else
    echo "Skipped. The goggles keep their mod files; they do nothing while the goggles run stock."
  fi
fi

echo
echo "Done. Thank you for flying with DayLink."
read
