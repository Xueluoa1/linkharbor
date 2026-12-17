using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LinkHarbor;

class Tests
{
    static int count;
    static string root = AppDomain.CurrentDomain.BaseDirectory;
    static void Check(bool ok, string label) { if (!ok) throw new Exception("FAILED: " + label); count++; Console.WriteLine("PASS " + label); }
    static void Reject(Action action, string label) { bool failed = false; try { action(); } catch (ArgumentException) { failed = true; } Check(failed, label); }
    static void Main(string[] args) { try { Run(args).GetAwaiter().GetResult(); Console.WriteLine("ALL PASSED: " + count); } catch (Exception e) { Console.Error.WriteLine(e); Environment.Exit(1); } }
    static async Task Run(string[] args)
    {
        Check(!AppPaths.Installed && AppPaths.SettingsFile == Path.Combine(root,"settings.json"), "portable settings stay beside program");
        Check(AppPaths.BrowserProfilePath == Path.Combine(root,"data","browser-profile"), "portable browser profile stays beside program");
        Check(new Settings().Folder == Path.Combine(root,"下载"), "portable default downloads preserved");
        string marker = Path.Combine(root,"installed-mode");
        try {
            File.WriteAllText(marker,"test");
            Check(AppPaths.Installed && AppPaths.SettingsFile == Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LinkHarbor","settings.json"), "installed settings outside application directory");
            Check(AppPaths.BrowserProfilePath == Path.Combine(Path.GetDirectoryName(AppPaths.SettingsFile),"browser-profile"), "installed browser profile shares the local settings directory");
            Check(new Settings().Folder == Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),"拾链"), "installed downloads in user videos directory");
        } finally { File.Delete(marker); }
        CheckCookieSettings();
        CheckDownloadSession();
        TestAuthorCatalog();
        foreach(string host in new[]{"v.kuaishou.com","chenzhongtech.com","m.weibo.cn","t.cn","vt.tiktok.com","vm.tiktok.com","x.com","twitter.com","instagram.com"})
        {
            string link="https://"+host+"/post/x";
            Check(Arguments.SplitLinks("观看 share "+link+" 复制此链接；"+link).SequenceEqual(new[]{link}),"share caption "+host);
        }
        Check(new[]{"kwimgs.com","yximgs.com","weibo.com","sinaimg.cn","t.cn"}.All(h=>Arguments.IsDomestic("https://"+h+"/x")) &&
            new[]{"vm.tiktok.com","instagram.com","x.com","weibo.com.example.com"}.All(h=>!Arguments.IsDomestic("https://"+h+"/x")),"domestic CDN and international proxy boundaries");
        var gallery=MediaInfo.FromJson("{\"id\":\"1\",\"extractor\":\"douyin\",\"formats\":[],\"_linkharbor_cookie_jar\":\"fixture\",\"_linkharbor_assets\":[{\"url\":\"https://p.douyinpic.com/a\",\"index\":1,\"kind\":\"image\"}],\"http_headers\":{\"Referer\":\"https://www.douyin.com/\"}}","https://www.douyin.com/note/1",true);
        Check(gallery.HasImages && !gallery.HasAudio && !gallery.HasVideo && gallery.HttpHeaders.ContainsKey("Referer") &&
            !gallery.PreResolvedInfoJson.Contains("_linkharbor_") && gallery.BrowserCookieJar=="fixture","gallery-only metadata isolated from yt-dlp");
        var tik=MediaInfo.FromJson("{\"id\":\"42\",\"extractor\":\"TikTok\",\"formats\":[{\"format_id\":\"download_addr\",\"height\":1080},{\"format_id\":\"play_addr\",\"height\":720}]}","https://www.tiktok.com/@a/video/42");
        Check(tik.FormatCount==1 && !tik.PreResolvedInfoJson.Contains("download_addr"),"TikTok native playback selection survives load-info-json");
        Check(MediaInfo.FormatDuration(0.5)=="00:00:00" && MediaInfo.FormatDuration(3661.99)=="01:01:01",
            "duration displays whole seconds with padded hours, minutes and seconds");
        Check(MediaInfo.FormatDuration(86400)=="24:00:00" && MediaInfo.FormatDuration(360062)=="100:01:02" &&
            MediaInfo.FormatDuration(35999999)=="9999:59:59", "duration preserves total hours through the supported limit");
        Check(new[]{0d,-1d,Double.NaN,Double.PositiveInfinity,Double.NegativeInfinity,35999999.1,Double.MaxValue}
            .All(seconds=>MediaInfo.FormatDuration(seconds)=="—"), "invalid or extreme duration and ETA use a dash");
        Check(Arguments.ValidateUrl(" https://example.com/watch?v=1&list=2 ") == "https://example.com/watch?v=1&list=2", "trim URL without losing query");
        Reject(() => Arguments.ValidateUrl("file:///C:/Windows/win.ini"), "reject local file URLs");
        Reject(() => Arguments.ValidateUrl("--exec calc.exe"), "reject option injection");
        Reject(() => Arguments.ValidateUrl("https://example.com/\nhello"), "reject URL control characters");
        Reject(() => Arguments.Common("tools", "not-a-proxy", ""), "validate proxy");
        var fixture = "{\"title\":\"测试视频\",\"duration\":12,\"formats\":[{\"vcodec\":\"avc1\",\"acodec\":\"none\",\"height\":1080},{\"vcodec\":\"avc1\",\"acodec\":\"none\",\"height\":720},{\"vcodec\":\"none\",\"acodec\":\"aac\"},{\"vcodec\":\"avc1\",\"height\":2160,\"has_drm\":true}]}";
        var info = MediaInfo.FromJson(fixture, "https://example.com/watch");
        Check(info.HasAudio && info.HasVideo && info.Heights.SequenceEqual(new[] { 1080, 720 }), "parse real format list, exclude DRM");
        Check(info.FormatCount == 3, "format count excludes DRM");
        var page = MediaInfo.FromJson("{\"_type\":\"playlist\",\"entries\":["+fixture+"]}", "https://www.bilibili.com/video/BVdemo?p=2");
        Check(page.Title==info.Title && page.Heights.SequenceEqual(info.Heights) && page.PreResolvedInfoJson!=null, "playlist entry retains selected formats for download");
        string proxy="http://127.0.0.1:7890";
        Check(new Settings().BypassProxyForDomestic && new[]{"v.douyin.com","www.iesdouyin.com","xhslink.com","www.xiaohongshu.com","v.xhscdn.com","b23.tv","m.bilibili.com","upos.hdslb.com"}
            .All(h=>Arguments.EffectiveProxy("https://"+h+"/",proxy)==""), "domestic domains bypass proxy by default");
        Check(Arguments.EffectiveProxy("https://youtube.com/",proxy)==proxy && Arguments.EffectiveProxy("https://douyin.com.example.org/",proxy)==proxy &&
            Arguments.EffectiveProxy("https://www.bilibili.com/",proxy,false)==proxy, "proxy toggle and exact domain boundaries");
        Check(Arguments.ParseSystemProxyServer("127.0.0.1:7897")=="http://127.0.0.1:7897" &&
            Arguments.ParseSystemProxyServer("http=127.0.0.1:7890;https=127.0.0.1:7891;socks=127.0.0.1:7892","https")=="http://127.0.0.1:7891" &&
            Arguments.ParseSystemProxyServer("http=127.0.0.1:7890;https=127.0.0.1:7891","http")=="http://127.0.0.1:7890" &&
            Arguments.ParseSystemProxyServer("socks=127.0.0.1:10808")=="socks5://127.0.0.1:10808" &&
            Arguments.ParseSystemProxyServer("http://user:pass@127.0.0.1:7890")=="" &&
            Arguments.SystemProxy("http://127.0.0.1:8080/video.mp4")=="" &&
            Arguments.SystemProxy("https://fixture.example.org/video.mp4")=="","system proxy parsing and loopback/test isolation");
        var shareUrls=new[]{"https://v.douyin.com/test/","https://www.douyin.com/note/123","https://www.iesdouyin.com/share/video/123/",
            "https://m.douyin.com/video/123","https://www.douyin.com/jingxuan?modal_id=123","https://xhslink.com/a/demo",
            "https://www.xiaohongshu.com/discovery/item/abc?xsec_token=a%2Fb+=&xsec_source=share",
            "https://b23.tv/demo","https://www.bilibili.com/video/BVdemo?p=2"};
        Check(Arguments.SplitLinks(String.Join("\n",shareUrls.Select(u=>"推荐【"+u+"】复制打开📱"))).SequenceEqual(shareUrls),"domestic share text preserves tokens and selected part");
        string signed="https://www.xiaohongshu.com/explore/abc?xsec_token=a)b;z[0]&xsec_source=share";
        Check(Arguments.SplitLinks("分享 "+signed+"复制").Single()==signed &&
            Arguments.SplitLinks("["+shareUrls[0]+"]("+shareUrls[0]+") 复制").Single()==shareUrls[0],"preserve query punctuation and unwrap Markdown links");
        Check(MediaInfo.FromJson("{\"formats\":[{\"ext\":\"mp4\"}]}", "https://example.com").HasVideo, "generic video without codec metadata");
        bool rejectPlaylist = false; try { MediaInfo.FromJson("{\"_type\":\"playlist\",\"entries\":[]}", "https://example.com"); } catch (InvalidOperationException) { rejectPlaylist = true; }
        Check(rejectPlaylist, "reject playlist");
        bool rejectLive = false; try { MediaInfo.FromJson("{\"live_status\":\"is_live\"}", "https://example.com"); } catch (InvalidOperationException) { rejectLive = true; }
        Check(rejectLive, "reject ongoing livestream");
        var dl = Arguments.Download("tools", info, root, "", "", "video", 720);
        Check(dl.Contains("bv*[height<=?720]+ba/b[height<=?720]/bv[height<=?720]") && dl.Contains("--add-metadata") && dl[dl.Count - 2] == "--", "bounded resolution permits unknown height, embeds metadata and preserves URL separator");
        var dated = MediaInfo.FromJson("{\"title\":\"发布测试\",\"channel\":\"演示作者\",\"upload_date\":\"20261217\",\"formats\":[{\"vcodec\":\"avc1\",\"height\":1080}]}", "https://example.com/dated");
        var datedDl = Arguments.Download("tools", dated, root, "", "", "video", 0);
        Check(dated.Author == "演示作者" && dated.PublishDate == "2026-12-17" && datedDl[datedDl.IndexOf("-o") + 1].StartsWith("2026-12-17 "), "publish date prefixes output filename and preserves channel author");
        Check(Arguments.Download("tools", info, root, "", "", "mp3", 0).Contains("--audio-format"), "MP3 conversion arguments");

