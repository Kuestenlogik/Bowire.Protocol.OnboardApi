# The onboardapi protocol plugin

The plugin puts the interfaces of an onboardapi DDS domain into the Bowire workbench. It runs on **your own copy** of the onboardapi .NET runtime; see the README's licensing section.

## Configuration

Everything comes from configuration under `Bowire:Plugins:OnboardApi` (an `appsettings.json`, environment variables such as `Bowire__Plugins__OnboardApi__RuntimePath`, or any other configuration source of the host).

| Key | Meaning |
|---|---|
| `RuntimePath` | The `onboardapidotnet` `.nupkg`, or the folder it was extracted to. A package is extracted once under `%LOCALAPPDATA%/Bowire/onboardapi/<hash>`. The native libraries for this platform (`runtimes/<rid>/native`) are loaded from there. |
| `Connections:N:Name` | The connection's name; the workbench reaches it as `onboardapi://<name>`. |
| `Connections:N:DomainId` | The DDS domain. Network settings beyond the domain go through `CYCLONEDDS_URI`, as the runtime documents. When `CYCLONEDDS_URI` is not set, the plugin sets it to `<Tracing><OutputFile>stderr</OutputFile></Tracing>` before the runtime loads, so CycloneDDS logs to standard error and never into the standard output of `bowire mcp serve` over stdio; everything else keeps CycloneDDS's defaults. A configuration of your own should do the same. |
| `Connections:N:AllowSend` | Off by default. Without it every send is refused, naming this key. Every send writes an audit line (EventId 4100); a refused or failed attempt writes one with its reason (4105). Neither carries the payload. |
| `Connections:N:TrustedNetwork` | Mark the connection's network as isolated. Sending without it is reported by the security check `ONBOARDAPI-SEND-UNTRUSTED` (critical): DDS carries no authentication here, so anyone on the segment can send too. |
| `Connections:N:ReachabilityIntervalMs` | How often the control panel's reachability watch looks at DDS discovery, in milliseconds. Absent or `0`: one look when the panel opens and one at each Take control. |
| `Connections:N:DiscoverySettleMs` | How long after the plugin's discovery session opens an empty result reads as unknown rather than unreachable, in milliseconds. DDS needs a moment to see a domain; absent or `0` reads an empty result as unreachable at once. |
| `Connections:N:Endpoints:M:Interface` | An interface of the runtime, e.g. `HidJoystick`. |
| `Connections:N:Endpoints:M:InstanceName` | The instance name the endpoint is created with. |
| `Connections:N:Endpoints:M:Role` | `Client` or `Service`: Bowire's own role on that interface. |
| `Connections:N:Endpoints:M:FreshStreams:K` | `Message`, `TimestampPath`, `ToleranceMs` (default 0): a stream of that message starts with its first current sample. Samples whose time at `TimestampPath` lies more than the tolerance before the subscription are left out until the first current one; after that every sample passes, and so does one whose time cannot be read. The time is seconds and nanoseconds (an object or list, in order), seconds, or ISO 8601 text. An entry without a message or path is a configuration problem and is left out. |

When the runtime is missing or cannot be loaded, the plugin stays quiet and the protocol's description says why, naming `RuntimePath`; a runtime that does not load is logged as an error (EventId 4106). The natives are found as `<name>`, `<name>.dll`, or as a shared object with or without `lib` and with or without a version (`libddsc.so.0`), the shortest version first. A package that cannot be extracted leaves no half-extracted folder behind.

## Roles and messages

The direction of a message follows the documented prefixes:

| Direction | Prefixes |
|---|---|
| client → service | `Cmd`, `Config`, `Notify`, `Request` |
| service → client | `Report`, `Event`, `Response`, `Stream` (`Stream` is best-effort) |

An endpoint offers what its role sends as a method with a form, and what it receives as a stream. To send a service's report (a joystick's `ReportAxis`), Bowire takes the **service** role; to send a command to a camera, the **client** role. An interface configured in both roles appears twice; the service side is named `<Interface> (service)`.

- An interface that extends another (MultiMount extends KinematicChain) lists the inherited messages too.
- The runtime's list classes are repeated fields in the form.
- A send has no reply; its result is `{}`. What comes back arrives on a stream.
- Each stream buffers 256 messages and drops the oldest when the reader falls behind.
- A channel sends message after message through the same guard and log as a single send. A message it cannot read (bad JSON, an explicit `null` for a parameter, a value a runtime type or its property setter refuses) is answered as invalid input naming the parameter, and the channel goes on.
- A name with underscores keeps the runtime's spelling; the form's spelling of it (`Key_axis` sent as `KeyAxis`) is taken too.
- A callback class the plugin cannot subclass faithfully is refused by name: a message with a `ref`, `out` or pointer parameter, two messages of one name, or a public abstract member that is no message.
- An endpoint that is disposed refuses sends and subscriptions at once; a send never runs on a disposed endpoint.

