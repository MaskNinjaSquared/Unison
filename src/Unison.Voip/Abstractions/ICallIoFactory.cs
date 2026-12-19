namespace Unison.Voip.Abstractions
{
    /// <summary>
    /// Host constructs audio + UDP for one call. UWP implementation; Voip stays portable.
    /// </summary>
    public interface ICallIoFactory
    {
        ICallAudioSource CreateAudioSource();

        ICallAudioSink CreateAudioSink();

        /// <summary>
        /// Peer video display sink for the active call (may be a shared host instance).
        /// Null-factory hosts return a no-op sink.
        /// </summary>
        ICallVideoSink CreateVideoSink();

        ICallUdpTransport CreateUdpTransport();
    }
}
