using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace LinkHarbor
{
    public static class AppPaths
    {
        public static bool Installed { get { return File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "installed-mode")); } }
        public static string SettingsFile { get { return Path.Combine(Installed ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LinkHarbor") : AppDomain.CurrentDomain.BaseDirectory, "settings.json"); } }
        public static string SessionFile { get { return Path.Combine(Path.GetDirectoryName(SettingsFile), "session.json"); } }
        internal static string ResolveSessionFile(string customDirectory)
        {
            if (!String.IsNullOrWhiteSpace(customDirectory))
            {
                string trimmed = customDirectory.Trim();
                if (Path.IsPathRooted(trimmed)) return Path.Combine(trimmed, "session.json");
            }
            return SessionFile;
        }
        public static string DefaultDownloads { get { return Path.Combine(Installed ? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) : AppDomain.CurrentDomain.BaseDirectory, Installed ? "拾链" : "下载"); } }
        public static string BrowserProfilePath { get { return Path.Combine(Installed
            ? Path.GetDirectoryName(SettingsFile)
            : Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"data"),"browser-profile"); } }
        public static string BilibiliCookies { get { return Path.Combine(BrowserProfilePath, "bilibili-cookies.txt"); } }

        public static FileStream LockBrowserProfile()
        {
            Directory.CreateDirectory(BrowserProfilePath);
            try { return File.Open(Path.Combine(BrowserProfilePath,"session.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
            catch(IOException) { throw new IOException("专用浏览器正在使用，请关闭授权窗口或稍后重试。"); }
        }

        public static string BrowserExecutable(out string browser)
        {
            foreach(string name in new[]{"chrome","edge"})
            foreach(var root in new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.LocalApplicationData})
            {
                string exe=Path.Combine(Environment.GetFolderPath(root),name=="chrome"?@"Google\Chrome\Application\chrome.exe":@"Microsoft\Edge\Application\msedge.exe");
                if(File.Exists(exe)){browser=name;return exe;}
            }
            browser=null;return null;
        }
    }

    public sealed class Settings
    {
        public string Folder { get; set; }
        public string Proxy { get; set; }
        public string CookieFile { get; set; }
        public string[] CookieFiles { get; set; }
        public bool BypassProxyForDomestic { get; set; }
        public bool CloseToTray { get; set; }
        public string SessionDirectory { get; set; }
        int maxConcurrency = 3;
        public int MaxConcurrency { get { return maxConcurrency; } set { maxConcurrency = value >= 1 && value <= 10 ? value : 3; } }
        bool notifySound = true;
        public bool NotifySound { get { return notifySound; } set { notifySound = value; } }
        int notifySoundStyle = 0;
        public int NotifySoundStyle { get { return notifySoundStyle; } set { notifySoundStyle = value >= 0 && value < 5 ? value : 0; } }
        int notifySoundVolume = 80;
        public int NotifySoundVolume { get { return notifySoundVolume; } set { notifySoundVolume = value >= 5 && value <= 100 ? value : 80; } }
        int preferredMode,preferredVideoCodec;
        public int PreferredMode {get{return preferredMode;} set{preferredMode=value>=0 && value<4?value:0;}}
        public int PreferredVideoCodec {get{return preferredVideoCodec;} set{preferredVideoCodec=value>=0 && value<6?value:0;}}
        public int ModeFor(bool hasVideo){return !hasVideo && PreferredMode==0?1:PreferredMode;}
        public Settings() { Folder = AppPaths.DefaultDownloads; Proxy = ""; BypassProxyForDomestic = true; }

        public string[] BoundCookieFiles()
        {
            var paths=CookieFiles ?? new[]{CookieFile};
            return paths.Where(p=>!String.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public void UpdateCookieFiles(string[] additions)
        {
            var comparer=StringComparer.OrdinalIgnoreCase;
            CookieFiles=additions.Length==0 ? new string[0] :
                BoundCookieFiles().Except(additions,comparer).Concat(additions.Distinct(comparer)).ToArray();
            CookieFile=null;
        }

        public void RemoveCookieFile(string path)
        {
            CookieFiles=BoundCookieFiles().Where(p=>!String.Equals(p,path,StringComparison.OrdinalIgnoreCase)).ToArray();
            CookieFile=null;
        }

        public static Settings Read(string path)
        {
            if (!File.Exists(path)) return new Settings();
            string json = File.ReadAllText(path, Encoding.UTF8);
            try { return Json.Serializer().Deserialize<Settings>(json) ?? new Settings(); }
            catch (ArgumentException) { return new Settings(); }
            catch (InvalidOperationException) { return new Settings(); }
        }

        public static void Update(string path, Action<Settings> change)
        {
            // Each window updates only the fields it owns. Closing an older window
            // must not restore a cookie binding cleared in another window.
            using (var mutex = new Mutex(false, @"Local\LinkHarbor.Settings"))
            {
                try { if (!mutex.WaitOne(3000)) throw new IOException("其他窗口正在保存设置，请重试。"); }
                catch (AbandonedMutexException) { } // This thread now owns the mutex.
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var settings = Read(path);
                    change(settings);
                    string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllText(temp, Json.Serializer().Serialize(settings), Encoding.UTF8);
                        if (File.Exists(path)) File.Replace(temp, path, null);
                        else File.Move(temp, path);
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }

    public sealed class ResumeJobEntry
    {
        public int Number { get; set; }
        public string Url { get; set; }
        public string Title { get; set; }
        public string ExpectedKind { get; set; }
        public string PublishDate { get; set; }
        public bool DeferredParse { get; set; }
        public string State { get; set; }
        public string File { get; set; }
        public string TargetFolder { get; set; }
        public string Message { get; set; }
    }

    public sealed class DownloadSession
    {
        public string InputText { get; set; }
        public string Folder { get; set; }
        public string AuthorFolder { get; set; }
        public string AuthorLabel { get; set; }
        public int ModeIndex { get; set; }
        public int HeightLimit { get; set; }
        public int CodecIndex { get; set; }
        public bool KeepBatchNames { get; set; }
        public List<ResumeJobEntry> Jobs { get; set; }
        public DownloadSession() { Jobs = new List<ResumeJobEntry>(); }
        public bool HasPending
        {
            get
            {
                return Jobs != null && Jobs.Any(j => j != null && !String.IsNullOrWhiteSpace(j.Url) &&
                    j.State != "Complete" && j.State != "Duplicate");
            }
        }
        public static DownloadSession Load(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                var session = Json.Serializer().Deserialize<DownloadSession>(json);
                if (session == null || session.Jobs == null || session.Jobs.Count == 0) return null;
                session.Jobs = session.Jobs.Where(j => j != null && Arguments.IsVideoLink(j.Url)).ToList();
                return session.HasPending ? session : null;
            }
            catch { return null; }
        }
        public static void Save(string path, DownloadSession session)
        {
            if (String.IsNullOrWhiteSpace(path)) return;
            if (session == null || !session.HasPending) { Clear(path); return; }
            using (var mutex = new Mutex(false, @"Local\LinkHarbor.Session"))
            {
                try { if (!mutex.WaitOne(2000)) return; }
                catch (AbandonedMutexException) { }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllText(temp, Json.Serializer().Serialize(session), new UTF8Encoding(false));
                        if (File.Exists(path)) File.Replace(temp, path, null);
                        else File.Move(temp, path);
                    }
                    finally { if (File.Exists(temp)) try { File.Delete(temp); } catch { } }
                }
                finally { mutex.ReleaseMutex(); }
            }
        }
        public static void Clear(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            try { File.Delete(path); } catch { }
        }
    }

    public sealed class GalleryAsset
    {
        public int Index;
        public string Kind, Url, Ext;
    }

    public sealed class MediaInfo
    {
        public string Url, Title, Author, PublishDate, Identity, Id, Extractor;
        public readonly List<GalleryAsset> Assets = new List<GalleryAsset>();
        public readonly Dictionary<string,string> HttpHeaders = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        public bool HasImages { get { return Assets.Count > 0; } }
        internal string PreResolvedInfoJson { get; set; }
        internal string BrowserCookieJar { get; set; }
        public double Duration;
        public bool HasAudio, HasVideo, Live;
        public List<int> Heights = new List<int>();
        public int FormatCount;
        internal bool CheckPlaybackCandidates;
        internal static string FormatPublishDate(string raw, double timestamp = 0)
        {
            if (!String.IsNullOrWhiteSpace(raw))
            {
                string s = raw.Trim();
                if (Regex.IsMatch(s, @"^\d{8}$"))
                    return s.Substring(0, 4) + "-" + s.Substring(4, 2) + "-" + s.Substring(6, 2);
                var iso = Regex.Match(s, @"^(\d{4}-\d{2}-\d{2})(?:$|[T\s])");
                if (iso.Success) return iso.Groups[1].Value;
            }
            if (!Double.IsNaN(timestamp) && !Double.IsInfinity(timestamp) && timestamp > 946684800 && timestamp < 4102444800)
            {
                var dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(timestamp).ToLocalTime();
                return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            return "";
        }
        internal static string ParsePublishDate(Dictionary<string, object> d)
        {
            string raw = Json.Text(d, "upload_date");
            if (String.IsNullOrWhiteSpace(raw)) raw = Json.Text(d, "release_date");
            if (String.IsNullOrWhiteSpace(raw)) raw = Json.Text(d, "publishDate");
            double ts = Json.Number(d, "timestamp");
            if (ts <= 0) ts = Json.Number(d, "release_timestamp");
            return FormatPublishDate(raw, ts);
        }
        internal static string FormatDuration(double seconds)
        {
            if (Double.IsNaN(seconds) || Double.IsInfinity(seconds) || seconds <= 0 || seconds > 35999999)
                return "—";
            var ts = TimeSpan.FromSeconds(Math.Floor(seconds));
            return String.Format(CultureInfo.InvariantCulture, "{0:D2}:{1:D2}:{2:D2}", (int)ts.TotalHours, ts.Minutes, ts.Seconds);
        }
        public static MediaInfo FromJson(string json, string url, bool resolvedPage = false)
        {
            var d = Json.Parse(json);
            bool unwrapped=Json.Text(d,"_type")=="playlist" || d.ContainsKey("entries");
            if(unwrapped)
            {
                object entries;
                var list=d.TryGetValue("entries",out entries)?entries as IList:null;
                d=list!=null && list.Count>0 ? list[0] as Dictionary<string,object> : null;
                if(d==null || (!d.ContainsKey("formats") && String.IsNullOrEmpty(Json.Text(d,"url"))) || Json.Text(d,"_type").StartsWith("url"))
                    throw new InvalidOperationException("播放列表中没有可用的媒体条目，请粘贴具体作品链接。");
            }
            string author = new[] { "uploader", "channel", "creator", "artist", "uploader_id" }
                .Select(k => Json.Text(d, k)).FirstOrDefault(s => !String.IsNullOrWhiteSpace(s)) ?? "";
            var info = new MediaInfo { Url = url, Title = Json.Text(d, "title"), Author = author.Trim(), PublishDate = ParsePublishDate(d), Duration = Json.Number(d, "duration"), Live = Json.Text(d, "live_status") == "is_live" };
            object assets, headers;
            if(resolvedPage && d.TryGetValue("_linkharbor_assets",out assets) && assets is IList)
            {
                var positions=new HashSet<string>();
                foreach(var a in ((IList)assets).OfType<Dictionary<string,object>>())
                {
                    string kind=Json.Text(a,"kind"), address=Json.Text(a,"url");
                    int index=(int)Json.Number(a,"index");
                    Uri uri;
                    if(index<=0 || (kind!="image" && kind!="live_video") || address.Any(Char.IsControl) ||
                        !Uri.TryCreate(address,UriKind.Absolute,out uri) || uri.Scheme!="https" || uri.UserInfo.Length!=0 ||
                        !positions.Add(index+"-"+kind))throw new InvalidDataException("图集资源元数据无效。");
                    info.Assets.Add(new GalleryAsset{Index=index,Kind=kind,Url=address,Ext=Json.Text(a,"ext")});
                }
            }
            if(d.TryGetValue("http_headers",out headers) && headers is Dictionary<string,object>)
                foreach(string key in new[]{"User-Agent","Referer"})
                {
                    string value=Json.Text((Dictionary<string,object>)headers,key);
                    if(value.Length>0 && !value.Any(Char.IsControl))info.HttpHeaders[key]=value;
                }
            if(resolvedPage)info.BrowserCookieJar=Json.Text(d,"_linkharbor_cookie_jar");
            d.Remove("_linkharbor_assets");d.Remove("_linkharbor_cookie_jar");
            info.Id=Json.Text(d,"id");info.Extractor=Json.Text(d,"extractor").ToLowerInvariant();
            bool tiktok=info.Extractor=="tiktok";
            if(tiktok && d.ContainsKey("formats") && d["formats"] is IList)
            {
                var formatsList=((IList)d["formats"]).OfType<Dictionary<string,object>>().ToList();
                if(formatsList.Any(f=>Json.Text(f,"vcodec")!="none" && !Json.Text(f,"format_id").StartsWith("download",StringComparison.OrdinalIgnoreCase)))
                    d["formats"]=formatsList.Where(f=>!Json.Text(f,"format_id").StartsWith("download",StringComparison.OrdinalIgnoreCase)).ToArray();
            }
            if(unwrapped||resolvedPage||tiktok)info.PreResolvedInfoJson=Json.Serializer().Serialize(d);
            string extractor=Json.Text(d,"extractor_key"),id=Json.Text(d,"id");
            info.Identity=String.IsNullOrEmpty(extractor)||extractor.Equals("Generic",StringComparison.OrdinalIgnoreCase)||String.IsNullOrEmpty(id)?url:extractor+":"+id;
            if (info.Live) throw new InvalidOperationException("这是正在直播的内容，请在直播结束后下载回放。");
            if (String.IsNullOrWhiteSpace(info.Title)) info.Title = Json.Text(d, "id");
            if (String.IsNullOrWhiteSpace(info.Title)) info.Title = "未命名媒体";
            object formats;
            if (d.TryGetValue("formats", out formats) && formats is IEnumerable)
            {
                foreach (var obj in (IEnumerable)formats)
                {
                    var f = obj as Dictionary<string, object>;
                    if (f == null || Json.Text(f, "has_drm") == "True") continue;
                    var audio = Json.Text(f, "acodec");
                    var video = Json.Text(f, "vcodec");
                    if (video == "none" && audio == "none") continue;
                    info.FormatCount++;
                    if(resolvedPage && info.Extractor=="douyin" && Json.Text(f,"format_id").EndsWith("-backup",StringComparison.Ordinal))info.CheckPlaybackCandidates=true;
                    string extension = Json.Text(f, "ext");
                    bool audioOnly = new[] { "mp3", "m4a", "aac", "opus", "ogg", "flac", "wav" }.Contains(extension);
                    info.HasAudio |= audio != "none";
                    info.HasVideo |= video != "none" && !audioOnly;
                    int h = (int)Json.Number(f, "height");
                    if (h > 0 && video != "none" && !info.Heights.Contains(h)) info.Heights.Add(h);
                }
            }
            else
            {
                info.FormatCount = 1;
                info.HasAudio = Json.Text(d, "acodec") != "none";
                info.HasVideo = Json.Text(d, "vcodec") != "none";
            }
            info.Heights.Sort((a, b) => b.CompareTo(a));
            return info;
        }
    }

    public static class Json
    {
        public static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024, RecursionLimit = 200 }; }
        public static Dictionary<string, object> Parse(string value) { return Serializer().Deserialize<Dictionary<string, object>>(value); }
        public static string Text(Dictionary<string, object> d, string key) { object v; return d.TryGetValue(key, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : ""; }
        public static double Number(Dictionary<string, object> d, string key) { double n; return Double.TryParse(Text(d, key), NumberStyles.Any, CultureInfo.InvariantCulture, out n) ? n : 0; }
    }

    public sealed class AuthorWorkItem
    {
        public int Index;
        public string Id, Title, Url, Kind, PublishDate, PreResolvedInfoJson;
        public double Duration;
        internal string Key { get { return String.IsNullOrEmpty(Id) ? Url : Id; } }
        internal static bool HasTitle(string title,string id)
        {
            if(String.IsNullOrWhiteSpace(title))return false;
            title=title.Trim();
            return title!=id && title!="作品 "+id && title!="抖音作品 "+id && title!="小红书笔记 "+id &&
                title!="TikTok video #"+id && title!="未命名媒体";
        }
        internal void FillMissingTitle(AuthorWorkItem other)
        {
            if (!HasTitle(Title,Id) && HasTitle(other.Title,Id))
                Title=other.Title;
            if (String.IsNullOrEmpty(PublishDate) && !String.IsNullOrEmpty(other.PublishDate))
                PublishDate=other.PublishDate;
        }
    }

    public sealed class AuthorCatalog
    {
        public string SourceUrl, ResolvedUrl, Platform, AuthorName, Notice;
        public bool Truncated;
        public readonly List<AuthorWorkItem> Items = new List<AuthorWorkItem>();
        readonly Dictionary<string,AuthorWorkItem> byKey = new Dictionary<string,AuthorWorkItem>(StringComparer.Ordinal);
        internal readonly List<string> Tabs = new List<string>();

        internal static bool IsLikelyId(string name)
        {
            if(String.IsNullOrWhiteSpace(name))return true;
            string s=name.Trim();
            if(Regex.IsMatch(s,@"^\d{5,}$"))return true;
            if(Regex.IsMatch(s,@"^[0-9a-f]{24}$",RegexOptions.IgnoreCase))return true;
            if(s.StartsWith("MS4w",StringComparison.Ordinal) && s.Length>=24)return true;
            if(Regex.IsMatch(s,@"^UC[\w-]{20,}$"))return true;
            if(Regex.IsMatch(s,@"^3x[a-z0-9]{10,}$",RegexOptions.IgnoreCase))return true;
            return false;
        }

        internal static bool HasAuthorName(string name,string platform)
        {
            if(String.IsNullOrWhiteSpace(name))return false;
            string trimmed=name.Trim();
            return !trimmed.Equals(platform,StringComparison.OrdinalIgnoreCase) &&
                !new[]{"Instagram","TikTok","X","Twitter","YouTube","的抖音","抖音","小红书","快手","微博","哔哩哔哩"}.Any(p=>trimmed.Equals(p,StringComparison.OrdinalIgnoreCase));
        }

        static string FallbackHandle(string url)
        {
            Uri uri;
            if(!Uri.TryCreate(url,UriKind.Absolute,out uri))return "";
            string seg=uri.AbsolutePath.Trim('/').Split('/').FirstOrDefault() ?? "";
            return seg.TrimStart('@');
        }

        internal void FillMissingTitles(AuthorCatalog page)
        {
            if(page==null || Platform!=page.Platform)return;
            if(HasAuthorName(page.AuthorName,Platform) && !IsLikelyId(page.AuthorName) && (!HasAuthorName(AuthorName,Platform) ||
                IsLikelyId(AuthorName) || String.Equals(AuthorName,FallbackHandle(ResolvedUrl),StringComparison.OrdinalIgnoreCase)))
                AuthorName=page.AuthorName;
            foreach(var item in page.Items)
            {
                AuthorWorkItem existing;
                if(byKey.TryGetValue(item.Key,out existing))existing.FillMissingTitle(item);
            }
        }

        internal void Add(AuthorWorkItem item, int limit)
        {
            if (!Arguments.IsVideoLink(item.Url)) return;
            AuthorWorkItem existing;
            if (byKey.TryGetValue(item.Key,out existing)) { existing.FillMissingTitle(item); return; }
            int cap = limit <= 0 ? int.MaxValue : limit;
            if (Items.Count >= cap) { Truncated = true; return; }
            if (!AuthorWorkItem.HasTitle(item.Title,item.Id)) item.Title = "作品 " + (String.IsNullOrEmpty(item.Id) ? (Items.Count+1).ToString() : item.Id);
            if (item.Kind != "short" && item.Kind != "gallery") item.Kind = "video";
            if (!(item.Duration > 0) || Double.IsInfinity(item.Duration)) item.Duration = 0;
            item.Index = Items.Count + 1;
            byKey.Add(item.Key,item);
            Items.Add(item);
        }

        static string First(Dictionary<string,object> row, params string[] keys)
        {
            return keys.Select(k=>Json.Text(row,k)).FirstOrDefault(s=>!String.IsNullOrWhiteSpace(s)) ?? "";
        }
        static IEnumerable<Dictionary<string,object>> Rows(Dictionary<string,object> row, string key)
        {
            object value;
            var items = row.TryGetValue(key,out value) ? value as IList : null;
            return items == null ? Enumerable.Empty<Dictionary<string,object>>() : items.OfType<Dictionary<string,object>>();
        }
        internal static bool IsPlaylist(Dictionary<string,object> row)
        {
            return row.ContainsKey("entries") || Json.Text(row,"_type")=="playlist" || Json.Text(row,"_type")=="multi_video";
        }
        public static AuthorCatalog FromYtDlpJson(string json,string sourceUrl,int maxItems)
        {
            return FromPlaylist(Json.Parse(json),sourceUrl,maxItems);
        }
        internal static AuthorCatalog FromPlaylist(Dictionary<string,object> root,string sourceUrl,int limit)
        {
            string platform=Arguments.AuthorPlatform(sourceUrl);
            var catalog=new AuthorCatalog{SourceUrl=sourceUrl,ResolvedUrl=sourceUrl,Platform=platform,
                AuthorName=First(root,"uploader","channel","playlist_uploader","creator","title")};
            var landing=First(root,"webpage_url","original_url");
            if(Arguments.IsAuthorUrl(landing))catalog.ResolvedUrl=landing;
            if(!HasAuthorName(catalog.AuthorName,platform) || IsLikelyId(catalog.AuthorName))
            {
                foreach(var entry in Rows(root,"entries"))
                {
                    string candidate=First(entry,"uploader","channel","creator","playlist_uploader");
                    if(HasAuthorName(candidate,platform) && !IsLikelyId(candidate)){catalog.AuthorName=candidate;break;}
                }
            }
            if(!HasAuthorName(catalog.AuthorName,platform))
            {
                string handle=FallbackHandle(catalog.ResolvedUrl);
                if(handle.Length>0)catalog.AuthorName=handle;
            }
            catalog.Flatten(root,false,limit);
            return catalog;
        }
        internal void MergeTabs(List<AuthorCatalog> pages, int limit)
        {
            // A large Videos tab must leave room for Shorts and finished streams.
            int longest = 0;
            foreach (var page in pages)
            {
                longest = Math.Max(longest, page.Items.Count);
                Truncated |= page.Truncated;
                foreach (string tab in page.Tabs)
                    if (!Tabs.Contains(tab)) Tabs.Add(tab);
            }
            for (int i = 0; i < longest; i++)
                foreach (var page in pages)
                    if (i < page.Items.Count) Add(page.Items[i], limit);
        }
        void Flatten(Dictionary<string,object> row,bool shorts,int limit)
        {
            if (Json.Text(row,"live_status")=="is_live" || Json.Text(row,"live_status")=="is_upcoming" || Json.Text(row,"is_live")=="True") return;
            string url=new[]{"webpage_url","url"}.Select(k=>Json.Text(row,k)).FirstOrDefault(Arguments.IsVideoLink);
            if(IsPlaylist(row))
            {
                if(!row.ContainsKey("entries") && Arguments.IsAuthorUrl(url) && Platform=="YouTube" && Arguments.AuthorPlatform(url)==Platform &&
                    Regex.IsMatch(new Uri(url).AbsolutePath,@"/(?:videos|shorts|streams)/?$",RegexOptions.IgnoreCase) && !Tabs.Contains(url))Tabs.Add(url);
                bool shortTab=shorts || Regex.IsMatch(Json.Text(row,"title"),@"(?:^|[\s·-])Shorts$",RegexOptions.IgnoreCase) ||
                    Regex.IsMatch(url??ResolvedUrl,@"/shorts(?:[/?#]|$)",RegexOptions.IgnoreCase);
                var children = Rows(row,"entries").ToList();
                if (Platform=="YouTube" && children.Count>1 && children.All(IsPlaylist))
                {
                    var pages = new List<AuthorCatalog>();
                    foreach (var child in children)
                    {
                        var tab = new AuthorCatalog { Platform=Platform, ResolvedUrl=ResolvedUrl };
                        tab.Flatten(child,shortTab,limit);
                        pages.Add(tab);
                    }
                    MergeTabs(pages,limit);
                }
                else foreach(var child in children)Flatten(child,shortTab,limit);
                if(Json.Number(row,"playlist_count")>children.Count)Truncated=true;
                return;
            }
            if(Arguments.IsAuthorUrl(url))
            {
                if(Platform=="YouTube" && Arguments.AuthorPlatform(url)==Platform && Regex.IsMatch(new Uri(url).AbsolutePath,@"/(?:videos|shorts|streams)/?$",RegexOptions.IgnoreCase) && !Tabs.Contains(url))Tabs.Add(url);
                return;
            }
            string id=Json.Text(row,"id");
            if(String.IsNullOrEmpty(url))
            {
                if(!Regex.IsMatch(id,@"^[\w-]+$"))return;
                if(new[]{"webpage_url","url"}.Select(k=>Json.Text(row,k)).Any(s=>s.Contains(":")||s.Any(Char.IsControl)))return;
                string extractor=First(row,"ie_key","extractor","extractor_key").ToLowerInvariant();
                if(Platform=="YouTube" || extractor=="youtube")url="https://www.youtube.com/watch?v="+id;
                else if(Platform=="哔哩哔哩" || extractor.StartsWith("bilibili"))url="https://www.bilibili.com/video/"+id;
                else if(Platform=="TikTok" || extractor=="tiktok")
                {
                    string handle=First(row,"uploader_id","uploader").TrimStart('@');
                    if(handle.Length==0)handle=new Uri(ResolvedUrl).AbsolutePath.Trim('/').TrimStart('@');
                    if(!Regex.IsMatch(handle,@"^[\w.-]+$"))return;
                    url="https://www.tiktok.com/@"+handle+"/video/"+id;
                }
                else return;
            }
            Add(new AuthorWorkItem{Id=id,Title=PlaylistTitle(row,id),Url=url,Duration=Json.Number(row,"duration"),
                PublishDate=MediaInfo.ParsePublishDate(row),
                Kind=shorts || new Uri(url).AbsolutePath.Contains("/shorts/")?"short":"video"},limit);
        }
        string PlaylistTitle(Dictionary<string,object> row,string id)
        {
            foreach(string key in new[]{"title","alt_title","description"})
            {
                object value;
                if(!row.TryGetValue(key,out value))continue;
                string text=value as string;
                if(!AuthorWorkItem.HasTitle(text,id))continue;
                if(key=="title" && Platform=="Instagram" && Regex.IsMatch(text,@"^(?:Video|Post) by @?[\w.]+$",RegexOptions.IgnoreCase))continue;
                text=Regex.Replace(text,@"\s+"," ").Trim();
                if(key=="description" && text.Length>500)
                    return text.Substring(0,Char.IsHighSurrogate(text[499])?499:500)+"…";
                return text;
            }
            return "";
        }
        internal static AuthorCatalog FromBrowserJson(string json,string source,int limit)
        {
            var data=Json.Parse(json);
            string resolved=Json.Text(data,"resolvedUrl");
            if(!Arguments.IsVideoLink(resolved) || Arguments.AuthorPlatform(resolved)!=Arguments.AuthorPlatform(source))
                throw new InvalidDataException("作者主页返回了无效地址。");
            if(Json.Text(data,"redirectType")=="single")return null;
            var catalog=new AuthorCatalog{SourceUrl=source,ResolvedUrl=resolved,Platform=Arguments.AuthorPlatform(resolved),
                AuthorName=Json.Text(data,"authorName"),Notice=Json.Text(data,"notice"),Truncated=Json.Text(data,"truncated")=="True"};
            if(!HasAuthorName(catalog.AuthorName,catalog.Platform))
            {
                string handle=FallbackHandle(catalog.ResolvedUrl);
                if(handle.Length>0)catalog.AuthorName=handle;
            }
            foreach(var row in Rows(data,"items"))catalog.Add(new AuthorWorkItem{Id=Json.Text(row,"id"),Title=Json.Text(row,"title"),
                Url=Json.Text(row,"url"),Duration=Json.Number(row,"duration"),Kind=Json.Text(row,"kind"),
                PublishDate=MediaInfo.ParsePublishDate(row),
                PreResolvedInfoJson=Json.Text(row,"preResolvedInfoJson")},limit);
            return catalog;
        }
    }

    public sealed class Quality
    {
        public string Label;
        public int Height;
        public override string ToString() { return Label; }
    }

    public static class Arguments
    {
        // Windows CommandLineToArgvW quoting, including trailing slashes and embedded quotes.
        public static string Quote(string value)
        {
            var b = new StringBuilder("\""); int slashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') { b.Append('\\', slashes * 2 + 1); b.Append(c); slashes = 0; continue; }
                b.Append('\\', slashes); slashes = 0; b.Append(c);
            }
            b.Append('\\', slashes * 2); b.Append('"'); return b.ToString();
        }
        internal static bool IsVideoLink(string value)
        {
            Uri uri;
            return Uri.TryCreate(value,UriKind.Absolute,out uri) && (uri.Scheme=="https" || uri.Scheme=="http") &&
                !String.IsNullOrWhiteSpace(uri.Host) && uri.UserInfo.Length==0 && !value.Any(Char.IsControl) &&
                !value.Contains("\\") && !Regex.IsMatch(value,@"^https?://[^/?#]*@",RegexOptions.IgnoreCase);
        }
        public static string ValidateUrl(string value)
        {
            value = value.Trim();
            if (!IsVideoLink(value))
                throw new ArgumentException("请输入完整的 http:// 或 https:// 视频链接。");
            return value;
        }
        public static List<string> SplitLinks(string value)
        {
            var links = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            value = value ?? "";
            bool shareText = ShareSiteLink.IsMatch(value);
            if(shareText)value=Regex.Replace(value,@"\[https?\\?://[^\]\s]+\]\((https?\\?://[^\s]+?)\)(?=\s|$|[\u4e00-\u9fff])","$1",RegexOptions.IgnoreCase);
            var parts = shareText ? Regex.Split(value, @"[\r\n；]+|;(?=\s*https?\\?://)", RegexOptions.IgnoreCase)
                : value.Split(new[] { '\r', '\n', ';', '；' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                string entry = part.Trim();
                if (entry.Length == 0) continue;
                if (!entry.Any(Char.IsWhiteSpace) && IsAuthorUrl(entry))
                {
                    if(seen.Add(entry))links.Add(entry);
                }
                else if (shareText)
                {
                    entry = DouyinShortCode.Replace(entry, m => m.Value.Replace(@"\_", "_").Replace(@"\-", "-"));
                    foreach (Match match in SharedLink.Matches(entry))
                    {
                        string link = match.Groups["scheme"].Value + "://" + match.Groups["address"].Value;
                        // Remove punctuation that closes an English caption's surrounding bracket.
                        if(match.Index>0 && entry[match.Index-1]=='(' && Regex.IsMatch(link,@"\)[.,!?]?$"))
                            link=Regex.Replace(link,@"\)[.,!?]?$","");
                        if (seen.Add(link)) links.Add(link);
                    }
                }
                else
                {
                    if (seen.Add(entry)) links.Add(entry);
                }
            }
            if (links.Count == 0) throw new ArgumentException("没有识别到视频链接。请粘贴完整的分享文案或 http(s) 视频链接。");
            return links;
        }
        static readonly Regex ShareSiteLink = new Regex(@"https?\\?://(?:[\w-]+\.)*(?:youtube\.com|douyin\.com|iesdouyin\.com|xiaohongshu\.com|xhslink\.com|bilibili\.com|b23\.tv|kuaishou\.com|chenzhongtech\.com|weibo\.(?:com|cn)|t\.cn|tiktok\.com|x\.com|twitter\.com|instagram\.com)/",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // Undo Markdown escapes only inside a Douyin short code, before locating the end of the link.
        static readonly Regex DouyinShortCode = new Regex(@"https?\\?://v\.douyin\.com/(?:[a-z0-9_-]|\\[_-])+",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // Share text can contain a Markdown-escaped colon, or Chinese text directly after a short link.
        static readonly Regex SharedLink = new Regex(
            @"(?<scheme>https?)\\?://(?<address>[^\s\u4e00-\u9fff\uD800-\uDFFF；，。！？、【】（）「」《》“”]+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        public static bool HostMatches(string host, params string[] domains)
        {
            return domains.Any(domain => host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));
        }
        internal static string AuthorPlatform(string url)
        {
            if(!IsVideoLink(url))return "";
            string host=new Uri(url).Host;
            if(HostMatches(host,"youtube.com"))return "YouTube";
            if(HostMatches(host,"bilibili.com","b23.tv"))return "哔哩哔哩";
            if(HostMatches(host,"douyin.com","iesdouyin.com"))return "抖音";
            if(HostMatches(host,"xiaohongshu.com","xhslink.com"))return "小红书";
            if(HostMatches(host,"kuaishou.com","chenzhongtech.com"))return "快手";
            if(HostMatches(host,"weibo.com","weibo.cn","t.cn"))return "微博";
            if(HostMatches(host,"mp.weixin.qq.com"))return "微信公众号";
            if(HostMatches(host,"tiktok.com"))return "TikTok";
            if(HostMatches(host,"x.com","twitter.com"))return "X";
            if(HostMatches(host,"instagram.com"))return "Instagram";
            return "";
        }
        public static bool IsAuthorUrl(string url)
        {
            if(!IsVideoLink(url) || IsShortShareUrl(url))return false;
            var uri=new Uri(url);
            string path=uri.AbsolutePath.TrimEnd('/');
            if(Regex.IsMatch(uri.Query,@"[?&](?:modal_id|bvid)=",RegexOptions.IgnoreCase) ||
                (path.EndsWith("/watch",StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(uri.Query,@"[?&]v=",RegexOptions.IgnoreCase)) ||
                Regex.IsMatch(path, @"/(?:video|note|slides|explore|discovery/item|short-video|(?:fw/)?photo|status|detail|tv/show|p|reels?|opus)/|/read/cv",RegexOptions.IgnoreCase))return false;
            switch(AuthorPlatform(url))
            {
                case "YouTube":return Regex.IsMatch(path,@"^/(?:@[^/]+|(?:channel|c|user)/[^/]+)(?:/(?:videos|shorts|streams|featured|playlists|releases|podcasts))?$",RegexOptions.IgnoreCase);
                case "哔哩哔哩":return (uri.Host.Equals("space.bilibili.com",StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(path,@"^/\d+(?:/(?:upload/video|video|lists)(?:/[\w-]+)?)?$",RegexOptions.IgnoreCase)) ||
                    ((uri.Host.Equals("m.bilibili.com",StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("www.bilibili.com",StringComparison.OrdinalIgnoreCase)) && Regex.IsMatch(path,@"^/space/\d+$",RegexOptions.IgnoreCase)) ||
                    (uri.Host.Equals("www.bilibili.com",StringComparison.OrdinalIgnoreCase) && path.StartsWith("/medialist/",StringComparison.OrdinalIgnoreCase));
                case "抖音":return Regex.IsMatch(path,@"^/(?:share/)?user/[^/]+$",RegexOptions.IgnoreCase);
                case "小红书":return Regex.IsMatch(path,@"^/user/profile/[^/]+$",RegexOptions.IgnoreCase);
                case "快手":return HostMatches(uri.Host,"kuaishou.com") && Regex.IsMatch(path,@"^/profile/[^/]+$",RegexOptions.IgnoreCase);
                case "微博":
                    if(uri.Host=="m.weibo.cn")return Regex.IsMatch(path,@"^/(?:u|profile)/\d+$");
                    if(!HostMatches(uri.Host,"weibo.com"))return false;
                    return Regex.IsMatch(path,@"^/(?:u/\d+|n/[^/]+)$") ||
                        (Regex.IsMatch(path,@"^/[\w%.-]+$") && !Regex.IsMatch(path,@"^/(?:u|n|tv|p|ajax|detail|status|login|signup|newlogin|home|search|hot|hotsearch|discover|profile|settings|message|messages|mygroups|fav|friends|about|video|v|ttarticle|weibo|comment|service)$",RegexOptions.IgnoreCase));
                case "TikTok":return Regex.IsMatch(path,@"^/@[\w.-]+$");
                case "X":return Regex.IsMatch(path,@"^/[a-zA-Z0-9_]{1,15}(?:/(?:media|with_replies|highlights))?$",RegexOptions.IgnoreCase) && !Regex.IsMatch(path,@"^/(?:i|home|explore|search|settings|login|logout|signup|account|messages|notifications|compose|intent|share|tos|privacy|about|help|jobs|download|hashtag|lists|bookmarks|communities|premium|grok)(?:/|$)",RegexOptions.IgnoreCase);
                case "Instagram":return Regex.IsMatch(path,@"^/[\w.]+(?:/(?:reels|tagged|channel))?$",RegexOptions.IgnoreCase) && !Regex.IsMatch(path,@"^/(?:p|reel|reels|stories|explore|accounts|direct|about|developer|developers|directory|legal|privacy|api|web|challenge|emails|terms|press|static)(?:/|$)",RegexOptions.IgnoreCase);
                case "微信公众号":return Regex.IsMatch(path,@"^/mp/(?:appmsgalbum|profile_ext)$",RegexOptions.IgnoreCase) ||
                    (path.StartsWith("/s",StringComparison.OrdinalIgnoreCase) && uri.Fragment.Equals("#author",StringComparison.OrdinalIgnoreCase));
                default:return false;
            }
        }
        public static bool IsShortShareUrl(string url)
        {
            if(!IsVideoLink(url))return false;
            var uri=new Uri(url);
            return uri.AbsolutePath.Trim('/').Length>0 && (HostMatches(uri.Host,"xhslink.com") ||
                new[]{"v.douyin.com","b23.tv","v.kuaishou.com","t.cn","vt.tiktok.com","vm.tiktok.com"}.Contains(uri.Host));
        }
        public static string NormalizeAuthorUrl(string url)
        {
            url=ValidateUrl(url);
            var uri=new Uri(url);
            var biliSpace=Regex.Match(uri.AbsolutePath.TrimEnd('/'),@"^/space/(\d+)$",RegexOptions.IgnoreCase);
            if(biliSpace.Success && (uri.Host.Equals("m.bilibili.com",StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("www.bilibili.com",StringComparison.OrdinalIgnoreCase)))
                return "https://space.bilibili.com/"+biliSpace.Groups[1].Value;
            if(uri.Host.Equals("m.youtube.com",StringComparison.OrdinalIgnoreCase) && IsAuthorUrl(url))
                return Regex.Replace(url,@"^(https?://)m\.youtube\.com(?=/|$)","$1www.youtube.com",RegexOptions.IgnoreCase);
            return url;
        }
        public static List<string> ParseAuthorPlaylist(string tools,string url,string proxy,string cookies,int maxItems)
        {
            var args=Common(tools,proxy,cookies);
            args.Remove("--no-playlist");
            url=NormalizeAuthorUrl(url);
            if (HostMatches(new Uri(url).Host, "bilibili.com"))
                args.AddRange(new[] { "--plugin-dirs", Path.Combine(tools,"catalog-plugins") });
            args.AddRange(new[]{"--flat-playlist","--dump-single-json","--skip-download"});
            if(maxItems>0)args.AddRange(new[]{"--playlist-end",maxItems.ToString(CultureInfo.InvariantCulture)});
            args.AddRange(new[]{"--",url});
            return args;
        }
        public static bool IsDomestic(string url)
        {
            Uri uri;
            return Uri.TryCreate(url, UriKind.Absolute, out uri) && HostMatches(uri.Host, "douyin.com","iesdouyin.com",
                "xiaohongshu.com","xhslink.com","xhscdn.com","bilibili.com","b23.tv","hdslb.com","kuaishou.com","chenzhongtech.com","kwimgs.com","yximgs.com","weibo.com","weibo.cn","weibocdn.com","sinaimg.cn","t.cn","mp.weixin.qq.com","weixin.qq.com","mmbiz.qpic.cn","mmbiz.qlogo.cn","mpvideo.qpic.cn","res.wx.qq.com");
        }
        internal static string ParseSystemProxyServer(string proxyServer, string scheme = "https")
        {
            if (String.IsNullOrWhiteSpace(proxyServer)) return "";
            string fallback = "", socks = "", targetScheme = (scheme ?? "https").ToLowerInvariant();
            foreach (string raw in proxyServer.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string part = raw.Trim();
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                if (eq < 0)
                {
                    if (fallback.Length == 0) fallback = part.Contains("://") ? part : "http://" + part;
                    continue;
                }
                string key = part.Substring(0, eq).Trim().ToLowerInvariant();
                string val = part.Substring(eq + 1).Trim();
                if (val.Length == 0) continue;
                if (key == targetScheme) fallback = val.Contains("://") ? val : "http://" + val;
                else if (key == "http" && fallback.Length == 0) fallback = val.Contains("://") ? val : "http://" + val;
                else if ((key == "socks" || key == "socks5") && socks.Length == 0) socks = val.Contains("://") ? val : "socks5://" + val;
            }
            string candidate = fallback.Length > 0 ? fallback : socks;
            Uri uri;
            if (candidate.Length == 0 || !Uri.TryCreate(candidate, UriKind.Absolute, out uri) ||
                !new[] { "http", "https", "socks5", "socks5h", "socks4" }.Contains(uri.Scheme) ||
                String.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length > 0)
                return "";
            return candidate;
        }
        static bool IsLocalOrTestHost(Uri uri)
        {
            if (uri == null || uri.IsLoopback) return true;
            IPAddress ip;
            if (IPAddress.TryParse(uri.Host, out ip) && IPAddress.IsLoopback(ip)) return true;
            string host = uri.Host.ToLowerInvariant();
            return host == "localhost" || host.EndsWith(".localhost") || host.EndsWith(".test") ||
                host.EndsWith(".example") || host.EndsWith(".example.com") || host.EndsWith(".example.org") || host.EndsWith(".invalid");
        }
        public static string SystemProxy(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || IsLocalOrTestHost(uri)) return "";
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                {
                    if (key == null) return "";
                    object enabled = key.GetValue("ProxyEnable");
                    if (enabled == null || Convert.ToInt32(enabled, CultureInfo.InvariantCulture) == 0) return "";
                    return ParseSystemProxyServer(Convert.ToString(key.GetValue("ProxyServer"), CultureInfo.InvariantCulture), uri.Scheme);
                }
            }
            catch { return ""; }
        }
        public static string EffectiveProxy(string url, string configuredProxy, bool bypassDomestic = true)
        {
            if (bypassDomestic && IsDomestic(url)) return "";
            if (!String.IsNullOrWhiteSpace(configuredProxy)) return configuredProxy;
            return SystemProxy(url);
        }
        public static List<string> Common(string tools, string proxy, string cookies)
        {
            var args = new List<string> { "--ignore-config", "--no-plugin-dirs", "--no-playlist", "--encoding", "utf-8", "--no-colors", "--socket-timeout", "25", "--retries", "3", "--extractor-retries", "2", "--no-js-runtimes", "--js-runtimes", "node:" + Path.Combine(tools, "node.exe"), "--ffmpeg-location", tools };
            if (!String.IsNullOrWhiteSpace(proxy))
            {
                Uri uri;
                if (!Uri.TryCreate(proxy.Trim(), UriKind.Absolute, out uri) || !new[] { "http", "https", "socks5", "socks5h", "socks4" }.Contains(uri.Scheme) || String.IsNullOrEmpty(uri.Host))
                    throw new ArgumentException("代理格式不正确，例如 http://127.0.0.1:7890；不用代理时留空。");
                args.AddRange(new[] { "--proxy", proxy.Trim() });
            }
            if (!String.IsNullOrWhiteSpace(cookies))
            {
                if (!File.Exists(cookies)) throw new FileNotFoundException("选择的 Cookie 文件已不存在，请重新选择。");
                args.AddRange(new[] { "--cookies", cookies });
            }
            return args;
        }
        public static List<string> Parse(string tools, string url, string proxy, string cookies)
        {
            var a = Common(tools, proxy, cookies);
            a.AddRange(new[] { "--dump-single-json", "--skip-download", "--playlist-items", "1", "--", ValidateUrl(url) }); return a;
        }
        public static List<string> Download(string tools, MediaInfo info, string folder, string proxy, string cookies, string mode, int height, string codec = "original")
        {
            if (String.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder)) throw new ArgumentException("请选择完整的本地保存路径。");
            var a = Common(tools, proxy, cookies);
            if(info.CheckPlaybackCandidates)a.Add("--check-formats");
            string fullFolder = Path.GetFullPath(folder);
            int trimLength = Math.Max(32, Math.Min(110, 230 - fullFolder.Length));
            string datePrefix = !String.IsNullOrEmpty(info.PublishDate) ? info.PublishDate + " " : "";
            a.AddRange(new[] { "--newline", "--progress", "--progress-delta", "0.3", "--no-simulate", "--no-overwrites", "--continue", "--add-metadata", "--windows-filenames", "--trim-filenames", trimLength.ToString(CultureInfo.InvariantCulture), "-P", folder, "-o", datePrefix + "%(title).70s [%(id)s].%(ext)s", "--progress-template", "download:__PROGRESS__%(progress)j", "--print", "after_move:__FILE__%(filepath)j" });
            a.AddRange(new[]{"--print","before_dl:__STREAMS__%(requested_formats)j"});
            if (mode == "mp3") a.AddRange(new[] { "-f", "ba/b", "-x", "--audio-format", "mp3", "--audio-quality", "0" });
            else if (mode == "audio") a.AddRange(new[] { "-f", "ba/b", "-x" });
            else if (mode == "m4a")
            {
                const string aac = "[acodec~='^(aac|mp4a[.]40)([.]|$)']";
                a.AddRange(new[] { "-f", "ba" + aac + "/b" + aac + "/ba/b", "-x", "--audio-format", "m4a", "--audio-quality", "0" });
                int oIdx = a.IndexOf("-o") + 1;
                a[oIdx] = datePrefix + "[AAC] " + a[oIdx].Substring(datePrefix.Length);
            }
            else
            {
                string filter = height > 0 ? "[height<=?" + height.ToString(CultureInfo.InvariantCulture) + "]" : "";
                if (codec == "mp4-copy" || codec == "av1-copy")
                {
                    bool av1 = codec == "av1-copy";
                    string video = av1 ? "[vcodec~='^(av01|av1)([.]|$)']" : "[vcodec~='^(avc[13]?|h264)([.]|$)']";
                    const string aac = "[acodec~='^(aac|mp4a[.]40)([.]|$)']";
                    const string opus = "[acodec^=opus]";
                    string single = "b" + video + filter;
                    string separate = "bv" + video + filter;
                    string format = separate + "+ba" + aac + "/" + single + aac;
                    if (av1) format += "/" + separate + "+ba" + opus + "/" + single + opus;
                    if (!info.HasAudio) format += "/" + separate;
                    // MP4 direct links may omit codec metadata. Probe downloaded streams before reporting success.
                    format += "/b[ext=mp4]" + filter + video.Replace("~=", "~=?") + aac.Replace("~=", "~=?");
                    a.AddRange(new[] { "-f", format, "--merge-output-format", "mp4", "--remux-video", "mp4" });
                    int oIdx = a.IndexOf("-o") + 1;
                    a[oIdx] = datePrefix + (av1 ? "[AV1 直下] " : "[MP4 快速] ") + a[oIdx].Substring(datePrefix.Length);
                }
                else
                    a.AddRange(new[] { "-f", "bv*" + filter + "+ba/b" + filter + "/bv" + filter, "--merge-output-format", "mkv" });
            }
            a.AddRange(new[] { "--", info.Url }); return a;
        }
    }

    public sealed class RunResult
    {
        public int Code;
        public string Output;
        public string Error;
    }

    public sealed class Engine
    {
        public string ToolsPath { get; private set; }
        public Engine(string toolsPath) { ToolsPath = toolsPath; }
        public void Check()
        {
            foreach (string file in new[] { "yt-dlp.exe", "node.exe", "ffmpeg.exe", "ffprobe.exe", "douyin.cjs", "xiaohongshu.cjs", "browser-media.cjs", "media-assets.cjs", "kuaishou.cjs", "weibo.cjs", "wechat.cjs", "wechat-author.cjs", "gallery-sites.cjs", "asset-transfer.cjs", "author-works.cjs", "catalog-plugins/linkharbor/yt_dlp_plugins/extractor/bilibili_titles.py" })
                if (!File.Exists(Path.Combine(ToolsPath, file))) throw new FileNotFoundException("缺少组件 tools\\" + file + "。请保留整个工具文件夹，不要单独移动启动程序。");
        }
        public Task<RunResult> Run(List<string> args, CancellationToken token, Action<string> onLine, bool capture)
        { return RunTool("yt-dlp.exe",args,token,onLine,capture); }
        public Task<RunResult> RunTool(string tool,List<string> args,CancellationToken token,Action<string> onLine,bool capture)
        {
            if(tool!="yt-dlp.exe"&&tool!="ffmpeg.exe"&&tool!="ffprobe.exe"&&tool!="node.exe")throw new ArgumentException("不支持的处理组件");
            return Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var stdout = new StringBuilder(); var errors = new Queue<string>(); var gate = new object();
                using (var job = new ProcessJob())
                using (var p = new Process())
                {
                    p.StartInfo = new ProcessStartInfo(Path.Combine(ToolsPath, tool), String.Join(" ", args.Select(Arguments.Quote)))
                    {
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
                    };
                    p.OutputDataReceived += (s, e) => { if (e.Data == null) return; if (capture) lock (gate) stdout.AppendLine(e.Data); if (onLine != null) onLine(e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data == null) return; lock (gate) { errors.Enqueue(e.Data); while (errors.Count > 70) errors.Dequeue(); } if (onLine != null) onLine(e.Data); };
                    p.Start();
                    try { job.Add(p); } catch { try { p.Kill(); } catch { } throw; }
                    using (token.Register(() => job.Kill()))
                    {
                        p.BeginOutputReadLine(); p.BeginErrorReadLine(); p.WaitForExit();
                    }
                    token.ThrowIfCancellationRequested();
                    lock (gate) return new RunResult { Code = p.ExitCode, Output = stdout.ToString(), Error = String.Join(Environment.NewLine, errors) };
                }
            });
        }
    }

    // A kernel job owns the whole download tree, including FFmpeg and JavaScript workers.
    // Closing the application or canceling cannot leave descendants running in the background.
    sealed class ProcessJob : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] struct BasicLimits
        {
            public long PerProcessTime, PerJobTime;
            public uint Flags;
            public UIntPtr MinWorkingSet, MaxWorkingSet;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }
        [StructLayout(LayoutKind.Sequential)] struct IoCounters { public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes; }
        [StructLayout(LayoutKind.Sequential)] struct ExtendedLimits
        {
            public BasicLimits Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateJobObject(IntPtr attrs, string name);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref ExtendedLimits limits, uint size);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool TerminateJobObject(SafeFileHandle job, uint code);
        readonly SafeFileHandle handle;
        public ProcessJob()
        {
            handle = CreateJobObject(IntPtr.Zero, null);
            if (handle.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            var limits = new ExtendedLimits { Basic = new BasicLimits { Flags = 0x2000 } };
            if (!SetInformationJobObject(handle, 9, ref limits, (uint)Marshal.SizeOf(typeof(ExtendedLimits)))) { int error = Marshal.GetLastWin32Error(); handle.Dispose(); throw new System.ComponentModel.Win32Exception(error); }
        }
        public void Add(Process process) { if (!AssignProcessToJobObject(handle, process.Handle)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()); }
        public void Kill() { TerminateJobObject(handle, 1); }
        public void Dispose() { handle.Dispose(); }
    }
}
