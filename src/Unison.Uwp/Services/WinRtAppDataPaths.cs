using Unison.Core.Contracts;
using Windows.Storage;

namespace Unison.Uwp.Services
{
    /// <summary><see cref="ApplicationData.LocalFolder"/> behind <see cref="IAppDataPaths"/>.</summary>
    public sealed class WinRtAppDataPaths : IAppDataPaths
    {
        public string LocalFolderPath => ApplicationData.Current.LocalFolder.Path;
    }
}
