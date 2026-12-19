// =============================================================================
// SelfAccountReader
//
// Reads the logged-in account off the auth slot for the self-profile binding:
// the account snapshot, the phone digits and the "is this just our own number"
// check. Reads only; writes stay with the auth owners.
// =============================================================================
using System;
using Unison.Baileys.Client;
using Unison.Core.Contracts;
using Unison.Core.Helpers;
using Unison.Core.State;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class SelfAccountReader
    {
        private readonly ConnectionSlot<AuthState> _auth;
        private readonly ISelfMarkerNaming _selfMarkers;

        public SelfAccountReader(ConnectionSlot<AuthState> auth, ISelfMarkerNaming selfMarkers)
        {
            _auth = auth ?? throw new ArgumentNullException(nameof(auth));
            _selfMarkers = selfMarkers ?? throw new ArgumentNullException(nameof(selfMarkers));
        }

        private UserInfo Me => _auth.Current?.Me;

        /// <summary>Account phone digits; the UI placeholder when the push name is unknown.</summary>
        public string Phone
        {
            get
            {
                UserInfo me = Me;
                return !string.IsNullOrWhiteSpace(me?.Phone) ? me.Phone : JidHelper.TryPhoneFromJid(me?.Id);
            }
        }

        /// <summary>The account as the self profile sees it, or null before login.</summary>
        public SelfProfileAccount ReadProfileAccount()
        {
            UserInfo me = Me;
            if (me == null)
            {
                return null;
            }

            return new SelfProfileAccount
            {
                Id = me.Id,
                Lid = me.Lid,
                CredentialsName = SelfNameCandidate.Normalize(
                    me.Name,
                    JidHelper.Normalize(me.Id),
                    JidHelper.Normalize(me.Lid),
                    _selfMarkers),
                Phone = Phone,
                AvatarUrl = me.AvatarUrl
            };
        }

        /// <summary>True when the label is just our own phone digits or address.</summary>
        public bool IsOwnPhoneEchoLabel(string label)
        {
            UserInfo me = Me;
            return me != null && SelfNameCandidate.IsOwnPhoneEcho(label, me.Id, me.Lid, _selfMarkers);
        }
    }
}
