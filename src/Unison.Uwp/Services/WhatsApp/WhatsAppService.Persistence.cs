using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Unison.Core.Models;
using Unison.Uwp.Client;
using Unison.WhatsAppClient.Abstractions;
using Unison.WhatsAppClient.Helpers;

namespace Unison.Uwp.Services.WhatsApp
{
    public partial class WhatsAppService
    {
        internal void EnableScheduledPersist(string reason) =>
            _catalogPersistence.EnableScheduledPersist(reason);

        /// <summary>
        /// Persists current chats and contact metadata to disk.
        /// </summary>
        public Task<bool> PersistDataAsync() =>
            _catalogPersistence.PersistDataAsync();

        private Task PersistChatCatalogAsync(IList<ChatItem> chats) =>
            PersistChatCatalogAsync(ChatCatalogSnapshot.Take(chats));

        private Task PersistChatCatalogAsync(ChatCatalogSnapshot snapshot) =>
            ChatCatalogPreviewPersist.UpsertAsync(_chatPreviews, snapshot);
    }
}
