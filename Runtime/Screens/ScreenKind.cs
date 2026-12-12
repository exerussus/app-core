namespace Exerussus.AppCore.Screens
{
    /// <summary>Вид скрина: самодостаточного оверлея поверх страниц и попапов.</summary>
    public enum ScreenKind
    {
        /// <summary>Экран загрузки: бут и переходы со скрином.</summary>
        Loading = 0,

        /// <summary>Закрываемая ошибка: после неё жизнь продолжается.</summary>
        Error = 1,

        /// <summary>Критический сбой: только перезапуск или выход.</summary>
        Critical = 2,
    }
}
