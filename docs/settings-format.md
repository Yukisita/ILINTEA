# Settings archive

`GET /api/settings/download` downloads a ZIP file. `POST /api/settings/upload`
accepts the ZIP bytes as the request body and returns the restored board snapshot.

The archive contains UTF-8 `settings.json`, an `images/{elementId:N}` entry
for each image element, and a `scripts/{elementId:N}.txt` entry for each TXT script.
Images retain their original bytes; MIME types are detected again during import.
Scripts contain the currently edited text encoded as UTF-8, without adding a BOM.
Entries are read in place and never extracted to disk paths.

The optional element field `fontId` defaults to `noto-sans-jp` in both
archive versions. Additional fonts use the uppercase SHA-256 digest of their
file bytes. Font files are never included in the ZIP. Unavailable IDs are
retained so the original font can be used again after it is installed.

On import, the uncompressed `settings.json` is limited to 512 MiB (536,870,912
bytes), independently of the image/script entries and the ZIP upload limit. Both the ZIP
entry's declared length and the actual decompressed byte count are checked.
The reader also checks the ZIP CRC-32 for the manifest, scripts and images to
detect corruption and truncated reads. A streaming validation pass limits the manifest to 100 scenes and 20 elements
in total before deserializing the configuration. Size and count errors leave the current board unchanged. Script
bodies are outside the JSON and do not count toward this manifest limit.

The JSON envelope has `format: "ILINTEA"`, `version: 2`, `canvas`, `scenes`,
and `elements`. Canvas settings contain `aspectRatio` and `backgroundColor`.
Elements contain their ID, kind, coordinates, dimensions, text, font size, color,
alignment, visibility, `countdownText`, and script speed. For alarms, `countdownText`
is the counting message and `text` is the finished message. Array order is the
layer order, from front to back.

The `scenes` array contains 1 to 100 scenes in playback order. Each scene has
a unique nonempty GUID `id`, a `name` of up to 60 characters and an `elementIds`
array. Every element must belong to exactly one scene. A scene may be empty.
The outgoing transition uses the following fields.

| Field | Values |
| --- | --- |
| `mode` | `manual`, `delay` or `time` |
| `seconds` | 0 for manual, 1–86400 for delay, 0–86399 for local seconds since midnight |
| `effect` | `Cut` or `Fade` |
| `fadeMs` | 0 for Cut, 1–5000 for Fade |

Each element's `visible` flag specifies its visibility on entry to its scene.
Restoring creates fresh scene IDs, remaps element references and puts the first
scene on Program with auto-advance stopped. Moving to another scene activates
its configured timing. Preview selections, live scene selection, background-only
output, timers and in-progress fades are transient.

Version 1 archives without scene data restore as a single unnamed manual scene
with a Cut transition. Version 2 requires scene data so a missing scene list
cannot put elements from different scenes on air together.

Each element can specify its own `backgroundColor` as `transparent` or a
six-digit hex color such as `#123456`. Older archives with no element background
color restore it as transparent.
Raffle elements also store a separate `raffleButton.backgroundColor` for the
control button, using the same values and default.

Script elements omit `text` when saving and instead specify
`scriptFile: "scripts/{elementId:N}.txt"`. The reference must match the element's
ID and identify exactly one ZIP entry. Nonempty inline script text, missing or
duplicate entries, and invalid UTF-8 are rejected. Other element kinds cannot
specify `scriptFile`. Each script entry is limited to 1 GiB (1,073,741,824 bytes),
checked against both its declared length and the bytes actually read. Encoding
and decoding use buffered streams instead of a separate full-size byte array.
Script text cleared during editing may be empty or whitespace-only; saving and
restoring preserves all characters, including line endings and a leading U+FEFF.

Clock display settings are stored in the optional `clockHourFormat` (12 or 24,
default 24) and `clockShowSeconds` (boolean, default true) fields. Archives that
omit them use 24-hour display with hours, minutes and seconds.

Text, clock, and alarm elements store the optional boolean `autoFit` (default
false). New elements of these kinds enable it, while archives that omit it retain
manual sizing for compatibility. `fontSize` always stores the manual size (12–240),
even when auto-fit is enabled; the fitted display size is calculated by each client
and is not saved. Script and image elements do not use auto-fit.

Live timestamps, revisions, image URLs, script scroll position, display schedules,
alarm deadlines, and transient screen highlights are excluded. Pending displays
are saved hidden; already displayed elements retain their visibility. Scripts
restore paused at the beginning.
Alarms always restore hidden and disarmed; both messages are preserved.
Restore assigns fresh element IDs, preventing stale client edits and image cache
entries from modifying the restored board. A successful restore publishes one
state update; invalid files never modify the board.

Keep the saved DTOs separate from runtime models.
The longer canvas edge is 1920 CSS pixels. The aspect ratio uses two integers
from 1 to 9999 separated by a colon. Both dimensions must accommodate the
minimum element size of 120 × 72. The shorter edge and all element and button
bounds are rounded to whole pixels. The viewer scales this canvas to fit its window.

Earlier archives keep their saved coordinates and pixel values. Frames smaller
than 120 × 72 expand to the minimum dimensions and stay inside the canvas.

Unknown JSON properties are ignored. Unsupported versions and unknown element
kinds are rejected rather than restored partially. Test round trips and failure
atomicity whenever changing this format.
