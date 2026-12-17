namespace Unison.WhatsAppClient.Abstractions
{
    /// <summary>
    /// The "reconnect required" toast the background host raises while the app is away.
    /// The connection host clears it once the session is back.
    /// </summary>
    public interface IReconnectRequiredToast
    {
        /// <summary>Removes the toast if shown. Never throws; failures come back in <paramref name="error"/>.</summary>
        bool TryClear(out string error);
    }
}
