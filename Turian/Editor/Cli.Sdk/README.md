# Turian CLI SDK

Contracts for command plugins of the Turian CLI. A brick adds commands to the CLI by implementing `ICliPlugin`, so every plugin uses the same types.

Key types: `ICliPlugin`, `CliPluginContext`, `CliCommand`, `ICliProject`

Depends on System.CommandLine and Microsoft.Extensions.Logging.Abstractions. The CLI host in [Editor CLI](../CLI/) uses these contracts, and the [CLI plugins](../CliPlugins/) implement them. Host and plugin code do not belong in this folder.
