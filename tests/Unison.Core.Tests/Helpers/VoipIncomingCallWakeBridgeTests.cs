using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers.Calls;
using Unison.Core.Models;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class VoipIncomingCallWakeBridgeTests
    {
        [Fact]
        public async Task System_answer_answers_the_call_and_requests_foreground()
        {
            var calls = new FakeCalls();
            var system = new FakeSystemCalls();
            var visibility = new FakeVisibility { IsWindowVisible = false };
            string brought = null;
            var bridge = new VoipIncomingCallWakeBridge(
                calls,
                system,
                visibility,
                call => call.PeerJid,
                callId =>
                {
                    brought = callId;
                    return Task.CompletedTask;
                });
            bridge.Start();

            calls.Publish(new ActiveCallSnapshot(
                "c9",
                "5511@s.whatsapp.net",
                "5511@s.whatsapp.net",
                isInbound: true,
                isVideo: false,
                ActiveCallPhase.Ringing));
            system.RaiseAnswer("c9");
            await Task.Delay(50);

            Assert.Equal(1, calls.AnswerCount);
            Assert.Equal("c9", brought);
        }

        [Fact]
        public void Live_media_phase_notifies_system_call_active_for_routing()
        {
            var calls = new FakeCalls();
            var system = new FakeSystemCalls();
            var bridge = new VoipIncomingCallWakeBridge(
                calls,
                system,
                new FakeVisibility { IsWindowVisible = true },
                call => "Nelma",
                _ => Task.CompletedTask);
            bridge.Start();

            calls.Publish(new ActiveCallSnapshot(
                "c-live",
                "5511@s.whatsapp.net",
                "5511@s.whatsapp.net",
                isInbound: true,
                isVideo: false,
                ActiveCallPhase.Active));

            Assert.Equal("c-live", system.MediaActiveCallId);
            Assert.Equal("c-live", system.CurrentCallId);
        }

        [Fact]
        public void Video_ring_when_window_hidden_requests_system_incoming_ui()
        {
            var calls = new FakeCalls();
            var system = new FakeSystemCalls();
            var bridge = new VoipIncomingCallWakeBridge(
                calls,
                system,
                new FakeVisibility { IsWindowVisible = false },
                call => "Video Peer",
                _ => Task.CompletedTask);
            bridge.Start();

            calls.Publish(new ActiveCallSnapshot(
                "c-video",
                "5511@s.whatsapp.net",
                "5511@s.whatsapp.net",
                isInbound: true,
                isVideo: true,
                ActiveCallPhase.Ringing));

            Assert.Equal("c-video", system.CurrentCallId);
            Assert.True(system.LastRingWasVideo);
        }

        [Fact]
        public void System_ring_uses_resolved_phone_not_raw_lid_jid()
        {
            var calls = new FakeCalls();
            var system = new FakeSystemCalls();
            var bridge = new VoipIncomingCallWakeBridge(
                calls,
                system,
                new FakeVisibility { IsWindowVisible = false },
                call => "Maria",
                _ => Task.CompletedTask,
                resolveContactNumber: _ => "+5511988887777");
            bridge.Start();

            calls.Publish(new ActiveCallSnapshot(
                "c-lid",
                "123456789012345@lid",
                "123456789012345@lid",
                isInbound: true,
                isVideo: false,
                ActiveCallPhase.Ringing));

            Assert.Equal("c-lid", system.CurrentCallId);
            Assert.Equal("+5511988887777", system.LastContactNumber);
            Assert.Equal("Maria", system.LastContactName);
        }

        [Fact]
        public void Video_live_media_phase_notifies_system_call_active()
        {
            var calls = new FakeCalls();
            var system = new FakeSystemCalls();
            var bridge = new VoipIncomingCallWakeBridge(
                calls,
                system,
                new FakeVisibility { IsWindowVisible = true },
                call => "Video Peer",
                _ => Task.CompletedTask);
            bridge.Start();

            calls.Publish(new ActiveCallSnapshot(
                "c-video-live",
                "5511@s.whatsapp.net",
                "5511@s.whatsapp.net",
                isInbound: true,
                isVideo: true,
                ActiveCallPhase.Active));

            Assert.Equal("c-video-live", system.MediaActiveCallId);
        }

        private sealed class FakeCalls : ICallService
        {
            public ActiveCallSnapshot ActiveCall { get; private set; }
            public int AnswerCount;

            public event EventHandler ActiveCallChanged;

            public bool IsMediaAvailable => false;

            public bool WasJoinedOnThisDevice(string callId) => false;

            public int GetJoinedDurationSeconds(string callId) => 0;

            public bool TryGetLocalCallIsInbound(string callId, out bool isInbound)
            {
                isInbound = false;
                return false;
            }

            public void Publish(ActiveCallSnapshot call)
            {
                ActiveCall = call;
                ActiveCallChanged?.Invoke(this, EventArgs.Empty);
            }

            public Task StartOutgoingAudioCallAsync(
                string peerJid,
                CancellationToken cancellationToken = default(CancellationToken)) =>
                Task.CompletedTask;

            public Task StartOutgoingVideoCallAsync(
                string peerJid,
                CancellationToken cancellationToken = default(CancellationToken)) =>
                Task.CompletedTask;

            public Task AnswerActiveCallAsync(CancellationToken cancellationToken = default(CancellationToken))
            {
                AnswerCount++;
                if (ActiveCall != null)
                {
                    ActiveCall = ActiveCall.With(phase: ActiveCallPhase.Connecting);
                    ActiveCallChanged?.Invoke(this, EventArgs.Empty);
                }

                return Task.CompletedTask;
            }

            public Task EndActiveCallAsync(CancellationToken cancellationToken = default(CancellationToken)) =>
                Task.CompletedTask;

            public void SetMuted(bool muted)
            {
            }

            public void SetSpeakerOn(bool on)
            {
            }

            public void SetBluetoothOn(bool on)
            {
            }

            public void SetAnswerWithVideo(bool enabled)
            {
            }

            public void NotifyCallEvents(IReadOnlyList<CallEventNotifyRequest> events)
            {
            }

            public Task RejectAsync(
                string callId,
                string peerJid,
                string callCreatorJid,
                CancellationToken cancellationToken = default(CancellationToken)) =>
                Task.CompletedTask;

            public Task HangupAsync(
                string callId,
                string peerJid,
                string callCreatorJid,
                string reason = null,
                CancellationToken cancellationToken = default(CancellationToken)) =>
                Task.CompletedTask;

            public Task RequestVideoUpgradeAsync(CancellationToken cancellationToken = default(CancellationToken)) =>
                Task.CompletedTask;

            public Task AcceptVideoUpgradeAsync(CancellationToken cancellationToken = default(CancellationToken)) =>
                Task.CompletedTask;

            public Task RejectVideoUpgradeAsync(CancellationToken cancellationToken = default(CancellationToken)) =>
                Task.CompletedTask;

            public Task StopVideoAsync(CancellationToken cancellationToken = default(CancellationToken)) =>
                Task.CompletedTask;

            public Task SetVideoEnabledAsync(bool enabled, CancellationToken cancellationToken = default(CancellationToken)) =>
                Task.CompletedTask;

            public bool TrySendVideoFrame(byte[] annexBAccessUnit, TimeSpan frameDuration) => false;
        }

        private sealed class FakeSystemCalls : IVoipSystemCallHost
        {
            public bool IsAvailable => true;

            public string CurrentCallId { get; private set; }

            public event EventHandler<VoipSystemCallIdEventArgs> AnswerRequested;

            public event EventHandler<VoipSystemCallIdEventArgs> RejectRequested;

            public Task EnsureResourcesReservedAsync() => Task.CompletedTask;

            public bool LastRingWasVideo { get; private set; }

            public string LastContactName { get; private set; }

            public string LastContactNumber { get; private set; }

            public void RingIncoming(VoipSystemIncomingRequest request)
            {
                CurrentCallId = request?.CallId;
                LastRingWasVideo = request != null && request.IsVideo;
                LastContactName = request?.ContactName;
                LastContactNumber = request?.ContactNumber;
            }

            public void NotifyEnded(string callId)
            {
                CurrentCallId = null;
            }

            public void NotifyMediaActive(string callId, string contactName, string contactNumber)
            {
                MediaActiveCallId = callId;
                if (string.IsNullOrWhiteSpace(CurrentCallId))
                {
                    CurrentCallId = callId;
                }
            }

            public string MediaActiveCallId { get; private set; }

            public void RaiseAnswer(string callId) =>
                AnswerRequested?.Invoke(this, new VoipSystemCallIdEventArgs(callId));
        }

        private sealed class FakeVisibility : IAppVisibility
        {
            public bool IsWindowVisible { get; set; }

            public event EventHandler Changed;
        }
    }
}
