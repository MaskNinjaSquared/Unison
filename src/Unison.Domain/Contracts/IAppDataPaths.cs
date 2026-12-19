namespace Unison.Core.Contracts
{
    /// <summary>
    /// Where the app keeps its local data, as a file-system path. The host supplies it; stores
    /// that speak SQL or JSON over that folder never ask the platform themselves.
    /// </summary>
    public interface IAppDataPaths
    {
        string LocalFolderPath { get; }
    }
}
