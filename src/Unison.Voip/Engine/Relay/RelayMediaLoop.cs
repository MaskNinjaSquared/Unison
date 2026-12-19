// =============================================================================
// RelayMediaLoop
//
// Per-call media over the open relay DataChannel. At t+0: STUN allocate +
// consent ping 0x0801, BEFORE any RTP. Then a 1 Hz keepalive (same allocate
// bytes + fresh ping), a frame-paced send loop (captured frame or silence →
// encoder → E2E-SRTP → DataChannel) and a receive loop (relay binding-request
// → signed binding-success; peer RTP → unprotect → decoder → sink).
// The relay learns our SSRC from our first RTP and only bridges the peer after.
// Ports: meowcaller engine_media.go runMedia, engine_group_relay.go (MIT)
// =============================================================================
using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Unison.Voip.Abstractions;
using Unison.Voip.Engine.Media;
using Unison.Voip.Engine.Rtp;
using Unison.Voip.Engine.Stun;

namespace Unison.Voip.Engine.Relay
{
    public static class RelayMediaLoop
    {
        public static readonly TimeSpan DefaultKeepalive = TimeSpan.FromSeconds(1);

        /// <summary>meowcaller periodic SRTCP SR+SDES interval (1.5 s).</summary>
        public static readonly TimeSpan DefaultSrtcpPeriod = TimeSpan.FromMilliseconds(1500);

        private static readonly TimeSpan StatsDensePeriod = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan StatsSparsePeriod = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan StatsDenseWindow = TimeSpan.FromSeconds(20);

        public static readonly TimeSpan DefaultFrameInterval =
            TimeSpan.FromMilliseconds(AudioFrameFormat.FrameSamples * 1000.0 / AudioFrameFormat.SampleRate);

        private const int FirstAuxiliaryVideoSlot = 6;
        private const int SsrcDrawAttempts = 64;

        /// <summary>
        /// Builds the allocate frame for the selected endpoint. Returns null when
        /// the config cannot allocate (missing token/key/endpoint).
        /// </summary>
        public static byte[] BuildAllocate(RelayMediaConfig config, RelayMediaEndpoint endpoint, out uint[] streamSsrcs)
        {
            streamSsrcs = null;
            if (config == null || endpoint == null)
            {
                return null;
            }

            if (config.RelayKey == null || config.RelayKey.Length == 0)
            {
                return null;
            }

            int tokenId = (int)endpoint.TokenId;
            if (config.RelayTokens == null ||
                tokenId < 0 ||
                tokenId >= config.RelayTokens.Count ||
                config.RelayTokens[tokenId] == null)
            {
                return null;
            }

            byte[] endpointXor;
            if (!StunCodec.EncodeXorRelayEndpoint(endpoint.Ipv4, (ushort)endpoint.Port, out endpointXor))
            {
                return null;
            }

            string callId = config.CallId ?? string.Empty;
            string participantId = SsrcDerivation.FormatE2ESrtpParticipantID(config.SelfLid ?? string.Empty);
            uint appDataSsrc = SsrcDerivation.DeriveWasmParticipantSsrc(callId, participantId, SsrcDerivation.AppDataSlotWord);
            streamSsrcs = PrepareWasmRelayStreamSsrcs(
                SsrcDerivation.DeriveWasmRelayStreamSsrcs(callId, participantId),
                appDataSsrc,
                RandomUInt32);
            return WaStunAllocate.BuildWasmStunAllocateRequestWithStreamSsrcs(
                RandomTxId(),
                config.RelayTokens[tokenId],
                endpointXor,
                streamSsrcs,
                config.RelayKey);
        }

