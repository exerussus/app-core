using System;
using Cysharp.Threading.Tasks;
using UnityEngine;
using Exerussus.AppCore.Internal;
using Exerussus.AppCore.Screens;

namespace Exerussus.AppCore
{
    /// <summary>
    /// Скрины: экран загрузки, ошибка, крит. Строки реестра; управление — только через раннер.
    /// </summary>
    public partial class AppRunner
    {
        private ScreenHost _loading;
        private ScreenHost _error;
        private ScreenHost _critical;

        private bool _isForceScreen;

        // Экран поднял сам SetForceScreen(true). Нет — экран уже держал бут или переход, и парный false его не снимает.
        private bool _forceRaised;

        private readonly ListenerList _errorDismissed = new();

        /// <summary>Закрыта ошибка, показанная <see cref="ShowError"/>.</summary>
        public event Action OnErrorDismissed
        {
            add => _errorDismissed.Add(value);
            remove => _errorDismissed.Remove(value);
        }

        /// <summary>
        /// Что делать по кнопке выхода критического скрина и аварийного оверлея. Пусто — выход из приложения
        /// (в редакторе — остановка Play).
        /// </summary>
        public Action CriticalQuit { get; set; }

        /// <summary>Виден ли экран загрузки (логическое состояние: куда экран идёт, а не что видно во время затухания).</summary>
        public bool IsLoadingScreenVisible => IsScreenVisible;

        private bool IsScreenVisible => _loading != null && _loading.IsVisible;

        // Экран на деле закрывает смену страниц (а не ждёт порога SetForceScreen).
        private bool IsScreenCovering => _loading != null && _loading.IsCovering;

        private void CreateScreens()
        {
            _loading = CreateScreen(ScreenKind.Loading);
            _error = CreateScreen(ScreenKind.Error);
            _critical = CreateScreen(ScreenKind.Critical);

            if (_error != null) _error.Dismissed = RaiseErrorDismissed;
        }

        // Выключенный скрин не создаётся. Пустая строка (реестр не синхронизирован) — код-фолбэк по тем же именам.
        private ScreenHost CreateScreen(ScreenKind kind)
        {
            var row = navigationSettings.GetScreen(kind);
            return row.Off ? null : new ScreenHost(this, kind, row);
        }

        /// <summary>Монтирует скрины до старта бут-машины, а не при первом показе. Порядок — порядок в слое.</summary>
        private void MountScreens()
        {
            MountScreen(_loading);
            MountScreen(_error);
            MountScreen(_critical);
        }

        private void MountScreen(ScreenHost screen)
        {
            if (screen == null) return;
            screen.Mount(_screensLayer);
            RegisterSafeArea(screen.View);
        }

        /// <summary>
        /// Прогресс на экране загрузки: 0..1, меньше нуля — неизвестен (кольцо крутится). Статус — строка или ключ «^»,
        /// пусто — подпись скрыта. Каждый новый показ экрана сбрасывает прогресс в «неизвестен»; на буте его ведёт раннер.
        /// </summary>
        public void SetLoadingProgress(float progress, string status = null) => _loading?.SetProgress(progress, status);

        private void ReleaseScreens()
        {
            _loading?.Release();
            _error?.Release();
            _critical?.Release();
        }

        private UniTask ShowScreen(bool instant = false) => _loading != null ? _loading.ShowLoading(instant) : UniTask.CompletedTask;

        private UniTask HideScreen() => _loading != null ? _loading.HideLoading() : UniTask.CompletedTask;

        /// <summary>Показывает закрываемую ошибку. Без скрина ошибки — только лог.</summary>
        public void ShowError(string message)
        {
            // Крит выше ошибки в слое: поверх крита ошибка видна не будет, и фокус её кнопке не нужен.
            if (_error != null) _error.ShowError(message, _critical == null || !_critical.IsVisible);
            else Debug.LogError($"[APP] ShowError без скрина ошибки: {message}");
        }

        private void RaiseErrorDismissed() => _errorDismissed.Invoke();

