using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LinkHarbor
{
    static class Theme
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        public static readonly Color Ink = ColorTranslator.FromHtml("#202832"), Muted = ColorTranslator.FromHtml("#74808D"), Blue = ColorTranslator.FromHtml("#2449ED"), Border = ColorTranslator.FromHtml("#E3E8ED"), Surface = ColorTranslator.FromHtml("#F7FAFC");
        public static readonly Color HoverBorder=Color.FromArgb(166,184,205);
        public static void StyleMenu(ContextMenuStrip menu)
        {
            if (menu == null) return;
            menu.ShowImageMargin = false;
            menu.ShowCheckMargin = false;
            menu.BackColor = Color.White;
            menu.ForeColor = Ink;
            menu.Padding = new Padding(6, 6, 6, 6);
            menu.DropShadowEnabled = true;
            menu.Renderer = new SoftMenuRenderer();
            menu.HandleCreated += (s, e) =>
            {
                try { int v = 1; DwmSetWindowAttribute(menu.Handle, 33, ref v, sizeof(int)); } catch { }
            };
            menu.Resize += (s, e) =>
            {
                if (menu.Width <= 4 || menu.Height <= 4) return;
                float scale = 1f;
                try { using (var g = menu.CreateGraphics()) scale = g.DpiX / 96f; } catch { }
                using (var path = Round(new RectangleF(0, 0, menu.Width, menu.Height), 14 * scale))
                    menu.Region = new Region(path);
            };
        }
        sealed class SoftMenuRenderer : ToolStripProfessionalRenderer
        {
            public SoftMenuRenderer() : base(new SoftMenuColors()) { RoundedEdges = false; }
            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                ConfigureQuality(e.Graphics);
                e.Graphics.Clear(Color.White);
            }
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                ConfigureQuality(e.Graphics);
                float scale = e.Graphics.DpiX / 96f;
                Line(e.Graphics, new RectangleF(0.75f, 0.75f, e.AffectedBounds.Width - 2f, e.AffectedBounds.Height - 2f), 13.5f * scale, Border, 1.1f * scale);
            }
            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Enabled) return;
                if (e.Item.Selected)
                {
                    ConfigureQuality(e.Graphics);
                    float scale = e.Graphics.DpiX / 96f;
                    var rect = new RectangleF(2f * scale, 1.5f * scale, e.Item.Width - 4f * scale, e.Item.Height - 3f * scale);
                    Fill(e.Graphics, rect, 9 * scale, Color.FromArgb(234, 242, 255));
                }
            }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = !e.Item.Enabled ? Color.FromArgb(160, 174, 192) : e.Item.Selected ? Blue : Ink;
                base.OnRenderItemText(e);
            }
            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                float y = e.Item.Height / 2f;
                using (var pen = new Pen(Color.FromArgb(232, 238, 246), 1f))
                    e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
            }
            sealed class SoftMenuColors : ProfessionalColorTable
            {
                public override Color ToolStripDropDownBackground { get { return Color.White; } }
                public override Color MenuBorder { get { return Border; } }
                public override Color MenuItemBorder { get { return Color.Transparent; } }
                public override Color MenuItemSelected { get { return Color.FromArgb(234, 242, 255); } }
                public override Color ImageMarginGradientBegin { get { return Color.White; } }
                public override Color ImageMarginGradientMiddle { get { return Color.White; } }
                public override Color ImageMarginGradientEnd { get { return Color.White; } }
            }
        }
        public static void EnableDrop(Control control, DragEventHandler enter, DragEventHandler drop)
        {
            control.AllowDrop=true;
            control.DragEnter+=enter;
            control.DragDrop+=drop;
            foreach(Control child in control.Controls)EnableDrop(child,enter,drop);
        }
        public static string DroppedFolder(DragEventArgs e)
        {
            var paths=e.Data==null?null:e.Data.GetData(DataFormats.FileDrop,false) as string[];
            return (e.AllowedEffect & DragDropEffects.Copy)!=0 && paths!=null && paths.Length==1 &&
                System.IO.Directory.Exists(paths[0]) ? paths[0] : null;
        }
        public static void ConfigureQuality(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.Default;
            g.InterpolationMode = InterpolationMode.Bilinear;
        }
        public static void PaintParentBackground(Control control, PaintEventArgs e)
        {
            if (control.Parent == null) { e.Graphics.Clear(Surface); return; }
            var state = e.Graphics.Save();
            try
            {
                e.Graphics.TranslateTransform(-control.Left, -control.Top);
                using (var parentPaint = new PaintEventArgs(e.Graphics, control.Bounds))
                {
                    typeof(Control).GetMethod("InvokePaintBackground", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        .Invoke(control, new object[] { control.Parent, parentPaint });
                    typeof(Control).GetMethod("InvokePaint", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        .Invoke(control, new object[] { control.Parent, parentPaint });
                }
            }
            finally { e.Graphics.Restore(state); }
        }
        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath(); float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d < 1) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
        }
        public static void Fill(Graphics g, RectangleF r, float radius, Color color) { using (var p = Round(r, radius)) using (var b = new SolidBrush(color)) g.FillPath(b, p); }
        public static void Line(Graphics g, RectangleF r, float radius, Color color, float width) { using (var p = Round(r, radius)) using (var pen = new Pen(color, width)) g.DrawPath(pen, p); }
        public static void Glow(Graphics g, RectangleF rect, Color color)
        {
            using (var p = new GraphicsPath()) { p.AddEllipse(rect); using (var b = new PathGradientBrush(p)) { b.CenterColor = color; b.SurroundColors = new[] { Color.FromArgb(0, color) }; g.FillPath(b, p); } }
        }
        // One square design space for Explorer, the taskbar and the in-app mark.
        public static void DrawBrandMark(Graphics g, RectangleF bounds, int pixelSize)
        {
            var state = g.Save();
            g.TranslateTransform(bounds.X, bounds.Y);
            g.ScaleTransform(bounds.Width / 256f, bounds.Height / 256f);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            DrawBrandLink(g, 83, 125, pixelSize);
            DrawBrandLink(g, 172, 129, pixelSize);
            g.Restore(state);
        }
        static GraphicsPath Capsule(float cx, float cy, float radius)
        {
            const float halfSpan = 38;
            var path = Round(new RectangleF(cx-halfSpan-radius, cy-radius, 2*(halfSpan+radius), 2*radius), radius);
            using (var rotation = new Matrix())
            {
                rotation.RotateAt(-34, new PointF(cx,cy));
                path.Transform(rotation);
            }
            return path;
        }
        static void DrawBrandLink(Graphics g, float cx, float cy, int pixelSize)
        {
            bool small = pixelSize <= 32;
            using (var band = Capsule(cx,cy,small ? 44 : 42))
            using (var hole = Capsule(cx,cy,21))
            using (var face = new LinearGradientBrush(new PointF(cx-45,cy-60),new PointF(cx+40,cy+44),Color.White,Blue))
            {
                band.AddPath(hole,false);
                face.InterpolationColors = new ColorBlend {
                    Positions = new[]{0f,.34f,.65f,1f},
                    Colors = new[]{Color.FromArgb(187,211,255),Color.FromArgb(131,163,255),Color.FromArgb(72,108,242),Color.FromArgb(38,65,210)}
                };
                var side = g.Save();
                g.TranslateTransform(1.5f,small ? 2 : 3.5f);
                using (var edge = new SolidBrush(Color.FromArgb(47,69,175))) g.FillPath(edge,band);
                g.Restore(side);
                g.FillPath(face,band);
                if (!small)
                {
                    using (var rim = Capsule(cx-2,cy-3,34))
                    using (var light = new LinearGradientBrush(new PointF(cx-48,cy-40),new PointF(cx+45,cy+55),
                        Color.FromArgb(210,235,247,255),Color.FromArgb(55,174,199,255)))
                    using (var pen = new Pen(light,1.7f)) g.DrawPath(pen,rim);
                }
            }
        }
        public static void Icon(Graphics g, string name, RectangleF rect, Color color)
        {
            if (name == "link") { DrawBrandMark(g,rect,(int)rect.Width); return; }
            var state = g.Save(); g.TranslateTransform(rect.X, rect.Y); g.ScaleTransform(rect.Width / 24, rect.Height / 24); g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = new Pen(color, 1.65f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                if (name == "home") { g.DrawLines(p, new[] { new PointF(3,11),new PointF(12,3),new PointF(21,11) }); g.DrawLines(p, new[] { new PointF(6,10),new PointF(6,20),new PointF(10,20),new PointF(10,14),new PointF(14,14),new PointF(14,20),new PointF(18,20),new PointF(18,10) }); }
                else if (name == "folder") { g.DrawLines(p, new[] { new PointF(3,7),new PointF(3,19),new PointF(21,19),new PointF(21,7),new PointF(12,7),new PointF(10,4),new PointF(3,4),new PointF(3,7),new PointF(21,7) }); }
                else if (name == "download") { g.DrawLine(p,12,3,12,15); g.DrawLines(p,new[] {new PointF(7,10),new PointF(12,15),new PointF(17,10)}); g.DrawLines(p,new[] {new PointF(4,16),new PointF(4,21),new PointF(20,21),new PointF(20,16)}); }
                else if (name == "network") { g.DrawEllipse(p,3,3,18,18); g.DrawEllipse(p,8,3,8,18); g.DrawLine(p,3,12,21,12); }
                else if (name == "log") { g.DrawRectangle(p,5,3,14,18); g.DrawLine(p,9,8,15,8); g.DrawLine(p,9,12,15,12); g.DrawLine(p,9,16,13,16); }
                else if (name == "play") { g.DrawEllipse(p,2,2,20,20); g.DrawPolygon(p,new[] {new PointF(10,7),new PointF(17,12),new PointF(10,17)}); }
                else if (name == "check") g.DrawLines(p,new[] {new PointF(5,12),new PointF(10,17),new PointF(19,7)});
                else if (name == "arrow") { g.DrawLine(p,5,12,19,12); g.DrawLines(p,new[] {new PointF(14,7),new PointF(19,12),new PointF(14,17)}); }
                else if (name == "close") { g.DrawLine(p,7,7,17,17); g.DrawLine(p,17,7,7,17); }
                else if (name == "min") g.DrawLine(p,6,15,18,15);
                else if (name == "restore") { g.DrawRectangle(p,5,9,10,10); g.DrawLines(p,new[]{new PointF(9,7),new PointF(9,5),new PointF(19,5),new PointF(19,15),new PointF(17,15)}); }
                else if (name == "max") g.DrawRectangle(p,6,6,12,12);
                else if (name == "help") { g.DrawEllipse(p,3,3,18,18); g.DrawArc(p,9,7,6,6,180,240); g.DrawLine(p,12,12,12,14); g.DrawEllipse(p,11.5f,17,1,1); }
                else if (name == "gear")
                {
                    g.DrawEllipse(p, 8.5f, 8.5f, 7f, 7f);
                    g.DrawEllipse(p, 5.2f, 5.2f, 13.6f, 13.6f);
                    for (int i = 0; i < 8; i++)
                    {
                        double a = i * Math.PI / 4.0;
                        g.DrawLine(p, (float)(12 + Math.Cos(a) * 7.2), (float)(12 + Math.Sin(a) * 7.2),
                            (float)(12 + Math.Cos(a) * 9.8), (float)(12 + Math.Sin(a) * 9.8));
                    }
                }
            }
            g.Restore(state);
        }
    }

    sealed class MeshPanel : Panel
    {
        Bitmap background;
        public bool FastResize;

        public MeshPanel()
        {
            DoubleBuffered = true; ResizeRedraw = true; BackColor = Color.FromArgb(244,247,252);
        }
        static void DrawBackdrop(Graphics g, Size size, bool fast)
        {
            var rect = new Rectangle(Point.Empty, size);
            using (var grad = new LinearGradientBrush(rect, Color.FromArgb(238, 244, 255), Color.FromArgb(247, 250, 253), 135f))
            {
                grad.InterpolationColors = new ColorBlend
                {
                    Positions = new[] { 0f, 0.45f, 1f },
                    Colors = new[] { Color.FromArgb(236, 243, 255), Color.FromArgb(246, 249, 253), Color.FromArgb(239, 245, 254) }
                };
                g.FillRectangle(grad, rect);
            }
            if (fast) return;
            Theme.ConfigureQuality(g);
            Theme.Glow(g, new RectangleF(-size.Width * 0.12f, -size.Height * 0.18f, size.Width * 0.56f, size.Height * 0.62f), Color.FromArgb(72, 198, 220, 255));
            Theme.Glow(g, new RectangleF(size.Width * 0.56f, -size.Height * 0.14f, size.Width * 0.52f, size.Height * 0.58f), Color.FromArgb(58, 212, 226, 255));
            Theme.Glow(g, new RectangleF(size.Width * 0.48f, size.Height * 0.55f, size.Width * 0.60f, size.Height * 0.58f), Color.FromArgb(52, 206, 224, 255));
        }
        public void PrepareBackground(bool force = false)
        {
            var size=ClientSize;
            if(size.Width<=0 || size.Height<=0 || (!force && background!=null && background.Size==size))return;
            var next=new Bitmap(size.Width,size.Height,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            try
            {
                using(var g=Graphics.FromImage(next))DrawBackdrop(g,size,false);
            }
            catch{next.Dispose();throw;}
            if(background!=null)background.Dispose();
            background=next;
        }
        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0x84)
            {
                var form=FindForm();
                if(form!=null && form.WindowState==FormWindowState.Normal)
                {
                    long packed=m.LParam.ToInt64();
                    Point p=form.PointToClient(new Point((short)(packed&0xffff),(short)((packed>>16)&0xffff)));
                    int edge=12,corner=28;
                    bool nearEdge=p.X<edge || p.X>=form.Width-edge || p.Y<edge || p.Y>=form.Height-edge;
                    bool nearCorner=(p.X<corner || p.X>=form.Width-corner) && (p.Y<corner || p.Y>=form.Height-corner);
                    if(nearEdge || nearCorner){m.Result=(IntPtr)(-1);return;}
                }
            }
            base.WndProc(ref m);
        }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var dirty=Rectangle.Intersect(ClientRectangle,e.ClipRectangle);
            if(dirty.Width<=0 || dirty.Height<=0)return;
            if(FastResize)
            {
                DrawBackdrop(e.Graphics,ClientSize,true);
                return;
            }
            PrepareBackground();
            e.Graphics.DrawImage(background,dirty,dirty,GraphicsUnit.Pixel);
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                if(background!=null)background.Dispose();
            }
            base.Dispose(disposing);
        }
    }
    sealed class Card : Panel
    {
        public int Radius = 25;
        public bool InteractiveBorder { get; set; }
        protected override void OnControlAdded(ControlEventArgs e)
        {
            base.OnControlAdded(e);
            if(!InteractiveBorder)return;
            e.Control.MouseEnter+=(s,a)=>Invalidate();
            e.Control.MouseLeave+=(s,a)=>Invalidate();
            e.Control.GotFocus+=(s,a)=>Invalidate();
            e.Control.LostFocus+=(s,a)=>Invalidate();
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);if(InteractiveBorder)Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);if(InteractiveBorder)Invalidate();}
        public Color FillColor = Color.FromArgb(244,248,250);
        public Card() { DoubleBuffered = true; BackColor = Color.Transparent; }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (ClientSize.Width <= 3 || ClientSize.Height <= 4) return;
            float scale = e.Graphics.DpiX / 96f;
            Theme.ConfigureQuality(e.Graphics);
            var r = new RectangleF(1f, 1f, Width - 2.5f, Height - 3.5f);
            Theme.Fill(e.Graphics, new RectangleF(1f, 2.5f, Width - 2.5f, Height - 3.5f), Radius * scale, Color.FromArgb(12, 119, 138, 161));
            Theme.Fill(e.Graphics, r, Radius * scale, FillColor);
            Color border = Color.FromArgb(215, 255, 255, 255);
            if (InteractiveBorder) border = ContainsFocus ? Theme.Blue : ClientRectangle.Contains(PointToClient(Cursor.Position)) ? Theme.HoverBorder : Theme.Border;
            Theme.Line(e.Graphics, r, Radius * scale, border, InteractiveBorder && ContainsFocus ? 1.5f * scale : 1f);
        }
    }
    sealed class SoftButton : Button
    {
        public bool Primary;
        public bool Selected { get; set; }
        public string Symbol;
        bool hover, pressed;
        public SoftButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Opaque, false);
            FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false; BackColor = Color.Transparent; Cursor = Cursors.Hand;
        }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            // ButtonBase's themed transparent background can leave its rectangular
            // backing buffer untouched. Repaint the actual parent beneath the entire
            // capsule so resizing, hovering and enabling never expose stale pixels.
            if(Parent == null) { e.Graphics.Clear(Theme.Surface); return; }
            var state = e.Graphics.Save();
            try
            {
                e.Graphics.TranslateTransform(-Left, -Top);
                using(var parentPaint = new PaintEventArgs(e.Graphics, Bounds))
                {
                    InvokePaintBackground(Parent, parentPaint);
                    InvokePaint(Parent, parentPaint);
                }
            }
            finally { e.Graphics.Restore(state); }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 3 || ClientSize.Height <= 3) return;
            Theme.ConfigureQuality(e.Graphics); float scale = e.Graphics.DpiX/96f;
            bool active = Primary || Selected;
            Color fill = active ? (Enabled ? (pressed ? Color.FromArgb(30,55,195) : hover ? Color.FromArgb(54,82,246) : Theme.Blue) : Color.FromArgb(222,229,247)) : (hover && Enabled ? Color.FromArgb(233,239,248) : Color.FromArgb(246,249,251));
            var rect = new RectangleF(1f, 1f, Width - 2.5f, Height - 2.5f);
            Theme.Fill(e.Graphics,rect,Height/2f,fill); Theme.Line(e.Graphics,rect,Height/2f,active ? Color.FromArgb(20,Theme.Blue) : Theme.Border,scale);
            Color foreground = !Enabled ? Color.FromArgb(137,150,174) : active ? Color.White : Theme.Ink;
            int icon = Symbol=="link" ? (int)(Math.Min(Width,Height)*.81f) : (int)(18*scale), gap = (int)(7*scale);
            if (!String.IsNullOrEmpty(Symbol) && String.IsNullOrEmpty(Text)) Theme.Icon(e.Graphics,Symbol,new RectangleF((Width-icon)/2f,(Height-icon)/2f,icon,icon),foreground);
            else
            {
                const TextFormatFlags measureFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
                int pad = (int)(8 * scale);
                int maxTextW = Math.Max(8, Width - pad * 2 - (String.IsNullOrEmpty(Symbol) ? 0 : icon + gap));
                int tw = Math.Min(maxTextW, TextRenderer.MeasureText(e.Graphics, Text, Font, new Size(int.MaxValue, Height), measureFlags).Width);
                int whole = tw + (String.IsNullOrEmpty(Symbol) ? 0 : icon + gap);
                int x = Math.Max(pad, (Width - whole) / 2);
                if (!String.IsNullOrEmpty(Symbol)) { Theme.Icon(e.Graphics,Symbol,new RectangleF(x,(Height-icon)/2f,icon,icon),foreground); x += icon+gap; }
                TextRenderer.DrawText(e.Graphics,Text,Font,new Rectangle(x,0,Math.Max(8, Width - x - pad + 2),Height),foreground,TextFormatFlags.VerticalCenter|TextFormatFlags.Left|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis);
            }
            if (Focused && ShowFocusCues) Theme.Line(e.Graphics,new RectangleF(4,4,Width-8.5f,Height-8.5f),Height/2f,active ? Color.White : Theme.Blue,1);
        }
        protected override void OnMouseEnter(EventArgs e) { hover=true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover=false; pressed=false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed=true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed=false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    }
    sealed class Meter : Control
    {
        public int Value;
        public Meter() { DoubleBuffered=true; SetStyle(ControlStyles.SupportsTransparentBackColor,true); BackColor=Color.Transparent; }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            Theme.ConfigureQuality(e.Graphics);
            Theme.Fill(e.Graphics,new RectangleF(0,0,Width,Height),Height/2f,Color.FromArgb(228,234,241));
            if (Value>0) using(var p=Theme.Round(new RectangleF(0,0,Math.Max(Height,Width*Math.Min(Value,100)/100f),Height),Height/2f)) using(var b=new LinearGradientBrush(ClientRectangle,Color.FromArgb(81,119,255),Theme.Blue,0f)) e.Graphics.FillPath(b,p);
        }
    }
    sealed class WorkflowStrip : Control
    {
        public int Step { get; set; }
        public WorkflowStrip() { DoubleBuffered=true; SetStyle(ControlStyles.SupportsTransparentBackColor,true); BackColor=Color.Transparent; }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 2 || ClientSize.Height <= 2) return;
            var g=e.Graphics; Theme.ConfigureQuality(g); float s=g.DpiX/96f;
            using(var p=Theme.Round(new RectangleF(1,1,Width-2,Height-2),Height/2f)) using(var b=new LinearGradientBrush(ClientRectangle,Color.FromArgb(230,240,250),Color.FromArgb(245,244,211),0f)) g.FillPath(b,p);
            string[] labels={"粘贴链接","解析内容","保存到本地"};
            for(int i=0;i<3;i++)
            {
                float x=i*Width/3f+14*s; bool active=i==Step;
                if(active) Theme.Fill(g,new RectangleF(i*Width/3f+5*s,5*s,Width/3f-10*s,Height-10*s),(Height-10*s)/2,Color.FromArgb(230,255,255,255));
                var circle=new RectangleF(x,(Height-20*s)/2,20*s,20*s);
                using(var b=new SolidBrush(i<=Step ? Theme.Blue : Color.FromArgb(222,228,230))) g.FillEllipse(b,circle);
                using(var f=new Font("Segoe UI",8,FontStyle.Bold)) TextRenderer.DrawText(g,(i+1).ToString(),f,Rectangle.Round(circle),i<=Step ? Color.White : Theme.Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                TextRenderer.DrawText(g,labels[i],Font,new Rectangle((int)(x+27*s),0,(int)(Width/3f-48*s),Height),active?Theme.Ink:Theme.Muted,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
            }
        }
    }
    sealed class LinkSculpture : Control
    {
        public LinkSculpture() { DoubleBuffered=true; SetStyle(ControlStyles.SupportsTransparentBackColor,true); BackColor=Color.Transparent; }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g=e.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias; var state=g.Save(); g.ScaleTransform(Width/300f,Height/150f);
            Theme.Glow(g,new RectangleF(15,65,275,90),Color.FromArgb(80,83,111,220));
            DrawLink(g,75,76,-32); DrawLink(g,157,79,-32);
            using(var p=new Pen(Color.FromArgb(155,255,255,255),2)) {g.DrawLine(p,32,32,32,42);g.DrawLine(p,27,37,37,37);g.DrawLine(p,263,85,263,93);g.DrawLine(p,259,89,267,89);}
            g.Restore(state);
        }
        static void DrawLink(Graphics g,float x,float y,float angle)
        {
            var saved=g.Save();g.TranslateTransform(x,y);g.RotateTransform(angle);
            using(var p=Theme.Round(new RectangleF(-43,-22,121,60),30))
            {
                using(var shadow=new Pen(Color.FromArgb(60,63,85,171),20)) {g.TranslateTransform(1,6);g.DrawPath(shadow,p);g.TranslateTransform(-1,-6);}
                using(var b=new LinearGradientBrush(new Rectangle(-60,-48,160,110),Color.FromArgb(178,202,255),Color.FromArgb(39,78,230),75f)) using(var pen=new Pen(b,20))g.DrawPath(pen,p);
                using(var pen=new Pen(Color.FromArgb(120,228,238,255),1.4f)){g.TranslateTransform(-1,-7);g.DrawPath(pen,p);}
            }
            g.Restore(saved);
        }
    }
    sealed class MediaGlyph : Control
    {
        public MediaGlyph(){ DoubleBuffered=true;SetStyle(ControlStyles.SupportsTransparentBackColor,true);BackColor=Color.Transparent; }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 1 || ClientSize.Height <= 1) return;
            var g=e.Graphics; Theme.ConfigureQuality(g);
            using(var p=Theme.Round(new RectangleF(0,0,Width-1,Height-1),20*g.DpiX/96f)) using(var b=new LinearGradientBrush(ClientRectangle,Color.FromArgb(222,233,255),Color.FromArgb(237,243,253),45f)) g.FillPath(b,p);
            Theme.Icon(g,"play",new RectangleF(Width*.27f,Height*.27f,Width*.46f,Height*.46f),Theme.Blue);
        }
    }
    sealed class ToggleSwitch : Control
    {
        bool isChecked, hover;
        public event EventHandler CheckedChanged;
        public bool Checked
        {
            get { return isChecked; }
            set
            {
                if (isChecked == value) return;
                isChecked = value;
                Invalidate();
                var h = CheckedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }
        public ToggleSwitch()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            TabStop = true;
            AccessibleRole = AccessibleRole.CheckButton;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 4 || ClientSize.Height <= 4) return;
            var g = e.Graphics;
            Theme.ConfigureQuality(g);
            float h = Height - 2f;
            float w = Width - 2f;
            var track = new RectangleF(1f, 1f, w, h);
            Color trackColor = !Enabled
                ? Color.FromArgb(226, 232, 240)
                : isChecked
                    ? (hover ? Color.FromArgb(54, 82, 246) : Theme.Blue)
                    : (hover ? Color.FromArgb(182, 194, 210) : Color.FromArgb(203, 213, 225));
            Theme.Fill(g, track, h / 2f, trackColor);
            float pad = Math.Max(2.5f, h * 0.13f);
            float knob = Math.Max(4f, h - pad * 2f);
            float knobX = isChecked ? (1f + w - pad - knob) : (1f + pad);
            float knobY = 1f + pad;
            using (var shadow = new SolidBrush(Color.FromArgb(38, 15, 23, 42)))
                g.FillEllipse(shadow, knobX, knobY + 1f, knob, knob);
            using (var fill = new SolidBrush(Enabled ? Color.White : Color.FromArgb(245, 247, 250)))
                g.FillEllipse(fill, knobX, knobY, knob, knob);
            if (Focused && ShowFocusCues)
                Theme.Line(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Height / 2f, Theme.Blue, 1.2f);
        }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e) { if (Enabled) { Focus(); Checked = !Checked; } base.OnClick(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))
            {
                Checked = !Checked;
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            base.OnKeyDown(e);
        }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    }
    sealed class VolumeSlider : Control
    {
        int val = 80;
        bool dragging, hover;
        public int Minimum = 5, Maximum = 100;
        public event EventHandler ValueChanged;
        public event EventHandler ValueCommitted;
        public int Value
        {
            get { return val; }
            set
            {
                int clamped = Math.Max(Minimum, Math.Min(Maximum, value));
                if (val == clamped) return;
                val = clamped;
                Invalidate();
                var h = ValueChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }
        public VolumeSlider()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            TabStop = true;
        }
        float KnobRadius() { return Math.Max(6f, Math.Min(9f, Height * 0.34f)); }
        void SetFromX(int x)
        {
            float r = KnobRadius() + 2f;
            float span = Math.Max(1f, Width - r * 2f);
            float t = Math.Max(0f, Math.Min(1f, (x - r) / span));
            Value = Minimum + (int)Math.Round(t * (Maximum - Minimum));
        }
        void Commit()
        {
            var h = ValueCommitted;
            if (h != null) h(this, EventArgs.Empty);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 12 || ClientSize.Height <= 8) return;
            var g = e.Graphics;
            Theme.ConfigureQuality(g);
            float r = KnobRadius();
            float pad = r + 2f;
            float trackH = Math.Max(5f, Height * 0.24f);
            float trackY = (Height - trackH) / 2f;
            float trackW = Math.Max(8f, Width - pad * 2f);
            float t = Maximum > Minimum ? (float)(val - Minimum) / (Maximum - Minimum) : 0f;
            float knobX = pad + t * trackW;
            Theme.Fill(g, new RectangleF(pad, trackY, trackW, trackH), trackH / 2f, Color.FromArgb(224, 232, 242));
            float fillW = Math.Max(trackH, knobX - pad);
            if (fillW > 0.5f)
            {
                Color c1 = Enabled ? Color.FromArgb(88, 124, 255) : Color.FromArgb(196, 206, 222);
                Color c2 = Enabled ? Theme.Blue : Color.FromArgb(180, 192, 210);
                using (var p = Theme.Round(new RectangleF(pad, trackY, Math.Min(trackW, fillW), trackH), trackH / 2f))
                using (var b = new LinearGradientBrush(new RectangleF(pad, trackY, Math.Max(4f, trackW), trackH), c1, c2, 0f))
                    g.FillPath(b, p);
            }
            float d = r * 2f;
            float cy = Height / 2f - r;
            using (var shadow = new SolidBrush(Color.FromArgb(38, 15, 23, 42)))
                g.FillEllipse(shadow, knobX - r, cy + 1.2f, d, d);
            using (var fill = new SolidBrush(Enabled ? Color.White : Color.FromArgb(244, 247, 250)))
                g.FillEllipse(fill, knobX - r, cy, d, d);
            Color rim = !Enabled ? Color.FromArgb(190, 200, 214) : (dragging || hover ? Color.FromArgb(30, 55, 195) : Theme.Blue);
            using (var pen = new Pen(rim, 1.8f))
                g.DrawEllipse(pen, knobX - r, cy, d, d);
        }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (Enabled && e.Button == MouseButtons.Left)
            {
                Focus();
                dragging = true;
                Capture = true;
                SetFromX(e.X);
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging && Enabled) SetFromX(e.X);
            base.OnMouseMove(e);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging)
            {
                dragging = false;
                Capture = false;
                Invalidate();
                Commit();
            }
            base.OnMouseUp(e);
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (Enabled)
            {
                int prev = val;
                Value = val + (e.Delta > 0 ? 5 : -5);
                if (val != prev) Commit();
            }
            base.OnMouseWheel(e);
        }
        protected override bool IsInputKey(Keys keyData)
        {
            if (keyData == Keys.Left || keyData == Keys.Right) return true;
            return base.IsInputKey(keyData);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Enabled && (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right))
            {
                int prev = val;
                Value = val + (e.KeyCode == Keys.Right ? 5 : -5);
                if (val != prev) Commit();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    }
    static class NotificationSounds
    {
        public static readonly string[] Names = { "清脆风铃", "柔和木琴", "轻快水滴", "欢快成功", "极简轻叮" };
        const int SampleRate = 44100;
        static readonly object Sync = new object();
        static readonly float[][] SampleCache = new float[5][];
        static System.Media.SoundPlayer activePlayer;
        static System.IO.MemoryStream activeStream;

        public static void Play(int style, int volumePercent)
        {
            int idx = style >= 0 && style < Names.Length ? style : 0;
            int vol = Math.Max(5, Math.Min(100, volumePercent));
            try
            {
                float[] samples;
                lock (Sync)
                {
                    samples = SampleCache[idx];
                    if (samples == null)
                    {
                        samples = Synthesize(idx);
                        SampleCache[idx] = samples;
                    }
                }
                byte[] wav = EncodeWav(samples, vol / 100.0);
                lock (Sync)
                {
                    if (activePlayer != null) { try { activePlayer.Stop(); activePlayer.Dispose(); } catch { } activePlayer = null; }
                    if (activeStream != null) { try { activeStream.Dispose(); } catch { } activeStream = null; }
                    activeStream = new System.IO.MemoryStream(wav, false);
                    activePlayer = new System.Media.SoundPlayer(activeStream);
                    activePlayer.Play();
                }
            }
            catch { }
        }

        static float[] Synthesize(int style)
        {
            switch (style)
            {
                case 0: return BuildChime();
                case 1: return BuildMarimba();
                case 2: return BuildDroplet();
                case 3: return BuildSuccess();
                default: return BuildSoftBell();
            }
        }

        static float[] Alloc(double seconds)
        {
            return new float[(int)(SampleRate * seconds)];
        }

        static void AddTone(float[] buf, double startSec, double durSec, double freq, double amp, double attackSec, double decayRate, double[] overtoneRatios, double[] overtoneAmps)
        {
            int start = Math.Max(0, (int)(startSec * SampleRate));
            int end = Math.Min(buf.Length, start + (int)(durSec * SampleRate));
            double twoPi = Math.PI * 2.0;
            for (int i = start; i < end; i++)
            {
                double t = (i - start) / (double)SampleRate;
                double attack = attackSec > 0 ? Math.Min(1.0, t / attackSec) : 1.0;
                double env = attack * Math.Exp(-decayRate * t);
                double remain = durSec - t;
                if (remain < 0.04) env *= Math.Max(0.0, remain / 0.04);
                double v = Math.Sin(twoPi * freq * t);
                if (overtoneRatios != null && overtoneAmps != null)
                {
                    for (int k = 0; k < overtoneRatios.Length; k++)
                        v += overtoneAmps[k] * Math.Sin(twoPi * freq * overtoneRatios[k] * t) * Math.Exp(-decayRate * (0.45 + 0.35 * k) * t);
                }
                buf[i] += (float)(amp * env * v);
            }
        }

        static float[] Normalize(float[] buf, float peakTarget)
        {
            float max = 0f;
            for (int i = 0; i < buf.Length; i++)
            {
                float a = Math.Abs(buf[i]);
                if (a > max) max = a;
            }
            if (max > 1e-6f)
            {
                float gain = peakTarget / max;
                for (int i = 0; i < buf.Length; i++) buf[i] *= gain;
            }
            return buf;
        }

        // 0: 清脆风铃 (~1.85s) — C6 E6 G6 C7 空灵风铃琶音 + 悠长微光余韵
        static float[] BuildChime()
        {
            var buf = Alloc(1.85);
            double[] ratios = { 2.0, 2.756, 5.404 };
            double[] amps = { 0.32, 0.14, 0.05 };
            AddTone(buf, 0.00, 1.80, 1046.50, 0.50, 0.005, 2.1, ratios, amps);
            AddTone(buf, 0.14, 1.68, 1318.51, 0.48, 0.005, 2.1, ratios, amps);
            AddTone(buf, 0.28, 1.54, 1567.98, 0.46, 0.005, 2.2, ratios, amps);
            AddTone(buf, 0.44, 1.38, 2093.00, 0.44, 0.006, 2.3, ratios, amps);
            return Normalize(buf, 0.88f);
        }

        // 1: 柔和木琴 (~1.75s) — G5 B5 D6 G6 温暖木琴共鸣
        static float[] BuildMarimba()
        {
            var buf = Alloc(1.75);
            double[] ratios = { 2.0, 3.98 };
            double[] amps = { 0.18, 0.08 };
            AddTone(buf, 0.00, 1.65, 783.99, 0.56, 0.004, 2.5, ratios, amps);
            AddTone(buf, 0.14, 1.55, 987.77, 0.54, 0.004, 2.5, ratios, amps);
            AddTone(buf, 0.28, 1.42, 1174.66, 0.52, 0.004, 2.5, ratios, amps);
            AddTone(buf, 0.44, 1.28, 1567.98, 0.50, 0.005, 2.4, ratios, amps);
            return Normalize(buf, 0.88f);
        }

        // 2: 轻快水滴 (~1.65s) — 三连清澈水滴上扬滑音 + 晶莹余波
        static float[] BuildDroplet()
        {
            var buf = Alloc(1.65);
            AddDrop(buf, 0.00, 0.45, 520.0, 1180.0, 0.72, 6.5);
            AddDrop(buf, 0.18, 0.52, 680.0, 1480.0, 0.78, 5.8);
            AddDrop(buf, 0.38, 0.65, 880.0, 1860.0, 0.70, 4.6);
            AddTone(buf, 0.42, 1.20, 1760.0, 0.24, 0.020, 2.8, new[] { 1.5, 2.0 }, new[] { 0.16, 0.10 });
            return Normalize(buf, 0.88f);
        }

        static void AddDrop(float[] buf, double startSec, double durSec, double fStart, double fEnd, double amp, double decay)
        {
            int start = Math.Max(0, (int)(startSec * SampleRate));
            int end = Math.Min(buf.Length, start + (int)(durSec * SampleRate));
            double phase = 0.0;
            double twoPi = Math.PI * 2.0;
            for (int i = start; i < end; i++)
            {
                double t = (i - start) / (double)SampleRate;
                double progress = 1.0 - Math.Exp(-14.0 * t);
                double freq = fStart + (fEnd - fStart) * progress;
                phase += twoPi * freq / SampleRate;
                double attack = Math.Min(1.0, t / 0.004);
                double env = attack * Math.Exp(-decay * t);
                double remain = durSec - t;
                if (remain < 0.03) env *= Math.Max(0.0, remain / 0.03);
                buf[i] += (float)(amp * env * (Math.Sin(phase) + 0.15 * Math.Sin(phase * 2.0)));
            }
        }

        // 3: 欢快成功 (~1.90s) — C5 E5 G5 C6 E6 愉悦完成和弦分解
        static float[] BuildSuccess()
        {
            var buf = Alloc(1.90);
            double[] ratios = { 2.0, 3.0 };
            double[] amps = { 0.26, 0.10 };
            AddTone(buf, 0.00, 1.85, 523.25, 0.44, 0.005, 2.1, ratios, amps);
            AddTone(buf, 0.12, 1.74, 659.25, 0.46, 0.005, 2.1, ratios, amps);
            AddTone(buf, 0.24, 1.62, 783.99, 0.48, 0.005, 2.1, ratios, amps);
            AddTone(buf, 0.38, 1.48, 1046.50, 0.54, 0.006, 2.0, ratios, amps);
            AddTone(buf, 0.54, 1.32, 1318.51, 0.46, 0.008, 2.2, ratios, amps);
            return Normalize(buf, 0.88f);
        }

        // 4: 极简轻叮 (~1.85s) — 纯净 A5 + 八度水晶轻叮，悠长宁静渐弱
        static float[] BuildSoftBell()
        {
            var buf = Alloc(1.85);
            double[] ratios = { 2.0, 3.0, 4.02 };
            double[] amps = { 0.38, 0.14, 0.05 };
            AddTone(buf, 0.00, 1.82, 880.00, 0.72, 0.006, 1.9, ratios, amps);
            AddTone(buf, 0.08, 1.72, 1318.51, 0.22, 0.015, 2.2, new[] { 2.0 }, new[] { 0.18 });
            return Normalize(buf, 0.88f);
        }

        static byte[] EncodeWav(float[] samples, double volume)
        {
            int dataBytes = samples.Length * 2;
            byte[] wav = new byte[44 + dataBytes];
            // RIFF header
            wav[0] = (byte)'R'; wav[1] = (byte)'I'; wav[2] = (byte)'F'; wav[3] = (byte)'F';
            WriteInt32(wav, 4, 36 + dataBytes);
            wav[8] = (byte)'W'; wav[9] = (byte)'A'; wav[10] = (byte)'V'; wav[11] = (byte)'E';
            wav[12] = (byte)'f'; wav[13] = (byte)'m'; wav[14] = (byte)'t'; wav[15] = (byte)' ';
            WriteInt32(wav, 16, 16); // PCM chunk size
            WriteInt16(wav, 20, 1);  // PCM format
            WriteInt16(wav, 22, 1);  // Mono
            WriteInt32(wav, 24, SampleRate);
            WriteInt32(wav, 28, SampleRate * 2);
            WriteInt16(wav, 32, 2);
            WriteInt16(wav, 34, 16);
            wav[36] = (byte)'d'; wav[37] = (byte)'a'; wav[38] = (byte)'t'; wav[39] = (byte)'a';
            WriteInt32(wav, 40, dataBytes);

            // Perceptual curve so low volumes feel smooth and natural
            double scale = Math.Pow(Math.Max(0.05, Math.Min(1.0, volume)), 1.35) * 32767.0;
            int offset = 44;
            for (int i = 0; i < samples.Length; i++)
            {
                int v = (int)Math.Round(samples[i] * scale);
                if (v > 32767) v = 32767;
                else if (v < -32768) v = -32768;
                wav[offset++] = (byte)(v & 0xFF);
                wav[offset++] = (byte)((v >> 8) & 0xFF);
            }
            return wav;
        }

        static void WriteInt32(byte[] buf, int offset, int value)
        {
            buf[offset] = (byte)(value & 0xFF);
            buf[offset + 1] = (byte)((value >> 8) & 0xFF);
            buf[offset + 2] = (byte)((value >> 16) & 0xFF);
            buf[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        static void WriteInt16(byte[] buf, int offset, short value)
        {
            buf[offset] = (byte)(value & 0xFF);
            buf[offset + 1] = (byte)((value >> 8) & 0xFF);
        }
    }
}
