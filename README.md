# Bowire.Protocol.OnboardApi

A [Bowire](https://github.com/Kuestenlogik/Bowire) protocol plugin for the [onboardapi](https://github.com/Rheinmetall/onboardapi): the onboardapi interfaces of a DDS domain as services in the Bowire workbench, messages sent by hand from typed forms, incoming messages as streams.

## Licensing — please read

- This plugin is Apache-2.0.
- **The onboardapi runtime is not part of it.** The runtime libraries are under the EULA-RME-SDK-1.0. The plugin never ships, downloads or vendors them. You download the `onboardapidotnet` package from the [onboardapi releases](https://github.com/Rheinmetall/onboardapi/releases), accept its licence, and point the plugin at it with `Bowire:Plugins:OnboardApi:RuntimePath`.
- The plugin uses only the runtime's documented public API. It does not analyse the runtime's binaries.
- The onboardapi interface definitions (`.rmodel`) are EPL-2.0. The plugin does not use them: per the onboardapi README they document the data model and do not reflect the wire interface.

## What it does

- **The runtime's interfaces as services.** Each configured endpoint (an interface, an instance name, Bowire's role) appears in the workbench. What the role sends is a method with a typed form; what it receives is a stream.
- **Sends by hand, behind a switch.** Nothing is sent unless the connection has `AllowSend`. Every send is logged (connection, domain, interface, message, size; never the payload), and a security check flags sending on a network not marked trusted.
- **Observe.** Every message an endpoint receives fans out to every open stream of it.
- **Catalogue, not live discovery.** The services come from the runtime's interfaces and your configuration. Listing who is on the domain waits for a documented discovery API (#3).

## Use

1. Download the `onboardapidotnet` package and accept its licence.
2. Configure a connection — see [`samples/appsettings.twin.json`](samples/appsettings.twin.json) for the digital twin, and [`docs/protocol.md`](docs/protocol.md) for every setting.
3. Download `Kuestenlogik.Bowire.Protocol.OnboardApi.<version>.nupkg` from the [releases](https://github.com/Kuestenlogik/Bowire.Protocol.OnboardApi/releases), install it and connect to `onboardapi://<connection name>`:

```bash
bowire plugin install --file Kuestenlogik.Bowire.Protocol.OnboardApi.0.1.0.nupkg
bowire --url onboardapi://twin
```

The package is not on nuget.org yet; it is also on the organisation's GitHub Packages feed (`bowire plugin install Kuestenlogik.Bowire.Protocol.OnboardApi --source https://nuget.pkg.github.com/Kuestenlogik/index.json`, which needs a GitHub token with `read:packages`).

A build of your own works too: `bowire --plugin-dir <folder with the plugin> --url onboardapi://twin`.

## Build and test

```bash
dotnet build
dotnet test --project tests/Kuestenlogik.Bowire.Protocol.OnboardApi.Tests
```

The unit tests run on a fake runtime written from the documented API. The twin tests are opt-in; see [`docs/protocol.md`](docs/protocol.md#the-digital-twin).

## Releases

A tag `vX.Y.Z` (or `vX.Y.Z-rc.N`) runs `.github/workflows/release.yml`: build and test, pack, push the package to GitHub Packages and, only once the repository variable `ONBOARDAPI_PUBLISH_TO_NUGET` is `true` and `NUGET_USER` names the nuget.org account with a Trusted Publishing policy for this workflow, to nuget.org, then a GitHub release with the package attached. The package never contains the onboardapi runtime.
