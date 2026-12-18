// =============================================================================
// BrokerToastSummaryStore
//
// Cheap per-chat toast tally + last preview for BG coalesce (Spike A/B).
 // Journal remains source of truth; this file is UX-only and may be cleared on
 // reclaim. Failures never block journal writes.
 // =============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Windows.Storage;

namespace Unison.Background
{
    internal sealed class BrokerToastSummaryEntry
    {
        public string ChatJid { get; set; }
        public string Title { get; set; }
        public string LastPreview { get; set; }
        public bool IsGroup { get; set; }
        public int Count { get; set; }
        public string LastUtc { get; set; }
    }

    internal sealed class BrokerToastSummaryDocument
    {
        public Dictionary<string, BrokerToastSummaryEntry> Chats { get; set; }
            = new Dictionary<string, BrokerToastSummaryEntry>(
                StringComparer.OrdinalIgnoreCase);
    }

    internal static class BrokerToastSummaryStore
    {
        private const string FileName = "broker-toast-summary.json";

        public static async Task<int> RecordAsync(
            string chatJid,
            string title,
            string lastPreview,
            bool isGroup)
        {
            if (string.IsNullOrWhiteSpace(chatJid))
            {
                return 1;
            }

            try
            {
                string key = chatJid.Trim();
                BrokerToastSummaryDocument doc = await LoadAsync().ConfigureAwait(false);
                BrokerToastSummaryEntry entry;
                if (!doc.Chats.TryGetValue(key, out entry) || entry == null)
                {
                    entry = new BrokerToastSummaryEntry
                    {
                        ChatJid = key,
                        Count = 0
                    };
                    doc.Chats[key] = entry;
                }

                entry.Count = entry.Count < 0 ? 1 : entry.Count + 1;
                entry.Title = title ?? string.Empty;
                entry.LastPreview = lastPreview ?? string.Empty;
                entry.IsGroup = isGroup;
                entry.LastUtc = DateTime.UtcNow.ToString("o");
                await SaveAsync(doc).ConfigureAwait(false);
                return entry.Count;
            }
            catch (Exception ex)
            {
                await BrokerLog.AppendAsync(
                    "notifications",
                    "toast-summary-record-failed error=" + ex.Message);
                return 1;
            }
        }

        public static async Task<int> PeekCountAsync(string chatJid)
        {
            if (string.IsNullOrWhiteSpace(chatJid))
            {
                return 0;
            }

            try
            {
                BrokerToastSummaryDocument doc = await LoadAsync().ConfigureAwait(false);
                BrokerToastSummaryEntry entry;
                if (doc.Chats.TryGetValue(chatJid.Trim(), out entry) && entry != null)
                {
                    return entry.Count;
                }
            }
            catch
            {
            }

            return 0;
        }

        public static async Task ClearAsync()
        {
            try
            {
                StorageFolder folder =
                    ApplicationData.Current.LocalFolder;
                StorageFile file = await folder
                    .CreateFileAsync(
                        FileName,
                        CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, "{\"Chats\":{}}");
            }
            catch (Exception ex)
            {
                try
                {
                    await BrokerLog.AppendAsync(
                        "notifications",
                        "toast-summary-clear-failed error=" + ex.Message);
                }
                catch
                {
                }
            }
        }

        private static async Task<BrokerToastSummaryDocument> LoadAsync()
        {
            try
            {
                StorageFolder folder = ApplicationData.Current.LocalFolder;
                StorageFile file;
                try
                {
                    file = await folder.GetFileAsync(FileName);
                }
                catch (FileNotFoundException)
                {
                    return new BrokerToastSummaryDocument();
                }

                string json = await FileIO.ReadTextAsync(file);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new BrokerToastSummaryDocument();
                }

                BrokerToastSummaryDocument doc =
                    JsonConvert.DeserializeObject<BrokerToastSummaryDocument>(json);
                if (doc?.Chats == null)
                {
                    return new BrokerToastSummaryDocument();
                }

                return doc;
            }
            catch
            {
                return new BrokerToastSummaryDocument();
            }
        }

        private static async Task SaveAsync(BrokerToastSummaryDocument doc)
        {
            string json = JsonConvert.SerializeObject(doc);
            StorageFolder folder = ApplicationData.Current.LocalFolder;
            StorageFile temp = await folder.CreateFileAsync(
                FileName + ".tmp",
                CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(temp, json);
            await temp.RenameAsync(
                FileName,
                NameCollisionOption.ReplaceExisting);
        }
    }
}
