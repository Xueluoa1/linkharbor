using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;

namespace LinkHarbor
{
    public enum JobState { Waiting, Parsing, Ready, Queued, Downloading, Processing, Complete, Failed, Canceled, Duplicate }

    public sealed class JobView
    {
        public int Number;
        public string Url,Title,Message,File,Log;
        public JobState State;
        public double Progress,Speed,Bytes,Total,Eta;
        public DateTime CompletedUtc;
        public bool CanRetry {get{return State==JobState.Failed || State==JobState.Canceled;}}
    }

    public sealed class BatchJob
    {
        readonly object sync=new object();
        readonly Dictionary<string,double> streams=new Dictionary<string,double>();
        readonly JobView view;
        int streamCount=1;
        bool converting;
        public MediaInfo Media {get;private set;}
        public BatchJob(int number,string url){view=new JobView{Number=number,Url=url,Title=url,Message="等待解析",Log="",File="",State=JobState.Waiting};}
        public bool DeferredParse {get;private set;}
        public string ExpectedKind {get;private set;}
        public string ExpectedPublishDate {get;private set;}
        public string TargetFolder {get;set;}
        public static BatchJob FromDeferredLink(int number,string url,string targetFolder)
        {
            var job=new BatchJob(number,Arguments.ValidateUrl(url));
            job.DeferredParse=true;
            job.TargetFolder=targetFolder;
            job.view.Message="已追加，等待下载";
            return job;
        }
        public static BatchJob FromAuthorWork(int number,AuthorWorkItem item,string targetFolder=null)
        {
            var job=new BatchJob(number,Arguments.ValidateUrl(item.Url));
            job.ExpectedKind=item.Kind;
            job.ExpectedPublishDate=item.PublishDate??"";
            job.TargetFolder=targetFolder;
            job.DeferredParse=true;
            job.view.Title=item.Title;
            job.view.Message="等待获取媒体流";
            if(!String.IsNullOrWhiteSpace(item.PreResolvedInfoJson))
                job.Parsed(MediaInfo.FromJson(item.PreResolvedInfoJson,item.Url,true));
            return job;
        }
        public static BatchJob FromSession(ResumeJobEntry entry)
        {
            string link=Arguments.ValidateUrl(entry.Url);
            var job=new BatchJob(entry.Number>0?entry.Number:1,link);
            job.ExpectedKind=entry.ExpectedKind;
            job.ExpectedPublishDate=entry.PublishDate??"";
            job.TargetFolder=entry.TargetFolder;
            job.view.Title=String.IsNullOrWhiteSpace(entry.Title)?link:entry.Title;
            if(entry.State=="Complete" && !String.IsNullOrWhiteSpace(entry.File) &&
                (File.Exists(entry.File) || Directory.Exists(entry.File)))
            {
                job.DeferredParse=entry.DeferredParse;
                job.view.File=entry.File;
                job.view.Progress=100;
                job.view.State=JobState.Complete;
                job.view.Message="已保存："+Path.GetFileName(entry.File);
                return job;
            }
            if(entry.State=="Duplicate")
            {
                job.DeferredParse=entry.DeferredParse;
                job.view.State=JobState.Duplicate;
                job.view.Message=String.IsNullOrWhiteSpace(entry.Message)?"本批次已有相同作品":entry.Message;
                return job;
            }
            job.DeferredParse=true;
            job.view.State=JobState.Canceled;
            job.view.Message="上次下载中断，可继续下载";
            return job;
        }
        public ResumeJobEntry ToSessionEntry()
        {
            var v=Snapshot();
            string state=v.State==JobState.Complete?"Complete":v.State==JobState.Duplicate?"Duplicate":v.State==JobState.Failed?"Failed":"Pending";
            return new ResumeJobEntry{
                Number=v.Number,Url=v.Url,Title=v.Title,ExpectedKind=ExpectedKind,
                PublishDate=!String.IsNullOrEmpty(Media!=null?Media.PublishDate:null)?Media.PublishDate:ExpectedPublishDate,
                DeferredParse=DeferredParse || Media==null,State=state,File=v.File,TargetFolder=TargetFolder,Message=v.Message
            };
        }
        public JobView Snapshot()
        {
            lock(sync)return new JobView{Number=view.Number,Url=view.Url,Title=view.Title,Message=view.Message,File=view.File,Log=view.Log,State=view.State,Progress=view.Progress,Speed=view.Speed,Bytes=view.Bytes,Total=view.Total,Eta=view.Eta,CompletedUtc=view.CompletedUtc};
        }
        public void SetState(JobState state,string message)
        {lock(sync){view.State=state;view.Message=message;if(state!=JobState.Downloading){view.Speed=0;view.Eta=0;}}}
        public void Parsed(MediaInfo media)
        {
            lock(sync)
            {
                if(String.IsNullOrEmpty(media.PublishDate) && !String.IsNullOrEmpty(ExpectedPublishDate))
                    media.PublishDate=ExpectedPublishDate;
                Media=media;
                if(!DeferredParse || AuthorWorkItem.HasTitle(media.Title,media.Id) || !AuthorWorkItem.HasTitle(view.Title,media.Id))
                    view.Title=media.Title;
                view.State=JobState.Ready;view.Message="解析完成，等待下载";
            }
        }
        public void ResetDownload(bool convert=false)
        {lock(sync){converting=convert;streams.Clear();streamCount=1;view.Progress=0;view.Speed=0;view.Bytes=0;view.Total=0;view.Eta=0;view.File="";view.State=JobState.Queued;view.Message="等待下载名额";}}
        public void ConversionProgress(double fraction,string codec)
        {lock(sync){view.State=JobState.Processing;view.Progress=Math.Max(view.Progress,80+19*Math.Max(0,Math.Min(1,fraction)));view.Speed=0;view.Eta=0;view.Message="正在转为 "+codec+" · "+Math.Floor(fraction*100)+"%（原始下载文件保留）";}}
        public void ConvertedFile(string path){lock(sync)view.File=path;}
        internal void AssetProgress(int index,int count,long saved,long bytes,long total)
        {
            lock(sync){
                view.Bytes=saved+bytes;view.Total=0;
                view.Progress=Math.Max(view.Progress,99*(index+(total>0?Math.Min(1,(double)bytes/total):0))/count);
                view.Message=String.Format("正在保存图集 {0}/{1}",index+1,count);
            }
        }
        public void AppendLog(string message)
        {
            if(String.IsNullOrWhiteSpace(message))return;
            string separator=Environment.NewLine+Environment.NewLine;
            var lines=message.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
            string entry=String.Join(separator,lines.Where(line=>!String.IsNullOrWhiteSpace(line)));
            lock(sync)
            {
                if(view.Log.Length>60000)view.Log=view.Log.Substring(view.Log.Length-40000);
                view.Log+=view.Log.Length==0?entry:separator+entry;
            }
        }
        public void ApplyLine(string line)
        {
            lock(sync)
            {
                if(line.StartsWith("__STREAMS__"))
                {
                    try {var items=Json.Serializer().DeserializeObject(line.Substring(11)) as ICollection;streamCount=items==null?1:Math.Max(1,items.Count);}catch{streamCount=1;}
                    return;
                }
                if(line.StartsWith("__FILE__"))
                {try{view.File=Json.Serializer().Deserialize<string>(line.Substring(8));}catch{}return;}
                if(line.StartsWith("__PROGRESS__"))
                {
                    try
                    {
                        var p=Json.Parse(line.Substring(12));
                        view.Bytes=Json.Number(p,"downloaded_bytes");view.Total=Json.Number(p,"total_bytes");
                        if(view.Total<=0)view.Total=Json.Number(p,"total_bytes_estimate");
                        bool finished=Json.Text(p,"status")=="finished";
                        view.Speed=finished?0:Json.Number(p,"speed");view.Eta=finished?0:Json.Number(p,"eta");
                        string key=Json.Text(p,"filename");if(String.IsNullOrEmpty(key))key="media";
                        double fraction=finished?1:view.Total>0?Math.Min(1,view.Bytes/view.Total):0;
                        double previous;streams.TryGetValue(key,out previous);streams[key]=Math.Max(previous,fraction);
                        // Keep room for merging and final file validation; audio starts a new stream.
                        double budget=converting?80:95;
                        view.Progress=Math.Max(view.Progress,Math.Min(budget,budget*streams.Values.Sum()/Math.Max(streamCount,streams.Count)));
                        view.State=finished?JobState.Processing:JobState.Downloading;
                        view.Message=finished?"媒体流已下载，等待后续处理":"正在下载媒体流";
                    }
                    catch{AppendLog("暂未取得有效进度，等待下一次更新。");}
                    return;
                }
                AppendLog(line);
                if(line.StartsWith("[Merger]")||line.StartsWith("[ExtractAudio]")||line.StartsWith("[VideoRemuxer]")||line.StartsWith("[Fixup"))
                {view.State=JobState.Processing;view.Progress=Math.Max(view.Progress,converting?80:95);view.Speed=0;view.Eta=0;view.Message="正在合并 / 转换";}
            }
        }
        public void Complete()
        {
            lock(sync)
            {
                if(!File.Exists(view.File)&&!(Media!=null&&Media.HasImages&&Directory.Exists(view.File)))throw new IOException("下载结束，但未找到完成的文件。请查看此任务日志。");
                view.State=JobState.Complete;view.CompletedUtc=DateTime.UtcNow;view.Progress=100;view.Speed=0;view.Eta=0;view.Message="已保存："+Path.GetFileName(view.File);
            }
        }
    }

