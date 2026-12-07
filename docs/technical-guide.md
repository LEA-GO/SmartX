# Smart-X IoT Mesh Gateway: Technical Guide

This guide covers configuration, authentication, the data structures, the API and the tests in depth. For a short overview, see the [project README](../README.md).

Smart-X is an IoT gateway built with .NET 10 for managing sensor nodes in a mesh network. It
uses an ASP.NET Core Minimal API to receive and process telemetry, compare readings against
each node's own baseline, track faults and carry out operator commands. Files uploaded
through the gateway are encrypted, and live updates are sent to the browser using SignalR.

The web console is built with Blazor WebAssembly and is served by the same host. Operators
can view the registered devices, monitor telemetry, review the command history, manage
alerts, and see the mesh as a site plan with the route each node's readings take back to the
gateway. A built-in simulator registers 24 sample nodes and sends readings automatically, so
the system can be tested without physical sensor hardware.

| Module | What it covers |
| --- | --- |
| Sensor Data Ingestion and Telemetry | Device registration, telemetry intake, per-node baselines and alerts, encrypted attachments |
| Real-Time Command Stream and History | Operator commands with undo and redo, a priority intake queue, fault tracking, suggestions and timelines |
| Network Topology and Mesh Routing | The mesh graph, breadth-first and depth-first reachability, minimum spanning tree routing and AVL-tree time-range queries |

## Screenshots

| Overview | Sensor Data Ingestion |
| --- | --- |
| ![Overview page with the three pillars](screenshots/overview.png) | ![Live node mosaic on the ingestion page](screenshots/ingestion.png) |
| **Command Stream** | **Network Topology (dark theme)** |
| ![Command stream after a simulated critical alert](screenshots/command-stream.png) | ![Site plan with a depth-first walk](screenshots/network-topology-dark.png) |

---

## Contents

