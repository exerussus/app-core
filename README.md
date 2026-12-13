<p align="center">
  <a href="./README.md"><img src="./Documentation~/assets/language-en-active.svg" width="112" height="28" alt="English (current language)"></a>
  <a href="./Documentation~/README.ru.md"><img src="./Documentation~/assets/language-ru.svg" width="112" height="28" alt="Русский"></a>
</p>

# AppCore

**A UI Toolkit application framework for Unity 6.7 and later.**

AppCore handles application startup, page navigation, a popup stack, reusable UI fragments, standard loading and error screens, and a full application restart. `AppRunner` is the only application object in the scene: it hosts the interface through `PanelRenderer`, reads views from a registry asset, and manages the lifetime of views and services.

## Installation

In Unity Package Manager, install **Input System** from the Unity Registry. Add the packages below through **Install package from git URL**. AppCore references UniTask and Exerussus.DI assemblies, so install those first if your project does not already include them.

| Package | Git URL |
| --- | --- |
| UniTask | `https://github.com/Cysharp/UniTask.git?path=src/UniTask/Assets/Plugins/UniTask` |
| Exerussus.DI | `https://github.com/exerussus/DI.git?path=/Packages/com.exerussus.di` |
| AppCore | `https://github.com/exerussus/app-core.git` |

## First page

1. Set up a scene with an `AppRunner` and its `PanelRenderer`. Assign a **Panel Settings** asset to the renderer.
2. Register a page ID, such as `main_menu`, in the App page of [Nexus](https://github.com/exerussus/nexus). The page ships with AppCore; Nexus finds it by its root marker. Pages live in the registry (`Assets/App/Settings/NavigationSettings.asset`), not in the scene. The first page in the registry is the start page.
3. Open the generated UXML under `Assets/App/Pages/`. Edit the layout, run `nexus app.validate`, and enter Play Mode. Loading, error, and critical screens work out of the box with the package's standard layouts.

With the Nexus **App** plugin deployed and **CLI** enabled, you can create the runner and starter page from the command line.

```sh
nexus app.runner.create --save
nexus app.create page main_menu --default
nexus app.validate
```

After registering a `settings` page, add the button below to another page. AppCore routes the click using the generated navigation class.

```xml
<ui:UXML xmlns:ui="UnityEngine.UIElements">
    <ui:Button text="Settings" class="to-settings__navigation" />
</ui:UXML>
```

## Features

- **Application lifecycle.** Startup hooks, service initialization, standard loading, error, and critical screens, and `Runner.Restart` that takes the application back to the very beginning.
- **Views and navigation.** Pages, stack-based popups, and fragments mounted into hosts, described as rows of one registry. Controllers are plain classes created by a generated factory. Any element with a navigation class acts on click. `FullLayer`, `SafeLayer`, and `Bleed` control where content sits relative to the screen safe area.
- **UI kit.** Toasts, a confirm dialog, tooltips, floating text, holds, drag, and tabs on LitMotion, allocation-free after warm-up. The kit and `nexus ui.scaffold` compile only when the optional [LitMotion](https://github.com/annulusgames/LitMotion) package is installed.
- **Editor tools.** View scaffolding, generated typed UXML bindings, project validation, the Nexus CLI, and build metadata through `BuildInfo`.
- **Application modules.** Localization with packages and layers, sound catalogs, the AppDeck console, and analytics with a project-supplied transport adapter.

## Documentation

- [AppCore reference](./Documentation~/reference.en.md) covers the runtime, navigation, screens, restart, localization, AppDeck, and analytics.
- [Migrating from 6.x](./Documentation~/migration-7.0.en.md) lists the API changes and the migration steps for 7.0.
- [Changelog](./Documentation~/changelog.en.md) lists package changes by release.
- [Editor tests](./Documentation~/reference.en.md#editor-tests) explains how to run the package's Edit Mode and Play Mode tests in Unity.