Endpoints are created on first use and disposed with the plugin; the runtime's clients and services are `IDisposable`.

### When a send is not made

Every refusal happens before an endpoint is created, so nothing reaches the runtime. The plugin reports it in Bowire's own failure kinds (Bowire 2.14 or later):

| Cause | Failure | gRPC status (reason) | Details |
|---|---|---|---|
| `AllowSend` off, the runtime not loaded, a message the configured role does not send | Refused | `FAILED_PRECONDITION` (`REFUSED`) | `connection`, and `setting` or `role` naming what to change |
| JSON that does not fit the form, an unknown connection, endpoint or message | InvalidInput | `INVALID_ARGUMENT` (`INVALID_INPUT`) | `connection` where one is known |

On a channel both answer the one message with `sendRejected`; the channel stays open for the next one.

## Discovery

The services come from the runtime's interfaces (the catalogue) and your endpoints. The plugin does not list the participants on a domain as services (#3).

### Reachability

The control panel refuses Take control while the target is unreachable and greys out interfaces that have no connection (Bowire#1215). The plugin answers from the runtime's DDS discovery (`ddkit_actors_SessionFactory`), which sends nothing on the domain: it reads what the participants announce to each other anyway.

- An endpoint is there when its counterpart with the same instance name is: the clients of an interface Bowire serves (`Role: Service`), the service of an interface Bowire is a client of (`Role: Client`).
- The target is reachable when any endpoint of the connection is there, and unreachable when none is.
- Without a loaded runtime, or for a server URL no connection is configured for, everything reads unreachable with that reason. A runtime without the discovery types reads unknown; the panel then allows Take control as before.
- The plugin opens one discovery session per domain when the runtime loads and keeps it until Bowire stops, so discovery has seen the domain by the time the panel asks. Within `DiscoverySettleMs` after it opened, an empty result reads unknown.
- With `ReachabilityIntervalMs` the panel's watch looks again at that interval and reports only changes; a participant that left is gone from discovery once its DDS lease has run out (about 10 seconds with the runtime's defaults).

## Control panel presets

