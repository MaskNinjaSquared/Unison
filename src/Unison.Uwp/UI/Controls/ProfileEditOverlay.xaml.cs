using System.Windows.Input;
using Unison.Core.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Unison.Uwp.UI.Controls
{
    /// <summary>
    /// Full-bleed Name/About editor over the own-profile settings surface.
    /// Save is local-only (no websocket) until the profile bridge exposes About/name IQ.
    /// </summary>
    public sealed partial class ProfileEditOverlay : UserControl
    {
        public ProfileEditOverlay()
        {
            InitializeComponent();
            Loaded += ProfileEditOverlay_Loaded;
        }

        public static readonly DependencyProperty IsLegacyChromeProperty =
            DependencyProperty.Register(
                nameof(IsLegacyChrome),
                typeof(bool),
                typeof(ProfileEditOverlay),
                new PropertyMetadata(false, OnIsLegacyChromeChanged));

        /// <summary>True shows Legacy CommandBar; false shows the round FAB.</summary>
        public bool IsLegacyChrome
        {
            get => (bool)GetValue(IsLegacyChromeProperty);
            set => SetValue(IsLegacyChromeProperty, value);
        }

        private static void OnIsLegacyChromeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((ProfileEditOverlay)d).ApplyLegacyTextBoxStyle();
        }

        private void ProfileEditOverlay_Loaded(object sender, RoutedEventArgs e)
        {
            ApplyLegacyTextBoxStyle();
        }

        /// <summary>
        /// Legacy name/about uses the same square white/black box as the other Metro fields.
        /// The search style is not reused — it paints a glyph and a 32px strip.
        /// </summary>
        private void ApplyLegacyTextBoxStyle()
        {
            if (!IsLegacyChrome || ProfileEditTextBox == null)
            {
                return;
            }

            object resource;
            if (Application.Current.Resources.TryGetValue("LegacyFormTextBoxStyle", out resource) &&
                resource is Style style)
            {
                ProfileEditTextBox.Style = style;
            }
        }

        private void ProfileEmojiPanel_GlyphPicked(object sender, string glyph)
        {
            var vm = DataContext as SettingsViewModel;
            if (vm?.InsertProfileEmojiCommand is ICommand command && command.CanExecute(glyph))
            {
                command.Execute(glyph);
            }
        }
    }
}
