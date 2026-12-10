using System;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

[assembly: AssemblyTitle("屏隐")]
[assembly: AssemblyDescription("大屏截图本地脱敏工具")]
[assembly: AssemblyProduct("屏隐")]
[assembly: AssemblyVersion("1.2.0.0")]

namespace ScreenPrivacy
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            var application = new Application();
            try
            {
                var workbench = CreateWindow();
                if (args.Length == 1)
                    workbench.Window.Loaded += async (s, e) => await workbench.ImportFileAsync(args[0]);
                else if (args.Length > 1)
                    workbench.Window.Loaded += async (s, e) => await workbench.OpenBatchAsync(args);
                application.Run(workbench.Window);
            }
            catch (Exception e)
            {
                MessageBox.Show("启动失败。" + Environment.NewLine + e.GetBaseException().Message, "屏隐",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        internal static Workbench CreateWindow()
        {
            return new Workbench(LoadWindow("Workbench.xaml"));
        }

        internal static Window LoadWindow(string resource)
        {
            using (var xaml = typeof(Program).Assembly.GetManifestResourceStream(resource))
            {
                var window = (Window)XamlReader.Load(xaml);
                var workArea = SystemParameters.WorkArea;
                window.MinWidth = Math.Min(window.MinWidth, workArea.Width);
                window.MinHeight = Math.Min(window.MinHeight, workArea.Height);
                window.Width = Math.Min(window.Width, workArea.Width);
                window.Height = Math.Min(window.Height, workArea.Height);
                return window;
            }
        }
    }
}
