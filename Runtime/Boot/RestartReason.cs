namespace Exerussus.AppCore
{
    /// <summary>Почему приложение перезапускается «в самое начало».</summary>
    public enum RestartReason
    {
        /// <summary>Игрок или код проекта попросил сам (выход из аккаунта, смена профиля).</summary>
        User = 0,

        /// <summary>Кнопка «Перезапустить» критического скрина.</summary>
        Critical = 1,

        /// <summary>Нужно обновление: приложение возвращается к проверке версии.</summary>
        Update = 2,

        /// <summary>Сервер потребовал (сессия истекла, техработы).</summary>
        Server = 3,

        /// <summary>Своя причина проекта — подробности в сообщении.</summary>
        Custom = 4,
    }
}
