using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Unison.Core.Contracts;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Exceptions;
using Unison.Core.Factories;
using Unison.Core.Helpers;
using Unison.Core.Mappers;
using Unison.Core.Models;
using Unison.Core.State;

namespace Unison.Core.ViewModels
{
    public partial class ChatDetailViewModel
    {
        private void RaiseComposerCommandsChanged()
        {
            OnPropertyChanged(nameof(CanCompose));
            RaiseSendMessageCanExecuteChanged();
            (AttachMediaCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (AttachAudioCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (AttachCameraCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (AttachFileCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (CreateStickerCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (PasteClipboardCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (StartRecordingCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (CancelRecordingCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (SendRecordingCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ToggleRecordingPauseCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ToggleViewOnceVoiceCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ToggleStickerBoxCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (InsertEmojiCommand as RelayCommand<string>)?.RaiseCanExecuteChanged();
            (OpenChatBackgroundPickerCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ReplySelectedMessageCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }

        private void RaiseSendMessageCanExecuteChanged() =>
            (SendMessageCommand as RelayCommand)?.RaiseCanExecuteChanged();

        private void RaisePinToStartCanExecuteChanged()
        {
            (PinToStartCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (DeleteChatCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ExportChatCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (ArchiveChatCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (UnarchiveChatCommand as RelayCommand)?.RaiseCanExecuteChanged();
            RaiseMuteCommandsCanExecuteChanged();
        }

        private async Task SendMessageAsync()
        {
            if (string.IsNullOrWhiteSpace(MessageText) || _activeChat == null) return;

            if (_composerEdit != null)
            {
                await SendEditAsync();
                return;
            }

            string jid = _activeChat.JID;
            OutgoingTextMentions wire = _mentions.GetMessage(_messageWireText);
            if (ComposerReply != null)
            {
                wire.Quote = OutgoingQuote.From(ComposerReply.Model, jid);
            }
            string text = _mentions.Text;
            string restoreWire = _messageWireText;
            IsSending = true;
            _composerHeld = true;
            _messageText = string.Empty;
            _messageWireText = string.Empty;
            OnPropertyChanged(nameof(MessageText));
            OnPropertyChanged(nameof(MessageWireText));
            CloseMentionMenu();
            DismissReply();
            RaiseSendMessageCanExecuteChanged();
            // Optimistic bubble is queued inside the service before transport completes —
            // ask the view to stick to bottom immediately.
            MessageSent?.Invoke(this, EventArgs.Empty);
            LogSend("text-start", "jid=" + jid + "; chars=" + text.Length);

            try
            {
                await _messageService.SendTextMessageAsync(jid, wire);
                _mentions.Clear();
                _composerHeld = false;
                if (!string.IsNullOrEmpty(_messageText))
                {
                    _mentions.SetText(_messageText);
                }

                RecordSentEmojis(text);
                MessageSent?.Invoke(this, EventArgs.Empty);
                _uiSounds?.PlayMessageSent();
                LogSend("text-ok", "jid=" + jid);
            }
            catch (UnisonUserException ex)
            {
                _composerHeld = false;
                _messageWireText = restoreWire;
                MessageText = text;
                OnPropertyChanged(nameof(MessageWireText));
                await PresentUserExceptionAsync(ex, "text-fail");
            }
            catch (Exception ex)
            {
                _composerHeld = false;
                _messageWireText = restoreWire;
                MessageText = text;
                OnPropertyChanged(nameof(MessageWireText));
                await PresentUserExceptionAsync(
                    new TextSendException("SendText failed: " + ex.Message, ex),
                    "text-fail");
            }
            finally
            {
                _composerHeld = false;
                IsSending = false;
            }
        }

        /// <summary>
        /// Sends the composer text as an edit of <see cref="ComposerEdit"/>. Edits carry plain text
        /// only. On failure the composer stays in edit mode with the user's text.
        /// </summary>
        private async Task SendEditAsync()
        {
            ChatMessageViewModel target = _composerEdit;
            string jid = _activeChat.JID;
            string text = _mentions.GetMessage(_messageWireText).Text ?? string.Empty;
            if (string.Equals(text.Trim(), (target.Model.Content ?? string.Empty).Trim(), StringComparison.Ordinal))
            {
                DismissEdit();
                return;
            }

            if (!MessageEditEligibility.CanEdit(target.Model, DateTime.UtcNow))
            {
                await PresentUserExceptionAsync(MessageEditException.WindowExpired(), "edit-expired");
                return;
            }

            IsSending = true;
            CloseMentionMenu();
            RaiseSendMessageCanExecuteChanged();
            LogSend("edit-start", "jid=" + jid + "; id=" + target.Model.Id + "; chars=" + text.Length);
            try
            {
                await _messageService.EditMessageAsync(jid, target.Model, text);
                DismissEdit();
                _uiSounds?.PlayMessageSent();
                LogSend("edit-ok", "jid=" + jid);
            }
            catch (UnisonUserException ex)
            {
                await PresentUserExceptionAsync(ex, "edit-fail");
            }
            catch (Exception ex)
            {
                await PresentUserExceptionAsync(
                    MessageEditException.SendFailed("EditText failed: " + ex.Message, ex),
                    "edit-fail");
            }
            finally
            {
                IsSending = false;
            }
        }

        private Task AttachMediaAsync() => AttachImagesAsync();

        private Task AttachAudioAsync() =>
            AttachAsync(() => _filePicker.PickChatAudioAsync(), SendPickedAudioAsync, "audio");

        private Task AttachDocumentAsync() =>
            AttachAsync(() => _filePicker.PickChatDocumentAsync(), SendPickedDocumentAsync, "document");

        private async Task AttachContactAsync()
        {
            if (_contactCards == null || _activeChat == null || _isSending || IsRecording)
            {
                return;
            }

            ContactCardShare card = await _contactCards.PickAsync().ConfigureAwait(true);
            if (card == null || string.IsNullOrWhiteSpace(card.Vcard))
            {
                return;
            }

            try
            {
                await _messageService.SendContactCardAsync(_activeChat.JID, card).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[ChatDetail] AttachContact failed: " + ex.Message);
                if (_dialogs != null)
                {
                    await _dialogs.ShowMessageAsync(
                        _strings?.Get("ChatDetail_AttachContactFailedTitle", "Contact not sent")
                            ?? "Contact not sent",
                        _strings?.Get(
                            "ChatDetail_AttachContactFailedBody",
                            "WhatsApp could not send this contact. Check your connection and try again.")
                            ?? "WhatsApp could not send this contact. Check your connection and try again.",
                        _strings?.Get("Common_Close", "Close") ?? "Close")
                        .ConfigureAwait(true);
                }
            }
        }

        private async Task AttachStickerAsync()
        {
            if (_stickerPicker == null || _activeChat == null || _isSending || IsRecording)
            {
                return;
            }

            string jid = _activeChat.JID;
            StickerShare sticker;
            try
            {
                sticker = await _stickerPicker.PickOrCreateAsync().ConfigureAwait(true);
            }
            catch (UnisonUserException ex)
            {
                await PresentUserExceptionAsync(ex, "sticker-pick-fail");
                return;
            }
            catch (Exception ex)
            {
                await PresentUserExceptionAsync(
                    StickerException.CreateFailed("PickSticker failed: " + ex.Message, ex),
                    "sticker-pick-fail");
                return;
            }

            if (sticker == null || !sticker.IsValid)
            {
                return;
            }

            LogSend("sticker-start", "jid=" + jid + "; bytes=" + sticker.Bytes.Length);
            try
            {
                await _messageService.SendStickerAsync(
                    jid,
                    sticker.Bytes,
                    sticker.Width,
                    sticker.Height,
                    sticker.IsAnimated).ConfigureAwait(true);
                CloseStickerBox();
                MessageSent?.Invoke(this, EventArgs.Empty);
                _uiSounds?.PlayMessageSent();
                LogSend("sticker-ok", "jid=" + jid);
            }
            catch (Exception ex)
            {
                await PresentUserExceptionAsync(
                    StickerException.SendFailed("SendSticker failed: " + ex.Message, ex),
                    "sticker-fail");
            }
        }

        private async Task AttachLocationAsync()
        {
            if (_locations == null || _activeChat == null || _isSending || IsRecording)
            {
                return;
            }

            LocationShare location = await _locations.PickAsync().ConfigureAwait(true);
            if (location == null)
            {
                return;
            }

            try
            {
                await _messageService.SendLocationAsync(_activeChat.JID, location).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[ChatDetail] AttachLocation failed: " + ex.Message);
                if (_dialogs != null)
                {
                    await _dialogs.ShowMessageAsync(
                        _strings?.Get("ChatDetail_AttachLocationFailedTitle", "Location not sent")
                            ?? "Location not sent",
                        _strings?.Get(
                            "ChatDetail_AttachLocationFailedBody",
                            "WhatsApp could not send this location. Check your connection and try again.")
                            ?? "WhatsApp could not send this location. Check your connection and try again.",
                        _strings?.Get("Common_Close", "Close") ?? "Close")
                        .ConfigureAwait(true);
                }
            }
        }

        /// <summary>
        /// Feeds a camera JPEG into the same image-send preview used by gallery attach.
        /// </summary>
        public Task AcceptCapturedPhotoAsync(byte[] jpegBytes)
        {
            if (jpegBytes == null || jpegBytes.Length == 0 || _activeChat == null)
            {
                return Task.CompletedTask;
            }

            return SendPickedImageAsync(
                _activeChat.JID,
                new PickedChatMedia
                {
                    Bytes = jpegBytes,
                    MimeType = "image/jpeg",
                    FileName = "camera.jpg",
                    IsImage = true
                });
        }

        /// <summary>Opens the Shell camera overlay and sends the JPEG through the image preview.</summary>
        private async Task AttachCameraAsync()
        {
            if (_cameraPick == null || _activeChat == null || _isSending || IsRecording)
            {
                return;
            }

            // Stay on the UI sync context: ShowImageSendPreviewAsync is a ContentDialog
            // (RPC_E_WRONG_THREAD if we ConfigureAwait(false) across PickJpegAsync).
            byte[] jpeg = await _cameraPick.PickJpegAsync().ConfigureAwait(true);
            if (jpeg == null || jpeg.Length == 0)
            {
                return;
            }

            await AcceptCapturedPhotoAsync(jpeg).ConfigureAwait(true);
        }

        /// <summary>
        /// Picks a file of one kind and sends it, with the guards and the failure reporting that
        /// every attachment shares.
        /// </summary>
        /// <remarks>
        /// One picker per kind, rather than the single mixed one this used to open. The old picker
        /// accepted pictures and audio together and then read the extension back off the chosen
        /// file to decide which it had been handed - a guess it only had to make because the user
        /// had not been asked. Now the menu item is the answer.
        /// </remarks>
        private async Task AttachAsync(
            Func<Task<PickedChatMedia>> pick,
            Func<string, PickedChatMedia, Task> send,
            string kind)
        {
            if (_activeChat == null || _isSending || IsRecording) return;

            string targetJid = _activeChat.JID;
            try
            {
                PickedChatMedia picked = await pick();
                if (picked == null || picked.Bytes == null || picked.Bytes.Length == 0)
                {
                    LogSend("attach-cancelled", "kind=" + kind);
                    return;
                }

                await send(targetJid, picked);
            }
            catch (UnisonUserException ex)
            {
                IsSending = false;
                await PresentUserExceptionAsync(ex, "attach-fail");
            }
            catch (Exception ex)
            {
                IsSending = false;
                await PresentUserExceptionAsync(
                    new AttachmentSendException("Attach failed: " + ex.Message, ex),
                    "attach-fail");
            }
        }

        private async Task AttachImagesAsync()
        {
            if (_activeChat == null || _isSending || IsRecording)
            {
                return;
            }

            string targetJid = _activeChat.JID;
            try
            {
                IReadOnlyList<PickedChatMedia> picked = await _filePicker.PickChatImagesAsync();
                if (picked == null || picked.Count == 0)
                {
                    LogSend("attach-cancelled", "kind=image");
                    return;
                }

                await SendPickedImagesAsync(targetJid, picked);
            }
            catch (UnisonUserException ex)
            {
                IsSending = false;
                await PresentUserExceptionAsync(ex, "attach-fail");
            }
            catch (Exception ex)
            {
                IsSending = false;
                await PresentUserExceptionAsync(
                    new AttachmentSendException("Attach failed: " + ex.Message, ex),
                    "attach-fail");
            }
        }

        private async Task SendPickedAudioAsync(string targetJid, PickedChatMedia picked)
        {
            IsSending = true;
            MessageSent?.Invoke(this, EventArgs.Empty);
            LogSend("audio-attach-start", "bytes=" + picked.Bytes.Length);
            try
            {
                await _messageService.SendAudioMessageAsync(
                    targetJid,
                    picked.Bytes,
                    picked.MimeType ?? "audio/mp4",
                    durationSeconds: 0,
                    isVoiceMessage: false);
                MessageSent?.Invoke(this, EventArgs.Empty);
                _uiSounds?.PlayMessageSent();
                LogSend("audio-attach-ok");
            }
            catch (UnisonUserException ex)
            {
                await PresentUserExceptionAsync(ex, "audio-attach-fail");
            }
            catch (Exception ex)
            {
                await PresentUserExceptionAsync(
                    new AudioSendException("Attach audio failed: " + ex.Message, ex),
                    "audio-attach-fail");
            }
            finally
            {
                IsSending = false;
            }
        }

        private async Task SendPickedDocumentAsync(string targetJid, PickedChatMedia picked)
        {
            if (!picked.IsDocument)
            {
                await PresentUserExceptionAsync(
                    new AttachmentSendException("Unsupported attachment type."),
                    "attach-unsupported");
                return;
            }

            string info = string.Format(
                "{0} ({1} KB)",
                picked.FileName ?? "document",
                picked.Bytes.Length / 1024);
            string seedCaption = string.IsNullOrWhiteSpace(MessageText) ? null : MessageText.Trim();
            ImageSendPreviewResult preview = await _dialogs.ShowDocumentSendPreviewAsync(
                picked.FileName,
                info,
                seedCaption);
            if (preview == null || !preview.Confirmed || _activeChat == null)
            {
                LogSend("document-attach-cancelled");
                return;
            }

            string caption = string.IsNullOrWhiteSpace(preview.Caption) ? null : preview.Caption.Trim();
            IsSending = true;
            MessageSent?.Invoke(this, EventArgs.Empty);
            LogSend("document-attach-start", "bytes=" + picked.Bytes.Length);
            try
            {
                await _messageService.SendDocumentAsync(
                    targetJid,
                    picked.Bytes,
                    picked.MimeType,
                    picked.FileName,
                    caption);
                if (!string.IsNullOrWhiteSpace(caption) &&
                    string.Equals(MessageText?.Trim(), seedCaption, StringComparison.Ordinal))
                {
                    MessageText = string.Empty;
                }

                MessageSent?.Invoke(this, EventArgs.Empty);
                _uiSounds?.PlayMessageSent();
                LogSend("document-attach-ok");
            }
            catch (UnisonUserException ex)
            {
                await PresentUserExceptionAsync(ex, "document-attach-fail");
            }
            catch (Exception ex)
            {
                await PresentUserExceptionAsync(
                    new AttachmentSendException("Attach document failed: " + ex.Message, ex),
                    "document-attach-fail");
            }
            finally
            {
                IsSending = false;
            }
        }

        private async Task SendPickedImageAsync(string targetJid, PickedChatMedia picked)
        {
            await SendPickedImagesAsync(targetJid, new[] { picked });
        }

        private async Task SendPickedImagesAsync(string targetJid, IReadOnlyList<PickedChatMedia> picked)
        {
            if (picked == null || picked.Count == 0)
            {
                return;
            }

            for (int i = 0; i < picked.Count; i++)
            {
                if (picked[i] == null ||
                    !picked[i].IsImage ||
                    picked[i].Bytes == null ||
                    picked[i].Bytes.Length == 0)
                {
                    await PresentUserExceptionAsync(
                        new AttachmentSendException("Unsupported attachment type."),
                        "attach-unsupported");
                    return;
                }
            }

            long totalBytes = picked.Sum(image => (long)image.Bytes.Length);
            string batchInfoFormat = _strings != null
                ? _strings.Get("ChatDetail_ImageBatchInfo", "{0} images ({1} KB)")
                : "{0} images ({1} KB)";
            string info = picked.Count == 1
                ? string.Format(
                    "{0} ({1} KB)",
                    picked[0].FileName ?? "image",
                    picked[0].Bytes.Length / 1024)
                : string.Format(
                    batchInfoFormat,
                    picked.Count,
                    totalBytes / 1024);
            string seedCaption = string.IsNullOrWhiteSpace(MessageText) ? null : MessageText.Trim();
            ImageSendPreviewResult preview = await _dialogs.ShowImageSendPreviewAsync(
                picked.Select(image => image.Bytes).ToList(),
                info,
                seedCaption);
            if (preview == null || !preview.Confirmed || _activeChat == null)
            {
                LogSend("image-attach-cancelled");
                return;
            }

            string caption = string.IsNullOrWhiteSpace(preview.Caption) ? null : preview.Caption.Trim();
            IsSending = true;
            MessageSent?.Invoke(this, EventArgs.Empty);
            LogSend("image-attach-start", "count=" + picked.Count + "; bytes=" + totalBytes);
            try
            {
                await _messageService.SendImagesAsync(
                    targetJid,
                    picked.Select(image => image.Bytes).ToList(),
                    caption);
                if (!string.IsNullOrWhiteSpace(caption) &&
                    string.Equals(MessageText?.Trim(), seedCaption, StringComparison.Ordinal))
                {
                    MessageText = string.Empty;
                }

                MessageSent?.Invoke(this, EventArgs.Empty);
                _uiSounds?.PlayMessageSent();
                LogSend("image-attach-ok");
            }
            catch (UnisonUserException ex)
            {
                await PresentUserExceptionAsync(ex, "image-attach-fail");
            }
            catch (Exception ex)
            {
                await PresentUserExceptionAsync(
                    new ImageSendException("Attach image failed: " + ex.Message, ex),
                    "image-attach-fail");
            }
            finally
            {
                IsSending = false;
            }
        }

        /// <summary>
        /// Applies a Share Target payload to the open conversation: seeds the composer for text,
        /// and runs the existing attach previews for media.
        /// </summary>
        public async Task ApplyIncomingShareAsync(IncomingSharePayload payload)
        {
            if (payload == null || payload.IsEmpty || _activeChat == null)
            {
                return;
            }

            string targetJid = _activeChat.JID;
            if (string.IsNullOrWhiteSpace(targetJid))
            {
                return;
            }

            if (payload.HasText)
            {
                MessageText = payload.Text.Trim();
            }

            if (!payload.HasMedia)
            {
                return;
            }

            await SendPickedMediaBatchAsync(targetJid, payload.Media);
        }

        /// <summary>
        /// Sync peek for a composer paste (Ctrl+V or the context menu): true when the clipboard
        /// advertises media, and the caller must cancel the text box's own paste, which would
        /// embed the picture in the composer. Starts <see cref="PasteClipboardCommand"/> when the
        /// composer allows it; otherwise the media is dropped rather than embedded.
        /// </summary>
        public bool TryBeginPasteClipboardMedia()
        {
            if (_copy == null || !_copy.HasPasteableMedia())
            {
                return false;
            }

            if (CanCompose && PasteClipboardCommand != null && PasteClipboardCommand.CanExecute(null))
            {
                PasteClipboardCommand.Execute(null);
            }

            return true;
        }

        /// <summary>
        /// Composer paste (Ctrl+V or the context menu) when the clipboard holds Image / Audio /
        /// Document bytes (not plain text).
        /// </summary>
        private async Task PasteClipboardAsync()
        {
            if (_copy == null || _activeChat == null || _isSending || IsRecording)
            {
                return;
            }

            string targetJid = _activeChat.JID;
            if (string.IsNullOrWhiteSpace(targetJid))
            {
                return;
            }

            ClipboardPasteResult paste;
            try
            {
                paste = await _copy.ReadPasteAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[ChatDetail] PasteClipboard read: " + ex.Message);
                return;
            }

            if (paste == null || !paste.HasMedia)
            {
                return;
            }

            try
            {
                await SendPickedMediaBatchAsync(targetJid, paste.Media);
            }
            catch (UnisonUserException ex)
            {
                IsSending = false;
                await PresentUserExceptionAsync(ex, "paste-fail");
            }
            catch (Exception ex)
            {
                IsSending = false;
                await PresentUserExceptionAsync(
                    new AttachmentSendException("Paste failed: " + ex.Message, ex),
                    "paste-fail");
            }
        }

        /// <summary>
        /// Routes a mixed media list the same way Share Target does (images batched; audio/doc one-by-one).
        /// </summary>
        private async Task SendPickedMediaBatchAsync(string targetJid, IReadOnlyList<PickedChatMedia> media)
        {
            if (string.IsNullOrWhiteSpace(targetJid) || media == null || media.Count == 0)
            {
                return;
            }

            var images = new List<PickedChatMedia>();
            foreach (PickedChatMedia item in media)
            {
                if (item == null)
                {
                    continue;
                }

                if (item.IsImage)
                {
                    images.Add(item);
                    continue;
                }

                if (item.IsAudio)
                {
                    await SendPickedAudioAsync(targetJid, item);
                    continue;
                }

                if (item.IsDocument)
                {
                    await SendPickedDocumentAsync(targetJid, item);
                }
            }

            if (images.Count > 0)
            {
                await SendPickedImagesAsync(targetJid, images);
            }
        }

        private int _recordingCueGeneration;

        private async Task StartRecordingAsync()
        {
            if (_activeChat == null || _isSending || IsRecording) return;

            // Collapse the growing composer back to one line before the recording overlay
            // takes over (audio flow may change later; for now clear is enough).
            if (!string.IsNullOrEmpty(MessageText))
            {
                MessageText = string.Empty;
            }

            string chatJid = _activeChat.JID;
            try
            {
                if (_audioRecording == null ||
                    !await _audioRecording.EnsureMicrophoneAccessAsync())
                {
                    _uiSounds?.PlayVoiceNoteError();
                    await ShowSimpleErrorAsync(
                        "ChatDetail_RecordFailed",
                        "Could not record audio. Check microphone permission.");
                    return;
                }
            }
            catch (Exception ex)
            {
                LogSendError("record-permission-fail", ex);
                _uiSounds?.PlayVoiceNoteError();
                await ShowSimpleErrorAsync(
                    "ChatDetail_RecordFailed",
                    "Could not record audio. Check microphone permission.");
                return;
            }

            int generation = ++_recordingCueGeneration;
            _uiSounds?.PlayVoiceNoteStart();
            await Task.Delay(VoiceNoteCueTiming.StartRecordingDelayMs);
            if (generation != _recordingCueGeneration ||
                _isSending ||
                IsRecording ||
                _activeChat == null ||
                !string.Equals(_activeChat.JID, chatJid, StringComparison.Ordinal))
            {
                return;
            }

            try
            {
                LogSend("record-start");
                _recordingSession = await _audioRecording.StartAsync();
                _recordingChatJid = chatJid;
                RecordingElapsedText = "0:00";
                IsViewOnceVoice = false;
                VoiceRecordingState = VoiceRecordingState.Playing;
                StartElapsedLoop();
            }
            catch (Exception ex)
            {
                LogSendError("record-start-fail", ex);
                _uiSounds?.PlayVoiceNoteError();
                await CancelRecordingCoreAsync();
                await ShowSimpleErrorAsync(
                    "ChatDetail_RecordFailed",
                    "Could not record audio. Check microphone permission.");
            }
        }

        private async Task StopAndSendRecordingAsync()
        {
            _recordingCueGeneration++;
            var session = _recordingSession ?? _audioRecording.Current;
            string targetJid = _recordingChatJid ?? _activeChat?.JID;

            StopElapsedLoop();

            if (session == null || !session.IsActive)
            {
                await ClearRecordingUiAsync();
                return;
            }

            AudioRecordingResult recording;
            try
            {
                recording = await session.StopAsync();
                _ = PlayStopCueAfterDelayAsync();
            }
            catch (Exception ex)
            {
                LogSendError("record-stop-fail", ex);
                _uiSounds?.PlayVoiceNoteError();
                await CancelRecordingCoreAsync();
                await ShowSimpleErrorAsync(
                    "ChatDetail_RecordFailed",
                    "Could not record audio. Check microphone permission.");
                return;
            }

            bool viewOnce = IsViewOnceVoice;
            _recordingSession = null;
            _recordingChatJid = null;
            VoiceRecordingState = VoiceRecordingState.Pristine;
            RecordingElapsedText = "0:00";

            if (string.IsNullOrWhiteSpace(targetJid))
            {
                await ShowSimpleErrorAsync(
                    "ChatDetail_RecordingChatUnavailable",
                    "The conversation for this recording is no longer available.");
                return;
            }

            IsSending = true;
            MessageSent?.Invoke(this, EventArgs.Empty);
            LogSend("voice-send-start", "bytes=" + (recording.Bytes?.Length ?? 0));
            try
            {
                await _messageService.SendAudioMessageAsync(
                    targetJid,
                    recording.Bytes,
                    recording.MimeType ?? "audio/ogg; codecs=opus",
                    recording.DurationSeconds,
                    recording.IsVoiceNote,
                    viewOnce);
                MessageSent?.Invoke(this, EventArgs.Empty);
                _uiSounds?.PlayMessageSent();
                LogSend("voice-send-ok");
            }
            catch (UnisonUserException ex)
            {
                await PresentUserExceptionAsync(ex, "voice-send-fail");
            }
            catch (Exception ex)
            {
                await PresentUserExceptionAsync(
                    new AudioSendException("Voice send failed: " + ex.Message, ex),
                    "voice-send-fail");
            }
            finally
            {
                IsSending = false;
            }
        }

        /// <summary>Outer safety net so async command exceptions never tear down the app.</summary>
        private async Task RunSafeAsync(Func<Task> action, string op)
        {
            try
            {
                await action();
            }
            catch (UnisonUserException ex)
            {
                await PresentUserExceptionAsync(ex, op + "-unhandled");
            }
            catch (Exception ex)
            {
                LogSendError(op + "-unhandled", ex);
                await ShowSimpleErrorAsync(
                    "ChatDetail_AttachSendFailed",
                    "Could not complete that action.");
            }
        }

        private async Task PresentUserExceptionAsync(UnisonUserException ex, string logEvent)
        {
            if (ex == null)
            {
                return;
            }

            LogSendError(logEvent, ex);
            await ShowSimpleErrorAsync(ex.ResourceKey, ex.FallbackMessage);
        }

        private async Task ShowSimpleErrorAsync(string resourceKey, string fallback)
        {
            if (_dialogs == null)
            {
                return;
            }

            try
            {
                await _dialogs.ShowMessageAsync(
                    _strings != null ? _strings.Get("Toast_AppName", "Unison") : "Unison",
                    _strings != null ? _strings.Get(resourceKey, fallback) : fallback,
                    _strings != null ? _strings.Get("Common_OK", "OK") : "OK");
            }
            catch (Exception dialogEx)
            {
                System.Diagnostics.Debug.WriteLine("[ChatDetailViewModel] dialog failed: " + dialogEx.Message);
            }
        }

        private void LogSend(string eventName, string details = null)
        {
            string jid = _activeChat?.JID ?? "?";
            string payload = string.Format(
                "jid={0}{1}",
                jid,
                string.IsNullOrWhiteSpace(details) ? string.Empty : "; " + details);

            try
            {
                _diagnostics?.Write("send", eventName, payload);
            }
            catch
            {
            }

            try
            {
                _sessionLogger?.WriteAlways("[send/" + eventName + "] " + payload);
            }
            catch
            {
            }

            System.Diagnostics.Debug.WriteLine("[send/" + eventName + "] " + payload);
        }

        private void LogSendError(string eventName, Exception ex)
        {
            string detail = ex == null ? null : (ex.GetType().Name + ": " + ex.Message);
            LogSend(eventName, detail);
            try
            {
                _sessionLogger?.WriteErrorAlways("[send/" + eventName + "]", ex);
            }
            catch
            {
            }

            try
            {
                if (ex != null)
                {
                    _diagnostics?.RecordException("send", eventName, ex, "jid=" + (_activeChat?.JID ?? "?"));
                }
            }
            catch
            {
            }
        }

        private async Task PlayStopCueAfterDelayAsync()
        {
            int generation = _recordingCueGeneration;
            await Task.Delay(VoiceNoteCueTiming.StopSoundDelayMs);
            if (generation != _recordingCueGeneration)
            {
                return;
            }

            _uiSounds?.PlayVoiceNoteStop();
        }

        private async Task ToggleRecordingPauseAsync()
        {
            var session = _recordingSession ?? _audioRecording?.Current;
            if (session == null || !session.IsActive)
            {
                return;
            }

            try
            {
                if (session.IsPaused)
                {
                    await session.ResumeAsync().ConfigureAwait(true);
                    VoiceRecordingState = VoiceRecordingState.Playing;
                }
                else
                {
                    await session.PauseAsync().ConfigureAwait(true);
                    VoiceRecordingState = VoiceRecordingState.Paused;
                }
            }
            catch (Exception ex)
            {
                LogSendError("record-pause-fail", ex);
                _uiSounds?.PlayVoiceNoteError();
            }
        }

        private async Task CancelRecordingCoreAsync()
        {
            _recordingCueGeneration++;
            StopElapsedLoop();

            var session = _recordingSession ?? _audioRecording?.Current;
            _recordingSession = null;
            _recordingChatJid = null;

            try
            {
                if (session != null && session.IsActive)
                {
                    await session.CancelAsync();
                    _uiSounds?.PlayVoiceNoteStop();
                }
            }
            catch (Exception ex)
            {
                LogSendError("record-cancel", ex);
                _uiSounds?.PlayVoiceNoteError();
            }
            finally
            {
                await ClearRecordingUiAsync();
            }
        }

        private Task ClearRecordingUiAsync()
        {
            return _dispatcher.RunAsync(() =>
            {
                VoiceRecordingState = VoiceRecordingState.Pristine;
                RecordingElapsedText = "0:00";
            });
        }

        private void StartElapsedLoop()
        {
            StopElapsedLoop();
            _elapsedCts = new CancellationTokenSource();
            var token = _elapsedCts.Token;
            var session = _recordingSession;

            _ = Task.Run(async () =>
            {
                try
                {
                    while (!token.IsCancellationRequested && session != null && session.IsActive)
                    {
                        string text = FormatElapsed(session.Elapsed);
                        await _dispatcher.RunAsync(() =>
                        {
                            if (_recordingSession == session && IsRecording)
                            {
                                RecordingElapsedText = text;
                            }
                        });
                        await Task.Delay(250, token);
                    }
                }
                catch (TaskCanceledException)
                {
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("[ChatDetailViewModel] Elapsed loop: " + ex.Message);
                }
            }, token);
        }

        private void StopElapsedLoop()
        {
            try
            {
                _elapsedCts?.Cancel();
            }
            catch
            {
            }

            _elapsedCts?.Dispose();
            _elapsedCts = null;
        }

        private static string FormatElapsed(TimeSpan elapsed)
        {
            if (elapsed.TotalHours >= 1)
            {
                return string.Format(
                    "{0}:{1:D2}:{2:D2}",
                    (int)elapsed.TotalHours,
                    elapsed.Minutes,
                    elapsed.Seconds);
            }

            return string.Format("{0}:{1:D2}", (int)elapsed.TotalMinutes, elapsed.Seconds);
        }

        /// <summary>Inserts one row at its chronological position (live append / load-more).</summary>
        public ChatMessageViewModel InsertTimelineMessage(ChatMessage message)
        {
            if (message == null || _messageFactory == null)
            {
                return null;
            }

            var vm = CreateMessageVm(message);
            if (vm == null)
            {
                return null;
            }

            int index = _messageService.FindTimelineInsertIndex(
                Messages.Count,
                i => Messages[i]?.Timestamp ?? DateTime.MinValue,
                i => Messages[i]?.Id,
                message.Timestamp,
                message.Id);
            Messages.Insert(index, vm);
            return vm;
        }

        /// <summary>
        /// One pass over the visible timeline: run chrome, date chips, sender labels, and group
        /// author avatars. The bubble only binds the resolved <see cref="ChatMessage.ContactUri"/>.
        /// Mentions refresh stays here (needs bubble VMs).
    }
}