    internal sealed class SiteCookieFile
    {
        // Links can redirect between these first-party hosts. Cookie domains in the jar stay intact.
        static readonly string[][] SiteDomains={
            new[]{"youtube.com","youtu.be","youtube-nocookie.com"},
            new[]{"bilibili.com","b23.tv"},
            new[]{"douyin.com","iesdouyin.com"},
            new[]{"xiaohongshu.com","xhslink.com"},new[]{"kuaishou.com","chenzhongtech.com"},
            new[]{"weibo.com","weibo.cn","t.cn"},new[]{"weixin.qq.com","qq.com"},new[]{"tiktok.com"},new[]{"x.com","twitter.com"},new[]{"instagram.com"}
        };
        sealed class Row
        {
            public string Domain,Text;
            public bool Subdomains;
            public long Expires;
        }
        readonly List<Row> rows=new List<Row>();
        static long Now { get { return (long)(DateTime.UtcNow-new DateTime(1970,1,1)).TotalSeconds; } }
        public bool HasCookies { get { return rows.Count>0; } }

        public static SortedDictionary<string,bool> ReadSites(string path)
        {
            var sites=new SortedDictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
            Read(path,sites);
            return sites;
        }

        internal static bool IsCookieDocument(string path)
        {
            // Includes expired exports so their raw cookie rows never enter the link editor.
            return ReadSites(path).Count!=0;
        }
        public static SiteCookieFile Read(string path)
        {
            return Read(path,null);
        }

