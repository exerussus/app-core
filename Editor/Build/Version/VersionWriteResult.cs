using System.Collections.Generic;

namespace Exerussus.AppCore.Editor.Build
{
    /// <summary>Итог записи версии во все носители.</summary>
    public sealed class VersionWriteResult
    {
        public string       Version;
        public int          AndroidCode;
        public string       IosBuild;
        public int          Written;
        public bool         InSync;   // после записи все носители совпали (проверено перечтением)
        public List<string> Warnings = new List<string>();
    }
}
