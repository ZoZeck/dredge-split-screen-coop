using System;
using System.Drawing;
using System.Windows.Forms;

namespace DredgeCoopSetup
{
    internal static class Program
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int pid);

        /// <summary>
        /// Normal launch opens the installer window. For testing:
        ///   --game &lt;folder&gt;      game folder instead of the detected one
        ///   --winch-zip &lt;zip&gt;    own Winch archive instead of downloading
        ///   --mod-zip &lt;zip&gt;      own mod archive instead of downloading
        ///   --no-winch            do not install Winch
        ///   --keep-new-winch      with --silent: keep a Winch newer than the tested one (default: restore the tested one)
        ///   --silent              install without a window (exit code 0 means success)
        ///   --uninstall           with --silent: remove the mod
        ///   --shot &lt;png&gt;         save a screenshot of the window and exit
        /// </summary>
        [STAThread]
        private static int Main(string[] args)
        {
            var inst = new Installer();
            string game = null, shot = null;
            bool silent = false, uninstall = false, noWinch = false, keepNew = false;
            for (int i = 0; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[++i] : null;
                switch (args[i])
                {
                    case "--game": game = Next(); break;
                    case "--winch-zip": inst.WinchZip = Next(); break;
                    case "--mod-zip": inst.ModZip = Next(); break;
                    case "--no-winch": noWinch = true; break;
                    case "--keep-new-winch": keepNew = true; break;
                    case "--silent": silent = true; break;
                    case "--uninstall": uninstall = true; break;
                    case "--shot": shot = Next(); break;
                }
            }
            game = game ?? GameLocator.Find();

            if (silent)
            {
                AttachConsole(-1);   // output to the console it was launched from (the program has no window)
                try
                {
                    if (game == null) throw new Exception("game folder not found");
                    string last = null;
                    inst.Progress = (s, p) => { if (s == last) return; last = s; Console.WriteLine($"{p,3}% {s}"); };
                    if (uninstall) inst.Uninstall(game);
                    else
                    {
                        string have = Installer.WinchVersion(game);
                        var st = Installer.Compare(have);
                        inst.InstallWinch = !noWinch && st != Installer.WinchStatus.Same && !(st == Installer.WinchStatus.Newer && keepNew);
                        Console.WriteLine($"winch: {have ?? "none"} ({st}) -> {(inst.InstallWinch ? "install " + Installer.WinchPinned : "keep")}");
                        if (st == Installer.WinchStatus.Newer) Console.WriteLine("warning: " + string.Format(Text.T.WinchNew, have, Installer.WinchPinned));
                        inst.Install(game);
                    }
                    return 0;
                }
                catch (Exception e) { Console.Error.WriteLine("error: " + e.Message); return 1; }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var form = new MainForm(inst, game);
            if (shot != null)
            {
                form.Shown += (s, e) =>
                {
                    Application.DoEvents();
                    using (var bmp = new Bitmap(form.ClientSize.Width, form.ClientSize.Height))
                    {
                        form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.ClientSize));
                        bmp.Save(shot);
                    }
                    form.Close();
                };
            }
            Application.Run(form);
            return 0;
        }
    }
}
