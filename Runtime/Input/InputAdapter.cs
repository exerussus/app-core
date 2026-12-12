using System;

namespace Exerussus.AppCore.Input
{
    /// <summary>
    /// Адаптер ввода проекта. Обычный класс: поле <c>AppRunner.inputAdapter</c> — <c>[SerializeReference]</c>.
    /// Регистрируется в DI до бута.
    /// </summary>
    [Serializable]
    public abstract class InputAdapter
    {
        /// <summary>Аппаратная кнопка «назад» (Android, Escape).</summary>
        public abstract event Action OnBackPressed;

        /// <summary>Каждый кадр, пока жив раннер: опрос ввода.</summary>
        public virtual void Tick() { }

        /// <summary>Раннер уничтожается: снять подписки на действия ввода.</summary>
        public virtual void Dispose() { }
    }
}
