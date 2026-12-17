using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Helpers;
using Unison.Core.Models;
using Unison.Core.State;
using Unison.Core.Tests.Helpers;
using Unison.Core.ViewModels;
using Xunit;

namespace Unison.Core.Tests.ViewModels
{
    public sealed class StatusListViewModelVideoStatusTests
    {
        [Fact]
        public async Task Video_status_publishes_the_picked_clip_to_every_contact()
        {
            var status = new RecordingStatus();
            var dialogs = new RecordingDialogs();
            byte[] thumb = { 4, 2 };
            var files = new FakePicker
            {
                Video = new PickedChatMedia
                {
                    Bytes = new byte[] { 1, 2, 3 },
                    MimeType = "video/mp4",
                    FileName = "clip.mp4",
                    IsVideo = true,
                    DurationSeconds = 12,
                    Width = 720,
                    Height = 1280,
                    Thumbnail = thumb,
                    SizeBytes = 3
                }
            };
            var vm = CreateViewModel(status, files, dialogs);

            await vm.StartVideoStatusAsync();

            StatusVideoPost post = Assert.Single(status.VideoPosts);
            Assert.Equal(new byte[] { 1, 2, 3 }, post.VideoBytes);
            Assert.Equal("video/mp4", post.MimeType);
            Assert.Equal(12, post.Seconds);
            Assert.Equal(720, post.Width);
            Assert.Equal(1280, post.Height);
            Assert.Same(thumb, post.Thumbnail);
            Assert.Equal(new[] { "1@s.whatsapp.net", "2@s.whatsapp.net" }, post.RecipientJids);
            Assert.Empty(status.ImagePosts);
            Assert.Equal(0, dialogs.Shown);
        }

        [Fact]
        public async Task Video_over_the_length_cap_is_refused_with_a_dialog()
        {
            var status = new RecordingStatus();
            var dialogs = new RecordingDialogs();
            var files = new FakePicker
            {
                Video = new PickedChatMedia
                {
                    IsVideo = true,
                    MimeType = "video/mp4",
                    DurationSeconds = StatusVideoLimits.MaxSeconds + 1,
                    SizeBytes = 1024
                }
            };
            var vm = CreateViewModel(status, files, dialogs);

            await vm.StartVideoStatusAsync();

            Assert.Empty(status.VideoPosts);
            Assert.Equal(1, dialogs.Shown);
            Assert.Contains(StatusVideoLimits.MaxSeconds.ToString(), dialogs.LastContent);
        }

        [Fact]
        public async Task Video_over_the_size_cap_is_refused_with_a_dialog()
        {
            var status = new RecordingStatus();
            var dialogs = new RecordingDialogs();
            var files = new FakePicker
            {
                Video = new PickedChatMedia
                {
                    IsVideo = true,
                    MimeType = "video/mp4",
                    DurationSeconds = 5,
                    SizeBytes = StatusVideoLimits.MaxBytes + 1
                }
            };
            var vm = CreateViewModel(status, files, dialogs);

            await vm.StartVideoStatusAsync();

            Assert.Empty(status.VideoPosts);
            Assert.Equal(1, dialogs.Shown);
            Assert.Contains(StatusVideoLimits.MaxMegabytes.ToString(), dialogs.LastContent);
        }

        [Fact]
        public async Task Cancelled_video_pick_does_nothing()
        {
            var status = new RecordingStatus();
            var dialogs = new RecordingDialogs();
            var vm = CreateViewModel(status, new FakePicker(), dialogs);

            await vm.StartVideoStatusAsync();

            Assert.Empty(status.VideoPosts);
            Assert.Equal(0, dialogs.Shown);
        }

        [Fact]
        public async Task Refused_video_publish_shows_the_failed_dialog()
        {
            var status = new RecordingStatus
            {
                Refuse = new StatusPublishRefusedException("406", "not-acceptable", "X")
            };
            var dialogs = new RecordingDialogs();
            var files = new FakePicker
            {
                Video = new PickedChatMedia
                {
                    Bytes = new byte[] { 1 },
                    IsVideo = true,
                    MimeType = "video/mp4",
                    DurationSeconds = 3,
                    SizeBytes = 1
                }
            };
            var vm = CreateViewModel(status, files, dialogs);

            await vm.StartVideoStatusAsync();

            Assert.Equal(1, dialogs.Shown);
            Assert.Contains("could not be published", dialogs.LastContent);
            Assert.True(vm.StartVideoStatusCommand.CanExecute(null));
        }

