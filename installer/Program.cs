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
        /// Обычный запуск — окно установщика. Для проверки:
        ///   --game &lt;папка&gt;        папка игры вместо найденной
        ///   --winch-zip &lt;zip&gt;    свой архив Winch вместо загрузки
        ///   --mod-zip &lt;zip&gt;      свой архив мода вместо загрузки
        ///   --no-winch            не ставить Winch
        ///   --keep-new-winch      с --silent: Winch новее проверенного — оставить (по умолчанию — вернуть проверенный)
        ///   --silent              установить без окна (код выхода 0 — успех)
        ///   --uninstall           с --silent: удалить мод
        ///   --shot &lt;png&gt;         сохранить снимок окна и выйти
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
                AttachConsole(-1);   // вывод в консоль, из которой запущен (окна у программы нет)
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
