<p align="center">
  <a href="../README.md"><img src="./assets/language-en.svg" width="112" height="28" alt="English"></a>
  <a href="./README.ru.md"><img src="./assets/language-ru-active.svg" width="112" height="28" alt="Русский (текущий язык)"></a>
</p>

# AppCore

**Каркас приложения на UI Toolkit для Unity 6.5 и новее.**

AppCore управляет запуском приложения, навигацией по страницам, стеком попапов и встраиваемыми фрагментами интерфейса. `AppRunner` выводит интерфейс через `PanelRenderer` и управляет жизненным циклом представлений и сервисов.

## Установка

В Unity Package Manager установите **Input System** из Unity Registry. Остальные пакеты добавьте через **Install package from git URL**. AppCore использует сборки UniTask и Exerussus.DI. Установите их первыми, если в проекте их ещё нет.

| Пакет | Git URL |
| --- | --- |
| UniTask | `https://github.com/Cysharp/UniTask.git?path=src/UniTask/Assets/Plugins/UniTask` |
| Exerussus.DI | `https://github.com/exerussus/DI.git?path=/Packages/com.exerussus.di` |
| AppCore | `https://github.com/exerussus/app-core.git` |

## Первая страница

1. Добавьте в сцену `AppRunner` с компонентом `PanelRenderer` и назначьте рендереру ассет **Panel Settings**.
2. Зарегистрируйте ID страницы, например `main_menu`, на странице App в [Nexus](https://github.com/exerussus/nexus). Страница входит в AppCore, Nexus находит её по маркеру корня. Создайте страницу и разместите её объект `AppPage` под `AppRunner`. Первая страница в иерархии станет стартовой.
3. Откройте созданный UXML в `Assets/App/Pages/` и измените вёрстку. Запустите **Exerussus → App → Validate** и войдите в Play Mode.

Если в Nexus развёрнут плагин **App** и включён **CLI**, раннер и стартовую страницу можно создать из командной строки.

```sh
nexus app.runner.create --save
nexus app.create page main_menu --default --save
nexus app.validate
```

Зарегистрируйте страницу `settings` и добавьте эту кнопку в другую страницу. AppCore обработает нажатие по сгенерированному классу навигации.

```xml
<ui:UXML xmlns:ui="UnityEngine.UIElements">
    <ui:Button text="Настройки" class="to-settings__navigation" />
</ui:UXML>
```

## Возможности

- **Жизненный цикл приложения.** Шаги запуска, инициализация сервисов, экраны загрузки и ошибок.
- **Представления и навигация.** Страницы, стек попапов и фрагменты, которые монтируются в заданные контейнеры. `FullLayer` и `SafeLayer` задают расположение содержимого относительно безопасной зоны экрана.
- **Инструменты редактора.** Создание представлений, генерация типизированных полей для UXML, проверка сцены и метаданные сборки через `BuildInfo`.
- **Модули приложения.** Локализация с пакетами и слоями, каталог звуков, консоль AppDeck и аналитика с адаптером доставки на стороне проекта.

## Документация

- [Справка по AppCore](./reference.ru.md) описывает среду исполнения, навигацию, локализацию, AppDeck и аналитику.
- [История изменений](../CHANGELOG.md) по версиям пакета.
- [Тесты редактора](../Tests/Editor) запускаются в Unity Test Runner в режиме Edit Mode. Для тестов пакета добавьте `com.exerussus.app-core` в `testables` в файле `Packages/manifest.json` своего проекта.
