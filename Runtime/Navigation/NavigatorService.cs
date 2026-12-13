using System.Threading;
using Cysharp.Threading.Tasks;
using Exerussus.DI;
using UnityEngine;
using Exerussus.AppCore.Services;
using Exerussus.AppCore.Input;
using Exerussus.AppCore.Views;
using Cursor = UnityEngine.Cursor;

namespace Exerussus.AppCore.Navigation
{
    /// <summary>
    /// «Назад» с аппаратной кнопки и курсор страницы. Кнопки навигации в вёрстке обслуживает сам раннер
    /// (делегирование кликов), а не этот сервис.
    /// </summary>
    public class NavigatorService : IAppService
    {
        [Inject] private readonly AppRunner _appRunner;

        private InputAdapter _inputAdapter;
        private bool _pageChangedSubscribed;

        public void OnInject(DependenciesContainer container)
        {
            if (!container.Has<InputAdapter>()) return;

            _inputAdapter = container.Get<InputAdapter>();
            _inputAdapter.OnBackPressed += OnBackPressed;
        }

        public UniTask Initialize(CancellationToken token)
        {
            _appRunner.OnPageChanged += OnPageChanged;
            _pageChangedSubscribed = true;
            return UniTask.CompletedTask;
        }

        public void Destroy()
        {
            if (_inputAdapter != null)
            {
                _inputAdapter.OnBackPressed -= OnBackPressed;
                _inputAdapter = null;
            }

            // Сравнение по ссылке, а не Unity-null: отписаться нужно и от уже уничтоженного раннера.
            if (_pageChangedSubscribed && _appRunner is not null)
            {
                _appRunner.OnPageChanged -= OnPageChanged;
                _pageChangedSubscribed = false;
            }
        }

        /// <summary>
        /// Аппаратная кнопка «назад»: страница без настроенного «назад» ничего не делает, иначе системная кнопка
        /// выкидывала бы с корневых страниц. Попап закрывается всегда.
        /// </summary>
        private void OnBackPressed() => _appRunner.Back(fallbackToPrevPage: false);

        private void OnPageChanged((PageId prev, PageId current) ctx)
        {
            if (ctx.current.IsEmpty()) return;

            switch (_appRunner.GetCursorMode(ctx.current))
            {
                case PageCursorMode.Lock:
                    Cursor.lockState = CursorLockMode.Locked;
                    Cursor.visible = false;
                    break;

                case PageCursorMode.Unlock:
                    Cursor.lockState = CursorLockMode.None;
                    Cursor.visible = true;
                    break;
            }
        }
    }
}
