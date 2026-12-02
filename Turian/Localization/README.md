# Localization

Localization service for Turian. It holds string tables per locale, selects plural forms, formats messages and switches the active locale. Editor Core and the localization brick use it to show text.

Key types: `LocaleService`, `StringTable`, `StringTableEntry`, `MessageFormatter`, `LocalizationExchange`

Depends on [Localization Abstractions](../LocalizationAbstractions/) and the `MASS4.Attributes` package. Bricks and hosts resolve text only through `ILocaleContext`. The [Editor Core](../Editor/Core/) project references this service.
