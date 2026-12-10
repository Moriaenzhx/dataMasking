using System;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenPrivacy
{
    internal static class NumberEntry
    {
        private static readonly Regex Numeric = new Regex(@"^[+\-]?\d+(?:[.,:/\- ]\d+)*$");
        internal static bool Valid(string text)
        {
            return !String.IsNullOrWhiteSpace(text) && text.Length <= 64 &&
                Numeric.IsMatch(text.Trim().Normalize(NormalizationForm.FormKC));
        }
        internal static string Show(Window owner, Picture picture, Int32Rect area)
        {
            var dialog = new Window { Title = "补录数字", Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = 340, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                Background = Brushes.White, FontFamily = owner.FontFamily, FontSize = 14, ShowInTaskbar = false };
            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(new Image { Source = new CroppedBitmap(picture.Image, area), Height = 58,
                MaxWidth = 292, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left });
            panel.Children.Add(new TextBlock { Text = "输入框内原数，将逐位随机改写。", Margin = new Thickness(0, 14, 0, 6) });
            var input = new TextBox { MaxLength = 64, FontSize = 18, Padding = new Thickness(5) };
            panel.Children.Add(input);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 17, 0, 0) };
            var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(12, 4, 12, 4) };
            var add = new Button { Content = "添加数字", IsDefault = true, IsEnabled = false, Foreground = Brushes.White,
                Background = new SolidColorBrush(Color.FromRgb(7, 110, 97)), Padding = new Thickness(12, 4, 12, 4),
                Margin = new Thickness(7, 0, 0, 0) };
            input.TextChanged += (s, e) => add.IsEnabled = Valid(input.Text);
            add.Click += (s, e) => { if (Valid(input.Text)) dialog.DialogResult = true; };
            actions.Children.Add(cancel); actions.Children.Add(add); panel.Children.Add(actions);
            dialog.Content = panel; dialog.ContentRendered += (s, e) => input.Focus();
            return dialog.ShowDialog() == true ? input.Text.Trim().Normalize(NormalizationForm.FormKC) : null;
        }
    }
}
