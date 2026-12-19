// =============================================================================
 // BackgroundToastCoalesce
 //
 // Pure rules for background toast aggregation: stable W10M tag (≤16 chars) and
 // title/body when the same chat has multiple real messages in one BG session.
 // Linked into Unison.Background (no Domain project reference from the winmd).
 // =============================================================================
using System;
using System.Globalization;
using System.Text;

namespace Unison.Core.Helpers.Notifications
{
    /// <summary>Result of coalescing N toasts for one chat into a single surface.</summary>
#if NETSTANDARD
    public
#else
    internal
#endif
    struct BackgroundToastCoalesceDecision
    {
        public string Title;
        public string Preview;
        public bool SilentAudio;
        public bool Aggregated;
    }

    /// <summary>
    /// Toast UX only — never gates journal writes. Tag must fit W10M's 16-char limit.
    /// Linked into <c>Unison.Background</c> as <c>internal</c> (winmdobj).
    /// </summary>
#if NETSTANDARD
    public
#else
    internal
#endif
    static class BackgroundToastCoalesce
    {
        public const int MaxTagLength = 16;

        /// <summary>
        /// Stable toast <c>Tag</c> for a chat JID (FNV-1a 64-bit as 16 lowercase hex digits).
        /// Empty JID → <c>cunknown</c> (well under the limit).
        /// </summary>
        public static string BuildChatTag(string chatJid)
        {
            if (string.IsNullOrWhiteSpace(chatJid))
            {
                return "cunknown";
            }

            string key = chatJid.Trim().ToLowerInvariant();
            ulong hash = Fnv1a64(Encoding.UTF8.GetBytes(key));
            return hash.ToString("x16", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// One message → keep real preview; two or more → aggregated body (optional latest suffix).
        /// Replaces after the first are silent so the action center is not noisy.
        /// </summary>
        public static BackgroundToastCoalesceDecision Decide(
            int messageCountForChat,
            bool isGroup,
            string contactOrGroupTitle,
            string latestPreview,
            string aggregatedGroupBody,
            string aggregatedDirectBody)
        {
            string title = string.IsNullOrWhiteSpace(contactOrGroupTitle)
                ? string.Empty
                : contactOrGroupTitle.Trim();
            string latest = string.IsNullOrWhiteSpace(latestPreview)
                ? string.Empty
                : latestPreview.Trim();

            if (messageCountForChat <= 1)
            {
                return new BackgroundToastCoalesceDecision
                {
                    Title = title,
                    Preview = latest,
                    SilentAudio = false,
                    Aggregated = false
                };
            }

            string aggregated = isGroup
                ? (string.IsNullOrWhiteSpace(aggregatedGroupBody)
                    ? "Has new messages"
                    : aggregatedGroupBody.Trim())
                : (string.IsNullOrWhiteSpace(aggregatedDirectBody)
                    ? "Has new messages"
                    : aggregatedDirectBody.Trim());

            string preview = aggregated;
            if (latest.Length > 0 &&
                !string.Equals(latest, aggregated, StringComparison.Ordinal))
            {
                preview = aggregated + " — " + Truncate(latest, 80);
            }

            return new BackgroundToastCoalesceDecision
            {
                Title = title,
                Preview = preview,
                SilentAudio = true,
                Aggregated = true
            };
        }

        private static string Truncate(string value, int maxChars)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxChars)
            {
                return value;
            }

            return value.Substring(0, maxChars - 1) + "…";
        }

        private static ulong Fnv1a64(byte[] data)
        {
            const ulong offset = 14695981039346656037UL;
            const ulong prime = 1099511628211UL;
            ulong hash = offset;
            if (data == null)
            {
                return hash;
            }

            for (int i = 0; i < data.Length; i++)
            {
                hash ^= data[i];
                hash *= prime;
            }

            return hash;
        }
    }
}
