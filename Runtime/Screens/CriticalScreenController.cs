using System;
using Cysharp.Threading.Tasks;

namespace Exerussus.AppCore.Screens
{
    /// <summary>Контроллер критического скрина: перезапуск или выход.</summary>
    public abstract class CriticalScreenController : AppScreenController
    {
        public abstract UniTask OnShow(string message, bool canReboot, Action reboot, Action quit);
    }
}