        static SiteCookieFile Read(string path,IDictionary<string,bool> sites)
        {
            var file=new SiteCookieFile();
            long now=Now;
            using(var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
            using(var reader=new StreamReader(stream,Encoding.UTF8,true))
            {
                string line;
                while((line=reader.ReadLine())!=null)
                {
                    bool httpOnly=line.StartsWith("#HttpOnly_",StringComparison.Ordinal);
                    if((line.StartsWith("#") && !httpOnly) || line.IndexOf('\0')>=0)continue;
                    string[] fields=(httpOnly?line.Substring(10):line).Split('\t');
                    if(fields.Length!=7 || !fields[2].StartsWith("/") || fields[5].Length==0)continue;
                    bool subdomains,secure;
                    long expires=0;
                    if(!Boolean.TryParse(fields[1],out subdomains) || !Boolean.TryParse(fields[3],out secure) ||
                        (fields[4].Length!=0 && !Int64.TryParse(fields[4],out expires)))continue;
                    string domain=fields[0].TrimStart('.').ToLowerInvariant();
                    if(Uri.CheckHostName(domain)==UriHostNameType.Unknown)continue;
                    bool current=expires==0 || expires>now;
                    if(sites!=null)
                    {
                        if(current || !sites.ContainsKey(domain))sites[domain]=current;
                        continue;
                    }
                    if(!current)continue;
                    fields[0]=(httpOnly?"#HttpOnly_":"")+(subdomains?".":"")+domain;
                    fields[1]=subdomains?"TRUE":"FALSE"; fields[3]=secure?"TRUE":"FALSE";
                    if(fields[4].Length==0)fields[4]="0";
                    file.rows.Add(new Row{Domain=domain,Subdomains=subdomains,Expires=expires,Text=String.Join("\t",fields)});
                }
            }
            return file;
        }

        public static List<SiteCookieFile> Load(IEnumerable<string> paths)
        {
            var files=new List<SiteCookieFile>();
            foreach(string path in paths.Reverse())
            {
                if(!File.Exists(path))continue;
                try { files.Add(Read(path)); }
                catch(IOException) { } // A moved or locked export must not block other sites.
                catch(UnauthorizedAccessException) { }
            }
            return files;
        }

        public static string SelectRows(string host,IEnumerable<SiteCookieFile> files)
        {
            var family=Array.Find(SiteDomains,domains=>Arguments.HostMatches(host,domains));
            long now=Now;
            foreach(var file in files)
            {
                var matches=file.rows.Where(row=>(row.Expires==0 || row.Expires>now) &&
                    (family!=null ? Arguments.HostMatches(row.Domain,family) :
                     host.Equals(row.Domain,StringComparison.OrdinalIgnoreCase) ||
                     (row.Subdomains && row.Domain.Contains(".") && Arguments.HostMatches(host,row.Domain))));
                string rows=String.Join("\n",matches.Select(row=>row.Text));
                if(rows.Length>0)return rows;
            }
            return "";
        }
    }

    sealed class AuthorVerificationRequiredException : InvalidOperationException
    {
        public AuthorVerificationRequiredException(string message) : base(message) {}
    }

    public sealed class BatchRunner
    {
        public const int ParallelLimit=3;
        readonly Engine engine;
        readonly string galleryTool;
        public BatchRunner(Engine engine):this(engine,Path.Combine(engine.ToolsPath,"asset-transfer.cjs")){}
        internal BatchRunner(Engine engine,string galleryTool){this.engine=engine;this.galleryTool=galleryTool;}
        internal static string PageAdapter(Uri uri)
        {
            if(Arguments.HostMatches(uri.Host,"douyin.com","iesdouyin.com"))return "douyin.cjs";
            if(Arguments.HostMatches(uri.Host,"xiaohongshu.com","xhslink.com"))return "xiaohongshu.cjs";
            if(Arguments.HostMatches(uri.Host,"kuaishou.com","chenzhongtech.com"))return "kuaishou.cjs";
            if(Arguments.HostMatches(uri.Host,"weibo.com","weibo.cn","t.cn"))return "weibo.cjs";
            if(Arguments.HostMatches(uri.Host,"mp.weixin.qq.com"))return "wechat.cjs";
            if(Arguments.HostMatches(uri.Host,"bilibili.com") && (uri.Host=="t.bilibili.com" ||
                Regex.IsMatch(uri.AbsolutePath,@"^/(?:opus/\d+|read/cv\d+)(?:/|$)")))return "gallery-sites.cjs";
            return null;
        }
        internal static bool GalleryFallback(Uri uri,string error)
        {
            bool post=(Arguments.HostMatches(uri.Host,"x.com","twitter.com") && uri.AbsolutePath.Contains("/status/")) ||
                (Arguments.HostMatches(uri.Host,"instagram.com") && Regex.IsMatch(uri.AbsolutePath,@"^/(?:[\w.]+/)?(?:p|reels?)/",RegexOptions.IgnoreCase)) ||
                Arguments.HostMatches(uri.Host,"tiktok.com");
            if(!post || Regex.IsMatch(error,@"403|429|login required|log in|sign in|not available to everyone|certain audiences|private|forbidden|unavailable in your|DRM",RegexOptions.IgnoreCase))return false;
            return Regex.IsMatch(error,@"no (?:video|media|formats)|does not (?:contain|have) (?:a |any )?(?:video|media)|no downloadable|no supported media|only images|photo mode|requested format is not available|BoringSSL|SSL_connect|SSL_ERROR|SSLError|UNEXPECTED_EOF|curl: \((?:35|56)\)",RegexOptions.IgnoreCase) ||
                (Arguments.HostMatches(uri.Host,"tiktok.com") && uri.AbsolutePath.Contains("/photo/") && error.Contains("Unsupported URL"));
        }
        static readonly SemaphoreSlim BrowserLock=new SemaphoreSlim(1,1);
        public Task ParseAsync(IList<BatchJob> jobs,string proxy,string cookies,CancellationToken token,bool bypassDomestic=true)
        {
            return ParseAsync(jobs,proxy,new[]{cookies},token,bypassDomestic);
        }
        internal async Task ParseAsync(IList<BatchJob> jobs,string proxy,string[] cookieFiles,CancellationToken token,bool bypassDomestic=true)
        {
            var sources=await Task.Run(()=>SiteCookieFile.Load(cookieFiles),token).ConfigureAwait(false);
            await RunLimited(jobs,job=>ParseSingleJobAsync(job,sources,proxy,bypassDomestic,token),token);
            var identities=new HashSet<string>(StringComparer.Ordinal);
            foreach(var job in jobs.Where(j=>j.Media!=null))
                if(!identities.Add(job.Media.Identity))job.SetState(JobState.Duplicate,"与本批次另一条链接指向同一视频，已跳过");
        }

