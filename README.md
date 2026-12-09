# Bowire.Protocol.OnboardApi

A [Bowire](https://github.com/Kuestenlogik/Bowire) protocol plugin for the [onboardapi](https://github.com/Rheinmetall/onboardapi): the onboardapi interfaces of a DDS domain as services in the Bowire workbench, messages sent by hand from typed forms, incoming messages as streams.

## Licensing — please read

- This plugin is Apache-2.0.
- **The onboardapi runtime is not part of it.** The runtime libraries are under the EULA-RME-SDK-1.0. The plugin never ships, downloads or vendors them. You download the `onboardapidotnet` package from the [onboardapi releases](https://github.com/Rheinmetall/onboardapi/releases), accept its licence, and point the plugin at it with `Bowire:Plugins:OnboardApi:RuntimePath`.
- The plugin uses only the runtime's documented public API. It does not analyse the runtime's binaries.
- The onboardapi interface definitions (`.rmodel`) are EPL-2.0. The plugin does not use them: per the onboardapi README they document the data model and do not reflect the wire interface.
