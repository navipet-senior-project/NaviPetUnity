# Indoor AR floor evidence

Flutter sends the existing schema v2 request when the user opens indoor AR. The
`floor` field describes the destination or room context. The first pose fix
from MultiSet or a room sign establishes the current floor. Unity's barometer
tracks changes from there. Unity ignores unknown request fields.

## Evidence on the device

Unity reads room signs with iOS Vision or Android ML Kit. Two matching floor
reads within four seconds confirm the floor. A frame with numbers from
different floors is discarded. A confirmed directory room also supplies
its door marker in the MapSet frame.

Unity samples the barometer (iOS Core Motion or Android Input System).
It uses a ten-second settle window. A confirmed sign or an **I'm on Floor X**
tap takes priority until a settled pressure change of at least 0.30 hPa
invalidates it or its 20-minute lifetime ends. The next source is a settled
storey offset from the last sign, tap, or provisional pose anchor. Tracked pose
height supplies a provisional floor when higher-ranked evidence is unavailable.

After an elevator exit, a confirmed sign with an accepted pose, or an **I'm on
Floor X** tap, provides a fresh floor fix. An off-floor plate needs a barometer
storey change or a second, distinct plate on the same floor before it can
reset the route or supply a MultiSet hint (#109). Repeated reads of the same
plate still count as one plate.

The first request goes out as soon as AR tracking is ready (#155). Each MultiSet
request evaluates the current evidence. A supported floor (1–5) supplies a
height band from the walk-grid surface minus 0.3 m to the surface plus 3.3 m.
A confirmed directory room additionally supplies position and a 15 m radius.
A request without usable sign or pressure evidence can go out unhinted, but
its pose never pins alone: a hinted result on the same floor must agree within
2 m and 20° first (#164). A pose that conflicts with trusted floor evidence is
rejected. A sign recovery re-pin needs confidence ≥ 0.6 and cannot move to a
floor that both the current pose and the settled barometer disagree with (#167).

Localization retries stay in Unity. The HUD asks the user to point at a room
sign while another attempt runs. Exit returns a cancellation to Flutter.
Raw OCR text and pressure samples stay on the device.

## Device verification

The ten-second settle window and pressure trend use synthetic tests. The
MultiSet position format, device sensor timestamps, and pressure behavior on
a fresh 3 → 5 → 3 walk still need field verification. Three-digit numbers on
non-room signage can produce a false floor confirmation.
