using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using Unison.Core.Helpers;
using Unison.Core.Mappers;

namespace Unison.Core.Models
{
    public class ChatMessage : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        private string _id;
        public string Id 
        { 
            get => _id; 
            set
            {
                if (_id == value) return;
                _id = value;
                OnPropertyChanged();
            }
        }

        private string _content;
        public string Content 
        { 
            get => _content; 
            set
            {
                if (_content == value) return;
                _content = value;
                OnPropertyChanged();
                Raise(
                    nameof(DocumentDisplayName),
                    nameof(IsDocument),
                    nameof(ShowTextContent));
            }
        }

        private DateTime _timestamp;
        public DateTime Timestamp 
        { 
            get => _timestamp; 
            set
            {
                if (_timestamp == value) return;
                _timestamp = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FormattedTime));
            }
        }

        private bool _isFromMe;
        public bool IsFromMe 
        { 
            get => _isFromMe; 
            set
            {
                if (_isFromMe == value) return;
                _isFromMe = value;
                OnPropertyChanged();
                RaiseStatusUiChanged();
            } 
        }

        public const string StatusPending = "pending";
        public const string StatusSent = "sent";
        public const string StatusDelivered = "delivered";
        public const string StatusRead = "read";
        public const string StatusFailed = "failed";

        /// <summary>
        /// Local-only identity for an outgoing multi-image picker batch. It is never sent over
        /// WhatsApp and lets the timeline render a compact gallery without losing each message.
        /// </summary>
        private string _localMediaBatchId;
        public string LocalMediaBatchId
        {
            get => _localMediaBatchId;
            set
            {
                if (_localMediaBatchId == value) return;
                _localMediaBatchId = value;
                OnPropertyChanged();
            }
        }

        /// <summary>Zero-based position inside <see cref="LocalMediaBatchId"/>.</summary>
        private int _localMediaBatchIndex;
        public int LocalMediaBatchIndex
        {
            get => _localMediaBatchIndex;
            set
            {
                if (_localMediaBatchIndex == value) return;
                _localMediaBatchIndex = value;
                OnPropertyChanged();
            }
        }

        /// <summary>Number of images selected in <see cref="LocalMediaBatchId"/>.</summary>
        private int _localMediaBatchCount;
        public int LocalMediaBatchCount
        {
            get => _localMediaBatchCount;
            set
            {
                if (_localMediaBatchCount == value) return;
                _localMediaBatchCount = value;
                OnPropertyChanged();
            }
        }

        private string _status;
        public string Status
        {
            get => _status;
            set
            {
                if (string.Equals(_status, value, StringComparison.OrdinalIgnoreCase)) return;
                _status = value;
                OnPropertyChanged();
                RaiseStatusUiChanged();
            }
        }

        /// <summary>
        /// UnisonIcons PUA glyph for outgoing ticks (EA03 single / EA04 double). Empty when N/A.
        /// </summary>
        [JsonIgnore]
        public string StatusGlyph
        {
            get
            {
                if (!IsFromMe || IsSendFailed) return string.Empty;
                // Channels have no peer delivery/read receipts — always the single sent tick.
                if (JidHelper.IsNewsletterJid(RemoteJid))
                {
                    return "\uEA03";
                }

                switch ((Status ?? string.Empty).ToLowerInvariant())
                {
                    case StatusDelivered:
                    case StatusRead:
                        return "\uEA04";
                    case StatusPending:
                    case StatusSent:
                    default:
                        return "\uEA03";
                }
            }
        }

        /// <summary>
        /// Legacy PNG URI for outgoing ticks. Prefer <see cref="StatusGlyph"/> + UnisonIconFont.
        /// </summary>
        [JsonIgnore]
        public string StatusCheckmarkUri
        {
            get
            {
                if (!IsFromMe || IsSendFailed)
                {
                    return null;
                }

                switch ((Status ?? string.Empty).ToLowerInvariant())
                {
                    case StatusRead:
                        return "ms-appx:///Assets/Checkmarks/read_message.png";
                    case StatusDelivered:
                        return "ms-appx:///Assets/Checkmarks/delivered_message.png";
                    case StatusPending:
                    case StatusSent:
                    default:
                        // Pending uses the single-tick asset until server ack arrives.
                        return "ms-appx:///Assets/Checkmarks/sent_message.png";
                }
            }
        }

        [JsonIgnore]
        public bool HasStatusCheckmark => !string.IsNullOrEmpty(StatusGlyph);

        [JsonIgnore]
        public bool IsReadStatus =>
            !JidHelper.IsNewsletterJid(RemoteJid) &&
            string.Equals(Status, StatusRead, StringComparison.OrdinalIgnoreCase);

        [JsonIgnore]
        public bool ShowReadStatusCheckmark => HasStatusCheckmark && IsReadStatus;

        [JsonIgnore]
        public bool ShowUnreadStatusCheckmark => HasStatusCheckmark && !IsReadStatus;

        [JsonIgnore]
        public bool IsSendFailed => string.Equals(Status, StatusFailed, StringComparison.OrdinalIgnoreCase);

        private string _senderName;
        public string SenderName 
        { 
            get => _senderName; 
            set
            {
                if (string.Equals(_senderName, value, StringComparison.Ordinal)) return;
                _senderName = value;
                OnPropertyChanged();
            }
        }

        private ChatMessageKind _kind;
        /// <summary>
        /// Protocol-derived type. Prefer this over parsing <see cref="Content"/>.
        /// Legacy rows may only have <see cref="IsImage"/> / audio flags — call
        /// <see cref="EnsureKindFromLegacyFlags"/> after deserialize if needed.
        /// </summary>
        public ChatMessageKind Kind
        {
            get => _kind;
            set
            {
                if (_kind == value) return;
                _kind = value;
                SyncLegacyFlagsFromKind();
                OnPropertyChanged();
                RaiseKindDependentChanged();
            }
        }

        private bool _isImage;
        public bool IsImage
        {
            get => _isImage || _kind == ChatMessageKind.Image;
            set
            {
                if (_isImage == value && (!value || _kind == ChatMessageKind.Image)) return;
                _isImage = value;
                if (value)
                {
                    _kind = ChatMessageKind.Image;
                }
                else if (_kind == ChatMessageKind.Image)
                {
                    _kind = ChatMessageKind.Text;
                }

                OnPropertyChanged();
                Raise(
                    nameof(Kind),
                    nameof(ShowTextContent),
                    nameof(NeedsImageDownload),
                    nameof(CanDownloadImage));
            }
        }


        private bool _isAudio;
        public bool IsAudio
        {
            get => _isAudio || _kind == ChatMessageKind.Audio || _kind == ChatMessageKind.Voice;
            set
            {
                if (_isAudio == value) return;
                _isAudio = value;
                if (value)
                {
                    if (_kind != ChatMessageKind.Voice)
                    {
                        _kind = ChatMessageKind.Audio;
                    }
                }
                else if (_kind == ChatMessageKind.Audio || _kind == ChatMessageKind.Voice)
                {
                    _kind = ChatMessageKind.Text;
                    _isVoiceMessage = false;
                }

                OnPropertyChanged();
                Raise(
                    nameof(Kind),
                    nameof(ShowTextContent),
                    nameof(AudioButtonText));
            }
        }

        private bool _isVoiceMessage;
        public bool IsVoiceMessage
        {
            get => _isVoiceMessage || _kind == ChatMessageKind.Voice;
            set
            {
                if (_isVoiceMessage == value && (!value || _kind == ChatMessageKind.Voice)) return;
                _isVoiceMessage = value;
                if (value)
                {
                    _isAudio = true;
                    _kind = ChatMessageKind.Voice;
                }
                else if (_kind == ChatMessageKind.Voice)
                {
                    _kind = _isAudio ? ChatMessageKind.Audio : ChatMessageKind.Text;
                }

                OnPropertyChanged();
                Raise(
                    nameof(Kind),
                    nameof(IsAudio),
                    nameof(AudioButtonText));
            }
        }

        /// <summary>
        /// Fills <see cref="Kind"/> from legacy boolean flags / document fields after JSON load
        /// (rows persisted before Kind existed, or outgoing rows that kept Text while the
        /// document URI / file name were already set).
        /// </summary>
        public void EnsureKindFromLegacyFlags()
        {
            if (_kind != ChatMessageKind.Text)
            {
                return;
            }

            if (IsDocument)
            {
                // IsDocument can be true from URI / key / preview tag while Kind is still Text.
                Kind = ChatMessageKind.Document;
                return;
            }

            ChatMessageKind inferred = ChatPreviewNormalizer.ResolveKind(
                _isImage,
                false,
                false,
                _isAudio,
                _isVoiceMessage);

            if (inferred == ChatMessageKind.Text)
            {
                return;
            }

            Kind = inferred;
        }

        /// <summary>
        /// Local URI or protocol media key — enough to treat the row as a document even when
        /// <see cref="Kind"/> was left as Text. File name alone is not included (preview fallback).
        /// </summary>
        [JsonIgnore]
        public bool HasDocumentPayload =>
            !string.IsNullOrWhiteSpace(_documentUri) ||
            !string.IsNullOrWhiteSpace(DocumentMediaKeyBase64);

        private static bool HasDocumentPreviewTag(string content)
        {
            return !string.IsNullOrWhiteSpace(content) &&
                   content.IndexOf("[Document]", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void SyncLegacyFlagsFromKind()
        {
            _isImage = _kind == ChatMessageKind.Image;
            _isVoiceMessage = _kind == ChatMessageKind.Voice;
            _isAudio = _kind == ChatMessageKind.Audio || _kind == ChatMessageKind.Voice;
        }

        private string _audioUri;
        public string AudioUri
        {
            get => _audioUri;
            set
            {
                if (string.Equals(_audioUri, value, StringComparison.Ordinal)) return;
                _audioUri = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasLocalAudio));
                NotifyAudioDownloadStateChanged();
            }
        }

        public string AudioUrl { get; set; }
        public string AudioDirectPath { get; set; }
        public string AudioMediaKeyBase64 { get; set; }
        public string AudioFileEncSha256Base64 { get; set; }
        public string AudioMimeType { get; set; }

        private uint _audioDurationSeconds;
        public uint AudioDurationSeconds
        {
            get => _audioDurationSeconds;
            set
            {
                if (_audioDurationSeconds == value) return;
                _audioDurationSeconds = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(AudioButtonText));
            }
        }

        [JsonIgnore]
        public bool HasLocalAudio => !string.IsNullOrWhiteSpace(AudioUri);

        /// <summary>Voice/audio bubble without a local file yet — show download control.</summary>
        [JsonIgnore]
        public bool NeedsAudioDownload => IsAudio && !HasLocalAudio;

        /// <summary>True when persisted media keys allow an on-demand download.</summary>
        [JsonIgnore]
        public bool CanDownloadAudio =>
            NeedsAudioDownload &&
            !string.IsNullOrWhiteSpace(AudioMediaKeyBase64) &&
            (!string.IsNullOrWhiteSpace(AudioUrl) || !string.IsNullOrWhiteSpace(AudioDirectPath));

        /// <summary>Raises audio download bindable props after keys / local URI change.</summary>
        public void NotifyAudioDownloadStateChanged()
        {
            Raise(
                nameof(NeedsAudioDownload),
                nameof(CanDownloadAudio),
                nameof(HasLocalAudio));
        }

        /// <summary>
        /// Body text is hidden for audio, images, video, stickers, and documents.
        /// </summary>
        [JsonIgnore]
        public bool ShowTextContent =>
            !IsRevoked && !IsAudio && !IsImage && !IsVideo && !IsGif && !IsSticker && !IsDocument &&
            !IsContact && !IsLocation && !IsGroupJoin;

        /// <summary>Protocol video message (local file may still be pending download).</summary>
        [JsonIgnore]
        public bool IsVideo => _kind == ChatMessageKind.Video;

        /// <summary>WhatsApp GIF (<c>GifPlayback</c>) — same download path as video, animation UI.</summary>
        [JsonIgnore]
        public bool IsGif => _kind == ChatMessageKind.Gif;

        /// <summary>
        /// Video or GIF: both use the video media envelope (<see cref="VideoUri"/>, keys, MMG).
        /// </summary>
        [JsonIgnore]
        public bool IsVideoMedia => IsVideo || IsGif;

        private bool _isAnimated;
        /// <summary>
        /// Persisted GIF flag (history). Prefer <see cref="IsGif"/> / <see cref="Kind"/>;
        /// kept so Video+IsAnimated rows upgrade to <see cref="ChatMessageKind.Gif"/>.
        /// </summary>
        public bool IsAnimated
        {
            get => _isAnimated || _kind == ChatMessageKind.Gif;
            set
            {
                if (_isAnimated == value && (!value || _kind == ChatMessageKind.Gif))
                {
                    return;
                }

                _isAnimated = value;
                if (value && _kind != ChatMessageKind.Gif)
                {
                    _kind = ChatMessageKind.Gif;
                    OnPropertyChanged(nameof(Kind));
                    RaiseKindDependentChanged();
                }
                else if (!value && _kind == ChatMessageKind.Gif)
                {
                    _kind = ChatMessageKind.Video;
                    OnPropertyChanged(nameof(Kind));
                    RaiseKindDependentChanged();
                }

                OnPropertyChanged();
                NotifyVideoDownloadStateChanged();
            }
        }

        [JsonIgnore]
        public bool IsSticker => _kind == ChatMessageKind.Sticker;

        /// <summary>
        /// Protocol document / file message. Also true when a local URI, media key, or
        /// <c>[Document]</c> preview tag is present but <see cref="Kind"/> was left as Text —
        /// otherwise the bubble never loads document chrome. File name alone is not enough
        /// (preview-fallback rows set a name while intentionally staying Text).
        /// Never true once revoked: soft delete keeps the <c>[Document]</c> Content for "view original".
        /// </summary>
        [JsonIgnore]
        public bool IsDocument =>
            !_isRevoked &&
            (_kind == ChatMessageKind.Document ||
             HasDocumentPayload ||
             HasDocumentPreviewTag(Content));

        /// <summary>Shared contact card (<c>ContactMessage</c>).</summary>
        [JsonIgnore]
        public bool IsContact => _kind == ChatMessageKind.Contact;

        /// <summary>Shared map pin (<c>LocationMessage</c> / live location).</summary>
        [JsonIgnore]
        public bool IsLocation => _kind == ChatMessageKind.Location;

        /// <summary>Group join system line (<c>w:gp2</c> add).</summary>
        [JsonIgnore]
        public bool IsGroupJoin => _kind == ChatMessageKind.GroupJoin;

        /// <summary>Call chrome bubble (missed / completed / answered elsewhere).</summary>
        public bool IsCallEvent => _kind == ChatMessageKind.CallEvent;

        private bool _isCallVideo;

        /// <summary>
        /// True when the call event was a video offer (Baileys <c>video</c> child).
        /// Same <see cref="ChatMessageKind.CallEvent"/>; titles/glyph branch on this flag.
        /// </summary>
        public bool IsCallVideo
        {
            get => _isCallVideo;
            set
            {
                if (_isCallVideo == value)
                {
                    return;
                }

                _isCallVideo = value;
                OnPropertyChanged();
            }
        }

        private CallEventChromeKind _callChromeKind;

        /// <summary>Host chrome kind for call event bubbles and list preview coloring.</summary>
        public CallEventChromeKind CallChromeKind
        {
            get => _callChromeKind;
            set
            {
                if (_callChromeKind == value)
                {
                    return;
                }

                _callChromeKind = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsMissedCall));
            }
        }

        [JsonIgnore]
        public bool IsMissedCall =>
            _kind == ChatMessageKind.CallEvent && _callChromeKind == CallEventChromeKind.Missed;

        private int _callDurationSeconds;

        /// <summary>Call length in seconds when known; 0 otherwise.</summary>
        public int CallDurationSeconds
        {
            get => _callDurationSeconds;
            set
            {
                if (_callDurationSeconds == value)
                {
                    return;
                }

                _callDurationSeconds = value;
                OnPropertyChanged();
            }
        }

        private string _callTitle;

        /// <summary>Localized bubble title (e.g. Ligação de Voz).</summary>
        public string CallTitle
        {
            get => _callTitle;
            set
            {
                if (string.Equals(_callTitle, value, StringComparison.Ordinal))
                {
                    return;
                }

                _callTitle = value;
                OnPropertyChanged();
            }
        }

        private string _callSubtitle;

        /// <summary>Localized bubble subtitle (duration / missed CTA / answered elsewhere).</summary>
        public string CallSubtitle
        {
            get => _callSubtitle;
            set
            {
                if (string.Equals(_callSubtitle, value, StringComparison.Ordinal))
                {
                    return;
                }

                _callSubtitle = value;
                OnPropertyChanged();
            }
        }

        private string _callGlyph;

        /// <summary>Segoe glyph for the bubble icon (outgoing / incoming / missed).</summary>
        public string CallGlyph
        {
            get => _callGlyph;
            set
            {
                if (string.Equals(_callGlyph, value, StringComparison.Ordinal))
                {
                    return;
                }

                _callGlyph = value;
                OnPropertyChanged();
            }
        }

        private string _groupJoinJid;
        /// <summary>JID of the member who joined (protocol participant jid).</summary>
        public string GroupJoinJid
        {
            get => _groupJoinJid;
            set
            {
                if (string.Equals(_groupJoinJid, value, StringComparison.Ordinal)) return;
                _groupJoinJid = value;
                OnPropertyChanged();
            }
        }

        private string _groupJoinPhone;
        /// <summary>Phone digits when the wire sent <c>phone_number</c> (LID rows).</summary>
        public string GroupJoinPhone
        {
            get => _groupJoinPhone;
            set
            {
                if (string.Equals(_groupJoinPhone, value, StringComparison.Ordinal)) return;
                _groupJoinPhone = value;
                OnPropertyChanged();
            }
        }

        private string _contactCardDisplayName;
        /// <summary>Display name on the shared contact card (protocol / vCard FN).</summary>
        public string ContactCardDisplayName
        {
            get => _contactCardDisplayName;
            set
            {
                if (string.Equals(_contactCardDisplayName, value, StringComparison.Ordinal)) return;
                _contactCardDisplayName = value;
                OnPropertyChanged();
            }
        }

        private string _contactCardJid;
        /// <summary>PN JID of the shared contact when waid/phone is known.</summary>
        public string ContactCardJid
        {
            get => _contactCardJid;
            set
            {
                if (string.Equals(_contactCardJid, value, StringComparison.Ordinal)) return;
                _contactCardJid = value;
                OnPropertyChanged();
            }
        }

        private string _contactCardPhone;
        /// <summary>Phone digits from the vCard TEL (may match <see cref="ContactCardJid"/> user part).</summary>
        public string ContactCardPhone
        {
            get => _contactCardPhone;
            set
            {
                if (string.Equals(_contactCardPhone, value, StringComparison.Ordinal)) return;
                _contactCardPhone = value;
                OnPropertyChanged();
            }
        }

        private string _contactCardPhotoUri;
        /// <summary>
        /// Local avatar for the shared card: vCard PHOTO when persisted, else Person/chat cache.
        /// Distinct from group-author <see cref="ContactUri"/>.
        /// </summary>
        public string ContactCardPhotoUri
        {
            get => _contactCardPhotoUri;
            set
            {
                if (string.Equals(_contactCardPhotoUri, value, StringComparison.Ordinal)) return;
                _contactCardPhotoUri = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasContactCardPhoto));
            }
        }

        [JsonIgnore]
        public bool HasContactCardPhoto => !string.IsNullOrWhiteSpace(ContactCardPhotoUri);

        private double _locationLatitude;
        /// <summary>Map pin latitude (degrees). 0 with <see cref="HasLocationCoordinates"/> false means unknown.</summary>
        public double LocationLatitude
        {
            get => _locationLatitude;
            set
            {
                if (_locationLatitude.Equals(value)) return;
                _locationLatitude = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasLocationCoordinates));
            }
        }

        private double _locationLongitude;
        /// <summary>Map pin longitude (degrees).</summary>
        public double LocationLongitude
        {
            get => _locationLongitude;
            set
            {
                if (_locationLongitude.Equals(value)) return;
                _locationLongitude = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasLocationCoordinates));
            }
        }

        private bool _hasLocationCoordinates;
        /// <summary>True when lat/lng were set from the wire or a geo MediaUrl.</summary>
        public bool HasLocationCoordinates
        {
            get => _hasLocationCoordinates;
            set
            {
                if (_hasLocationCoordinates == value) return;
                _hasLocationCoordinates = value;
                OnPropertyChanged();
            }
        }

        private string _locationAddress;
        /// <summary>Optional street / place address under the map card title.</summary>
        public string LocationAddress
        {
            get => _locationAddress;
            set
            {
                if (string.Equals(_locationAddress, value, StringComparison.Ordinal)) return;
                _locationAddress = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasLocationAddress));
            }
        }

        [JsonIgnore]
        public bool HasLocationAddress => !string.IsNullOrWhiteSpace(LocationAddress);

        private bool _isStickerFailed;
        /// <summary>Sticker media could not be loaded — bubble shows "!Sticker Error".</summary>
        [JsonIgnore]
        public bool IsStickerFailed
        {
            get => _isStickerFailed;
            set
            {
                if (_isStickerFailed == value) return;
                _isStickerFailed = value;
                OnPropertyChanged();
                Raise(nameof(ShowStickerError), nameof(ShowStickerLoading));
            }
        }

        [JsonIgnore]
        public bool ShowStickerError => IsSticker && IsStickerFailed && !HasImage;

        /// <summary>Sticker row waiting for media (avoids an empty bubble).</summary>
        [JsonIgnore]
        public bool ShowStickerLoading => IsSticker && !HasImage && !IsStickerFailed;

        /// <summary>Image protocol message without a local file yet — show download placeholder.</summary>
        [JsonIgnore]
        public bool NeedsImageDownload => IsImage && !HasImage;

        /// <summary>True when persisted media keys allow an on-demand download.</summary>
        [JsonIgnore]
        public bool CanDownloadImage =>
            NeedsImageDownload && !string.IsNullOrWhiteSpace(ImageMediaKeyBase64);

        /// <summary>Raises download-related bindable props after media keys are assigned.</summary>
        public void NotifyImageDownloadStateChanged()
        {
            Raise(
                nameof(NeedsImageDownload),
                nameof(CanDownloadImage),
                nameof(ShowTextContent),
                nameof(ShowStickerError),
                nameof(ShowStickerLoading));
        }

        [JsonIgnore]
        public string AudioButtonText
        {
            get
            {
                // UI binds ChatMessageViewModel.AudioButtonText (localized).
                // Model fallback stays English for non-UI / legacy callers.
                string kind = IsVoiceMessage ? "Voice message" : "Audio";
                if (AudioDurationSeconds == 0) return kind;
                return string.Format("{0}  {1}:{2:00}", kind, AudioDurationSeconds / 60, AudioDurationSeconds % 60);
            }
        }

        private string _imageUri;
        public string ImageUri
        {
            get => _imageUri;
            set
            {
                if (string.Equals(_imageUri, value, StringComparison.Ordinal)) return;
                _imageUri = value;
                OnPropertyChanged();
                Raise(
                    nameof(HasImage),
                    nameof(ShowTextContent),
                    nameof(ShowStickerError),
                    nameof(ShowStickerLoading),
                    nameof(NeedsImageDownload),
                    nameof(CanDownloadImage));
            }
        }

        /// <summary>CDN / MMG URL from protocol (persisted for on-demand download).</summary>
        public string ImageUrl { get; set; }
        public string ImageDirectPath { get; set; }
        public string ImageMediaKeyBase64 { get; set; }
        public string ImageFileEncSha256Base64 { get; set; }
        public string ImageMimeType { get; set; }

        private string _thumbnailUri;
        /// <summary>Low-quality jpegThumbnail from the protocol, cached as a local file.</summary>
        public string ThumbnailUri
        {
            get => _thumbnailUri;
            set
            {
                if (_thumbnailUri == value) return;
                _thumbnailUri = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasMediaThumbnail));
            }
        }

        [JsonIgnore]
        public bool HasMediaThumbnail => !string.IsNullOrWhiteSpace(ThumbnailUri);

        private string _videoUri;
        /// <summary>Local cached video file (ms-appdata) after on-demand download.</summary>
        public string VideoUri
        {
            get => _videoUri;
            set
            {
                _videoUri = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasLocalVideo));
                NotifyVideoDownloadStateChanged();
            }
        }

        private string _videoPosterUri;
        /// <summary>Local JPEG poster generated from the first frame after download.</summary>
        public string VideoPosterUri
        {
            get => _videoPosterUri;
            set
            {
                if (_videoPosterUri == value) return;
                _videoPosterUri = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasVideoPoster));
            }
        }

        public string VideoUrl { get; set; }
        public string VideoDirectPath { get; set; }
        public string VideoMediaKeyBase64 { get; set; }
        public string VideoFileEncSha256Base64 { get; set; }
        public string VideoMimeType { get; set; }

        private uint _videoDurationSeconds;
        public uint VideoDurationSeconds
        {
            get => _videoDurationSeconds;
            set
            {
                if (_videoDurationSeconds == value) return;
                _videoDurationSeconds = value;
                OnPropertyChanged();
            }
        }

        [JsonIgnore]
        public bool HasLocalVideo => !string.IsNullOrWhiteSpace(VideoUri);

        [JsonIgnore]
        public bool HasVideoPoster => !string.IsNullOrWhiteSpace(VideoPosterUri);

        /// <summary>Video/GIF protocol message without a local file yet — show download placeholder.</summary>
        [JsonIgnore]
        public bool NeedsVideoDownload => IsVideoMedia && !HasLocalVideo;

        /// <summary>True when persisted media keys allow an on-demand video download.</summary>
        [JsonIgnore]
        public bool CanDownloadVideo =>
            NeedsVideoDownload &&
            !string.IsNullOrWhiteSpace(VideoMediaKeyBase64) &&
            (!string.IsNullOrWhiteSpace(VideoUrl) || !string.IsNullOrWhiteSpace(VideoDirectPath));

        /// <summary>Raises video download-related bindable props after keys / local URI change.</summary>
        public void NotifyVideoDownloadStateChanged()
        {
            Raise(
                nameof(NeedsVideoDownload),
                nameof(CanDownloadVideo),
                nameof(HasLocalVideo),
                nameof(ShowTextContent),
                nameof(IsVideo),
                nameof(IsGif),
                nameof(IsAnimated));
        }

        private string _documentFileName;
        /// <summary>Original file name from the protocol DocumentMessage.</summary>
        public string DocumentFileName
        {
            get => _documentFileName;
            set
            {
                if (string.Equals(_documentFileName, value, StringComparison.Ordinal)) return;
                _documentFileName = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DocumentDisplayName));
            }
        }

        /// <summary>UI label: file name (protocol or content), or a generic "Document" fallback.</summary>
        [JsonIgnore]
        public string DocumentDisplayName
        {
            get
            {
                string resolved = ChatPreviewNormalizer.ResolveDocumentDisplayName(DocumentFileName, Content);
                return !string.IsNullOrWhiteSpace(resolved) ? resolved : "Document";
            }
        }

        private string _documentUri;
        /// <summary>Local cached document file (ms-appdata) after on-demand download.</summary>
        public string DocumentUri
        {
            get => _documentUri;
            set
            {
                if (string.Equals(_documentUri, value, StringComparison.Ordinal)) return;
                _documentUri = value;
                OnPropertyChanged();
                Raise(nameof(HasDocumentPayload), nameof(IsDocument), nameof(ShowTextContent));
                OnPropertyChanged(nameof(HasLocalDocument));
                NotifyDocumentDownloadStateChanged();
            }
        }

        public string DocumentUrl { get; set; }
        public string DocumentDirectPath { get; set; }
        public string DocumentMediaKeyBase64 { get; set; }
        public string DocumentFileEncSha256Base64 { get; set; }
        public string DocumentMimeType { get; set; }

        private long _documentFileLengthBytes;
        /// <summary>Original file size in bytes from protocol (or filled after local download).</summary>
        public long DocumentFileLengthBytes
        {
            get => _documentFileLengthBytes;
            set
            {
                if (_documentFileLengthBytes == value) return;
                _documentFileLengthBytes = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasDocumentFileSize));
                if (value > 0)
                {
                    MediaFileLengthBytes = value;
                }
            }
        }

        private long _mediaFileLengthBytes;
        /// <summary>
        /// Protocol <c>fileLength</c> in bytes, available before the file is downloaded.
        /// Zero when the message did not carry a size.
        /// </summary>
        public long MediaFileLengthBytes
        {
            get => _mediaFileLengthBytes;
            set
            {
                if (_mediaFileLengthBytes == value) return;
                _mediaFileLengthBytes = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasMediaFileSize));
            }
        }

        [JsonIgnore]
        public bool HasMediaFileSize => _mediaFileLengthBytes > 0;

        [JsonIgnore]
        public bool HasDocumentFileSize => DocumentFileLengthBytes > 0;

        [JsonIgnore]
        public bool HasLocalDocument => !string.IsNullOrWhiteSpace(DocumentUri);

        /// <summary>Document protocol message without a local file yet.</summary>
        [JsonIgnore]
        public bool NeedsDocumentDownload => IsDocument && !HasLocalDocument;

        /// <summary>True when persisted media keys allow an on-demand document download.</summary>
        [JsonIgnore]
        public bool CanDownloadDocument =>
            NeedsDocumentDownload &&
            !string.IsNullOrWhiteSpace(DocumentMediaKeyBase64) &&
            (!string.IsNullOrWhiteSpace(DocumentUrl) || !string.IsNullOrWhiteSpace(DocumentDirectPath));

        public void NotifyDocumentDownloadStateChanged()
        {
            Raise(
                nameof(NeedsDocumentDownload),
                nameof(CanDownloadDocument),
                nameof(HasLocalDocument),
                nameof(HasDocumentFileSize),
                nameof(ShowTextContent),
                nameof(IsDocument),
                nameof(DocumentDisplayName));
        }

        private string _caption;
        public string Caption
        {
            get => _caption;
            set
            {
                if (_caption == value) return;
                _caption = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasCaption));
            }
        }

        private string _remoteJid;
        public string RemoteJid
        {
            get => _remoteJid;
            set
            {
                if (string.Equals(_remoteJid, value, StringComparison.Ordinal)) return;
                _remoteJid = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusGlyph));
                OnPropertyChanged(nameof(IsReadStatus));
                OnPropertyChanged(nameof(ShowViewCount));
            }
        }

        private int _viewCount;
        /// <summary>
        /// Channel update views from Baileys <c>newsletter.view</c> / fetched <c>views_count</c>.
        /// 0 means unknown or not yet received.
        /// </summary>
        public int ViewCount
        {
            get => _viewCount;
            set
            {
                if (_viewCount == value) return;
                _viewCount = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowViewCount));
                OnPropertyChanged(nameof(ViewCountText));
            }
        }

        [JsonIgnore]
        public bool ShowViewCount =>
            JidHelper.IsNewsletterJid(RemoteJid) && _viewCount > 0;

        [JsonIgnore]
        public string ViewCountText => _viewCount > 0 ? _viewCount.ToString() : string.Empty;

        private string _participantJid;
        public string ParticipantJid
        {
            get => _participantJid;
            set
            {
                if (string.Equals(_participantJid, value, StringComparison.Ordinal)) return;
                _participantJid = value;
                OnPropertyChanged();
            }
        }

        private bool _isRevoked;
        public bool IsRevoked
        {
            get => _isRevoked;
            set
            {
                if (_isRevoked == value) return;
                _isRevoked = value;
                Raise(nameof(IsRevoked), nameof(ShowTextContent));
                NotifyDocumentDownloadStateChanged();
            }
        }

        private bool _isEdited;
        /// <summary>The sender edited the text (or caption) after sending.</summary>
        public bool IsEdited
        {
            get => _isEdited;
            set
            {
                if (_isEdited == value) return;
                _isEdited = value;
                OnPropertyChanged();
            }
        }

        private bool _isForwarded;
        /// <summary>ContextInfo.isForwarded — orthogonal to media <see cref="Kind"/>.</summary>
        public bool IsForwarded
        {
            get => _isForwarded;
            set
            {
                if (_isForwarded == value) return;
                _isForwarded = value;
                OnPropertyChanged();
            }
        }

        private bool _isPinned;
        public bool IsPinned
        {
            get => _isPinned;
            set
            {
                if (_isPinned == value) return;
                _isPinned = value;
                OnPropertyChanged();
            }
        }

        private bool _isStarred;
        /// <summary>Starred / favourite message (app-state starAction).</summary>
        public bool IsStarred
        {
            get => _isStarred;
            set
            {
                if (_isStarred == value) return;
                _isStarred = value;
                OnPropertyChanged();
            }
        }

        private DateTime? _pinnedAtUtc;
        public DateTime? PinnedAtUtc
        {
            get => _pinnedAtUtc;
            set
            {
                if (_pinnedAtUtc == value) return;
                _pinnedAtUtc = value;
                OnPropertyChanged();
            }
        }

        private DateTime? _pinExpiresAtUtc;
        public DateTime? PinExpiresAtUtc
        {
            get => _pinExpiresAtUtc;
            set
            {
                if (_pinExpiresAtUtc == value) return;
                _pinExpiresAtUtc = value;
                OnPropertyChanged();
            }
        }

        private List<MessageReaction> _reactions;
        private string _reactionsDisplayText;
        private bool _reactionDetailsLoaded;

        /// <summary>
        /// Reactors on this message (not timeline rows). SQLite <c>history_message_reaction</c>,
        /// filled on timeline open.
        /// </summary>
        public List<MessageReaction> Reactions
        {
            get { return _reactions ?? (_reactions = new List<MessageReaction>()); }
            set
            {
                _reactions = value ?? new List<MessageReaction>();
                RebuildReactionSummaryFromList();
                NotifyReactionsChanged();
            }
        }

        /// <summary>
        /// True when the list came from the store, so a live upsert may replace those rows. A live
        /// envelope alone does not set it: that list is only what this session happened to see.
        /// </summary>
        [JsonIgnore]
        public bool AreReactionDetailsLoaded => _reactionDetailsLoaded;

        [JsonIgnore]
        public int TotalReactions
        {
            get { return _reactions == null ? 0 : _reactions.Count; }
        }

        [JsonIgnore]
        public bool HasReactions
        {
            get { return TotalReactions > 0; }
        }

        /// <summary>Side-by-side emoji line (cached; rebuilt when the list changes).</summary>
        [JsonIgnore]
        public string ReactionsDisplayText
        {
            get { return _reactionsDisplayText ?? string.Empty; }
        }

        /// <summary>Store-backed rows (SQLite attach / dialog reload): the full reactor set.</summary>
        public void ApplyReactionDetails(IList<MessageReaction> reactions)
        {
            _reactions = reactions == null
                ? new List<MessageReaction>()
                : new List<MessageReaction>(reactions);
            _reactionDetailsLoaded = true;
            RebuildReactionSummaryFromList();
            NotifyReactionsChanged();
        }

        /// <summary>Call after in-place mutate of <see cref="Reactions"/> (upsert/remove).</summary>
        public void NotifyReactionsChanged()
        {
            RebuildReactionSummaryFromList();
            Raise(
                nameof(Reactions),
                nameof(TotalReactions),
                nameof(HasReactions),
                nameof(ReactionsDisplayText),
                nameof(AreReactionDetailsLoaded));
        }

        private void RebuildReactionSummaryFromList()
        {
            _reactionsDisplayText = _reactions == null || _reactions.Count == 0
                ? string.Empty
                : ReactionsBuilder.BuildEmojiLine(_reactions);
        }

        private bool _isRunStart = true;
        public bool IsRunStart
        {
            get => _isRunStart;
            set
            {
                if (_isRunStart == value) return;
                _isRunStart = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowTail));
            }
        }

        private bool _isRunEnd;
        public bool IsRunEnd
        {
            get => _isRunEnd;
            set
            {
                if (_isRunEnd == value) return;
                _isRunEnd = value;
                OnPropertyChanged();
            }
        }

        public bool HasImage => !string.IsNullOrWhiteSpace(ImageUri);
        public bool HasCaption => !string.IsNullOrWhiteSpace(Caption);
        /// <summary>WhatsApp chrome tip (first of run). Unison uses <see cref="IsRunEnd"/>.</summary>
        public bool ShowTail => IsRunStart;

        private bool _isFirstOfDay;
        /// <summary>First visible bubble on this local calendar day — date chip above the row.</summary>
        [JsonIgnore]
        public bool IsFirstOfDay
        {
            get => _isFirstOfDay;
            set
            {
                if (_isFirstOfDay == value) return;
                _isFirstOfDay = value;
                OnPropertyChanged();
            }
        }

        private string _dateSeparatorText;
        /// <summary>Hoje / Ontem / short date for the chip. Layout-only; not persisted.</summary>
        [JsonIgnore]
        public string DateSeparatorText
        {
            get => _dateSeparatorText;
            set
            {
                if (_dateSeparatorText == value) return;
                _dateSeparatorText = value;
                OnPropertyChanged();
            }
        }

        private bool? _isRead;
        /// <summary>
        /// Local open-chat read flag for inbound bubbles. Null = legacy / ignore (no marker).
        /// False until the chat is opened; then flipped to true. Outgoing stays null/true.
        /// </summary>
        public bool? IsRead
        {
            get => _isRead;
            set
            {
                if (_isRead == value) return;
                _isRead = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowUnreadMarker));
            }
        }

        /// <summary>True when this inbound bubble is known unread (<see cref="IsRead"/> == false).</summary>
        [JsonIgnore]
        public bool ShowUnreadMarker => IsRead == false && !IsFromMe;

        private bool _isUnreadDivider;
        /// <summary>First unread inbound in the open window — “N unread …” chip above the row.</summary>
        [JsonIgnore]
        public bool IsUnreadDivider
        {
            get => _isUnreadDivider;
            set
            {
                if (_isUnreadDivider == value) return;
                _isUnreadDivider = value;
                OnPropertyChanged();
            }
        }

        private string _unreadDividerText;
        /// <summary>Layout-only unread chip label (not persisted).</summary>
        [JsonIgnore]
        public string UnreadDividerText
        {
            get => _unreadDividerText;
            set
            {
                if (_unreadDividerText == value) return;
                _unreadDividerText = value;
                OnPropertyChanged();
            }
        }

        private string _quotedText;
        public string QuotedText
        {
            get => _quotedText;
            set
            {
                if (_quotedText == value) return;
                _quotedText = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasQuote));
            }
        }

        private ChatPreviewKind _quotedKind;
        /// <summary>Quoted media type for the reply strip (icon + label); Text = body-only quote.</summary>
        public ChatPreviewKind QuotedKind
        {
            get => _quotedKind;
            set
            {
                if (_quotedKind == value) return;
                _quotedKind = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasQuote));
            }
        }

        private string _quotedSenderName;
        public string QuotedSenderName
        {
            get => _quotedSenderName;
            set
            {
                if (_quotedSenderName == value) return;
                _quotedSenderName = value;
                OnPropertyChanged();
            }
        }

        private string _quotedParticipantJid;
        /// <summary>ContextInfo.Participant of the quoted message (group author).</summary>
        public string QuotedParticipantJid
        {
            get => _quotedParticipantJid;
            set
            {
                if (string.Equals(_quotedParticipantJid, value, StringComparison.Ordinal)) return;
                _quotedParticipantJid = value;
                OnPropertyChanged();
            }
        }

        private string _quotedMessageId;
        /// <summary>Id of the quoted message (<c>ContextInfo.StanzaId</c>) when available.</summary>
        public string QuotedMessageId
        {
            get => _quotedMessageId;
            set
            {
                if (string.Equals(_quotedMessageId, value, StringComparison.Ordinal)) return;
                _quotedMessageId = value;
                OnPropertyChanged();
            }
        }

        [JsonIgnore]
        public bool HasQuote =>
            _quotedKind != ChatPreviewKind.Text || !string.IsNullOrWhiteSpace(_quotedText);

        private List<string> _mentionedJids;
        /// <summary>JIDs from ContextInfo.MentionedJid (for @number → display name).</summary>
        public List<string> MentionedJids
        {
            get => _mentionedJids ?? (_mentionedJids = new List<string>());
            set
            {
                _mentionedJids = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasMentions));
            }
        }

        /// <summary>True when <see cref="MentionedJids"/> has at least one entry (no empty-list alloc).</summary>
        [JsonIgnore]
        public bool HasMentions => (_mentionedJids != null && _mentionedJids.Count > 0) || _mentionAll;

        private bool _mentionAll;

        /// <summary>
        /// The message mentions every current group member
        /// (<c>ContextInfo.nonJidMentions</c>). The body keeps the localized word.
        /// </summary>
        public bool MentionAll
        {
            get => _mentionAll;
            set
            {
                if (_mentionAll == value)
                {
                    return;
                }

                _mentionAll = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasMentions));
            }
        }

        private bool _showGroupSenderName;
        /// <summary>
        /// Group received bubbles: show the participant name only on the first bubble of a run.
        /// Set by the chat detail view when recomputing runs (not inferred from RemoteJid alone).
        /// </summary>
        [JsonIgnore]
        public bool ShowGroupSenderName
        {
            get => _showGroupSenderName;
            set
            {
                if (_showGroupSenderName == value) return;
                _showGroupSenderName = value;
                OnPropertyChanged();
            }
        }

        private bool _showQuotedAuthorLink;
        /// <summary>
        /// Group quote header: author name opens member info (JID or roster name match).
        /// </summary>
        [JsonIgnore]
        public bool ShowQuotedAuthorLink
        {
            get => _showQuotedAuthorLink;
            set
            {
                if (_showQuotedAuthorLink == value) return;
                _showQuotedAuthorLink = value;
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// Ephemeral bubble synthesized from chat-list preview when history is missing.
        /// Never persist; remove when real messages arrive.
        /// </summary>
        [JsonIgnore]
        public bool IsPreviewFallback { get; set; }

        private string _contactUri;
        /// <summary>
        /// Group author avatar URI (resolved from the participant's ChatItem.AvatarUrl).
        /// </summary>
        [JsonIgnore]
        public string ContactUri
        {
            get => _contactUri;
            set
            {
                if (string.Equals(_contactUri, value, StringComparison.Ordinal)) return;
                _contactUri = value;
                OnPropertyChanged();
            }
        }

        private bool _showContact;
        /// <summary>
        /// When true, show the author avatar beside the bubble (first message of a participant run).
        /// </summary>
        [JsonIgnore]
        public bool ShowContact
        {
            get => _showContact;
            set
            {
                if (_showContact == value) return;
                _showContact = value;
                OnPropertyChanged();
            }
        }

        private bool _showContactSlot;
        /// <summary>
        /// Reserve left gutter for group-author avatars so consecutive bubbles stay aligned.
        /// </summary>
        [JsonIgnore]
        public bool ShowContactSlot
        {
            get => _showContactSlot;
            set
            {
                if (_showContactSlot == value) return;
                _showContactSlot = value;
                OnPropertyChanged();
            }
        }

        public string FormattedTime => WhatsAppMapper.FormatLocalTime(Timestamp);

        public string FormattedDate => WhatsAppMapper.FormatLocalDate(Timestamp);

        protected void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private void Raise(params string[] propertyNames)
        {
            if (propertyNames == null)
            {
                return;
            }

            for (int i = 0; i < propertyNames.Length; i++)
            {
                OnPropertyChanged(propertyNames[i]);
            }
        }

        private void RaiseStatusUiChanged()
        {
            Raise(
                nameof(StatusGlyph),
                nameof(StatusCheckmarkUri),
                nameof(HasStatusCheckmark),
                nameof(IsReadStatus),
                nameof(ShowReadStatusCheckmark),
                nameof(ShowUnreadStatusCheckmark),
                nameof(IsSendFailed));
        }

        private void RaiseKindDependentChanged()
        {
            Raise(
                nameof(IsImage),
                nameof(IsVideo),
                nameof(IsGif),
                nameof(IsAnimated),
                nameof(IsAudio),
                nameof(IsVoiceMessage),
                nameof(IsSticker),
                nameof(IsDocument),
                nameof(IsContact),
                nameof(IsLocation),
                nameof(IsGroupJoin),
                nameof(ShowTextContent),
                nameof(ShowStickerError),
                nameof(ShowStickerLoading),
                nameof(NeedsImageDownload),
                nameof(CanDownloadImage),
                nameof(NeedsVideoDownload),
                nameof(CanDownloadVideo),
                nameof(NeedsDocumentDownload),
                nameof(CanDownloadDocument),
                nameof(AudioButtonText));
        }
    }
}
