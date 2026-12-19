using Unison.Uwp.Client;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.Uwp.Services.WhatsApp
{
    /// <summary><see cref="IPairingTraceSink"/> over the session log file.</summary>
    internal sealed class SessionLoggerPairingTrace : IPairingTraceSink
    {
        public bool IsActive => SessionLogger.Instance.PairingTraceActive;

        public void Write(string line) => SessionLogger.Instance.WriteAlways(line);
    }
}
