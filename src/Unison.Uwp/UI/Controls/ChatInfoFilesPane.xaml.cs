using System.Collections;
using Unison.Core.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Unison.Uwp.UI.Controls
{
    public sealed partial class ChatInfoFilesPane : UserControl
    {
        private ChatDetailInfoViewModel _pagingViewModel;
        private ScrollViewer _scrollViewer;
        private bool _isLinksPane;

        public ChatInfoFilesPane()
        {
            InitializeComponent();
        }

        /// <summary>Rows are materialized a page at a time; scrolling to the bottom asks for more.</summary>
        public void AttachPaging(ChatDetailInfoViewModel viewModel, bool isLinksPane = false)
        {
            _pagingViewModel = viewModel;
            _isLinksPane = isLinksPane;
            if (_isLinksPane && FilesEmptyText != null)
            {
                FilesEmptyText.Text = "Links shared in this chat will appear here.";
            }

            EnsureScrollHook();
        }

        public void Bind(IEnumerable items, bool hasItems, bool isLoading)
        {
            if (FilesLoadingRing != null)
            {
                FilesLoadingRing.IsActive = isLoading;
                FilesLoadingRing.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
            }

            if (FilesEmptyHost != null)
            {
                FilesEmptyHost.Visibility = (!isLoading && !hasItems) ? Visibility.Visible : Visibility.Collapsed;
            }

            if (FilesList != null)
            {
                if (isLoading)
                {
                    FilesList.Visibility = Visibility.Collapsed;
                }
                else
                {
                    if (!ReferenceEquals(FilesList.ItemsSource, items))
                    {
                        FilesList.ItemsSource = items;
                    }

                    FilesList.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
                    if (hasItems)
                    {
                        EnsureScrollHook();
                    }
                }
            }
        }

        public FrameworkElement Host => FilesHost;

        private void EnsureScrollHook()
        {
            if (_scrollViewer != null || FilesList == null)
            {
                return;
            }

            _scrollViewer = FindScrollViewer(FilesList);
            if (_scrollViewer != null)
            {
                _scrollViewer.ViewChanged -= FilesScroll_ViewChanged;
                _scrollViewer.ViewChanged += FilesScroll_ViewChanged;
            }
        }

        private void FilesScroll_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            var vm = _pagingViewModel;
            var scroll = _scrollViewer;
            if (vm == null || scroll == null || scroll.ScrollableHeight <= 0)
            {
                return;
            }

            bool canMore = _isLinksPane ? vm.CanLoadMoreLinks : vm.CanLoadMoreFiles;
            if (!canMore)
            {
                return;
            }

            if (scroll.VerticalOffset < scroll.ScrollableHeight - 240)
            {
                return;
            }

            if (_isLinksPane)
            {
                vm.LoadMoreLinks();
            }
            else
            {
                vm.LoadMoreFiles();
            }
        }

        private static ScrollViewer FindScrollViewer(DependencyObject element)
        {
            var scroll = element as ScrollViewer;
            if (scroll != null)
            {
                return scroll;
            }

            int count = VisualTreeHelper.GetChildrenCount(element);
            for (int i = 0; i < count; i++)
            {
                ScrollViewer found = FindScrollViewer(VisualTreeHelper.GetChild(element, i));
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }
    }
}