        /// <summary>
        /// Slots 6..8 (auxiliary video) get fresh random non-zero SSRCs unique against
        /// slots 0..5 and the app-data SSRC.
        /// </summary>
        public static uint[] PrepareWasmRelayStreamSsrcs(uint[] streamSsrcs, uint appDataSsrc, Func<uint> random)
        {
            if (streamSsrcs == null)
            {
                throw new ArgumentNullException(nameof(streamSsrcs));
            }

            if (random == null)
            {
                throw new ArgumentNullException(nameof(random));
            }

            var prepared = (uint[])streamSsrcs.Clone();
            var used = new HashSet<uint>();
            for (int i = 0; i < FirstAuxiliaryVideoSlot && i < prepared.Length; i++)
            {
                if (prepared[i] != 0)
                {
                    used.Add(prepared[i]);
                }
            }

            if (appDataSsrc != 0)
            {
                used.Add(appDataSsrc);
            }

            for (int i = FirstAuxiliaryVideoSlot; i < prepared.Length; i++)
            {
                bool selected = false;
                for (int attempt = 0; attempt < SsrcDrawAttempts && !selected; attempt++)
                {
                    uint candidate = random();
                    if (candidate != 0 && used.Add(candidate))
                    {
                        prepared[i] = candidate;
                        selected = true;
                    }
                }

                if (!selected)
                {
                    throw new InvalidOperationException("Cannot generate a unique auxiliary video SSRC.");
                }
            }

            return prepared;
        }

        public static byte[] BuildConsentPing() => StunCodec.BuildWhatsappPing(RandomTxId());

        /// <summary>Binding-success for a relay binding-request, signed with the relay key; null otherwise.</summary>
        public static byte[] BuildBindingSuccess(byte[] request, byte[] relayKey)
        {
            ushort type;
            byte[] transactionId;
            if (relayKey == null || relayKey.Length == 0 ||
                !StunParse.StunMessageType(request, out type) ||
                type != StunCodec.MsgBindingRequest ||
                !StunParse.StunTransactionID(request, out transactionId) ||
                transactionId == null ||
                transactionId.Length != StunCodec.TransactionIdLength)
            {
                return null;
            }

            return StunCodec.EncodeStunRequest(StunCodec.MsgBindingSuccess, transactionId, null, relayKey, true);
        }

        public static IPEndPoint ToEndPoint(RelayMediaEndpoint endpoint)
        {
            if (endpoint == null || string.IsNullOrEmpty(endpoint.Ipv4))
            {
                return null;
            }

            IPAddress ip;
            if (!IPAddress.TryParse(endpoint.Ipv4, out ip))
            {
                return null;
            }

            return new IPEndPoint(ip, endpoint.Port);
        }

        /// <summary>Builds the E2E pipeline (or null when callKey/peer are missing).</summary>
        public static MediaPipeline CreateMediaPipeline(RelayMediaConfig config) => CreatePipeline(config);

