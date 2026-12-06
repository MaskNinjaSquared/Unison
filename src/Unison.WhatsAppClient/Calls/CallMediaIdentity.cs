// =============================================================================
// CallMediaIdentity
//
// Device-qualified LIDs for E2E-SRTP. Contact SelfLid is often Normalize'd
// (device stripped); media must keep the companion :device from call-creator.
// Ports: meowcaller preferQualifiedPeer / FormatE2ESrtpParticipantID (MIT)
// =============================================================================
using System;
using Unison.Core.Helpers;
using Unison.Voip.Engine.Rtp;

namespace Unison.WhatsAppClient.Calls
{
    public static class CallMediaIdentity
    {
        /// <summary>
        /// True when both JIDs FormatE2E to the same participant (bare @lid ≡ :0).
        /// Rekeying between them is a no-op that only resets the recv ROC.
        /// </summary>
        public static bool SameE2EParticipant(string left, string right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            {
                return false;
            }

            return string.Equals(
                SsrcDerivation.FormatE2ESrtpParticipantID(left.Trim()),
                SsrcDerivation.FormatE2ESrtpParticipantID(right.Trim()),
                StringComparison.Ordinal);
        }

        /// <summary>
        /// Outbound: call-creator (offer LID with :device). Inbound: our raw companion LID.
        /// Never pass a JidHelper.Normalize'd LID here — FormatE2E would key as :0.
        /// </summary>
        public static string ResolveSelfLid(bool inbound, string callCreatorJid, string rawSelfLid)
        {
            if (!inbound &&
                !string.IsNullOrWhiteSpace(callCreatorJid) &&
                !JidHelper.IsCallRelayJid(callCreatorJid))
            {
                return callCreatorJid.Trim();
            }

            return string.IsNullOrWhiteSpace(rawSelfLid) ? null : rawSelfLid.Trim();
        }

        /// <summary>meowcaller preferQualifiedPeer — keep a device-qualified LID over a bare signal.</summary>
        public static string PreferQualifiedPeer(string current, string signaled)
        {
            if (string.IsNullOrWhiteSpace(signaled))
            {
                return current;
            }

            string next = signaled.Trim();
            if (string.IsNullOrWhiteSpace(current))
            {
                return next;
            }

            string cur = current.Trim();
            int curAt = cur.LastIndexOf('@');
            int nextAt = next.LastIndexOf('@');
            if (curAt <= 0 || nextAt <= 0)
            {
                return next;
            }

            string curUser = cur.Substring(0, curAt);
            string nextUser = next.Substring(0, nextAt);
            string curServer = cur.Substring(curAt + 1);
            string nextServer = next.Substring(nextAt + 1);
            if (!string.Equals(StripDevice(curUser), StripDevice(nextUser), StringComparison.Ordinal) ||
                !string.Equals(curServer, nextServer, StringComparison.OrdinalIgnoreCase))
            {
                return next;
            }

            int curDevice = DeviceOf(curUser);
            int nextDevice = DeviceOf(nextUser);
            if (curDevice != 0 && nextDevice == 0)
            {
                return cur;
            }

            return next;
        }

        /// <summary>
        /// meowcaller accept rekey uses <c>ev.From</c> (answering peer), never call-creator.
        /// Outbound accept often puts call-creator into CallerJid when the child has no from=.
        /// </summary>
        public static string ResolveAnsweringPeerForRekey(
            string currentPeerLid,
            string answeringFrom,
            string callerJid,
            string callCreatorJid,
            string relayPeerJid)
        {
            string pick = FirstNonSelf(answeringFrom, callCreatorJid)
                ?? FirstNonSelf(currentPeerLid, callCreatorJid)
                ?? FirstNonSelf(callerJid, callCreatorJid);

            if (!string.IsNullOrWhiteSpace(relayPeerJid) &&
                !IsSameLidAccount(relayPeerJid, callCreatorJid))
            {
                pick = PreferQualifiedPeer(pick, relayPeerJid);
            }
            else if (!string.IsNullOrWhiteSpace(answeringFrom) &&
                     !IsSameLidAccount(answeringFrom, callCreatorJid))
            {
                pick = PreferQualifiedPeer(pick, answeringFrom);
            }

            if (IsSameLidAccount(pick, callCreatorJid))
            {
                return FirstNonSelf(currentPeerLid, callCreatorJid);
            }

            return pick;
        }

        /// <summary>True when both JIDs are the same @lid account (device suffix ignored).</summary>
        public static bool IsSameLidAccount(string left, string right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            {
                return false;
            }

            string a = left.Trim();
            string b = right.Trim();
            int aAt = a.LastIndexOf('@');
            int bAt = b.LastIndexOf('@');
            if (aAt <= 0 || bAt <= 0)
            {
                return false;
            }

            string aServer = a.Substring(aAt + 1);
            string bServer = b.Substring(bAt + 1);
            if (!string.Equals(aServer, bServer, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(aServer, "lid", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return string.Equals(
                StripDevice(a.Substring(0, aAt)),
                StripDevice(b.Substring(0, bAt)),
                StringComparison.Ordinal);
        }

        private static string FirstNonSelf(string candidate, string callCreatorJid)
        {
            if (string.IsNullOrWhiteSpace(candidate) || JidHelper.IsCallRelayJid(candidate))
            {
                return null;
            }

            if (IsSameLidAccount(candidate, callCreatorJid))
            {
                return null;
            }

            return candidate.Trim();
        }

        private static string StripDevice(string user)
        {
            int colon = user.IndexOf(':');
            return colon < 0 ? user : user.Substring(0, colon);
        }

        private static int DeviceOf(string user)
        {
            int colon = user.IndexOf(':');
            if (colon < 0 || colon >= user.Length - 1)
            {
                return 0;
            }

            int device;
            return int.TryParse(user.Substring(colon + 1), out device) ? device : 0;
        }
    }
}
