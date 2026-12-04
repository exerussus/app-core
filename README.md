<p align="center">
  <a href="./README.md"><img src="./Documentation~/assets/language-en-active.svg" width="112" height="28" alt="English (current language)"></a>
  <a href="./Documentation~/README.ru.md"><img src="./Documentation~/assets/language-ru.svg" width="112" height="28" alt="Русский"></a>
</p>

# AppCore

**A UI Toolkit application framework for Unity 6.5 and later.**

AppCore handles application startup, page navigation, a popup stack, and reusable UI fragments. `AppRunner` hosts the interface through `PanelRenderer` and manages the lifetime of views and services.

## Installation

In Unity Package Manager, install **Input System** from the Unity Registry. Add the packages below through **Install package from git URL**. AppCore references UniTask and Exerussus.DI assemblies, so install those first if your project does not already include them.

| Package | Git URL |
| --- | --- |
| UniTask | `https://github.com/Cysharp/UniTask.git?path=src/UniTask/Assets/Plugins/UniTask` |
| Exerussus.DI | `https://github.com/exerussus/DI.git?path=/Packages/com.exerussus.di` |
| AppCore | `https://github.com/exerussus/app-core.git` |

## First page

1. Set up a scene with an `AppRunner` and its `PanelRenderer`. Assign a **Panel Settings** asset to the renderer.
2. Register a page ID, such as `main_menu`, in the App page of [Nexus](https://github.com/exerussus/nexus). The page ships with AppCore; Nexus finds it by its root marker. Scaffold the page and keep its `AppPage` object under `AppRunner`. The first page in the hierarchy is the start page.
3. Open the generated UXML under `Assets/App/Pages/`. Edit the layout, run **Exerussus → App → Validate**, and enter Play Mode.

With the Nexus **App** plugin deployed and **CLI** enabled, you can create the runner and starter page from the command line.

```sh
nexus app.runner.create --save
nexus app.create page main_menu --default --save
nexus app.validate
```

After registering a `settings` page, add the button below to another page. AppCore routes the click using the generated navigation class.

```xml
<ui:UXML xmlns:ui="UnityEngine.UIElements">
    <ui:Button text="Settings" class="to-settings__navigation" />
</ui:UXML>
```

## Features

- **Application lifecycle.** Startup hooks, service initialization, and loading and error screens.
- **Views and navigation.** Pages, stack-based popups, and fragments mounted into hosts. `FullLayer` and `SafeLayer` control where content sits relative to the screen safe area.
- **Editor tools.** View scaffolding, generated typed UXML bindings, scene validation, and build metadata through `BuildInfo`.
- **Application modules.** Localization with packages and layers, sound catalogs, the AppDeck console, and analytics with a project-supplied transport adapter.

## Documentation

- [AppCore reference](./Documentation~/reference.en.md) covers the runtime, navigation, localization, AppDeck, and analytics.
- [Changelog](./Documentation~/changelog.en.md) lists package changes by release.
- [Editor tests](./Documentation~/reference.en.md#editor-tests) explains how to run the package's Edit Mode tests in Unity.
