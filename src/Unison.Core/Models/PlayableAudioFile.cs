namespace Unison.Core.Models
{
    /// <summary>An audio file the platform can play, with the MIME to hand the player.</summary>
    public sealed class PlayableAudioFile
    {
        public string Uri { get; set; }

        public string MimeType { get; set; }
    }
}
