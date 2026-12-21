using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LinkHarbor
{
    sealed class PillBadge : Control
    {
        public Color FillColor = Color.FromArgb(232, 240, 255);
        public Color TextColor = Theme.Blue;
        public PillBadge()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 2 || ClientSize.Height <= 2) return;
            Theme.ConfigureQuality(e.Graphics);
            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Theme.Fill(e.Graphics, rect, Height / 2f, FillColor);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, TextColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    sealed class AuthorDialog : Form
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        internal static readonly int[] Heights = { 0, 2160, 1440, 1080, 720, 480 };
        static readonly Regex BracketId = new Regex(@"\[([A-Za-z0-9_-]{3,})\]");
        readonly List<AuthorWorkItem> items = new List<AuthorWorkItem>();
        readonly Dictionary<string, AuthorWorkItem> known = new Dictionary<string, AuthorWorkItem>(StringComparer.Ordinal);
        readonly HashSet<string> selected = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> downloadedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        readonly Label heading = new Label(), count = new Label(), notice = new Label(), emptyHint = new Label();
        readonly PillBadge platformBadge = new PillBadge();
        readonly Card toolbarCard = new Card { Radius = 18, FillColor = Color.White };
        readonly Card searchFrame = new Card { Radius = 12, FillColor = Color.FromArgb(247, 250, 252), InteractiveBorder = true };
        readonly TextBox search = new TextBox();
        readonly SoftButton clearSearch = new SoftButton { Text = "清除" };
        readonly ChoiceBox filter = new ChoiceBox(), sort = new ChoiceBox(), mode = new ChoiceBox(), quality = new ChoiceBox(), codec = new ChoiceBox();
        readonly Card listCard = new Card { Radius = 20, FillColor = Color.White };
        readonly DataGridView grid = new DataGridView();
        readonly Panel listDivider = new Panel { BackColor = Theme.Border };
        readonly SoftButton more = new SoftButton(), loadAll = new SoftButton(), all = new SoftButton(), selectNew = new SoftButton(), invert = new SoftButton(), clear = new SoftButton(), start = new SoftButton(), cancel = new SoftButton();
        readonly CheckBox subfolder = new CheckBox();
        readonly Card actionCard = new Card { Radius = 20, FillColor = Color.White };
        readonly Label[] formatLabels = { new Label(), new Label(), new Label() };

        readonly Func<int, CancellationToken, Task<AuthorCatalog>> fetchMore;
        readonly CancellationTokenSource lifetime;
        readonly string baseFolder, platformName;
        readonly float scale;
        readonly Font smallFont, boldFont;
        string authorName;
        int limit = 120;
        bool loading, hasMore;

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
                return parameters;
            }
        }

        public AuthorDialog(AuthorCatalog catalog, ChoiceBox mainMode, ChoiceBox mainCodec, int height, float dpiScale,
            Font font, Font titleFont, Func<int, CancellationToken, Task<AuthorCatalog>> fetch, CancellationToken token, string saveFolder = "")
        {
            Text = "拾链 · 选择作者作品";
            Font = font;
            smallFont = new Font(font.FontFamily, Math.Max(8f, font.Size - 0.5f), FontStyle.Regular);
            boldFont = new Font(font.FontFamily, font.Size, FontStyle.Bold);
            BackColor = Theme.Surface;
            ForeColor = Theme.Ink;
            scale = dpiScale;
            fetchMore = fetch;
            baseFolder = saveFolder ?? "";
            platformName = catalog.Platform ?? "";
            authorName = String.IsNullOrWhiteSpace(catalog.AuthorName) ? "作者" : catalog.AuthorName.Trim();
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(S(980), S(650));
            MinimumSize = SizeFromClientSize(new Size(S(760), S(500)));

            heading.Font = titleFont;
            heading.Text = String.IsNullOrWhiteSpace(catalog.AuthorName) ? "作者作品" : catalog.AuthorName.Trim();
            heading.AutoEllipsis = true;
            heading.TextAlign = ContentAlignment.MiddleLeft;
            heading.BackColor = Color.Transparent;

            platformBadge.Text = String.IsNullOrWhiteSpace(catalog.Platform) ? "作者主页" : catalog.Platform;
            platformBadge.Font = new Font(font.FontFamily, Math.Max(8f, font.Size - 0.5f), FontStyle.Bold);

            count.Font = boldFont;
            count.ForeColor = Theme.Blue;
            count.TextAlign = ContentAlignment.MiddleRight;
            count.BackColor = Color.Transparent;

            notice.Font = smallFont;
            notice.ForeColor = Color.FromArgb(148, 86, 18);
            notice.BackColor = Color.FromArgb(255, 247, 232);
            notice.TextAlign = ContentAlignment.MiddleLeft;
            notice.Padding = new Padding(S(10), 0, S(10), 0);
            notice.AutoEllipsis = true;
            notice.Visible = false;

            search.BorderStyle = BorderStyle.None;
            search.BackColor = searchFrame.FillColor;
            search.ForeColor = Theme.Ink;
            search.Font = font;
            search.AccessibleName = "搜索作品标题";
            search.HandleCreated += (s, e) => SendMessage(search.Handle, 0x1501, (IntPtr)1, "按标题关键词筛选作品…");
            searchFrame.Controls.Add(search);
            clearSearch.Font = smallFont;
            clearSearch.Visible = false;
            clearSearch.Click += (s, e) => { search.Clear(); search.Focus(); };
            searchFrame.Controls.Add(clearSearch);
            searchFrame.Resize += (s, e) => LayoutSearchBox();

            filter.Font = font;
            filter.Items.AddRange(new object[] { "全部类型", "视频", "图文", "Shorts", "仅未下载", "仅已下载" });
            filter.SelectedIndex = 0;
            filter.AccessibleName = "作品类型";

            sort.Font = font;
            sort.Items.AddRange(new object[] { "序号：正序", "序号：倒序", "日期：最新优先", "日期：最早优先", "类型：视频优先", "类型：图文优先" });
            sort.SelectedIndex = 0;
            sort.AccessibleName = "排序方式";

            more.Text = "加载更多";
            more.Font = font;
            loadAll.Text = "加载全部";
            loadAll.Font = font;

            toolbarCard.Controls.AddRange(new Control[] { searchFrame, filter, sort, more, loadAll });

            ConfigureGrid();
            emptyHint.Text = "没有匹配当前筛选条件的作品";
            emptyHint.Font = font;
            emptyHint.ForeColor = Theme.Muted;
            emptyHint.BackColor = Color.White;
            emptyHint.TextAlign = ContentAlignment.MiddleCenter;
            emptyHint.Visible = false;

            all.Text = "全选当前可见"; all.Font = smallFont;
            selectNew.Text = "仅选未下载"; selectNew.Font = smallFont;
            invert.Text = "反选"; invert.Font = smallFont;
            clear.Text = "清空选择"; clear.Font = smallFont;
            subfolder.Text = "按作者名新建子文件夹";
            subfolder.Font = font;
            subfolder.ForeColor = Theme.Ink;
            subfolder.BackColor = Color.Transparent;
            subfolder.Checked = true;
            subfolder.AutoSize = false;
            subfolder.TextAlign = ContentAlignment.MiddleLeft;

            listCard.Controls.AddRange(new Control[] { grid, emptyHint, listDivider, all, selectNew, invert, clear, subfolder });

            mode.Font = font; quality.Font = font; codec.Font = font;
            mode.Items.AddRange(mainMode.Items);
            codec.Items.AddRange(mainCodec.Items);
            foreach (int h in Heights) quality.Items.Add(new Quality { Label = h == 0 ? "最佳可用画质" : "最高 " + h + "p", Height = h });
            mode.SelectedIndex = Math.Max(0, mainMode.SelectedIndex);
            codec.SelectedIndex = Math.Max(0, mainCodec.SelectedIndex);
            quality.SelectedIndex = Math.Max(0, Array.IndexOf(Heights, height));

            var choices = new[] { mode, quality, codec };
            var labels = new[] { "下载内容", "最高画质", "视频编码" };
            for (int i = 0; i < labels.Length; i++)
            {
                formatLabels[i].Text = labels[i];
                formatLabels[i].Font = smallFont;
                formatLabels[i].ForeColor = Theme.Muted;
                formatLabels[i].BackColor = Color.Transparent;
                formatLabels[i].TextAlign = ContentAlignment.BottomLeft;
                choices[i].AccessibleName = labels[i];
            }

            cancel.Text = "取消";
            cancel.Font = font;
            cancel.DialogResult = DialogResult.Cancel;
            CancelButton = cancel;

            start.Primary = true;
            start.Symbol = "download";
            start.Font = boldFont;

            actionCard.Controls.AddRange(formatLabels);
            actionCard.Controls.AddRange(new Control[] { mode, quality, codec, cancel, start });

            Controls.AddRange(new Control[] { heading, platformBadge, count, notice, toolbarCard, listCard, actionCard });

            search.TextChanged += (s, e) => { clearSearch.Visible = search.TextLength > 0; LayoutSearchBox(); RenderRows(); };
            filter.SelectedIndexChanged += (s, e) => RenderRows();
            sort.SelectedIndexChanged += (s, e) => RenderRows();
            subfolder.CheckedChanged += (s, e) => { RefreshDownloadedIds(); RenderRows(); };
            grid.CellClick += (s, e) => { if (e.RowIndex >= 0) Toggle(grid.Rows[e.RowIndex]); };
            grid.ColumnHeaderMouseClick += (s, e) => HandleHeaderSort(e.ColumnIndex);
            grid.KeyDown += (s, e) => { if (e.KeyCode == Keys.Space && grid.CurrentRow != null) { Toggle(grid.CurrentRow); e.SuppressKeyPress = true; } };
            all.Click += (s, e) => ChangeVisible(false);
            selectNew.Click += (s, e) => SelectUndownloaded();
            invert.Click += (s, e) => ChangeVisible(true);
            clear.Click += (s, e) => { selected.Clear(); RenderRows(); };
            start.Click += (s, e) => { if (selected.Count > 0 && !loading) DialogResult = DialogResult.OK; };
            more.Click += async (s, e) => await LoadMore();
            loadAll.Click += async (s, e) => await LoadAll();
            mode.SelectedIndexChanged += (s, e) => UpdateControls();
            Resize += (s, e) => Arrange();
            Load += (s, e) => FitToWorkingArea();

            RefreshDownloadedIds();
            Append(catalog);
            Arrange();
        }

        void ConfigureGrid()
        {
            typeof(DataGridView).InvokeMember("DoubleBuffered",
                BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.SetProperty,
                null, grid, new object[] { true });
            grid.ReadOnly = true;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.AllowUserToResizeColumns = false;
            grid.RowHeadersVisible = false;
            grid.MultiSelect = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AutoGenerateColumns = false;
            grid.BackgroundColor = Color.White;
            grid.GridColor = Color.FromArgb(236, 241, 246);
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.EnableHeadersVisualStyles = false;
            grid.Font = Font;
            grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = Color.FromArgb(238, 243, 250),
                ForeColor = Theme.Ink,
                Font = boldFont,
                SelectionBackColor = Color.FromArgb(238, 243, 250),
                SelectionForeColor = Theme.Ink,
                Padding = new Padding(S(6), 0, S(6), 0),
                Alignment = DataGridViewContentAlignment.MiddleLeft
            };
            grid.DefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = Color.White,
                ForeColor = Theme.Ink,
                SelectionBackColor = Color.FromArgb(232, 240, 255),
                SelectionForeColor = Theme.Ink,
                Padding = new Padding(S(6), 0, S(6), 0)
            };
            grid.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = Color.FromArgb(250, 252, 254),
                ForeColor = Theme.Ink,
                SelectionBackColor = Color.FromArgb(232, 240, 255),
                SelectionForeColor = Theme.Ink,
                Padding = new Padding(S(6), 0, S(6), 0)
            };
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight = S(38);
            grid.RowTemplate.Height = S(38);

            var checkCol = new DataGridViewCheckBoxColumn { HeaderText = "选", Width = S(44) };
            checkCol.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            checkCol.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;

            var numCol = new DataGridViewTextBoxColumn { HeaderText = "序号", Width = S(56) };
            numCol.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            numCol.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            numCol.DefaultCellStyle.ForeColor = Theme.Muted;

            var titleCol = new DataGridViewTextBoxColumn { HeaderText = "作品标题", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill };
            titleCol.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;

            var kindCol = new DataGridViewTextBoxColumn { HeaderText = "类型", Width = S(74) };
            kindCol.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            kindCol.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;

            var dateCol = new DataGridViewTextBoxColumn { HeaderText = "发布日期", Width = S(98) };
            dateCol.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            dateCol.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            dateCol.DefaultCellStyle.ForeColor = Theme.Muted;

            var durCol = new DataGridViewTextBoxColumn { HeaderText = "时长", Width = S(78) };
            durCol.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            durCol.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            durCol.DefaultCellStyle.ForeColor = Theme.Muted;

            var statusCol = new DataGridViewTextBoxColumn { HeaderText = "状态", Width = S(68) };
            statusCol.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            statusCol.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            statusCol.DefaultCellStyle.ForeColor = Theme.Muted;

            grid.Columns.AddRange(new DataGridViewColumn[] { checkCol, numCol, titleCol, kindCol, dateCol, durCol, statusCol });
            foreach (DataGridViewColumn column in grid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
        }

        void FitToWorkingArea()
        {
            var area = Screen.FromControl(Owner ?? (Control)this).WorkingArea;
            int w = Math.Min(Width, area.Width - S(24));
            int h = Math.Min(Height, area.Height - S(24));
            if (w != Width || h != Height) Size = new Size(Math.Max(MinimumSize.Width, w), Math.Max(MinimumSize.Height, h));
            Arrange();
        }

        void LayoutSearchBox()
        {
            int padX = S(12);
            int clearW = clearSearch.Visible ? S(50) : 0;
            int clearGap = clearSearch.Visible ? S(6) : 0;
            int textH = Math.Max(search.PreferredHeight, S(20));
            int y = Math.Max(2, (searchFrame.ClientSize.Height - textH) / 2);
            search.SetBounds(padX, y, Math.Max(20, searchFrame.ClientSize.Width - padX * 2 - clearW - clearGap), textH);
            if (clearSearch.Visible)
                clearSearch.SetBounds(searchFrame.ClientSize.Width - clearW - S(6), (searchFrame.ClientSize.Height - S(26)) / 2, clearW, S(26));
        }

        int S(int size) { return (int)Math.Round(scale * size); }
        void BoundsOf(Control c, int x, int y, int w, int h) { c.SetBounds(S(x), S(y), Math.Max(0, S(w)), Math.Max(0, S(h))); }

        void Arrange()
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            int w = (int)(ClientSize.Width / scale), h = (int)(ClientSize.Height / scale);
            int margin = 20, innerW = w - margin * 2;

            // 顶栏：作者标题 + 平台胶囊 + 右侧计数
            int countW = Math.Max(185, (int)Math.Ceiling(TextRenderer.MeasureText(count.Text.Length > 0 ? count.Text : "已选 999 / 共 999 个作品", count.Font).Width / scale) + 12);
            int badgeW = Math.Max(64, (int)Math.Ceiling(TextRenderer.MeasureText(platformBadge.Text, platformBadge.Font).Width / scale) + 22);
            int titleMaxW = Math.Max(120, innerW - badgeW - countW - 22);
            int titleNaturalW = (int)Math.Ceiling(TextRenderer.MeasureText(heading.Text, heading.Font).Width / scale) + 8;
            int titleW = Math.Min(titleMaxW, Math.Max(100, titleNaturalW));
            BoundsOf(heading, margin, 14, titleW, 36);
            BoundsOf(platformBadge, margin + titleW + 8, 20, badgeW, 24);
            BoundsOf(count, w - margin - countW, 16, countW, 32);

            int y = 56;
            bool showNotice = !String.IsNullOrWhiteSpace(notice.Text);
            notice.Visible = showNotice;
            if (showNotice)
            {
                BoundsOf(notice, margin, y, innerW, 28);
                y += 36;
            }

            // 工具栏卡片：搜索框 + 类型筛选 + 排序方式 + 动态加载更多/全部
            int toolbarH = 56;
            BoundsOf(toolbarCard, margin, y, innerW, toolbarH);
            int tbW = innerW;
            int moreW = more.Visible ? 88 : 0;
            int loadAllW = loadAll.Visible ? 88 : 0;
            int moreGap = (more.Visible ? 8 : 0) + (loadAll.Visible ? 8 : 0);
            int sortW = 136;
            int filterW = 108;
            int searchW = Math.Max(140, tbW - 28 - filterW - 8 - sortW - 8 - moreW - loadAllW - moreGap);
            BoundsOf(searchFrame, 14, 10, searchW, 36);
            BoundsOf(filter, 14 + searchW + 8, 10, filterW, 36);
            BoundsOf(sort, 14 + searchW + 8 + filterW + 8, 10, sortW, 36);
            if (loadAll.Visible) BoundsOf(loadAll, tbW - 14 - loadAllW, 10, loadAllW, 36);
            if (more.Visible) BoundsOf(more, tbW - 14 - loadAllW - (loadAll.Visible ? 8 : 0) - moreW, 10, moreW, 36);
            y += toolbarH + 12;

            // 底部下载操作卡片
            int actionH = 114;
            int actionTop = h - margin - actionH;
            BoundsOf(actionCard, margin, actionTop, innerW, actionH);

            // 中部作品列表卡片
            int listH = Math.Max(150, actionTop - y - 12);
            BoundsOf(listCard, margin, y, innerW, listH);

            int barH = 50;
            int gridH = Math.Max(80, listH - barH - 18);
            BoundsOf(grid, 14, 12, innerW - 28, gridH);
            BoundsOf(emptyHint, 14, 12 + 38, innerW - 28, Math.Max(40, gridH - 38));
            BoundsOf(listDivider, 14, listH - barH - 2, innerW - 28, 1);

            int barY = listH - barH + 8;
            int allW = Math.Max(104, (int)Math.Ceiling(TextRenderer.MeasureText(all.Text, all.Font).Width / scale) + 20);
            int newW = Math.Max(92, (int)Math.Ceiling(TextRenderer.MeasureText(selectNew.Text, selectNew.Font).Width / scale) + 20);
            int invW = Math.Max(58, (int)Math.Ceiling(TextRenderer.MeasureText(invert.Text, invert.Font).Width / scale) + 20);
            int clrW = Math.Max(78, (int)Math.Ceiling(TextRenderer.MeasureText(clear.Text, clear.Font).Width / scale) + 20);
            BoundsOf(all, 14, barY, allW, 32);
            BoundsOf(selectNew, 14 + allW + 8, barY, newW, 32);
            BoundsOf(invert, 14 + allW + newW + 16, barY, invW, 32);
            BoundsOf(clear, 14 + allW + newW + invW + 24, barY, clrW, 32);

            int subPrefW = (int)Math.Ceiling(subfolder.GetPreferredSize(Size.Empty).Width / scale) + 12;
            int subMaxW = Math.Max(120, innerW - 28 - (allW + newW + invW + clrW + 32));
            int subW = Math.Min(subMaxW, subPrefW);
            BoundsOf(subfolder, innerW - 14 - subW, barY + 1, subW, 30);

            // 底部操作卡片内部：左侧 3 个格式下拉框，右侧 取消 + 开始下载
            int startW = Math.Max(168, (int)Math.Ceiling(TextRenderer.MeasureText(start.Text.Length > 0 ? start.Text : "开始下载（999 项）", start.Font).Width / scale) + 54);
            int cancelW = 84;
            int rightGroupW = cancelW + 10 + startW;
            int leftGroupW = innerW - 28 - rightGroupW - 18;
            bool stacked = leftGroupW < 390;

            var choices = new[] { mode, quality, codec };
            if (!stacked)
            {
                int colW = (leftGroupW - 20) / 3;
                for (int i = 0; i < 3; i++)
                {
                    int cx = 14 + i * (colW + 10);
                    BoundsOf(formatLabels[i], cx + 2, 16, colW - 4, 20);
                    BoundsOf(choices[i], cx, 40, colW, 38);
                }
                BoundsOf(cancel, innerW - 14 - startW - 10 - cancelW, 40, cancelW, 38);
                BoundsOf(start, innerW - 14 - startW, 40, startW, 38);
            }
            else
            {
                int colW = (innerW - 48) / 3;
                for (int i = 0; i < 3; i++)
                {
                    int cx = 14 + i * (colW + 10);
                    BoundsOf(formatLabels[i], cx + 2, 8, colW - 4, 18);
                    BoundsOf(choices[i], cx, 28, colW, 34);
                }
                BoundsOf(cancel, innerW - 14 - startW - 10 - cancelW, 69, cancelW, 36);
                BoundsOf(start, innerW - 14 - startW, 69, startW, 36);
            }
            LayoutSearchBox();
        }

        internal List<AuthorWorkItem> SelectedWorks { get { return OrderedItems().Where(i => selected.Contains(i.Key)).ToList(); } }
        internal string ResolvedAuthorName { get { return authorName; } }
        internal int ModeIndex { get { return mode.SelectedIndex; } }
        internal int CodecIndex { get { return codec.SelectedIndex; } }
        internal int HeightLimit { get { return Heights[quality.SelectedIndex]; } }
        internal bool UseSubfolder { get { return subfolder.Checked; } }
        static string KindText(string kind) { return kind == "short" ? "Shorts" : kind == "gallery" ? "图文" : "视频"; }

        bool IsDownloaded(AuthorWorkItem item)
        {
            return item != null && !String.IsNullOrEmpty(item.Id) && downloadedIds.Contains(item.Id);
        }

        void RefreshDownloadedIds()
        {
            downloadedIds.Clear();
            if (String.IsNullOrWhiteSpace(baseFolder)) return;
            string dir = subfolder.Checked ? BatchRunner.PreviewAuthorFolder(baseFolder, authorName) : baseFolder;
            if (String.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            try
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(dir))
                {
                    string name = Path.GetFileName(entry);
                    if (String.IsNullOrEmpty(name)) continue;
                    if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ||
                        name.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase) ||
                        name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                    string stem = Directory.Exists(entry) ? name : Path.GetFileNameWithoutExtension(name);
                    foreach (Match m in BracketId.Matches(stem))
                        downloadedIds.Add(m.Groups[1].Value);
                }
            }
            catch { }
        }

        void HandleHeaderSort(int colIndex)
        {
            if (colIndex == 1) sort.SelectedIndex = sort.SelectedIndex == 0 ? 1 : 0;
            else if (colIndex == 3) sort.SelectedIndex = sort.SelectedIndex == 4 ? 5 : 4;
            else if (colIndex == 4) sort.SelectedIndex = sort.SelectedIndex == 2 ? 3 : 2;
        }

        IEnumerable<AuthorWorkItem> OrderedItems()
        {
            switch (sort.SelectedIndex)
            {
                case 1: return items.OrderByDescending(i => i.Index);
                case 2: return items.OrderBy(i => String.IsNullOrEmpty(i.PublishDate) ? 1 : 0).ThenByDescending(i => i.PublishDate ?? "", StringComparer.Ordinal).ThenBy(i => i.Index);
                case 3: return items.OrderBy(i => String.IsNullOrEmpty(i.PublishDate) ? 1 : 0).ThenBy(i => i.PublishDate ?? "", StringComparer.Ordinal).ThenBy(i => i.Index);
                case 4: return items.OrderBy(i => i.Kind == "video" ? 0 : i.Kind == "short" ? 1 : 2).ThenBy(i => i.Index);
                case 5: return items.OrderBy(i => i.Kind == "gallery" ? 0 : i.Kind == "video" ? 1 : 2).ThenBy(i => i.Index);
                default: return items.OrderBy(i => i.Index);
            }
        }

        void Append(AuthorCatalog catalog)
        {
            if (AuthorCatalog.HasAuthorName(catalog.AuthorName, platformName) &&
                (!AuthorCatalog.HasAuthorName(authorName, platformName) || AuthorCatalog.IsLikelyId(authorName)) &&
                !AuthorCatalog.IsLikelyId(catalog.AuthorName))
            {
                authorName = catalog.AuthorName.Trim();
                heading.Text = authorName;
                RefreshDownloadedIds();
            }
            foreach (var item in catalog.Items)
            {
                AuthorWorkItem existing;
                if (known.TryGetValue(item.Key, out existing)) { existing.FillMissingTitle(item); continue; }
                item.Index = items.Count + 1;
                known.Add(item.Key, item);
                items.Add(item);
                selected.Add(item.Key);
            }
            hasMore = catalog.Truncated;
            notice.Text = catalog.Notice ?? "";
            RenderRows();
        }

        void RenderRows()
        {
            grid.SuspendLayout();
            try
            {
                grid.Rows.Clear();
                string keyword = search.Text.Trim();
                foreach (var item in OrderedItems())
                {
                    bool done = IsDownloaded(item);
                    if (filter.SelectedIndex == 4 && done) continue;
                    if (filter.SelectedIndex == 5 && !done) continue;
                    if (filter.SelectedIndex >= 1 && filter.SelectedIndex <= 3 && KindText(item.Kind) != (string)filter.SelectedItem) continue;
                    if (item.Title.IndexOf(keyword, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                    int row = grid.Rows.Add(selected.Contains(item.Key), item.Index, item.Title, KindText(item.Kind),
                        String.IsNullOrEmpty(item.PublishDate) ? "—" : item.PublishDate,
                        MediaInfo.FormatDuration(item.Duration), done ? "已下载" : "未下载");
                    grid.Rows[row].Tag = item;
                    if (done) grid.Rows[row].Cells[6].Style.ForeColor = Color.FromArgb(16, 138, 86);
                }
                emptyHint.Visible = grid.Rows.Count == 0;
                if (emptyHint.Visible) emptyHint.BringToFront();
            }
            finally { grid.ResumeLayout(); }
            UpdateControls();
        }

        void UpdateControls()
        {
            int doneCount = items.Count(IsDownloaded);
            count.Text = doneCount > 0
                ? String.Format("已选 {0} / 共 {1}（已下载 {2}）", selected.Count, items.Count, doneCount)
                : String.Format("已选 {0} / 共 {1} 个作品", selected.Count, items.Count);
            start.Text = String.Format("开始下载（{0} 项）", selected.Count);
            start.Enabled = selected.Count > 0 && !loading;
            bool moreChanged = more.Visible != hasMore || loadAll.Visible != hasMore;
            more.Visible = hasMore;
            more.Enabled = hasMore && !loading;
            loadAll.Visible = hasMore;
            loadAll.Enabled = hasMore && !loading;
            selectNew.Enabled = !loading && items.Any(i => !IsDownloaded(i));
            quality.Enabled = codec.Enabled = mode.SelectedIndex == 0;
            if (moreChanged) Arrange();
        }

        void SelectUndownloaded()
        {
            selected.Clear();
            foreach (DataGridViewRow row in grid.Rows)
            {
                var item = (AuthorWorkItem)row.Tag;
                bool keep = !IsDownloaded(item);
                if (keep) selected.Add(item.Key);
                row.Cells[0].Value = keep;
            }
            UpdateControls();
        }

        void Toggle(DataGridViewRow row)
        {
            var item = (AuthorWorkItem)row.Tag;
            if (!selected.Remove(item.Key)) selected.Add(item.Key);
            row.Cells[0].Value = selected.Contains(item.Key);
            UpdateControls();
        }

        void ChangeVisible(bool inverse)
        {
            foreach (DataGridViewRow row in grid.Rows)
            {
                var key = ((AuthorWorkItem)row.Tag).Key;
                if (!inverse || !selected.Remove(key)) selected.Add(key);
                row.Cells[0].Value = selected.Contains(key);
            }
            UpdateControls();
        }

        async Task LoadMore()
        {
            if (loading || !hasMore) return;
            int next = limit < 300 ? 300 : limit * 2;
            loading = true; more.Text = "加载中…"; UpdateControls();
            try
            {
                var catalog = await fetchMore(next, lifetime.Token);
                if (IsDisposed || lifetime.IsCancellationRequested) return;
                if (catalog == null) throw new InvalidOperationException("主页已跳转，请重新解析。");
                limit = next; Append(catalog);
                Arrange();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!IsDisposed) { notice.Text = "加载更多失败：" + ex.Message; Arrange(); } }
            finally { if (!IsDisposed) { loading = false; more.Text = "加载更多"; UpdateControls(); } }
        }

        async Task LoadAll()
        {
            if (loading || !hasMore) return;
            loading = true; loadAll.Text = "加载中…"; UpdateControls();
            try
            {
                var catalog = await fetchMore(0, lifetime.Token);
                if (IsDisposed || lifetime.IsCancellationRequested) return;
                if (catalog == null) throw new InvalidOperationException("主页已跳转，请重新解析。");
                limit = Math.Max(limit, catalog.Items.Count);
                Append(catalog);
                Arrange();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!IsDisposed) { notice.Text = "加载全部失败：" + ex.Message; Arrange(); } }
            finally { if (!IsDisposed) { loading = false; loadAll.Text = "加载全部"; UpdateControls(); } }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                if (lifetime != null) { lifetime.Cancel(); lifetime.Dispose(); }
                if (smallFont != null) smallFont.Dispose();
                if (boldFont != null) boldFont.Dispose();
            }
            base.Dispose(disposing);
        }

        static void CheckContainerBounds(Control container, string label)
        {
            var visible = container.Controls.Cast<Control>().Where(c => c.Visible).ToList();
            foreach (var c in visible)
            {
                if (!container.ClientRectangle.Contains(c.Bounds))
                    throw new Exception(label + "控件越界：" + c.GetType().Name + " / " + c.Text);
                foreach (var d in visible)
                {
                    if (d == c) continue;
                    // emptyHint 仅在空列表时覆盖在 grid 之上，属于预期叠加
                    if ((c is Label && d is DataGridView) || (d is Label && c is DataGridView)) continue;
                    if (c.Bounds.IntersectsWith(d.Bounds))
                        throw new Exception(label + "控件重叠：" + c.GetType().Name + " 与 " + d.GetType().Name);
                }
            }
        }

        internal async Task SmokeCheck()
        {
            if (selected.Count != 3 || !start.Enabled || !UseSubfolder) throw new Exception("作者作品默认选择错误");
            search.Text = "查找"; if (grid.Rows.Count != 1) throw new Exception("作者作品搜索失败");
            ChangeVisible(true); search.Clear();
            if (selected.Count != 2) throw new Exception("筛选后勾选状态丢失");
            filter.SelectedIndex = 2; if (grid.Rows.Count != 1) throw new Exception("类型筛选失败");
            ChangeVisible(false); filter.SelectedIndex = 0; await LoadMore();
            if (items.Count != 4 || selected.Count != 3) throw new Exception("加载更多未保留勾选");
            clear.PerformClick(); if (start.Enabled || selected.Count != 0) throw new Exception("清空作者作品失败");
            sort.SelectedIndex = 1;
            if ((int)grid.Rows[0].Cells[1].Value != 4) throw new Exception("作者作品倒序排序失败");
            sort.SelectedIndex = 5;
            if ((string)grid.Rows[0].Cells[3].Value != "图文") throw new Exception("作者作品按类型排序失败");
            sort.SelectedIndex = 0;
            selectNew.PerformClick();
            if (selected.Count != 4) throw new Exception("仅选未下载失败");
            ChangeVisible(false); mode.SelectedIndex = 1;
            if (quality.Enabled || codec.Enabled) throw new Exception("音频模式错误");
            mode.SelectedIndex = 0; if (!quality.Enabled || !codec.Enabled) throw new Exception("视频模式错误");
            foreach (var size in new[] { new Size(760, 500), new Size(960, 640), new Size(1180, 780) })
            {
                ClientSize = new Size(S(size.Width), S(size.Height));
                Arrange();
                CheckContainerBounds(this, "作者弹窗");
                CheckContainerBounds(toolbarCard, "工具栏卡片");
                CheckContainerBounds(listCard, "作品列表卡片");
                CheckContainerBounds(actionCard, "下载操作卡片");
                if (subfolder.GetPreferredSize(Size.Empty).Width > subfolder.Width)
                    throw new Exception("作者弹窗子文件夹复选框文字被截断");
            }
        }
    }
}