        public static async Task RunAsync(
            IRelayMediaPipe channel,
            RelayMediaConfig config,
            RelayMediaOptions options,
            CancellationToken cancellationToken,
            MediaPipeline media = null)
        {
            if (channel == null)
            {
                throw new ArgumentNullException(nameof(channel));
            }

            if (config == null)
            {
                throw new ArgumentNullException(nameof(config));
            }

            options = options ?? new RelayMediaOptions();
            RelayMediaEndpoint endpoint = RelayMediaEndpointSelector.Select(config.Endpoints, config.Inbound);
            uint[] streamSsrcs;
            byte[] allocate = BuildAllocate(config, endpoint, out streamSsrcs);
            if (allocate == null)
            {
                throw new InvalidOperationException("Cannot build STUN allocate from the media config.");
            }

            if (media == null)
            {
                media = CreatePipeline(config);
            }

            MediaPipeline videoRecv = CreateVideoPipeline(config);
            if (options.VideoSender != null)
            {
                options.VideoSender.BindChannel(channel);
            }

            bool sendLoop = media != null && options.Encoder != null;
            string selfParticipant = SsrcDerivation.FormatE2ESrtpParticipantID(config.SelfLid ?? string.Empty);
            string peerParticipant = SsrcDerivation.FormatE2ESrtpParticipantID(config.PeerLid ?? string.Empty);
            Note(
                options,
                "allocate bytes=" + allocate.Length +
                " sendLoop=" + sendLoop +
                " hasCallKey=" + (config.CallKey != null && config.CallKey.Length > 0) +
                " selfPid=" + selfParticipant +
                " peerPid=" + peerParticipant +
                " capture=" + (options.Source != null) +
                " playback=" + (options.Sink != null) +
                " videoSink=" + (options.VideoSink != null) +
                " videoTx=" + (options.VideoSender != null));
            await channel.SendAsync(allocate, cancellationToken).ConfigureAwait(false);
            await channel.SendAsync(BuildConsentPing(), cancellationToken).ConfigureAwait(false);

            MediaSrtcpSender srtcp = null;
            if (media != null &&
                config.CallKey != null &&
                config.CallKey.Length > 0 &&
                !string.IsNullOrEmpty(config.SelfLid))
            {
                srtcp = new MediaSrtcpSender(config.CallKey, config.SelfLid, media.Ssrc, profileExtension: false);
            }

            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                CancellationToken ct = stop.Token;
                // Watch completes after ~900ms — must not join WhenAny or it tears the call down.
                Task silentWatch = SilentRelayWatchAsync(options, ct);
                Task statsWatch = StatsWatchAsync(media, options, ct);
                // meowcaller: reception reports feed the compound SR+SDES SRTCP.
                var reception = new RtcpReceptionStatsSet();
                MediaSrtcpReceiver srtcpRecv = null;
                if (config.CallKey != null &&
                    config.CallKey.Length > 0 &&
                    !string.IsNullOrEmpty(config.PeerLid))
                {
                    srtcpRecv = new MediaSrtcpReceiver(config.CallKey, config.PeerLid);
                }

                var loops = new List<Task>
                {
                    RecvLoopAsync(channel, config, media, videoRecv, options, reception, srtcpRecv, ct),
                    KeepaliveLoopAsync(channel, allocate, options.KeepalivePeriod, ct)
                };
                var loopNames = new List<string> { "recv", "keepalive" };
                if (sendLoop)
                {
                    loops.Add(SendLoopAsync(channel, media, options, ct));
                    loopNames.Add("send");
                }

                // SRTCP must NOT join WhenAny — a report fault must not tear down RTP
                // (meowcaller runs it as an independent goroutine).
                Task srtcpTask = null;
                if (srtcp != null && media != null)
                {
                    TimeSpan srtcpPeriod = options != null && options.SrtcpPeriod > TimeSpan.Zero
                        ? options.SrtcpPeriod
                        : DefaultSrtcpPeriod;
                    Note(options, "srtcp armed periodMs=" + (int)srtcpPeriod.TotalMilliseconds);
                    srtcpTask = SrtcpLoopAsync(channel, media, srtcp, reception, options, ct);
                }

                Task first = await Task.WhenAny(loops).ConfigureAwait(false);
                if (!cancellationToken.IsCancellationRequested)
                {
                    // Any loop ending stops them all; without this line media dies silently mid-call.
                    Exception fault = first.Exception != null ? first.Exception.GetBaseException() : null;
                    Note(
                        options,
                        "loop ended first=" + loopNames[loops.IndexOf(first)] +
                        (fault != null
                            ? " fault=" + fault.GetType().Name + ": " + fault.Message
                            : " status=" + first.Status));
                }

                _ = silentWatch;
                _ = statsWatch;
                stop.Cancel();
                try
                {
                    await Task.WhenAll(loops).ConfigureAwait(false);
                }
                catch
                {
                    // Siblings fail with cancellation or a torn-down channel; the cause is `first`.
                }

                if (srtcpTask != null)
                {
                    try
                    {
                        await srtcpTask.ConfigureAwait(false);
                    }
                    catch
                    {
                        // Isolated — already logged inside the loop.
                    }
                }

                if (first.IsFaulted && !cancellationToken.IsCancellationRequested)
                {
                    await first.ConfigureAwait(false);
                }
            }
        }

        private static MediaPipeline CreatePipeline(RelayMediaConfig config)
        {
            if (config.CallKey == null || config.CallKey.Length == 0 || string.IsNullOrEmpty(config.PeerLid))
            {
                return null;
            }

            string participantId = SsrcDerivation.FormatE2ESrtpParticipantID(config.SelfLid ?? string.Empty);
            uint ssrc = SsrcDerivation.DeriveWasmParticipantSsrc(config.CallId ?? string.Empty, participantId, 0);
            return new MediaPipeline(config.CallKey, config.SelfLid, config.PeerLid, ssrc, AudioFrameFormat.FrameSamples);
        }

