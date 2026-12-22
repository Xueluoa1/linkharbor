using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LinkHarbor
{
    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [STAThread] static void Main(string[] args)
        {
            try { if (!SetProcessDpiAwarenessContext((IntPtr)(-4))) SetProcessDPIAware(); }
            catch { try { SetProcessDPIAware(); } catch { } }
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) => MessageBox.Show(e.Exception.Message, "拾链 · 出现问题", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Application.Run(new MainForm(args));
        }
    }

    sealed class ChoiceBox : Control
    {
        public readonly List<object> Items = new List<object>();
        public event EventHandler SelectedIndexChanged;
        int selected = -1;
        bool hover, menuOpen;
        int lastClosedTick;
        public int SelectedIndex { get { return selected; } set { selected = value; Invalidate(); if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty); } }
        public object SelectedItem { get { return selected >= 0 && selected < Items.Count ? Items[selected] : null; } }
        public ChoiceBox()
        {
            DoubleBuffered = true; TabStop = true; Cursor = Cursors.Hand; AccessibleRole = AccessibleRole.ComboBox;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Opaque, false);
            BackColor = Color.Transparent;
        }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            Theme.PaintParentBackground(this, e);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 3 || ClientSize.Height <= 3) return;
            Theme.ConfigureQuality(e.Graphics);
            float scale = e.Graphics.DpiX / 96f;
            var rect = new RectangleF(1f, 1f, Width - 2.5f, Height - 2.5f);
            Theme.Fill(e.Graphics, rect, 13 * scale, Enabled ? Color.White : Color.FromArgb(241, 244, 248));
            Theme.Line(e.Graphics, rect, 13 * scale, Focused || menuOpen ? Theme.Blue : Enabled && hover ? Theme.HoverBorder : Theme.Border, (Focused || menuOpen ? 1.5f : 1f) * scale);
            var color = Enabled ? Theme.Ink : Theme.Muted;
            TextRenderer.DrawText(e.Graphics, SelectedItem == null ? "请选择" : SelectedItem.ToString(), Font, new Rectangle((int)(12 * scale), 0, Math.Max(8, Width - (int)(34 * scale)), Height), color, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            float x = Width - 15 * scale, y = Height / 2f, dy = (menuOpen ? -2 : 2) * scale;
            using (var pen = new Pen(menuOpen ? Theme.Blue : color, 1.5f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                e.Graphics.DrawLines(pen, new[] { new PointF(x - 4 * scale, y - dy), new PointF(x, y + dy), new PointF(x + 4 * scale, y - dy) });
        }
        void ShowChoices()
        {
            if (!Enabled || menuOpen || Items.Count == 0) return;
            if (unchecked(Environment.TickCount - lastClosedTick) < 180) return;
            Focus();
            float scale = 1f;
            using (var g = CreateGraphics()) scale = g.DpiX / 96f;
            var labels = Items.Select(it => it == null ? "" : it.ToString()).ToArray();
            var listPanel = new ChoiceListPanel(labels, selected, Font, scale, Width);
            var host = new ToolStripControlHost(listPanel) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = listPanel.Size };
            var popup = new ChoicePopup(scale) { Padding = Padding.Empty, Margin = Padding.Empty, AutoSize = false, Size = listPanel.Size };
            popup.Items.Add(host);
            listPanel.ItemChosen += idx =>
            {
                popup.Close(ToolStripDropDownCloseReason.ItemClicked);
                SelectedIndex = idx;
            };
            listPanel.CancelRequested += () => popup.Close(ToolStripDropDownCloseReason.Keyboard);
            menuOpen = true;
            Invalidate();
            popup.Closed += (s, e) =>
            {
                menuOpen = false;
                lastClosedTick = Environment.TickCount;
                Invalidate();
                if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(() => popup.Dispose()));
                else popup.Dispose();
            };

            int gap = Math.Max(4, (int)Math.Round(5 * scale));
            var screenPt = PointToScreen(new Point(0, Height + gap));
            var workArea = Screen.FromControl(this).WorkingArea;
            int popX = screenPt.X;
            int popY = screenPt.Y;
            if (popX + popup.Width > workArea.Right - 6) popX = Math.Max(workArea.Left + 6, workArea.Right - popup.Width - 6);
            if (popY + popup.Height > workArea.Bottom - 6)
            {
                int aboveY = PointToScreen(new Point(0, 0)).Y - popup.Height - gap;
                if (aboveY >= workArea.Top + 6) popY = aboveY;
                else popY = Math.Max(workArea.Top + 6, workArea.Bottom - popup.Height - 6);
            }
            popup.Show(popX, popY);
            listPanel.Focus();
        }
        protected override void OnClick(EventArgs e) { base.OnClick(e); ShowChoices(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override bool IsInputKey(Keys keyData) { return keyData == Keys.Up || keyData == Keys.Down || base.IsInputKey(keyData); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space || (e.Alt && e.KeyCode == Keys.Down)) { ShowChoices(); e.Handled = true; }
            else if (Items.Count > 0 && (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)) { SelectedIndex = Math.Max(0, Math.Min(Items.Count - 1, selected + (e.KeyCode == Keys.Down ? 1 : -1))); e.Handled = true; }
            base.OnKeyDown(e);
        }

        sealed class ChoicePopup : ToolStripDropDown
        {
            [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
            readonly float scale;
            public ChoicePopup(float dpiScale)
            {
                scale = dpiScale;
                DropShadowEnabled = true;
                BackColor = Color.White;
                Renderer = new FlatPopupRenderer();
            }
            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                try { int v = 1; DwmSetWindowAttribute(Handle, 33, ref v, sizeof(int)); } catch { }
            }
            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                if (Width > 4 && Height > 4)
                {
                    using (var path = Theme.Round(new RectangleF(0, 0, Width, Height), 14 * scale))
                        Region = new Region(path);
                }
            }
            sealed class FlatPopupRenderer : ToolStripProfessionalRenderer
            {
                protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }
                protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { }
            }
        }

        sealed class ChoiceListPanel : Control
        {
            readonly string[] items;
            readonly int selectedIndex;
            readonly float scale;
            readonly int rowHeight, padX, padY, maxVisible;
            int hoverIndex = -1;
            int scrollOffset;
            public event Action<int> ItemChosen;
            public event Action CancelRequested;

            public ChoiceListPanel(string[] labels, int current, Font font, float dpiScale, int minWidth)
            {
                items = labels;
                selectedIndex = current;
                hoverIndex = current >= 0 && current < labels.Length ? current : -1;
                scale = dpiScale;
                Font = font;
                DoubleBuffered = true;
                TabStop = true;
                Cursor = Cursors.Hand;
                BackColor = Color.White;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);

                rowHeight = Math.Max(30, (int)Math.Round(36 * scale));
                padX = Math.Max(6, (int)Math.Round(7 * scale));
                padY = Math.Max(6, (int)Math.Round(7 * scale));
                maxVisible = 8;

                int maxTextW = 0;
                using (var bold = new Font(font, FontStyle.Bold))
                {
                    for (int i = 0; i < items.Length; i++)
                    {
                        int tw = TextRenderer.MeasureText(items[i], bold, new Size(int.MaxValue, rowHeight), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
                        if (tw > maxTextW) maxTextW = tw;
                    }
                }
                int extraW = padX * 2 + (int)Math.Round(46 * scale) + (items.Length > maxVisible ? (int)Math.Round(10 * scale) : 0);
                int desiredW = Math.Max(minWidth, Math.Min(Math.Max(minWidth, (int)Math.Round(360 * scale)), maxTextW + extraW));
                int visibleCount = Math.Min(items.Length, maxVisible);
                int desiredH = padY * 2 + visibleCount * rowHeight;
                Size = new Size(desiredW, desiredH);

                if (selectedIndex >= maxVisible)
                    scrollOffset = Math.Min(MaxScroll(), selectedIndex - maxVisible + 1);
            }

            int MaxScroll() { return Math.Max(0, items.Length - maxVisible); }
            void EnsureVisible(int index)
            {
                if (index < 0 || index >= items.Length) return;
                if (index < scrollOffset) scrollOffset = index;
                else if (index >= scrollOffset + maxVisible) scrollOffset = index - maxVisible + 1;
                scrollOffset = Math.Max(0, Math.Min(MaxScroll(), scrollOffset));
            }
            int IndexAt(Point p)
            {
                if (p.X < padX || p.X > Width - padX) return -1;
                int y = p.Y - padY;
                if (y < 0) return -1;
                int idx = scrollOffset + y / rowHeight;
                return idx >= 0 && idx < items.Length && idx < scrollOffset + maxVisible ? idx : -1;
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                Theme.ConfigureQuality(g);
                g.Clear(Color.White);
                Theme.Fill(g, new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 14 * scale, Color.White);
                Theme.Line(g, new RectangleF(0.75f, 0.75f, Width - 2f, Height - 2f), 13.5f * scale, Theme.Border, 1.1f * scale);

                bool hasScroll = items.Length > maxVisible;
                int scrollTrackW = hasScroll ? (int)Math.Round(8 * scale) : 0;
                int itemW = Width - padX * 2 - scrollTrackW;
                int visibleCount = Math.Min(items.Length, maxVisible);

                using (var boldFont = new Font(Font, FontStyle.Bold))
                {
                    for (int row = 0; row < visibleCount; row++)
                    {
                        int idx = scrollOffset + row;
                        if (idx >= items.Length) break;
                        bool isSel = idx == selectedIndex;
                        bool isHover = idx == hoverIndex;
                        var itemRect = new RectangleF(padX, padY + row * rowHeight + 1.5f * scale, itemW, rowHeight - 3f * scale);
                        if (isSel)
                            Theme.Fill(g, itemRect, 10 * scale, isHover ? Color.FromArgb(222, 234, 255) : Color.FromArgb(234, 242, 255));
                        else if (isHover)
                            Theme.Fill(g, itemRect, 10 * scale, Color.FromArgb(242, 246, 252));

                        int textLeft = padX + (int)Math.Round(11 * scale);
                        int checkReserve = (int)Math.Round(28 * scale);
                        var textRect = new Rectangle(textLeft, padY + row * rowHeight, Math.Max(12, itemW - (textLeft - padX) - checkReserve), rowHeight);
                        TextRenderer.DrawText(g, items[idx], isSel ? boldFont : Font, textRect, isSel ? Theme.Blue : Theme.Ink, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

                        if (isSel)
                        {
                            float cx = padX + itemW - 15 * scale;
                            float cy = padY + row * rowHeight + rowHeight / 2f;
                            using (var pen = new Pen(Theme.Blue, 2f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                                g.DrawLines(pen, new[] { new PointF(cx - 4.2f * scale, cy + 0.2f * scale), new PointF(cx - 1.1f * scale, cy + 3.4f * scale), new PointF(cx + 4.8f * scale, cy - 3.2f * scale) });
                        }
                    }
                }

                if (hasScroll)
                {
                    float trackX = Width - padX - 4.5f * scale;
                    float trackY = padY + 4 * scale;
                    float trackH = Height - (padY + 4 * scale) * 2;
                    float thumbH = Math.Max(22 * scale, trackH * visibleCount / items.Length);
                    float ratio = MaxScroll() > 0 ? (float)scrollOffset / MaxScroll() : 0f;
                    float thumbY = trackY + (trackH - thumbH) * ratio;
                    Theme.Fill(g, new RectangleF(trackX, thumbY, 4 * scale, thumbH), 2 * scale, Color.FromArgb(196, 208, 224));
                }
            }
            protected override void OnMouseMove(MouseEventArgs e)
            {
                int idx = IndexAt(e.Location);
                if (idx != hoverIndex) { hoverIndex = idx; Invalidate(); }
                base.OnMouseMove(e);
            }
            protected override void OnMouseLeave(EventArgs e)
            {
                if (hoverIndex != -1) { hoverIndex = -1; Invalidate(); }
                base.OnMouseLeave(e);
            }
            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    int idx = IndexAt(e.Location);
                    if (idx >= 0 && ItemChosen != null) ItemChosen(idx);
                }
                base.OnMouseUp(e);
            }
            protected override void OnMouseWheel(MouseEventArgs e)
            {
                if (items.Length > maxVisible)
                {
                    int delta = e.Delta > 0 ? -1 : 1;
                    int next = Math.Max(0, Math.Min(MaxScroll(), scrollOffset + delta));
                    if (next != scrollOffset)
                    {
                        scrollOffset = next;
                        hoverIndex = IndexAt(PointToClient(Cursor.Position));
                        Invalidate();
                    }
                }
                base.OnMouseWheel(e);
            }
            protected override bool IsInputKey(Keys keyData)
            {
                return keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.Enter || keyData == Keys.Escape || keyData == Keys.Space || base.IsInputKey(keyData);
            }
            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Down && items.Length > 0)
                {
                    hoverIndex = hoverIndex < 0 ? 0 : Math.Min(items.Length - 1, hoverIndex + 1);
                    EnsureVisible(hoverIndex);
                    Invalidate();
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Up && items.Length > 0)
                {
                    hoverIndex = hoverIndex < 0 ? items.Length - 1 : Math.Max(0, hoverIndex - 1);
                    EnsureVisible(hoverIndex);
                    Invalidate();
                    e.Handled = true;
                }
                else if ((e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) && hoverIndex >= 0)
                {
                    if (ItemChosen != null) ItemChosen(hoverIndex);
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    if (CancelRequested != null) CancelRequested();
                    e.Handled = true;
                }
                base.OnKeyDown(e);
            }
        }
    }

    sealed partial class MainForm : Form
    {
        static readonly Color Ink = Theme.Ink, Muted = Theme.Muted, Blue = Theme.Blue;
        readonly Engine engine;
        readonly string settingsFile;
        string sessionFile;
        readonly bool diagnostics;
        TextBox url, folder, proxy, log;
        Label mediaTitle, mediaMeta, status, detail, percent, cookieLabel, modeHint;
        Button parse, download, cancel, browse, cookiesButton, clearCookies, clearLink, loginButton, pasteButton;
        MediaGlyph glyph;
        readonly Settings preferences=new Settings();
        bool applyingPreferences;
        CheckBox bypassDomestic;
        ChoiceBox quality, mode, videoCodec;
        Meter meter;
        Panel network;
        MediaInfo media;
        CancellationTokenSource operation;
        Task activeTask;
        string[] cookieFiles = new string[0];
        string completedFile = "";
        bool busy, closePending, forceExit;
        readonly List<Control> editable = new List<Control>();

        public MainForm(string[] args)
        {
            diagnostics = args.Length > 0 && (args[0] == "--screenshot" || args[0] == "--smoke-test");
            engine = new Engine(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools"));
            settingsFile = AppPaths.SettingsFile;
            sessionFile = AppPaths.SessionFile;
            BuildInterface();
            LoadSettings(); ResetMedia();
            InitializeTaskUpdates();
            if(diagnostics)proxy.Text="";
            Shown += (s, e) => { try { engine.Check(); } catch (Exception ex) { SetError(ex.Message); } url.Focus(); if (!diagnostics) BeginInvoke(new Action(TryRestoreSession)); };
            FormClosing += HandleClosing;
            if (args.Length == 2 && args[0] == "--screenshot")
            {
                Shown += (s, e) => BeginInvoke(new Action(() =>
                {
                    using (var bitmap = new Bitmap(Width, Height)) { DrawToBitmap(bitmap, new Rectangle(Point.Empty, Size)); bitmap.Save(args[1]); }
                    if(Icon==null)throw new InvalidOperationException("Application icon missing");
                    using(var bitmap=Icon.ToBitmap()){bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"build","taskbar-icon-preview.png"));}
                    using(var help=CreateNetworkHelp())
                    {
                        help.Show(this);
                        using(var bitmap=new Bitmap(help.Width,help.Height)){help.DrawToBitmap(bitmap,new Rectangle(Point.Empty,help.Size));bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"build","network-help-preview.png"));}
                        ((Button)help.Controls.Find("CookieHelpTab",false)[0]).PerformClick();
                        using(var bitmap=new Bitmap(help.Width,help.Height)){help.DrawToBitmap(bitmap,new Rectangle(Point.Empty,help.Size));bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"build","cookie-help-preview.png"));}
                        ((Button)help.Controls.Find("BrowserHelpTab",false)[0]).PerformClick();
                        using(var bitmap=new Bitmap(help.Width,help.Height)){help.DrawToBitmap(bitmap,new Rectangle(Point.Empty,help.Size));bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"build","browser-help-preview.png"));}
                        help.Close();
                    }
                    using(var help=CreateUsageHelp())
                    {
                        help.Show(this);
                        using(var bitmap=new Bitmap(help.Width,help.Height)){help.DrawToBitmap(bitmap,new Rectangle(Point.Empty,help.Size));bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"build","usage-help-preview.png"));}
                        help.Close();
                    }
                    Close();
                }));
            }
            if (args.Length == 2 && args[0] == "--smoke-test")
            {
                Shown += async (s, e) =>
                {
                    string report = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-output", "ui-smoke-result.txt");
                    try
                    {
                        // Inspect the first layout before the resize tests can correct it.
                        ValidateInterfaceLayout();
                        ValidateButtonBackgrounds();
                        folder.Text = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-output", "ui-" + Guid.NewGuid().ToString("N"));
                        Size initialSize=ClientSize;
                        foreach(var size in new[]{new Size(760,480),new Size(1180,520),new Size(840,650),new Size(900,900),new Size(1180,748),new Size(900,680)})
                        {
                            ClientSize=new Size(S(size.Width),S(size.Height));
                            PerformLayout();
                            ValidateInterfaceLayout();
                        }
                        ClientSize=initialSize;
                        ValidateInterfaceLayout();
                        await CheckMinimizeRestore();
                        ValidateButtonBackgrounds();
                        CheckGalleryControls();
                        await CheckAuthorDialog();
                        CheckLinkDrop(args[1]);
                        url.Text = "invalid link"; parse.PerformClick(); await activeTask;
                        if(status.Text!="未能完成"||!parse.Enabled||cancel.Enabled)throw new Exception("Invalid link UI recovery failed");
                        url.Text = args[1];
                        if(!HandleShortcut(Keys.Control|Keys.Enter))throw new Exception("Missing parse shortcut");
                        await activeTask;
                        if (media == null || !download.Enabled || quality.Items.Count < 2) throw new Exception("UI parse failed: " + detail.Text);
                        mode.SelectedIndex=2;
                        if(quality.Enabled||videoCodec.Enabled||!download.Enabled)throw new Exception("Audio mode did not update controls");
                        mode.SelectedIndex=0;
                        if(!quality.Enabled||!videoCodec.Enabled)throw new Exception("Video mode did not restore quality/codec selection");
                        download.PerformClick(); await activeTask;
                        if (status.Text != "下载完成" || !File.Exists(completedFile) || !download.Enabled || cancel.Enabled) throw new Exception("UI download failed: " + detail.Text);
                        foreach(int codecIndex in new[]{1,2})
                        {
                            videoCodec.SelectedIndex=codecIndex;download.PerformClick();await activeTask;
                            string expected=codecIndex==1?"[H264].mp4":"[H265].mp4";
                            if(status.Text!="下载完成"||!completedFile.EndsWith(expected)||!File.Exists(completedFile)||meter.Value!=100)throw new Exception("Codec selection was not applied to batch download: "+detail.Text);
                        }
                        videoCodec.SelectedIndex = 3;
                        download.PerformClick(); await activeTask;
                        if(status.Text!="下载完成"||!Path.GetFileName(completedFile).StartsWith("[MP4 快速]")||!File.Exists(completedFile)) throw new Exception("Quick MP4 selection failed: "+jobs[0].Snapshot().Message);
                        videoCodec.SelectedIndex = 4;
                        download.PerformClick(); await activeTask;
                        if(!jobs[0].Snapshot().Message.Contains("AV1 · MP4 转码")) throw new Exception("Missing AV1 guidance did not appear");
                        videoCodec.SelectedIndex = 5;
                        download.PerformClick(); await activeTask;
                        if(status.Text!="下载完成"||!completedFile.EndsWith("[AV1].mp4")||!File.Exists(completedFile)) throw new Exception("AV1 conversion selection failed: "+jobs[0].Snapshot().Message);
                        mode.SelectedIndex = 3;
                        download.PerformClick(); await activeTask;
                        if(videoCodec.Enabled||status.Text!="下载完成"||!completedFile.EndsWith(".m4a")||!File.Exists(completedFile)) throw new Exception("AAC/M4A selection failed: "+jobs[0].Snapshot().Message);
                        mode.SelectedIndex = 0;
                        using (var bitmap = new Bitmap(Width, Height)) { DrawToBitmap(bitmap, new Rectangle(Point.Empty, Size)); bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "build", "download-preview.png")); }
                        videoCodec.SelectedIndex=0;
                        ClientSize=new Size(S(900),S(680));
                        Navigate("home");
                        using (var bitmap = new Bitmap(Width, Height)) { DrawToBitmap(bitmap, new Rectangle(Point.Empty, Size)); bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "build", "compact-preview.png")); }
                        settingsNav.PerformClick();
                        if(!settingsNav.Selected || !proxy.Focused || !body.RectangleToScreen(body.ClientRectangle).Contains(proxy.RectangleToScreen(proxy.ClientRectangle)))throw new Exception("Settings navigation did not focus the visible proxy input");
                        using (var bitmap = new Bitmap(Width, Height)) { DrawToBitmap(bitmap, new Rectangle(Point.Empty, Size)); bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "build", "settings-preview.png")); }
                        taskNav.PerformClick();
                        if(!taskNav.Selected)throw new Exception("Task navigation failed");
                        await RunBatchSmoke(new Uri(args[1]).GetLeftPart(UriPartial.Authority));
                        await CheckAuthorizationLifecycle();
                        File.WriteAllText(report, "PASS: initial layout and transparent backgrounds, zero-size painting and minimize/restore; author selection, filtering, pagination, format controls and resizing; single and batch download, H.264/H.265/AV1 conversion, MP4 remux, AV1 fallback guidance, M4A extraction, task dialog, aggregate progress, cancellation and wide/compact layout");
                    }
                    catch (Exception ex) { File.WriteAllText(report, ex.ToString()); Environment.ExitCode = 1; }
                    finally { Close(); }
                };
            }
        }
        async Task CheckMinimizeRestore()
        {
            // A transparent child may ask its collapsed parent to paint with a nonempty clip.
            using(var bitmap=new Bitmap(80,40))
            using(var graphics=Graphics.FromImage(bitmap))
            using(var paint=new PaintEventArgs(graphics,new Rectangle(Point.Empty,bitmap.Size)))
            {
                foreach(var control in new Control[]{new MeshPanel(),new Meter{Value=50},new WorkflowStrip(),
                    new MediaGlyph(),new SoftButton{Symbol="link"},new LinkSculpture()})
                using(control)
                {
                    var method=control.GetType().GetMethod(control is MeshPanel?"OnPaintBackground":"OnPaint",
                        System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
                    foreach(var size in new[]{Size.Empty,new Size(0,40),new Size(80,0),new Size(1,1),bitmap.Size})
                    {
                        control.ClientSize=size;
                        method.Invoke(control,new object[]{paint});
                    }
                }
            }
            var original=ClientSize;
            for(int i=0;i<2;i++)
            {
                WindowState=FormWindowState.Minimized;
                await Task.Delay(350);
                if(WindowState!=FormWindowState.Minimized)throw new Exception("Window did not minimize");
                SendMessage(Handle,0x112,(IntPtr)0xF120,IntPtr.Zero); // WM_SYSCOMMAND / SC_RESTORE
                await Task.Yield();
                if(WindowState!=FormWindowState.Normal || ClientSize!=original)throw new Exception("Window did not restore its size");
                Refresh();
                ValidateInterfaceLayout();
            }
            using(var bitmap=new Bitmap(surface.Width,surface.Height))
            {
                surface.DrawToBitmap(bitmap,surface.ClientRectangle);
                for(int y=4;y<bitmap.Height;y+=13)
                for(int x=0;x<bitmap.Width;x++)
                    if(bitmap.GetPixel(x,y).ToArgb()==Color.Red.ToArgb())throw new Exception("Paint error marker after restoring window");
            }
        }
        void CheckGalleryControls()
        {
            var sample=new BatchJob(1,"https://www.douyin.com/note/101");
            sample.Parsed(MediaInfo.FromJson("{\"id\":\"101\",\"title\":\"图集测试\",\"formats\":[],\"_linkharbor_assets\":[{\"kind\":\"image\",\"index\":1,\"url\":\"https://p.douyinpic.com/image\"},{\"kind\":\"live_video\",\"index\":1,\"url\":\"https://v.douyinvod.com/live\"}]}",
                sample.Snapshot().Url,true));
            jobs.Add(sample);RefreshMediaSummary();RefreshSelection();
            if(!download.Enabled || quality.Enabled || videoCodec.Enabled || !mediaMeta.Text.Contains("图文 · 2 项") || !mediaMeta.Text.Contains("实况"))
                throw new Exception("Gallery default controls");
            mode.SelectedIndex=1;
            if(download.Enabled)throw new Exception("Audio action enabled without a soundtrack");
            sample.Media.HasAudio=true;RefreshMediaSummary();mode.SelectedIndex=2;RefreshSelection();
            if(!download.Enabled || videoCodec.Enabled || !mediaMeta.Text.Contains("配乐"))throw new Exception("Gallery audio selection");
            ClearBatch();mode.SelectedIndex=0;RefreshSelection();
        }
        void CheckLinkDrop(string address)
        {
            Directory.CreateDirectory(folder.Text);
            string list=Path.Combine(folder.Text,"links.txt"),jar=Path.Combine(folder.Text,"fixture-cookies.txt");
            File.WriteAllText(list,address);
            File.WriteAllText(jar,"# Netscape HTTP Cookie File\r\nexample.test\tFALSE\t/\tFALSE\t0\tfixture\tTEST_ONLY\r\n");
            var files=new DataObject(DataFormats.FileDrop,new[]{list,jar});
            var drop=new DragEventArgs(files,0,0,0,DragDropEffects.Copy,DragDropEffects.None);
            LinkDrop(url,drop);
            if(drop.Effect!=DragDropEffects.Copy || url.Text!=address || !cookieFiles.SequenceEqual(new[]{jar}) ||
                !clearLink.Enabled || !clearCookies.Enabled)throw new Exception("Link/Cookie file drop was not routed correctly");
            var text=new DataObject(DataFormats.UnicodeText,address);
            LinkDrop(inputCard,new DragEventArgs(text,0,0,0,DragDropEffects.Copy,DragDropEffects.None));
            if(url.Lines.Length!=2 || CountLinks(url.Text)!=1 || CountLinks("invalid link")!=0)
                throw new Exception("Append, valid link count or deduplication failed");
            clearCookies.PerformClick();
            if(clearCookies.Text!="确认清除？" || cookieFiles.Length!=1)throw new Exception("First click cleared cookie bindings");
            clearCookies.PerformClick();clearLink.PerformClick();
            if(clearCookies.Enabled || clearLink.Enabled || !File.Exists(jar))throw new Exception("Clear actions did not restore empty state");
        }
        async Task CheckAuthorizationLifecycle()
        {
            using(var window=new MainForm(new[]{"--smoke-test"}))
            {
                window.Show(this);
                var loginButton=window.network.Controls.OfType<Button>().Single(b=>b.Text=="网页登录授权");
                var finished=new TaskCompletionSource<bool>();
                window.AppendLog("已有下载记录");
                window.StartOperation(token=>finished.Task,isAuthorization:true);
                var authorization=window.activeTask;
                bool reentered=false;
                window.StartOperation(token=>{reentered=true;return Task.FromResult(true);});
                window.StartOperation(token=>{reentered=true;return Task.FromResult(true);},isAuthorization:true);
                if(reentered || authorization!=window.activeTask || !window.busy || window.parse.Enabled ||
                    window.download.Enabled || loginButton.Enabled || window.cancel.Enabled || !window.log.Text.Contains("已有下载记录"))
                    throw new Exception("Login must exclude other operations and preserve the download log");
                finished.SetResult(true);
                await authorization;
                if(window.busy || !window.parse.Enabled || !loginButton.Enabled)throw new Exception("Login did not release the UI");

                var saved=new TaskCompletionSource<bool>();
                window.StartOperation(token=>saved.Task,isAuthorization:true);
                window.Close();
                if(window.IsDisposed || !window.closePending || !window.busy)throw new Exception("Close interrupted pending login save");
                saved.SetResult(true);
                await window.activeTask;
                if(!window.IsDisposed)throw new Exception("Pending close did not finish after login save");
            }
        }
        void LoadSettings()
        {
            Settings settings = new Settings();
            try { settings = Settings.Read(settingsFile); } catch (Exception ex) { AppendLog("设置读取失败：" + ex.Message); }
            folder.Text = !String.IsNullOrWhiteSpace(settings.Folder) && Path.IsPathRooted(settings.Folder) ? settings.Folder : new Settings().Folder; proxy.Text = settings.Proxy ?? "";
            bypassDomestic.Checked = settings.BypassProxyForDomestic;
            bypassDomestic.CheckedChanged += (sender, args) => SaveSettings();
            if (!diagnostics)
            {
                preferences.PreferredMode=settings.PreferredMode;
                preferences.PreferredVideoCodec=settings.PreferredVideoCodec;
                preferences.CloseToTray=settings.CloseToTray;
                preferences.SessionDirectory=settings.SessionDirectory??"";
                preferences.MaxConcurrency=settings.MaxConcurrency;
                preferences.NotifySound=settings.NotifySound;
                preferences.NotifySoundStyle=settings.NotifySoundStyle;
                preferences.NotifySoundVolume=settings.NotifySoundVolume;
                sessionFile=AppPaths.ResolveSessionFile(preferences.SessionDirectory);
                ApplyFormatPreferences(true);
                ShowCookieBindings(settings.BoundCookieFiles());
            }
        }
        void ApplyFormatPreferences(bool hasVideo)
        {
            applyingPreferences=true;
            try
            {
                mode.SelectedIndex=preferences.ModeFor(hasVideo);
                videoCodec.SelectedIndex=preferences.PreferredVideoCodec;
            }
            finally{applyingPreferences=false;}
        }
        void FormatChanged(bool codec)
        {
            RefreshSelection();
            if(applyingPreferences || diagnostics)return;
            if(codec)preferences.PreferredVideoCodec=videoCodec.SelectedIndex;
            else preferences.PreferredMode=mode.SelectedIndex;
            try {Settings.Update(settingsFile,s=>{
                if(codec)s.PreferredVideoCodec=preferences.PreferredVideoCodec;
                else s.PreferredMode=preferences.PreferredMode;
            });}catch(Exception ex){AppendLog("格式偏好保存失败："+ex.Message);}
        }
        void SaveSettings()
        {
            if (diagnostics) return;
            try
            {
                // Keep proxy credentials in memory.
                Uri u; string safeProxy = Uri.TryCreate(proxy.Text.Trim(), UriKind.Absolute, out u) && String.IsNullOrEmpty(u.UserInfo) ? proxy.Text.Trim() : "";
                Settings.Update(settingsFile, s => { s.Folder = folder.Text; s.Proxy = safeProxy; s.BypassProxyForDomestic=bypassDomestic.Checked; s.CloseToTray=preferences.CloseToTray; s.SessionDirectory=preferences.SessionDirectory; s.MaxConcurrency=preferences.MaxConcurrency; s.NotifySound=preferences.NotifySound; s.NotifySoundStyle=preferences.NotifySoundStyle; s.NotifySoundVolume=preferences.NotifySoundVolume; });
            }
            catch (Exception ex) { AppendLog("设置未能保存：" + ex.Message); }
        }
        void ResetMedia() { mediaTitle.Text = "等待解析视频"; mediaMeta.Text = "输入一个或多个链接，点击按钮开始解析。"; quality.Items.Clear(); quality.Items.Add(new Quality { Label = "解析后选择画质" }); quality.SelectedIndex = 0; RefreshSelection(); }
        void RefreshSelection()
        {
            clearLink.Enabled=(!busy && (url.TextLength>0 || jobs.Count>0)) || (busy && batchPhase=="download" && url.TextLength>0);
            clearCookies.Enabled=!busy && cookieFiles.Length>0;
            RefreshPlayback();
            bool deferred=jobs.Any(j=>j.DeferredParse && j.Media==null && j.Snapshot().State!=JobState.Duplicate);
            mode.Enabled = !busy && (media!=null || authorFolder!=null || deferred || sessionRestored);
            quality.Enabled = mode.Enabled && mode.SelectedIndex==0 && (deferred || jobs.Any(j=>j.Media!=null&&j.Media.HasVideo&&j.Snapshot().State!=JobState.Duplicate));
            videoCodec.Enabled=quality.Enabled;
            download.Enabled = !busy && (deferred || jobs.Any(j=>j.Media!=null && j.Snapshot().State!=JobState.Duplicate &&
                (mode.SelectedIndex==0?(j.Media.HasVideo||j.Media.HasImages):j.Media.HasAudio)));
            var audioHints = new[]{"保留原音频编码，避免再次压缩", "转换为 MP3，方便在更多设备播放", "优先直接提取 AAC 音轨，其他音轨转为 AAC"};
            var videoHints = new[]{"原始编码：不转码，合并为 MKV，单文件保留原格式", "转为 H.264 + AAC / MP4，兼容性较好", "转为 H.265 + AAC / MP4，需要播放器支持", "直接封装源 H.264 和 AAC，保留画质与音质", "下载源站已有的 AV1，封装为 MP4", "转为 AV1 + AAC / MP4，软件转码可能较慢"};
            modeHint.Text = mode.SelectedIndex!=0?audioHints[mode.SelectedIndex-1]:media!=null && media.HasImages && !quality.Enabled?"保存原图与实况短片，可用配乐可切换到音频模式":videoHints[videoCodec.SelectedIndex];
        }
        void SetStatus(string title, string message) { status.Text = title; status.ForeColor = Ink; detail.Text = message; UpdateWorkflow(title); }
        void SetError(string message) { status.Text = "未能完成"; UpdateWorkflow("未能完成"); status.ForeColor = Color.FromArgb(180, 61, 50); detail.Text = message; AppendLog(message); }
        void AppendLog(string line)
        {
            if (String.IsNullOrWhiteSpace(line)) return;
            if (log.TextLength > 100000) log.Text = log.Text.Substring(log.TextLength - 60000);
            string separator = log.TextLength == 0 ? "" : Environment.NewLine + Environment.NewLine;
            log.AppendText(separator + line.Trim('\r','\n'));
        }
        void OnUi(Action action) { if (IsDisposed || !IsHandleCreated) return; try { BeginInvoke(new Action(() => { if (!IsDisposed) action(); })); } catch (InvalidOperationException) { } }
        void StartOperation(Func<CancellationToken, Task> action, bool isAuthorization=false)
        {
            if (busy) return;
            activeTask = Perform(action,isAuthorization);
        }
        async Task Perform(Func<CancellationToken, Task> action,bool isAuthorization)
        {
            busy = true;
            operation = isAuthorization ? null : new CancellationTokenSource();
            foreach (var c in editable) c.Enabled = false;
            download.Enabled = false; cancel.Enabled = !isAuthorization;
            RefreshPlayback();
            if(isAuthorization)loginButton.Text="等待登录…";
            try
            {
                if(!isAuthorization)
                {
                    // Each operation updates only the tasks and progress it owns.
                    engine.Check(); SaveSettings();
                }
                await action(isAuthorization ? CancellationToken.None : operation.Token);
            }
            catch (OperationCanceledException) { SetStatus("任务已取消", "已完成的文件保留；未完成的任务可重新开始下载。"); }
            catch (Exception ex) { SetError(ex.Message); percent.Text = "—"; }
            finally
            {
                busy = false;
                if(operation!=null)operation.Dispose();
                operation = null;
                foreach (var c in editable) c.Enabled = true;
                if(isAuthorization){loginButton.Text="网页登录授权";ShowCookieBindings(cookieFiles);}
                cancel.Enabled = false; RefreshSelection();RefreshTaskDialog();
                if (closePending) Close();
            }
        }
        static string SizeText(double bytes) { return bytes >= 1073741824 ? (bytes / 1073741824).ToString("0.00") + " GB" : bytes >= 1048576 ? (bytes / 1048576).ToString("0.0") + " MB" : bytes >= 1024 ? (bytes / 1024).ToString("0.0") + " KB" : Math.Max(0, bytes).ToString("0") + " B"; }
        static string Failure(string error)
        {
            string lower = error.ToLowerInvariant();
            if (lower.Contains("sign in") || lower.Contains("login") || lower.Contains("cookies") || lower.Contains("not available to everyone") || lower.Contains("certain audiences")) return "网站要求登录或年龄/访问验证。可在“网络与登录”绑定该站点的有效 Cookie 文件后重试；详细原因见任务日志。";
            if (lower.Contains("timed out") || lower.Contains("unable to download") || lower.Contains("connection") || lower.Contains("proxy")) return "无法连接视频网站。请检查网络，或在“网络与登录”填写可用代理后重试。详情见任务日志。";
            if (lower.Contains("unsupported url")) return "暂不支持这个链接，请确认它是视频页面或可访问的媒体直链。";
            if (lower.Contains("requested format")) return "所选格式当前不可用，请重新解析或选择另一种下载内容。";
            if (lower.Contains("drm")) return "该内容受到 DRM 保护，无法下载。";
            var lines = error.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            string last = lines.LastOrDefault(l => l.Contains("ERROR:")) ?? lines.LastOrDefault() ?? "请查看任务日志。";
            return last.Length > 260 ? last.Substring(0, 260) + "…（完整信息见日志）" : last;
        }
        void CancelOperation() { if (operation == null) return; cancel.Enabled = false; SetStatus("正在取消…", "正在停止下载及相关处理进程。"); var source = operation; Task.Run(() => { try { source.Cancel(); } catch (ObjectDisposedException) { } }); }
        void HandleClosing(object sender, FormClosingEventArgs e)
        {
            if (!diagnostics && !forceExit && preferences.CloseToTray && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            if (!busy) { SaveSettings(); return; }
            e.Cancel = true;
            if (closePending) return;
            if(operation==null)
            {
                closePending=true;
                SetStatus("授权结束后退出","请关闭登录浏览器窗口。拾链将在授权信息保存完毕后自动退出。");
                return;
            }
            if (MessageBox.Show(this, "当前任务还未完成。保存进度并退出？（下次打开拾链可继续下载）", "退出拾链", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) { SaveSession(); closePending = true; CancelOperation(); }
        }
    }
}
