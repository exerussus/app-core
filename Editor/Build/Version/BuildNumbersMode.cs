namespace Exerussus.AppCore.Editor.Build
{
    /// <summary>Что делать с Android versionCode / iOS buildNumber при записи версии.</summary>
    public enum BuildNumbersMode
    {
        /// <summary>Не трогать.</summary>
        Keep,

        /// <summary>Выровнять по максимуму среди носителей.</summary>
        Align,

        /// <summary>Максимум + 1 (и Android, и iOS).</summary>
        Increment,

        /// <summary>Android — максимум + 1, iOS — выровнять (шаг подписи Android перед каждой сборкой).</summary>
        IncrementAndroid,
    }
}
