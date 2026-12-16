using System;
using System.IO;
using Unison.Core.Contracts;

namespace Unison.Persistence
{
    /// <summary>The one SQLite file every store opens.</summary>
    public static class UnisonDatabase
    {
        public const string FileName = "unison.db";

        public static string PathIn(IAppDataPaths paths)
        {
            if (paths == null)
            {
                throw new ArgumentNullException(nameof(paths));
            }

            return Path.Combine(paths.LocalFolderPath, FileName);
        }
    }
}
