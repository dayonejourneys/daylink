#!/bin/zsh
# Install DayLink on this Mac (Apple Silicon).
# Builds the app from the GogglesLink source beside this file, installs
# it into /Applications, puts a copy on the Desktop, and opens it.
cd "$(dirname "$0")"
if [ ! -d GogglesLink ]; then
  echo "The GogglesLink source folder is missing - it belongs beside this installer."
  read
  exit 1
fi
cd GogglesLink
if [ ! -x build-and-open.command ]; then
  chmod +x build-and-open.command
fi
./build-and-open.command || { echo; echo "The build failed - see the messages above."; read; exit 1; }
if [ -d DayLink.app ]; then
  rm -rf /Applications/DayLink.app
  cp -R DayLink.app /Applications/DayLink.app
  echo
  echo "DayLink is installed in /Applications, with a copy on your Desktop."
fi
echo "Done. You can close this window."
read
