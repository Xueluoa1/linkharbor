using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LinkHarbor
{
    sealed partial class MainForm
    {
        readonly List<BatchJob> jobs=new List<BatchJob>();
        readonly List<BatchJob> pendingAppendJobs=new List<BatchJob>();
        string parsedInput="",batchPhase="";
        System.Windows.Forms.Timer batchTimer;
        string authorFolder, authorLabel;
        bool sessionRestored, appending;
        int lastSessionSnapshot=-1;
        Form taskDialog;
        DataGridView taskGrid;
        Label taskSummary;
        TextBox taskDetails;
        ChoiceBox taskFilter,taskSort;
        SoftButton taskCancel,taskOpen,taskRetry,taskClear;

        void InitializeTaskUpdates()
        {
            batchTimer=new System.Windows.Forms.Timer{Interval=250};
            batchTimer.Tick+=(s,e)=>{if(busy||taskDialog!=null)RefreshBatchView();};
            batchTimer.Start();
            FormClosed+=(s,e)=>{batchTimer.Stop();batchTimer.Dispose();if(taskDialog!=null)taskDialog.Close();};
        }
        void ClearBatch(bool clearPersistedSession=true)
        {
            jobs.Clear();pendingAppendJobs.Clear();parsedInput="";authorFolder=null;authorLabel=null;sessionRestored=false;lastSessionSnapshot=-1;media=null;completedFile="";ResetMedia();
            meter.Value=0;meter.Invalidate();percent.Text="—";RefreshTaskDialog();
            if(clearPersistedSession)ClearSession();
        }
        DownloadSession BuildSessionSnapshot()
        {
            if(jobs.Count==0)return null;
            var q=quality.SelectedItem as Quality;
            var entries=jobs.Select(j=>j.ToSessionEntry()).ToList();
            if(!entries.Any(e=>e.State!="Complete" && e.State!="Duplicate"))return null;
            return new DownloadSession{
                InputText=parsedInput,
                Folder=folder.Text,
                AuthorFolder=authorFolder,
                AuthorLabel=authorLabel,
                ModeIndex=mode.SelectedIndex,
                HeightLimit=q==null?0:q.Height,
                CodecIndex=videoCodec.SelectedIndex,
                KeepBatchNames=jobs.Count(j=>(j.Media!=null||j.DeferredParse) && j.Snapshot().State!=JobState.Duplicate)>1,
                Jobs=entries
            };
        }
        void SaveSession()
        {
            if(diagnostics)return;
            try
            {
                var snapshot=BuildSessionSnapshot();
                if(snapshot==null)DownloadSession.Clear(sessionFile);
                else DownloadSession.Save(sessionFile,snapshot);
            }
            catch(Exception ex){AppendLog("保存续传进度失败："+ex.Message);}
        }
        void ClearSession()
        {
            if(diagnostics)return;
            DownloadSession.Clear(sessionFile);
        }
        void TryRestoreSession()
        {
            if(diagnostics || busy)return;
            var session=DownloadSession.Load(sessionFile);
            if(session==null)return;
            RestoreSession(session);
            var views=jobs.Select(j=>j.Snapshot()).ToList();
            int done=views.Count(v=>v.State==JobState.Complete);
            int total=views.Count(v=>v.State!=JobState.Duplicate);
            int pending=total-done;
            if(pending<=0){ClearSession();return;}
            var answer=MessageBox.Show(this,
                String.Format("检测到上次有未完成的下载任务（已完成 {0} / 共 {1} 项，剩余 {2} 项）。\r\n\r\n是否立即继续下载？选择“否”会保留任务列表，稍后可手动点击“开始下载”。",done,total,pending),
                "拾链 · 继续上次下载",MessageBoxButtons.YesNo,MessageBoxIcon.Question);
            if(answer==DialogResult.Yes)StartOperation(DownloadMedia);
        }
        void RestoreSession(DownloadSession session)
        {
            ClearBatch(false);
            if(!String.IsNullOrWhiteSpace(session.Folder) && Path.IsPathRooted(session.Folder))
                folder.Text=session.Folder;
            string restoredInput=session.InputText??"";
            if(String.IsNullOrWhiteSpace(restoredInput))
                restoredInput=String.Join(Environment.NewLine,session.Jobs.Select(j=>j.Url));
            url.Text=restoredInput;
            parsedInput=url.Text;
            authorFolder=String.IsNullOrWhiteSpace(session.AuthorFolder)?null:session.AuthorFolder;
            authorLabel=String.IsNullOrWhiteSpace(session.AuthorLabel)?null:session.AuthorLabel;
            sessionRestored=true;
            foreach(var entry in session.Jobs)jobs.Add(BatchJob.FromSession(entry));
            applyingPreferences=true;
            try
            {
                if(session.ModeIndex>=0 && session.ModeIndex<mode.Items.Count)mode.SelectedIndex=session.ModeIndex;
                if(session.CodecIndex>=0 && session.CodecIndex<videoCodec.Items.Count)videoCodec.SelectedIndex=session.CodecIndex;
                quality.Items.Clear();
                foreach(int h in AuthorDialog.Heights)quality.Items.Add(new Quality{Label=h==0?"最佳可用画质":"最高 "+h+"p",Height=h});
                int qIndex=Array.IndexOf(AuthorDialog.Heights,session.HeightLimit);
                if(qIndex<0 && session.HeightLimit>0)
                {
                    quality.Items.Add(new Quality{Label="最高 "+session.HeightLimit+"p",Height=session.HeightLimit});
                    qIndex=quality.Items.Count-1;
                }
                quality.SelectedIndex=Math.Max(0,qIndex);
            }
            finally{applyingPreferences=false;}
            var views=jobs.Select(j=>j.Snapshot()).ToList();
            int done=views.Count(v=>v.State==JobState.Complete);
            int total=views.Count(v=>v.State!=JobState.Duplicate);
            mediaTitle.Text=!String.IsNullOrWhiteSpace(authorLabel)
                ? authorLabel+" · 待继续 "+total+" 个作品"
                : (total==1?views[0].Title:"上次未完成 · 共 "+total+" 个作品");
            mediaMeta.Text=String.Format("已完成 {0} / {1} 项 · 点击“开始下载”继续剩余任务",done,total);
            meter.Value=(int)Math.Floor(BatchRunner.TotalProgress(views));meter.Invalidate();percent.Text=meter.Value+"%";
            SetStatus("已恢复上次任务",String.Format("已完成 {0} / {1} 项；点击“开始下载”自动跳过已完成项并继续下载。",done,total));
            RefreshSelection();RefreshTaskDialog();
        }
        async Task ParseMedia(CancellationToken token)
        {
            ClearBatch();log.Clear();
            var links=Arguments.SplitLinks(url.Text);parsedInput=url.Text;
            if(!diagnostics && links.Count==1 && !Arguments.IsAuthorUrl(links[0]))
            {
                Uri wxUri;
                if(Uri.TryCreate(links[0],UriKind.Absolute,out wxUri) && Arguments.HostMatches(wxUri.Host,"mp.weixin.qq.com") &&
                    wxUri.AbsolutePath.StartsWith("/s",StringComparison.OrdinalIgnoreCase))
                {
                    var choice=MessageBox.Show(this,
                        "检测到微信公众号文章链接：\r\n\r\n• 点击【是】：获取该公众号全部历史文章（需已通过“网页登录授权 → 微信公众号”扫码登录）\r\n• 点击【否】：仅解析并下载当前这一篇文章",
                        "微信公众号解析方式",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);
                    if(choice==DialogResult.Cancel){SetStatus("已取消","可以重新输入链接或解析。");return;}
                    if(choice==DialogResult.Yes)links[0]=links[0].Split('#')[0]+"#author";
                }
            }
            if(links.Count==1 && (Arguments.IsAuthorUrl(links[0]) || Arguments.IsShortShareUrl(links[0])))
            {
                var runner=new BatchRunner(engine);
                string link=links[0],connection=proxy.Text;
                var bindings=cookieFiles.ToArray();
                bool direct=bypassDomestic.Checked;
                Func<int,CancellationToken,Task<AuthorCatalog>> fetch=async (limit,ct)=>{
                    try{return await runner.ParseAuthorAsync(link,connection,bindings,direct,limit,ct);}
                    catch(AuthorVerificationRequiredException ex)
                    {
                        ct.ThrowIfCancellationRequested();
                        var owner=Form.ActiveForm??this;
                        if(MessageBox.Show(owner,ex.Message+"\r\n\r\n现在打开这个作者主页吗？请在浏览器里完成验证，回到作者的作品列表并保持窗口打开。拾链会自动读取作品。",
                            "抖音主页验证",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)throw new OperationCanceledException();
                    }
                    ct.ThrowIfCancellationRequested();
                    SetStatus("等待抖音网页验证","请在浏览器里完成验证并回到作者主页，拾链会继续读取作品。");
                    return await runner.ParseAuthorAsync(link,connection,bindings,direct,limit,ct,true);
                };
                SetStatus("正在获取作者作品列表…","正在读取主页中的公开作品。");
                var catalog=await fetch(120,token);
                token.ThrowIfCancellationRequested();
                if(catalog!=null){await SelectAuthorWorks(catalog,fetch,token);return;}
            }
            for(int i=0;i<links.Count;i++)jobs.Add(new BatchJob(i+1,links[i]));
            batchPhase="parse";RefreshBatchView();
            try{await new BatchRunner(engine).ParseAsync(jobs,proxy.Text,cookieFiles,token,bypassDomestic.Checked);}
            finally{batchPhase="";RefreshMediaSummary();RefreshTaskDialog();AppendBatchLogs();}
            int ready=jobs.Count(j=>j.Media!=null&&j.Snapshot().State!=JobState.Duplicate);
            int failed=jobs.Count(j=>j.Snapshot().State==JobState.Failed);
            if(ready==0){SetError("没有可下载的视频。点击左侧下载图标查看每条链接的原因。");return;}
            SetStatus("解析完成",String.Format("可下载 {0} 项{1}；选择内容后点击“开始下载”。",ready,failed>0?"，失败 "+failed+" 项":""));
        }
        async Task SelectAuthorWorks(AuthorCatalog catalog,Func<int,CancellationToken,Task<AuthorCatalog>> fetch,CancellationToken token)
        {
            if(catalog.Items.Count==0){SetStatus("未找到公开作品",String.IsNullOrEmpty(catalog.Notice)?"请确认主页可访问，并检查账号权限。":catalog.Notice);return;}
            SetStatus("请选择作者作品","在弹窗中选择作品、画质和格式。");
            var current=quality.SelectedItem as Quality;
            using(var dialog=new AuthorDialog(catalog,mode,videoCodec,current==null?0:current.Height,uiScale,Font,TextFont(17,true),fetch,token,folder.Text))
            {
                dialog.Icon=Icon;
                using(token.Register(()=>OnUi(()=>{if(!dialog.IsDisposed)dialog.Close();})))
                {
                    if(dialog.ShowDialog(this)!=DialogResult.OK){SetStatus("已取消选择","可以重新解析作者主页。");return;}
                }
                token.ThrowIfCancellationRequested();
                var chosen=dialog.SelectedWorks;
                string authorTitle=String.IsNullOrWhiteSpace(dialog.ResolvedAuthorName)?"作者":dialog.ResolvedAuthorName;
                string destination=dialog.UseSubfolder?BatchRunner.AuthorFolder(folder.Text,authorTitle):BatchRunner.CheckedAuthorDirectory(folder.Text);
                for(int i=0;i<chosen.Count;i++)jobs.Add(BatchJob.FromAuthorWork(i+1,chosen[i],destination));
                authorFolder=destination;
                authorLabel=authorTitle;
                mode.SelectedIndex=dialog.ModeIndex;videoCodec.SelectedIndex=dialog.CodecIndex;
                quality.Items.Clear();
                foreach(int h in AuthorDialog.Heights)quality.Items.Add(new Quality{Label=h==0?"最佳可用画质":"最高 "+h+"p",Height=h});
                quality.SelectedIndex=Array.IndexOf(AuthorDialog.Heights,dialog.HeightLimit);
            }
            mediaTitle.Text=authorLabel+" · 已选 "+jobs.Count+" 个作品";
            mediaMeta.Text="最多同时处理 "+preferences.MaxConcurrency+" 个作品，点击左侧下载图标查看详情。";
            RefreshTaskDialog();
            await DownloadJobs(jobs,token);
        }
        async Task CheckAuthorDialog()
        {
            var catalog=new AuthorCatalog{AuthorName="示例作者",Platform="YouTube",Truncated=true};
            foreach(var kind in new[]{"video","gallery","short"})
                catalog.Add(new AuthorWorkItem{Id=kind,Url="https://example.com/"+kind,Title=kind=="video"?"查找作品":kind,Kind=kind},120);
            using(var dialog=new AuthorDialog(catalog,mode,videoCodec,0,uiScale,Font,TextFont(17,true),(limit,ct)=>{
                catalog.Add(new AuthorWorkItem{Id="more",Url="https://example.com/more",Title="更多作品"},limit);
                catalog.Truncated=false;return Task.FromResult(catalog);
            },CancellationToken.None))
            {
                dialog.Show(this);
                using(var bitmap=new Bitmap(dialog.Width,dialog.Height)){dialog.DrawToBitmap(bitmap,new Rectangle(Point.Empty,dialog.Size));bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"build","author-dialog-preview.png"));}
                await dialog.SmokeCheck();
                dialog.Close();
            }
        }
        void RefreshMediaSummary()
        {
            var ready=jobs.Where(j=>j.Media!=null&&j.Snapshot().State!=JobState.Duplicate).Select(j=>j.Media).ToList();
            media=ready.FirstOrDefault();
            if(media==null){ResetMedia();return;}
            var authors=ready.Select(m=>m.Author).Where(a=>!String.IsNullOrWhiteSpace(a)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string authorPrefix=authors.Count==1?"作者："+authors[0]+" · ":"";
            string datePrefix=jobs.Count==1 && !String.IsNullOrEmpty(media.PublishDate)?media.PublishDate+" · ":"";
            mediaTitle.Text=jobs.Count==1?media.Title:"已解析 "+ready.Count+" 个视频";
            mediaMeta.Text=jobs.Count==1?authorPrefix+datePrefix+media.FormatCount+" 种可用格式 · "+MediaInfo.FormatDuration(media.Duration):authorPrefix+"统一选择下载内容与画质；左侧下载图标查看详情";
            if(ready.Any(m=>m.HasImages)){
                int count=ready.Sum(m=>m.Assets.Count);
                mediaMeta.Text=authorPrefix+datePrefix+"图文 · "+count+" 项"+(ready.Any(m=>m.Assets.Any(a=>a.Kind=="live_video"))?" · 含实况":"")+
                    (ready.Any(m=>m.HasImages && m.HasAudio)?" · 可提取配乐":"");
                if(jobs.Count>1)mediaTitle.Text="已解析 "+ready.Count+" 个作品";
            }
            quality.Items.Clear();quality.Items.Add(new Quality{Label="最佳可用画质",Height=0});
            foreach(int h in ready.SelectMany(m=>m.Heights).Distinct().OrderByDescending(h=>h))quality.Items.Add(new Quality{Label="最高 "+h+"p",Height=h});
            quality.SelectedIndex=0;ApplyFormatPreferences(ready.Any(m=>m.HasVideo||m.HasImages));
            if(ready.Any(m=>m.HasImages) && !ready.Any(m=>m.HasAudio)){applyingPreferences=true;try{mode.SelectedIndex=0;}finally{applyingPreferences=false;}}
        }
        Task DownloadMedia(CancellationToken token)
        {
            var pending=jobs.Where(j=>{
                var st=j.Snapshot().State;
                return st!=JobState.Complete && st!=JobState.Duplicate && (j.Media!=null || j.DeferredParse);
            }).ToList();
            bool hasCompleted=jobs.Any(j=>j.Snapshot().State==JobState.Complete);
            if(hasCompleted && pending.Count>0)return DownloadJobs(pending,token);
            return DownloadJobs(jobs,token);
        }
        async Task RetryJobs(IList<BatchJob> requested,CancellationToken token)
        {
            var runner=new BatchRunner(engine);
            bool needsParse=requested.Any(j=>j.Snapshot().CanRetry && j.Media==null && !j.DeferredParse);
            if(needsParse)batchPhase="parse";
            int height=quality.SelectedItem is Quality?((Quality)quality.SelectedItem).Height:0;
            List<BatchJob> targets;
            try{targets=await runner.PrepareRetryAsync(jobs,requested,proxy.Text,cookieFiles,token,bypassDomestic.Checked);}
            finally
            {
                batchPhase="";
                if(needsParse && authorFolder==null)
                {
                    RefreshMediaSummary();
                    int index=quality.Items.FindIndex(q=>q is Quality && ((Quality)q).Height==height);
                    if(index>=0)quality.SelectedIndex=index;
                }
            }
            AppendBatchLogs(requested.Except(targets));
            if(targets.Count>0)await DownloadJobs(targets,token);
            else ShowDownloadSummary();
        }
        void SetAppendInputEnabled(bool enabled)
        {
            url.Enabled=enabled;
            if(pasteButton!=null)pasteButton.Enabled=enabled;
            clearLink.Enabled=enabled && url.TextLength>0;
            parse.Enabled=enabled && !appending;
            parse.Text=enabled?(appending?"正在追加…":"追加任务"):"解析链接";
        }
        async Task AppendWhileDownloadingAsync()
        {
            if(appending || !busy || batchPhase!="download")return;
            List<string> links;
            try{links=Arguments.SplitLinks(url.Text);}
            catch(Exception ex){MessageBox.Show(this,ex.Message,"无法追加任务",MessageBoxButtons.OK,MessageBoxIcon.Warning);return;}
            if(!diagnostics && links.Count==1 && !Arguments.IsAuthorUrl(links[0]))
            {
                Uri wxUri;
                if(Uri.TryCreate(links[0],UriKind.Absolute,out wxUri) && Arguments.HostMatches(wxUri.Host,"mp.weixin.qq.com") &&
                    wxUri.AbsolutePath.StartsWith("/s",StringComparison.OrdinalIgnoreCase))
                {
                    var choice=MessageBox.Show(this,
                        "检测到微信公众号文章链接：\r\n\r\n• 点击【是】：获取该公众号全部历史文章并追加到下载队列\r\n• 点击【否】：仅追加当前这一篇文章到下载队列",
                        "微信公众号追加方式",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);
                    if(choice==DialogResult.Cancel)return;
                    if(choice==DialogResult.Yes)links[0]=links[0].Split('#')[0]+"#author";
                }
            }
            appending=true;
            parse.Enabled=false;parse.Text="正在追加…";
            try
            {
                var token=operation!=null?operation.Token:CancellationToken.None;
                if(links.Count==1 && (Arguments.IsAuthorUrl(links[0]) || Arguments.IsShortShareUrl(links[0])))
                {
                    var runner=new BatchRunner(engine);
                    string link=links[0],connection=proxy.Text;
                    var bindings=cookieFiles.ToArray();
                    bool direct=bypassDomestic.Checked;
                    Func<int,CancellationToken,Task<AuthorCatalog>> fetch=async (limit,ct)=>{
                        try{return await runner.ParseAuthorAsync(link,connection,bindings,direct,limit,ct);}
                        catch(AuthorVerificationRequiredException ex)
                        {
                            ct.ThrowIfCancellationRequested();
                            var owner=Form.ActiveForm??this;
                            if(MessageBox.Show(owner,ex.Message+"\r\n\r\n现在打开这个作者主页吗？请在浏览器里完成验证，回到作者的作品列表并保持窗口打开。拾链会自动读取作品。",
                                "抖音主页验证",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)throw new OperationCanceledException();
                        }
                        ct.ThrowIfCancellationRequested();
                        return await runner.ParseAuthorAsync(link,connection,bindings,direct,limit,ct,true);
                    };
                    var catalog=await fetch(120,token);
                    if(catalog!=null)
                    {
                        if(catalog.Items.Count==0){MessageBox.Show(this,String.IsNullOrEmpty(catalog.Notice)?"未找到公开作品，请确认主页可访问。":catalog.Notice,"追加作者作品");return;}
                        var current=quality.SelectedItem as Quality;
                        using(var dialog=new AuthorDialog(catalog,mode,videoCodec,current==null?0:current.Height,uiScale,Font,TextFont(17,true),fetch,token,folder.Text))
                        {
                            dialog.Icon=Icon;
                            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                            var chosen=dialog.SelectedWorks;
                            if(chosen.Count==0)return;
                            string authorTitle=String.IsNullOrWhiteSpace(dialog.ResolvedAuthorName)?"作者":dialog.ResolvedAuthorName;
                            string destination=dialog.UseSubfolder?BatchRunner.AuthorFolder(folder.Text,authorTitle):BatchRunner.CheckedAuthorDirectory(folder.Text);
                            var added=new List<BatchJob>();
                            int nextNum=jobs.Count+1;
                            foreach(var item in chosen){var job=BatchJob.FromAuthorWork(nextNum++,item,destination);jobs.Add(job);added.Add(job);}
                            pendingAppendJobs.AddRange(added);
                            url.Clear();
                            mediaTitle.Text="已排队共 "+jobs.Count+" 个作品";
                            mediaMeta.Text="已追加「"+authorTitle+"」的 "+added.Count+" 个作品，最多同时处理 "+preferences.MaxConcurrency+" 个。";
                            SaveSession();RefreshTaskDialog();
                            return;
                        }
                    }
                }
                string baseDest=BatchRunner.CheckedAuthorDirectory(folder.Text);
                var appended=new List<BatchJob>();
                int startNum=jobs.Count+1;
                foreach(string link in links){var job=BatchJob.FromDeferredLink(startNum++,link,baseDest);jobs.Add(job);appended.Add(job);}
                pendingAppendJobs.AddRange(appended);
                url.Clear();
                mediaTitle.Text="已排队共 "+jobs.Count+" 个作品";
                mediaMeta.Text="已追加 "+appended.Count+" 条新链接，最多同时处理 "+preferences.MaxConcurrency+" 个。";
                SaveSession();RefreshTaskDialog();
            }
            catch(OperationCanceledException){}
            catch(Exception ex){MessageBox.Show(this,"追加解析失败："+ex.Message,"追加任务",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
            finally
            {
                appending=false;
                if(!IsDisposed)SetAppendInputEnabled(busy && batchPhase=="download");
            }
        }
        async Task DownloadJobs(IList<BatchJob> targets,CancellationToken token)
        {
            if((media==null && authorFolder==null && !jobs.Any(j=>j.DeferredParse))||parsedInput!=url.Text)throw new InvalidOperationException("请先解析当前链接。");
            int concurrency=preferences.MaxConcurrency;
            if(!diagnostics && concurrency>=6 && targets.Count>1)
            {
                var warn=MessageBox.Show(this,
                    String.Format("当前同时下载数量设置为 {0} 个（6～10 属于高并发范围），可能引发以下问题：\r\n\r\n" +
                        "• 容易触发平台风控（HTTP 429/403 限流、滑块验证或导致已绑定的 Cookie 提前失效）\r\n" +
                        "  高风控平台：微博、小红书、B站、Instagram、X（Twitter）、抖音、快手\r\n" +
                        "• 低配电脑或开启视频转码（H.264/H.265/AV1）时可能出现明显卡顿\r\n" +
                        "• 走代理下载海外站点时，高并发可能导致代理断连、失败项增多\r\n\r\n" +
                        "建议日常保持 3～5 个（可在左下角“设置”中修改）。\r\n是否仍按 {0} 个同时下载继续？", concurrency),
                    "高并发风控与性能提醒", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if(warn!=DialogResult.Yes)
                {
                    SetStatus("已暂停开始下载","可在左下角“设置”中将同时下载数量调低为 3～5 个后再开始。");
                    return;
                }
            }
            string modeName = new[]{"video","audio","mp3","m4a"}[mode.SelectedIndex];
            var q=quality.SelectedItem as Quality;
            batchPhase="download";
            SetAppendInputEnabled(true);
            lastSessionSnapshot=-1;
            SaveSession();
            string codec = new[]{"original","h264","h265","mp4-copy","av1-copy","av1"}[videoCodec.SelectedIndex];
            var allProcessed=new List<BatchJob>();
            var currentBatch=targets.ToList();
            try
            {
                while(currentBatch.Count>0)
                {
                    allProcessed.AddRange(currentBatch);
                    var known=jobs.Except(currentBatch).Where(j=>j.Media!=null && j.Snapshot().State!=JobState.Duplicate).Select(j=>j.Media.Identity).ToList();
                    int liveConc=preferences.MaxConcurrency;
                    await new BatchRunner(engine).DownloadAsync(currentBatch,authorFolder??folder.Text,proxy.Text,cookieFiles,modeName,q==null?0:q.Height,token,codec,bypassDomestic.Checked,
                        jobs.Count(j=>(j.Media!=null||j.DeferredParse) && j.Snapshot().State!=JobState.Duplicate)>1,known,liveConc);
                    if(token.IsCancellationRequested || pendingAppendJobs.Count==0)break;
                    currentBatch=pendingAppendJobs.ToList();
                    pendingAppendJobs.Clear();
                    SaveSession();
                }
            }
            finally
            {
                pendingAppendJobs.Clear();
                RefreshBatchView();batchPhase="";SetAppendInputEnabled(false);AppendBatchLogs(allProcessed);ShowDownloadSummary();SaveSession();RefreshTaskDialog();
                if(!diagnostics && preferences.NotifySound && !token.IsCancellationRequested && jobs.Any(j=>j.Snapshot().State==JobState.Complete))
                    NotificationSounds.Play(preferences.NotifySoundStyle, preferences.NotifySoundVolume);
            }
        }
        void ShowDownloadSummary()
        {
            var views=jobs.Select(j=>j.Snapshot()).ToList();
            int done=views.Count(j=>j.State==JobState.Complete),failed=views.Count(j=>j.State==JobState.Failed),canceled=views.Count(j=>j.State==JobState.Canceled);
            completedFile=views.Where(j=>j.State==JobState.Complete).OrderByDescending(j=>j.CompletedUtc).Select(j=>j.File).FirstOrDefault()??"";
            if(authorFolder!=null)
            {
                if(done>0)completedFile=authorFolder;
                media=jobs.Where(j=>j.Media!=null).Select(j=>j.Media).FirstOrDefault();
            }
            meter.Value=(int)Math.Floor(BatchRunner.TotalProgress(views));meter.Invalidate();percent.Text=meter.Value+"%";
            bool allComplete=views.All(j=>j.State==JobState.Complete||j.State==JobState.Duplicate);
            SetStatus(allComplete?"下载完成":done>0?"部分下载完成":"下载未完成",String.Format("已完成 {0} 项 · 失败 {1} 项{2}；左侧下载图标查看详情。",done,failed,canceled>0?" · 取消 "+canceled+" 项":""));
        }
        void AppendBatchLogs(IEnumerable<BatchJob> subset=null)
        {
            foreach(var job in subset??jobs){var v=job.Snapshot();AppendLog("[任务 "+v.Number+"] "+v.Title+"\r\n"+v.Log);}
        }
        void RefreshBatchView()
        {
            var views=jobs.Select(j=>j.Snapshot()).ToList();
            if(batchPhase=="parse")
            {
                int finished=views.Count(j=>j.State!=JobState.Waiting&&j.State!=JobState.Parsing);
                SetStatus("正在解析 "+finished+"/"+views.Count,"最多同时解析 3 项；每条链接的结果可在任务窗口查看。");
            }
            else if(batchPhase=="download")
            {
                meter.Value=(int)Math.Floor(BatchRunner.TotalProgress(views));meter.Invalidate();percent.Text=meter.Value+"%";
                int done=views.Count(j=>j.State==JobState.Complete),active=views.Count(j=>j.State==JobState.Parsing||j.State==JobState.Downloading||j.State==JobState.Processing);
                int failed=views.Count(j=>j.State==JobState.Failed),total=views.Count(j=>j.State!=JobState.Duplicate);
                int sig=done*10000+failed;
                if(sig!=lastSessionSnapshot){lastSessionSnapshot=sig;SaveSession();}
                SetStatus("已完成 "+done+" / "+total,"运行 "+active+" 项 · 失败 "+failed+" 项 · "+SizeText(views.Sum(j=>j.Speed))+"/s\r\n总进度按任务平均估算，包含合并与保存。");
            }
            if(busy&&operation!=null&&operation.IsCancellationRequested)SetStatus("正在取消…","正在停止运行中及排队中的任务。");
            RefreshTaskDialog();
        }
        static string JobStateText(JobState state)
        {
            switch(state)
            {
                case JobState.Waiting:return "等待解析";case JobState.Parsing:return "正在解析";case JobState.Ready:return "等待下载";
                case JobState.Queued:return "排队中";case JobState.Downloading:return "正在下载";case JobState.Processing:return "合并 / 处理";
                case JobState.Complete:return "已完成";case JobState.Failed:return "失败";case JobState.Canceled:return "已取消";default:return "重复已跳过";
            }
        }
        void ShowTasks()
        {
            if(taskDialog!=null){taskDialog.Activate();return;}
            taskDialog=new Form{Text="拾链 · 下载任务",ClientSize=new Size(S(920),S(550)),MinimumSize=new Size(S(760),S(460)),AutoScaleMode=AutoScaleMode.None,StartPosition=FormStartPosition.CenterParent,BackColor=Theme.Surface,Font=Font,Icon=Icon};
            var title=LabelAt(taskDialog,"下载任务",24,20,260,38,20,Ink,true);
            taskFilter=ComboAt(taskDialog);
            taskFilter.Items.AddRange(new object[]{"全部状态","仅失败项","进行中 / 排队","已完成","已取消"});
            taskFilter.SelectedIndex=0;
            taskFilter.AccessibleName="任务状态筛选";
            taskFilter.SelectedIndexChanged+=(s,e)=>RefreshTaskDialog();
            taskSort=ComboAt(taskDialog);
            taskSort.Items.AddRange(new object[]{"序号：正序","状态：失败优先","状态：进行中优先","状态：已完成优先","序号：倒序"});
            taskSort.SelectedIndex=0;
            taskSort.AccessibleName="任务排序方式";
            taskSort.SelectedIndexChanged+=(s,e)=>RefreshTaskDialog();
            taskSummary=LabelAt(taskDialog,"",26,65,850,28,9,Muted,false);
            taskGrid=new DataGridView{ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,RowHeadersVisible=false,MultiSelect=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,AutoGenerateColumns=false,BackgroundColor=Color.White,BorderStyle=BorderStyle.None,CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None,GridColor=Color.FromArgb(236,241,246),EnableHeadersVisualStyles=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,Font=TextFont(9)};
            typeof(DataGridView).InvokeMember("DoubleBuffered",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.SetProperty,null,taskGrid,new object[]{true});
            taskGrid.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle{BackColor=Color.FromArgb(238,243,250),ForeColor=Ink,Font=TextFont(9,true),SelectionBackColor=Color.FromArgb(238,243,250),Padding=new Padding(S(5),0,S(5),0)};
            taskGrid.DefaultCellStyle=new DataGridViewCellStyle{BackColor=Color.White,ForeColor=Ink,SelectionBackColor=Color.FromArgb(232,240,255),SelectionForeColor=Ink,Padding=new Padding(S(5),0,S(5),0)};
            taskGrid.AlternatingRowsDefaultCellStyle=new DataGridViewCellStyle{BackColor=Color.FromArgb(250,252,254),ForeColor=Ink,SelectionBackColor=Color.FromArgb(232,240,255),SelectionForeColor=Ink,Padding=new Padding(S(5),0,S(5),0)};
            taskGrid.RowTemplate.Height=S(38);taskGrid.ColumnHeadersHeight=S(38);
            string[] headers={"序号","视频 / 链接","状态","进度","速度","当前媒体流","剩余时间"};
            int[] weights={42,235,100,65,90,140,90};
            for(int i=0;i<headers.Length;i++)taskGrid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=headers[i],FillWeight=weights[i],SortMode=DataGridViewColumnSortMode.NotSortable});
            taskGrid.Controls.Clear();
            taskDialog.Controls.Add(taskGrid);taskGrid.SelectionChanged+=(s,e)=>RefreshTaskDetails();
            taskGrid.ColumnHeaderMouseClick+=(s,e)=>{
                if(taskSort==null)return;
                if(e.ColumnIndex==0)taskSort.SelectedIndex=taskSort.SelectedIndex==0?4:0;
                else if(e.ColumnIndex==2)taskSort.SelectedIndex=taskSort.SelectedIndex==1?2:taskSort.SelectedIndex==2?3:1;
            };
            taskDetails=new TextBox{Multiline=true,ReadOnly=true,WordWrap=true,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.None,BackColor=Theme.Surface,ForeColor=Muted,Font=TextFont(9)};taskDialog.Controls.Add(taskDetails);
            taskCancel=ButtonAt(taskDialog,"取消全部",24,500,110,36,false);taskCancel.Click+=(s,e)=>CancelOperation();
            taskOpen=ButtonAt(taskDialog,"打开所选文件夹",144,500,164,36,false,"folder");
            taskOpen.Click+=(s,e)=>RevealFile(SelectedJob().Snapshot().File);
            taskRetry=ButtonAt(taskDialog,"重试失败项",318,500,116,36,false);
            taskRetry.Click+=(s,e)=>StartRetry(jobs);
            taskClear=ButtonAt(taskDialog,"清空任务",444,500,110,36,false);
            taskClear.Click+=(s,e)=>{if(busy || jobs.Count==0)return;ClearBatch();SetStatus("已清空任务","输入视频链接后，点击“解析链接”。");};
            taskGrid.CellDoubleClick+=(s,e)=>{if(e.RowIndex>=0)OpenCompletedJob(taskGrid.Rows[e.RowIndex].Tag as BatchJob);};
            var menu=new ContextMenuStrip{Font=TextFont(9.5f)};
            Theme.StyleMenu(menu);
            var play=new ToolStripMenuItem("打开文件",null,(s,e)=>OpenCompletedJob(SelectedJob())){Padding=new Padding(6,5,14,5)};
            var reveal=new ToolStripMenuItem("在文件夹中显示",null,(s,e)=>RevealFile(SelectedJob().Snapshot().File)){Padding=new Padding(6,5,14,5)};
            var retry=new ToolStripMenuItem("单独重试此项",null,(s,e)=>StartRetry(new[]{SelectedJob()})){Padding=new Padding(6,5,14,5)};
            var copyLink=new ToolStripMenuItem("复制原始链接",null,(s,e)=>CopyText(SelectedJob().Snapshot().Url)){Padding=new Padding(6,5,14,5)};
            var copyLog=new ToolStripMenuItem("复制任务详情与日志",null,(s,e)=>CopyText(taskDetails.Text)){Padding=new Padding(6,5,14,5)};
            menu.Items.AddRange(new ToolStripItem[]{play,reveal,retry,new ToolStripSeparator(),copyLink,copyLog});
            menu.Opening+=(s,e)=>{
                var job=SelectedJob();if(job==null){e.Cancel=true;return;}
                var view=job.Snapshot();
                play.Enabled=reveal.Enabled=view.State==JobState.Complete && OutputExists(view.File);
                retry.Enabled=!busy && view.CanRetry;
            };
            taskGrid.CellMouseDown+=(s,e)=>{
                if(e.Button==MouseButtons.Right && e.RowIndex>=0)
                    taskGrid.CurrentCell=taskGrid.Rows[e.RowIndex].Cells[Math.Max(0,e.ColumnIndex)];
            };
            taskGrid.ContextMenuStrip=menu;
            taskGrid.MouseDown+=(s,e)=>{
                if(e.Button==MouseButtons.Right && taskGrid.HitTest(e.X,e.Y).RowIndex<0)
                    taskGrid.CurrentCell=null;
            };
            taskDialog.Disposed+=(s,e)=>menu.Dispose();
            var close=ButtonAt(taskDialog,"关闭",776,500,120,36,true);close.Click+=(s,e)=>taskDialog.Close();taskDialog.CancelButton=close;
            Action layout=()=>
            {
                float w=taskDialog.ClientSize.Width/uiScale,h=taskDialog.ClientSize.Height/uiScale;
                Place(taskFilter,w-24-156-10-136,22,136,34);
                Place(taskSort,w-24-156,22,156,34);
                Place(taskSummary,26,65,w-52,28);Place(taskGrid,24,104,w-48,h-295);Place(taskDetails,26,h-177,w-52,113);
                Place(taskCancel,24,h-50,110,36);Place(taskOpen,144,h-50,164,36);Place(taskRetry,318,h-50,116,36);Place(taskClear,444,h-50,110,36);Place(close,w-144,h-50,120,36);
            };
            taskDialog.Resize+=(s,e)=>layout();
            taskDialog.FormClosed+=(s,e)=>{
                taskDialog=null;taskGrid=null;taskDetails=null;taskFilter=null;taskSort=null;taskOpen=null;taskCancel=null;taskRetry=null;taskClear=null;
                if(taskNav.Selected){taskNav.Selected=false;homeNav.Selected=true;taskNav.Invalidate();homeNav.Invalidate();}
            };
            var area=Screen.FromControl(this).WorkingArea;
            taskDialog.Size=new Size(Math.Min(taskDialog.Width,area.Width-S(30)),Math.Min(taskDialog.Height,area.Height-S(30)));
            layout();
            RefreshTaskDialog();taskDialog.Show(this);
        }
        void StartRetry(IEnumerable<BatchJob> candidates)
        {
            var targets=candidates.Where(j=>j!=null && j.Snapshot().CanRetry).ToList();
            if(targets.Count>0)StartOperation(token=>RetryJobs(targets,token));
        }
        void OpenCompletedJob(BatchJob job)
        {
            if(job==null)return;
            var view=job.Snapshot();
            if(view.State==JobState.Complete)OpenMedia(view.File);
        }
        BatchJob SelectedJob(){return taskGrid==null||taskGrid.CurrentRow==null?null:taskGrid.CurrentRow.Tag as BatchJob;}
        static int TaskStateRank(JobState state,int sortMode)
        {
            if(sortMode==1) // 失败优先
            {
                if(state==JobState.Failed)return 0;
                if(state==JobState.Canceled)return 1;
                if(state==JobState.Downloading||state==JobState.Processing||state==JobState.Parsing)return 2;
                if(state==JobState.Queued||state==JobState.Ready||state==JobState.Waiting)return 3;
                if(state==JobState.Complete)return 4;
                return 5;
            }
            if(sortMode==2) // 进行中优先
            {
                if(state==JobState.Downloading||state==JobState.Processing||state==JobState.Parsing)return 0;
                if(state==JobState.Queued||state==JobState.Ready||state==JobState.Waiting)return 1;
                if(state==JobState.Failed)return 2;
                if(state==JobState.Canceled)return 3;
                if(state==JobState.Complete)return 4;
                return 5;
            }
            if(sortMode==3) // 已完成优先
            {
                if(state==JobState.Complete)return 0;
                if(state==JobState.Downloading||state==JobState.Processing||state==JobState.Parsing)return 1;
                if(state==JobState.Queued||state==JobState.Ready||state==JobState.Waiting)return 2;
                if(state==JobState.Failed)return 3;
                if(state==JobState.Canceled)return 4;
                return 5;
            }
            return 0;
        }
        static bool MatchTaskFilter(JobState state,int filterMode)
        {
            switch(filterMode)
            {
                case 1:return state==JobState.Failed;
                case 2:return state==JobState.Downloading||state==JobState.Processing||state==JobState.Parsing||state==JobState.Queued||state==JobState.Ready||state==JobState.Waiting;
                case 3:return state==JobState.Complete;
                case 4:return state==JobState.Canceled;
                default:return true;
            }
        }
        void RefreshTaskDialog()
        {
            if(taskDialog==null||taskGrid==null||taskDialog.IsDisposed)return;
            var pairs=jobs.Select(j=>new{Job=j,View=j.Snapshot()}).ToList();
            int filterMode=taskFilter==null?0:taskFilter.SelectedIndex;
            int sortMode=taskSort==null?0:taskSort.SelectedIndex;
            var visible=pairs.Where(p=>MatchTaskFilter(p.View.State,filterMode));
            if(sortMode==4)visible=visible.OrderByDescending(p=>p.View.Number);
            else if(sortMode>=1 && sortMode<=3)visible=visible.OrderBy(p=>TaskStateRank(p.View.State,sortMode)).ThenBy(p=>p.View.Number);
            else visible=visible.OrderBy(p=>p.View.Number);
            var ordered=visible.ToList();

            bool sameOrder=taskGrid.Rows.Count==ordered.Count;
            if(sameOrder)
                for(int i=0;i<ordered.Count;i++)
                    if(!Object.ReferenceEquals(taskGrid.Rows[i].Tag,ordered[i].Job)){sameOrder=false;break;}
            if(!sameOrder)
            {
                var prevJob=SelectedJob();
                taskGrid.SuspendLayout();
                try
                {
                    taskGrid.Rows.Clear();
                    int restoreIndex=-1;
                    for(int i=0;i<ordered.Count;i++)
                    {
                        int row=taskGrid.Rows.Add();
                        taskGrid.Rows[row].Tag=ordered[i].Job;
                        if(prevJob!=null && Object.ReferenceEquals(ordered[i].Job,prevJob))restoreIndex=row;
                    }
                    if(restoreIndex>=0 && restoreIndex<taskGrid.Rows.Count)
                        taskGrid.CurrentCell=taskGrid.Rows[restoreIndex].Cells[0];
                }
                finally{taskGrid.ResumeLayout();}
            }
            for(int i=0;i<ordered.Count;i++)
            {
                var v=ordered[i].View;var row=taskGrid.Rows[i];
                object[] values={v.Number,v.Title,JobStateText(v.State),Math.Floor(v.Progress)+"%",v.Speed>0?SizeText(v.Speed)+"/s":"—",v.Bytes>0?SizeText(v.Bytes)+(v.Total>0?" / "+SizeText(v.Total):""):"—",MediaInfo.FormatDuration(v.Eta)};
                for(int c=0;c<values.Length;c++)if(!Object.Equals(row.Cells[c].Value,values[c]))row.Cells[c].Value=values[c];
                row.DefaultCellStyle.ForeColor=v.State==JobState.Failed?Color.FromArgb(180,61,50):Ink;
            }
            var views=pairs.Select(p=>p.View).ToList();
            string filterHint=filterMode>0 && ordered.Count!=jobs.Count?" · 当前筛选 "+ordered.Count+" 项":"";
            taskSummary.Text=jobs.Count==0?"尚无任务。先在主窗口输入链接，再点击“解析链接”。":"共 "+jobs.Count+" 项 · 已完成 "+views.Count(v=>v.State==JobState.Complete)+" 项 · 失败 "+views.Count(v=>v.State==JobState.Failed)+" 项"+filterHint+" · 最多 "+preferences.MaxConcurrency+" 项并行；关闭窗口不影响下载";
            taskRetry.Enabled=!busy && views.Any(v=>v.CanRetry);
            taskClear.Enabled=!busy && jobs.Count>0;
            taskCancel.Enabled=busy&&operation!=null&&!operation.IsCancellationRequested;
            RefreshTaskDetails();
        }
        void RefreshTaskDetails()
        {
            if(taskDetails==null)return;
            var job=SelectedJob();
            if(job==null){taskDetails.Text="选择一条任务，查看链接、保存位置、错误原因和详细日志。";if(taskOpen!=null)taskOpen.Enabled=false;return;}
            var v=job.Snapshot();
            string authorLine=job.Media!=null && !String.IsNullOrWhiteSpace(job.Media.Author)?"\r\n作者："+job.Media.Author:"";
            string pubDate=job.Media!=null && !String.IsNullOrEmpty(job.Media.PublishDate)?job.Media.PublishDate:job.ExpectedPublishDate;
            string dateLine=!String.IsNullOrEmpty(pubDate)?"\r\n发布日期："+pubDate:"";
            string text=v.Title+authorLine+dateLine+"\r\n链接："+v.Url+"\r\n"+JobStateText(v.State)+"："+v.Message+(String.IsNullOrEmpty(v.File)?"":"\r\n保存位置："+v.File);
            if(v.Log.Length>0)text+="\r\n\r\n"+v.Log;
            if(taskDetails.Text!=text)taskDetails.Text=text;
            if(taskOpen!=null)taskOpen.Enabled=v.State==JobState.Complete&&OutputExists(v.File);
        }
        async Task RunBatchSmoke(string origin)
        {
            if(taskDialog==null||taskGrid.Rows.Count!=1)throw new Exception("Task dialog did not open with single task");
            taskDialog.Close();
            ClientSize=new Size(S(1180),S(748));Navigate("home");
            url.Text=origin+"/video.mp4";url.Focus();url.SelectionStart=url.TextLength;
            var previous=activeTask;SendMessage(url.Handle,0x102,(IntPtr)13,IntPtr.Zero);
            if(!url.Text.Contains("\n")||busy||activeTask!=previous)throw new Exception("Enter must insert newline without parsing");
            url.Text=origin+"/slow-a.mp4\r\n"+origin+"/slow-b.mp4；"+origin+"/slow-c.mp4;"+origin+"/slow-d.mp4\r\ninvalid link";
            parse.PerformClick();await activeTask;
            if(jobs.Count!=5||jobs.Count(j=>j.Media!=null)!=4||!download.Enabled)throw new Exception("Batch parse failed");
            taskNav.PerformClick();
            if(taskDialog==null||taskGrid.Rows.Count!=5)throw new Exception("Batch tasks missing from dialog");
            download.PerformClick();
            bool overlap=false;
            for(int i=0;i<80&&busy;i++)
            {
                var views=jobs.Select(j=>j.Snapshot()).ToList();
                overlap|=views.Count(j=>j.State==JobState.Downloading)>=2&&views.Any(j=>j.State==JobState.Queued);
                if(overlap&&views.Any(j=>j.Progress>5))break;
                await Task.Delay(100);
            }
            if(!overlap||!busy)throw new Exception("Batch GUI did not run concurrent queued downloads");
            taskDialog.Close();if(!busy)throw new Exception("Closing task dialog stopped download");
            taskNav.PerformClick();RefreshBatchView();
            using(var bitmap=new Bitmap(taskDialog.Width,taskDialog.Height)){taskDialog.DrawToBitmap(bitmap,new Rectangle(Point.Empty,taskDialog.Size));bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"build","batch-tasks-preview.png"));}
            using(var bitmap=new Bitmap(Width,Height)){DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"build","batch-running-preview.png"));}
            await activeTask;
            if(jobs.Count(j=>j.Snapshot().State==JobState.Complete)!=4||status.Text!="部分下载完成"||meter.Value!=80)throw new Exception("Batch aggregate completion or failure state incorrect");
            if(taskGrid.Rows[4].Cells[2].Value.ToString()!="失败")throw new Exception("Task error missing from dialog");
            taskDialog.Close();
            folder.Text=Path.Combine(folder.Text,"canceled");download.PerformClick();await Task.Delay(700);
            cancel.PerformClick();await activeTask;
            if(busy||cancel.Enabled||jobs.Count(j=>j.Snapshot().State==JobState.Canceled)!=4)throw new Exception("GUI cancel did not stop all jobs");
            ((Button)inputCard.Controls.Find("ClearLink",false)[0]).PerformClick();
            if(url.TextLength!=0||jobs.Count!=0||download.Enabled||meter.Value!=0)throw new Exception("Clear left stale batch state");
            ValidateInterfaceLayout();
        }
    }
}