        var fake = new Engine(Path.Combine(root, "fake-tools"));
        var sample = new[] { "", "path with spaces", "中文路径", "ends\\", "quote\"inside", "slashes\\\\\"quote", "https://example.com/?a=1&b=%2F", "$(calc) & echo nope" };
        var echo = await fake.Run(sample.ToList(), CancellationToken.None, null, true);
        var received = Json.Serializer().Deserialize<string[]>(echo.Output.TrimStart('\uFEFF'));
        Check(sample.SequenceEqual(received), "Windows argv round trip including shell metacharacters");
        string pidPath = Path.Combine(root, "child-pid.txt");
        using (var cancel = new CancellationTokenSource())
        {
            var running = fake.Run(new List<string> { "--sleep", pidPath }, cancel.Token, null, false);
            for (int i = 0; i < 100 && !File.Exists(pidPath); i++) await Task.Delay(50);
            Check(File.Exists(pidPath), "cancellation fixture started child");
            int pid = Int32.Parse(File.ReadAllText(pidPath)); var timer = Stopwatch.StartNew(); cancel.Cancel();
            bool canceled = false; try { await running; } catch (OperationCanceledException) { canceled = true; }
            Check(canceled, "cancellation returns canceled state");
            Check(timer.Elapsed.TotalSeconds < 5, "cancellation finishes within 5 seconds");
            bool gone = false; try { gone = Process.GetProcessById(pid).HasExited; } catch (ArgumentException) { gone = true; }
            Check(gone, "cancellation terminates child process tree");
        }
        if (args.Length == 0) return;
        string tools = Path.GetFullPath(Path.Combine(root, "../tools"));
        var engine = new Engine(tools); engine.Check();
        string baseUrl = args[0];
        var parsed = await engine.Run(Arguments.Parse(tools, baseUrl + "/video.mp4", "", ""), CancellationToken.None, null, true);
        Check(parsed.Code == 0, "actual yt-dlp parses local HTTP video: " + parsed.Error);
        var direct = MediaInfo.FromJson(parsed.Output, baseUrl + "/video.mp4");
        Check(direct.HasVideo && direct.HasAudio, "generic HTTP video enables download");
        var manifest = await engine.Run(Arguments.Parse(tools, baseUrl + "/manifest.mpd", "", ""), CancellationToken.None, null, true);
        Check(manifest.Code == 0, "actual yt-dlp parses DASH manifest: " + manifest.Error);
        var dash = MediaInfo.FromJson(manifest.Output, baseUrl + "/manifest.mpd");
        Check(dash.HasVideo && dash.HasAudio && dash.Heights.Contains(180), "DASH video/audio and quality detection");
        string outDir = Path.Combine(root, "下载 空格", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(outDir);
        string file = ""; int events = 0;
        Action<string> progress = line => { if (line.StartsWith("__FILE__")) file = Json.Serializer().Deserialize<string>(line.Substring(8)); if (line.StartsWith("__PROGRESS__")) { var p = Json.Parse(line.Substring(12)); events++; } };
        var unknownHeight = await engine.Run(Arguments.Download(tools, direct, outDir, "", "", "video", 720), CancellationToken.None, progress, false);
        Check(direct.Heights.Count==0 && unknownHeight.Code==0 && File.Exists(file), "actual download with a 720p cap and missing height: " + unknownHeight.Error);
        file=""; events=0;
        var video = await engine.Run(Arguments.Download(tools, dash, outDir, "", "", "video", 180), CancellationToken.None, progress, false);
        Check(video.Code == 0 && File.Exists(file) && Path.GetExtension(file) == ".mkv", "actual download and merge MKV: " + video.Error);
        Check(events > 0, "structured progress events received");
        Check(Probe(tools, file).Contains("video") && Probe(tools, file).Contains("audio"), "merged file has video AND audio streams");
        var modified = File.GetLastWriteTimeUtc(file);
        var repeated = await engine.Run(Arguments.Download(tools, dash, outDir, "", "", "video", 180), CancellationToken.None, progress, false);
        Check(repeated.Code == 0 && File.GetLastWriteTimeUtc(file) == modified, "repeat download preserves completed file");
        file = "";
        var mp3 = await engine.Run(Arguments.Download(tools, direct, outDir, "", "", "mp3", 0), CancellationToken.None, progress, false);
        Check(mp3.Code == 0 && File.Exists(file) && Path.GetExtension(file) == ".mp3", "actual MP3 conversion: " + mp3.Error);
        Check(Probe(tools, file).Contains("mp3"), "MP3 file contains MP3 audio codec");
        file = "";
        var audio = await engine.Run(Arguments.Download(tools, dash, outDir, "", "", "audio", 0), CancellationToken.None, progress, false);
        Check(audio.Code == 0 && File.Exists(file) && !Probe(tools, file).Contains("video"), "original audio extraction");
        var failed = await engine.Run(Arguments.Parse(tools, baseUrl + "/missing", "", ""), CancellationToken.None, null, true);
        Check(failed.Code != 0 && failed.Error.Length > 0, "HTTP error propagated");
    }
    static string Probe(string tools, string file)
    {
        using (var p = Process.Start(new ProcessStartInfo(Path.Combine(tools, "ffprobe.exe"), "-v error -show_entries stream=codec_type,codec_name -of json " + Arguments.Quote(file)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
        { string result = p.StandardOutput.ReadToEnd(); p.WaitForExit(); if (p.ExitCode != 0) throw new Exception("ffprobe failed"); return result; }
    }

    static void TestAuthorCatalog()
    {
        foreach(string path in new[]{"www.youtube.com/@abc","youtube.com/c/name/videos","youtube.com/channel/UC123/shorts",
            "m.youtube.com/@abc/Playlists","space.bilibili.com/123","space.bilibili.com/123/upload/video","m.bilibili.com/space/123",
            "www.bilibili.com/space/123","www.bilibili.com/medialist/play/123",
            "www.douyin.com/user/sec_uid","m.douyin.com/share/user/id","xiaohongshu.com/user/profile/123?xsec_token=a%2Bb",
            "live.kuaishou.com/profile/123","weibo.com/u/123","weibo.com/n/name","m.weibo.cn/profile/123",
            "tiktok.com/@user","x.com/author","x.com/author/media","twitter.com/author","instagram.com/author/",
            "www.instagram.com/xiaofanqie00/reels/","www.instagram.com/xiaofanqie00/tagged/"})
            Check(Arguments.IsAuthorUrl("https://"+path),"author route "+path);
        Check(Arguments.NormalizeAuthorUrl("https://m.bilibili.com/space/123?from=share")=="https://space.bilibili.com/123" &&
            Arguments.NormalizeAuthorUrl("https://m.youtube.com/@abc/Shorts")=="https://www.youtube.com/@abc/Shorts",
            "mobile author routes normalize to canonical desktop URLs");
        string deepFolder="C:\\"+new string('a',157);
        var deepArgs=Arguments.Download("tools",new MediaInfo{Url="https://example.com/v",HasVideo=true},deepFolder,"","","video",0);
        Check(deepArgs[deepArgs.IndexOf("--trim-filenames")+1]=="70","deep author folders tighten filename trim budget automatically");
        foreach(string path in new[]{"www.douyin.com/user/self?modal_id=123","www.tiktok.com/@a/video/42","youtube.com/watch?v=abc",
            "x.com/u/status/1","x.com/settings","x.com/i/bookmarks","instagram.com/stories/","instagram.com/reels/DhALUUAz6nU/",
            "www.instagram.com/xiaofanqie00/reel/DhALUUAz6nU/","weibo.com/home","weibo.com/watch?v=42","evil.test/@abc","user@youtube.com/@abc"})
            Check(!Arguments.IsAuthorUrl("https://"+path),"single or reserved route "+path);
        Check(new[]{"v.douyin.com","xhslink.com","b23.tv","t.cn","v.kuaishou.com","vt.tiktok.com","vm.tiktok.com"}
            .All(host=>Arguments.IsShortShareUrl("https://"+host+"/code")) && !Arguments.IsShortShareUrl("https://b23.tv.example/a"),"short host boundaries");
        string source="https://www.youtube.com/@abc";
        var flags=Arguments.ParseAuthorPlaylist("tools",source,"","",120);
        Check(!flags.Contains("--no-playlist") && flags.Contains("--flat-playlist") && flags[flags.IndexOf("--playlist-end")+1]=="120" && flags.Last()==source,"author playlist argv");
        var spaceArgs=Arguments.ParseAuthorPlaylist("tools","https://m.bilibili.com/space/123","","",120);
        int plugins=spaceArgs.IndexOf("--plugin-dirs");
        Check(plugins>spaceArgs.IndexOf("--no-plugin-dirs") && spaceArgs[plugins+1]==Path.Combine("tools","catalog-plugins") &&
            spaceArgs.Last()=="https://space.bilibili.com/123" &&
            !flags.Contains("--plugin-dirs"),"only Bilibili catalogs load the bundled title extension");
        var duplicates=new AuthorCatalog();
        string workUrl="https://www.bilibili.com/video/BV1abc";
        foreach(var title in new[]{"","真实标题","作品 BV1abc"})
            duplicates.Add(new AuthorWorkItem {Id="BV1abc",Url=workUrl,Title=title},1);
        Check(duplicates.Items.Single().Title=="真实标题" && !duplicates.Truncated,"a later card fills a missing title without changing order or count");
        foreach(string platformUrl in new[]{"https://youtube.com/@author","https://www.tiktok.com/@author","https://x.com/author","https://instagram.com/author/"})
        {
            var metadata=Json.Serializer().Serialize(new{entries=new object[]{
                new{id="abc",url="https://example.com/work",title="abc",description="作者正文\n第二行"},
                new{id="xyz",url="https://example.com/another",title="原始标题",description="说明"},
                new{id="missing",url="https://example.com/no-title"}}});
            var page=AuthorCatalog.FromYtDlpJson(metadata,platformUrl,3);
            var extra=new AuthorCatalog {Platform=page.Platform};
            extra.Add(new AuthorWorkItem{Id="missing",Title="网页补充标题",Url="https://example.com/no-title"},3);
            extra.Add(new AuthorWorkItem{Id="xyz",Title="其他文字",Url="https://example.com/another"},3);
            extra.Add(new AuthorWorkItem{Id="unrelated",Title="其他作品",Url="https://example.com/outside"},3);
            page.FillMissingTitles(extra);
            Check(page.Items.Select(i=>i.Title).SequenceEqual(new[]{"作者正文 第二行","原始标题","网页补充标题"}),
                "native author titles, descriptions and matched page enrichment: "+page.Platform);
        }
        var json=Json.Serializer().Serialize(new{channel="作者",entries=new object[]{
            new{_type="playlist",title="Videos",entries=new object[]{new{id="a"},new{id="b",live_status="is_live"},new{id="y",live_status="is_upcoming"}}},
            new{_type="playlist",title="Shorts",entries=new object[]{new{id="a"},new{id="c",title="短片"}}},
            new{id="z",url="https://user:secret@example.test/a"}}});
        var cat=AuthorCatalog.FromYtDlpJson(json,source,120);
        Check(cat.AuthorName=="作者" && cat.Items.Count==2 && cat.Items[0].Url.EndsWith("watch?v=a") &&
            cat.Items[0].Title=="作品 a" && cat.Items[1].Kind=="short" && cat.Items[1].Index==2,"nested channel tabs, completed videos, deduplication and URL validation");
        var channelTabs = new[] {"Videos","Live","Shorts"}.Select(tab=>new {
            _type="playlist", title="Channel - "+tab, entries=Enumerable.Range(1,5).Select(i=>new { id=tab+i }).ToArray()
        }).ToArray();
        var capped = AuthorCatalog.FromYtDlpJson(Json.Serializer().Serialize(new {entries=channelTabs}),source,3);
        Check(capped.Truncated && capped.Items.Select(item=>item.Id).SequenceEqual(new[] {"Videos1","Live1","Shorts1"}) &&
            capped.Items[2].Kind=="short","first page of a large channel includes each available tab");
        var flat=AuthorCatalog.FromYtDlpJson("{\"entries\":[{\"id\":\"BV1abc\"},{\"id\":\"BV2abc\"}]}","https://space.bilibili.com/123",1);
        Check(flat.Truncated && flat.Items.Single().Url=="https://www.bilibili.com/video/BV1abc","flat Bilibili page URL and cap");
        var ig=AuthorCatalog.FromYtDlpJson("{\"title\":\"Instagram\",\"entries\":[{\"id\":\"De6OBcWAeoV\",\"url\":\"https://www.instagram.com/p/De6OBcWAeoV/\"}]}","https://www.instagram.com/necomimi_b/",5);
        Check(ig.AuthorName=="necomimi_b","Instagram handle fallback replaces generic platform title");
        ig.FillMissingTitles(new AuthorCatalog{Platform="Instagram",AuthorName="진희냥"});
        Check(ig.AuthorName=="진희냥","browser enrichment upgrades fallback handle to display author name");
    }
    static void CheckCookieSettings()
    {
        string file=Path.Combine(root,"cookie-settings-"+Guid.NewGuid().ToString("N")+".json");
        try
        {
            File.WriteAllText(file,"{\"CookieFile\":\"old.txt\"}");
            var legacy=Settings.Read(file);
            Check(legacy.BoundCookieFiles().SequenceEqual(new[]{"old.txt"}),"restore legacy single-cookie binding");
            Check(legacy.PreferredMode==0 && legacy.PreferredVideoCodec==0,"legacy format preferences use defaults");
            Settings.Update(file,s=>{s.PreferredMode=3;s.PreferredVideoCodec=5;});
            var saved=Settings.Read(file);
            Check(saved.ModeFor(true)==3 && saved.ModeFor(false)==3 && saved.PreferredVideoCodec==5,"persist M4A and AV1 preferences across restart");
            Settings.Update(file,s=>{s.PreferredMode=-1;s.PreferredVideoCodec=6;});
            saved=Settings.Read(file);
            Check(saved.PreferredMode==0 && saved.ModeFor(false)==1 && saved.PreferredVideoCodec==0,"invalid preferences fall back and audio-only selection is transient");
            Settings.Update(file,s=>s.UpdateCookieFiles(new[]{"second.txt","third.txt","second.txt"}));
            Check(Settings.Read(file).BoundCookieFiles().SequenceEqual(new[]{"old.txt","second.txt","third.txt"}),"multiple bindings survive restart in insertion order");
            Settings.Update(file,s=>s.UpdateCookieFiles(new[]{"OLD.txt"}));
            Check(Settings.Read(file).BoundCookieFiles().SequenceEqual(new[]{"second.txt","third.txt","OLD.txt"}),"rebinding a file promotes it without duplicates");
            Settings.Update(file,s=>s.RemoveCookieFile("THIRD.txt"));
            Check(Settings.Read(file).BoundCookieFiles().SequenceEqual(new[]{"second.txt","OLD.txt"}),"removing one binding preserves the others and their priority on restart");
            Settings.Update(file,s=>s.UpdateCookieFiles(new string[0]));
            Settings.Update(file,s=>s.Proxy="");
            Check(Settings.Read(file).BoundCookieFiles().Length==0 && Settings.Read(file).CookieFile==null,"clearing all bindings survives restart and later settings saves");
        }
        finally {if(File.Exists(file))File.Delete(file);}
    }

    static void CheckDownloadSession()
    {
        string file=Path.Combine(root,"session-test-"+Guid.NewGuid().ToString("N")+".json");
        try
        {
            var session=new DownloadSession{
                InputText="https://www.instagram.com/msdumpling_/",
                Folder=root,AuthorFolder=Path.Combine(root,"msdumpling_"),AuthorLabel="msdumpling_",
                ModeIndex=0,HeightLimit=1080,CodecIndex=1,KeepBatchNames=true,
                Jobs=new List<ResumeJobEntry>{
                    new ResumeJobEntry{Number=1,Url="https://example.com/1",Title="作品1",State="Complete",File=Path.Combine(root,"1.mp4")},
                    new ResumeJobEntry{Number=2,Url="https://example.com/2",Title="作品2",State="Pending",DeferredParse=true}
                }
            };
            DownloadSession.Save(file,session);
            var loaded=DownloadSession.Load(file);
            Check(loaded!=null && loaded.HasPending && loaded.AuthorLabel=="msdumpling_" && loaded.HeightLimit==1080 && loaded.Jobs.Count==2,"persist and reload pending download session");
            session.Jobs[1].State="Complete";
            DownloadSession.Save(file,session);
            Check(!File.Exists(file) && DownloadSession.Load(file)==null,"completed session removes session file automatically");
        }
        finally {if(File.Exists(file))File.Delete(file);}
    }
}
