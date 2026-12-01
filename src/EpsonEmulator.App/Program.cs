using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace EpsonEmulator.App
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            try
            {
                RunApplication();
            }
            catch (Exception ex)
            {
                var diagnosticsDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "EpsonEmulator");
                Directory.CreateDirectory(diagnosticsDirectory);
                var diagnosticsPath = Path.Combine(diagnosticsDirectory, "startup-error.log");
                File.WriteAllText(diagnosticsPath, ex.ToString());

                MessageBox.Show(
                    "Epson Emulator could not start. Diagnostics were saved to:" +
                    Environment.NewLine + diagnosticsPath,
                    "Epson Emulator Startup Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunApplication()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