        [Fact]
        public async Task Photo_command_still_publishes_an_image_and_media_command_aliases_it()
        {
            var status = new RecordingStatus();
            var files = new FakePicker
            {
                Image = new PickedChatMedia { Bytes = new byte[] { 5 }, MimeType = "image/jpeg", IsImage = true }
            };
            var vm = CreateViewModel(status, files, new RecordingDialogs());

            Assert.Same(vm.StartPhotoStatusCommand, vm.StartMediaStatusCommand);
            await vm.StartMediaStatusAsync();

            Assert.Single(status.ImagePosts);
            Assert.Empty(status.VideoPosts);
            Assert.Equal(0, files.VideoPicks);
        }

        [Fact]
        public void Video_command_needs_a_file_picker()
        {
            var vm = new StatusListViewModel(new RecordingStatus(), new CountingDispatcher());

            Assert.False(vm.StartVideoStatusCommand.CanExecute(null));
        }

        private static StatusListViewModel CreateViewModel(
            RecordingStatus status,
            FakePicker files,
            RecordingDialogs dialogs)
        {
            var dispatcher = new CountingDispatcher();
            var chats = new ChatStateStore(dispatcher);
            chats.Chats.Add(new ChatItem { JID = "1@s.whatsapp.net", Name = "Ana", Kind = ChatKind.Direct });
            chats.Chats.Add(new ChatItem { JID = "2@s.whatsapp.net", Name = "Bia", Kind = ChatKind.Direct });
            chats.Chats.Add(new ChatItem { JID = "9@g.us", Name = "Group", Kind = ChatKind.Group });
            return new StatusListViewModel(
                status,
                dispatcher,
                dialogs: dialogs,
                files: files,
                chatState: chats);
        }

        private sealed class RecordingStatus : IStatusService
        {
            public List<StatusVideoPost> VideoPosts { get; } = new List<StatusVideoPost>();

            public List<StatusMediaPost> ImagePosts { get; } = new List<StatusMediaPost>();

            public StatusPublishRefusedException Refuse { get; set; }

            public event EventHandler StatusUpdated { add { } remove { } }

            public Task<string> PublishVideoStatusAsync(StatusVideoPost post)
            {
                if (Refuse != null)
                {
                    throw Refuse;
                }

                VideoPosts.Add(post);
                return Task.FromResult("vid");
            }

            public Task<string> PublishImageStatusAsync(StatusMediaPost post)
            {
                ImagePosts.Add(post);
                return Task.FromResult("img");
            }

            public Task<string> PublishTextStatusAsync(StatusTextPost post) => Task.FromResult("txt");

            public Task<IReadOnlyList<StatusAuthorItem>> GetActiveAuthorsAsync() =>
                Task.FromResult<IReadOnlyList<StatusAuthorItem>>(Array.Empty<StatusAuthorItem>());

            public Task<IReadOnlyList<HistoryStatus>> GetActiveForAuthorAsync(string authorJid) =>
                Task.FromResult<IReadOnlyList<HistoryStatus>>(Array.Empty<HistoryStatus>());

            public Task<string> EnsureMediaAsync(HistoryStatus status) => Task.FromResult<string>(null);

            public Task MarkViewedAsync(string authorJid, string messageId) => Task.CompletedTask;

            public Task RecordViewersAsync(IEnumerable<string> messageIds, string viewerJid, DateTime viewedAtUtc) =>
                Task.CompletedTask;

            public Task<IReadOnlyList<OwnStatusItem>> GetOwnStatusesAsync(string selfJid) =>
                Task.FromResult<IReadOnlyList<OwnStatusItem>>(Array.Empty<OwnStatusItem>());

            public string ResolveMediaDisplayUri(string downloadedUri, HistoryStatus item) => downloadedUri;

            public bool ShowStatusAsVideo(ChatPreviewKind kind, string displayUri) => false;

            public bool ShowStatusAsImage(ChatPreviewKind kind, string displayUri) => false;

            public string DescribeStatusItem(HistoryStatus item, int index = -1) => string.Empty;
        }

        private sealed class FakePicker : IFilePicker
        {
            public PickedChatMedia Video { get; set; }

            public PickedChatMedia Image { get; set; }

            public int VideoPicks { get; private set; }

            public Task<PickedChatMedia> PickStatusVideoAsync()
            {
                VideoPicks++;
                return Task.FromResult(Video);
            }

            public Task<PickedChatMedia> PickChatImageAsync() => Task.FromResult(Image);

            public Task<string> PickOpenImagePathAsync() => Task.FromResult<string>(null);

            public Task<string> PickSaveTextFileAsync(string suggestedFileName, string content) =>
                Task.FromResult<string>(null);

