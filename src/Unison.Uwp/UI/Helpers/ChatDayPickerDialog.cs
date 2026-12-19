// =============================================================================
// ChatDayPickerDialog
//
// "Jump to day" list for ChatDetailView: one row per local calendar day that has
// messages. Returns the id of the first stored message of the chosen day.
// Code-only ContentDialog (same style as DialogService.ShowCallBackAsync).
// =============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Unison.Core.Models;
using Unison.Uwp.Helpers;
using Windows.UI.Xaml.Controls;

namespace Unison.Uwp.UI.Helpers
{
    internal static class ChatDayPickerDialog
    {
        private const double ListMaxHeight = 360;

        /// <summary>First message id of the picked day, or null when cancelled / another dialog is open.</summary>
        public static async Task<string> PickAsync(IReadOnlyList<ChatMessageDayMarker> days)
        {
            if (days == null || days.Count == 0)
            {
                return null;
            }

            var labels = new List<string>(days.Count);
            for (int i = 0; i < days.Count; i++)
            {
                labels.Add(days[i].DayLocalDate.ToString("D", CultureInfo.CurrentCulture));
            }

            string pickedId = null;
            var list = new ListView
            {
                ItemsSource = labels,
                SelectionMode = ListViewSelectionMode.None,
                IsItemClickEnabled = true,
                MaxHeight = ListMaxHeight
            };

            var dialog = new ContentDialog
            {
                Title = LocalizedStrings.Get("ChatDetail_JumpToDay.Text", "Jump to day"),
                CloseButtonText = LocalizedStrings.Get("Common_Cancel", "Cancel"),
                Content = list
            };

            list.ItemClick += (sender, e) =>
            {
                int index = labels.IndexOf(e.ClickedItem as string);
                if (index >= 0)
                {
                    pickedId = days[index].FirstMessageId;
                }

                dialog.Hide();
            };

            try
            {
                await dialog.ShowAsync();
            }
            catch (System.Runtime.InteropServices.COMException ex)
                when (ex.Message.Contains("single ContentDialog") ||
                      ex.HResult == unchecked((int)0x80070057))
            {
                System.Diagnostics.Debug.WriteLine("[ChatDayPickerDialog] Another dialog is already open.");
                return null;
            }

            return pickedId;
        }
    }
}