        async Task ParseSingleJobAsync(BatchJob job,List<SiteCookieFile> sources,string proxy,bool bypassDomestic,CancellationToken token)
        {
            job.SetState(JobState.Parsing,job.DeferredParse?"正在获取媒体流":"正在获取视频信息");
            string link=Arguments.ValidateUrl(job.Snapshot().Url);
            link=Regex.Replace(link,@"^(https?://)m\.bilibili\.com(?=/video/)","$1www.bilibili.com",RegexOptions.IgnoreCase);
            string effective=Arguments.EffectiveProxy(link,proxy,bypassDomestic);
            var uri=new Uri(link);
            string adapter=PageAdapter(uri);
            using(var copy=new CookieCopy(link,sources))
            {
                if(adapter!=null)
                {
                    job.SetState(JobState.Parsing,"正在通过网页解析作品");
                    try
                    {
                        job.Parsed(await ResolvePlatform(adapter,link,effective,copy.Path,token));
                        return;
                    }
                    catch(InvalidOperationException ex)
                    {
                        if(adapter!="xiaohongshu.cjs")throw;
                        job.AppendLog("小红书网页解析："+ex.Message+"；正在尝试 yt-dlp。");
                    }
                }
                var args=Arguments.Parse(engine.ToolsPath,link,effective,"");
                SetConnection(args,link,bypassDomestic,copy.Path);
                var result=await engine.Run(args,token,null,true);
                if(result.Code!=0)
                {
                    if(!GalleryFallback(uri,result.Error))throw new InvalidOperationException(result.Error);
                    job.Parsed(await ResolvePlatform("gallery-sites.cjs",link,effective,copy.Path,token));
                    return;
                }
                if(result.Error.Length>0)job.AppendLog(result.Error);
                var native=MediaInfo.FromJson(result.Output,link);
                if(!native.HasVideo && GalleryFallback(uri,"no video formats"))
                {
                    try{job.Parsed(await ResolvePlatform("gallery-sites.cjs",link,effective,copy.Path,token));return;}
                    catch(InvalidOperationException){if(!native.HasAudio)throw;}
                }
                job.Parsed(native);
            }
        }

        internal async Task<List<BatchJob>> PrepareRetryAsync(IList<BatchJob> batch,IEnumerable<BatchJob> requested,
            string proxy,string[] cookies,CancellationToken token,bool bypassDomestic)
        {
            var targets=requested.Distinct().Where(j=>batch.Contains(j) && j.Snapshot().CanRetry).ToList();
            var missing=targets.Where(j=>j.Media==null && !j.DeferredParse).ToList();
            if(missing.Count>0)
            {
                try{await ParseAsync(missing,proxy,cookies,token,bypassDomestic).ConfigureAwait(false);}
                finally
                {
                    var known=new HashSet<string>(batch.Where(j=>!missing.Contains(j) && j.Media!=null &&
                        j.Snapshot().State!=JobState.Duplicate).Select(j=>j.Media.Identity),StringComparer.Ordinal);
                    foreach(var job in missing.Where(j=>j.Media!=null))
                    {
                        if(!known.Add(job.Media.Identity))job.SetState(JobState.Duplicate,"与本批次另一条链接指向同一视频，已跳过");
                        else if(token.IsCancellationRequested)job.SetState(JobState.Canceled,"已取消重试，媒体信息已保留");
                    }
                }
            }
            return targets.Where(j=>(j.Media!=null || j.DeferredParse) && j.Snapshot().State!=JobState.Duplicate).ToList();
        }
        internal static void SetConnection(List<string> args,string link,bool bypassDomestic,string cookieFile)
        {
            if(bypassDomestic && Arguments.IsDomestic(link))args.InsertRange(0,new[]{"--proxy",""});
            if(!String.IsNullOrEmpty(cookieFile))args.InsertRange(0,new[]{"--cookies",cookieFile});
        }

        async Task<MediaInfo> ResolvePlatform(string script,string url,string proxy,string cookiePath,CancellationToken token)
        {
            return MediaInfo.FromJson(await RunPage(script,url,proxy,cookiePath,token,0).ConfigureAwait(false),url,true);
        }
        public async Task<AuthorCatalog> ParseAuthorAsync(string link,string proxy,string[] cookieFiles,bool bypassDomestic,int maxItems,CancellationToken token,bool manualVerification=false)
        {
            string url=Arguments.NormalizeAuthorUrl(link);
            if(!Arguments.IsAuthorUrl(url) && !Arguments.IsShortShareUrl(url))return null;
            int limit=maxItems<=0?0:Math.Max(30,maxItems);
            var sources=await Task.Run(()=>SiteCookieFile.Load(cookieFiles),token).ConfigureAwait(false);
            string effective=Arguments.EffectiveProxy(url,proxy,bypassDomestic);
            string platform=Arguments.AuthorPlatform(url);
            bool bili=platform=="哔哩哔哩";
            bool allowPageFallback=bili || platform=="X" || platform=="Instagram" || platform=="TikTok";
            bool browserOnlyProfile=platform=="X" || (platform=="Instagram" && new Uri(url).AbsolutePath.Trim('/').Contains("/"));
            using(var copy=new CookieCopy(url,sources))
            {
                if(platform=="微信公众号")
                    return AuthorCatalog.FromBrowserJson(await RunPage("wechat-author.cjs",url,effective,copy.Path,token,limit).ConfigureAwait(false),url,limit);
                if(browserOnlyProfile || (Arguments.IsDomestic(url) && (!bili || Arguments.IsShortShareUrl(url))))
                    return AuthorCatalog.FromBrowserJson(await RunPage("author-works.cjs",url,effective,copy.Path,token,limit,manualVerification).ConfigureAwait(false),url,limit);
                try
                {
                    var catalog=await ReadPlaylist(url,effective,copy.Path,bypassDomestic,limit,token).ConfigureAwait(false);
                    if(catalog!=null)
                    {
                        var pages=new List<AuthorCatalog>();
                        foreach(var tab in catalog.Tabs)
                        {
                            var page=await ReadPlaylist(tab,effective,copy.Path,bypassDomestic,limit,token).ConfigureAwait(false);
                            if(page!=null)pages.Add(page);
                        }
                        catalog.MergeTabs(pages,limit);
                        if(!bili && allowPageFallback && catalog.Items.Any(item=>!AuthorWorkItem.HasTitle(item.Title,item.Id)))
                        {
                            // Keep the original page order and usable items if the optional caption lookup is unavailable.
                            try
                            {
                                var json=await RunPage("author-works.cjs",url,effective,copy.Path,token,limit).ConfigureAwait(false);
                                catalog.FillMissingTitles(AuthorCatalog.FromBrowserJson(json,url,limit));
                            }
                            catch(InvalidOperationException){token.ThrowIfCancellationRequested();}
                            catch(IOException){token.ThrowIfCancellationRequested();}
                        }
                    }
                    if(!allowPageFallback || (catalog!=null && catalog.Items.Count>0) ||
                        (catalog==null && Arguments.IsShortShareUrl(url)))return catalog;
                }
                catch(InvalidOperationException){if(!allowPageFallback)throw;}
                return AuthorCatalog.FromBrowserJson(await RunPage("author-works.cjs",url,effective,copy.Path,token,limit).ConfigureAwait(false),url,limit);
            }
        }
        async Task<AuthorCatalog> ReadPlaylist(string url,string proxy,string cookie,bool bypass,int limit,CancellationToken token)
        {
            var args=Arguments.ParseAuthorPlaylist(engine.ToolsPath,url,proxy,"",limit<=0?0:limit+1);
            SetConnection(args,url,bypass,cookie);
            var result=await engine.Run(args,token,null,true).ConfigureAwait(false);
            if(result.Code!=0)throw new InvalidOperationException(result.Error);
            var root=Json.Parse(result.Output);
            return AuthorCatalog.IsPlaylist(root)?AuthorCatalog.FromPlaylist(root,url,limit):null;
        }

