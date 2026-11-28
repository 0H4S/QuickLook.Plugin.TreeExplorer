using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace QuickLook.Plugin.TreeExplorer.UI
{
    /// <summary>Paleta (claro/escuro) usada por todos os controles do plugin.</summary>
    internal sealed class Pal
    {
        public bool Dark;
        public Color AccentColor;
        public Brush Bg, Panel, Toolbar, Border, Text, TextDim, Hover, Pressed, Selection, SelectionBorder, Accent, OnAccent, Danger, Overlay;

        public static Pal Create(bool dark)
        {
            var p = new Pal { Dark = dark };

            Color accent = SystemParameters.WindowGlassColor;
            if (accent.A == 0 || (accent.R == 0 && accent.G == 0 && accent.B == 0))
                accent = Color.FromRgb(0x00, 0x78, 0xD4);
            accent.A = 255;
            p.AccentColor = accent;

            if (dark)
            {
                p.Bg = Solid(Color.FromRgb(0x20, 0x20, 0x20));
                p.Panel = Solid(Color.FromRgb(0x27, 0x27, 0x27));
                p.Toolbar = Solid(Color.FromRgb(0x2B, 0x2B, 0x2B));
                p.Border = Solid(Color.FromRgb(0x3C, 0x3C, 0x3C));
                p.Text = Solid(Color.FromRgb(0xF3, 0xF3, 0xF3));
                p.TextDim = Solid(Color.FromRgb(0xA6, 0xA6, 0xA6));
                p.Hover = Solid(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
                p.Pressed = Solid(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
                p.Selection = Solid(Color.FromArgb(0x55, accent.R, accent.G, accent.B));
                p.SelectionBorder = Solid(Color.FromArgb(0x99, accent.R, accent.G, accent.B));
                p.Overlay = Solid(Color.FromArgb(0xB0, 0x20, 0x20, 0x20));
            }
            else
            {
                p.Bg = Solid(Color.FromRgb(0xF6, 0xF6, 0xF6));
                p.Panel = Solid(Color.FromRgb(0xFF, 0xFF, 0xFF));
                p.Toolbar = Solid(Color.FromRgb(0xF3, 0xF3, 0xF3));
                p.Border = Solid(Color.FromRgb(0xDD, 0xDD, 0xDD));
                p.Text = Solid(Color.FromRgb(0x1A, 0x1A, 0x1A));
                p.TextDim = Solid(Color.FromRgb(0x69, 0x69, 0x69));
                p.Hover = Solid(Color.FromArgb(0x14, 0x00, 0x00, 0x00));
                p.Pressed = Solid(Color.FromArgb(0x26, 0x00, 0x00, 0x00));
                p.Selection = Solid(Color.FromArgb(0x38, accent.R, accent.G, accent.B));
                p.SelectionBorder = Solid(Color.FromArgb(0x88, accent.R, accent.G, accent.B));
                p.Overlay = Solid(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));
            }

            p.Accent = Solid(accent);
            p.OnAccent = Solid(Colors.White);
            p.Danger = Solid(Color.FromRgb(0xE8, 0x4C, 0x4C));
            return p;
        }

        public static Brush Solid(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
    }

    /// <summary>Fabrica de estilos/controles criados em codigo (sem XAML compilado).</summary>
    internal static class Ui
    {
        public static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        // ------------------------------------------------------------------ botoes

        private static ControlTemplate ButtonTemplate(Pal pal, bool toggle)
        {
            var t = new ControlTemplate(typeof(ButtonBase));

            var bd = new FrameworkElementFactory(typeof(Border), "Bd");
            bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            bd.SetBinding(Border.PaddingProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            t.VisualTree = bd;

            if (toggle)
            {
                var chk = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
                chk.Setters.Add(new Setter(Border.BackgroundProperty, pal.Selection, "Bd"));
                t.Triggers.Add(chk);
            }

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, pal.Hover, "Bd"));
            t.Triggers.Add(hover);

            var press = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
            press.Setters.Add(new Setter(Border.BackgroundProperty, pal.Pressed, "Bd"));
            t.Triggers.Add(press);

            var dis = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            dis.Setters.Add(new Setter(UIElement.OpacityProperty, 0.35));
            t.Triggers.Add(dis);

            return t;
        }

        private static object ButtonContent(Pal pal, string glyph, string label)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = Icons,
                FontSize = 15,
                Foreground = pal.Text,
                VerticalAlignment = VerticalAlignment.Center
            });
            if (!string.IsNullOrEmpty(label))
            {
                sp.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 12,
                    Margin = new Thickness(6, 0, 0, 0),
                    Foreground = pal.Text,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            return sp;
        }

        public static Button IconButton(Pal pal, string glyph, string tooltip, Action onClick, string label = null)
        {
            var b = new Button
            {
                Style = null,
                Content = ButtonContent(pal, glyph, label),
                ToolTip = tooltip,
                Template = ButtonTemplate(pal, false),
                Padding = new Thickness(label == null ? 8 : 9, 6, label == null ? 8 : 10, 6),
                Margin = new Thickness(1, 0, 1, 0),
                Focusable = false,
                Cursor = System.Windows.Input.Cursors.Arrow,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0)
            };
            if (onClick != null)
                b.Click += (s, e) => onClick();
            return b;
        }

        public static ToggleButton IconToggle(Pal pal, string glyph, string tooltip, bool isChecked, Action<bool> onChanged)
        {
            var b = new ToggleButton
            {
                Style = null,
                Content = ButtonContent(pal, glyph, null),
                ToolTip = tooltip,
                Template = ButtonTemplate(pal, true),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(1, 0, 1, 0),
                Focusable = false,
                IsChecked = isChecked,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0)
            };
            b.Click += (s, e) => onChanged(b.IsChecked == true);
            return b;
        }

        public static ToggleButton CheckToggle(Pal pal, string label, string tooltip, bool isChecked, Action<bool> onChanged)
        {
            var glyph = new TextBlock
            {
                Text = isChecked ? "\uE73A" : "\uE739",
                FontFamily = Icons,
                FontSize = 14,
                Foreground = isChecked ? pal.Accent : pal.TextDim,
                VerticalAlignment = VerticalAlignment.Center
            };
            var text = new TextBlock
            {
                Text = label,
                FontSize = 12,
                Margin = new Thickness(6, 0, 0, 0),
                Foreground = pal.Text,
                VerticalAlignment = VerticalAlignment.Center
            };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(glyph);
            sp.Children.Add(text);

            var b = new ToggleButton
            {
                Style = null,
                Content = sp,
                ToolTip = tooltip,
                Template = ButtonTemplate(pal, true),
                Padding = new Thickness(9, 6, 10, 6),
                Margin = new Thickness(1, 0, 1, 0),
                Focusable = false,
                IsChecked = isChecked,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0)
            };
            b.Click += (s, e) =>
            {
                bool val = b.IsChecked == true;
                glyph.Text = val ? "\uE73A" : "\uE739";
                glyph.Foreground = val ? pal.Accent : pal.TextDim;
                onChanged(val);
            };
            return b;
        }

        public static Border Separator(Pal pal)
        {
            return new Border
            {
                Width = 1,
                Margin = new Thickness(6, 6, 6, 6),
                Background = pal.Border
            };
        }

        // ------------------------------------------------------------------ lista (arvore)

        /// <summary>Template do ListBox sem a decoracao do tema (garante virtualizacao com CanContentScroll).</summary>
        public static ControlTemplate ListTemplate()
        {
            var t = new ControlTemplate(typeof(ListBox));

            // raiz transparente: garante que cliques/arrastos no espaco vazio sejam recebidos pela lista
            var root = new FrameworkElementFactory(typeof(Border));
            root.SetValue(Border.BackgroundProperty, Brushes.Transparent);

            var sv = new FrameworkElementFactory(typeof(ScrollViewer));
            sv.SetValue(UIElement.FocusableProperty, false);
            sv.SetValue(ScrollViewer.CanContentScrollProperty, true);
            sv.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            sv.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            sv.SetValue(Control.PaddingProperty, new Thickness(0, 2, 0, 2));
            sv.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
            root.AppendChild(sv);
            t.VisualTree = root;
            return t;
        }

        public static Style RowContainerStyle(Pal pal)
        {
            var style = new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(4, 1, 4, 1)));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(2, 0, 2, 0)));
            style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
            style.Setters.Add(new Setter(UIElement.SnapsToDevicePixelsProperty, true));

            var t = new ControlTemplate(typeof(ListBoxItem));
            var bd = new FrameworkElementFactory(typeof(Border), "Bd");
            bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            bd.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            bd.SetBinding(Border.PaddingProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            t.VisualTree = bd;

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, pal.Hover, "Bd"));
            t.Triggers.Add(hover);

            var selected = new Trigger { Property = Selector.IsSelectedProperty, Value = true };
            selected.Setters.Add(new Setter(Border.BackgroundProperty, pal.Selection, "Bd"));
            selected.Setters.Add(new Setter(Border.BorderBrushProperty, pal.SelectionBorder, "Bd"));
            t.Triggers.Add(selected);

            var drop = new DataTrigger { Binding = new Binding("IsDropTarget"), Value = true };
            drop.Setters.Add(new Setter(Border.BackgroundProperty, pal.Selection, "Bd"));
            drop.Setters.Add(new Setter(Border.BorderBrushProperty, pal.Accent, "Bd"));
            t.Triggers.Add(drop);

            style.Setters.Add(new Setter(Control.TemplateProperty, t));
            return style;
        }

        public static DataTemplate RowTemplate(Pal pal)
        {
            var root = new FrameworkElementFactory(typeof(DockPanel));
            root.SetValue(FrameworkElement.HeightProperty, 28.0);
            root.SetValue(DockPanel.LastChildFillProperty, true);
            root.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
            root.SetBinding(UIElement.OpacityProperty, new Binding("RowOpacity"));
            root.SetBinding(FrameworkElement.ToolTipProperty, new Binding("FullPath"));

            // data
            var date = new FrameworkElementFactory(typeof(TextBlock));
            date.SetValue(DockPanel.DockProperty, Dock.Right);
            date.SetValue(FrameworkElement.WidthProperty, 126.0);
            date.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
            date.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            date.SetValue(TextBlock.ForegroundProperty, pal.TextDim);
            date.SetValue(TextBlock.FontSizeProperty, 12.0);
            date.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            date.SetBinding(TextBlock.TextProperty, new Binding("DateText"));
            root.AppendChild(date);

            // tamanho
            var size = new FrameworkElementFactory(typeof(TextBlock));
            size.SetValue(DockPanel.DockProperty, Dock.Right);
            size.SetValue(FrameworkElement.WidthProperty, 70.0);
            size.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 10, 0));
            size.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            size.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);
            size.SetValue(TextBlock.ForegroundProperty, pal.TextDim);
            size.SetValue(TextBlock.FontSizeProperty, 12.0);
            size.SetBinding(TextBlock.TextProperty, new Binding("SizeText"));
            root.AppendChild(size);

            // parte esquerda (preenche o restante)
            var inner = new FrameworkElementFactory(typeof(DockPanel));
            inner.SetValue(DockPanel.LastChildFillProperty, true);

            var indent = new FrameworkElementFactory(typeof(Border));
            indent.SetValue(DockPanel.DockProperty, Dock.Left);
            indent.SetBinding(FrameworkElement.WidthProperty, new Binding("IndentWidth"));
            inner.AppendChild(indent);

            var chev = new FrameworkElementFactory(typeof(TextBlock));
            chev.SetValue(DockPanel.DockProperty, Dock.Left);
            chev.SetValue(FrameworkElement.WidthProperty, 22.0);
            chev.SetValue(FrameworkElement.HeightProperty, 28.0);
            chev.SetValue(TextBlock.TextProperty, "\uE76C");
            chev.SetValue(TextBlock.FontFamilyProperty, Icons);
            chev.SetValue(TextBlock.FontSizeProperty, 9.0);
            chev.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
            chev.SetValue(TextBlock.PaddingProperty, new Thickness(0, 9, 0, 0));
            chev.SetValue(TextBlock.ForegroundProperty, pal.TextDim);
            chev.SetValue(TextBlock.BackgroundProperty, Brushes.Transparent);
            chev.SetValue(UIElement.RenderTransformOriginProperty, new Point(0.5, 0.5));
            chev.SetValue(FrameworkElement.TagProperty, "chevron");
            chev.SetBinding(UIElement.RenderTransformProperty, new Binding("ChevronTransform"));
            chev.SetBinding(UIElement.VisibilityProperty, new Binding("ChevronVisibility"));
            inner.AppendChild(chev);

            var img = new FrameworkElementFactory(typeof(Image));
            img.SetValue(DockPanel.DockProperty, Dock.Left);
            img.SetValue(FrameworkElement.WidthProperty, 20.0);
            img.SetValue(FrameworkElement.HeightProperty, 20.0);
            img.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
            img.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.HighQuality);
            img.SetBinding(Image.SourceProperty, new Binding("Icon"));
            inner.AppendChild(img);

            var sub = new FrameworkElementFactory(typeof(TextBlock));
            sub.SetValue(DockPanel.DockProperty, Dock.Right);
            sub.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 0, 8, 0));
            sub.SetValue(FrameworkElement.MaxWidthProperty, 240.0);
            sub.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            sub.SetValue(TextBlock.ForegroundProperty, pal.TextDim);
            sub.SetValue(TextBlock.FontSizeProperty, 11.0);
            sub.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            sub.SetBinding(TextBlock.TextProperty, new Binding("SubText"));
            sub.SetBinding(UIElement.VisibilityProperty, new Binding("SubTextVisibility"));
            inner.AppendChild(sub);

            var host = new FrameworkElementFactory(typeof(Grid));
            host.SetValue(FrameworkElement.TagProperty, "namehost");
            host.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            var name = new FrameworkElementFactory(typeof(TextBlock));
            name.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            name.SetValue(TextBlock.FontSizeProperty, 13.0);
            name.SetBinding(TextBlock.TextProperty, new Binding("Name"));
            host.AppendChild(name);
            inner.AppendChild(host);

            root.AppendChild(inner);
            return new DataTemplate { VisualTree = root };
        }

        // ------------------------------------------------------------------ menus

        public static MenuItem Item(string header, string gesture, string glyph, Action click, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture ?? string.Empty, IsEnabled = enabled };
            if (!string.IsNullOrEmpty(glyph))
            {
                mi.Icon = new TextBlock
                {
                    Text = glyph,
                    FontFamily = Icons,
                    FontSize = 14,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
            if (click != null)
                mi.Click += (s, e) => click();
            return mi;
        }

        // ------------------------------------------------------------------ arvore visual

        public static T FindAncestor<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null)
            {
                var hit = d as T;
                if (hit != null)
                    return hit;

                if (d is Visual || d is System.Windows.Media.Media3D.Visual3D)
                    d = VisualTreeHelper.GetParent(d);
                else
                    d = LogicalTreeHelper.GetParent(d);
            }
            return null;
        }

        public static T FindChild<T>(DependencyObject root, Func<T, bool> predicate = null) where T : DependencyObject
        {
            if (root == null)
                return null;

            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(root, i);
                var t = c as T;
                if (t != null && (predicate == null || predicate(t)))
                    return t;

                T deeper = FindChild(c, predicate);
                if (deeper != null)
                    return deeper;
            }
            return null;
        }
    }
}
