using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LinkHarbor
{
    sealed partial class MainForm
    {
        float uiScale=1;
        Icon appIcon;
        NotifyIcon trayIcon;
        ContextMenuStrip trayMenu;
        FormWindowState stateBeforeTray=FormWindowState.Normal;
        bool trayTipShown, liveResizing;
        MeshPanel surface;
        Panel body, topbar, hero;
        Card inputCard, mediaCard, transferCard, saveCard, networkCard;
        WorkflowStrip workflow;
        Label footer, localBadge;
        SoftButton homeNav, taskNav, settingsNav, prefNav, helpNav;
        SoftButton[] railActions;
        readonly ToolTip tips = new ToolTip { AutoPopDelay=9000, InitialDelay=450, ReshowDelay=150 };
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr hWnd,int msg,IntPtr wParam,string lParam);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd,int msg,IntPtr wParam,IntPtr lParam);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int value,int size);
        int S(float n){return (int)Math.Round(n*uiScale);}
        void Place(Control c,float x,float y,float w,float h){c.Bounds=Rectangle.FromLTRB(S(x),S(y),S(x+w),S(y+h));}
        readonly Dictionary<Tuple<string,float,bool>,Font> fonts=new Dictionary<Tuple<string,float,bool>,Font>();
        Font TextFont(float size,bool bold=false,string family="Microsoft YaHei UI")
        {
            var key=Tuple.Create(family,size,bold);
            Font font;
            if(!fonts.TryGetValue(key,out font))
            {
                font=new Font(family,size,bold?FontStyle.Bold:FontStyle.Regular);
                fonts.Add(key,font);
            }
            return font;
        }
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if(!disposing)return;
            if(trayIcon!=null){trayIcon.Visible=false;trayIcon.Dispose();trayIcon=null;}
            if(trayMenu!=null){trayMenu.Dispose();trayMenu=null;}
            if(appIcon!=null){appIcon.Dispose();appIcon=null;}
            if(log!=null)log.Dispose();
            tips.Dispose();
            foreach(var font in fonts.Values)font.Dispose();
            fonts.Clear();
        }
        Label LabelAt(Control p,string text,int x,int y,int w,int h,float size,Color color,bool bold)
        {
            var c=new Label{Text=text,Font=TextFont(size,bold),ForeColor=color,BackColor=Color.Transparent,AutoEllipsis=true};Place(c,x,y,w,h);p.Controls.Add(c);return c;
        }
        SoftButton ButtonAt(Control p,string text,int x,int y,int w,int h,bool primary,string icon=null)
        {
            var b=new SoftButton{Text=text,Primary=primary,Symbol=icon,Font=TextFont(9,primary),AccessibleName=String.IsNullOrEmpty(text)?icon:text};Place(b,x,y,w,h);p.Controls.Add(b);return b;
        }
        Card MakeCard(Control p){var c=new Card();p.Controls.Add(c);return c;}
        const string CookieDropHint = "可拖入多个 Cookie .txt 文件，按链接自动匹配";

        event Action CookieBindingsChanged;
        void AddCookieFiles(string[] paths)
        {
            var valid=new List<string>();
            var rejected=new List<string>();
            foreach(string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if(SiteCookieFile.Read(path).HasCookies){valid.Add(path);continue;}
                }
                catch(IOException) { }
                catch(UnauthorizedAccessException) { }
                rejected.Add(Path.GetFileName(path));
            }
            if(valid.Count>0 && ChangeCookieBindings(s=>s.UpdateCookieFiles(valid.ToArray())))
                SetStatus("已绑定 Cookie 文件","已添加 "+valid.Count+" 个文件，解析时按网站匹配。");
            if(rejected.Count>0)
            {
                string message="未能读取有效的 Netscape Cookie："+String.Join("、",rejected);
                SetStatus(valid.Count==0?"未添加 Cookie 文件":"部分文件未绑定",message);
                AppendLog(message);
            }
        }

        bool ChangeCookieBindings(Action<Settings> change)
        {
            var state=new Settings{CookieFiles=cookieFiles};
            change(state);
            bool saved=true;
            try
            {
                if(!diagnostics)Settings.Update(settingsFile,s=>{change(s);state=s;});
            }
            catch (Exception ex)
            {
                saved=false;
                SetStatus("Cookie 绑定仅本次生效","无法保存绑定设置，请检查文件权限。");
                AppendLog("Cookie 绑定设置保存失败："+ex.Message);
            }
            ShowCookieBindings(state.BoundCookieFiles());
            return saved;
        }

        void ShowCookieBindings(string[] paths)
        {
            cookieFiles=paths;
            int missing=paths.Count(p=>!File.Exists(p));
            bool authorized=false;
            try
            {
                authorized=!diagnostics && File.Exists(AppPaths.BilibiliCookies) && SiteCookieFile.ReadSites(AppPaths.BilibiliCookies)
                    .Any(site=>site.Value && Arguments.HostMatches(site.Key,"bilibili.com"));
            }
            catch(IOException){}catch(UnauthorizedAccessException){}
            string hint=authorized?"已启用 B 站网页授权（可继续拖入 Cookie .txt）":CookieDropHint;
            cookieLabel.Text=paths.Length==0 ? hint : paths.Length==1 ? "已绑定："+Path.GetFileName(paths[0]) :
                "已绑定 "+paths.Length+" 个 Cookie 文件 · 按链接匹配";
            if(missing>0)cookieLabel.Text+="（"+missing+" 个文件不可用）";
            tips.SetToolTip(cookieLabel,(paths.Length==0 ? hint :
                "同站点优先使用最近添加的有效文件："+Environment.NewLine+
                String.Join(Environment.NewLine,paths.Reverse().Select(p=>Path.GetFileName(p)+(File.Exists(p)?"":"（不可用）"))))+(authorized && paths.Length>0?Environment.NewLine+"已启用 B 站网页授权":""));
            clearCookies.Enabled=!busy && paths.Length>0;
            if(CookieBindingsChanged!=null)CookieBindingsChanged();
        }

        void EnableCookieDrop(Control control)
        {
            Theme.EnableDrop(control,CookieFileDrag,CookieFileDrop);
        }

        string[] DroppedCookieFiles(DragEventArgs e)
        {
            if (busy || (e.AllowedEffect & DragDropEffects.Copy) == 0 || e.Data == null) return null;
            var files = e.Data.GetData(DataFormats.FileDrop, false) as string[];
            if(files==null)return null;
            var textFiles=files.Where(p=>p.EndsWith(".txt",StringComparison.OrdinalIgnoreCase) && File.Exists(p)).ToArray();
            return textFiles.Length==0?null:textFiles;
        }

        void CookieFileDrag(object sender, DragEventArgs e)
        {
            e.Effect = DroppedCookieFiles(e) == null ? DragDropEffects.None : DragDropEffects.Copy;
        }

        void CookieFileDrop(object sender, DragEventArgs e)
        {
            var paths=DroppedCookieFiles(e);
            e.Effect = paths==null ? DragDropEffects.None : DragDropEffects.Copy;
            if(paths!=null)AddCookieFiles(paths);
        }

        TextBox TextAt(Control p,string placeholder,bool readOnly=false,bool multiline=false)
        {
            var box=MakeCard(p);box.Radius=15;box.FillColor=Color.White;box.InteractiveBorder=true;
            var t=new TextBox{Font=TextFont(10),ForeColor=Ink,BackColor=Color.White,BorderStyle=BorderStyle.None,ReadOnly=readOnly,AccessibleName=placeholder,Multiline=multiline,AcceptsReturn=multiline,ScrollBars=multiline?ScrollBars.Vertical:ScrollBars.None,MaxLength=1048576};box.Controls.Add(t);
            box.Resize+=(s,e)=>{t.SetBounds(S(15),multiline?S(8):Math.Max(S(8),(box.Height-t.PreferredHeight)/2),Math.Max(S(20),box.Width-S(30)),multiline?Math.Max(S(24),box.Height-S(16)):t.PreferredHeight);};
            if(!multiline)t.HandleCreated+=(s,e)=>SendMessage(t.Handle,0x1501,(IntPtr)1,placeholder);
            else
            {
                var hint=new Label{Text=placeholder,Font=t.Font,ForeColor=Muted,BackColor=Color.White};box.Controls.Add(hint);hint.BringToFront();
                box.Resize+=(s,e)=>hint.Bounds=new Rectangle(S(15),S(8),Math.Max(S(20),box.Width-S(48)),box.Height-S(16));
                Action updateHint=()=>hint.Visible=t.TextLength==0&&!t.Focused;
                t.TextChanged+=(s,e)=>updateHint();t.GotFocus+=(s,e)=>updateHint();t.LostFocus+=(s,e)=>updateHint();hint.Click+=(s,e)=>t.Focus();
            }

            return t;
        }
        ChoiceBox ComboAt(Control p){var c=new ChoiceBox{Font=TextFont(9.5f)};p.Controls.Add(c);return c;}

        void BuildInterface()
        {
            using(var g=CreateGraphics())uiScale=g.DpiX/96f;
            DoubleBuffered=true;
            Text="拾链 " + AppInfo.DisplayVersion + " · 视频解析下载";Font=TextFont(10);ForeColor=Ink;BackColor=Color.FromArgb(170,188,224);
            KeyPreview=true;FormBorderStyle=FormBorderStyle.None;AutoScaleMode=AutoScaleMode.None;Padding=new Padding(S(6));
            MinimumSize=new Size(S(760),S(480));ClientSize=new Size(S(1180),S(748));StartPosition=FormStartPosition.CenterScreen;
            var screen=Screen.FromControl(this).WorkingArea;Size=new Size(Math.Min(Width,screen.Width-S(30)),Math.Min(Height,screen.Height-S(30)));
            MaximizedBounds=screen;
            using(var stream=typeof(MainForm).Assembly.GetManifestResourceStream("LinkHarbor.AppIcon"))
            using(var source=new Icon(stream))appIcon=(Icon)source.Clone();
            Icon=appIcon;
            InitializeTray();
            surface=new MeshPanel{Dock=DockStyle.Fill};Controls.Add(surface);
            surface.Resize+=(s,e)=>{if(!liveResizing)ApplyCorners();LayoutShell();};
            ResizeBegin+=(s,e)=>{
                liveResizing=true;
                if(surface!=null)surface.FastResize=true;
                var oldForm=Region;if(oldForm!=null){Region=null;oldForm.Dispose();}
                if(surface!=null){var oldSurf=surface.Region;if(oldSurf!=null){surface.Region=null;oldSurf.Dispose();}}
            };
            ResizeEnd+=(s,e)=>{
                liveResizing=false;
                if(surface!=null)surface.FastResize=false;
                ApplyCorners();
                LayoutShell();
                LayoutWorkspace();
                if(surface!=null){surface.PrepareBackground(true);surface.Invalidate(true);}
            };

            topbar=new Panel{BackColor=Color.Transparent};surface.Controls.Add(topbar);
            var logo=ButtonAt(topbar,"",0,0,42,42,false,"link");logo.AccessibleName="拾链首页";logo.Click+=(s,e)=>Navigate("home");
            var wordmark=LabelAt(topbar,"拾链",54,2,70,27,16,Ink,true);
            var versionLabel=LabelAt(topbar,AppInfo.DisplayVersion + " · 正式版",55,30,120,14,7,Muted,false);
            workflow=new WorkflowStrip{Font=TextFont(8.5f)};topbar.Controls.Add(workflow);
            var minimize=ButtonAt(topbar,"",0,0,32,32,false,"min");tips.SetToolTip(minimize,"最小化到托盘");minimize.Click+=(s,e)=>{if(diagnostics)WindowState=FormWindowState.Minimized;else HideToTray();};
            var maximize=ButtonAt(topbar,"",0,0,32,32,false,"max");tips.SetToolTip(maximize,"最大化");maximize.Click+=(s,e)=>ToggleMaximize();
            var close=ButtonAt(topbar,"",0,0,32,32,false,"close");tips.SetToolTip(close,"关闭");close.Click+=(s,e)=>Close();
            topbar.Resize+=(s,e)=>{float w=topbar.Width/uiScale;Place(workflow,Math.Max(190,(w-470)/2),2,400,42);Place(minimize,w-112,6,32,32);Place(maximize,w-75,6,32,32);Place(close,w-38,6,32,32);};
            foreach(Control drag in new Control[]{topbar,wordmark,versionLabel,workflow})
            {
                drag.MouseDown+=DragWindow;drag.MouseMove+=ContinueWindowDrag;
                drag.MouseUp+=(s,e)=>dragOrigin=null;drag.DoubleClick+=(s,e)=>{dragOrigin=null;ToggleMaximize();};
            }
            Resize+=(s,e)=>{
                if(!diagnostics && WindowState==FormWindowState.Minimized){HideToTray();return;}
                if(WindowState!=FormWindowState.Minimized)stateBeforeTray=WindowState;
                bool zoomed=WindowState==FormWindowState.Maximized;
                maximize.Symbol=zoomed?"restore":"max";maximize.AccessibleName=zoomed?"向下还原":"最大化";
                tips.SetToolTip(maximize,maximize.AccessibleName);maximize.Invalidate();
            };

            homeNav=Rail("home","下载工作台",195);homeNav.Selected=true;homeNav.Click+=(s,e)=>Navigate("home");
            taskNav=Rail("download","当前下载任务",247);taskNav.Click+=(s,e)=>Navigate("task");
            var folderNav=Rail("folder","打开下载文件夹",299);folderNav.Click+=(s,e)=>OpenFolder();
            settingsNav=Rail("network","网络与登录设置",351);settingsNav.Click+=(s,e)=>Navigate("settings");
            var logNav=Rail("log","查看任务日志",403);logNav.Click+=(s,e)=>ShowLog();
            prefNav=Rail("gear","程序设置 · 关闭行为、目录与 Cookie",0);prefNav.Click+=(s,e)=>ShowPreferences();
            helpNav=Rail("help","注意 · 支持平台与使用说明",0);helpNav.Click+=(s,e)=>ShowHelp();
            railActions=new[]{homeNav,taskNav,folderNav,settingsNav,logNav};

            body=new Panel{BackColor=Color.Transparent};surface.Controls.Add(body);
            body.ClientSizeChanged+=(s,e)=>LayoutWorkspace();

            hero=new Panel{BackColor=Color.Transparent};body.Controls.Add(hero);
            var heroLead=LabelAt(hero,"你的视频收藏，从这里开始",0,0,440,20,9,Muted,false);
            var heroTitle=LabelAt(hero,"好内容，留在身边。",0,20,550,36,23,Ink,true);
            var heroCaption=LabelAt(hero,"一次收藏多个视频，把喜欢的内容保存到本地。",2,57,560,22,9,Muted,false);
            var sculpture=new LinkSculpture();hero.Controls.Add(sculpture);
            hero.Resize+=(s,e)=>{
                float w=hero.Width/uiScale,h=hero.Height/uiScale;
                bool full=h>=79;
                heroLead.Visible=full;
                Place(heroTitle,0,full?20:0,550,36);
                Place(heroCaption,2,full?57:37,560,22);
                heroCaption.Visible=h>=59;
                sculpture.Visible=w>=850 && h>=59;
                Place(sculpture,w-250,0,250,Math.Max(1,Math.Min(78,h)));
            };

            inputCard=MakeCard(body);
            var linkTitle=LabelAt(inputCard,"添加作品链接",22,12,125,25,10,Ink,true);
            var linkNote=LabelAt(inputCard,LinkHint,150,14,600,23,8.5f,Muted,false);
            url=TextAt(inputCard,"粘贴视频链接或整段分享文案",false,true);
            pasteButton=ButtonAt(inputCard,"粘贴",0,0,56,34,false);pasteButton.Click+=(s,e)=>PasteLinks();
            clearLink=ButtonAt(inputCard,"清除",0,0,76,40,false);clearLink.Name="ClearLink";
            parse=ButtonAt(inputCard,"解析链接",0,0,132,44,true,"arrow");
            inputCard.Resize+=(s,e)=>{
                float w=inputCard.Width/uiScale,h=inputCard.Height/uiScale;
                bool tight=h<103;
                float fieldTop=tight?31:42, fieldHeight=h-fieldTop-8, buttonHeight=tight?34:40;
                Place(linkTitle,22,tight?6:12,125,25);Place(linkNote,150,tight?8:14,w-172,23);
                Place(url.Parent,20,fieldTop,w-300,fieldHeight);
                float buttonTop=fieldTop+(fieldHeight-buttonHeight)/2;
                Place(pasteButton,w-273,buttonTop,57,buttonHeight);Place(clearLink,w-210,buttonTop,62,buttonHeight);Place(parse,w-140,buttonTop,120,buttonHeight);
            };
            clearLink.Click+=(s,e)=>{
                if(busy && batchPhase=="download"){url.Clear();url.Focus();return;}
                url.Clear();ClearBatch();SetStatus("准备就绪","输入视频链接后，点击“解析链接”。");url.Focus();
            };
            parse.Click+=(s,e)=>{
                if(busy && batchPhase=="download"){var _=AppendWhileDownloadingAsync();return;}
                StartOperation(ParseMedia);
            };
            url.TextChanged+=(s,e)=>{
                if(!busy && jobs.Count>0 && url.Text!=parsedInput){ClearBatch();SetStatus("链接已更改","点击“解析链接”获取这批视频的信息。");}
                int count=CountLinks(url.Text);
                linkNote.Text=count>0?(busy && batchPhase=="download"?"已识别 "+count+" 条有效链接 · 点击“追加任务”加入当前队列":"已识别 "+count+" 条有效链接 · 按 Ctrl+Enter 立即解析"):LinkHint;
                linkNote.ForeColor=count>0?Blue:Muted;
                clearLink.Enabled=(!busy && (url.TextLength>0 || jobs.Count>0)) || (busy && batchPhase=="download" && url.TextLength>0);
            };
            Theme.EnableDrop(inputCard,LinkDrag,LinkDrop);

            mediaCard=MakeCard(body);
            var mediaHeading=LabelAt(mediaCard,"视频与音频",22,14,120,25,11,Ink,true);
            var mediaChip=LabelAt(mediaCard,"自由选择下载内容",0,20,150,24,8,Muted,false);mediaChip.TextAlign=ContentAlignment.MiddleRight;
            glyph=new MediaGlyph();mediaCard.Controls.Add(glyph);Place(glyph,22,51,58,58);
            mediaTitle=LabelAt(mediaCard,"等待解析视频",106,60,400,48,13,Ink,true);
            mediaMeta=LabelAt(mediaCard,"解析后显示视频标题、时长与画质",107,105,400,22,8.5f,Muted,false);
            mode=ComboAt(mediaCard);mode.AccessibleName="下载内容";mode.Items.AddRange(new object[]{"视频 / 图集","仅音频 · 原格式","仅音频 · MP3","AAC · M4A"});mode.SelectedIndex=0;
            quality=ComboAt(mediaCard);quality.AccessibleName="最高画质";quality.Items.Add(new Quality{Label="解析后选择画质"});quality.SelectedIndex=0;
            videoCodec=ComboAt(mediaCard);videoCodec.AccessibleName="视频编码与封装";
            videoCodec.Items.AddRange(new object[]{"原始编码","H.264 · MP4","H.265 · MP4","MP4 快速封装","AV1 · MP4 直下","AV1 · MP4 转码"});videoCodec.SelectedIndex=0;
            tips.SetToolTip(videoCodec,"快速封装与 AV1 直下保留源编码。转码另存并保留原文件，耗时且有损。HDR 视频可使用原始编码。");
            modeHint=LabelAt(mediaCard,"",24,193,500,24,8,Muted,false);
            mediaCard.Resize+=(s,e)=>{
                float w=mediaCard.Width/uiScale,h=mediaCard.Height/uiScale,col=(w-64)/3;
                bool tight=h<190;
                float textLeft=tight?78:96,choicesTop=h-(tight?65:78),choiceHeight=tight?32:38;
                Place(mediaHeading,22,tight?7:14,120,25);Place(mediaChip,w-178,tight?9:16,154,23);
                Place(glyph,22,tight?36:51,tight?44:58,tight?44:58);
                Place(mediaTitle,textLeft,tight?33:48,w-textLeft-18,tight?28:34);
                Place(mediaMeta,textLeft,tight?62:85,w-textLeft-18,22);
                Place(mode,22,choicesTop,col,choiceHeight);Place(quality,32+col,choicesTop,col,choiceHeight);
                Place(videoCodec,42+2*col,choicesTop,col,choiceHeight);Place(modeHint,24,h-(tight?28:31),w-48,24);
            };
            glyph.Click+=PlayCompleted;mediaTitle.Click+=PlayCompleted;
            mode.SelectedIndexChanged+=(s,e)=>FormatChanged(false);
            videoCodec.SelectedIndexChanged+=(s,e)=>FormatChanged(true);

            transferCard=MakeCard(body);
            var taskHeading=LabelAt(transferCard,"当前任务 · 总进度",22,14,200,25,11,Ink,true);
            percent=LabelAt(transferCard,"—",0,60,110,44,26,Blue,true);percent.Font=TextFont(26,family:"Segoe UI");percent.TextAlign=ContentAlignment.MiddleRight;
            status=LabelAt(transferCard,"准备就绪",22,66,200,30,15,Ink,true);
            meter=new Meter();transferCard.Controls.Add(meter);
            detail=LabelAt(transferCard,"解析链接后，即可开始下载。",22,120,350,48,8.5f,Muted,false);
            download=ButtonAt(transferCard,"开始下载",22,176,220,40,true,"download");
            cancel=ButtonAt(transferCard,"取消全部",0,176,80,40,false);cancel.Enabled=false;
            transferCard.Resize+=(s,e)=>{
                float w=transferCard.Width/uiScale,h=transferCard.Height/uiScale;
                bool tight=h<190;
                float meterTop=tight?75:93,buttonTop=h-(tight?42:49),buttonHeight=tight?32:36;
                Place(taskHeading,22,tight?7:14,Math.Min(200,w-145),25);
                Place(percent,w-133,tight?26:38,110,48);Place(status,22,tight?37:51,w-160,30);
                Place(meter,22,meterTop,w-44,6);Place(detail,22,meterTop+11,w-44,buttonTop-meterTop-13);
                Place(download,22,buttonTop,w-134,buttonHeight);Place(cancel,w-100,buttonTop,78,buttonHeight);
            };
            download.Click+=(s,e)=>StartOperation(DownloadMedia);cancel.Click+=(s,e)=>CancelOperation();

            saveCard=MakeCard(body);
            var saveHeading=LabelAt(saveCard,"保存位置",22,14,180,27,11,Ink,true);
            folder=TextAt(saveCard,"下载文件夹",true);
            browse=ButtonAt(saveCard,"更改位置",22,108,112,36,false);
            var open=ButtonAt(saveCard,"打开文件夹",0,120,148,36,false,"folder");
            saveCard.Resize+=(s,e)=>{
                float w=saveCard.Width/uiScale,h=saveCard.Height/uiScale;
                bool tight=h<164;
                Place(saveHeading,22,tight?8:14,180,27);Place(folder.Parent,20,tight?40:51,w-40,tight?34:40);
                float browseWidth=Math.Min(112,(w-52)*.45f), openWidth=Math.Min(148,w-52-browseWidth);
                Place(browse,22,tight?82:100,browseWidth,34);Place(open,w-20-openWidth,tight?82:100,openWidth,34);
            };
            browse.Click+=(s,e)=>{using(var picker=new FolderBrowserDialog{Description="选择视频的本地保存位置",SelectedPath=folder.Text})if(picker.ShowDialog(this)==DialogResult.OK){folder.Text=picker.SelectedPath;SaveSettings();}};
            open.Click+=(s,e)=>OpenFolder();
            folder.TextChanged+=(s,e)=>tips.SetToolTip(folder,folder.Text);
            Theme.EnableDrop(saveCard,(s,e)=>e.Effect=!busy && Theme.DroppedFolder(e)!=null?DragDropEffects.Copy:DragDropEffects.None,
                (s,e)=>{string path=Theme.DroppedFolder(e);if(busy || path==null)return;
                    folder.Text=path;SaveSettings();SetStatus("已更新保存位置",path);});

            networkCard=MakeCard(body);network=networkCard;
            var networkTitle=LabelAt(networkCard,"网络与登录",22,14,90,27,11,Ink,true);
            networkTitle.TextAlign=ContentAlignment.MiddleLeft;
            cookieLabel=LabelAt(networkCard,CookieDropHint,118,14,200,27,8,Muted,false);
            cookieLabel.TextAlign=ContentAlignment.MiddleLeft;
            var manage=ButtonAt(networkCard,"管理 Cookie",0,100,106,34,false);
            manage.Name="ManageCookies";
            manage.Click+=(s,e)=>{using(var dialog=CreateCookieManager())dialog.ShowDialog(this);};
            loginButton=ButtonAt(networkCard,"网页登录授权",0,12,106,32,false);
            var sites=new ContextMenuStrip{Font=TextFont(9.5f)};
            Theme.StyleMenu(sites);
            foreach(string name in new[]{"抖音","小红书","快手","微博","哔哩哔哩","微信公众号"})
            {
                string site=name;
                var item=new ToolStripMenuItem(name,null,(s,e)=>StartOperation(token=>AuthorizeSite(site),isAuthorization:true)){Padding=new Padding(6,5,14,5)};
                sites.Items.Add(item);
            }
            loginButton.Click+=(s,e)=>sites.Show(loginButton,0,loginButton.Height+S(4));
            loginButton.Disposed+=(s,e)=>sites.Dispose();
            editable.Add(loginButton);
            bypassDomestic=new CheckBox{Text="国内站点直连（抖音、小红书、快手、微博、B站）",Font=TextFont(8),BackColor=Color.Transparent};
            tips.SetToolTip(bypassDomestic,"国内站点直连，海外站点使用上方代理。");
            networkCard.Controls.Add(bypassDomestic);
            proxy=TextAt(networkCard,"代理（可选）  http://127.0.0.1:7890");
            cookiesButton=ButtonAt(networkCard,"添加 Cookie 文件",22,100,160,34,false);
            clearCookies=ButtonAt(networkCard,"清除全部",190,100,78,34,false);
            var cookieHelp=ButtonAt(networkCard,"如何获取？",0,100,106,34,false);cookieHelp.Click+=(s,e)=>ShowNetworkHelp();
            networkCard.Resize+=(s,e)=>{
                float w=networkCard.Width/uiScale,h=networkCard.Height/uiScale;
                bool tight=h<164;
                Place(networkTitle,22,tight?8:14,90,27);Place(cookieLabel,118,tight?8:14,w-252,27);
                Place(loginButton,w-126,tight?6:12,106,tight?30:32);
                Place(proxy.Parent,20,tight?40:51,w-40,tight?34:40);
                // Preserve the outer margins and three gaps at the narrowest two-column layout.
                float buttonScale=Math.Min(1f,(w-22-20-3*8)/(144+94+106+106));
                float addWidth=144*buttonScale, actionWidth=106*buttonScale;
                float buttonTop=tight?80:100, buttonHeight=tight?30:34;
                Place(cookiesButton,22,buttonTop,addWidth,buttonHeight);
                Place(clearCookies,22+addWidth+8,buttonTop,94*buttonScale,buttonHeight);
                Place(manage,w-20-2*actionWidth-8,buttonTop,actionWidth,buttonHeight);
                Place(cookieHelp,w-20-actionWidth,buttonTop,actionWidth,buttonHeight);
                bypassDomestic.Text=w<400?"国内站点直连（含快手、微博）":"国内站点直连（抖音、小红书、快手、微博、B站）";
                Place(bypassDomestic,22,buttonTop+buttonHeight+6,w-44,22);
            };
            cookiesButton.Click+=(s,e)=>PickCookieFiles(this);
            tips.SetToolTip(clearCookies,"清除所有手动绑定的 Cookie 文件");
            ConfirmClear(clearCookies,()=>ChangeCookieBindings(state=>state.UpdateCookieFiles(new string[0])));
            EnableCookieDrop(networkCard);
            proxy.Leave+=(s,e)=>SaveSettings();

            footer=LabelAt(body,"本地保存  ·  原始画质  ·  自动合并音视频",2,0,600,24,8,Muted,false);
            localBadge=LabelAt(body,"POWERED BY YT-DLP",0,0,180,24,7.5f,Muted,false);localBadge.Font=TextFont(7.5f,family:"Segoe UI");localBadge.TextAlign=ContentAlignment.MiddleRight;
            log=new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,WordWrap=true,Font=TextFont(10,family:"Consolas"),BackColor=Color.White,ForeColor=Ink,BorderStyle=BorderStyle.None,Dock=DockStyle.Fill,MaxLength=0};
            editable.AddRange(new Control[]{url,pasteButton,clearLink,parse,mode,quality,videoCodec,browse,proxy,cookiesButton,manage,clearCookies,bypassDomestic});
            LayoutShell();LayoutWorkspace();
            Load+=(s,e)=>{ApplyCorners();LayoutShell();LayoutWorkspace();surface.PrepareBackground();};
        }

        async System.Threading.Tasks.Task AuthorizeSite(string site)
        {
            bool bilibili=site=="哔哩哔哩";
            string url=new Dictionary<string,string>{{"抖音","https://www.douyin.com/"},{"小红书","https://www.xiaohongshu.com/"},
                {"快手","https://www.kuaishou.com/"},{"微博","https://weibo.com/"},{"哔哩哔哩","https://www.bilibili.com/"},
                {"微信公众号","https://mp.weixin.qq.com/"}}[site];
            try
            {
                using(AppPaths.LockBrowserProfile())
                {
                    string browser;
                    string exe=AppPaths.BrowserExecutable(out browser);
                    if(exe==null)throw new InvalidOperationException("请先安装 Edge 或 Chrome。");
                    string profile=bilibili ? Path.Combine(AppPaths.BrowserProfilePath,"bilibili",browser) : Path.Combine(AppPaths.BrowserProfilePath,browser);
                    string route=Arguments.EffectiveProxy(url,proxy.Text,bypassDomestic.Checked);
                    if(route.Length>0 && (!Uri.IsWellFormedUriString(route,UriKind.Absolute) || new Uri(route).UserInfo.Length>0))
                        throw new InvalidOperationException("网页登录需要有效且不含用户名密码的代理地址。");
                    string args="--no-first-run --no-default-browser-check --disable-background-mode "+
                        Arguments.Quote("--user-data-dir="+profile)+" "+(route.Length==0?"--no-proxy-server":Arguments.Quote("--proxy-server="+route))+" "+url;
                    using(var proc=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe,args){UseShellExecute=false}))
                    {
                        SetStatus("网页登录","请在专用浏览器中登录"+site+"，关闭浏览器窗口后再解析。");
                        await System.Threading.Tasks.Task.Run(()=>proc.WaitForExit());
                    }
                    if(bilibili)
                    {
                        if(!IsDisposed)SetStatus("正在保存授权","正在读取刚才登录的 B 站专用浏览器。");
                        var exportArgs=new List<string>{Path.Combine(engine.ToolsPath,"browser-media.cjs"),"--export-cookies",exe,profile,".bilibili.com",AppPaths.BilibiliCookies};
                        var result=await engine.RunTool("node.exe",exportArgs,System.Threading.CancellationToken.None,null,true);
                        if(result.Code!=0)throw new IOException("未能更新 B 站授权。"+result.Error);
                        if(!File.Exists(AppPaths.BilibiliCookies))throw new IOException("未找到有效的 B 站 Cookie，请重新打开授权窗口，完成登录后再关闭。");
                    }
                }
                if(!IsDisposed)SetStatus(bilibili?"已保存 B 站 Cookie":"授权窗口已关闭","可以粘贴作品链接并解析。");
            }
            catch(Exception ex)
            {
                if(IsDisposed)return;
                SetStatus("网页登录授权失败",ex.Message);
                AppendLog(site+" 网页登录授权失败："+ex.Message);
                if(!closePending)MessageBox.Show(this,ex.Message,"网页登录授权");
            }
        }
        SoftButton Rail(string icon,string title,int y)
        {
            var b=ButtonAt(surface,"",20,y,40,40,false,icon);b.AccessibleName=title;tips.SetToolTip(b,title);return b;
        }
        void LayoutShell()
        {
            if(body==null || WindowState==FormWindowState.Minimized)return;
            surface.SuspendLayout();
            try
            {
                float w=surface.ClientSize.Width/uiScale,h=surface.ClientSize.Height/uiScale;
                float left=w<900?72:96,right=w<900?14:26;
                float top=Math.Min(86,62+Math.Max(0,h-480)*.1f),bottom=h<520?4:12;
                Place(topbar,20,(top-49)/2,w-40,49);
                Place(body,left,top,w-left-right,h-top-bottom);
                float railTop=Math.Min(195,(h-288)/2);
                for(int i=0;i<railActions.Length;i++)Place(railActions[i],20,railTop+52*i,40,40);
                Place(prefNav,20,h-115,40,40);
                Place(helpNav,20,h-67,40,40);
            }
            finally{surface.ResumeLayout(false);}
        }
        void ApplyCorners()
        {
            if(surface==null||Width<1||Height<1)return;
            try { int pref = 1; DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int)); } catch { }
            using(var path=Theme.Round(new RectangleF(0,0,Width,Height),S(WindowState==FormWindowState.Maximized?0:30)))
            {var old=Region;Region=new Region(path);if(old!=null)old.Dispose();}
            if(surface.Width>0&&surface.Height>0)using(var path=Theme.Round(new RectangleF(0,0,surface.Width,surface.Height),S(24)))
            {var old=surface.Region;surface.Region=new Region(path);if(old!=null)old.Dispose();}
        }
        void LayoutWorkspace()
        {
            if(localBadge==null)return;
            body.SuspendLayout();
            try
            {
                float w=body.ClientSize.Width/uiScale,h=body.ClientSize.Height/uiScale;
                float gap=Math.Max(8,Math.Min(16,(h-280)/20));
                float footerSpace=h>=450?28:0;
                const float minInput=84,minMedia=156,minSettings=144;
                float extra=h-(minInput+minMedia+minSettings+2*gap+footerSpace);
                float heroSpace=extra>=92?Math.Min(88,extra-48):0;
                float density=Math.Min(1,Math.Max(0,(extra-heroSpace)/100));
                float inputHeight=minInput+28*density,mediaHeight=minMedia+44*density,settingsHeight=minSettings+28*density;
                float start=Math.Max(0,(extra-heroSpace-100*density)/2);
                hero.Visible=heroSpace>0;
                if(heroSpace>0)Place(hero,2,start,w-4,heroSpace-6);
                float y=start+heroSpace;
                Place(inputCard,0,y,w,inputHeight);
                y+=inputHeight+gap;
                float mediaWidth=(w-gap)*.57f;
                Place(mediaCard,0,y,mediaWidth,mediaHeight);
                Place(transferCard,mediaWidth+gap,y,w-mediaWidth-gap,mediaHeight);
                y+=mediaHeight+gap;
                float networkWidth=Math.Max(398,(w-gap)*.52f),saveWidth=w-gap-networkWidth;
                Place(saveCard,0,y,saveWidth,settingsHeight);
                Place(networkCard,saveWidth+gap,y,networkWidth,settingsHeight);
                footer.Visible=localBadge.Visible=footerSpace>0;
                if(footerSpace>0)
                {
                    y+=settingsHeight+4;
                    Place(footer,2,y,w-200,24);Place(localBadge,w-180,y,180,24);
                }
            }
            finally{body.ResumeLayout(false);}
        }
        void Navigate(string target)
        {
            homeNav.Selected=target=="home";taskNav.Selected=target=="task";settingsNav.Selected=target=="settings";
            homeNav.Invalidate();taskNav.Invalidate();settingsNav.Invalidate();
            if(target=="home"){url.Focus();}
            else if(target=="task"){ShowTasks();}
            else {proxy.Focus();}
        }
        void ValidateInterfaceLayout()
        {
            if(body.VerticalScroll.Visible || body.HorizontalScroll.Visible || !surface.ClientRectangle.Contains(body.Bounds))
                throw new Exception("Workspace does not fit the window");
            foreach(Control child in body.Controls)
            {
                if(child is SoftButton)throw new Exception("Duplicate top navigation row is still present");
                if(child.Visible && !body.ClientRectangle.Contains(child.Bounds))
                    throw new Exception("Workspace content clipped: "+child.GetType().Name+" "+child.Bounds+" in "+body.ClientSize+" (window "+ClientSize+")");
            }
            var cards=new[]{inputCard,mediaCard,transferCard,saveCard,networkCard};
            for(int i=0;i<cards.Length;i++)
                if(!cards[i].Visible || cards.Skip(i+1).Any(c=>c.Bounds.IntersectsWith(cards[i].Bounds)))
                    throw new Exception("Workspace cards hidden or overlapping");
            foreach(Control panel in new Control[]{inputCard,mediaCard,transferCard,saveCard,networkCard})
            foreach(Control child in panel.Controls)
                if(child.Visible && (child.Left<0||child.Top<0||child.Right>panel.Width||child.Bottom>panel.Height))
                    throw new Exception("Control outside card: "+child.GetType().Name+" / "+child.Text);
            if(mode.Bounds.IntersectsWith(quality.Bounds)||quality.Bounds.IntersectsWith(videoCodec.Bounds)||download.Bounds.IntersectsWith(cancel.Bounds))
                throw new Exception("Interactive controls overlap");
            var inputs=inputCard.Controls.Cast<Control>().ToArray();
            for(int i=0;i<inputs.Length;i++)
                if(inputs.Skip(i+1).Any(c=>inputs[i].Bounds.IntersectsWith(c.Bounds)))throw new Exception("Input card controls overlap");
            var networkButtons=networkCard.Controls.OfType<Button>().ToArray();
            for(int i=0;i<networkButtons.Length;i++)
                if(networkButtons.Skip(i+1).Any(b=>networkButtons[i].Bounds.IntersectsWith(b.Bounds)))
                    throw new Exception("Network card buttons overlap");
            if(networkCard.Controls.Cast<Control>().Any(c=>c!=cookieLabel && c.Visible && cookieLabel.Bounds.IntersectsWith(c.Bounds)))
                throw new Exception("Cookie binding label overlaps another network card control");
            if(bypassDomestic.GetPreferredSize(Size.Empty).Width>bypassDomestic.Width || bypassDomestic.Top<clearCookies.Bottom || bypassDomestic.Top-clearCookies.Bottom>S(8))
                throw new Exception("Domestic direct connection checkbox misplaced");
            if(helpNav.Top<topbar.Bottom||helpNav.Bottom>surface.Height)throw new Exception("Sidebar help outside window");
            if(Region==null||Region.IsVisible(0,0))throw new Exception("Rounded window region missing");
        }
        void ValidateButtonBackgrounds()
        {
            // Start from deliberately polluted pixels, then exercise the real paint
            // methods. All four exterior corners must match the parent's rendering.
            foreach(SoftButton button in new SoftButton[]{homeNav,settingsNav,(SoftButton)parse,(SoftButton)download})
            {
                bool enabled=button.Enabled;
                foreach(bool state in new[]{true,false})
                {
                    button.Enabled=state;
                    var parent=button.Parent;
                    using(var backdrop=new Bitmap(parent.Width,parent.Height))
                    using(var rendered=new Bitmap(button.Width,button.Height))
                    {
                        button.Visible=false;
                        try{parent.DrawToBitmap(backdrop,parent.ClientRectangle);}finally{button.Visible=true;}
                        using(var graphics=Graphics.FromImage(rendered))
                        using(var paint=new PaintEventArgs(graphics,button.ClientRectangle))
                        {
                            graphics.Clear(Color.Magenta);
                            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                            typeof(SoftButton).GetMethod("OnPaintBackground",flags).Invoke(button,new object[]{paint});
                            typeof(SoftButton).GetMethod("OnPaint",flags).Invoke(button,new object[]{paint});
                        }
                        foreach(var corner in new[]{new Point(0,0),new Point(button.Width-1,0),new Point(0,button.Height-1),new Point(button.Width-1,button.Height-1)})
                        {
                            Color actual=rendered.GetPixel(corner.X,corner.Y),expected=backdrop.GetPixel(button.Left+corner.X,button.Top+corner.Y);
                            if(Math.Abs(actual.R-expected.R)>3||Math.Abs(actual.G-expected.G)>3||Math.Abs(actual.B-expected.B)>3)
                                throw new Exception("Stale button background: "+button.AccessibleName+" / "+corner+" / "+actual+" vs "+expected);
                        }
                    }
                }
                button.Enabled=enabled;
            }
        }
        void UpdateWorkflow(string title)
        {
            if(workflow==null)return;
            workflow.Step=batchPhase=="download"||title.Contains("下载")||title.Contains("合并")||title.Contains("处理")?2:batchPhase=="parse"||title.Contains("解析")?1:media==null?0:1;workflow.Invalidate();
        }
        void PlayCompleted(object sender,EventArgs e){if(!busy)OpenMedia(completedFile);}
        void ShowLog()
        {
            var area=Screen.FromControl(this).WorkingArea;
            var size=new Size(Math.Min(area.Width,Math.Max(S(850),Width)),Math.Min(area.Height,S(520)));
            using(var viewer=new Form{Text="拾链 · 任务日志",Size=size,AutoScaleMode=AutoScaleMode.None,StartPosition=FormStartPosition.CenterParent,Font=Font,Icon=Icon,BackColor=Theme.Surface,Padding=new Padding(S(22))})
            {
                var title=new Label{Text="任务日志",Dock=DockStyle.Top,Height=S(52),Font=TextFont(17,true),ForeColor=Ink};
                viewer.MinimumSize=new Size(S(440),S(240));
                var bar=new Panel{Dock=DockStyle.Bottom,Height=S(46)};
                var copy=ButtonAt(bar,"复制全部日志",0,6,128,38,false);
                var clear=ButtonAt(bar,"清空日志",136,6,94,38,false);
                var close=ButtonAt(bar,"关闭",0,6,100,38,true);close.Click+=(s,e)=>viewer.Close();
                bar.Resize+=(s,e)=>Place(close,bar.ClientSize.Width/uiScale-100,6,100,38);
                viewer.CancelButton=close;
                var timer=new Timer{Interval=1500};
                timer.Tick+=(s,e)=>{timer.Stop();copy.Text="复制全部日志";};
                copy.Click+=(s,e)=>{if(CopyText(log.Text)){copy.Text="已复制 ✓";timer.Stop();timer.Start();}};
                clear.Click+=(s,e)=>log.Clear();
                EventHandler update=(s,e)=>copy.Enabled=clear.Enabled=log.TextLength>0;
                log.TextChanged+=update;update(null,EventArgs.Empty);
                viewer.Disposed+=(s,e)=>{timer.Dispose();log.TextChanged-=update;};
                viewer.Controls.Add(log);viewer.Controls.Add(title);viewer.Controls.Add(bar);
                viewer.Load+=(s,e)=>{
                    int lines=log.GetLineFromCharIndex(log.TextLength)+1;
                    int needed=viewer.Height-log.ClientSize.Height+lines*log.Font.Height+S(8);
                    int height=Math.Min(area.Height,Math.Max(viewer.Height,needed));
                    int x=Math.Max(area.Left,Math.Min(Left+(Width-viewer.Width)/2,area.Right-viewer.Width));
                    int y=Math.Max(area.Top,Math.Min(Top+(Height-height)/2,area.Bottom-height));
                    viewer.SetBounds(x,y,viewer.Width,height);
                    log.Select(0,0);
                    log.ScrollToCaret();
                };
                viewer.FormClosing+=(s,e)=>viewer.Controls.Remove(log);viewer.ShowDialog(this);
            }
        }
        void ShowNetworkHelp()
        {
            using(var dialog=CreateNetworkHelp())dialog.ShowDialog(this);
        }
        Form CreateNetworkHelp()
        {
            var dialog=new Form{Text="拾链 · 网络与登录帮助",ClientSize=new Size(S(650),S(480)),AutoScaleMode=AutoScaleMode.None,StartPosition=FormStartPosition.CenterParent,BackColor=Theme.Surface,Font=Font,Icon=Icon,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
            LabelAt(dialog,"网络与登录帮助",28,22,590,38,20,Ink,true);
            var proxyTab=ButtonAt(dialog,"代理地址与端口",28,77,174,38,true,"network");
            var cookieTab=ButtonAt(dialog,"Cookie 文件",214,77,154,38,false);
            cookieTab.Name="CookieHelpTab";
            var browserTab=ButtonAt(dialog,"浏览器插件",380,77,174,38,false);
            browserTab.Name="BrowserHelpTab";
            var page=new Panel{BackColor=Color.Transparent};Place(page,28,135,594,275);dialog.Controls.Add(page);
            var heading=LabelAt(page,"",0,0,594,28,12,Ink,true);
            var instructions=LabelAt(page,"",0,40,594,225,10,Ink,false);instructions.AutoEllipsis=false;
            var note=LabelAt(dialog,"",30,410,590,22,8.5f,Muted,false);
            var extension=ButtonAt(dialog,"浏览器插件推荐",28,434,172,34,false);
            var chromium=ButtonAt(dialog,"Chrome / Edge 插件",28,434,200,34,false);
            var firefox=ButtonAt(dialog,"Firefox 插件",240,434,160,34,false);
            chromium.Click+=(s,e)=>OpenHelpLink(dialog,"https://chromewebstore.google.com/detail/get-cookiestxt-locally/cclelndahbckbenkjhflpdbgdldlbecc");
            firefox.Click+=(s,e)=>OpenHelpLink(dialog,"https://addons.mozilla.org/en-US/firefox/addon/cookies-txt/");
            Action<int> select=tab=>
            {
                bool cookie=tab==1,browser=tab==2;
                proxyTab.Primary=tab==0;cookieTab.Primary=cookie;browserTab.Primary=browser;
                proxyTab.Invalidate();cookieTab.Invalidate();browserTab.Invalidate();
                extension.Visible=cookie;chromium.Visible=browser;firefox.Visible=browser;
                heading.Text=cookie?"导出当前网站的登录信息":"找到代理软件的本地监听地址";
                instructions.Text=cookie?
                    "1. 安装适合浏览器的 Cookie 导出插件，见“浏览器插件”页。\r\n\r\n2. 打开视频网站，登录自己的账号，进入视频页面确认可播放。\r\n\r\n3. 点击插件，导出当前网站的 Netscape 格式 .txt 文件。\r\n    Chrome / Edge 选择 Netscape → Export；无需导出全部网站。\r\n\r\n4. 可多选或拖入多个 .txt，之后按链接域名自动匹配。\r\n    同站点优先使用最近添加且有未过期条目的文件。":
                    "1. 打开你使用的代理软件，在设置中找“端口”或“本地监听”。\r\n    记录 HTTP 端口或混合端口（Mixed Port）。\r\n\r\n2. 若地址为 127.0.0.1、端口为 7897，在下载器填写：\r\n    http://127.0.0.1:7897（端口必须换成你实际看到的值）\r\n\r\n3. 也可查看 Windows 设置 → 网络和 Internet → 代理，\r\n    在手动代理设置中查看地址和端口；未启用时可能为空。\r\n\r\n4. 只有 SOCKS5 端口时，填写 socks5://127.0.0.1:实际端口。\r\n    下载期间保持代理软件运行；不需要代理可以留空。";
                note.Text=cookie?"Cookie 是登录凭证，请勿分享；登录失效后请重新登录并导出。":"这里需要代理监听地址，不是订阅链接、远程服务器端口或管理 API 地址。";
                if(browser)
                {
                    heading.Text="按浏览器选择 Cookie 导出插件";
                    instructions.Text="Chrome：Get cookies.txt LOCALLY（开发者 kairi003）。\r\n从 Chrome 网上应用店安装，导出时选择 Netscape。\r\n\r\nMicrosoft Edge：使用同一个 Get cookies.txt LOCALLY。\r\n在 Edge 中打开 Chrome 商店链接，按提示允许其他商店的扩展。\r\n\r\nFirefox（火狐）：cookies.txt（开发者 Lennon Hill）。\r\n从 Firefox 附加组件商店安装，导出当前站点的 Netscape 文件。\r\n\r\n其他浏览器：若支持 Chrome 扩展，可尝试上面的 Chrome 插件；\r\n兼容性以浏览器为准。请在需要安装插件的浏览器中打开商店链接。";
                    note.Text="下方入口在系统默认浏览器打开；可将商店地址复制到目标浏览器。";
                }
            };
            proxyTab.Click+=(s,e)=>select(0);cookieTab.Click+=(s,e)=>select(1);browserTab.Click+=(s,e)=>select(2);
            extension.Click+=(s,e)=>select(2);
            var done=ButtonAt(dialog,"知道了",482,434,140,34,true);dialog.CancelButton=done;done.Click+=(s,e)=>dialog.Close();
            select(0);return dialog;
        }
        void OpenHelpLink(Form owner,string address)
        {
            try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address){UseShellExecute=true});}
            catch(Exception ex){MessageBox.Show(owner,ex.Message,"无法打开链接");}
        }
        void ShowPreferences()
        {
            using(var dialog=CreatePreferencesDialog())dialog.ShowDialog(this);
        }
        Form CreatePreferencesDialog()
        {
            var dialog=new Form{Text="拾链 " + AppInfo.DisplayVersion + " · 程序设置",ClientSize=new Size(S(640),S(686)),AutoScaleMode=AutoScaleMode.None,StartPosition=FormStartPosition.CenterParent,BackColor=Theme.Surface,Font=Font,Icon=Icon,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
            LabelAt(dialog,"程序设置",28,16,584,34,20,Ink,true);

            var closeCard=MakeCard(dialog);Place(closeCard,28,58,584,156);
            LabelAt(closeCard,"点击右上角关闭按钮（×）时",18,12,260,24,10.5f,Ink,true);
            var closeChoice=ComboAt(closeCard);
            closeChoice.Items.AddRange(new object[]{"直接关闭程序","最小化到系统托盘"});
            closeChoice.SelectedIndex=preferences.CloseToTray?1:0;
            Place(closeChoice,340,10,226,34);
            LabelAt(closeCard,"设为最小化到托盘后，可在托盘右键菜单点击“退出拾链”彻底退出程序。",18,48,548,22,8.5f,Muted,false);
            closeChoice.SelectedIndexChanged+=(s,e)=>{preferences.CloseToTray=closeChoice.SelectedIndex==1;SaveSettings();};

            LabelAt(closeCard,"下载完毕提示音",18,79,130,24,10f,Ink,true);
            var soundSwitch=new ToggleSwitch{Checked=preferences.NotifySound,AccessibleName="下载完毕提示音开关"};
            Place(soundSwitch,152,79,46,24);
            closeCard.Controls.Add(soundSwitch);
            var soundStyle=ComboAt(closeCard);
            soundStyle.Items.AddRange(NotificationSounds.Names);
            soundStyle.SelectedIndex=Math.Max(0,Math.Min(NotificationSounds.Names.Length-1,preferences.NotifySoundStyle));
            Place(soundStyle,212,74,260,34);
            var previewSound=ButtonAt(closeCard,"试听",482,74,84,34,false);

            LabelAt(closeCard,"提示音音量",18,120,130,22,9f,Muted,false);
            var soundVolume=new VolumeSlider{Value=preferences.NotifySoundVolume,AccessibleName="提示音音量"};
            Place(soundVolume,152,118,356,26);
            closeCard.Controls.Add(soundVolume);
            var volumeLabel=LabelAt(closeCard,preferences.NotifySoundVolume+"%",516,120,50,22,9.5f,Ink,false);
            volumeLabel.TextAlign=ContentAlignment.MiddleRight;

            Action syncSoundControls=()=>{
                bool on=soundSwitch.Checked;
                soundStyle.Enabled=on;
                previewSound.Enabled=on;
                soundVolume.Enabled=on;
                volumeLabel.ForeColor=on?Ink:Muted;
            };
            syncSoundControls();
            soundSwitch.CheckedChanged+=(s,e)=>{
                preferences.NotifySound=soundSwitch.Checked;
                SaveSettings();
                syncSoundControls();
                if(soundSwitch.Checked)NotificationSounds.Play(preferences.NotifySoundStyle,preferences.NotifySoundVolume);
            };
            soundStyle.SelectedIndexChanged+=(s,e)=>{
                if(soundStyle.SelectedIndex<0)return;
                preferences.NotifySoundStyle=soundStyle.SelectedIndex;
                SaveSettings();
                if(soundSwitch.Checked)NotificationSounds.Play(preferences.NotifySoundStyle,preferences.NotifySoundVolume);
            };
            previewSound.Click+=(s,e)=>NotificationSounds.Play(preferences.NotifySoundStyle,preferences.NotifySoundVolume);
            soundVolume.ValueChanged+=(s,e)=>{
                preferences.NotifySoundVolume=soundVolume.Value;
                volumeLabel.Text=soundVolume.Value+"%";
            };
            soundVolume.ValueCommitted+=(s,e)=>{
                preferences.NotifySoundVolume=soundVolume.Value;
                volumeLabel.Text=soundVolume.Value+"%";
                SaveSettings();
                if(soundSwitch.Checked)NotificationSounds.Play(preferences.NotifySoundStyle,preferences.NotifySoundVolume);
            };

            var concCard=MakeCard(dialog);Place(concCard,28,224,584,110);
            LabelAt(concCard,"同时下载任务数量",18,12,220,24,10.5f,Ink,true);
            var concChoice=ComboAt(concCard);
            for(int n=1;n<=10;n++)
                concChoice.Items.Add(n==3?"3 个（默认推荐）":n>=6?n+" 个（高并发 · 易风控）":n+" 个");
            concChoice.SelectedIndex=Math.Max(0,Math.Min(9,preferences.MaxConcurrency-1));
            Place(concChoice,340,10,226,34);
            var concHint=LabelAt(concCard,"默认 3 个最稳妥。6～10 个易触发限流/验证码/Cookie 失效（高风控平台：微博、小红书、B站、Instagram、X、抖音、快手）；低配电脑或开启视频转码时也容易明显卡顿。",18,48,548,54,8.5f,Color.FromArgb(148,86,18),false);
            concHint.AutoEllipsis=false;
            concChoice.SelectedIndexChanged+=(s,e)=>{
                preferences.MaxConcurrency=concChoice.SelectedIndex+1;
                SaveSettings();
                RefreshTaskDialog();
            };

            var dlCard=MakeCard(dialog);Place(dlCard,28,344,584,88);
            LabelAt(dlCard,"文件下载位置",18,10,200,24,10.5f,Ink,true);
            var dlPath=TextAt(dlCard,"",true);dlPath.Text=folder.Text;Place(dlPath.Parent,18,40,356,36);
            var dlBrowse=ButtonAt(dlCard,"更改位置",384,40,88,36,false);
            var dlOpen=ButtonAt(dlCard,"打开目录",480,40,88,36,false);
            dlBrowse.Click+=(s,e)=>{
                using(var picker=new FolderBrowserDialog{Description="选择默认下载文件夹",SelectedPath=Directory.Exists(folder.Text)?folder.Text:new Settings().Folder})
                {
                    if(picker.ShowDialog(dialog)==DialogResult.OK){folder.Text=picker.SelectedPath;dlPath.Text=folder.Text;SaveSettings();}
                }
            };
            dlOpen.Click+=(s,e)=>OpenFolder();

            var cookieCard=MakeCard(dialog);Place(cookieCard,28,442,584,76);
            LabelAt(cookieCard,"Cookie 列表",18,10,180,24,10.5f,Ink,true);
            var cookieStatus=LabelAt(cookieCard,"",18,40,320,24,9,Muted,false);
            Action syncCookieStatus=()=>cookieStatus.Text=cookieFiles.Length==0?"尚未绑定 Cookie 文件":String.Format("已绑定 {0} 个 Cookie 文件（按链接域名自动匹配）",cookieFiles.Length);
            syncCookieStatus();
            var manageBtn=ButtonAt(cookieCard,"管理 Cookie…",350,21,112,34,false);
            var addCookieBtn=ButtonAt(cookieCard,"添加文件",470,21,98,34,false);
            manageBtn.Click+=(s,e)=>{using(var mgr=CreateCookieManager())mgr.ShowDialog(dialog);syncCookieStatus();};
            addCookieBtn.Click+=(s,e)=>{PickCookieFiles(dialog);syncCookieStatus();};
            Action onCookieChanged=()=>syncCookieStatus();
            CookieBindingsChanged+=onCookieChanged;
            dialog.Disposed+=(s,e)=>CookieBindingsChanged-=onCookieChanged;

            var sessionCard=MakeCard(dialog);Place(sessionCard,28,528,584,90);
            LabelAt(sessionCard,"断点续传记录保存位置（session.json）",18,10,380,24,10.5f,Ink,true);
            var sessionPath=TextAt(sessionCard,"",true);
            sessionPath.Text=Path.GetDirectoryName(sessionFile);
            Place(sessionPath.Parent,18,42,274,36);
            var sesBrowse=ButtonAt(sessionCard,"更改位置",300,42,84,36,false);
            var sesReset=ButtonAt(sessionCard,"恢复默认",392,42,84,36,false);
            var sesOpen=ButtonAt(sessionCard,"打开目录",484,42,84,36,false);
            Action<string> applySessionDir=newDir=>{
                string oldFile=sessionFile;
                string newFile=AppPaths.ResolveSessionFile(newDir);
                if(!String.Equals(oldFile,newFile,StringComparison.OrdinalIgnoreCase) && File.Exists(oldFile))
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(newFile));
                        File.Copy(oldFile,newFile,true);
                        File.Delete(oldFile);
                    }
                    catch(Exception ex){MessageBox.Show(dialog,"迁移现有续传记录失败："+ex.Message,"程序设置");return;}
                }
                preferences.SessionDirectory=newDir??"";
                sessionFile=newFile;
                sessionPath.Text=Path.GetDirectoryName(sessionFile);
                SaveSettings();
            };
            sesBrowse.Click+=(s,e)=>{
                using(var picker=new FolderBrowserDialog{Description="选择续传记录（session.json）保存目录",SelectedPath=Directory.Exists(sessionPath.Text)?sessionPath.Text:Path.GetDirectoryName(AppPaths.SettingsFile)})
                {
                    if(picker.ShowDialog(dialog)==DialogResult.OK)applySessionDir(picker.SelectedPath);
                }
            };
            sesReset.Click+=(s,e)=>applySessionDir("");
            sesOpen.Click+=(s,e)=>{
                try{Directory.CreateDirectory(sessionPath.Text);System.Diagnostics.Process.Start("explorer.exe",sessionPath.Text);}
                catch(Exception ex){MessageBox.Show(dialog,ex.Message,"无法打开目录");}
            };

            var done=ButtonAt(dialog,"完成",482,632,130,36,true);dialog.CancelButton=done;done.Click+=(s,e)=>dialog.Close();
            return dialog;
        }
        void ShowHelp(){using(var dialog=CreateUsageHelp())dialog.ShowDialog(this);}
        Form CreateUsageHelp()
        {
            var dialog=new Form{Text="拾链 " + AppInfo.DisplayVersion + " · 注意与使用说明",ClientSize=new Size(S(650),S(690)),AutoScaleMode=AutoScaleMode.None,StartPosition=FormStartPosition.CenterParent,BackColor=Theme.Surface,Font=Font,Icon=Icon,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
            LabelAt(dialog,"注意 · 下载与版权",28,22,594,38,20,Ink,true);
            var rights=LabelAt(dialog,"拾链优先保存站点提供的播放流。源视频画面中已有的水印会保留。\r\n请仅保存有权下载的内容，遵守平台规则，保留作者署名和版权标识。\r\n即使视频没有水印，转载、剪辑发布或商用前也须确认相应权利。",30,72,590,66,10,Ink,false);
            rights.AutoEllipsis=false;
            LabelAt(dialog,"常见支持平台",30,148,590,28,12,Ink,true);
            var platforms=LabelAt(dialog,"国内视频：B站（哔哩哔哩）、AcFun、优酷、爱奇艺\r\n短视频与社交：抖音、小红书、快手、微博、TikTok\r\n海外视频：YouTube（含 Shorts）、Vimeo、Dailymotion、Niconico\r\n社交视频：X / Twitter、Facebook、Instagram、Reddit\r\n回放与片段：Twitch",30,182,590,102,10,Ink,false);
            platforms.AutoEllipsis=false;
            LabelAt(dialog,"使用前请注意",30,292,590,28,12,Ink,true);
            var notes=LabelAt(dialog,"• 用回车换行、英文 ; 或中文 ； 分隔链接；回车仅换行，点击按钮解析。\r\n• 最多 3 项并行，其余自动排队；画质、音频、保存位置统一应用。\r\n• 左侧下载图标打开任务弹窗，查看进度、速度、失败原因和保存位置。\r\n• 总进度按任务平均估算，含合并与保存；失败任务不会算作完成。\r\n• 关闭任务弹窗不停止下载；“取消全部”会停止运行及排队任务。\r\n• 单独粘贴作者主页可勾选作品并下载；正在直播的内容请等待回放。\r\n• 可混合多个站点下载，拾链按链接匹配已绑定的 Cookie 文件。\r\n• 平台未逐一实测；网站改版、账号权限、地区和 DRM 可能影响下载。\r\n• 默认保存到"+(AppPaths.Installed?"用户视频目录中的“拾链”文件夹":"工具旁的“下载”文件夹")+"；批量文件名附短标识以避免重名。",30,330,590,195,9.5f,Muted,false);
            notes.AutoEllipsis=false;
            var credits=LabelAt(dialog,"拾链 " + AppInfo.DisplayVersion + " · 作者：雪落a · B站 ID：雪落a77\r\n基于 yt-dlp，提供 Windows UI 适配、批量任务管理与便携封装。\r\nGPL-3.0 开源；不希望直接打包售卖，此倡议不构成额外许可限制。\r\nxueluo.online：作者使用 AI 开发的其他程序。",30,534,590,92,9,Muted,false);
            credits.AutoEllipsis=false;
            var sites=ButtonAt(dialog,"查看官方完整列表",28,640,190,34,false);
            sites.Click+=(s,e)=>OpenHelpLink(dialog,"https://github.com/yt-dlp/yt-dlp/blob/master/supportedsites.md");
            var author=ButtonAt(dialog,"作者网站",232,640,150,34,false);author.Click+=(s,e)=>OpenHelpLink(dialog,"https://xueluo.online");
            var done=ButtonAt(dialog,"知道了",482,640,140,34,true);dialog.CancelButton=done;done.Click+=(s,e)=>dialog.Close();
            var area=Screen.FromControl(this).WorkingArea;
            if(dialog.Height>area.Height-S(24))
            {
                int targetH=Math.Max(S(460),area.Height-S(24));
                var scroller=new Panel{AutoScroll=true,BackColor=Color.Transparent,Location=new Point(0,S(66)),Size=new Size(dialog.ClientSize.Width,targetH-(dialog.Height-dialog.ClientSize.Height)-S(124))};
                foreach(Control ctrl in new Control[]{rights,platforms,notes,credits})
                {
                    dialog.Controls.Remove(ctrl);
                    ctrl.Top-=S(66);
                    scroller.Controls.Add(ctrl);
                }
                foreach(var lbl in dialog.Controls.OfType<Label>().Where(l=>l.Top>=S(140)).ToArray())
                {
                    dialog.Controls.Remove(lbl);
                    lbl.Top-=S(66);
                    scroller.Controls.Add(lbl);
                }
                dialog.Controls.Add(scroller);
                dialog.ClientSize=new Size(dialog.ClientSize.Width,targetH-(dialog.Height-dialog.ClientSize.Height));
                int btnY=(int)(dialog.ClientSize.Height/uiScale)-48;
                Place(sites,28,btnY,190,34);Place(author,232,btnY,150,34);Place(done,482,btnY,140,34);
            }
            return dialog;
        }
        void InitializeTray()
        {
            trayMenu=new ContextMenuStrip{Font=TextFont(9.5f)};
            Theme.StyleMenu(trayMenu);
            var showItem=new ToolStripMenuItem("显示主窗口",null,(s,e)=>RestoreFromTray()){Font=TextFont(9.5f,true),Padding=new Padding(6,5,14,5)};
            var tasksItem=new ToolStripMenuItem("打开任务列表",null,(s,e)=>{RestoreFromTray();ShowTasks();}){Padding=new Padding(6,5,14,5)};
            var exitItem=new ToolStripMenuItem("退出拾链",null,(s,e)=>{forceExit=true;RestoreFromTray();Close();}){Padding=new Padding(6,5,14,5)};
            trayMenu.Items.AddRange(new ToolStripItem[]{showItem,tasksItem,new ToolStripSeparator(),exitItem});
            trayIcon=new NotifyIcon{Icon=appIcon,Text="拾链下载器",ContextMenuStrip=trayMenu,Visible=false};
            trayIcon.MouseClick+=(s,e)=>{if(e.Button==MouseButtons.Left)RestoreFromTray();};
            trayIcon.DoubleClick+=(s,e)=>RestoreFromTray();
        }
        void HideToTray()
        {
            if(trayIcon==null || IsDisposed)return;
            if(WindowState!=FormWindowState.Minimized)stateBeforeTray=WindowState;
            trayIcon.Visible=true;
            Hide();
            if(!trayTipShown)
            {
                trayTipShown=true;
                trayIcon.ShowBalloonTip(2500,"拾链下载器","已最小化到系统托盘，点击图标可重新打开。",ToolTipIcon.None);
            }
        }
        [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);
        void RestoreFromTray()
        {
            if(IsDisposed)return;
            if(trayIcon!=null)trayIcon.Visible=false;
            var target=stateBeforeTray==FormWindowState.Minimized?FormWindowState.Normal:stateBeforeTray;
            if(WindowState==FormWindowState.Minimized)WindowState=target;
            Show();
            if(WindowState!=target)WindowState=target;
            ApplyCorners();
            LayoutShell();
            LayoutWorkspace();
            if(surface!=null)surface.PrepareBackground(true);
            Activate();
            BeginInvoke((Action)(()=>{
                if(IsDisposed)return;
                ApplyCorners();
                LayoutShell();
                LayoutWorkspace();
                if(surface!=null)surface.PrepareBackground(true);
                RedrawWindow(Handle,IntPtr.Zero,IntPtr.Zero,0x0001|0x0004|0x0080|0x0100|0x0400);
            }));
        }
        void ToggleMaximize(){WindowState=WindowState==FormWindowState.Maximized?FormWindowState.Normal:FormWindowState.Maximized;}
        Point? dragOrigin;
        void DragWindow(object sender,MouseEventArgs e)
        {
            if(e.Button==MouseButtons.Left)dragOrigin=Cursor.Position;
        }
        void ContinueWindowDrag(object sender,MouseEventArgs e)
        {
            if(!dragOrigin.HasValue || e.Button!=MouseButtons.Left)return;
            var point=Cursor.Position;var origin=dragOrigin.Value;
            if(Math.Abs(point.X-origin.X)<SystemInformation.DragSize.Width/2 && Math.Abs(point.Y-origin.Y)<SystemInformation.DragSize.Height/2)return;
            dragOrigin=null;ReleaseCapture();SendMessage(Handle,0xA1,(IntPtr)2,IntPtr.Zero);
        }
        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0x84&&WindowState==FormWindowState.Normal)
            {
                long packed=m.LParam.ToInt64();Point p=PointToClient(new Point((short)(packed&0xffff),(short)((packed>>16)&0xffff)));
                int edge=S(10),corner=S(24);
                bool lc=p.X<corner,rc=p.X>=Width-corner,tc=p.Y<corner,bc=p.Y>=Height-corner;
                if(tc&&lc){m.Result=(IntPtr)13;return;}
                if(tc&&rc){m.Result=(IntPtr)14;return;}
                if(bc&&lc){m.Result=(IntPtr)16;return;}
                if(bc&&rc){m.Result=(IntPtr)17;return;}
                bool l=p.X<edge,r=p.X>=Width-edge,t=p.Y<edge,b=p.Y>=Height-edge;
                if(l||r||t||b){m.Result=(IntPtr)(t?12:b?15:l?10:11);return;}
            }
            base.WndProc(ref m);
        }
    }
}
