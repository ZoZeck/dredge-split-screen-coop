using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DredgeCoopSetup
{
    /// <summary>Installer window: mod cover, game folder, Winch status, the "Install" button.</summary>
    internal sealed class MainForm : Form
    {
        private static readonly Color Bg = Color.FromArgb(20, 22, 26);
        private static readonly Color Field = Color.FromArgb(33, 36, 42);
        private static readonly Color Cream = Color.FromArgb(240, 230, 214);
        private static readonly Color Muted = Color.FromArgb(150, 144, 136);
        private static readonly Color Accent = Color.FromArgb(200, 130, 58);
        private static readonly Color Good = Color.FromArgb(132, 186, 128);
        private static readonly Color Warn = Color.FromArgb(226, 166, 92);

        private readonly Installer _installer;
        private readonly TextBox _path = new TextBox();
        private readonly Label _gameState = new Label(), _winchState = new Label(), _status = new Label();
        private readonly CheckBox _updateWinch = new CheckBox();
        private readonly Button _install = new Button(), _browse = new Button(), _close = new Button();
        private readonly LinkLabel _uninstall = new LinkLabel();
        private readonly Bar _bar = new Bar();
        private bool _busy;

        public MainForm(Installer installer, string game)
        {
            _installer = installer;
            Text = Text_.Title;
            Font = new Font("Segoe UI", 10f);
            BackColor = Bg; ForeColor = Cream;
            FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(760, 600);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var banner = new PictureBox { Location = new Point(0, 0), Size = new Size(760, 238), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
            using (var s = typeof(MainForm).Assembly.GetManifestResourceStream("banner.jpg"))
                if (s != null) banner.Image = Image.FromStream(s);
            Controls.Add(banner);

            int x = 32, w = 760 - 64, y = 254;
            Controls.Add(Lbl(Text_.Beta, x, y, w, Muted, 9f)); y += 30;
            Controls.Add(Lbl(Text_.GameFolder, x, y, w, Cream, 10.5f, FontStyle.Bold)); y += 28;

            _path.SetBounds(x, y, w - 128, 30);
            _path.BackColor = Field; _path.ForeColor = Cream; _path.BorderStyle = BorderStyle.FixedSingle;
            _path.Font = new Font("Segoe UI", 10.5f);
            _path.TextChanged += (s, e) => Refresh_();
            Controls.Add(_path);
            Style(_browse, Text_.Browse, false); _browse.SetBounds(x + w - 116, y - 1, 116, 32);
            _browse.Click += (s, e) => Browse();
            Controls.Add(_browse); y += 40;

            _gameState.SetBounds(x, y, w, 24); Controls.Add(_gameState); y += 26;
            _winchState.SetBounds(x, y, w, 24); Controls.Add(_winchState); y += 28;
            _updateWinch.SetBounds(x, y, w, 26); _updateWinch.ForeColor = Cream; _updateWinch.FlatStyle = FlatStyle.Flat;
            Controls.Add(_updateWinch); y += 40;

            _bar.SetBounds(x, y, w, 6); Controls.Add(_bar); y += 14;
            _status.SetBounds(x, y, w, 44); _status.ForeColor = Muted; Controls.Add(_status);

            Style(_install, Text_.Install, true); _install.SetBounds(x, 600 - 64, 220, 44);
            _install.Click += async (s, e) => await Run(false);
            Controls.Add(_install);

            _uninstall.Text = Text_.Uninstall; _uninstall.SetBounds(x + 240, 600 - 52, 120, 24);   // no wider — the "Report a bug" link is to the right
            _uninstall.LinkColor = Muted; _uninstall.ActiveLinkColor = Cream; _uninstall.LinkBehavior = LinkBehavior.HoverUnderline;
            _uninstall.Click += async (s, e) => await Run(true);
            Controls.Add(_uninstall);

            var report = new LinkLabel { Text = Text_.ReportBug, LinkColor = Muted, ActiveLinkColor = Cream, LinkBehavior = LinkBehavior.HoverUnderline, TextAlign = ContentAlignment.MiddleRight };
            report.SetBounds(x + w - 320, 600 - 52, 160, 24);
            report.Click += (s, e) => { try { Process.Start(Installer.BugReportUrl); } catch { } };
            Controls.Add(report);

            Style(_close, Text_.Close, false); _close.SetBounds(x + w - 140, 600 - 64, 140, 44);
            _close.Click += (s, e) => Close();
            Controls.Add(_close);

            _path.Text = game ?? "";
            Shown += (s, e) => { _path.SelectionStart = _path.TextLength; _path.SelectionLength = 0; ActiveControl = _install.Enabled ? (Control)_install : _browse; };
            if (string.IsNullOrEmpty(game)) Refresh_();
        }

        private static Text Text_ => DredgeCoopSetup.Text.T;

        private static Label Lbl(string text, int x, int y, int w, Color c, float size, FontStyle st = FontStyle.Regular) =>
            new Label { Text = text, Location = new Point(x, y), Size = new Size(w, 26), ForeColor = c, Font = new Font("Segoe UI", size, st) };

        private static void Style(Button b, string text, bool primary)
        {
            b.Text = text; b.FlatStyle = FlatStyle.Flat; b.Cursor = Cursors.Hand;
            b.BackColor = primary ? Accent : Field; b.ForeColor = primary ? Color.FromArgb(24, 18, 12) : Cream;
            b.Font = new Font("Segoe UI", primary ? 12f : 10f, primary ? FontStyle.Bold : FontStyle.Regular);
            b.FlatAppearance.BorderSize = primary ? 0 : 1;
            b.FlatAppearance.BorderColor = Color.FromArgb(70, 74, 82);
            b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(222, 150, 74) : Color.FromArgb(45, 49, 57);
            // a disabled button is grey (flat WinForms buttons don't change colour themselves)
            b.EnabledChanged += (s, e) =>
            {
                b.BackColor = !b.Enabled ? Color.FromArgb(52, 54, 58) : primary ? Accent : Field;
                b.ForeColor = !b.Enabled ? Muted : primary ? Color.FromArgb(24, 18, 12) : Cream;
            };
        }

        private string Game => _path.Text.Trim().Trim('"');

        private void Browse()
        {
            using (var d = new FolderBrowserDialog { Description = Text_.PickTitle, ShowNewFolderButton = false })
            {
                if (Directory.Exists(Game)) d.SelectedPath = Game;
                if (d.ShowDialog(this) == DialogResult.OK) _path.Text = d.SelectedPath;
            }
        }

        /// <summary>State: whether the game was found, which Winch, what the button should do.</summary>
        private void Refresh_()
        {
            if (_busy) return;
            string g = Game;
            bool ok = GameLocator.IsGameFolder(g), store = GameLocator.IsStoreVersion(g);
            _gameState.ForeColor = ok && !store ? Good : Warn;
            _gameState.Text = store ? "⚠  " + Text_.Store
                : ok ? "✓  " + Text_.Found
                : "⚠  " + (string.IsNullOrEmpty(g) ? Text_.NotFound : Text_.NotGame);

            string winch = ok ? Installer.WinchVersion(g) : null;
            var st = winch == null ? Installer.WinchStatus.None : Installer.Compare(winch);
            string pin = Installer.WinchPinned;
            _winchState.Visible = _updateWinch.Visible = ok && !store;
            _winchState.ForeColor = st == Installer.WinchStatus.Same ? Good : Warn;
            _winchState.Text = string.Format(Text_.WinchState,
                winch == null ? string.Format(Text_.WinchNone, pin)
                : st == Installer.WinchStatus.Same ? string.Format(Text_.WinchOk, winch)
                : st == Installer.WinchStatus.Newer ? string.Format(Text_.WinchNew, winch, pin)
                : string.Format(Text_.WinchOld, winch, pin));
            // missing or old — installed mandatorily; the pinned one — optional;
            // newer — we offer to restore the tested one (box checked, can be unchecked)
            _updateWinch.Text = string.Format(st == Installer.WinchStatus.Same ? Text_.WinchKeep
                : st == Installer.WinchStatus.Newer ? Text_.WinchRollback : Text_.WinchUpdate, pin);
            _updateWinch.Checked = st != Installer.WinchStatus.Same;
            _updateWinch.Enabled = st == Installer.WinchStatus.Same || st == Installer.WinchStatus.Newer;

            bool installed = ok && Installer.ModInstalled(g);
            _install.Text = installed ? Text_.Update : Text_.Install;
            _install.Enabled = ok && !store;
            _uninstall.Visible = installed;
        }

        private async Task Run(bool uninstall)
        {
            string g = Game;
            if (Installer.GameRunning(g)) { Show(Text_.Running, Warn); return; }
            _busy = true; SetEnabled(false);
            _installer.InstallWinch = _updateWinch.Checked;
            _installer.Progress = (s, p) => BeginInvoke((Action)(() => { _status.ForeColor = Muted; _status.Text = s; _bar.Value = p; }));
            try
            {
                await Task.Run(() => { if (uninstall) _installer.Uninstall(g); else _installer.Install(g); });
                Show(uninstall ? Text_.Removed : Text_.Done + "  " + Text_.DoneHint, Good);
                _bar.Value = 100;
            }
            catch (UnauthorizedAccessException) { Show(Text_.NoAccess, Warn); }
            catch (Exception e) { Show(string.Format(Text_.Failed, (e.InnerException ?? e).Message), Warn); }
            finally { _busy = false; SetEnabled(true); Refresh_(); }
        }

        private void Show(string text, Color c) { _status.ForeColor = c; _status.Text = text; }

        private void SetEnabled(bool on)
        {
            foreach (Control c in new Control[] { _install, _browse, _path, _updateWinch, _uninstall, _close }) c.Enabled = on;
        }

        /// <summary>Thin progress bar in the button colour.</summary>
        private sealed class Bar : Control
        {
            private int _v;
            public int Value { get => _v; set { _v = Math.Max(0, Math.Min(100, value)); Invalidate(); } }
            public Bar() { DoubleBuffered = true; }
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(Field)) e.Graphics.FillRectangle(b, ClientRectangle);
                using (var b = new SolidBrush(Accent)) e.Graphics.FillRectangle(b, 0, 0, Width * _v / 100, Height);
            }
        }
    }
}
