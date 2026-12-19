using System.Reflection;
using System.Threading.Tasks;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Models;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Messages;
using Xunit;

namespace Unison.Core.Tests.Messages
{
    public class IncomingMessagePumpTests
    {
        [Fact]
        public async Task Enqueue_live_then_snapshot_shows_live_depth()
        {
            // The drain would take a lone item before the snapshot; a blocked first item holds it.
            IMessageWireIngress ingress = DispatchProxy.Create<IMessageWireIngress, BlockingIngress>();
            var gate = new TaskCompletionSource<bool>();
            ((BlockingIngress)(object)ingress).Gate = gate;
            var pump = new IncomingMessagePump(() => ingress);

            pump.Enqueue(new IncomingDecryptedNotifyRequest { MessageId = "blocker", FromJid = "1@s.whatsapp.net" });
            for (int i = 0; i < 100 && pump.Snapshot().CurrentMessageId != "blocker"; i++)
            {
                await Task.Delay(20);
            }

            pump.Enqueue(
                new IncomingDecryptedNotifyRequest
                {
                    MessageId = "m1",
                    FromJid = "1@s.whatsapp.net",
                    IsOffline = false
                });

            var snap = pump.Snapshot();
            gate.SetResult(true);
            Assert.Equal("blocker", snap.CurrentMessageId);
            Assert.Equal(1, snap.LiveDepth);
            Assert.Equal(0, snap.OfflineDepth);
            Assert.True(snap.Running);
        }

        public class BlockingIngress : DispatchProxy
        {
            public TaskCompletionSource<bool> Gate { get; set; }

            protected override object Invoke(MethodInfo targetMethod, object[] args) =>
                targetMethod.Name == nameof(IMessageWireIngress.NotifyIncomingDecryptedAsync)
                    ? Gate.Task
                    : null;
        }

        [Fact]
        public async Task Drain_with_no_facade_still_finishes_item()
        {
            var pump = new IncomingMessagePump(() => null);
            pump.Enqueue(
                new IncomingDecryptedNotifyRequest
                {
                    MessageId = "m2",
                    FromJid = "1@s.whatsapp.net",
                    IsOffline = true
                });

            // Pump Task.Run starts drain; give it a moment to drop the missing-façade item.
            await pump.WaitForDrainAsync(2000);

            var snap = pump.Snapshot();
            Assert.Equal(0, snap.LiveDepth);
            Assert.Equal(0, snap.OfflineDepth);
        }
    }
}
