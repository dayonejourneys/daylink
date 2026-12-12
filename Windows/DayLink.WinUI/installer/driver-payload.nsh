; driver-payload.nsh — the goggles-connection driver payload check
; for the DayLink WinUI installers (DRIVER-INSTALL-RESEARCH.md
; section 4.1; Brock's decision, Dec 12, 2026).
;
; The driver payload is the small trio that packaging places in
; the publish tree at engine\driver\ before makensis runs:
;   DayLinkGoggles.inf       \
;   DayLinkGoggles.cat        > built by driver\build-driver-package.ps1
;   DayLinkDriverCert.cer    /
; There is no setup program to ship: the app binary itself does
; the setup (its --driver-setup mode), so these three small files
; are the whole payload. The installers' recursive File copy
; (File /r "${PAYLOAD}\*.*") carries them into
; $INSTDIR\engine\driver\ with everything else — this include
; adds no File lines of its own. What it adds is the guarantee:
; a build that is supposed to carry the driver payload FAILS at
; makensis time when any of the three files is missing, instead
; of shipping an app whose setup offer quietly dead-ends.
;
; Wiring (two lines in the installer script, deliberately kept out
; of the in-flight Round 3 NSI — apply them to the NSI that ships
; the driver build):
;   1. after  !include "MUI2.nsh"          add:
;        !include "driver-payload.nsh"
;   2. as the first line of Section SecMain, before SetOutPath, add:
;        !insertmacro DayLinkRequireDriverPayload

!macro DayLinkRequireDriverPayload
  !if /FileExists "${PAYLOAD}\engine\driver\DayLinkGoggles.inf"
  !else
    !error "Driver payload missing: ${PAYLOAD}\engine\driver\DayLinkGoggles.inf — run driver\build-driver-package.ps1 on the Windows build machine (see Windows\DayLink.WinUI\driver\README.md)."
  !endif
  !if /FileExists "${PAYLOAD}\engine\driver\DayLinkGoggles.cat"
  !else
    !error "Driver payload missing: ${PAYLOAD}\engine\driver\DayLinkGoggles.cat — run driver\build-driver-package.ps1 on the Windows build machine (see Windows\DayLink.WinUI\driver\README.md)."
  !endif
  !if /FileExists "${PAYLOAD}\engine\driver\DayLinkDriverCert.cer"
  !else
    !error "Driver payload missing: ${PAYLOAD}\engine\driver\DayLinkDriverCert.cer — run driver\build-driver-package.ps1 on the Windows build machine (see Windows\DayLink.WinUI\driver\README.md)."
  !endif
!macroend
