using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Unison.Core.Helpers;
using Unison.Core.Models;

namespace Unison.Core.ViewModels
{
    /// <summary>
    /// In-chat search (stored message bodies) and jump-to-day. Hits are kept as message ids,
    /// newest first; moving between hits loads older pages through
    /// <see cref="NavigateToQuotedMessageAsync"/> and asks the view to scroll / flash.
    /// </summary>
    public partial class ChatDetailViewModel
    {
        private static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(300);

        private DebouncedUiRebuild _searchDebounce;
        private bool _isSearchOpen;
        private string _searchQuery = string.Empty;

        /// <summary>Message ids of the current hits, newest first.</summary>
        private IReadOnlyList<string> _searchHitIds = Array.Empty<string>();

        /// <summary>Index into <see cref="_searchHitIds"/>; -1 when nothing is selected.</summary>
        private int _searchHitCursor = -1;

        /// <summary>Bumped on every search / close so a slow result for an old query is dropped.</summary>
        private int _searchGeneration;

        private CancellationTokenSource _searchCts;

        /// <summary>Raised on the UI thread when the view should scroll to and flash a message.</summary>
        public event EventHandler<ChatMessageViewModel> SearchNavigationRequested;

        /// <summary>
        /// Raised with the day markers (newest day first) when the user asks to jump to a day.
        /// The view shows the picker and calls <see cref="GoToMessageAsync"/> with the chosen marker's
        /// <see cref="ChatMessageDayMarker.FirstMessageId"/>.
        /// </summary>
        public event EventHandler<IReadOnlyList<ChatMessageDayMarker>> DayPickerRequested;

        public ICommand OpenSearchCommand { get; private set; }

        public ICommand CloseSearchCommand { get; private set; }

        /// <summary>Next hit in the list, i.e. one older than the current one (wraps).</summary>
        public ICommand SearchNextCommand { get; private set; }

        /// <summary>Previous hit in the list, i.e. one newer than the current one (wraps).</summary>
        public ICommand SearchPrevCommand { get; private set; }

        public ICommand JumpToDayCommand { get; private set; }

        public bool IsSearchOpen
        {
            get => _isSearchOpen;
            private set => Set(ref _isSearchOpen, value);
        }

        public string SearchQuery
        {
            get => _searchQuery;
            set
            {
                string next = value ?? string.Empty;
                if (!Set(ref _searchQuery, next))
                {
                    return;
                }

                if (string.IsNullOrWhiteSpace(next))
                {
                    _searchGeneration++;
                    CancelSearchWork();
                    ClearSearchHits();
                    return;
                }

                _searchDebounce?.Schedule();
            }
        }

        /// <summary>1-based position of the selected hit; 0 when there is none.</summary>
        public int SearchHitIndex => _searchHitCursor + 1;

        public int SearchHitCount => _searchHitIds.Count;

