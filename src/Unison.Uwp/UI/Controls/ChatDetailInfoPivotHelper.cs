using System;
using Unison.Core.ViewModels;
using Unison.Uwp.UI.Views;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Unison.Uwp.UI.Controls
{
    internal static class ChatDetailInfoPivotHelper
    {
        /// <summary>Always open chat-info on the first pivot (Profile / Group info).</summary>
        public static void ResetToRoot(Pivot pivot)
        {
            if (pivot == null || pivot.Items == null || pivot.Items.Count == 0)
            {
                return;
            }

            if (pivot.SelectedIndex != 0)
            {
                pivot.SelectedIndex = 0;
            }
        }

        /// <summary>
        /// Media / Files / Links share one rebuild; start it when any of those pivots is selected.
        /// </summary>
        public static void RequestMediaIndexIfSelected(
            Pivot pivot,
            ChatDetailInfoViewModel vm,
            params PivotItem[] indexPivots)
        {
            if (vm == null || pivot == null || indexPivots == null || indexPivots.Length == 0)
            {
                return;
            }

            object selected = pivot.SelectedItem;
            for (int i = 0; i < indexPivots.Length; i++)
            {
                if (selected == indexPivots[i])
                {
                    vm.EnsureMediaIndex();
                    return;
                }
            }
        }

        public static bool IsMediaPaneProperty(string propertyName)
        {
            return propertyName == nameof(ChatDetailInfoViewModel.IsMediaIndexLoading) ||
                   propertyName == nameof(ChatDetailInfoViewModel.HasMedia) ||
                   propertyName == nameof(ChatDetailInfoViewModel.HasFiles) ||
                   propertyName == nameof(ChatDetailInfoViewModel.HasLinks) ||
                   propertyName == nameof(ChatDetailInfoViewModel.MediaItems) ||
                   propertyName == nameof(ChatDetailInfoViewModel.FileItems) ||
                   propertyName == nameof(ChatDetailInfoViewModel.LinkItems) ||
                   propertyName == nameof(ChatDetailInfoViewModel.CanLoadMoreMedia) ||
                   propertyName == nameof(ChatDetailInfoViewModel.CanLoadMoreFiles) ||
                   propertyName == nameof(ChatDetailInfoViewModel.CanLoadMoreLinks);
        }

        public static void ApplyNotificationsToggle(
            ToggleSwitch toggle,
            ChatDetailInfoViewModel vm,
            ref bool quiet)
        {
            if (toggle == null || vm == null)
            {
                return;
            }

            // OnContent / OffContent come from x:Uid on the ToggleSwitch.

            bool on = vm.NotificationsEnabled;
            if (toggle.IsOn == on)
            {
                return;
            }

            quiet = true;
            try
            {
                toggle.IsOn = on;
            }
            finally
            {
                quiet = false;
            }
        }

        public static void ExecuteNotificationsToggle(
            ToggleSwitch toggle,
            ChatDetailInfoViewModel vm,
            bool quiet)
        {
            if (quiet || vm == null || toggle == null)
            {
                return;
            }

            var cmd = vm.SetNotificationsCommand;
            bool enabled = toggle.IsOn;
            if (cmd?.CanExecute(enabled) == true)
            {
                cmd.Execute(enabled);
            }
        }

        public static void HandleMediaItemClick(DependencyObject start, object clickedItem)
        {
            var vm = clickedItem as ChatMessageViewModel;
            var host = FindChatDetail(start);
            if (vm == null || host == null)
            {
                return;
            }

            if (vm.IsAudio)
            {
                host.PlayOrPauseAudioFromInfo(vm);
                return;
            }

            if (vm.IsVideo)
            {
                host.OpenInfoVideo(vm);
                return;
            }

            host.OpenInfoImage(vm);
        }

        public static IChatDetailSurface FindChatDetail(DependencyObject start)
        {
            var current = start;
            while (current != null)
            {
                var view = current as IChatDetailSurface;
                if (view != null)
                {
                    return view;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            return null;
        }
    }
}
