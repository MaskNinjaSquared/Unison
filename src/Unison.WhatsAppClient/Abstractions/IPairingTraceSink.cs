namespace Unison.WhatsAppClient.Abstractions
{
    /// <summary>
    /// Session log the pairing trace lines go to, kept on disk even with verbose logging off.
    /// </summary>
    public interface IPairingTraceSink
    {
        /// <summary>True while a pairing attempt is being traced.</summary>
        bool IsActive { get; }

        void Write(string line);
    }
}
