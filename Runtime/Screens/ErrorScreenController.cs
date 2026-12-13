using System;
using Cysharp.Threading.Tasks;

namespace Exerussus.AppCore.Screens
{
    /// <summary>Контроллер скрина ошибки. Закрытие — вызов <c>dismiss</c>.</summary>
    public abstract class ErrorScreenController : AppScreenController
    {
        public abstract UniTask OnShow(string message, Action dismiss);

        public abstract UniTask OnHide();
    }
}
