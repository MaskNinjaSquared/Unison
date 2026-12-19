// =============================================================================
// BackgroundAuthLoader
//
// Reads the same LocalSettings JSON AuthStore writes (AuthStateDto shape) into
// a Baileys AuthState for Spike C2 silent connect. No WhatsAppClient reference.
// =============================================================================
using System;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Unison.Baileys.Client;
using Unison.Baileys.Crypto;
using Windows.Storage;

namespace Unison.Background
{
    internal static class BackgroundAuthLoader
    {
        private const string AuthContainerName = "WhatsAppAuth";
        private const string AuthStateKey = "auth_state";

        public static async Task<AuthState> TryLoadRegisteredAsync()
        {
            try
            {
                ApplicationDataContainer root = ApplicationData.Current.LocalSettings;
                if (!root.Containers.ContainsKey(AuthContainerName))
                {
                    return null;
                }

                object raw = root.Containers[AuthContainerName].Values[AuthStateKey];
                string json = raw as string;
                if (string.IsNullOrWhiteSpace(json))
                {
                    return null;
                }

                AuthStateDto dto = JsonConvert.DeserializeObject<AuthStateDto>(json);
                if (dto == null || !dto.Registered || string.IsNullOrWhiteSpace(dto.MeId))
                {
                    return null;
                }

                if (string.IsNullOrEmpty(dto.NoiseKeyPrivate) ||
                    string.IsNullOrEmpty(dto.NoiseKeyPublic) ||
                    string.IsNullOrEmpty(dto.SignedIdentityKeyPrivate) ||
                    string.IsNullOrEmpty(dto.SignedIdentityKeyPublic) ||
                    string.IsNullOrEmpty(dto.SignedPreKeyPrivate) ||
                    string.IsNullOrEmpty(dto.SignedPreKeyPublic) ||
                    string.IsNullOrEmpty(dto.SignedPreKeySignature))
                {
                    return null;
                }

                return new AuthState
                {
                    NoiseKey = new KeyPair(
                        Convert.FromBase64String(dto.NoiseKeyPrivate),
                        Convert.FromBase64String(dto.NoiseKeyPublic)),
                    SignedIdentityKey = new KeyPair(
                        Convert.FromBase64String(dto.SignedIdentityKeyPrivate),
                        Convert.FromBase64String(dto.SignedIdentityKeyPublic)),
                    PairingEphemeralKeyPair =
                        !string.IsNullOrEmpty(dto.PairingEphemeralPrivate) &&
                        !string.IsNullOrEmpty(dto.PairingEphemeralPublic)
                            ? new KeyPair(
                                Convert.FromBase64String(dto.PairingEphemeralPrivate),
                                Convert.FromBase64String(dto.PairingEphemeralPublic))
                            : null,
                    SignedPreKey = new SignedPreKeyData
                    {
                        KeyId = dto.SignedPreKeyId,
                        KeyPair = new KeyPair(
                            Convert.FromBase64String(dto.SignedPreKeyPrivate),
                            Convert.FromBase64String(dto.SignedPreKeyPublic)),
                        Signature = Convert.FromBase64String(dto.SignedPreKeySignature)
                    },
                    RegistrationId = dto.RegistrationId,
                    AdvSecretKey = dto.AdvSecretKey,
                    PairingCode = dto.PairingCode,
                    RoutingInfo = !string.IsNullOrEmpty(dto.RoutingInfo)
                        ? Convert.FromBase64String(dto.RoutingInfo)
                        : null,
                    NextPreKeyId = dto.NextPreKeyId,
                    FirstUnuploadedPreKeyId = dto.FirstUnuploadedPreKeyId,
                    Registered = true,
                    MyAppStateKeyId = dto.MyAppStateKeyId,
                    LastAccountSyncTimestamp = dto.LastAccountSyncTimestamp,
                    Me = new UserInfo
                    {
                        Id = dto.MeId,
                        Name = dto.MeName,
                        Phone = dto.MePhone,
                        Lid = dto.MeLid,
                        AvatarUrl = dto.MeAvatarUrl
                    }
                };
            }
            catch (Exception ex)
            {
                await BrokerLog.AppendAsync(
                    "silent-connect",
                    "auth-load-failed: " + ex.Message).ConfigureAwait(false);
                return null;
            }
        }

        /// <summary>Same property names as AuthStore's AuthStateDto (LocalSettings JSON).</summary>
        private sealed class AuthStateDto
        {
            public string NoiseKeyPrivate { get; set; }
            public string NoiseKeyPublic { get; set; }
            public string SignedIdentityKeyPrivate { get; set; }
            public string SignedIdentityKeyPublic { get; set; }
            public string PairingEphemeralPrivate { get; set; }
            public string PairingEphemeralPublic { get; set; }
            public int SignedPreKeyId { get; set; }
            public string SignedPreKeyPrivate { get; set; }
            public string SignedPreKeyPublic { get; set; }
            public string SignedPreKeySignature { get; set; }
            public int RegistrationId { get; set; }
            public string AdvSecretKey { get; set; }
            public string PairingCode { get; set; }
            public string RoutingInfo { get; set; }
            public int NextPreKeyId { get; set; }
            public int FirstUnuploadedPreKeyId { get; set; }
            public string MeId { get; set; }
            public string MeName { get; set; }
            public string MePhone { get; set; }
            public string MeLid { get; set; }
            public string MeAvatarUrl { get; set; }
            public bool Registered { get; set; }
            public string MyAppStateKeyId { get; set; }
            public long LastAccountSyncTimestamp { get; set; }
        }
    }
}