        /// <summary>Separate E2E pipeline on the video SSRC (own send/recv ROC; meowcaller txVideoPipe).</summary>
        public static MediaPipeline CreateVideoPipeline(RelayMediaConfig config)
        {
            if (config == null ||
                config.CallKey == null ||
                config.CallKey.Length == 0 ||
                string.IsNullOrEmpty(config.PeerLid))
            {
                return null;
            }

            string participantId = SsrcDerivation.FormatE2ESrtpParticipantID(config.SelfLid ?? string.Empty);
            uint ssrc = SsrcDerivation.DeriveWasmParticipantSsrc(
                config.CallId ?? string.Empty,
                participantId,
                SsrcDerivation.VideoSlotWord);
            return new MediaPipeline(config.CallKey, config.SelfLid, config.PeerLid, ssrc, AudioFrameFormat.FrameSamples);
        }

        public static VideoSender CreateVideoSender(RelayMediaConfig config, Action<string> log = null)
        {
            MediaPipeline pipe = CreateVideoPipeline(config);
            if (pipe == null)
            {
                return null;
            }

            return new VideoSender(pipe, pipe.Ssrc, log);
        }

        private static async Task KeepaliveLoopAsync(
            IRelayMediaPipe channel,
            byte[] allocate,
            TimeSpan period,
            CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(period, cancellationToken).ConfigureAwait(false);
                await channel.SendAsync(allocate, cancellationToken).ConfigureAwait(false);
                await channel.SendAsync(BuildConsentPing(), cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// meowcaller engine_media.go: independent goroutine, ticker 1.5s, compound
        /// SR+SDES via sendMediaSrtcpReceptionReports (optional RR from reception).
        /// Eager first tick (Unison) then the same period — meowcaller NewTicker waits
        /// one period before the first fire; we send once immediately so the peer has
        /// an SRTCP session before the ~3s type=3 hammer.
        /// </summary>
        private static async Task SrtcpLoopAsync(
            IRelayMediaPipe channel,
            MediaPipeline media,
            MediaSrtcpSender srtcp,
            RtcpReceptionStatsSet reception,
            RelayMediaOptions options,
            CancellationToken cancellationToken)
        {
            TimeSpan period = options != null && options.SrtcpPeriod > TimeSpan.Zero
                ? options.SrtcpPeriod
                : DefaultSrtcpPeriod;
            bool firstNoted = false;
            bool secondNoted = false;
            bool rrArmedNoted = false;
            int tick = 0;
            int failCount = 0;
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    tick++;
                    ulong nowMs = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    RtcpSenderStats stats = media.SenderStats();
                    RtcpReceptionReport report = null;
                    if (reception != null)
                    {
                        IReadOnlyList<RtcpReceptionReport> reports = reception.Reports(nowMs);
                        if (reports != null && reports.Count > 0)
                        {
                            report = reports[0];
                        }
                    }

                    byte[] packet = srtcp.ProtectSenderReport(stats, nowMs, report);
                    await channel.SendAsync(packet, cancellationToken).ConfigureAwait(false);
                    if (!firstNoted)
                    {
                        firstNoted = true;
                        Note(
                            options,
                            "first SRTCP sender report bytes=" + packet.Length +
                            " packetsSent=" + stats.PacketsSent +
                            " hasRr=" + (report != null));
                    }
                    else if (!secondNoted)
                    {
                        secondNoted = true;
                        Note(
                            options,
                            "srtcp tick2 bytes=" + packet.Length +
                            " packetsSent=" + stats.PacketsSent +
                            " hasRr=" + (report != null) +
                            " lsr=" + (report != null ? report.LastSenderReport.ToString("X8") : "0"));
                    }
                    else if (tick == 3 || tick == 5 || (tick % 10) == 0)
                    {
                        Note(
                            options,
                            "srtcp tick n=" + tick +
                            " bytes=" + packet.Length +
                            " packetsSent=" + stats.PacketsSent);
                    }

                    if (!rrArmedNoted &&
                        report != null &&
                        report.LastSenderReport != 0)
                    {
                        rrArmedNoted = true;
                        Note(
                            options,
                            "srtcp rr armed packetsSent=" + stats.PacketsSent +
                            " lsr=" + report.LastSenderReport.ToString("X8") +
                            " dlsr=" + report.DelaySinceLastSenderReport);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    failCount++;
                    if (failCount == 1 || failCount == 5 || failCount == 20)
                    {
                        Note(
                            options,
                            "srtcp send failed count=" + failCount +
                            " — " + (ex.Message ?? ex.GetType().Name));
                    }
                }

                await Task.Delay(period, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Frame-paced from connect, not gated on capture: silence until real audio exists.</summary>
        private static async Task SendLoopAsync(
            IRelayMediaPipe channel,
            MediaPipeline media,
            RelayMediaOptions options,
            CancellationToken cancellationToken)
        {
            var silence = new float[AudioFrameFormat.FrameSamples];
            DateTime next = DateTime.UtcNow;
            while (!cancellationToken.IsCancellationRequested)
            {
                next += options.FrameInterval;
                TimeSpan wait = next - DateTime.UtcNow;
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
                }
                else if (-wait > options.FrameInterval)
                {
                    next = DateTime.UtcNow;
                }

                float[] frame = ResolveCaptureFrame(options) ?? silence;
                byte[] payload = options.Encoder.Encode(frame);
                if (payload == null)
                {
                    continue;
                }

                byte[] packet = media.ProtectAudio(payload);
                await channel.SendAsync(packet, cancellationToken).ConfigureAwait(false);
                if (media.PacketsSent == 1)
                {
                    Note(options, "first RTP sent to relay bytes=" + packet.Length);
                }
            }
        }

        private static async Task SilentRelayWatchAsync(RelayMediaOptions options, CancellationToken cancellationToken)
        {
            // meowcaller: inbound dies ~400ms without relay bind; warn at 400ms and 900ms.
            int[] delaysMs = { 400, 900 };
            for (int i = 0; i < delaysMs.Length; i++)
            {
                await Task.Delay(delaysMs[i] - (i == 0 ? 0 : delaysMs[i - 1]), cancellationToken)
                    .ConfigureAwait(false);
                if (Volatile.Read(ref options.RelayRxPackets) == 0)
                {
                    Note(
                        options,
                        "relay silent after allocate, no bytes back yet (allocate undelivered or rejected) afterMs=" +
                        delaysMs[i]);
                }
            }
        }

        /// <summary>
        /// Counters on their own timer, off the relay channel: when a call degrades, the
        /// counter that stops climbing shows which direction froze.
        /// </summary>
        private static async Task StatsWatchAsync(
            MediaPipeline media,
            RelayMediaOptions options,
            CancellationToken cancellationToken)
        {
            if (options == null)
            {
                return;
            }

            TimeSpan elapsed = TimeSpan.Zero;
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    TimeSpan step = elapsed < StatsDenseWindow ? StatsDensePeriod : StatsSparsePeriod;
                    await Task.Delay(step, cancellationToken).ConfigureAwait(false);
                    elapsed += step;
                    Note(
                        options,
                        "stats t=" + (int)elapsed.TotalSeconds + "s" +
                        " rx=" + Volatile.Read(ref options.RelayRxPackets) +
                        " rtpSent=" + (media != null ? media.PacketsSent : 0) +
                        " decoded=" + Volatile.Read(ref options.DecodedAudioFrames) +
                        " unprotectFail=" + Volatile.Read(ref options.UnprotectFailCount) +
                        " decodeFail=" + Volatile.Read(ref options.DecodeFailCount));
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private static async Task RecvLoopAsync(
            IRelayMediaPipe channel,
            RelayMediaConfig config,
            MediaPipeline media,
            MediaPipeline videoRecv,
            RelayMediaOptions options,
            RtcpReceptionStatsSet reception,
            MediaSrtcpReceiver srtcpRecv,
            CancellationToken cancellationToken)
        {
            bool allocateSuccessNoted = false;
            bool allocateErrorNoted = false;
            bool bindingAnsweredNoted = false;
            int firstUnprotectNoted = 0;
            int readySignaled = 0;
            int firstPeerSrtcpNoted = 0;
            int peerSrtcpAuthFail = 0;
            var playout = new PcmFrameRebuffer(AudioFrameFormat.FrameSamples);
            var videoAssembler = new H264AccessUnitAssembler();
            while (!cancellationToken.IsCancellationRequested)
            {
                byte[] packet = await channel.RecvAsync(cancellationToken).ConfigureAwait(false);
                if (packet == null)
                {
                    return;
                }

                Interlocked.Increment(ref options.RelayRxPackets);

                switch (RelayPacketClassifier.ClassifyRelayPacket(packet))
                {
                    case RelayPacketKind.Stun:
                        if (!allocateSuccessNoted && StunParse.IsAllocateOrBindingSuccess(packet))
                        {
                            allocateSuccessNoted = true;
                            Note(options, "stun allocate/binding success bytes=" + packet.Length);
                        }
                        else if (!allocateErrorNoted && StunParse.IsAllocateError(packet))
                        {
                            allocateErrorNoted = true;
                            Note(options, "stun allocate error bytes=" + packet.Length);
                        }

                        byte[] response = BuildBindingSuccess(packet, config.RelayKey);
                        if (response != null)
                        {
                            await channel.SendAsync(response, cancellationToken).ConfigureAwait(false);
                            if (!bindingAnsweredNoted)
                            {
                                bindingAnsweredNoted = true;
                                Note(options, "binding request answered bytes=" + response.Length);
                            }
                        }

                        break;
                    case RelayPacketKind.Rtcp:
                        // meowcaller: authenticate peer SRTCP and ObserveSenderReport for LSR/DLSR.
                        HandlePeerSrtcp(
                            packet,
                            srtcpRecv,
                            reception,
                            media != null ? media.Ssrc : 0,
                            options,
                            ref firstPeerSrtcpNoted,
                            ref peerSrtcpAuthFail);
                        break;
                    case RelayPacketKind.Rtp:
                        if (IsH264PayloadType(packet))
                        {
                            PlayVideoRtp(
                                packet,
                                videoRecv,
                                options,
                                videoAssembler,
                                firstUnprotectGate: () => Interlocked.Exchange(ref firstUnprotectNoted, 1) == 0);
                        }
                        else
                        {
                            await PlayRtpAsync(
                                packet,
                                media,
                                options,
                                reception,
                                playout,
                                cancellationToken,
                                firstUnprotectGate: () => Interlocked.Exchange(ref firstUnprotectNoted, 1) == 0,
                                readyGate: () => Interlocked.Exchange(ref readySignaled, 1) == 0)
                                .ConfigureAwait(false);
                        }

                        break;
                }
            }
        }

        /// <summary>meowcaller RelayPacketRtcp branch — peer SR timing into reception stats.</summary>
        private static void HandlePeerSrtcp(
            byte[] packet,
            MediaSrtcpReceiver srtcpRecv,
            RtcpReceptionStatsSet reception,
            uint localSsrc,
            RelayMediaOptions options,
            ref int firstPeerSrtcpNoted,
            ref int peerSrtcpAuthFail)
        {
            if (srtcpRecv == null || packet == null)
            {
                return;
            }

            uint senderSsrc;
            if (!RtcpPacket.TryParseRtcpSenderSsrc(packet, out senderSsrc))
            {
                return;
            }

            byte clearPt = packet.Length > 1 ? packet[1] : (byte)0;
            byte[] plain;
            uint index;
            if (!srtcpRecv.TryUnprotect(senderSsrc, packet, out plain, out index))
            {
                peerSrtcpAuthFail++;
                if (peerSrtcpAuthFail == 1 || peerSrtcpAuthFail == 10 || peerSrtcpAuthFail == 50)
                {
                    Note(
                        options,
                        "peer SRTCP auth failed count=" + peerSrtcpAuthFail +
                        " ssrc=" + senderSsrc.ToString("X8") +
                        " pt=" + clearPt);
                }

                return;
            }

            if (reception == null || plain == null)
            {
                return;
            }

            uint reportSsrc;
            uint ntpSeconds;
            uint ntpFraction;
            string srFate = "no-sr";
            if (RtcpPacket.TryParseSenderReportTiming(plain, out reportSsrc, out ntpSeconds, out ntpFraction))
            {
                ulong nowMs = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                srFate = reception.ObserveSenderReport(reportSsrc, ntpSeconds, ntpFraction, nowMs)
                    ? "lsr-applied"
                    : "lsr-pending";
            }

            int noted = Interlocked.Increment(ref firstPeerSrtcpNoted);
            // firstPeerSrtcpNoted doubles as a 1-based counter after the first Exchange pattern;
            // keep the first lines plus sparse follow-ups (phone often sends RR before any SR).
            // fb= is what the phone reports about our stream: c208/rr naming "us" means our RTP
            // reaches it; hseq should climb with our packetsSent.
            if (noted <= 10 || (noted % 10) == 0)
            {
                Note(
                    options,
                    (noted == 1 ? "first peer SRTCP" : "peer SRTCP") +
                    " n=" + noted +
                    " bytes=" + packet.Length +
                    " plain=" + plain.Length +
                    " ssrc=" + senderSsrc.ToString("X8") +
                    " index=" + index +
                    " pt=" + clearPt +
                    " " + DescribeRtcpPt(clearPt) +
                    " " + srFate +
                    " local=" + localSsrc.ToString("X8") +
                    " fb=" + RtcpPacket.DescribeFeedbackAbout(plain, localSsrc));
            }
        }

        private static string DescribeRtcpPt(byte pt)
        {
            switch (pt)
            {
                case RtcpPacket.RtcpPtSr:
                    return "SR";
                case 201:
                    return "RR";
                case RtcpPacket.RtcpPtSdes:
                    return "SDES";
                case RtcpPacket.RtcpPtWaCompact:
                    return "WA208";
                case RtcpPacket.RtcpPtWaCompact2:
                    return "WA209";
                default:
                    return "pt";
            }
        }

        private static float[] ResolveCaptureFrame(RelayMediaOptions options)
        {
            if (options.NextFrame != null)
            {
                return options.NextFrame();
            }

            return options.Source != null ? options.Source.TryReadFrame() : null;
        }

        private static void Note(RelayMediaOptions options, string detail)
        {
            if (options == null || options.Log == null || string.IsNullOrEmpty(detail))
            {
                return;
            }

            try
            {
                options.Log(detail);
            }
            catch
            {
            }
        }

        private static bool IsH264PayloadType(byte[] packet)
        {
            // RTP fixed header byte 1 = marker|PT; WARP tag is trailing — PT is in the clear.
            if (packet == null || packet.Length < 12)
            {
                return false;
            }

            return (packet[1] & 0x7f) == RtpPacket.RtpPayloadTypeH264;
        }

        private static void PlayVideoRtp(
            byte[] packet,
            MediaPipeline videoRecv,
            RelayMediaOptions options,
            H264AccessUnitAssembler assembler,
            Func<bool> firstUnprotectGate)
        {
            if (videoRecv == null || options == null || assembler == null)
            {
                return;
            }

            RtpHeader header;
            byte[] payload;
            if (!videoRecv.TryUnprotectAudio(packet, out header, out payload) ||
                header.PayloadType != RtpPacket.RtpPayloadTypeH264)
            {
                int fails = Interlocked.Increment(ref options.UnprotectFailCount);
                if (fails == 1 || fails == 10 || fails == 50)
                {
                    Note(options, "video rtp unprotect reject count=" + fails);
                }

                return;
            }

            if (firstUnprotectGate != null && firstUnprotectGate())
            {
                Note(
                    options,
                    "first video RTP unprotect ok bytes=" + packet.Length +
                    " ssrc=" + header.Ssrc.ToString("X8") +
                    " seq=" + header.SequenceNumber);
            }

            Tuple<byte[], bool, bool> pushed = assembler.Push(header.SequenceNumber, header.Marker, payload);
            if (pushed.Item3 && options.VideoSender != null)
            {
                options.VideoSender.RequestKeyframe();
            }

            if (!pushed.Item2 || pushed.Item1 == null)
            {
                return;
            }

            Interlocked.Increment(ref options.DecodedVideoFrames);

            int? rotationTurns = null;
            if (header.VideoExtension != null)
            {
                int turns = header.VideoExtension.DisplayOrientation();
                rotationTurns = turns;
                Action<int> orientationSink = options.OnPeerVideoOrientation;
                if (orientationSink != null)
                {
                    try
                    {
                        orientationSink(turns);
                    }
                    catch (Exception ex)
                    {
                        Note(
                            options,
                            "video orientation sink failed — " + ex.GetType().Name + ": " + ex.Message);
                    }
                }
            }

            ICallVideoSink sink = options.VideoSink;
            if (sink == null)
            {
                return;
            }

            try
            {
                sink.WriteAccessUnit(pushed.Item1, rotationTurns);
            }
            catch (Exception ex)
            {
                Note(options, "video sink write failed — " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static async Task PlayRtpAsync(
            byte[] packet,
            MediaPipeline media,
            RelayMediaOptions options,
            RtcpReceptionStatsSet reception,
            PcmFrameRebuffer playout,
            CancellationToken cancellationToken,
            Func<bool> firstUnprotectGate,
            Func<bool> readyGate)
        {
            if (media == null || options == null)
            {
                return;
            }

            RtpHeader header;
            byte[] payload;
            if (!media.TryUnprotectAudio(packet, out header, out payload) ||
                !RtpPacket.IsWhatsappOpusRtpPayload(header.PayloadType))
            {
                int fails = Interlocked.Increment(ref options.UnprotectFailCount);
                if (fails == 1 || fails == 10 || fails == 50)
                {
                    Note(options, "rtp unprotect/decode reject count=" + fails);
                }

                return;
            }

            if (reception != null)
            {
                ulong nowMs = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                reception.Observe(
                    header.Ssrc,
                    header.SequenceNumber,
                    header.Timestamp,
                    nowMs,
                    (uint)AudioFrameFormat.SampleRate);
            }

            if (firstUnprotectGate != null && firstUnprotectGate())
            {
                Note(
                    options,
                    "first RTP unprotect ok bytes=" + packet.Length +
                    " ssrc=" + header.Ssrc.ToString("X8") +
                    " seq=" + header.SequenceNumber);
            }

            if (options.Decoder == null || options.Sink == null)
            {
                // No playback device: peer audio still authenticates, so the call is up.
                SignalMediaReady(options, readyGate, "first RTP authenticated, no playback (media ready)");
                return;
            }

            // One undecodable packet is a gap; letting it fault the receive loop ends the call's media.
            float[] pcm;
            try
            {
                pcm = options.Decoder.Decode(payload);
            }
            catch (Exception ex)
            {
                int fails = Interlocked.Increment(ref options.DecodeFailCount);
                if (fails == 1 || fails == 10 || fails == 50)
                {
                    Note(
                        options,
                        "rtp decode failed count=" + fails +
                        " bytes=" + payload.Length +
                        " — " + ex.GetType().Name + ": " + ex.Message);
                }

                return;
            }

            if (pcm == null)
            {
                return;
            }

            Interlocked.Increment(ref options.DecodedAudioFrames);
            SignalMediaReady(options, readyGate, "first RTP decoded (media ready)");
            foreach (float[] frame in playout.Push(pcm))
            {
                await options.Sink.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
            }
        }

        private static void SignalMediaReady(RelayMediaOptions options, Func<bool> readyGate, string detail)
        {
            if (readyGate == null || !readyGate())
            {
                return;
            }

            Note(options, detail);
            Action ready = options.OnFirstDecodedAudio;
            if (ready == null)
            {
                return;
            }

            try
            {
                ready();
            }
            catch
            {
            }
        }

        private static byte[] RandomTxId()
        {
            var tx = new byte[StunCodec.TransactionIdLength];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(tx);
            }

            return tx;
        }

        private static uint RandomUInt32()
        {
            var buf = new byte[4];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(buf);
            }

            return BitConverter.ToUInt32(buf, 0);
        }
    }
}
