# Fluorine

A reactive programming library for C#, provided in the same form on a variety of platforms.

Program state lives in registers. Code that must stay in step with that state is written as a reaction. A reaction does not declare its dependencies: whatever registers it reads while it runs become its dependencies, and when one changes, the reaction runs again.

## Packages

- **Fluorine**: the base library (registers, reactions, reactors, schedulers, reactive collections). Includes the `[Reactive]` source generator.
- **Fluorine.Wpf**: the WPF scheduler (`DispatcherScheduler`), `AutoNotify` and observable collection converters.
- **Fluorine.WinForms**: the WinForms scheduler (`WinFormsScheduler`) and `FormsReactor` bindings.
- **Fluorine.Blazor**: Blazor support for Blazor Server and WebAssembly.

`Fluorine.Wpf`, `Fluorine.WinForms` and `Fluorine.Blazor` depend on `Fluorine`.

`Fluorine` targets net48, net8.0, net9.0, net10.0 and net11.0. The WPF and WinForms packages target net48, net8.0-windows, net9.0-windows, net10.0-windows and net11.0-windows. `Fluorine.Blazor` targets net8.0. The namespace is `Fluorine`.

## Documentation

- Project page: https://github.com/flintvane/fluorine
- Guide: https://github.com/flintvane/fluorine/blob/main/README.md
- Releases: https://github.com/flintvane/fluorine/releases

## License and contact

Copyright (c) 2026 Werner Van Belle. Released under the MIT License.

Software architect: Werner Van Belle, werner.van.belle@gmail.com
