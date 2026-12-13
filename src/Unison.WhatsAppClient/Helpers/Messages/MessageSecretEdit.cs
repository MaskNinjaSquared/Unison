// =============================================================================
// MessageSecretEdit
//
// Current WhatsApp clients send live edits as secretEncryptedMessage
// (SecretEncType MESSAGE_EDIT): the new content is AES-256-GCM encrypted with a
// key derived from the original message's 32-byte messageSecret
// (whatsmeow msgsecret.go / Baileys messages-recv). History sync delivers the
// same edit already decrypted as a plain protocolMessage, so only the live path
// needs this. No WinRT: crypto comes from Unison.Baileys.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Text;
using Google.Protobuf;
using Proto;
using Unison.Baileys.Crypto;

namespace Unison.WhatsAppClient.Helpers
{
    public static class MessageSecretEdit
    {
        private const string EditUseCase = "Message Edit";

        /// <summary>The <c>messageSecret</c> an original carries, looking through wrappers.</summary>
        public static byte[] ReadSecret(Message message)
        {
            Message current = message;
            for (int i = 0; i < 6 && current != null; i++)
            {
                ByteString secret = current.MessageContextInfo?.MessageSecret;
                if (secret != null && secret.Length > 0)
                {
                    return secret.ToByteArray();
                }

                Message inner = current.DeviceSentMessage?.Message
                    ?? current.EphemeralMessage?.Message
                    ?? current.ViewOnceMessage?.Message
                    ?? current.ViewOnceMessageV2?.Message
                    ?? current.ViewOnceMessageV2Extension?.Message
                    ?? current.DocumentWithCaptionMessage?.Message;
                current = inner;
            }

            return null;
        }

        /// <summary>The secret-encrypted edit envelope, or null.</summary>
        public static Message.Types.SecretEncryptedMessage GetEdit(Message message)
        {
            Message.Types.SecretEncryptedMessage enc =
                message?.SecretEncryptedMessage ?? ProtoMessageUnwrap.Run(message)?.SecretEncryptedMessage;
            return enc != null &&
                   enc.HasSecretEncType &&
                   enc.SecretEncType == Message.Types.SecretEncryptedMessage.Types.SecretEncType.MessageEdit
                ? enc
                : null;
        }

        public static bool IsPayload(Message message)
        {
            return GetEdit(message) != null;
        }

        /// <summary>
        /// Decrypts an edit. The sender is both the original author and the editor; it may have
        /// been addressed under its PN or its LID, so every pairing of <paramref name="senderJids"/>
        /// is tried until the GCM tag checks out.
        /// </summary>
        public static Message TryDecrypt(
            Message.Types.SecretEncryptedMessage enc,
            string targetMessageId,
            byte[] messageSecret,
            IEnumerable<string> senderJids)
        {
            if (enc == null ||
                messageSecret == null ||
                messageSecret.Length == 0 ||
                string.IsNullOrWhiteSpace(targetMessageId) ||
                enc.EncPayload == null ||
                enc.EncPayload.Length == 0 ||
                enc.EncIv == null ||
                enc.EncIv.Length == 0)
            {
                return null;
            }

            List<string> senders = NonAdDistinct(senderJids);
            byte[] payload = enc.EncPayload.ToByteArray();
            byte[] iv = enc.EncIv.ToByteArray();
            for (int o = 0; o < senders.Count; o++)
            {
                for (int m = 0; m < senders.Count; m++)
                {
                    byte[] plain = TryDecryptWith(payload, iv, messageSecret, targetMessageId, senders[o], senders[m]);
                    if (plain == null)
                    {
                        continue;
                    }

                    try
                    {
                        return Message.Parser.ParseFrom(plain);
                    }
                    catch (InvalidProtocolBufferException)
                    {
                        return null;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// The text the edit sets. The plaintext is either the replacement message itself or a
        /// protocolMessage MESSAGE_EDIT wrapping it; both are accepted.
        /// </summary>
        public static string ReadText(Message decrypted)
        {
            string ignoredTarget;
            string text;
            if (IncomingMessageEdit.TryRead(decrypted, out ignoredTarget, out text))
            {
                return text;
            }

            return IncomingMessageEdit.ReadText(decrypted);
        }

        public static byte[] DeriveKey(byte[] messageSecret, string targetMessageId, string originalSender, string modificationSender)
        {
            byte[] info = Encoding.UTF8.GetBytes(
                targetMessageId + originalSender + modificationSender + EditUseCase);
            return CryptoUtils.Hkdf(messageSecret, 32, null, info);
        }

        /// <summary><c>user@server</c> with any <c>:device</c> / <c>_agent</c> suffix removed.</summary>
        public static string ToNonAd(string jid)
        {
            if (string.IsNullOrWhiteSpace(jid))
            {
                return null;
            }

            string trimmed = jid.Trim();
            int at = trimmed.IndexOf('@');
            if (at <= 0)
            {
                return null;
            }

            string user = trimmed.Substring(0, at);
            string server = trimmed.Substring(at + 1);
            int cut = user.IndexOfAny(new[] { ':', '_' });
            if (cut > 0)
            {
                user = user.Substring(0, cut);
            }

            return user + "@" + server;
        }

        private static byte[] TryDecryptWith(
            byte[] payload,
            byte[] iv,
            byte[] messageSecret,
            string targetMessageId,
            string originalSender,
            string modificationSender)
        {
            try
            {
                byte[] key = DeriveKey(messageSecret, targetMessageId, originalSender, modificationSender);
                return CryptoUtils.AesGcmDecrypt(payload, key, iv, null);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static List<string> NonAdDistinct(IEnumerable<string> jids)
        {
            var list = new List<string>();
            if (jids == null)
            {
                return list;
            }

            foreach (string jid in jids)
            {
                string bare = ToNonAd(jid);
                if (bare != null && !list.Contains(bare))
                {
                    list.Add(bare);
                }
            }

            return list;
        }
    }
}
