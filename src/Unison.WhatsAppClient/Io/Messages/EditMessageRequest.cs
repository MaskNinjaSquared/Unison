namespace Unison.WhatsAppClient.Io.Messages
{
    /// <summary>Client-owned edit of one of our own sent text messages.</summary>
    public sealed class EditMessageRequest : MessageTargetRequest
    {
        public string NewText { get; set; }
    }
}
