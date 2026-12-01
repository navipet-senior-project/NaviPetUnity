# Indoor AR floor evidence

Flutter sends the existing schema v2 request when the user opens indoor AR. The
`floor` field describes the destination or room context. Unity determines the
current floor. The host sends no `floorEvidenceVersion`, `startFloor`,
`startFloorAgeS`, `pressureSinceStart`, or `requestSentAtBootS`. Flutter's
developer pressure recorder is independent of indoor AR.

## Evidence on the device

Unity reads room signs with iOS Vision or Android ML Kit. Two matching floor
reads within four seconds confirm the floor. A frame with numbers from
different floors is discarded. A confirmed directory room also supplies
its door marker in the MapSet frame.

Unity samples the barometer (iOS Core Motion or Android Input System).
It uses a ten-second settle window. A confirmed sign takes priority until a
settled pressure change of at least 0.30 hPa invalidates it or its 20-minute
lifetime ends. The next source is a settled storey offset from the last sign
or provisional pose anchor. Tracked pose height supplies a provisional floor
when higher-ranked evidence is unavailable.

The first request can wait up to five seconds for sign evidence. Each MultiSet
request evaluates the current evidence. A supported floor (1–5) supplies a
height band from the walk-grid surface minus 0.3 m to the surface plus 3.3 m.
A confirmed directory room additionally supplies position and a 15 m radius.
A request without usable sign or pressure evidence can go out unhinted. A
pose that conflicts with trusted floor evidence is rejected.

Localization retries stay in Unity. The HUD asks the user to point at a room
sign while another attempt runs. Exit returns a cancellation to Flutter.
Raw OCR text and pressure samples stay on the device.

## Older Flutter hosts

Unity still parses the optional version 1 floor-evidence fields in older
schema v2 requests. Valid evidence can supply a legacy height hint and
start-floor pose check until superseded by Unity evidence. Legacy hinting
requires finite, fresh ages and a valid signed pressure delta. The send stamp
must use the same suspend-inclusive boot clock Unity checks. Refer to
`IndoorArContract` and `IndoorArSession` for validation.
Older fields never cause Flutter to re-prompt on an in-AR retry.

## Device verification

The ten-second settle window and pressure trend use synthetic tests. The
MultiSet position format, device sensor timestamps, and pressure behavior on
a fresh 3 → 5 → 3 walk still need field verification. Three-digit numbers on
non-room signage can produce a false floor confirmation.