Bowire's control panel (Bowire 2.16 or later) lists the presets this plugin offers. They come from configuration under `Bowire:Plugins:OnboardApi:ControlPresets`, one entry per preset, in the shape of Bowire's control panel ([Bowire's control panel architecture](https://github.com/Kuestenlogik/Bowire/blob/main/docs/architecture/control-panel.md)):

| Key | Meaning |
|---|---|
| `ControlPresets:N:Id`, `DisplayName` | The preset and what the panel calls it. |
| `ControlPresets:N:Elements:M` | `Id`, `Kind` (`stick_spring`, `stick_hold`, `lever`, `stepper`, `toggle`, `button`, `readout`, `gauge`, `dial`, `lamp`, or an extension's kind such as `kuestenlogik.altimeter`: a name with a dot), `Label`, and for a lever `Orientation`, `Centered`, `Springs`. `Group` names the framed, titled section of the deck it sits in, and `Row` and `Column` its place there, each from 1; without them the element follows in list order (Bowire 2.17 or later). A row or column that is no whole number from 1 is a configuration problem and leaves the element out. A map's `Guidance` lets Bowire fly a route on stick input (Bowire 2.17 or later): `Forward`, `Yaw`, and where wanted `Lateral` and `Vertical`, each an `Input` (`<element>.x`/`.y`) with `Invert`; `FullSpeedMps`, `FullYawDegPerS`, `FullClimbMps` (with `Vertical`), `SpeedLimitMps`, `ArrivalToleranceM`, `SlowdownM`, `YawFullAtDeg`. A number that is no number is a configuration problem and leaves the map without guidance. Guidance is for a target that takes only stick input; where the map has a `Mission` too, Bowire hands the route to the target instead. |
| `ControlPresets:N:Bindings:M` | `Id`, `Input` (`<element>.x`/`.y` for a stick), `Service`, `Method`, `Template` (the request as JSON), `ValuePath`, `Min`, `Max`, `Neutral`, `DeadMan`, `TargetKeyPath`. `Choices` (Bowire 2.19 or later) lists texts to send instead of the number, such as a camera's channel names: the input's value is then an index into the list, `Min`, `Max` and `Neutral` are whole indices within it, and the chosen text is written at `ValuePath`. On a video element the panel shows one button per choice. A range outside the indices is a configuration problem and leaves the binding out. |
| `ControlPresets:N:Feeds:M` | `Id`, `Element`, `Value` (which value of an instrument it fills, such as `roll`; none for the panel's own displays), `Service`, `Method` (a stream), `Request`, `ValuePath` (`[n]` for a list entry), `Derive` (`rate`, `ground_speed` or `course`), `LongitudePath` (with `ground_speed` or `course`, whose `ValuePath` is the latitude), `TimePath` (when the sample was taken, seconds and nanoseconds or ISO text; without it a derived value uses the time it arrived), `Min`, `Max`, `Unit`, `Match`. |
| `ControlPresets:N:Elements:M:Mission` | For a map: how the target takes the drawn route as a mission and flies it itself (Bowire 2.17, Bowire#1208). `Store`, `Perform` and `Abort` each with `Service`, `Method` and `Template`; `WaypointsPath` (the list in the store template the waypoints go into), `WaypointTemplate` (one waypoint as JSON), `LatitudePath`, `LongitudePath`, `AltitudePath` (in the waypoint template; without an altitude path the template's stays); `Status` (`Service`, `Method` of a stream, `ValuePath` of the active waypoint from 0, `Match`), `StatePath` (the target's state in a status message), `DoneStates`, `StoppedStates`, `ContinuesWithoutOperator`. A mission that cannot be used is left out whole and named; the map keeps its route. |
| `ControlPresets:N:Gamepad:M` | `Input`, `Source` (`axis` or `button`), `Index`, `Invert`, `Step`. |

A setting that cannot be read leaves its entry out. So do an element of an unknown kind, a feed that does not fit its element (an instrument without `Value`, a display with one, a derivation the panel does not know, a ground speed without `LongitudePath`), and a binding or feed whose service and method no configured connection offers. Which extensions are loaded is the host's to say: an element of an extension's kind that the host lacks still comes through, and the panel shows it as missing. Each is named with its full key in the log and in the protocol's description.

Every bound value field is marked `control.axis` for the workbench's semantics, from the presets themselves: `ReportAxis` `$.Value` and `ConfigZoomLevel` `$.Level` with the sample.

The sample carries two presets for the twin:

- **drone:** flight sticks with pitch and roll on the left (forward and lateral, axes 1 and 0) and lift and yaw on the right (axes 3 and 2), the gimbal on a third stick (axes 4 and 5, a third of their range, so it turns gently), buttons that turn the gimbal to the drone's left, front, right or back and tilt it level, 30°, 60° or straight down (`MultiMount/NotifyAxisRotations` with one axis each, so a direction keeps the tilt and a tilt keeps the direction; the controller's Y button turns it to the front; these buttons need Bowire 2.17), zoom as a stepper 0–7 without a dead man, and a row of flight instruments from Bowire's `Kuestenlogik.Bowire.Control.Instruments`. The altimeter shows the altitude from `CoordinateFrame/ReportPositions`; the vertical speed indicator, the heading indicator and the speed indicator derive the climb rate, course and ground speed from the same positions. The attitude indicator reads roll and pitch from `CoordinateFrame/ReportAttitudes`, in degrees; the twin reports no attitudes, so on the twin it shows its off flag. The positions carry their sending time (`PositionList[0].Timestamp[0]`, Unix seconds and nanoseconds), which the derived values use and which leaves a stale position out when a stream starts. A map shows the drone from the same positions, its heading the derived course, with two minutes of track (`Bowire:MapTrackSeconds`); the map element comes with Bowire 2.17's `Kuestenlogik.Bowire.Map`, and an older Bowire shows it as missing. A controller's sticks fly it, and the d-pad zooms. A route drawn on the map is flown by the twin itself as a MissionCtrl mission: stored with `ConfigStoreMission` (one waypoint action per point, 40 m above the ground unless the route gives each point its height, as an agent's `bowire.control.fly` does), performed with `CmdPerformMission`, followed on `ReportMissionStatus` (the active waypoint and the state from the current task's `AdditionalInfo`, `ActionIndex` and `State`) until `Completed`, or stopped as `Aborted`, `Refused` or `Stopped`; Bowire's stop calls `CmdAbortMission`. The connection opens a MissionCtrl client for it. A camera shows the drone's video with Bowire 2.19's video element: the WebRTC (WHEP) and HLS addresses of the active channel come from `VideoManager/ReportVideoSettings` (the `AdditionalInfo` entries `WhepUri.<channel>` and `HlsUri.<channel>`), the active channel from `ReportVideoStatus`, and the buttons Daylight and Infrared switch it with `ConfigVideoChannel`. The connection opens a VideoManager client for it. The twin streams only with its video enabled and its video gateway running; otherwise the camera stays empty. The deck is laid out in five groups: Flight (the two sticks), Gimbal and zoom (the gimbal stick and the zoom, then the direction buttons, then the tilt buttons, a row each), Instruments, Map and Video.
- **payload:** the gimbal (pan, tilt, and roll on a springing lever, axis 6) and the zoom, for a second operator.

## The digital twin

[`samples/appsettings.twin.json`](../samples/appsettings.twin.json) configures the onboardapi digital twin as its documentation describes it: domain 2, instance names equal to the interface names. It allows sending but leaves `TrustedNetwork` off, so a copy of it shows the `ONBOARDAPI-SEND-UNTRUSTED` finding until you set it on for a segment you know is isolated. The twin opens `HidJoystick` as a client and `Camera`, `CoordinateFrame`, `MultiMount` and `ObjectManager` as services, so Bowire takes the opposite roles:

| Goal | Service in Bowire | Message |
|---|---|---|
| Fly the drone | `HidJoystick` (service) | `ReportAxis` `{ "KeyAxisIndex": 0..3, "Value": -1..1, "IsRemoved": false }` |
| Move the gimbal | `HidJoystick` (service) | `ReportAxis`, axes 4..6 |
| Zoom | `Camera` | `ConfigZoomLevel` `{ "Level": 0..7 }` |
| Turn the gimbal | `MultiMount` | `NotifyAxisRotations` (client → service, a command) |
| Watch positions | `CoordinateFrame` | stream `ReportPositions` |
| Watch gimbal rotations | `MultiMount` | stream `ReportAxisRotations` |

`NotifyAxisRotations` carries the client→service prefix: it turns the gimbal and is not a stream. The gimbal's rotations come back as `ReportAxisRotations`.

### An agent flies the drone (MCP)

An AI agent, for instance in VS Code, flies the twin through Bowire's MCP server with the same calls as the workbench: the connection's `AllowSend` and the plugin's other rules apply alike. Start the server over HTTP, with the plugin and a configuration such as the sample (as `appsettings.json` in the folder it runs in):

```bash
bowire --plugin-dir <folder with the plugin> mcp serve --bind http --port 5291
```

Use HTTP rather than stdio: the onboardapi runtime writes a DDS warning to the process's output, which breaks the protocol on stdio (Bowire#1231). VS Code takes the server in `.vscode/mcp.json`:

```json
{ "servers": { "bowire": { "type": "http", "url": "http://localhost:5291/mcp" } } }
```

Bowire 2.17 needs the fix of Bowire#1230 for its MCP tools to work. Then the agent, with `onboardapi://twin` as the URL and `onboardapi` as the protocol:

1. reads where the drone is: `bowire.subscribe` on `CoordinateFrame/ReportPositions` for a short window (the entry whose `KeyId` starts with `Drone_`);
2. hands it a route: `bowire.invoke` `MissionCtrl/ConfigStoreMission` with a mission of waypoint actions (the shapes of the sample preset's `Mission`), then `MissionCtrl/CmdPerformMission` with its name;
3. follows it: `bowire.subscribe` on `MissionCtrl/ReportMissionStatus` until the current task's `State` is `Completed`, or stops it with `CmdAbortMission`;
4. zooms: `bowire.invoke` `Camera/ConfigZoomLevel` with `{"Level": 4}`.

A sample window starts a new subscription each time. Paging a stream up to its head and following it with a cursor is Bowire#1232.

### Twin tests

`tests/Kuestenlogik.Bowire.Protocol.OnboardApi.TwinTests` run against your runtime and a running twin. They skip, saying what is missing, unless both are set:

```powershell
$env:BOWIRE_ONBOARDAPI_RUNTIME = "C:\path\to\onboardapidotnet.9.10.0.nupkg"
$env:BOWIRE_ONBOARDAPI_TWIN = "1"   # with the twin running and EnableApplicationControllerInput false
dotnet test --project tests/Kuestenlogik.Bowire.Protocol.OnboardApi.TwinTests
```

The catalogue and loopback tests need only the runtime. The flight tests wait on the twin's own reports, bounded by `TwinTests:DeadlineSeconds` in `twinsettings.json`:

- the drone test deflects the up axis (3) at `AxisReportIntervalMs`, as a joystick reports while it is held, until a reported position has moved by `MinMovement`;
- the zoom test sets `ZoomLevel` and waits for `ReportCameraStatus` with that `ZoomState.Level`;
- the gimbal test turns the yaw by 10° and waits for `ReportAxisRotations`.

The runtime refuses a second service of one instance name in a process ("Created HidJoystick twice?"). So only the tests that act as the drone's pilot (flight, mission and reachability, the collection "The twin's drone") serve under the names the twin listens to, one after the other; every other test serves under a name of its own (`HidJoystick-test-<suffix>`) and runs in parallel with them.

The twin's README documents what the twin receives, not what it reports. A test that sees no report fails naming the stream it waited on.

### Open points

- **Does runtime 9.10 talk to the 9.9 twin?** Not yet run. The flight tests answer it.
- **Does the twin hold the last axis value without further reports, or fall back to zero?** `Stick_NoFurtherReports_HoldOrFallBackIsRecorded` states which. Slice 2's dead man needs this answer.
- **How do endpoints shut down?** Answered: the runtime's clients and services are `IDisposable`, and the plugin disposes them.