- [Screenshots](#screenshots)
- [Prerequisites](#prerequisites)
- [Installation](#installation)
- [Configuration](#configuration)
- [Authentication](#authentication)
- [Running the gateway](#running-the-gateway)
- [Tests](#tests)
- [Using the console](#using-the-console)
- [How it works](#how-it-works)
- [Mesh data structures](#mesh-data-structures)
- [Command stream data structures](#command-stream-data-structures)
- [Trying the data structures by hand](#trying-the-data-structures-by-hand)
- [API reference](#api-reference)
- [C# language concepts](#c-language-concepts)
- [Continuous integration](#continuous-integration)
- [Project layout](#project-layout)
- [Known limitations](#known-limitations)
- [Troubleshooting](#troubleshooting)
- [References](#references)

---

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download) (check with `dotnet --version`)
- A modern browser
- Optional: Visual Studio 2026, or Docker Desktop to run without the SDK

---

## Installation

Clone the repository, then restore and build from its root (the folder that holds
`SmartX.slnx`).

```bash
dotnet restore
```

```bash
dotnet build
```

> **Windows:** clone into a short folder such as `C:\src`. The Blazor WebAssembly build
> creates deeply nested output paths, and with Windows long-path support off the build stops
> with "exceeds the OS max path limit".

Those two commands build everything. The API project references the Blazor client and serves
its compiled files, so there is one application to build and one to run.

---

## Configuration

Settings live in `src/SmartX.Api/appsettings.json`, under `Gateway`. The defaults run the
gateway against a simulated fleet, so nothing has to be changed before the first run.

| Setting | Default | Meaning |
| --- | --- | --- |
| `DataDirectory` | `data` | Encryption key and encrypted attachments. Relative to the working directory: `src/SmartX.Api/data` under `dotnet run`, `/app/data` in Docker |
| `MasterKeyBase64` | empty | Attachment encryption key; one is generated on first run |
| `DisconnectAfterSeconds` | `12` | Silence before a node is marked offline |
| `EnableSimulator` | `true` | Whether the mock fleet runs |
| `SimulatedNodeCount` | `24` | How many mock nodes |
| `SimulatorTickMs` | `250` | How often they publish |
| `SessionIdleMinutes` | `30` | Idle time before a console session ends |
| `SeedSuggestionHistory` | `false` | Replay a sample history into the suggestion engine at start-up. Off, so the engine only learns from real use |
| `Firebase:ProjectId` | empty | The Firebase project operators are authenticated against. Set your own (see [Authentication](#authentication)) |
| `Firebase:ApiKey` | empty | That project's web API key. It identifies the project rather than granting access |
| `DeviceKey` | empty | The `X-Device-Key` devices present; generated per run when empty |

### Environment variables

Any setting above can be overridden with an environment variable named `Gateway__` plus
the setting, using `__` wherever the path has a `:`, for example
`Gateway__SimulatedNodeCount` or `Gateway__Firebase__ApiKey`. Nothing has to be rebuilt,
which is how `compose.yaml` configures the container.

Git Bash:

```bash
Gateway__EnableSimulator=false dotnet run --project src/SmartX.Api
```

PowerShell, where the variable is set first and stays set for the rest of the session:

```powershell
$env:Gateway__EnableSimulator="false"
dotnet run --project src/SmartX.Api
```

---

## Authentication

The console is behind a sign-in, and the gateway holds no accounts of its own. Credentials
are checked by **Firebase Authentication**: the API passes what was typed to Google's
identity endpoint over HTTPS and keeps no password or password hash.

The public repository ships without a Firebase project, so connect your own before signing in:

1. Create a project in the [Firebase console](https://console.firebase.google.com/), open **Authentication** and enable the **Email/Password** sign-in provider.
2. Add an operator account under **Authentication → Users**.
3. Copy the project ID and the web API key from **Project settings → General**, and set them as `Gateway__Firebase__ProjectId` and `Gateway__Firebase__ApiKey` (see [Environment variables](#environment-variables)). For Docker Compose, put `FIREBASE_PROJECT_ID` and `FIREBASE_API_KEY` in a `.env` file next to `compose.yaml`.

Without them the gateway still starts and the simulator still runs, but it logs a warning and refuses every sign-in. Operators are managed in the Firebase project, never in this repository, and `data/` and `*.key` are in `.gitignore`, so the generated attachment key is never committed.

Once Firebase accepts the credentials, the gateway issues its own session: a random token in
an `HttpOnly`, `SameSite=Strict` cookie, kept in memory only as a SHA-256 digest, so
restarting the gateway signs everyone out. Sign-in allows ten attempts per IP address every
five minutes, and every endpoint needs an operator session unless it says otherwise. The
current requirements for authenticators are set out in NIST SP 800-63B-4 (NIST, 2025).
Devices authenticate separately with an `X-Device-Key` header and can only register
themselves and send telemetry.

---

## Running the gateway

```bash
dotnet run --project src/SmartX.Api
```

Open <http://localhost:5266> and sign in with your Firebase operator account (see [Authentication](#authentication)). One command starts
everything: the API serves the console's compiled files itself, so there is no second process
to start and no CORS to configure.

If port 5266 is taken, pass another one:

```bash
dotnet run --project src/SmartX.Api --urls http://localhost:5300
```

For HTTPS on <https://localhost:7266>:

```bash
dotnet dev-certs https --trust
```

```bash
dotnet run --project src/SmartX.Api --launch-profile "SmartX.Api (https)"
```

### From Visual Studio

Open `SmartX.slnx` in Visual Studio 2026, because the projects target .NET 10 and the solution uses
the XML `.slnx` format. Set **SmartX.Api** as the startup project and press **F5**.

### In Docker

Docker Desktop is enough on its own, with no SDK installed.

```bash
docker compose up --build
```

Then open <http://localhost:8080>. The multi-stage build publishes the API with the client
inside it and runs it on the ASP.NET runtime image as a non-root user, with a health check
against `/api/gateway/health` and a named volume at `/app/data` for the key and attachments.

---

## Tests

```bash
dotnet test
```

**308 test methods** (285 facts and 23 theories); the theories carry 79 data rows between
them, so **364 test cases** run.

| Area | Covers |
| --- | --- |
| AVL tree | Ascending, descending and shuffled keys staying inside the AVL height bound, range queries against a full scan on random data, both bounds included, inverted and empty ranges, removal of leaves and of nodes with one and two children, the height holding while the tree is emptied one key at a time, and the comparisons a range query makes counted at 3,600, 100,000 and 1,000,000 keys |
| Mesh graph | Links forming only inside radio range, cost rising with the square of distance, breadth-first hop counts, a downed relay taking its dependants with it, the mesh healing where another path exists, depth-first reaching the same set but following one branch to its end first, and the spanning tree checked against a brute-force search of every spanning tree |
| Mesh topology service | The simulated fleet forming one connected mesh, the tree spanning it without a loop, relaying costing less than a star, every node having a route home, a node going quiet being reported while the rest re-route, the walk reporting how deep it found each node, and node positions holding as the fleet grows |
| Intake queue | FIFO order, urgent packets overtaking a full queue, critical before elevated, load shedding, wait-time accounting, concurrent arrivals |
| Packet urgency | The moisture rule, sigma thresholds, valves never urgent on deviation, unknown nodes staying routine |
| Command stack | Undo order, redo, branching, depth limit, and restoring each valve in a zone to what it was |
| Command dispatcher | Zone scope, refusals, no-op commands staying off the stack, muting, the log, naming devices by label, undoing around a device that has been removed |
| Sensor timeline | Out-of-order arrivals, shared timestamps, windowing, range queries, thinning |
| Fault set | Duplicate suppression, original start times, case-insensitive addresses, reconciliation |
| Suggestion engine | Learning a fault → command pattern, ignoring one fault following another, the support threshold, the correlation window, ranking, suppression |
| Fleet advisor | Recommending the valve for a dry zone, leaving a wet one alone, skipping valves already held open, investigating what cannot be watered, ranking critical before drifting |
| Suggestion wording | How a rule and a learned pattern are phrased for the panel, including an address with no node behind it |
| Suggestion panel | What the panel shows when both halves have something to say: commands first, learned before rule, no duplicate, and a place kept for what was learned |
| Device list import | Full and short lines, comments and blank lines skipped, line numbers matching the file, unknown categories and bad intervals reported, one bad row not stopping the rest |
| Alert list | A pushed alert that the snapshot already held is not added twice, and pushed alerts go first, newest first, within the window |
| Authentication | Turning a verified Firebase sign-in into a profile, a missing display name falling back to the address, and a project that is not configured |
| Core types | MAC parsing and JSON, ring buffer, jagged staging, Welford statistics, health hysteresis, recursive validation, credential rules and sessions |

---

## Using the console

The header has the navigation (**Overview**, **Sensor Data Ingestion**, **Command Stream**
and **Network Topology**), whether the API is reachable, who is signed in, and a light/dark
toggle. Moving between pages keeps what is on screen: the fleet and the command
stream are held for the life of the application, not by the pages that show them.

### Sensor Data Ingestion

Five tabs: **Live nodes** (a tile per node with its reading, sparkline, deviation bar and
state, filterable by zone and sortable by deviation), **Register** (add a node by hand, or
upload a .txt device list and have every line registered at once; both run the same
validation the API uses), **Attachments** (upload files, encrypted on the gateway),
**Hierarchy** (the Facility → Zone → Sub-zone → Node tree with the recursive validator's
results, one facility per column) and **Staging** (the jagged batch buffer, what a
rectangular array would have needed for the same batches, and the button that moves every
staged reading into one `List<T>` created at the size it needs).

### Command Stream

| Panel | What it shows |
| --- | --- |
| **Suggested actions** | What to do next, from two sources: patterns the gateway has learned, shown with a confidence, and fixed rules about the equipment, shown as **Recommended**. Every entry says why it is there. **Apply** sends the command; **Inspect** selects the node. |
| **Ingestion queue** | Live counters for the FIFO queue and the priority queue: what is waiting, what has been processed, how often an urgent packet overtook the queue, and the average wait for each. |
| **Devices** | Search by label, address, zone or category; filter by state; then hold a valve open or shut, release it, mute a noisy node, or stop every valve in a zone (**Emergency stop**). States and readings are live; the list scrolls inside its card and the search re-runs every two seconds. |
| **Command stream** | Every override sent, newest first, with **Undo** and **Redo**. |
| **Active faults** | One entry per node and fault, with the number of repeat reports the set absorbed. |
| **Timeline** | The selected node's stored readings over one, five or fifteen minutes, or between any two times today (**Custom**), as a chart and a reading log. |

**Simulate critical alert** (top right) pushes a real out-of-range reading through the
real intake and reports what priority it was given and how many routine packets it overtook.

Commands are described by the label the device list shows, such as *Held VALVE-18 open*, rather
than by the MAC address, with the address kept as the fallback for a device that no longer
resolves.

### Network Topology

![Network Topology page with the route from the far end of the mesh traced back to the gateway](screenshots/network-topology.png)

| Panel | What it shows |
| --- | --- |
| **Site plan** | The mesh drawn at each node's position in metres from the gateway (top left). The plan is turned a quarter so the long chain of zones runs across the card instead of up it. Links the routing tree uses are solid, links in range but unused are faint and dashed, and the selected node's route home is picked out. Zones are named; a node names itself once selected. |
| **Route home** | The hops the selected node's readings take to the gateway, with the distance of each, the total transmit power, and what the same node would cost transmitting directly. |
| **Reachability** | A walk from the gateway, breadth first or depth first. It lists anything it cannot account for (off the air, or online but with no relay left), how many nodes in each zone it reached, and the order it reached them in with the depth of each, so the two walks can be compared. |
| **Timeline** | The selected node's stored readings, read from the AVL tree by timestamp range: the last one, five or fifteen minutes or any two times today, as a chart and a reading log. |

Select a node by clicking it on the plan, or choose its MAC address from the picker above
the plan. The summary across the top counts the fleet, what is reachable, what is cut off,
what the routing tree costs, and how much transmit power that saves against every node
talking straight to the gateway.

The simulator takes a node off the air every twenty seconds or so, which shows the mesh heal:
the node goes hollow, anything that relied on it for a relay turns red, its zone's bar under
**Reachability** goes short, and the tree re-forms around what is left.

---

## How it works

```
Browser   SmartX.Client   Blazor WebAssembly console
              |           HTTP for commands and first load, SignalR for live updates
Gateway   SmartX.Api      Minimal API, intake queue, device registry, command dispatcher,
              |           fault tracker, suggestion engine, attachment store, SignalR hub
Shared    SmartX.Core     Domain types, collections, analytics, validation, encryption
```

`SmartX.Core` has no ASP.NET dependency, so the gateway and the WebAssembly client reference
the same assembly: the registration form runs exactly the validator the API runs, and the
console keeps its reading history in the same `RingBuffer<T>` the gateway uses.

### The ingestion path, end to end

1. A device posts to `POST /api/telemetry` (or `/batch`).
2. The endpoint checks the packet straight away (a valid address, a registered node and a
   matching category), so an unusable packet is refused immediately.
3. A usable packet is classified and queued: routine packets into a `Queue<T>`,
   anything out of range into a `PriorityQueue<,>`. The device gets `202 Accepted` with the
   priority it was given and the current queue depth.
4. One background processor drains the intake, urgent first, and for each packet updates the
   registry, appends to the node's timeline and re-evaluates its faults.
5. Faults are reconciled and the command stream is pushed to every console twice a second;
   the telemetry tiles are pushed four times a second, carrying only nodes that changed.
   SignalR lets the server push to connected clients instead of the browser polling for
   changes (Microsoft, 2026).

### Background services

| Service | Interval | Job |
| --- | --- | --- |
| `TelemetrySimulator` | 250 ms | Registers 24 mock nodes, then publishes a batch per tick |
| `TelemetryStreamService` | on arrival | Drains the intake queue and processes each packet |
| `TelemetryBroadcaster` | 250 ms | Pushes the nodes that changed, and any new alerts |
| `CommandStreamService` | 500 ms | Reconciles faults and pushes the command stream |
| `FleetSweepService` | 1 s | Marks silent nodes offline, updates the packet rate, rolls the heatmap |
| `SuggestionSeeder` | once | Replays a sample history into the suggestion engine. Off by default |

A node going quiet produces no packet, so nothing on the ingestion path can notice it. That
is why the sweep and the stream service run on timers: nothing arrives to trigger them, so
they have to check for themselves.

---

## Mesh data structures

Both live in `SmartX.Core`, have no ASP.NET dependency and are unit-tested on their own.

| Structure | Where | What it answers |
| --- | --- | --- |
| `AvlTree<TKey, TValue>` | `Collections/AvlTree.cs` | Which readings fall between two timestamps |
| `MeshGraph` | `Mesh/MeshGraph.cs` | Who can hear whom, what is cut off, and the cheapest way home |
| `MeshLayout` | `Mesh/MeshLayout.cs` | Where each node sits, so distances exist at all |

### AVL tree (`src/SmartX.Core/Collections/AvlTree.cs`)

This one is for historical queries, such as *every moisture reading for this node between
14:00 and 16:00*, without walking through thousands of readings.

A `SortedDictionary` already kept the timeline ordered and inserted in O(log n), so the
insert side was never the problem. Reading a range was. It exposes no way to begin
enumerating at a key, so the old code started at the first point and skipped everything
below the lower bound:

```csharp
foreach (KeyValuePair<DateTimeOffset, TelemetryPoint> entry in _points)
{
    if (entry.Key < fromUtc) continue;     // thrown away
    if (entry.Key > toUtc) break;
    window.Add(entry.Value);
}
```

A one-minute window at the end of a full 3,600-point log therefore cost 3,600 steps to
return its 240 points. The tree descends to the lower bound instead and skips any subtree
that cannot overlap the range:

```csharp
private static void RangeInto(Node? node, TKey from, TKey to, List<KeyValuePair<TKey, TValue>> into)
{
    if (node is null) return;

    int fromCmp = node.Key.CompareTo(from);
    int toCmp = node.Key.CompareTo(to);

    if (fromCmp > 0) RangeInto(node.Left, from, to, into);
    if (fromCmp >= 0 && toCmp <= 0) into.Add(new(node.Key, node.Value));
    if (toCmp < 0) RangeInto(node.Right, from, to, into);
}
```

The two one-sided comparisons are what prune it. Once a node is already at or below the
lower bound its left subtree cannot contain a match, and once it is at or above the upper
bound its right subtree cannot either, so the walk visits the path down to the range plus
the matches themselves: **O(log n + k)** against **O(n)**, where k is what comes back
(Cormen et al., 2022).

**How it scales.** `AvlTreeScalingTests` measures this instead of only asserting it. It
fills a tree with ascending keys, asks for the newest 240 (about a minute of one node's
readings), and counts every comparison the tree makes, using a key type that keeps a tally
so the tree itself needs no extra code. Walking from the first key, as the old
`SortedDictionary` code did, costs at least one comparison per stored key.

| Keys stored | Tree height | Comparisons for the 240-key range | Scan from the first key |
| ---: | ---: | ---: | ---: |
| 3,600 | 12 | 489 | at least 3,600 |
| 100,000 | 17 | 503 | at least 100,000 |
| 1,000,000 | 20 | 507 | at least 1,000,000 |

Almost all of the 500 or so comparisons are the two made at each of the 240 matches. Making
the log nearly 280 times bigger added 18 comparisons, because only the walk down to the range
gets longer. Run `dotnet test --filter AvlTreeScalingTests --logger "console;verbosity=detailed"`
to see the figures.

**Why self-balancing, not a plain BST.** Telemetry arrives stamped in ascending order, which
is the worst case for an unbalanced binary search tree: every insert goes down the
right side and the tree degenerates into a linked list, making a lookup O(n). AVL rotations
hold the height near log2(n) whatever order the keys arrive in, because an AVL tree of
height h always holds at least as many nodes as the hth Fibonacci number (Cormen et al.,
2022). The tests assert the height bound that follows from this rather than a fixed number,
at four different sizes and again while the tree is being emptied:

```csharp
private static double MaxAvlHeight(int count) =>
    count == 0 ? 0 : (1.4405d * Math.Log2(count + 2)) - 0.3277d;
```

At 10,000 ascending keys that bound is about 19. An unbalanced tree on the same input would
be 10,000 deep.

`SensorTimeline` keeps the same public surface it had with a sorted dictionary, so the timeline panel, the
history endpoint and every existing test carried over unchanged.

### Graph, traversals and minimum spanning tree (`src/SmartX.Core/Mesh/`)

The mesh is a graph: radios are vertices, the links they can hold are edges. It is held as
adjacency lists rather than a matrix, because a radio only hears the few neighbours inside
its range and a matrix would spend n² on storing the absences.

**Where the edges come from.** Nodes register with a facility, a zone and a sub-zone but no
coordinates, and without coordinates there is no distance, without distance no link cost,
and without link cost a spanning tree has nothing to minimise. `MeshLayout` derives a
position for each node: zones are laid out in name order along a chain curving away from the
gateway, and each node sits at an offset inside its zone taken from a hash of its MAC, so it
keeps its place as the fleet grows. The distances are chosen so the mesh is connected by
construction but no denser than it needs to be: at most 10 m between two nodes in a zone,
36 m to the next zone along and 27 m from the first zone to the gateway, all inside the 38 m
range, while zones two apart are about 50 m from each other and out of range.

**Why cost is distance squared.** Radio power spreads over the surface of a sphere, so the
power needed to hold a link up grows with the square of its length (Molisch, 2023):

```csharp
public static MeshLink Between(MeshVertex from, MeshVertex to)
{
    double metres = from.Position.DistanceTo(to.Position);
    double hops = metres / ReferenceMetres;      // 10 m costs one unit

    return new MeshLink(from.Id, to.Id, Math.Round(metres, 2), Math.Round(hops * hops, 3));
}
```

Two 20 m hops cost 4 each, 8 together, against one 40 m hop's 16. That is why a mesh relays
readings instead of every node sending straight to the gateway.

Squaring does not change *which* links the spanning tree picks. Prim's algorithm only ever
compares one cost with another, and squaring keeps them in the same order, so the tree over
metres and the tree over metres squared are the same tree. What the squared cost changes is
the power figures: measured in plain metres, two 20 m hops would cost exactly the same as
one 40 m hop and relaying would save nothing. On the simulated 24-node fleet the tree costs
about 22 units against roughly 1,150 for the same nodes each transmitting straight to the
gateway, which the console shows as **saved against a star** (98%). That comparison assumes
every node could reach the gateway directly; most of them are well outside the 38 m range,
so in practice they could not.

**Breadth-first search** answers which devices the gateway can still account for. A queue
reaches every node at one hop before any at two, so the first time a node is seen is by its
shortest path, and the hop counts come out of the walk without extra work. Anything the walk
never reaches is reported: both the radios that are off the air and the live ones whose only
path ran through them, because an operator needs to know about both:

```csharp
foreach (MeshLink link in NeighbourLinks(current, onlineOnly))
{
    string next = link.OtherEnd(current);
    if (hops.ContainsKey(next)) continue;

    hops[next] = hops[current] + 1;
    cameFrom[next] = current;
    queue.Enqueue(next);
}
```

**Depth-first search** reaches the same set down a stack instead of a queue; it is the order
that differs, not the reach, and the console shows both orders side by side with the depth
at which each node was found. The stack is explicit rather than recursive because a mesh is
allowed to be a long chain of relays. A node is only marked when it comes *off* the stack:

```csharp
(string current, string? parent) = stack.Pop();

if (depth.ContainsKey(current)) continue;      // reached already, down another branch

depth[current] = parent is null ? 0 : depth[parent] + 1;
```

Marking it when it goes *on* looks the same but is not depth-first: a node the gateway can
also hear gets claimed by the gateway straight away, before the walk has gone down the
branch that leads to it. `DepthFirstReachesANodeThroughTheBranchItIsWalking` fails on that
version and passes on this one. On the simulated fleet, with every node on the air, the
breadth-first walk is never more than 5 deep, while the depth-first walk runs out along the
chain of zones to a depth of 24.

**Prim's algorithm** builds the routing tree (Cormen et al., 2022). Prim's rather than Kruskal's
because the mesh has one vertex that matters, the gateway every reading is going to, so
the tree comes out already rooted there and a node's route home is just its parent chain.
Each step takes the cheapest link crossing from the settled set to the rest, which a
priority queue finds in O(log E) instead of scanning every candidate, so the whole tree
costs O(E log E) for E links:

```csharp
while (frontier.TryDequeue(out MeshLink? link, out _))
{
    // Both ends settled means this link would close a loop.
    if (settled.Contains(link.FromId) && settled.Contains(link.ToId)) continue;

    string added = settled.Contains(link.FromId) ? link.ToId : link.FromId;

    settled.Add(added);
    cameFrom[added] = link.OtherEnd(added);
    chosen.Add(link);
    total += link.PowerCost;

    foreach (MeshLink next in NeighbourLinks(added, onlineOnly))
    {
        if (!settled.Contains(next.OtherEnd(added))) frontier.Enqueue(next, next.PowerCost);
    }
}
```

`MeshGraphTests.NoOtherSpanningTreeIsCheaper` checks the result against a brute-force search
of every spanning tree on a small graph, which is the only way to show it is the minimum
rather than merely connected.

**What the tree does not do.** A minimum spanning tree minimises the total cost of the links
the network keeps powered, not any one node's path home. A node can therefore be
routed a long way round, because the tree already pays for the links it relays over and a
direct link would be an extra one. On the simulated fleet the far zone's readings make up to
20 hops to reach the gateway, where the fewest possible is 5. Shortest paths per node would
be Dijkstra's algorithm and a different question; the gateway minimises the cost of the whole network with the MST, and the
console reports both the tree's route and what the node would cost direct so the
difference is visible. `TheTreeMinimisesTheWholeNetworkRatherThanEachNodesOwnPath` tests
exactly this.

---

## Command stream data structures

All of these are unit-tested on their own. The ones in `SmartX.Core` have no ASP.NET
dependency.

| Structure | Where | Why this one |
| --- | --- | --- |
| `Queue<T>` for routine packets | `SmartX.Core/Realtime/StreamIntake.cs` | Arrival order is the only order they need, and it is O(1) in and out |
| `PriorityQueue<,>` for urgent packets | `SmartX.Core/Realtime/StreamIntake.cs` | A reading that signals a fault is served before anything routine |
| Two `Stack<T>`s for undo and redo | `SmartX.Core/Commands/CommandUndoStack.cs` | Undo always acts on the most recent command |
| Dictionaries keyed by MAC address | `DeviceRegistry`, `CommandDispatcher`, `HistoryStore` | One lookup per packet, whatever the size of the fleet |
| `SortedDictionary` for the command log | `SmartX.Api/Services/CommandDispatcher.cs` | Kept in time order as it is written, so it is shown newest first without sorting |
| `HashSet<FaultEntry>` for active faults | `SmartX.Core/Faults/ActiveFaultSet.cs` | The same fault reported again is not stored twice |
| Counts of which action followed which | `SmartX.Core/Intelligence/SuggestionEngine.cs` | Learns what an operator usually does after a given fault |

**Queues.** Both are needed rather than one. `PriorityQueue<TElement,TPriority>` is a
min-heap with no first-in-first-out guarantee between equal priorities (Microsoft, 2025b),
so routine packets keep their own `Queue<T>`, and `TryDequeue` always empties the urgent
queue first. `TelemetryIntake.Classify` decides which queue a packet goes into:

| Reading | Priority |
| --- | --- |
| Moisture at or below 20% | **Critical**: a dry bed is an emergency whatever its statistics say |
| 5σ or more from the node's baseline, or 3σ while already critical | **Critical** |
| 3σ or more from the baseline | **Elevated** |
| Anything else, including valves opening or shutting and unknown nodes | Normal |

The routine queue is bounded at 8,192 and drops its oldest packet if the gateway falls
behind; urgent packets are never dropped.

**Stack.** Each record keeps what every device it touched looked like before, so undoing
"shut down this zone" puts back the valves that were already shut instead of opening all of
them. A new command clears the redo stack, and depth is capped at 100. If a device has been
removed since, the rest of the command is still undone and the log says how many could not
be.

**Dictionaries.** `MacAddress` is a struct packed into a `ulong` with
`IEquatable<MacAddress>`, so a lookup hashes the number instead of allocating a string.

**Sorted dictionary.** Inserts and lookups are O(log n) (Microsoft, 2025c). The sensor
timeline used one too until it moved onto the AVL tree, because a sorted dictionary
cannot start a walk partway through.

**Set.** `FaultEntry` is equal on the node and the kind of fault only, and a set cannot hold
the same element twice (Microsoft, 2025a). A repeated report is rejected by `Add`, so the
original start time is kept and the repeat is counted instead of shown.

**Suggestions.** When one action follows another within three minutes, the pair is counted,
and confidence is `count(A→B) / count(A)`. A pair has to be seen twice before it is offered.
Candidates come from what just happened, what happened before it and any fault standing
now, and a bounded min-heap keeps the best three without sorting them all. Because a new
gateway has nothing learned yet, `FleetAdvisor` adds rules about the equipment: a moisture
probe reading too dry offers the valve in its zone if that valve is online and not already
held open, and anything else that is faulting is offered for a closer look. Learned
suggestions show a percentage; rules show **Recommended**, since they are not counted from
anything.

---

## Trying the data structures by hand

Run these against a gateway started with `dotnet run --project src/SmartX.Api` (port 5266),
or change the port to 8080 for Docker. The `curl` examples are for **Git Bash**. In
PowerShell, sign in as shown below and pass `-WebSession $s` to `Invoke-RestMethod` for the
other calls.

Sign in first with your Firebase operator account. Git Bash:

```bash
curl -c cookies.txt -H "Content-Type: application/json" -d '{"email":"you@example.com","password":"your-password"}' http://localhost:5266/api/auth/signin
```

PowerShell:

```powershell
$body = @{ email = "you@example.com"; password = "your-password" } | ConvertTo-Json
Invoke-RestMethod -Uri http://localhost:5266/api/auth/signin -Method Post `
    -ContentType "application/json" -Body $body -SessionVariable s
```

### 1. Simulate a high-priority alert

On **Command Stream**, press **Simulate critical alert**. The banner says what priority the
packet was given and how many routine packets it overtook, and **Overtook the queue** goes
up in the **Ingestion queue** panel. Over HTTP:

```bash
curl -b cookies.txt -X POST http://localhost:5266/api/stream/simulate/critical
```

The reply includes `"priority": "Critical"` and how many packets it was queued ahead of. Add
`?mac=...` to aim it at one node, or `?value=...` to choose the reading.

### 2. Watch the priority queue beat the FIFO queue

```bash
curl -b cookies.txt http://localhost:5266/api/stream/snapshot
```

In `intake`, `averageUrgentWaitMs` should be a fraction of `averageWaitMs`, and
`bypassCount` counts only the urgent packets that actually overtook something. For a visible
backlog, set `"SimulatedNodeCount": 200` and `"SimulatorTickMs": 50` in `appsettings.json`
and restart: `standardDepth` climbs while `urgentDepth` stays near zero.

### 3. Dictionary lookups

```bash
curl -b cookies.txt http://localhost:5266/api/sensors
```

```bash
curl -b cookies.txt http://localhost:5266/api/sensors/<MAC>
```

Copy a `macAddress` from the first call; simulated nodes start with `02:CF:12`. The second
call is one hash lookup whatever the size of the fleet, and the same key finds the node's
timeline and any override on it. The search behind **Devices** is:

```bash
curl -b cookies.txt "http://localhost:5266/api/stream/devices?q=SOIL&state=alerting"
```

### 4. Ordered history: the AVL tree and the sorted dictionary

```bash
curl -b cookies.txt "http://localhost:5266/api/stream/devices/<MAC>/history?maxPoints=20"
```

The `points` come back oldest first with no sorting step, because the log is kept in
timestamp order as it is written. Without `from` and `to` it covers the last five minutes;
add them in UTC (for example `&from=2026-11-11T14:00:00Z`) to ask the AVL tree for any range
inside the node's latest 3,600 readings. In the console, **Timeline** shows the last one,
five or fifteen minutes, or **Custom** lists the readings between two times today, thinned
to 240 like the chart when the range holds more.

The command log is the `SortedDictionary`, read newest first without a sort:

```bash
curl -b cookies.txt "http://localhost:5266/api/commands?take=10"
```

### 5. Set: duplicate alerts collapse

The simulator takes a node off the air for 14 to 25 seconds at a time, longer than the
12-second offline window. In **Active faults** the node appears once, and its repeat count
climbs on every sweep that finds it still gone. The snapshot shows the same figures as
`faults` and `suppressedDuplicateAlerts`.

### 6. Stack: undo a manual override

In **Devices**, filter the category to **Actuator**, press **Open** on a valve, then
**Undo**; the undo appears in the log as its own entry. A better test: hold one valve open,
press **Shut down every valve in this zone**, then **Undo**. The held valve goes
back to being held open and the others go back to no override, instead of all being opened.
Over HTTP, with `<VALVE-MAC>` taken from the device list:

```bash
curl -b cookies.txt -H "Content-Type: application/json" -d '{"macAddress":"<VALVE-MAC>","zone":null,"kind":"OpenValve","note":null}' http://localhost:5266/api/commands
```

```bash
curl -b cookies.txt -X POST http://localhost:5266/api/commands/undo
```

### 7. The suggestion engine

The rules answer about faults standing right now: a moisture probe reading too dry offers
the valve in its zone, marked **Recommended** with the reason beside it. The simulator
faults a node about every ten seconds, so entries come and go on their own. One **Simulate
critical alert** only moves a probe to *Warning*, because the health monitor waits for three
bad readings in a row before it calls a node critical.

To teach the learned half, do this twice, about a minute apart:

1. Select a moisture probe in **Devices** and press **Simulate critical alert**.
2. Press **Open** on a valve, then **Release** on the same valve, so the next **Open** is a
   real change and gets recorded.

The third alert on that probe brings up opening that valve as a learned suggestion, with
its confidence and how often the pair was seen. Setting `"SeedSuggestionHistory": true`
replays a sample history at start-up instead.

### 8. Import a device list

On **Sensor Data Ingestion** → **Register**, choose `docs/sample-device-list.txt`. Its six
devices are registered straight away and start reporting within seconds, because the
simulator picks up new nodes. A broken line is reported with its line number and the rest
still load. Over HTTP:

```bash
curl -b cookies.txt -H "Content-Type: text/plain" --data-binary @docs/sample-device-list.txt http://localhost:5266/api/sensors/import
```

### 9. Check that navigation keeps its state

Open Developer Tools (**F12**), go to **Network**, filter on `snapshot`, tick **Preserve log**
and reload. Then click between **Sensor Data Ingestion** and **Command Stream** a few times.
`api/fleet/snapshot` and `api/stream/snapshot` each appear once, because the fleet and the
command stream are kept for the life of the app and live updates arrive over SignalR. The
**Devices** search (every two seconds) and the mesh (every five) are refreshed on purpose.

### 10. The spanning tree against a star

On **Network Topology**, **Mesh power** is what the routing tree costs and **Saved against a
star** compares it with every node transmitting straight to the gateway: about 22 units
against roughly 1,150 with every node on the air. A node in **Substation A** takes as many
as 20 hops, while one in **Cold Store** reaches the gateway in one to three.
Compare a route's hop count with the depth the breadth-first walk gives the same node: the
walk shows the fewest hops possible, and the tree's route is often longer.

### 11. Watch the mesh heal

Leave the topology page open. Every twenty seconds or so the simulator silences a node, and
once the sweep marks it offline it goes hollow, any node with no other way home turns red
and is listed under **Reachability**, its zone's bar goes short, and the tree re-forms.
Switching to **Depth first** reaches the same radios in a different order and at different
depths.

---

## API reference

JSON with camelCase names; enums are sent as names. Everything needs an operator session
unless stated.

### The mesh

| Method | Route | Notes |
| --- | --- | --- |
| `GET` | `/api/mesh` | Every node with its position, the links between them, and which of those the spanning tree uses. Also the tree's power cost, what a star would cost, and anything the gateway cannot reach |
| `GET` | `/api/mesh/reach?strategy=bfs\|dfs` | Walks the mesh from the gateway and reports what it visited in order with the depth of each, what it could not reach and which nodes are off the air |
| `GET` | `/api/mesh/route/{mac}` | The hops that node's telemetry takes to the gateway, with the distance and power of each |

A node's stored readings over a time range are on the stream route below,
`GET /api/stream/devices/{mac}/history?from=&to=`, which is the AVL tree's range query.

### Commands and the stream

| Method | Route | Notes |
| --- | --- | --- |
| `POST` | `/api/commands` | `{ macAddress, zone, kind, note }`. `kind` is `OpenValve`, `CloseValve`, `ReleaseValve`, `MuteAlerts`, `UnmuteAlerts` or `ShutDownZone` |
| `POST` | `/api/commands/suggested` | The same, and tells the engine its advice was taken |
| `POST` | `/api/commands/undo` | Puts the most recent command back |
| `POST` | `/api/commands/redo` | Reapplies the command last undone |
| `GET` | `/api/commands?take=25` | The command log, newest first |
| `GET` | `/api/commands/stack` | What undo and redo would do next |
| `GET` | `/api/stream/snapshot` | Log, queue counters, faults and suggestions: everything the page shows |
| `GET` | `/api/stream/devices?q=&category=&state=&take=` | Search; `state` is `alerting`, `critical`, `offline`, `overridden` or `healthy` |
| `GET` | `/api/stream/devices/{mac}/history?from=&to=&maxPoints=` | A node's readings in timestamp order |
| `POST` | `/api/stream/simulate/critical?mac=&value=` | Pushes an out-of-range reading through the intake |
| Hub | `/hubs/telemetry` | SignalR. `Telemetry` four times a second, `CommandStream` twice |

### Ingestion and the fleet

| Method | Route | Notes |
| --- | --- | --- |
| `POST` | `/api/auth/signin` \| `/signout` | Session cookie in, session cookie out |
| `GET` | `/api/auth/session` | Who is signed in |
| `GET` | `/api/sensors` \| `/api/sensors/{mac}` | Registered nodes |
| `POST` | `/api/sensors` | Register a node (operator or device) |
| `POST` | `/api/sensors/import` | Registers every device in an uploaded `.txt` list, one per line |
| `DELETE` | `/api/sensors/{mac}` | Remove a node |
| `POST` | `/api/telemetry` \| `/batch` | Queue readings; answers with the priority given |
| `POST` | `/api/telemetry/flush` | Moves the jagged staging buffer into a pre-sized `List<T>` |
| `GET` | `/api/fleet/snapshot` | Nodes, alerts, statistics, zones, activity grid |
| `POST` | `/api/alerts/{id}/acknowledge` | Mark an alert seen |
| `DELETE` | `/api/alerts/acknowledged` | Clear every alert already acknowledged |
| `GET`/`POST` | `/api/sensors/{mac}/attachments` | List and upload, encrypted on arrival |
| `GET` | `/api/attachments/{id}` | Verify, decrypt and download |
| `GET`/`POST` | `/api/topology` \| `/validate` | The deployment tree and its recursive validation |
| `GET` | `/api/gateway/health` | Anonymous; used by the container health check |
| `GET` | `/openapi/v1.json` | Development only |

---

## C# language concepts

| Concept | Where |
| --- | --- |
| **Generics** | `TelemetryPacket<T>` with `where T : struct`, so a reading is stored inline rather than boxed. `RingBuffer<T>`, `TelemetryBatchBuffer<T>` and `StreamIntake<T>` are generic for the same reason |
| **Operator overloading** | `MeterReading` overloads `+`, `-` and the comparisons; the registry sums every live meter with `+=` to produce **Total draw**. `MacAddress` overloads `==`, `!=` and the ordering operators |
| **Jagged arrays** | `TelemetryBatchBuffer<T>` stages readings in `TelemetryPacket<T>[][]`, each row sized to its own batch; the **Staging** tab shows the slots a rectangular array would have needed and the saving |
| **Rectangular arrays** | `ZoneActivityGrid` holds packets per zone per time bucket in `int[,]` |
| **Arrays into `List<T>`** | `Flush()` copies every staged row into one list created at its final capacity |
| **Recursion** | `ZoneValidator` walks the deployment tree, with a depth limit checked before descending and cycles tracked by reference |
| **Custom collection** | `RingBuffer<T>`, a fixed-capacity circular buffer used on both the gateway and the client |
| **File upload and encryption** | Multipart streaming into AES-256-CBC with an HMAC-SHA256 tag checked before any plaintext is produced |

---

## Continuous integration

`.github/workflows/ci.yml` runs on every push and pull request to `main`: restore, build in
Release with warnings as errors, test, publish, and a check that the published `index.html`
only references assets that exist.

---

## Project layout

```
src/
├── SmartX.Core/            Shared library, no ASP.NET dependency
│   ├── Analytics/          WelfordAccumulator, NodeHealthMonitor
│   ├── Collections/        RingBuffer<T>, TelemetryBatchBuffer<T>, ZoneActivityGrid,
│   │                       AvlTree<TKey, TValue>
│   ├── Commands/           Command model and the undo stack
│   ├── Contracts/          Request and response records, validators
│   ├── Faults/             ActiveFaultSet
│   ├── History/            SensorTimeline, held in the AVL tree
│   ├── Intelligence/       SuggestionEngine, operator actions
│   ├── Mesh/               MeshGraph, MeshLayout, the mesh model
│   ├── Realtime/           StreamIntake: queue plus priority queue
│   ├── Security/           StreamingFileCipher
│   ├── Telemetry/          MacAddress, TelemetryPacket<T>, MeterReading
│   └── Topology/           DeploymentNode, ZoneValidator
├── SmartX.Api/             Minimal API gateway; also hosts the client
│   ├── Endpoints/          Auth, sensors, telemetry, attachments, topology, commands,
│   │                       stream, mesh
│   ├── Hubs/               TelemetryHub
│   ├── Security/           Authentication, policies, rate limiting
│   └── Services/           Registry, intake, dispatcher, faults, suggestions, rules,
│                           simulator, mesh topology
└── SmartX.Client/          Blazor WebAssembly console
    ├── Components/         Tiles, sparkline, panels, command log, timeline, site plan
    ├── Pages/              Home, Ingestion, CommandStream, NetworkTopology, Login
    └── Services/           API client, SignalR connection, shared state
tests/
└── SmartX.Core.Tests/      xUnit tests for the library and the gateway services
docs/
├── technical-guide.md      This guide
├── sample-device-list.txt  A device list to try the import with
├── dashboard-rationale.md  Why the console is laid out as it is
├── accessibility.md        Contrast measurements and the audit behind them
└── screenshots/            The pages as they look in this build
```

---

## Known limitations

- **State is held in memory.** Restarting clears registered nodes, readings, alerts,
  commands, faults and sessions. Encrypted files stay on disk, but the list of attachments
  does not, so earlier uploads cannot be listed after a restart.
- **History covers about fifteen minutes per node.** Each node's timeline keeps its latest
  3,600 readings, fifteen minutes at the simulator's four a second, so a range such as
  14:00 to 16:00 only returns the part still held. A real deployment would raise the cap or
  move older readings into a time-series store and query that the same way.
- **Learned suggestions need a history.** On a fresh gateway the panel shows rules only,
  until an operator has repeated something a couple of times. A sample history can be
  replayed at start-up with `SeedSuggestionHistory`, which is off by default.
- **Baselines absorb lasting faults:** every reading, abnormal ones included, is folded into
  the node's running mean, so a node stuck at a wrong value eventually reads as normal.
- **Actuators are checked for liveness only,** not for unusual values, in both the health
  monitor and the intake.
- **Undo depth is 100 commands** and the log keeps 200 entries.
- **Only the routine queue is bounded.** It sheds its oldest packet at 8,192 so the
  gateway cannot run out of memory, and urgent packets are never shed. The urgent queue
  itself has no ceiling, so a fault affecting the whole fleet at once would grow it.
- **Node positions are derived, not surveyed.** Registration captures a zone but no
  coordinates, so the site plan places each node from its zone and a hash of its MAC. The
  layout is stable and the distances are consistent, but they are not where the hardware
  physically is. Real coordinates, or signal strength reported by the radios, would
  replace the derived ones without changing the graph above them.
- **The mesh graph is rebuilt per request.** Pairing every radio with every other is
  O(n²), which is a few hundred checks for this fleet but would need the comparison
  narrowed to nearby nodes before it reached thousands.
- **Routes along the tree can be long.** The spanning tree keeps the total power down, not
  the hop count, so the far zone's readings relay up to 20 times where 5 hops would do.
  Every hop adds delay and another radio that can fail, so a real deployment would cap the
  depth or route time-critical alerts by shortest path instead.

---

## Troubleshooting

| Problem | Fix |
| --- | --- |
| Build stops with "exceeds the OS max path limit" | Clone somewhere short, such as `C:\src`. |
| "An Application Control policy has blocked this file" (0x800711C7) | Windows Smart App Control is blocking freshly built, unsigned assemblies. Run the gateway in Docker, or on a machine without it enforced. |
| Port 5266 in use | `dotnet run --project src/SmartX.Api --urls http://localhost:5300` |
| No nodes appear | `Gateway:EnableSimulator` is `false`, or `SimulatedNodeCount` is `0`. |
| No node ever shows offline | Lower `Gateway:DisconnectAfterSeconds` to `5`. |
| **Suggested actions** says nothing needs attention | Nothing is faulting at that moment. The rules answer about standing faults, and the simulator causes one every ten seconds or so, so give it a few seconds. |
| Undo says there is nothing to undo | A command that changed nothing is not recorded, so repeating one leaves the stack where it was. |
| Live updates stop after a restart | The session ended with the gateway. Reload and sign in. |
| The page looks unstyled or out of date after pulling changes | The browser kept an old `app.css`. Reload with **Ctrl+F5**; the gateway now tells browsers to check for a newer copy on each load. |

---

## References

Cormen, T.H., Leiserson, C.E., Rivest, R.L. and Stein, C. 2022. *Introduction to
Algorithms*. 4th ed. Cambridge, MA: MIT Press.

Microsoft. 2025a. *HashSet\<T\> Class (System.Collections.Generic)*. [Online]. Available at:
https://learn.microsoft.com/en-us/dotnet/api/system.collections.generic.hashset-1
[Accessed 01 October 2026].

Microsoft. 2025b. *PriorityQueue\<TElement,TPriority\> Class (System.Collections.Generic)*.
[Online]. Available at:
https://learn.microsoft.com/en-us/dotnet/api/system.collections.generic.priorityqueue-2
[Accessed 01 October 2026].

Microsoft. 2025c. *SortedDictionary\<TKey,TValue\> Class (System.Collections.Generic)*.
[Online]. Available at:
https://learn.microsoft.com/en-us/dotnet/api/system.collections.generic.sorteddictionary-2
[Accessed 01 October 2026].

Microsoft. 2026. *Overview of ASP.NET Core SignalR*. [Online]. Available at:
https://learn.microsoft.com/en-us/aspnet/core/signalr/introduction
[Accessed 01 October 2026].

Molisch, A.F. 2023. *Wireless Communications: From Fundamentals to Beyond 5G*. 3rd ed.
Hoboken, NJ: Wiley-IEEE Press.

NIST. 2025. *Digital Identity Guidelines: Authentication and Authenticator Management*. NIST
Special Publication 800-63B-4. Gaithersburg: National Institute of Standards and Technology.
[Online]. Available at: https://csrc.nist.gov/pubs/sp/800/63/b/4/final
[Accessed 01 October 2026].