        /// <summary>"3/12", the no-results copy, or empty while there is no query.</summary>
        public string SearchStatusText
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_searchQuery))
                {
                    return string.Empty;
                }

                if (_searchHitIds.Count == 0)
                {
                    return _strings != null
                        ? _strings.Get("ChatDetail_SearchNoResults", "No results")
                        : "No results";
                }

                return SearchHitIndex + "/" + SearchHitCount;
            }
        }

        private void InitializeSearch()
        {
            _searchDebounce = new DebouncedUiRebuild(
                () => _isSearchOpen,
                () => _ = RunSearchAsync(),
                _dispatcher,
                SearchDebounce,
                "ChatDetailSearch");

            OpenSearchCommand = new RelayCommand(OpenSearch, () => ActiveChat != null);
            CloseSearchCommand = new RelayCommand(CloseSearch);
            SearchNextCommand = new RelayCommand(
                () => _ = MoveSearchHitAsync(+1),
                () => _searchHitIds.Count > 0);
            SearchPrevCommand = new RelayCommand(
                () => _ = MoveSearchHitAsync(-1),
                () => _searchHitIds.Count > 0);
            JumpToDayCommand = new RelayCommand(
                () => _ = RunSafeAsync(JumpToDayAsync, "jump-to-day"),
                () => ActiveChat != null && !string.IsNullOrWhiteSpace(ActiveChat.JID));
        }

        private void OpenSearch()
        {
            if (ActiveChat == null)
            {
                return;
            }

            IsSearchOpen = true;
        }

        private void CloseSearch()
        {
            IsSearchOpen = false;
            _searchGeneration++;
            CancelSearchWork();
            _searchDebounce?.Cancel();
            _searchQuery = string.Empty;
            OnPropertyChanged(nameof(SearchQuery));
            ClearSearchHits();
        }

        /// <summary>Drops search state when the conversation changes.</summary>
        private void ResetSearchForChatChange()
        {
            // Jump-to-day can be in flight with search closed; cancel that reader too.
            CancelSearchWork();
            if (!_isSearchOpen && _searchHitIds.Count == 0 && _searchQuery.Length == 0)
            {
                return;
            }

            CloseSearch();
        }

        private async Task RunSearchAsync()
        {
            ChatItem chat = ActiveChat;
            string query = _searchQuery;
            if (chat == null ||
                string.IsNullOrWhiteSpace(chat.JID) ||
                string.IsNullOrWhiteSpace(query))
            {
                return;
            }

            int generation = ++_searchGeneration;
            CancellationToken token = BeginSearchWork();
            string jid = chat.JID;
            IReadOnlyList<ChatMessage> hits;
            try
            {
                hits = await _messageService.SearchMessagesInChatAsync(jid, query, cancellationToken: token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[ChatDetailViewModel] Search failed: " + ex.Message);
                return;
            }

            if (generation != _searchGeneration ||
                !_isSearchOpen ||
                ActiveChat == null ||
                !string.Equals(ActiveChat.JID, jid, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var ids = new List<string>(hits?.Count ?? 0);
            if (hits != null)
            {
                for (int i = 0; i < hits.Count; i++)
                {
                    if (hits[i] != null && !string.IsNullOrWhiteSpace(hits[i].Id))
                    {
                        ids.Add(hits[i].Id);
                    }
                }
            }

            _searchHitIds = ids;
            _searchHitCursor = ids.Count > 0 ? 0 : -1;
            RaiseSearchStateChanged();

            if (_searchHitCursor >= 0)
            {
                await GoToMessageAsync(_searchHitIds[_searchHitCursor]);
            }
        }

        private async Task MoveSearchHitAsync(int step)
        {
            int count = _searchHitIds.Count;
            if (count == 0)
            {
                return;
            }

            int next = _searchHitCursor + step;
            if (next < 0)
            {
                next = count - 1;
            }
            else if (next >= count)
            {
                next = 0;
            }

            _searchHitCursor = next;
            RaiseSearchStateChanged();
            await GoToMessageAsync(_searchHitIds[next]);
        }

        /// <summary>
        /// Brings <paramref name="messageId"/> into the timeline window (loading older pages when
        /// needed) and raises <see cref="SearchNavigationRequested"/>. Does nothing when the message
        /// cannot be reached — for example when it is newer than a window already trimmed at the end.
        /// </summary>
        public async Task GoToMessageAsync(string messageId)
        {
            if (string.IsNullOrWhiteSpace(messageId))
            {
                return;
            }

            try
            {
                ChatMessageViewModel target = await NavigateToQuotedMessageAsync(
                    messageId,
                    cancellationToken: _searchCts?.Token ?? CancellationToken.None);
                if (target != null)
                {
                    SearchNavigationRequested?.Invoke(this, target);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[ChatDetailViewModel] Search navigation failed: " + ex.Message);
            }
        }

        private async Task JumpToDayAsync()
        {
            ChatItem chat = ActiveChat;
            if (chat == null || string.IsNullOrWhiteSpace(chat.JID))
            {
                return;
            }

            string jid = chat.JID;
            IReadOnlyList<ChatMessageDayMarker> days;
            try
            {
                days = await _messageService.ListMessageDaysAsync(
                    jid,
                    cancellationToken: BeginSearchWork());
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (days == null ||
                days.Count == 0 ||
                ActiveChat == null ||
                !string.Equals(ActiveChat.JID, jid, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            DayPickerRequested?.Invoke(this, days);
        }

        private CancellationToken BeginSearchWork()
        {
            CancelSearchWork();
            _searchCts = new CancellationTokenSource();
            return _searchCts.Token;
        }

        private void CancelSearchWork()
        {
            CancellationTokenSource running = _searchCts;
            _searchCts = null;
            if (running == null)
            {
                return;
            }

            try
            {
                running.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            running.Dispose();
        }

        private void ClearSearchHits()
        {
            _searchHitIds = Array.Empty<string>();
            _searchHitCursor = -1;
            RaiseSearchStateChanged();
        }

        private void RaiseSearchStateChanged()
        {
            OnPropertyChanged(nameof(SearchHitIndex));
            OnPropertyChanged(nameof(SearchHitCount));
            OnPropertyChanged(nameof(SearchStatusText));
            (SearchNextCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (SearchPrevCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }
}
