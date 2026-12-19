using System;
using Unison.Core.Helpers;
using Unison.Uwp.Helpers;
using Windows.Foundation.Metadata;
using Windows.System;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace Unison.Uwp.UI.Controls
{
    /// <summary>
    /// Composer <see cref="RichEditBox"/> bound to display text (<see cref="BoundText"/>) and
    /// WhatsApp wire markup (<see cref="BoundWireText"/>). The field shows Bold/Italic/… as RTF
    /// only — markers are serialized for send, never typed into the document.
    /// </summary>
    public sealed class ChatComposerInput : RichEditBox
    {
        public static readonly DependencyProperty BoundTextProperty =
            DependencyProperty.Register(
                nameof(BoundText),
                typeof(string),
                typeof(ChatComposerInput),
                new PropertyMetadata(string.Empty, OnBoundTextChanged));

        public static readonly DependencyProperty BoundWireTextProperty =
            DependencyProperty.Register(
                nameof(BoundWireText),
                typeof(string),
                typeof(ChatComposerInput),
                new PropertyMetadata(string.Empty, OnBoundWireTextChanged));

        private static readonly bool SelectionFlyoutAvailable =
            ApiInformation.IsPropertyPresent(
                "Windows.UI.Xaml.Controls.RichEditBox",
                "SelectionFlyout");

        // Fall Creators (16299). Creators Update 15063 throws if this setter runs.
        private static readonly bool DisabledFormattingAcceleratorsAvailable =
            ApiInformation.IsPropertyPresent(
                "Windows.UI.Xaml.Controls.RichEditBox",
                "DisabledFormattingAccelerators");

        private bool _syncing;
        private string _lastDisplay = string.Empty;
        private string _lastWire = string.Empty;

        public ChatComposerInput()
        {
            AcceptsReturn = false;
            TextWrapping = TextWrapping.Wrap;
            BorderThickness = new Thickness(0);
            EnsureTransparentChrome();
            Padding = new Thickness(10, 8, 6, 5);
            MinHeight = 40;
            MaxHeight = 192;
            VerticalAlignment = VerticalAlignment.Bottom;
            VerticalContentAlignment = VerticalAlignment.Center;
            IsColorFontEnabled = true;
            // Ctrl+B/I/U handled below so we serialize markers instead of RTF-only.
            // On 15063 the property is missing; KeyDown still applies WhatsApp markup.
            if (DisabledFormattingAcceleratorsAvailable)
            {
                DisabledFormattingAccelerators = DisabledFormattingAccelerators.All;
            }

            object composerStyle;
            if (Style == null &&
                Application.Current.Resources.TryGetValue("ChatComposerInputStyle", out composerStyle))
            {
                Style = composerStyle as Style;
            }

            var font = Application.Current.Resources["ComposerEmojiFont"] as FontFamily;
            if (font != null)
            {
                FontFamily = font;
            }

            InstallComposerMenus();

            TextChanged += OnDocumentTextChanged;
            GotFocus += (s, e) => EnsureTransparentChrome();
            LostFocus += (s, e) => EnsureTransparentChrome();
            KeyDown += OnFormatKeyDown;
        }

        private void InstallComposerMenus()
        {
            ContextFlyout = BuildComposerMenu();
            if (SelectionFlyoutAvailable)
            {
                SelectionFlyout = BuildComposerMenu();
            }
        }

        // Segoe MDL2 — same cut/copy/paste + format glyphs as the system text flyout.
        private const string GlyphCut = "\uE8C6";
        private const string GlyphCopy = "\uE8C8";
        private const string GlyphPaste = "\uE77F";
        private const string GlyphBold = "\uE8DD";
        private const string GlyphItalic = "\uE8DB";
        private const string GlyphStrike = "\uEDE0";
        private const string GlyphMono = "\uE943";

        private MenuFlyout BuildComposerMenu()
        {
            var menu = new MenuFlyout();
            object presenterStyle;
            if (Application.Current.Resources.TryGetValue("ModernMenuFlyoutStyle", out presenterStyle) &&
                presenterStyle is Style style)
            {
                menu.MenuFlyoutPresenterStyle = style;
            }

            object itemStyleObj;
            Style itemStyle = null;
            if (Application.Current.Resources.TryGetValue("ModernMenuFlyoutItemStyle", out itemStyleObj))
            {
                itemStyle = itemStyleObj as Style;
            }

            FontFamily iconFont = ResolveMenuIconFont();

            MenuFlyoutItem cut = AddMenuItem(
                menu,
                itemStyle,
                iconFont,
                "Composer_Cut",
                "Cut",
                GlyphCut,
                () => Document.Selection.Cut());
            MenuFlyoutItem copy = AddMenuItem(
                menu,
                itemStyle,
                iconFont,
                "Composer_Copy",
                "Copy",
                GlyphCopy,
                () => Document.Selection.Copy());
            MenuFlyoutItem paste = AddMenuItem(
                menu,
                itemStyle,
                iconFont,
                "Composer_Paste",
                "Paste",
                GlyphPaste,
                () => Document.Selection.Paste(0));
            menu.Items.Add(new MenuFlyoutSeparator());
            MenuFlyoutItem bold = AddMenuItem(
                menu,
                itemStyle,
                iconFont,
                "Composer_Bold",
                "Bold",
                GlyphBold,
                () => TryToggleFormat(WhatsAppInlineMarkupFlags.Bold));
            MenuFlyoutItem italic = AddMenuItem(
                menu,
                itemStyle,
                iconFont,
                "Composer_Italic",
                "Italic",
                GlyphItalic,
                () => TryToggleFormat(WhatsAppInlineMarkupFlags.Italic));
            MenuFlyoutItem strike = AddMenuItem(
                menu,
                itemStyle,
                iconFont,
                "Composer_Strike",
                "Strikethrough",
                GlyphStrike,
                () => TryToggleFormat(WhatsAppInlineMarkupFlags.Strike));
            MenuFlyoutItem mono = AddMenuItem(
                menu,
                itemStyle,
                iconFont,
                "Composer_Mono",
                "Monospace",
                GlyphMono,
                () => TryToggleFormat(WhatsAppInlineMarkupFlags.Mono));

            // Refresh labels when the UI language changes without recreating the control.
            menu.Opening += (s, e) =>
            {
                cut.Text = LocalizedStrings.Get("Composer_Cut", "Cut");
                copy.Text = LocalizedStrings.Get("Composer_Copy", "Copy");
                paste.Text = LocalizedStrings.Get("Composer_Paste", "Paste");
                bold.Text = LocalizedStrings.Get("Composer_Bold", "Bold");
                italic.Text = LocalizedStrings.Get("Composer_Italic", "Italic");
                strike.Text = LocalizedStrings.Get("Composer_Strike", "Strikethrough");
                mono.Text = LocalizedStrings.Get("Composer_Mono", "Monospace");
            };

            return menu;
        }

        private static MenuFlyoutItem AddMenuItem(
            MenuFlyout menu,
            Style itemStyle,
            FontFamily iconFont,
            string resourceKey,
            string englishFallback,
            string glyph,
            Action action)
        {
            var item = new MenuFlyoutItem
            {
                Text = LocalizedStrings.Get(resourceKey, englishFallback)
            };
            if (itemStyle != null)
            {
                item.Style = itemStyle;
            }

            if (iconFont != null && !string.IsNullOrEmpty(glyph))
            {
                item.Icon = new FontIcon
                {
                    Glyph = glyph,
                    FontFamily = iconFont,
                    FontSize = 16
                };
            }

            item.Click += (s, e) => action();
            menu.Items.Add(item);
            return item;
        }

        private static FontFamily ResolveMenuIconFont()
        {
            // Format glyphs (Bold/Italic/…) live in MDL2; IconFont is the app’s Fluent pack.
            return new FontFamily("Segoe MDL2 Assets");
        }

        private void EnsureTransparentChrome()
        {
            Background = new SolidColorBrush(Colors.Transparent);
        }

        /// <summary>Display text (no WA markers) mirrored to <c>MessageText</c>.</summary>
        public string BoundText
        {
            get => (string)GetValue(BoundTextProperty) ?? string.Empty;
            set => SetValue(BoundTextProperty, value ?? string.Empty);
        }

        /// <summary>Wire text with markers mirrored to <c>MessageWireText</c>.</summary>
        public string BoundWireText
        {
            get => (string)GetValue(BoundWireTextProperty) ?? string.Empty;
            set => SetValue(BoundWireTextProperty, value ?? string.Empty);
        }

        public int CaretIndex
        {
            get => Document.Selection.StartPosition;
            set
            {
                int len = GetPlainText().Length;
                int caret = value < 0 ? 0 : (value > len ? len : value);
                Document.Selection.SetRange(caret, caret);
            }
        }

        public bool IsDocumentSyncing => _syncing;

        public string GetPlainText()
        {
            string text;
            Document.GetText(TextGetOptions.UseCrlf, out text);
            return TrimDocumentText(text);
        }

        public void FocusProgrammatic()
        {
            Focus(FocusState.Programmatic);
        }

        /// <summary>Toggles RTF style on the selection, then refreshes wire markup.</summary>
        public bool TryToggleFormat(WhatsAppInlineMarkupFlags style)
        {
            int start = Document.Selection.StartPosition;
            int end = Document.Selection.EndPosition;
            if (start == end)
            {
                return false;
            }

            if (start > end)
            {
                int swap = start;
                start = end;
                end = swap;
            }

            string display = GetPlainText();
            var flags = ReadDisplayFlags(display);
            if (!WhatsAppComposerMarkup.TryToggleFlags(flags, start, end, style))
            {
                return false;
            }

            _syncing = true;
            try
            {
                ApplyDisplayFormats(display, flags);
                Document.Selection.SetRange(start, end);
                PushBindings(display, WhatsAppComposerMarkup.Serialize(display, flags));
            }
            finally
            {
                _syncing = false;
            }

            return true;
        }

        private static void OnBoundTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var box = d as ChatComposerInput;
            if (box == null || box._syncing)
            {
                return;
            }

            string next = e.NewValue as string ?? string.Empty;
            string current = box.GetPlainText();
            if (string.Equals(current, next, StringComparison.Ordinal))
            {
                return;
            }

            // Prefer wire when it still matches this display (edit restore / draft).
            string wire = box.BoundWireText;
            if (!string.IsNullOrEmpty(wire))
            {
                WhatsAppInlineMarkupResult parsed = WhatsAppInlineMarkup.Parse(wire);
                if (string.Equals(parsed.DisplayText, next, StringComparison.Ordinal))
                {
                    box.LoadFromWire(wire, parsed);
                    return;
                }
            }

            box.LoadPlainDisplay(next);
        }

        private static void OnBoundWireTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var box = d as ChatComposerInput;
            if (box == null || box._syncing)
            {
                return;
            }

            string wire = e.NewValue as string ?? string.Empty;
            if (string.Equals(wire, box._lastWire, StringComparison.Ordinal))
            {
                return;
            }

            if (string.IsNullOrEmpty(wire))
            {
                if (string.IsNullOrEmpty(box.GetPlainText()))
                {
                    box._lastWire = string.Empty;
                    box._lastDisplay = string.Empty;
                }

                return;
            }

            WhatsAppInlineMarkupResult parsed = WhatsAppInlineMarkup.Parse(wire);
            box.LoadFromWire(wire, parsed);
        }

        private void LoadFromWire(string wire, WhatsAppInlineMarkupResult parsed)
        {
            _syncing = true;
            try
            {
                int caret = Document.Selection.StartPosition;
                Document.SetText(TextSetOptions.None, parsed.DisplayText);
                ApplyDisplayFormats(parsed.DisplayText, parsed.DisplayFlags);
                _lastDisplay = parsed.DisplayText;
                _lastWire = wire;
                if (!string.Equals(BoundText, parsed.DisplayText, StringComparison.Ordinal))
                {
                    BoundText = parsed.DisplayText;
                }

                int len = parsed.DisplayText.Length;
                int restore = caret > len ? len : caret;
                Document.Selection.SetRange(restore, restore);
            }
            finally
            {
                _syncing = false;
            }
        }

        private void LoadPlainDisplay(string display)
        {
            _syncing = true;
            try
            {
                int caret = Document.Selection.StartPosition;
                Document.SetText(TextSetOptions.None, display);
                _lastDisplay = display;
                string wire = display;
                _lastWire = wire;
                if (!string.Equals(BoundWireText, wire, StringComparison.Ordinal))
                {
                    BoundWireText = wire;
                }

                int len = display.Length;
                int restore = caret > len ? len : caret;
                Document.Selection.SetRange(restore, restore);
            }
            finally
            {
                _syncing = false;
            }
        }

        private void OnDocumentTextChanged(object sender, RoutedEventArgs e)
        {
            if (_syncing)
            {
                return;
            }

            string display = GetPlainText();
            var flags = ReadDisplayFlags(display);
            string wire = WhatsAppComposerMarkup.Serialize(display, flags);

            if (string.Equals(display, _lastDisplay, StringComparison.Ordinal) &&
                string.Equals(wire, _lastWire, StringComparison.Ordinal))
            {
                return;
            }

            _syncing = true;
            try
            {
                PushBindings(display, wire);
            }
            finally
            {
                _syncing = false;
            }
        }

        private void PushBindings(string display, string wire)
        {
            _lastDisplay = display;
            _lastWire = wire;
            if (!string.Equals(BoundText, display, StringComparison.Ordinal))
            {
                BoundText = display;
            }

            if (!string.Equals(BoundWireText, wire, StringComparison.Ordinal))
            {
                BoundWireText = wire;
            }
        }

        private void OnFormatKeyDown(object sender, KeyRoutedEventArgs e)
        {
            var ctrl = Window.Current.CoreWindow.GetKeyState(VirtualKey.Control);
            if ((ctrl & Windows.UI.Core.CoreVirtualKeyStates.Down) !=
                Windows.UI.Core.CoreVirtualKeyStates.Down)
            {
                return;
            }

            var shift = Window.Current.CoreWindow.GetKeyState(VirtualKey.Shift);
            bool shiftDown =
                (shift & Windows.UI.Core.CoreVirtualKeyStates.Down) ==
                Windows.UI.Core.CoreVirtualKeyStates.Down;

            WhatsAppInlineMarkupFlags? style = null;
            if (e.Key == VirtualKey.B && !shiftDown)
            {
                style = WhatsAppInlineMarkupFlags.Bold;
            }
            else if (e.Key == VirtualKey.I && !shiftDown)
            {
                style = WhatsAppInlineMarkupFlags.Italic;
            }
            else if (e.Key == VirtualKey.X && shiftDown)
            {
                style = WhatsAppInlineMarkupFlags.Strike;
            }
            else if (e.Key == VirtualKey.M && shiftDown)
            {
                style = WhatsAppInlineMarkupFlags.Mono;
            }

            if (!style.HasValue)
            {
                return;
            }

            if (TryToggleFormat(style.Value))
            {
                e.Handled = true;
            }
        }

        private WhatsAppInlineMarkupFlags[] ReadDisplayFlags(string display)
        {
            if (string.IsNullOrEmpty(display))
            {
                return Array.Empty<WhatsAppInlineMarkupFlags>();
            }

            var flags = new WhatsAppInlineMarkupFlags[display.Length];
            try
            {
                int i = 0;
                while (i < display.Length)
                {
                    ITextRange probe = Document.GetRange(i, i + 1);
                    ITextCharacterFormat fmt = probe.CharacterFormat;
                    WhatsAppInlineMarkupFlags run = FlagsFromFormat(fmt);
                    int j = i + 1;
                    while (j < display.Length)
                    {
                        ITextRange next = Document.GetRange(j, j + 1);
                        if (FlagsFromFormat(next.CharacterFormat) != run)
                        {
                            break;
                        }

                        j++;
                    }

                    for (int k = i; k < j; k++)
                    {
                        flags[k] = run;
                    }

                    i = j;
                }
            }
            catch
            {
            }

            return flags;
        }

        private static WhatsAppInlineMarkupFlags FlagsFromFormat(ITextCharacterFormat fmt)
        {
            WhatsAppInlineMarkupFlags flags = WhatsAppInlineMarkupFlags.None;
            if (fmt.Bold == FormatEffect.On)
            {
                flags |= WhatsAppInlineMarkupFlags.Bold;
            }

            if (fmt.Italic == FormatEffect.On)
            {
                flags |= WhatsAppInlineMarkupFlags.Italic;
            }

            if (fmt.Strikethrough == FormatEffect.On)
            {
                flags |= WhatsAppInlineMarkupFlags.Strike;
            }

            string name = fmt.Name;
            if (!string.IsNullOrEmpty(name) &&
                (name.IndexOf("Consolas", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 name.IndexOf("Courier", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                flags |= WhatsAppInlineMarkupFlags.Mono;
            }

            return flags;
        }

        private void ApplyDisplayFormats(string display, WhatsAppInlineMarkupFlags[] flags)
        {
            if (string.IsNullOrEmpty(display))
            {
                return;
            }

            int caretStart = Document.Selection.StartPosition;
            int caretEnd = Document.Selection.EndPosition;

            try
            {
                ITextRange all = Document.GetRange(0, display.Length);
                all.CharacterFormat.Bold = FormatEffect.Off;
                all.CharacterFormat.Italic = FormatEffect.Off;
                all.CharacterFormat.Strikethrough = FormatEffect.Off;
                Color bodyColor = Colors.Black;
                if (Foreground is SolidColorBrush bodyBrush)
                {
                    bodyColor = bodyBrush.Color;
                }

                all.CharacterFormat.ForegroundColor = bodyColor;

                if (flags == null || flags.Length == 0)
                {
                    Document.Selection.SetRange(
                        Clamp(caretStart, display.Length),
                        Clamp(caretEnd, display.Length));
                    return;
                }

                int i = 0;
                while (i < flags.Length && i < display.Length)
                {
                    WhatsAppInlineMarkupFlags run = flags[i] & ~WhatsAppInlineMarkupFlags.Marker;
                    int j = i + 1;
                    while (j < flags.Length && j < display.Length &&
                           (flags[j] & ~WhatsAppInlineMarkupFlags.Marker) == run)
                    {
                        j++;
                    }

                    if (run != WhatsAppInlineMarkupFlags.None)
                    {
                        ITextRange range = Document.GetRange(i, j);
                        if ((run & WhatsAppInlineMarkupFlags.Bold) != 0)
                        {
                            range.CharacterFormat.Bold = FormatEffect.On;
                        }

                        if ((run & WhatsAppInlineMarkupFlags.Italic) != 0)
                        {
                            range.CharacterFormat.Italic = FormatEffect.On;
                        }

                        if ((run & WhatsAppInlineMarkupFlags.Strike) != 0)
                        {
                            range.CharacterFormat.Strikethrough = FormatEffect.On;
                        }

                        if ((run & WhatsAppInlineMarkupFlags.Mono) != 0)
                        {
                            range.CharacterFormat.Name = "Consolas";
                        }
                    }

                    i = j;
                }
            }
            catch
            {
            }

            try
            {
                Document.Selection.SetRange(
                    Clamp(caretStart, display.Length),
                    Clamp(caretEnd, display.Length));
            }
            catch
            {
            }
        }

        private static int Clamp(int value, int len)
        {
            if (value < 0)
            {
                return 0;
            }

            return value > len ? len : value;
        }

        private static string TrimDocumentText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            if (text.Length > 0 && text[text.Length - 1] == '\r')
            {
                text = text.Substring(0, text.Length - 1);
            }

            return text.Replace("\r\n", "\n").Replace('\r', '\n');
        }
    }
}
