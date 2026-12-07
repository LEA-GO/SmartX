# Dashboard engagement strategy

Background for Task 1. This records the strategies considered for the monitoring
interface, which one the system implements, and the reasoning behind it.

## Strategies considered

Five approaches were assessed against the way a telemetry gateway actually fails, rather
than against general interface guidance.

| Strategy | Problem addressed |
| --- | --- |
| A grid of small sparklines, one per node | An operator cannot watch a large number of separate charts. A uniform grid allows an unusual shape to be noticed without reading each one. |
| Colouring each node by its distance from **its own** normal range | A single fleet-wide threshold cannot serve sensors whose normal values differ by orders of magnitude. |
| Requiring a change to persist before the state moves | Without it, a node sitting near a threshold changes state continually and the display stops being trusted. |
| Showing a dropout as a distinct state rather than as absent data | A silent sensor and a flat healthy sensor are indistinguishable unless silence is given its own appearance. |
| An alert list recording state changes only | Provides the history the grid cannot show. Recording every reading would make the list unusable. |

Two further approaches were noted but not adopted: a zone-level activity view, which
identifies a whole zone failing rather than an individual node, and progressive
disclosure, which keeps the overview readable and shows detail on request. Elements of
both appear in the finished interface as the zone activity grid and the node diagnostics
panel.

## Strategy implemented

The node mosaic, coloured by each node's deviation from its own baseline.

**Why a grid.** Certain visual properties, colour intensity among them, are processed
across the whole visual field at once rather than item by item. The time taken to locate
an unusual item therefore grows very little as more items are added, whereas a table of
figures must be read in sequence. This is the basis for presenting the fleet as small
multiples rather than as a list.

**Why each node has its own baseline.** Sensors of different kinds have different normal
ranges, so a shared threshold cannot serve them. Each reading is scored as a
standard-deviation distance from that node's own history, which places every node on one
comparable scale. The baseline is maintained with Welford's method, which avoids the loss
of precision the naive variance formula suffers on readings with a large mean and a small
spread.

**Why the display is damped.** A threshold applied directly changes state on noise. The
mosaic would flicker and the alert list would fill with entries describing a single event.
Separate thresholds for entering and leaving an alert, together with a requirement for
several consecutive readings, mean that a change of colour indicates something has
actually changed.

**Why normal is grey.** Colour is reserved for abnormal conditions. A healthy node is
rendered without it, so an exception is the only thing on screen drawing attention.

**Why dropouts are drawn.** Absent data is the failure most easily missed, because
nothing is rendered. Offline nodes are given their own state and a dashed trace. Each
tile also carries its location, so noticing a fault and locating it happen together.

**Why the grid can be sorted by deviation.** Highlighting shortens the search for an
unusual tile but does not remove it, and the search grows as tiles are added. The node
grid can therefore be ordered with abnormal nodes first, those furthest from their own
baseline leading, followed by offline nodes. Nodes inside their normal range keep their
zone order, because their scores move with ordinary noise and ranking them would
reshuffle the grid on every update. The zone filter narrows the grid further.

## Known limitation

Every reading is folded into the node's baseline, so a lasting fault gradually moves the
baseline towards itself and eventually stops registering as abnormal. Using a median and
median absolute deviation instead of a mean and standard deviation would avoid this, at
the cost of needing a streaming median structure.
