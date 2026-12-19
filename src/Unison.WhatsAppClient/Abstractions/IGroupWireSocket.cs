// =============================================================================
// IGroupWireSocket
//
// Group and community IQs on the live socket, plus the metadata and picture
// reads they share with avatars.
// =============================================================================
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unison.Baileys.Protocol;
using Unison.Core.Models;

namespace Unison.WhatsAppClient.Abstractions
{
    public interface IGroupWireSocket : IAvatarSocket
    {
        Task<BinaryNode> QueryParticipatingGroupsAsync(
            CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>Baileys <c>groupLeave</c> — this account leaves; not a kick.</summary>
        Task LeaveGroupAsync(string groupJid);

        /// <summary>Baileys <c>communityFetchLinkedGroups</c>.</summary>
        Task<IReadOnlyList<CommunityLinkedGroupSnapshot>> FetchCommunityLinkedGroupsAsync(
            string communityOrGroupJid,
            CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>Join a group by JID and/or invite code.</summary>
        Task<bool> JoinGroupAsync(
            string groupJid,
            string inviteCode = null,
            CancellationToken cancellationToken = default(CancellationToken));

        /// <summary>Baileys <c>groupCreate</c>. Returns the new group's JID.</summary>
        Task<string> CreateGroupAsync(string subject, IReadOnlyList<string> participantJids);

        /// <summary>Baileys <c>communityCreate</c>. Returns the parent's JID.</summary>
        Task<string> CreateCommunityAsync(string subject, string description);

        /// <summary>Baileys <c>groupToggleEphemeral</c>; 0 turns it off.</summary>
        Task UpdateGroupEphemeralAsync(string groupJid, int seconds);

        /// <summary>Baileys <c>updateProfilePicture</c> with a group as the target. Square JPEG.</summary>
        Task UpdateGroupPictureAsync(string groupJid, byte[] jpeg);

        /// <summary>True = only admins may edit group info (locked).</summary>
        Task UpdateGroupLockedAsync(string groupJid, bool adminsOnly);

        /// <summary>True = only admins may send messages (announcement).</summary>
        Task UpdateGroupAnnouncementAsync(string groupJid, bool adminsOnly);

        /// <summary>True = only admins may add members.</summary>
        Task UpdateGroupMemberAddModeAsync(string groupJid, bool adminsOnly);

        /// <summary>True = join-by-link requires admin approval.</summary>
        Task UpdateGroupJoinApprovalAsync(string groupJid, bool required);
    }
}