        async Task<string> RunPage(string script,string url,string proxy,string cookiePath,CancellationToken token,int limit,bool manualVerification=false)
        {
            string effective=proxy.Trim();
            if(effective.Length>0)
            {
                Uri uri;
                if(!Uri.TryCreate(effective,UriKind.Absolute,out uri)||uri.UserInfo.Length>0)
                    throw new InvalidOperationException("网页解析需要有效且不含用户名密码的代理地址。");
            }
            await BrowserLock.WaitAsync(token).ConfigureAwait(false);
            string importRoot=null;
            try
            {
                using(AppPaths.LockBrowserProfile())
                {
                    if(!String.IsNullOrEmpty(cookiePath))
                        importRoot=Path.Combine(Path.GetTempPath(),"linkharbor-import-"+Guid.NewGuid().ToString("N"));
                    string profile=AppPaths.BrowserProfilePath;
                    if(Arguments.HostMatches(new Uri(url).Host,"bilibili.com","b23.tv"))profile=Path.Combine(profile,"bilibili");
                    var args=new List<string>{Path.Combine(engine.ToolsPath,script),url,importRoot??profile,effective,cookiePath};
                    if(limit>0 || script=="author-works.cjs" || script=="wechat-author.cjs")args.Add(limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    if(manualVerification)args.Add("--interactive");
                    var result=await engine.RunTool("node.exe",args,token,null,true).ConfigureAwait(false);
                    if(result.Code==3 && !manualVerification && script=="author-works.cjs" && Arguments.AuthorPlatform(url)=="抖音")
                        throw new AuthorVerificationRequiredException(result.Error.Trim());
                    if(result.Code!=0)throw new InvalidOperationException(result.Error.Trim());
                    return result.Output;
                }
            }
            finally
            {
                BrowserLock.Release();
                if(importRoot!=null && Directory.Exists(importRoot))
                {
                    for(int i=0;i<5;i++)
                    {
                        try{Directory.Delete(importRoot,true);break;}
                        catch(IOException){Thread.Sleep(200);}
                        catch(UnauthorizedAccessException){Thread.Sleep(200);}
                    }
                }
            }
        }
        public Task DownloadAsync(IList<BatchJob> jobs,string folder,string proxy,string cookies,string mode,int height,CancellationToken token,string codec="original",bool bypassDomestic=true)
        {
            return DownloadAsync(jobs,folder,proxy,new[]{cookies},mode,height,token,codec,bypassDomestic);
        }
        internal async Task DownloadAsync(IList<BatchJob> jobs,string folder,string proxy,string[] cookieFiles,string mode,int height,CancellationToken token,string codec="original",bool bypassDomestic=true,bool keepBatchNames=false,IEnumerable<string> existingIdentities=null,int maxConcurrency=3)
        {
            var sources=await Task.Run(()=>SiteCookieFile.Load(cookieFiles),token).ConfigureAwait(false);
            bool video = mode == "video";
            bool convert = video && (codec == "h264" || codec == "h265" || codec == "av1");
            bool direct = video && (codec == "mp4-copy" || codec == "av1-copy");
            if (video && !convert && !direct && codec != "original") throw new ArgumentException("不支持的视频编码");
            if(jobs.Any(j=>j.DeferredParse))CheckedAuthorDirectory(folder);
            else Directory.CreateDirectory(folder);
            var selected=jobs.Where(j=>(j.Media!=null || j.DeferredParse) && j.Snapshot().State!=JobState.Duplicate).ToList();
            var identities=new HashSet<string>(existingIdentities ?? Enumerable.Empty<string>(),StringComparer.Ordinal);
            foreach(var job in selected.Where(j=>j.Media!=null))
                if(!identities.Add(job.Media.Identity))job.SetState(JobState.Duplicate,"本批次已有相同作品");
            selected.RemoveAll(j=>j.Snapshot().State==JobState.Duplicate);
            foreach(var job in selected)job.ResetDownload(convert);
            var claimedNames=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await RunLimited(selected,async job=>
            {
                if(job.Media==null)
                {
                    await ParseSingleJobAsync(job,sources,proxy,bypassDomestic,token).ConfigureAwait(false);
                    lock(identities)
                        if(!identities.Add(job.Media.Identity)){job.SetState(JobState.Duplicate,"本批次已有相同作品");return;}
                }
                token.ThrowIfCancellationRequested();
                if(video?!(job.Media.HasVideo||job.Media.HasImages):!job.Media.HasAudio)throw new InvalidOperationException("此作品没有所选的媒体类型，请更改下载内容后重试。");
                job.SetState(JobState.Downloading,"正在连接下载源");
                using(var copy=new CookieCopy(job.Media.Url,sources,job.Media.BrowserCookieJar))
                {
                    string effective=Arguments.EffectiveProxy(job.Media.Url,proxy,bypassDomestic);
                    string nameKey=(job.Media.PublishDate??"")+"|"+SafeComponent(job.Media.Title??"",70)+"|"+(job.Media.Id??"");
                    bool nameCollision;
                    lock(claimedNames)nameCollision=!claimedNames.Add(nameKey);
                    string prefix="";
                    if(nameCollision)
                        using(var sha=SHA256.Create())prefix="["+BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(job.Media.Url))).Replace("-","").Substring(0,12)+"] ";
                    string jobFolder=!String.IsNullOrWhiteSpace(job.TargetFolder)?job.TargetFolder:folder;
                    if(job.DeferredParse)CheckedAuthorDirectory(jobFolder);
                    else Directory.CreateDirectory(jobFolder);
                    if(video && job.Media.HasImages && !job.Media.HasVideo)
                    {
                        await DownloadGallery(job,jobFolder,prefix,effective,copy.Path,token);
                        job.Complete();
                        return;
                    }
                    var args=Arguments.Download(engine.ToolsPath,job.Media,jobFolder,effective,"",mode,height,codec);
                    SetConnection(args,job.Media.Url,bypassDomestic,copy.Path);
                    int templateIndex=args.IndexOf("-o")+1;
                    if(prefix.Length>0)
                    {
                        string dateLead=!String.IsNullOrEmpty(job.Media.PublishDate)?job.Media.PublishDate+" ":"";
                        if(dateLead.Length>0 && args[templateIndex].StartsWith(dateLead,StringComparison.Ordinal))
                            args[templateIndex]=dateLead+prefix+args[templateIndex].Substring(dateLead.Length);
                        else args[templateIndex]=prefix+args[templateIndex];
                    }
                    RunResult result;
                    if(job.Media.PreResolvedInfoJson==null)result=await engine.Run(args,token,job.ApplyLine,false);
                    else
                    {
                        string infoFile=Path.Combine(Path.GetTempPath(),"linkharbor-"+Guid.NewGuid().ToString("N")+".info.json");
                        try
                        {
                            File.WriteAllText(infoFile,job.Media.PreResolvedInfoJson,new UTF8Encoding(false));
                            int end=args.IndexOf("--");
                            args.RemoveRange(end,args.Count-end);
                            args.AddRange(new[]{"--load-info-json",infoFile});
                            result=await engine.Run(args,token,job.ApplyLine,false);
                        }
                        finally{if(File.Exists(infoFile))File.Delete(infoFile);}
                    }
                    if (result.Code != 0)
                    {
                        if (direct && result.Error.IndexOf("requested format is not available", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            job.AppendLog(result.Error);
                            throw new InvalidOperationException(codec == "av1-copy"
                                ? "当前画质没有可用的原生 AV1 组合。可更换画质或手动选择“AV1 · MP4 转码”。"
                                : "当前画质没有可用的 H.264 / AAC 组合。可更换画质或选择“H.264 · MP4”转码。");
                        }
                        throw new InvalidOperationException(result.Error);
                    }
                    if (direct || mode == "m4a")
                        await VideoConversion.ValidateDirectOutput(engine, job.Snapshot().File, mode == "m4a" ? "m4a" : codec, token);
                    if(convert)
                    {
                        string source=job.Snapshot().File;
                        string label = codec == "av1" ? "AV1" : codec == "h264" ? "H.264" : "H.265";
                        string converted=await VideoConversion.ConvertAsync(engine,source,codec,token,fraction=>job.ConversionProgress(fraction,label),job.AppendLog);
                        job.ConvertedFile(converted);
                    }
                    if(video && job.Media.HasImages){
                        job.AppendLog("已保存视频："+Path.GetFileName(job.Snapshot().File));
                        await DownloadGallery(job,folder,prefix,effective,copy.Path,token);
                    }
                    job.Complete();
                }
            },token,maxConcurrency);
        }
        internal const int MaxAuthorDirectoryLength=180;
        internal static string PreviewAuthorFolder(string baseFolder,string author)
        {
            if(String.IsNullOrWhiteSpace(baseFolder) || !Path.IsPathRooted(baseFolder))return "";
            string root=Path.GetFullPath(baseFolder).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
            int budget=Math.Min(64,MaxAuthorDirectoryLength-root.Length-1);
            if(budget<1)return "";
            string name=SafeComponent(String.IsNullOrWhiteSpace(author)?"作者":author,budget);
            if(name.Length==0)name="_";
            if(Regex.IsMatch(name,@"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[1-9¹²³]) *(?:\.|$)",RegexOptions.IgnoreCase))
                name="_"+name.Substring(0,Math.Min(name.Length,Math.Max(0,budget-1))).TrimEnd(' ','.');
            return Path.Combine(root,name);
        }
        internal static string AuthorFolder(string baseFolder,string author)
        {
            if(String.IsNullOrWhiteSpace(baseFolder) || !Path.IsPathRooted(baseFolder))throw new IOException("请选择完整的保存目录。");
            string target=PreviewAuthorFolder(baseFolder,author);
            if(target.Length==0)throw new IOException("保存路径过长，请选用较短的保存目录。");
            return CheckedAuthorDirectory(target);
        }
        internal static string CheckedAuthorDirectory(string path)
        {
            if(String.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))throw new IOException("请选择完整的保存目录。");
            string target=Path.GetFullPath(path);
            if(target.Length>MaxAuthorDirectoryLength)throw new IOException("保存路径过长，请选择较短的目录以容纳作品和临时文件。");
            for(var dir=new DirectoryInfo(target);dir!=null;dir=dir.Parent)
                if(dir.Attributes!=(FileAttributes)(-1) && (dir.Attributes&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("作者保存路径包含重解析点，请更换目录。");
            Directory.CreateDirectory(target);
            if(Directory.EnumerateFileSystemEntries(target).Any(p=>(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0))
                throw new IOException("作者目录含有重解析点，请更换目录。");
            return target;
        }

        static string SafeComponent(string value,int limit)
        {
            string name=new string(value.Select(c=>Char.IsControl(c)||Path.GetInvalidFileNameChars().Contains(c)?'_':c).ToArray());
            if(name.Length>limit)name=name.Substring(0,limit);
            if(name.Length>0 && Char.IsHighSurrogate(name[name.Length-1]))name=name.Substring(0,name.Length-1);
            return name.Trim().TrimEnd(' ','.');
        }
        async Task DownloadGallery(BatchJob job,string folder,string prefix,string proxy,string cookieFile,CancellationToken token)
        {
            var media=job.Media;
            string root=Path.GetFullPath(folder);
            string id=SafeComponent(media.Id??"",36);
            bool multi=media.Assets.Count>1;
            int reserve=multi?229:244;
            string dateLead=!String.IsNullOrEmpty(media.PublishDate)?media.PublishDate+" ":"";
            int limit=Math.Min(70,reserve-root.Length-dateLead.Length-prefix.Length-id.Length);
            if(limit<1)throw new IOException("保存位置路径过长，请选择较短的目录。");
            string stem=dateLead+prefix+SafeComponent(media.Title,limit)+" ["+id+"]";
            if(Regex.IsMatch(stem,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\.",RegexOptions.IgnoreCase))stem="_"+stem;
            string directory=multi?Path.Combine(root,stem):root,output=directory;
            Directory.CreateDirectory(directory);
            if((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)throw new IOException("图集目录不能是重解析点。");
            string requestFile=Path.Combine(Path.GetTempPath(),"linkharbor-"+Guid.NewGuid().ToString("N")+".json");
            long saved=0;
            try
            {
                for(int i=0;i<media.Assets.Count;i++)
                {
                    token.ThrowIfCancellationRequested();
                    var asset=media.Assets[i];
                    string basename=multi?asset.Index.ToString("D2",System.Globalization.CultureInfo.InvariantCulture)+(asset.Kind=="live_video"?"-live":""):stem;
                    string dest=Path.Combine(directory,basename);
                    string part=Path.Combine(directory,Guid.NewGuid().ToString("N").Substring(0,16)+".part");
                    try
                    {
                        var request=new {site=media.Extractor,url=asset.Url,kind=asset.Kind,headers=media.HttpHeaders,
                            proxy=proxy,cookieFile=cookieFile,part=part,dest=dest};
                        File.WriteAllText(requestFile,Json.Serializer().Serialize(request),new UTF8Encoding(false));
                        string extension=null;long size=0;bool existing=false;
                        var args=new List<string>{galleryTool,requestFile};
                        var result=await engine.RunTool("node.exe",args,token,line=>{
                            string[] fields=line.Split(' ');
                            long bytes,total;
                            if(fields.Length==3 && fields[0]=="progress" && Int64.TryParse(fields[1],out bytes) && Int64.TryParse(fields[2],out total))
                                job.AssetProgress(i,media.Assets.Count,saved,bytes,total);
                            else if(fields.Length==3 && (fields[0]=="saved"||fields[0]=="existing") && Int64.TryParse(fields[2],out size))
                            {extension=fields[1];existing=fields[0]=="existing";}
                        },false).ConfigureAwait(false);
                        if(result.Code!=0)throw new IOException("第 "+asset.Index+" 项："+result.Error);
                        if(size<=0 || !Regex.IsMatch(extension??"",@"^(?:jpg|png|gif|webp|avif|heic|heif|jxl|mp4|mov|webm)$"))
                            throw new IOException("未能验证图集资源。");
                        string target=dest+"."+extension;
                        token.ThrowIfCancellationRequested();
                        if(!existing){
                            if(!File.Exists(part)||new FileInfo(part).Length!=size)throw new IOException("图集资源不完整。");
                            try{File.Move(part,target);}
                            catch(IOException){
                                if(!File.Exists(target) || (File.GetAttributes(target)&FileAttributes.ReparsePoint)!=0 ||
                                    new FileInfo(target).Length!=size)throw;
                                using(var sha=SHA256.Create())
                                using(var downloaded=File.OpenRead(part))
                                using(var previous=File.OpenRead(target))
                                    if(!sha.ComputeHash(downloaded).SequenceEqual(sha.ComputeHash(previous)))throw;
                                existing=true;
                            }
                        }
                        job.AppendLog((existing?"已有完整文件：":"已保存：")+Path.GetFileName(target));
                        saved+=size;job.AssetProgress(i,media.Assets.Count,saved-size,size,size);
                        if(!multi)output=target;
                    }
                    finally{if(File.Exists(part))File.Delete(part);}
                }
                job.ConvertedFile(output);
            }
            finally{if(File.Exists(requestFile))File.Delete(requestFile);}
        }
        static async Task RunLimited(IList<BatchJob> jobs,Func<BatchJob,Task> action,CancellationToken token,int maxConcurrency=ParallelLimit)
        {
            int slotsCount=Math.Max(1,Math.Min(10,maxConcurrency));
            using(var slots=new SemaphoreSlim(slotsCount))
            {
                await Task.WhenAll(jobs.Select(async job=>
                {
                    bool entered=false;
                    try {await slots.WaitAsync(token);entered=true;token.ThrowIfCancellationRequested();await action(job);}
                    catch(OperationCanceledException){job.SetState(JobState.Canceled,"已取消，可重新解析或下载");}
                    catch(Exception ex){job.AppendLog(ex.Message);job.SetState(JobState.Failed,ex.Message);}
                    finally{if(entered)slots.Release();}
                }));
            }
            token.ThrowIfCancellationRequested();
        }
        public static double TotalProgress(IEnumerable<JobView> jobs)
        {
            var included=jobs.Where(j=>j.State!=JobState.Duplicate).ToList();
            return included.Count==0?0:included.Average(j=>j.Progress);
        }
        internal sealed class CookieCopy:IDisposable
        {
            public string Path {get;private set;}
            public CookieCopy(string link,IEnumerable<SiteCookieFile> sources,string extra=null)
            {
                Path="";
                string host=new Uri(link).IdnHost;
                string rows=SiteCookieFile.SelectRows(host,sources);
                if(rows.Length==0 && Arguments.HostMatches(host,"bilibili.com","b23.tv"))
                    rows=SiteCookieFile.SelectRows(host,SiteCookieFile.Load(new[]{AppPaths.BilibiliCookies}));
                if(rows.Length==0 && String.IsNullOrEmpty(extra))return;
                string target=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"linkharbor-"+Guid.NewGuid().ToString("N")+".txt");
                try
                {
                    using(var output=new StreamWriter(target,false,new UTF8Encoding(false)))
                    {
                        output.NewLine="\n";
                        output.WriteLine("# Netscape HTTP Cookie File");
                        if(rows.Length>0)output.WriteLine(rows);
                        if(!String.IsNullOrEmpty(extra))output.WriteLine(extra);
                    }
                    Path=target;
                }
                catch{if(File.Exists(target))File.Delete(target);throw;}
            }
            public void Dispose(){if(Path.Length>0)try{File.Delete(Path);}catch{}}
        }
    }

    public static class VideoConversion
    {
        public static async Task<string> ConvertAsync(Engine engine,string source,string codec,CancellationToken token,Action<double> progress,Action<string> log)
        {
            if(codec!="h264"&&codec!="h265"&&codec!="av1")throw new ArgumentException("请选择 H.264、H.265 或 AV1");
            if(String.IsNullOrEmpty(source)||!File.Exists(source))throw new IOException("找不到待转换的下载文件");
            var input=await Probe(engine,source,token);
            var streams=((IEnumerable)input["streams"]).Cast<object>().OfType<Dictionary<string,object>>().ToList();
            var video=streams.FirstOrDefault(s=>Json.Text(s,"codec_type")=="video");
            if(video==null)throw new InvalidOperationException("文件不包含视频流，无法转换视频编码");
            if(new[]{"smpte2084","arib-std-b67"}.Contains(Json.Text(video,"color_transfer")))
                throw new InvalidOperationException("此视频为 HDR。为避免颜色失真，请选择“原始编码”；已下载的原文件保留。");
            double duration=0;object format;
            if(input.TryGetValue("format",out format))duration=Json.Number((Dictionary<string,object>)format,"duration");
            string target=Path.Combine(Path.GetDirectoryName(source),Path.GetFileNameWithoutExtension(source)+" ["+codec.ToUpperInvariant()+"].mp4");
            string expected = codec == "h265" ? "hevc" : codec;
            if(File.Exists(target))
            {
                await Validate(engine,target,expected,streams.Any(s=>Json.Text(s,"codec_type")=="audio"),token);
                log("已有对应编码文件，跳过转换："+target);return target;
            }
            string temporary=Path.Combine(Path.GetDirectoryName(source),".linkharbor-"+Guid.NewGuid().ToString("N")+".mp4");
            try
            {
                progress(0);log("保留原文件："+source);
                var args = new List<string>{"-hide_banner","-nostdin","-n","-loglevel","error","-i",source,"-map","0:v:0","-map","0:a:0?","-map_metadata","0","-vf","scale=trunc(iw/2)*2:trunc(ih/2)*2","-pix_fmt","yuv420p","-threads","2","-c:a","aac","-b:a","192k","-movflags","+faststart","-progress","pipe:1","-nostats"};
                if (codec == "av1") args.AddRange(new[]{"-c:v","libaom-av1","-cpu-used","6","-crf","30","-b:v","0","-row-mt","1"});
                else args.AddRange(new[]{"-c:v",codec=="h264"?"libx264":"libx265","-preset","medium","-crf",codec=="h264"?"20":"24"});
                if(codec=="h265")args.AddRange(new[]{"-tag:v","hvc1","-x265-params","pools=2:frame-threads=2:log-level=error"});
                args.Add(temporary);
                var result=await engine.RunTool("ffmpeg.exe",args,token,line=>
                {
                    if(line.StartsWith("out_time_us="))
                    {double elapsed;if(duration>0&&Double.TryParse(line.Substring(12),System.Globalization.NumberStyles.Any,System.Globalization.CultureInfo.InvariantCulture,out elapsed))progress(Math.Min(1,elapsed/1000000/duration));}
                    else if(!line.Contains("="))log(line);
                },false);
                if(result.Code!=0)throw new InvalidOperationException("视频转码失败，原文件保留。\r\n"+result.Error);
                await Validate(engine,temporary,expected,streams.Any(s=>Json.Text(s,"codec_type")=="audio"),token);
                token.ThrowIfCancellationRequested();File.Move(temporary,target);return target;
            }
            finally{if(File.Exists(temporary))try{File.Delete(temporary);}catch{}}
        }
        public static async Task ValidateDirectOutput(Engine engine, string file, string format, CancellationToken token)
        {
            if (String.IsNullOrEmpty(file) || !File.Exists(file)) throw new IOException("找不到下载后的文件");
            var data = await Probe(engine, file, token);
            var streams = ((IEnumerable)data["streams"]).Cast<object>().OfType<Dictionary<string,object>>().ToList();
            var video = streams.FirstOrDefault(s => Json.Text(s,"codec_type") == "video");
            var audio = streams.FirstOrDefault(s => Json.Text(s,"codec_type") == "audio");
            string audioCodec = audio == null ? "" : Json.Text(audio,"codec_name");
            var container = (Dictionary<string,object>)data["format"];
            bool mp4Family = Json.Text(container, "format_name").Split(',').Contains("mp4");
            if (format == "m4a")
            {
                if (mp4Family && video == null && audioCodec == "aac" && file.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase)) return;
                throw new IOException("下载文件未通过 AAC / M4A 校验，请检查任务详情。");
            }
            bool av1 = format == "av1-copy";
            string expectedVideo = av1 ? "av1" : "h264";
            bool audioMatches = audio == null || audioCodec == "aac" || (av1 && audioCodec == "opus");
            if (mp4Family && file.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) && video != null && Json.Text(video,"codec_name") == expectedVideo && audioMatches) return;
            throw new IOException(av1 ? "源文件不符合 AV1 直下要求，可尝试“AV1 · MP4 转码”。" : "源文件不符合 H.264 / AAC 快速封装要求，可尝试“H.264 · MP4”转码。");
        }
        static async Task<Dictionary<string,object>> Probe(Engine engine,string file,CancellationToken token)
        {
            var result=await engine.RunTool("ffprobe.exe",new List<string>{"-v","error","-show_entries","stream=codec_type,codec_name,color_transfer:format=duration,format_name","-of","json",file},token,null,true);
            if(result.Code!=0)throw new IOException("无法检查视频文件："+result.Error);
            return Json.Parse(result.Output);
        }
        static async Task Validate(Engine engine,string file,string codec,bool audio,CancellationToken token)
        {
            var data=await Probe(engine,file,token);
            var streams=((IEnumerable)data["streams"]).Cast<object>().OfType<Dictionary<string,object>>().ToList();
            if(!streams.Any(s=>Json.Text(s,"codec_type")=="video"&&Json.Text(s,"codec_name")==codec)||audio&&!streams.Any(s=>Json.Text(s,"codec_type")=="audio"&&Json.Text(s,"codec_name")=="aac"))
                throw new IOException("目标文件编码校验不通过。原文件保留；若同名转换文件已存在，请先移走它再重试。");
        }
    }
}