        /// <summary>
        /// Показывает критический скрин (перезапуск или выход). Без скрина — аварийный оверлей ядра.
        /// </summary>
        /// <param name="message">Сообщение или ключ «^».</param>
        /// <param name="canReboot">Показывать ли перезапуск.</param>
        /// <param name="onReboot">
        /// Свой перезапуск. Пусто — <see cref="Restart"/> с причиной <see cref="RestartReason.Critical"/>. Перед своим
        /// перезапуском крит прячется: дальше экраном распоряжается проект.
        /// </param>
        public void ShowCritical(string message, bool canReboot = true, Action onReboot = null) =>
            ShowCritical(message, (string)null, canReboot, onReboot);

        /// <summary>
        /// Критический скрин с подробностями: текст исключения виден в элементе <c>details</c> только в редакторе и
        /// dev-сборке.
        /// </summary>
        public void ShowCritical(string message, Exception exception, bool canReboot = true, Action onReboot = null) =>
            ShowCritical(message, exception?.ToString(), canReboot, onReboot);

        private void ShowCritical(string message, string details, bool canReboot, Action onReboot)
        {
            if (_critical == null)
            {
                ShowBootErrorOverlay(message);
                return;
            }

            var reboot = onReboot == null ? (Action)RestartFromCritical : () =>
            {
                _critical.HideNow();
                onReboot();
            };

            _critical.ShowCritical(message, details, canReboot, reboot, CriticalQuit ?? DefaultQuit);
        }

        /// <summary>Прячет критический скрин (свой перезапуск проекта, восстановление после сбоя).</summary>
        public void HideCritical() => _critical?.HideNow();

        /// <summary>Критическая ошибка бута: скрин, а при его отсутствии или сбое — аварийный оверлей.</summary>
        private void ShowBootError(string reason)
        {
            if (_critical != null)
            {
                try
                {
                    _critical.ShowCritical(reason, _bootFailDetails, allowRebootOnFail, RestartFromCritical, CriticalQuit ?? DefaultQuit);
                    return;
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }

            ShowBootErrorOverlay(reason);
        }

        private void RestartFromCritical() => Restart(RestartReason.Critical);

        private static void DefaultQuit()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        /// <summary>
        /// Закрыть кадр экраном загрузки сразу (без порога показа) и дождаться, пока он поднимется: для смены картинки
        /// внутри страницы (переход между мирами, сцена в сцене) — сначала закрыть, потом грузить, потом снять
        /// <see cref="ReleaseCover"/>. Держит экран, как <see cref="SetForceScreen"/>: снятие учитывает минимум показа из
        /// реестра, навигация посреди закрытия экран не снимает.
        /// </summary>
        public async UniTask RaiseCover()
        {
            if (_isRestarting || _loading == null) return;
            if (!_isForceScreen)
            {
                _isForceScreen = true;
                _forceRaised = !_loading.IsVisible;
            }

            if (_forceRaised) await _loading.ShowLoading(false);
        }

        /// <summary>Снять экран, поднятый <see cref="RaiseCover"/> (то же, что выключить удержание).</summary>
        public void ReleaseCover() => SetForceScreen(false);

        /// <summary>
        /// Держать экран загрузки поднятым независимо от навигации (длинная загрузка проекта). Выключение прячет экран,
        /// если не идёт переход. Пара «включить — выключить» поверх экрана, который уже держал бут или переход, его не
        /// снимает: снимет владелец. Одно выключение без включения снимает и экран бута — так из
        /// <c>Initialize</c> сервиса показывают попап-гейт (попапы ниже скринов).
        /// </summary>
        public void SetForceScreen(bool isEnabled)
        {
            if (_isRestarting) return;

            var wasForced = _isForceScreen;
            _isForceScreen = isEnabled;
            if (_loading == null) return;

            if (isEnabled)
            {
                if (wasForced) return;

                // Долгая загрузка проекта может оказаться быстрой — экран появляется только после порога из реестра.
                _forceRaised = !_loading.IsVisible;
                if (_forceRaised) _loading.ShowLoading(false, true).Forget(LogFault);
                return;
            }

            var raised = _forceRaised;
            _forceRaised = false;
            if (wasForced && !raised) return;

            if (_loading.IsVisible && !_isChangingPage) _loading.HideLoading().Forget(LogFault);
        }
    }
}
