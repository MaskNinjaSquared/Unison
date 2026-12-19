namespace Unison.WhatsAppClient.Abstractions
{
    /// <summary>
    /// The single string the account credentials are saved as. The host keeps it where the
    /// background task also peeks (UWP: LocalSettings container <c>WhatsAppAuth</c>, key
    /// <c>auth_state</c>), so its location must not change.
    /// </summary>
    public interface IAuthCredentialSlot
    {
        /// <summary>Throws when the host store cannot be reached.</summary>
        bool HasValue { get; }

        /// <summary>The saved value, or null. Throws when the host store cannot be reached.</summary>
        string Read();

        void Write(string value);

        void Clear();
    }
}
