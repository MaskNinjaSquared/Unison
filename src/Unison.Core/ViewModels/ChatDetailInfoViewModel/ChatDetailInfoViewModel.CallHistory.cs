using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Unison.Core.Helpers.Calls;
using Unison.Core.Models;

namespace Unison.Core.ViewModels
{
    public sealed partial class ChatDetailInfoViewModel
    {
        private void CallLog_Changed(object sender, EventArgs e)
        {
            if (_detached)
            {
                return;
            }

            if (_dispatcher != null)
            {
                _ = _dispatcher.RunAsync(LoadCallHistory);
                return;
            }

            LoadCallHistory();
        }

        /// <summary>
        /// Reloads this 1:1 peer's call log and splits latest vs HISTORY, matching Calls details.
        /// </summary>
        private void LoadCallHistory()
        {
            if (_detached || !IsUser || _callLog == null)
            {
                CallHistoryLatest = null;
                CallHistoryRest = new ObservableCollection<CallHistoryEntry>();
                return;
            }

            string jid = LookupJid;
            if (string.IsNullOrWhiteSpace(jid))
            {
                CallHistoryLatest = null;
                CallHistoryRest = new ObservableCollection<CallHistoryEntry>();
                return;
            }

            IReadOnlyList<CallHistoryEntry> history = _callLog.GetHistory(jid);
            var rows = new List<CallHistoryEntry>();
            if (history != null)
            {
                foreach (CallHistoryEntry entry in history)
                {
                    if (entry == null)
                    {
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(entry.CategoryLabel))
                    {
                        entry.CategoryLabel = DirectionLabel(entry.Direction);
                    }

                    if (string.IsNullOrEmpty(entry.DirectionGlyph))
                    {
                        entry.DirectionGlyph = CallDirectionGlyphs.For(entry.Direction, entry.IsVideo);
                    }

                    rows.Add(entry);
                }
            }

            if (rows.Count == 0)
            {
                CallHistoryLatest = null;
                CallHistoryRest = new ObservableCollection<CallHistoryEntry>();
                return;
            }

            CallHistoryLatest = rows[0];
            var rest = new List<CallHistoryEntry>();
            for (int i = 1; i < rows.Count; i++)
            {
                rest.Add(rows[i]);
            }

            CallHistoryRest = new ObservableCollection<CallHistoryEntry>(rest);
        }

        private string DirectionLabel(CallDirection direction)
        {
            switch (direction)
            {
                case CallDirection.Outgoing:
                    return Loc("Calls_Outgoing", "Outgoing");
                case CallDirection.Incoming:
                    return Loc("Calls_Incoming", "Incoming");
                case CallDirection.Missed:
                    return Loc("Calls_Missed", "Missed");
                default:
                    return string.Empty;
            }
        }
    }
}