            public Task<PickedChatMedia> PickChatAttachmentAsync() => Task.FromResult<PickedChatMedia>(null);

            public Task<IReadOnlyList<PickedChatMedia>> PickChatImagesAsync() =>
                Task.FromResult<IReadOnlyList<PickedChatMedia>>(Array.Empty<PickedChatMedia>());

            public Task<PickedChatMedia> PickChatAudioAsync() => Task.FromResult<PickedChatMedia>(null);

            public Task<PickedChatMedia> PickChatDocumentAsync() => Task.FromResult<PickedChatMedia>(null);

            public Task<string> PickSaveLocalImageAsync(string sourceUriOrPath, string suggestedFileName) =>
                Task.FromResult<string>(null);

            public Task<string> PickSaveLocalFileAsync(
                string sourceUriOrPath,
                string suggestedFileName,
                string mimeType = null) =>
                Task.FromResult<string>(null);
        }

        private sealed class RecordingDialogs : IDialogService
        {
            public int Shown { get; private set; }

            public string LastContent { get; private set; }

            public Task ShowMessageAsync(string title, string content, string closeButtonText)
            {
                Shown++;
                LastContent = content;
                return Task.CompletedTask;
            }

            public Task<StatusPrivacyDialogChoice> ShowStatusPrivacyAsync(StatusComposerViewModel composer) =>
                Task.FromResult(StatusPrivacyDialogChoice.Cancel);

            public Task<bool> ShowConfirmAsync(string title, string content, string primaryButtonText, string closeButtonText) =>
                Task.FromResult(false);

            public Task<MessageDeleteChoice> ShowMessageDeleteAsync(
                string content, bool offerDeleteForEveryone, string deleteForMeText, string deleteForEveryoneText, string cancelText) =>
                Task.FromResult(MessageDeleteChoice.Cancel);

            public Task<ConfirmPromptResult> ShowConfirmResultAsync(
                string title, string content, string primaryButtonText, string closeButtonText) =>
                Task.FromResult(ConfirmPromptResult.Cancel);

            public Task<string> ShowInputAsync(
                string title, string prompt, string placeholder, string primaryButtonText, string closeButtonText) =>
                Task.FromResult<string>(null);

            public Task ShowPairingCodeAsync(LoginViewModel loginVm, string code) => Task.CompletedTask;

            public void DismissLoginPairingDialogs()
            {
            }

            public Task<string> ShowNewChatDialogAsync(NewChatDialogViewModel newChatVm) =>
                Task.FromResult<string>(null);

            public Task<bool> ShowGroupPreviewAsync(GroupPreviewDialogViewModel previewVm) =>
                Task.FromResult(false);

            public Task<ImageSendPreviewResult> ShowImageSendPreviewAsync(
                IReadOnlyList<byte[]> imageBytes, string infoText, string initialCaption = null) =>
                Task.FromResult(new ImageSendPreviewResult());

            public Task<ImageSendPreviewResult> ShowDocumentSendPreviewAsync(
                string fileName, string infoText, string initialCaption = null) =>
                Task.FromResult(new ImageSendPreviewResult());

            public Task ShowQrFullscreenAsync(LoginViewModel loginVm) => Task.CompletedTask;

            public Task ShowQrFullscreenAsync(string qrData) => Task.CompletedTask;

            public Task ShowWhatsAppSettingsAsync(SettingsViewModel settingsVm, bool openProfile = false) =>
                Task.CompletedTask;

            public Task ShowReactionsDialogAsync(ChatMessageViewModel messageVm) => Task.CompletedTask;

            public Task ShowRuntimeDiagnosticsAsync() => Task.CompletedTask;

            public Task<StartTileSelection> ShowStartTileMarkAsync(StartTileMark current, bool transparent) =>
                Task.FromResult<StartTileSelection>(null);

            public Task<LockScreenNotificationScope?> ShowNotificationFilterAsync(LockScreenNotificationScope current) =>
                Task.FromResult<LockScreenNotificationScope?>(null);

            public Task<bool> ShowChatExportOptionsAsync() => Task.FromResult(false);

            public Task ShowCallBackAsync(string phoneDigitsOrRaw) => Task.CompletedTask;

            public Task<GroupEphemeralDuration?> ShowGroupEphemeralAsync(GroupEphemeralDuration current) =>
                Task.FromResult<GroupEphemeralDuration?>(null);

            public Task<ChatExportReadyChoice> ShowChatExportReadyAsync(string fileName, string infoText) =>
                Task.FromResult(ChatExportReadyChoice.Dismissed);
        }
    }
}
