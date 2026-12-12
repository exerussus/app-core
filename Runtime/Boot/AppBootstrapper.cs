using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Exerussus.DI;

namespace Exerussus.AppCore.Boot
{
    /// <summary>
    /// Бутстраппер проекта. Обычный класс: поле <c>AppRunner.bootstrapper</c> — <c>[SerializeReference]</c>,
    /// подкласс выбирается в инспекторе или командой <c>nexus app.runner.set bootstrapper --type X</c>.
    /// </summary>
    /// <remarks>
    /// Объект живёт в сцене вместе с раннером и пересоздаётся при перезапуске бута. Ссылки на ассеты в его полях
    /// сериализуются как обычно.
    /// </remarks>
    [Serializable]
    public abstract class AppBootstrapper
    {
        /// <summary>До регистрации сервисов.</summary>
        public abstract UniTask PreInitialize(DependenciesContainer container, CancellationToken token);

        /// <summary>После инициализации сервисов, до стартовой навигации.</summary>
        public abstract UniTask PostInitialize(DependenciesContainer container, CancellationToken token);
    }
}
