<p align="center">
  <a href="../README.md"><img src="./assets/language-en.svg" width="112" height="28" alt="English"></a>
  <a href="./README.ru.md"><img src="./assets/language-ru-active.svg" width="112" height="28" alt="Русский (текущий язык)"></a>
</p>

# AppCore

**Каркас приложения на UI Toolkit для Unity 6.7 и новее.**

AppCore управляет запуском приложения, навигацией по страницам, стеком попапов, встраиваемыми фрагментами, стандартными экранами загрузки и ошибок и полным перезапуском приложения. `AppRunner` — единственный объект приложения в сцене: выводит интерфейс через `PanelRenderer`, читает вью из реестра и управляет жизненным циклом вью и сервисов.

## Установка

В Unity Package Manager установите **Input System** из Unity Registry. Остальные пакеты добавьте через **Install package from git URL**. AppCore использует сборки UniTask и Exerussus.DI. Установите их первыми, если в проекте их ещё нет.

| Пакет | Git URL |
| --- | --- |
| UniTask | `https://github.com/Cysharp/UniTask.git?path=src/UniTask/Assets/Plugins/UniTask` |
| Exerussus.DI | `https://github.com/exerussus/DI.git?path=/Packages/com.exerussus.di` |
| AppCore | `https://github.com/exerussus/app-core.git` |

## Первая страница

1. Добавьте в сцену `AppRunner` с компонентом `PanelRenderer` и назначьте рендереру ассет **Panel Settings**.
2. Зарегистрируйте ID страницы, например `main_menu`, на странице App в [Nexus](https://github.com/exerussus/nexus). Страница входит в AppCore, Nexus находит её по маркеру корня. Страницы живут в реестре (`Assets/App/Settings/NavigationSettings.asset`), а не в сцене. Первая страница реестра — стартовая.
3. Откройте созданный UXML в `Assets/App/Pages/` и измените вёрстку. Запустите `nexus app.validate` и войдите в Play Mode. Экраны загрузки, ошибки и крита работают сразу на стандартной вёрстке пакета.

Если в Nexus развёрнут плагин **App** и включён **CLI**, раннер и стартовую страницу можно создать из командной строки.

```sh
nexus app.runner.create --save
nexus app.create page main_menu --default
nexus app.validate
```

Зарегистрируйте страницу `settings` и добавьте эту кнопку в другую страницу. AppCore обработает нажатие по сгенерированному классу навигации.

```xml
<ui:UXML xmlns:ui="UnityEngine.UIElements">
    <ui:Button text="Настройки" class="to-settings__navigation" />
</ui:UXML>
```

## Возможности

- **Жизненный цикл приложения.** Шаги запуска, инициализация сервисов, стандартные экраны загрузки, ошибки и крита, `Runner.Restart` — возврат приложения в самое начало.
- **Вью и навигация.** Страницы, стек попапов и фрагменты в хостах — строки одного реестра. Контроллеры — обычные классы из сгенерированной фабрики. Любой элемент с классом навигации срабатывает по клику. `FullLayer`, `SafeLayer` и `Bleed` задают расположение содержимого относительно безопасной зоны.
- **UI-набор.** Тосты, окно подтверждения, тултипы, всплывающий текст, удержания, перетаскивание и вкладки на LitMotion, без аллокаций после прогрева. Набор и `nexus ui.scaffold` компилируются, только если установлен необязательный пакет [LitMotion](https://github.com/annulusgames/LitMotion).
- **Инструменты редактора.** Создание вью, генерация типизированных полей для UXML, проверка проекта, CLI Nexus и метаданные сборки через `BuildInfo`.
- **Модули приложения.** Локализация с пакетами и слоями, каталог звуков, консоль AppDeck и аналитика с адаптером доставки на стороне проекта.

## Документация

- [Справка по AppCore](./reference.ru.md) описывает среду исполнения, навигацию, скрины, перезапуск, локализацию, AppDeck и аналитику.
- [Миграция с 6.x](./migration-7.0.ru.md) — изменения API и шаги перевода проекта на 7.0.
- [История изменений](../CHANGELOG.md) по версиям пакета.
- Тесты пакета запускаются в Unity Test Runner: [Edit Mode](../Tests/Editor) и [Play Mode](../Tests/Runtime) на настоящем `AppRunner` (см. «Тесты пакета» в справке). Для них добавьте `com.exerussus.app-core` в `testables` в файле `Packages/manifest.json` своего проекта.
