// =============================================================================
// SelfIdentityHealOwner
//
// Owns ISelfIdentityHealHost: when a usync-accepted pair touches the logged-in
// account, heals Me.Id or purges a foreign mapping, then persists the auth.
// The decision is SelfIdentityHealingDecision; this applies it.
// =============================================================================
using System;
using System.Threading.Tasks;
using Unison.Baileys.Client;
using Unison.Core.Helpers;
using Unison.Core.State;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class SelfIdentityHealOwner : ISelfIdentityHealHost
    {
        private readonly ConnectionSlot<AuthState> _auth;
        private readonly JidAliasTable _aliases;
        private readonly Func<string, Task> _persistAuth;
        private readonly Action<string> _log;

        /// <param name="persistAuth">Saves the live auth state; the argument is the journal reason.</param>
        public SelfIdentityHealOwner(
            ConnectionSlot<AuthState> auth,
            JidAliasTable aliases,
            Func<string, Task> persistAuth,
            Action<string> log = null)
        {
            _auth = auth ?? throw new ArgumentNullException(nameof(auth));
            _aliases = aliases ?? throw new ArgumentNullException(nameof(aliases));
            _persistAuth = persistAuth ?? throw new ArgumentNullException(nameof(persistAuth));
            _log = log ?? (_ => { });
        }

        /// <summary>
        /// Reconciles our own identity with what the server just said. A companion learns its LID
        /// and its number separately, and a mismatch here is not cosmetic: messages get signed
        /// under an identity the recipients are not expecting.
        /// </summary>
        public void HealOwnIdentityAfterUsync(string normalizedUser, string normalizedLid)
        {
            UserInfo me = _auth.Current?.Me;
            string meLid = me?.Lid;
            if (string.IsNullOrEmpty(meLid))
            {
                return;
            }

            SelfIdentityHealingAction action = SelfIdentityHealingDecision.Decide(
                normalizedUser,
                normalizedLid,
                me.Id,
                JidHelper.Normalize(meLid));

            if (action == SelfIdentityHealingAction.HealMeId)
            {
                _log("[WhatsAppService] IDENTITY HEALING (USync): Me.Lid (" + meLid + ") belongs to PN " +
                    normalizedLid + ", but current Me.Id is " + me.Id + ". Fixing...");
                me.Id = normalizedLid;
                _ = _persistAuth("usync-identity-heal");
            }
            else if (action == SelfIdentityHealingAction.PurgeForeignMapping)
            {
                _log("[WhatsAppService] IDENTITY CORRUPTION DETECTED (USync): Me.Id (" + normalizedUser +
                    ") is mapped to foreign LID " + normalizedLid + ". PURGING...");
                me.Id = meLid;
                _aliases.Remove(normalizedUser);
                _ = _persistAuth("usync-identity-purge");
            }
        }
    }
}
