// =============================================================================
// Secret-encrypted live edits: key derivation + AES-GCM round trip, PN/LID
// sender fallback, classification, and messageSecret capture from history.
// =============================================================================
using System.Linq;
using System.Text;
using Google.Protobuf;
using Proto;
using Unison.Baileys.Crypto;
using Unison.Core.Models;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public sealed class MessageSecretEditTests
    {
        private const string Pn = "15551230000@s.whatsapp.net";
        private const string Lid = "181652168929523@lid";
        private static readonly byte[] Secret = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        private static readonly byte[] Iv = Enumerable.Range(100, 12).Select(i => (byte)i).ToArray();

        private static Message SecretEdit(string targetId, Message replacement, string keyedSender)
        {
            byte[] key = MessageSecretEdit.DeriveKey(Secret, targetId, keyedSender, keyedSender);
            byte[] payload = CryptoUtils.AesGcmEncrypt(replacement.ToByteArray(), key, Iv, null);
            return new Message
            {
                SecretEncryptedMessage = new Message.Types.SecretEncryptedMessage
                {
                    TargetMessageKey = new MessageKey { Id = targetId, RemoteJid = Pn },
                    EncPayload = ByteString.CopyFrom(payload),
                    EncIv = ByteString.CopyFrom(Iv),
                    SecretEncType = Message.Types.SecretEncryptedMessage.Types.SecretEncType.MessageEdit
                }
            };
        }

        [Fact]
        public void Decrypts_edit_keyed_with_the_lid_when_pn_is_tried_first()
        {
            Message edit = SecretEdit("orig-1", new Message { Conversation = "now edited" }, Lid);
            Message.Types.SecretEncryptedMessage enc = MessageSecretEdit.GetEdit(edit);

            Message plain = MessageSecretEdit.TryDecrypt(enc, "orig-1", Secret, new[] { Pn, "181652168929523:7@lid" });

            Assert.NotNull(plain);
            Assert.Equal("now edited", MessageSecretEdit.ReadText(plain));
        }

        [Fact]
        public void Wrong_secret_does_not_decrypt()
        {
            Message edit = SecretEdit("orig-1", new Message { Conversation = "x" }, Pn);
            byte[] other = Enumerable.Repeat((byte)9, 32).ToArray();

            Assert.Null(MessageSecretEdit.TryDecrypt(MessageSecretEdit.GetEdit(edit), "orig-1", other, new[] { Pn }));
        }

        [Fact]
        public void Classifies_only_message_edit_secret_envelopes_as_edits()
        {
            Message edit = SecretEdit("orig-1", new Message { Conversation = "x" }, Pn);
            Message eventEdit = edit.Clone();
            eventEdit.SecretEncryptedMessage.SecretEncType =
                Message.Types.SecretEncryptedMessage.Types.SecretEncType.EventEdit;

            Assert.Equal(IncomingEnvelopeKind.MessageEdit, IncomingEnvelopeDisposition.ClassifyChatControl(edit));
            Assert.NotEqual(IncomingEnvelopeKind.MessageEdit, IncomingEnvelopeDisposition.ClassifyChatControl(eventEdit));
        }

        [Fact]
        public void Reads_secret_from_device_sent_original()
        {
            var original = new Message
            {
                DeviceSentMessage = new Message.Types.DeviceSentMessage
                {
                    Message = new Message
                    {
                        Conversation = "hi",
                        MessageContextInfo = new MessageContextInfo { MessageSecret = ByteString.CopyFrom(Secret) }
                    }
                }
            };

            Assert.Equal(Secret, MessageSecretEdit.ReadSecret(original));
        }

        [Fact]
        public void History_collects_message_secrets()
        {
            var conv = new Conversation { Id = Pn };
            conv.Messages.Add(new HistorySyncMsg
            {
                Message = new WebMessageInfo
                {
                    Key = new MessageKey { Id = "orig", RemoteJid = Pn },
                    Message = new Message { Conversation = "original" },
                    MessageTimestamp = 1_700_000_000,
                    MessageSecret = ByteString.CopyFrom(Secret)
                }
            });
            var sync = new HistorySync();
            sync.Conversations.Add(conv);

            HistoryMessageWriteBatch batch = HistoryMessageBuilder.Build(sync, "sync-1");

            HistoryMessageSecret secret = Assert.Single(batch.Secrets);
            Assert.Equal("orig", secret.MessageId);
            Assert.Equal(Secret, secret.Secret);
        }
    }
}
