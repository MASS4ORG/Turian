# CLI Theme Plugin

Adds the `theme verify` command to the Turian CLI. The command checks studio theme sheets (`.pss`) with the Studio's own theme catalog and fails when it finds errors.

Key types: `ThemeCliPlugin`

Depends on [Turian CLI SDK](../../Cli.Sdk/) and [Gaya.Host](../../../../Gaya/Gaya.Host/). This folder only adds the command. The checks are in `ThemeVerifier` in Gaya.Host.
