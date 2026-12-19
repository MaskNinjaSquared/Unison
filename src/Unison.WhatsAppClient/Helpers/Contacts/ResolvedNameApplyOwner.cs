// =============================================================================
// ResolvedNameApplyOwner
//
// Owns IResolvedNameApplyHost: identity reads off the auth slot and the self
// name write onto auth + sidebar. Capture policy stays on ContactFacade.
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.Baileys.Client;
using Unison.Core.Contracts;
using Unison.Core.Helpers;
using Unison.Core.State;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class ResolvedNameApplyOwner : IResolvedNameApplyHost
    {
        private const string SelfPushNameSaveReason = "self-push-name";

        private readonly ConnectionSlot<AuthState> _auth;
        private readonly SelfProfileState _selfProfile;
        private readonly ISelfMarkerNaming _selfMarkers;
        private readonly Func<string, Task> _persistAuth;

        /// <param name="persistAuth">Saves the live auth state; the argument is the journal reason.</param>
        public ResolvedNameApplyOwner(
            ConnectionSlot<AuthState> auth,
            SelfProfileState selfProfile,
            ISelfMarkerNaming selfMarkers,
            Func<string, Task> persistAuth)
        {
            _auth = auth ?? throw new ArgumentNullException(nameof(auth));
            _selfProfile = selfProfile ?? throw new ArgumentNullException(nameof(selfProfile));
            _selfMarkers = selfMarkers ?? throw new ArgumentNullException(nameof(selfMarkers));
            _persistAuth = persistAuth ?? throw new ArgumentNullException(nameof(persistAuth));
        }

        private UserInfo Me => _auth.Current?.Me;

        public bool HasSelfCredentials => !string.IsNullOrWhiteSpace(Me?.Id);

        public string SelfId => JidHelper.Normalize(Me?.Id);

        public string SelfLid => JidHelper.Normalize(Me?.Lid);

        public string AuthSelfName => Me?.Name;

        public string SidebarSelfName => _selfProfile.Name;

        public bool IsOwnPhoneEchoLabel(string label)
        {
            UserInfo me = Me;
            return me != null && SelfNameCandidate.IsOwnPhoneEcho(label, me.Id, me.Lid, _selfMarkers);
        }

        public void WriteSelfDisplayName(string sanitized, bool persistAuth)
        {
            UserInfo me = Me;
            if (me == null || string.IsNullOrWhiteSpace(sanitized))
            {
                return;
            }

            me.Name = sanitized;
            _selfProfile.Name = sanitized;
            if (persistAuth)
            {
                _ = _persistAuth(SelfPushNameSaveReason);
            }
        }
    }
}
