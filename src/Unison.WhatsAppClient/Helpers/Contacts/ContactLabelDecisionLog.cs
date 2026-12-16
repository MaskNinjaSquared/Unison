// =============================================================================
// ContactLabelDecisionLog
//
// Says what a contact label was turned down for and why. Kept out of the rule
// itself, which has to stay reachable from tests, but kept verbatim: these
// lines are how a wrong name in the list gets traced back to the source that
// offered it.
// =============================================================================
using System;
using System.Diagnostics;
using Unison.Core.Helpers;
using Unison.Core.State;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class ContactLabelDecisionLog
    {
        private readonly JidAliasTable _aliases;
        private readonly Action<string> _verboseLog;

        public ContactLabelDecisionLog(JidAliasTable aliases, Action<string> verboseLog = null)
        {
            _aliases = aliases ?? throw new ArgumentNullException(nameof(aliases));
            _verboseLog = verboseLog;
        }

        public void Write(ContactLabelResult result, string contextJid)
        {
            string jid = JidHelper.Normalize(contextJid);

            switch (result.Rejection)
            {
                case ContactLabelRejection.MaskedPhone:
                    Debug.WriteLine($"[WhatsAppService] Ignoring masked phone label for {jid}: '{result.Original}'");
                    break;

                case ContactLabelRejection.SelfMarker:
                    if (_aliases.IsSelfJid(contextJid))
                    {
                        _verboseLog?.Invoke($"[WhatsAppService] Explicit self fallback label observed for SELF JID {jid}. Ignoring and keeping numeric identity.");
                    }
                    else
                    {
                        _verboseLog?.Invoke($"[WhatsAppService] Ignoring PushName self-fallback for NON-SELF JID {jid} (spoof prevention).");
                    }
                    break;

                case ContactLabelRejection.PhoneEcho:
                    Debug.WriteLine($"[WhatsAppService] Ignoring phone-echo label for {jid}: '{result.Original}'");
                    break;

                default:
                    if (result.MarkerStripped)
                    {
                        _verboseLog?.Invoke($"[WhatsAppService] Sanitized self marker suffix in name for {jid}: '{result.Original}' -> '{result.Label}'");
                    }
                    break;
            }
        }
    }
}
