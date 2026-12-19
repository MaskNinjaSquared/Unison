using System;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Helpers;
using Unison.Core.Models;

namespace Unison.Core.ViewModels
{
    /// <summary>Per-bubble media / pin actions (MVVM — not conversation-scoped).</summary>
    public partial class ChatMessageViewModel
    {
        /// <summary>Raised after a successful pin/unpin so the chat host can refresh chrome.</summary>
        public event EventHandler PinnedChanged;

        public async Task ShowReactionsAsync()
        {
            if (_dialogs == null || !HasReactions)
            {
                return;
            }

            try
            {
                await _dialogs.ShowReactionsDialogAsync(this);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    "[ChatMessageViewModel] ShowReactionsAsync: " + ex.Message);
            }
        }

        public async Task<string> EnsureAudioReadyAsync(bool showErrorDialog = false)
        {
            if (!Model.IsAudio || _messages == null)
            {
                LogMedia("audio-ensure-skip", "no-service-or-not-audio");
                return null;
            }

            LogMedia("audio-ensure-start");
            try
            {
                string uri = await _messages.EnsureAudioAvailableAsync(Model);
                if (string.IsNullOrWhiteSpace(uri))
                {
                    throw new InvalidOperationException("Audio unavailable.");
                }

                LogMedia("audio-ensure-ok", "uri=" + uri);
                return uri;
            }
            catch (Exception ex)
            {
                LogMediaError("audio-ensure-fail", ex);
                if (showErrorDialog)
                {
                    await ShowErrorSafeAsync(
                        "ChatDetail_AudioPlayFailed",
                        "Could not play this audio.");
                }

                return null;
            }
        }

        public async Task DownloadAudioAsync()
        {
            if (!Model.IsAudio)
            {
                return;
            }

            bool isRetry = AudioPlaybackStatus == AudioPlaybackStatus.NotAvailable;
            if (Model.HasLocalAudio && !isRetry)
            {
                return;
            }

            LogMedia("audio-download-click", "retry=" + isRetry);
            AudioPlaybackStatus = AudioPlaybackStatus.Downloading;
            RaiseMediaCommandsChanged();
            await AllowUiPaintAsync();
            try
            {
                string uri = await EnsureAudioReadyAsync(showErrorDialog: false);
                if (!string.IsNullOrWhiteSpace(uri) && Model.HasLocalAudio)
                {
                    AudioPlaybackStatus = AudioPlaybackStatus.Ready;
                    LogMedia("audio-download-ok");
                }
                else
                {
                    MarkAudioUnavailable();
                    LogMedia("audio-download-empty");
                }
            }
            catch (Exception ex)
            {
                MarkAudioUnavailable();
                LogMediaError("audio-download-fail", ex);
            }
            finally
            {
                RaiseMediaCommandsChanged();
            }
        }

        public async Task<string> EnsureImageReadyAsync(bool showErrorDialog = true)
        {
            if ((!Model.IsImage && !Model.IsSticker) || _messages == null)
            {
                return null;
            }

            // .webp without a system codec: the download converts it to PNG.
            // Do not auto-run this from the bubble ctor — that spiked Mobile memory on long timelines.
            bool needsWebPRepair = !string.IsNullOrWhiteSpace(Model.ImageUri)
                && Model.ImageUri.EndsWith(".webp", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(Model.ImageUri) && !needsWebPRepair)
            {
                return Model.ImageUri;
            }

            LogMedia(Model.IsSticker ? "sticker-ensure-start" : "image-ensure-start");
            try
            {
                string uri = await _messages.EnsureImageAvailableAsync(Model);
                if (string.IsNullOrWhiteSpace(uri))
                {
                    if (Model.IsSticker)
                    {
                        Model.IsStickerFailed = true;
                    }

                    throw new InvalidOperationException("Image unavailable.");
                }

                LogMedia(Model.IsSticker ? "sticker-ensure-ok" : "image-ensure-ok", "uri=" + uri);
                return uri;
            }
            catch (Exception ex)
            {
                LogMediaError(Model.IsSticker ? "sticker-ensure-fail" : "image-ensure-fail", ex);
                if (Model.IsSticker)
                {
                    Model.IsStickerFailed = true;
                    return null;
                }

                if (showErrorDialog)
                {
                    await ShowErrorSafeAsync(
                        "ChatDetail_ImageDownloadFailed",
                        "Could not download this image.");
                }

                return null;
            }
        }

