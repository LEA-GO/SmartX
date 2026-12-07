# Smart-X IoT Mesh Gateway

[![build-and-test](https://github.com/LEA-GO/smartx-iot-gateway/actions/workflows/ci.yml/badge.svg)](https://github.com/LEA-GO/smartx-iot-gateway/actions/workflows/ci.yml)

Smart-X is a .NET 10 IoT gateway for a mesh network of sensor and valve nodes. An ASP.NET Core Minimal API takes in telemetry and compares each reading with that node's own baseline. It tracks faults and carries out operator commands. A Blazor WebAssembly console shows the whole fleet live over SignalR, including a site plan of the mesh with the route each node's readings take back to the gateway.

A built-in simulator registers 24 nodes and streams readings, so the system runs without any sensor hardware.

![The overview page of the Smart-X console](docs/screenshots/overview.png)

## Highlights

- **Telemetry ingestion.** Nodes register with a device key and stream readings. Readings are checked against a per-node baseline (Welford running statistics) with health hysteresis, so a node does not flap between states. Uploaded files are encrypted with AES-256-CBC, and an HMAC-SHA256 tag is checked before any plaintext is produced.
- **Real-time command stream.** A priority intake queue lets urgent packets overtake routine ones. Commands support undo and redo through a command stack, and a set collapses repeated fault reports. A suggestion engine learns which command usually follows which fault, alongside fixed rules about the equipment.
- **Mesh routing.** Nodes form a graph of links inside radio range. Breadth-first and depth-first walks report what the gateway can reach. A minimum spanning tree picks the relay links that minimise total transmit power, and the mesh heals around nodes that drop off the air.
- **Time-range history.** Each node's readings are stored in a self-balancing AVL tree, so the console can query any time window without scanning everything.
- **Security.** Operators sign in through Firebase Authentication, so the gateway stores no passwords. Sessions use `HttpOnly`, `SameSite=Strict` cookies that are kept only as SHA-256 digests, and sign-in is rate-limited per IP address.
- **Quality.** 364 xUnit test cases, a GitHub Actions pipeline that builds with warnings as errors, tests and publishes, a multi-stage Docker image that runs as a non-root user with a health check, and a documented colour-contrast audit of both themes.

## Tech Stack

| Area | Technologies |
| --- | --- |
| Language and runtime | C# and .NET 10 |
| Backend | ASP.NET Core Minimal API, SignalR, hosted background services |
| Frontend | Blazor WebAssembly, served by the same host |
| Authentication | Firebase Authentication, cookie sessions |
| Testing and delivery | xUnit, GitHub Actions, Docker |

## Screenshots

| Command stream after a simulated critical alert | Network topology with a node's route home |
| --- | --- |
| ![The command stream page with suggestions, the intake queue and the command log](docs/screenshots/command-stream.png) | ![The network topology site plan with a route traced back to the gateway](docs/screenshots/network-topology.png) |

## Getting Started

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet run --project src/SmartX.Api
```

Open <http://localhost:5266>. The API serves the Blazor console itself, so there is only one process to start. You can also open `SmartX.slnx` in Visual Studio 2026 and press F5.

To run it in Docker without the SDK:

```bash
docker compose up --build
```

Then open <http://localhost:8080>.

**Sign-in:** operators authenticate with Firebase, and this public repository ships without a Firebase project. To sign in, create a free Firebase project with Email/Password sign-in, add a user, and pass its project ID and web API key to the gateway. The [technical guide](docs/technical-guide.md#authentication) has the three steps. Without them, the gateway and the simulator still run.

## Tests

```bash
dotnet test
```

The tests cover the AVL tree, the mesh graph and spanning tree, the intake queue, the command stack and dispatcher, the fault set, the suggestion engine, the device-list import and more.

## Documentation

- [Technical guide](docs/technical-guide.md): configuration, authentication, how the ingestion path works, the data structures and why each was chosen, an API reference, worked examples to try by hand, and known limitations.
- [Dashboard rationale](docs/dashboard-rationale.md): why the console is laid out as it is.
- [Accessibility](docs/accessibility.md): contrast measurements for the light and dark themes.

## Author

Designed and built by Leago Tema.