        public async Task DownloadImageAsync()
        {
            if (!NeedsImageDownload)
            {
                return;
            }

            LogMedia("image-download-click");
            IsImageDownloading = true;
            RaiseMediaCommandsChanged();
            await AllowUiPaintAsync();
            try
            {
                string uri = await EnsureImageReadyAsync(showErrorDialog: true);
                LogMedia(string.IsNullOrWhiteSpace(uri) ? "image-download-empty" : "image-download-ok");
            }
            finally
            {
                IsImageDownloading = false;
                RaiseMediaCommandsChanged();
            }
        }

        public async Task<string> EnsureVideoReadyAsync(bool showErrorDialog = true)
        {
            if (!Model.IsVideoMedia || _messages == null)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(Model.VideoUri))
            {
                return Model.VideoUri;
            }

            LogMedia("video-ensure-start");
            try
            {
                string uri = await _messages.EnsureVideoAvailableAsync(Model);
                if (string.IsNullOrWhiteSpace(uri))
                {
                    throw new InvalidOperationException("Video unavailable.");
                }

                LogMedia("video-ensure-ok", "uri=" + uri);
                return uri;
            }
            catch (Exception ex)
            {
                LogMediaError("video-ensure-fail", ex);
                if (showErrorDialog)
                {
                    await ShowErrorSafeAsync(
                        "ChatDetail_VideoDownloadFailed",
                        "Could not download this video.");
                }

                return null;
            }
        }

        public async Task DownloadVideoAsync()
        {
            if (!NeedsVideoDownload)
            {
                return;
            }

            LogMedia("video-download-click");
            IsVideoDownloading = true;
            RaiseMediaCommandsChanged();
            await AllowUiPaintAsync();
            try
            {
                string uri = await EnsureVideoReadyAsync(showErrorDialog: true);
                LogMedia(string.IsNullOrWhiteSpace(uri) ? "video-download-empty" : "video-download-ok");
                if (!string.IsNullOrWhiteSpace(uri) && Model.IsGif)
                {
                    _gifAutoDownloadFailed = false;
                }
            }
            finally
            {
                IsVideoDownloading = false;
                RaiseMediaCommandsChanged();
                Raise(nameof(ShowVideoDownloadIcon));
            }
        }

        /// <summary>
        /// High devices fetch WhatsApp GIFs as soon as the bubble is materialized — no tap.
        /// Low / Unsupported keep the manual download control.
        /// </summary>
        private void ScheduleGifAutoDownloadIfNeeded()
        {
            if (_gifAutoDownloadStarted || _messages == null)
            {
                return;
            }

            if (_deviceCategory != DeviceCategory.High || !Model.IsGif)
            {
                return;
            }

            if (!Model.NeedsVideoDownload || !Model.CanDownloadVideo)
            {
                return;
            }

            _gifAutoDownloadStarted = true;
            _gifAutoDownloadTask = AutoDownloadGifAsync();
        }

        private async Task AutoDownloadGifAsync()
        {
            LogMedia("gif-auto-download-start");
            IsVideoDownloading = true;
            RaiseMediaCommandsChanged();
            Raise(nameof(ShowVideoDownloadIcon));
            await AllowUiPaintAsync();
            try
            {
                string uri = await EnsureVideoReadyAsync(showErrorDialog: false);
                if (string.IsNullOrWhiteSpace(uri))
                {
                    _gifAutoDownloadFailed = true;
                    LogMedia("gif-auto-download-empty");
                }
                else
                {
                    _gifAutoDownloadFailed = false;
                    LogMedia("gif-auto-download-ok");
                }
            }
            catch (Exception ex)
            {
                _gifAutoDownloadFailed = true;
                LogMediaError("gif-auto-download-fail", ex);
            }
            finally
            {
                IsVideoDownloading = false;
                RaiseMediaCommandsChanged();
                Raise(nameof(ShowVideoDownloadIcon));
                RaiseVideoUiChanged();
            }
        }

        public async Task<string> EnsureDocumentReadyAsync(bool showErrorDialog = false)
        {
            if (!Model.IsDocument || _messages == null)
            {
                LogMedia("document-ensure-skip", "no-service-or-not-document");
                return null;
            }

            if (!string.IsNullOrWhiteSpace(Model.DocumentUri))
            {
                return Model.DocumentUri;
            }

            LogMedia(
                "document-ensure-start",
                string.Format(
                    "hasKey={0}; hasUrl={1}; hasPath={2}; file={3}",
                    !string.IsNullOrWhiteSpace(Model.DocumentMediaKeyBase64),
                    !string.IsNullOrWhiteSpace(Model.DocumentUrl),
                    !string.IsNullOrWhiteSpace(Model.DocumentDirectPath),
                    Model.DocumentFileName ?? "?"));
            try
            {
                string uri = await _messages.EnsureDocumentAvailableAsync(Model);
                if (string.IsNullOrWhiteSpace(uri))
                {
                    throw new InvalidOperationException("Document unavailable.");
                }

                LogMedia("document-ensure-ok", "uri=" + uri);
                return uri;
            }
            catch (Exception ex)
            {
                LogMediaError("document-ensure-fail", ex);
                if (showErrorDialog)
                {
                    await ShowErrorSafeAsync(
                        "ChatDetail_DocumentDownloadFailed",
                        "Could not download this file.");
                }

                return null;
            }
        }

        /// <summary>
        /// Confirms (optional) then downloads. <c>true</c> ok, <c>false</c> fail, <c>null</c> cancelled.
        /// </summary>
        public async Task<bool?> DownloadDocumentAsync(bool confirmFirst)
        {
            if (!Model.IsDocument)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(Model.DocumentUri))
            {
                return true;
            }

            if (confirmFirst)
            {
                if (_dialogs == null)
                {
                    return false;
                }

                bool confirmed;
                try
                {
                    confirmed = await _dialogs.ShowConfirmAsync(
                        _strings?.Get("ChatDetail_DocumentDownloadTitle", "Download this file?") ?? "Download this file?",
                        _strings?.Get(
                            "ChatDetail_DocumentDownloadBody",
                            "The file will be saved locally so you can open it later.")
                            ?? "The file will be saved locally so you can open it later.",
                        _strings?.Get("ChatDetail_DocumentDownloadConfirm", "Download") ?? "Download",
                        _strings?.Get("ChatDetail_DocumentDownloadCancel", "Cancel") ?? "Cancel");
                }
                catch
                {
                    confirmed = false;
                }

                if (!confirmed)
                {
                    LogMedia("document-download-cancelled");
                    return null;
                }
            }

            LogMedia("document-download-click", "confirmFirst=" + confirmFirst + "; retry=" + _isDocumentDownloadFailed);
            IsDocumentDownloading = true;
            RaiseMediaCommandsChanged();
            // Let the ProgressRing paint before a fast failure returns.
            await AllowUiPaintAsync();
            try
            {
                string uri = await EnsureDocumentReadyAsync(showErrorDialog: false);
                if (string.IsNullOrWhiteSpace(uri))
                {
                    MarkDocumentUnavailable();
                    LogMedia("document-download-empty");
                    return false;
                }

                LogMedia("document-download-ok");
                return true;
            }
            catch (Exception ex)
            {
                MarkDocumentUnavailable();
                LogMediaError("document-download-fail", ex);
                return false;
            }
            finally
            {
                IsDocumentDownloading = false;
                RaiseMediaCommandsChanged();
            }
        }

        /// <summary>
        /// True when cache cleanup already removed this file. Shows the error dialog.
        /// </summary>
        public async Task<bool> NotifyIfMediaDeletedAsync()
        {
            if (_history == null ||
                string.IsNullOrWhiteSpace(Model.RemoteJid) ||
                string.IsNullOrWhiteSpace(Model.Id))
            {
                return false;
            }

            bool deleted;
            try
            {
                deleted = await _history.IsMediaDeletedAsync(Model.RemoteJid, Model.Id);
            }
            catch (Exception ex)
            {
                LogMedia("media-deleted-check-failed", ex.Message);
                return false;
            }

            if (!deleted)
            {
                return false;
            }

            if (_dialogs != null)
            {
                await _dialogs.ShowMessageAsync(
                    Text("MediaDeleted.Title", "Erro"),
                    Text("MediaDeleted.Message", "Arquivo Apagado no Dispositivo"),
                    Text("MediaDeleted.Close", "OK"));
            }

            return true;
        }

        public async Task DocumentPrimaryAsync()
        {
            if (!Model.IsDocument)
            {
                return;
            }

            if (await NotifyIfMediaDeletedAsync())
            {
                return;
            }

            if (HasLocalDocument)
            {
                await OpenDocumentAsync();
                return;
            }

            await DownloadDocumentAsync(confirmFirst: true);
        }

        public async Task OpenDocumentAsync()
        {
            if (!Model.IsDocument)
            {
                return;
            }

            if (await NotifyIfMediaDeletedAsync())
            {
                return;
            }

            // Overflow / ready menu: open the cached local file only (no download here).
            string uri = Model.DocumentUri;
            LogMedia("document-open-click", "hasLocal=" + HasLocalDocument);
            if (string.IsNullOrWhiteSpace(uri))
            {
                LogMedia("document-open-skip", "no-local-uri");
                await ShowErrorSafeAsync(
                    "ChatDetail_DocumentOpenFailed",
                    "Could not open this file.");
                return;
            }

            if (_uriLauncher == null)
            {
                LogMedia("document-open-skip", "no-launcher");
                return;
            }

            bool launched;
            try
            {
                launched = await _uriLauncher.LaunchLocalFileAsync(uri);
            }
            catch (Exception ex)
            {
                LogMediaError("document-open-fail", ex);
                launched = false;
            }

            if (!launched)
            {
                await ShowErrorSafeAsync(
                    "ChatDetail_DocumentOpenFailed",
                    "Could not open this file.");
            }
            else
            {
                LogMedia("document-open-ok");
            }
        }

        /// <summary>Ensures the document is in cache, then opens the save picker.</summary>
        public async Task ExportDocumentAsync()
        {
            if (!Model.IsDocument)
            {
                return;
            }

            if (!HasLocalDocument)
            {
                await DownloadDocumentAsync(confirmFirst: false);
            }

            if (HasLocalDocument)
            {
                await SaveDocumentAsAsync();
            }
        }

        public async Task SaveDocumentAsAsync()
        {
            if (!Model.IsDocument || _filePicker == null)
            {
                return;
            }

            // Copy the local cache to a user-chosen path via FileSavePicker.
            LogMedia("document-saveas-click");
            string uri = Model.DocumentUri;
            if (string.IsNullOrWhiteSpace(uri))
            {
                LogMedia("document-saveas-skip", "no-local-uri");
                await ShowErrorSafeAsync(
                    "ChatDetail_DocumentSaveFailed",
                    "Could not save this file.");
                return;
            }

            string suggested = !string.IsNullOrWhiteSpace(Model.DocumentFileName)
                ? Model.DocumentFileName.Trim()
                : ((_strings?.Get("ChatDetail_DocumentFallbackName", "Document") ?? "Document") + ".bin");

            try
            {
                await _filePicker.PickSaveLocalFileAsync(uri, suggested, Model.DocumentMimeType);
                LogMedia("document-saveas-ok", "suggested=" + suggested);
            }
            catch (Exception ex)
            {
                LogMediaError("document-saveas-fail", ex);
                await ShowErrorSafeAsync(
                    "ChatDetail_DocumentSaveFailed",
                    "Could not save this file.");
            }
        }

        /// <summary>
        /// Save as… for downloaded audio: Ogg/Opus → MP3 via <see cref="IAudioExportService"/>.
        /// </summary>
        public async Task SaveAudioAsAsync()
        {
            if (!Model.IsAudio || !HasLocalAudio || _audioExport == null)
            {
                return;
            }

            LogMedia("audio-saveas-click");
            string uri = Model.AudioUri;
            if (string.IsNullOrWhiteSpace(uri))
            {
                LogMedia("audio-saveas-skip", "no-local-uri");
                await ShowErrorSafeAsync(
                    "ChatDetail_DocumentSaveFailed",
                    "Could not save this file.");
                return;
            }

            string suggested = Model.IsVoiceMessage
                ? (_strings?.Get("ChatList_PreviewVoice", "Voice message") ?? "Voice message")
                : (_strings?.Get("ChatDetail_Audio", "Audio") ?? "Audio");

            try
            {
                string path = await _audioExport.SaveAsMp3Async(uri, suggested);
                if (string.IsNullOrWhiteSpace(path))
                {
                    LogMedia("audio-saveas-cancel");
                    return;
                }

                LogMedia("audio-saveas-ok", "path=" + path);
            }
            catch (Exception ex)
            {
                LogMediaError("audio-saveas-fail", ex);
                await ShowErrorSafeAsync(
                    "ChatDetail_DocumentSaveFailed",
                    "Could not save this file.");
            }
        }

        /// <summary>Pin/unpin this message in its chat (uses <see cref="ChatMessage.RemoteJid"/>).</summary>
        public async Task SetPinnedAsync(bool pin, uint durationSeconds = 604800)
        {
            if (_messages == null || string.IsNullOrWhiteSpace(Model.Id))
            {
                return;
            }

            string chatJid = Model.RemoteJid;
            if (string.IsNullOrWhiteSpace(chatJid))
            {
                LogMedia("pin-skip", "no-remote-jid");
                return;
            }

            LogMedia("pin-start", "pin=" + pin + "; duration=" + durationSeconds);
            try
            {
                await _messages.SetMessagePinnedAsync(chatJid, Model, pin, durationSeconds);
                PinnedChanged?.Invoke(this, EventArgs.Empty);
                LogMedia("pin-ok", "pin=" + pin);
            }
            catch (Exception ex)
            {
                LogMediaError("pin-fail", ex);
            }
        }

        public async Task SetStarredAsync(bool starred)
        {
            if (_messages == null || string.IsNullOrWhiteSpace(Model.Id))
            {
                return;
            }

            string chatJid = Model.RemoteJid;
            if (string.IsNullOrWhiteSpace(chatJid))
            {
                LogMedia("star-skip", "no-remote-jid");
                return;
            }

            LogMedia("star-start", "starred=" + starred);
            try
            {
                await _messages.SetMessageStarredAsync(chatJid, Model, starred);
                LogMedia("star-ok", "starred=" + starred);
            }
            catch (Exception ex)
            {
                LogMediaError("star-fail", ex);
            }
        }

        /// <summary>
        /// Single delete entry: shows for-me / for-everyone (when eligible) / cancel, then runs the choice.
        /// </summary>
        /// <returns>The choice that was executed (or <see cref="MessageDeleteChoice.Cancel"/>).</returns>
        public async Task<MessageDeleteChoice> PromptDeleteAsync()
        {
            if (_dialogs == null || !MessageDeleteEligibility.CanDeleteForMe(Model))
            {
                return MessageDeleteChoice.Cancel;
            }

            bool offerEveryone = MessageDeleteEligibility.CanDeleteForEveryone(
                Model,
                IsDeleteGroupChat,
                _viewerIsGroupAdmin,
                DateTime.UtcNow);

            string forMe = _strings?.Get("ChatDetail_DeleteForMe", "Delete for me")
                ?? "Delete for me";
            string forEveryone = _strings?.Get("ChatDetail_DeleteForEveryone", "Delete for everyone")
                ?? "Delete for everyone";
            string cancel = _strings?.Get("ChatDetail_DeleteCancel", "Cancel") ?? "Cancel";

            MessageDeleteChoice choice;
            try
            {
                choice = await _dialogs.ShowMessageDeleteAsync(
                    BuildDeletePromptContent(),
                    offerEveryone,
                    forMe,
                    forEveryone,
                    cancel);
            }
            catch (Exception ex)
            {
                LogMediaError("delete-prompt-fail", ex);
                return MessageDeleteChoice.Cancel;
            }

            if (choice == MessageDeleteChoice.ForEveryone)
            {
                await DeleteForEveryoneAsync();
                return MessageDeleteChoice.ForEveryone;
            }

            if (choice == MessageDeleteChoice.ForMe)
            {
                await DeleteForMeAsync();
                return MessageDeleteChoice.ForMe;
            }

            return MessageDeleteChoice.Cancel;
        }

        /// <summary>
        /// Delete this bubble for the account only (sent or received). Early-returns when ineligible.
        /// </summary>
        public async Task DeleteForMeAsync()
        {
            if (_messages == null || !MessageDeleteEligibility.CanDeleteForMe(Model))
            {
                return;
            }

            string chatJid = Model.RemoteJid;
            if (string.IsNullOrWhiteSpace(chatJid))
            {
                LogMedia("delete-for-me-skip", "no-remote-jid");
                return;
            }

            LogMedia("delete-for-me-start", "id=" + Model.Id);
            try
            {
                await _messages.DeleteMessageForMeAsync(chatJid, Model);
                LogMedia("delete-for-me-ok", "id=" + Model.Id);
                DeletedForMe?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                LogMediaError("delete-for-me-fail", ex);
            }
        }

        /// <summary>
        /// Revoke for everyone when FAQ rules allow. Uses <see cref="SetDeleteChatContext"/>.
        /// </summary>
        public async Task DeleteForEveryoneAsync()
        {
            if (_messages == null ||
                !MessageDeleteEligibility.CanDeleteForEveryone(
                    Model,
                    IsDeleteGroupChat,
                    _viewerIsGroupAdmin,
                    DateTime.UtcNow))
            {
                return;
            }

            string chatJid = Model.RemoteJid;
            if (string.IsNullOrWhiteSpace(chatJid))
            {
                LogMedia("delete-for-everyone-skip", "no-remote-jid");
                return;
            }

            LogMedia("delete-for-everyone-start", "id=" + Model.Id);
            try
            {
                await _messages.DeleteMessageForEveryoneAsync(
                    chatJid,
                    Model,
                    IsDeleteGroupChat,
                    _viewerIsGroupAdmin);
                LogMedia("delete-for-everyone-ok", "id=" + Model.Id);
            }
            catch (Exception ex)
            {
                LogMediaError("delete-for-everyone-fail", ex);
            }
        }

        private string BuildDeletePromptContent()
        {
            if (Model != null && Model.IsFromMe)
            {
                return _strings?.Get(
                           "ChatDetail_DeleteMessagePrompt",
                           "Delete message?")
                       ?? "Delete message?";
            }

            string author = ResolveDeleteAuthorLabel();
            string template = _strings?.Get(
                                  "ChatDetail_DeleteMessagePromptFrom",
                                  "Delete message from {0}?")
                              ?? "Delete message from {0}?";
            try
            {
                return string.Format(template, author);
            }
            catch (FormatException)
            {
                return template + " " + author;
            }
        }

        private string ResolveDeleteAuthorLabel()
        {
            string name = Model?.SenderName;
            if (!string.IsNullOrWhiteSpace(name) && !SelfChatNaming.IsKnownFallback(name))
            {
                return name.Trim();
            }

            string jid = Model?.ParticipantJid;
            if (string.IsNullOrWhiteSpace(jid))
            {
                jid = Model?.RemoteJid;
            }

            string phone = JidHelper.TryPhoneFromJid(jid);
            if (!string.IsNullOrWhiteSpace(phone))
            {
                return phone;
            }

            if (!string.IsNullOrWhiteSpace(jid))
            {
                return jid.Trim();
            }

            return _strings?.Get("ChatDetail_DeleteAuthorFallback", "contact") ?? "contact";
        }

        /// <summary>Yield so bindings (ProgressRing) paint before a fast network/key failure returns.</summary>
        private static async Task AllowUiPaintAsync()
        {
            await Task.Yield();
            // One frame ≈ paint ProgressRing visibility/IsActive flip on retry.
            await Task.Delay(16);
        }

        private async Task ViewDeletedContentAsync()
        {
            if (_dialogs == null || Model == null || !Model.IsRevoked)
            {
                return;
            }

            string title = Text("ChatDetail_DeletedMessageTitle", "Deleted message");
            string original = ResolveDeletedOriginalText();
            string body = string.IsNullOrWhiteSpace(original)
                ? Text(
                    "ChatDetail_DeletedBeforeReceived",
                    "This message was deleted before it could be delivered, so its content is not available.")
                : original;
            string close = Text("Common_OK", "OK");

            try
            {
                await _dialogs.ShowMessageAsync(title, body, close);
            }
            catch
            {
            }
        }

        /// <summary>Retained soft-delete body (Content, else Caption). Empty when arrived deleted.</summary>
        private string ResolveDeletedOriginalText()
        {
            if (Model == null)
            {
                return string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(Model.Content))
            {
                return Model.Content.Trim();
            }

            if (!string.IsNullOrWhiteSpace(Model.Caption))
            {
                return Model.Caption.Trim();
            }

            return string.Empty;
        }

        private async Task ShowErrorSafeAsync(string resourceKey, string fallback)
        {
            if (_dialogs == null)
            {
                return;
            }

            try
            {
                await _dialogs.ShowMessageAsync(
                    _strings?.Get("Toast_AppName", "Unison") ?? "Unison",
                    _strings?.Get(resourceKey, fallback) ?? fallback,
                    _strings?.Get("Common_OK", "OK") ?? "OK");
            }
            catch
            {
            }
        }

        private string Text(string key, string fallback)
        {
            return _strings == null ? fallback : _strings.Get(key, fallback);
        }

        private void LogMedia(string eventName, string details = null)
        {
            string id = Model?.Id ?? "?";
            string kind = Model != null ? Model.Kind.ToString() : "?";
            string payload = string.Format(
                "id={0}; kind={1}{2}",
                id,
                kind,
                string.IsNullOrWhiteSpace(details) ? string.Empty : "; " + details);

            try
            {
                _diagnostics?.Write("media", eventName, payload);
            }
            catch
            {
            }

            try
            {
                _sessionLogger?.WriteAlways("[media/" + eventName + "] " + payload);
            }
            catch
            {
            }

            System.Diagnostics.Debug.WriteLine("[media/" + eventName + "] " + payload);
        }

        private void LogMediaError(string eventName, Exception ex)
        {
            string detail = ex == null ? null : (ex.GetType().Name + ": " + ex.Message);
            LogMedia(eventName, detail);
            try
            {
                _sessionLogger?.WriteErrorAlways("[media/" + eventName + "]", ex);
            }
            catch
            {
            }

            try
            {
                if (ex != null)
                {
                    _diagnostics?.RecordException("media", eventName, ex, "id=" + (Model?.Id ?? "?"));
                }
            }
            catch
            {
            }
        }

        private void RaiseMediaCommandsChanged()
        {
            (DownloadAudioCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (DownloadImageCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (DownloadVideoCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (DocumentPrimaryCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (DownloadDocumentCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (OpenDocumentCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (SaveDocumentAsCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (SaveAudioAsCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ExportDocumentCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }
}
