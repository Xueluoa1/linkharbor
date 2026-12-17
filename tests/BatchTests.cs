using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using LinkHarbor;

class BatchTests
{
    static int count;
    static void Check(bool ok,string label){if(!ok)throw new Exception("FAILED: "+label);Console.WriteLine("PASS "+label);count++;}
    static void Main(string[] args){try{Run(args[0]).GetAwaiter().GetResult();Console.WriteLine("BATCH PASSED: "+count);}catch(Exception e){Console.Error.WriteLine(e);Environment.Exit(1);}}
    static async Task Run(string origin)
    {
        var split=Arguments.SplitLinks(" https://example.com/a?x=1&b=2\r\nhttps://example.com/b；https://example.com/c;https://example.com/a?x=1&b=2;\n ");
        Check(split.Count==3&&split[0].EndsWith("?x=1&b=2"),"newline, both semicolons, whitespace and duplicate links");
        const string shortLink = "https://v.douyin.com/Example01/";
        const string caption = @"[1.23 :6pm 06/04 trr:/ t@e.Ok 示例作品 # 分享  https\://v.douyin.com/Example01/ 复制此链接，打开Dou音搜索，直接观看视频！]";
        Check(Arguments.SplitLinks(caption).SequenceEqual(new[]{shortLink}), "extract only the URL from the complete escaped Douyin share");
        const string escapedShare = @"[7.41 oDu:/ :6pm i@P.kP 12/11 示例作品 # 分享  https\://v.douyin.com/\_Example02/ 复制此链接，打开Dou音搜索，直接观看视频！]";
        const string escapedLink = "https://v.douyin.com/_Example02/";
        Check(Arguments.SplitLinks(escapedShare + "\n" + escapedLink).SequenceEqual(new[]{escapedLink}),
            "restore escaped leading underscore from full Douyin caption and deduplicate");
        Check(Arguments.SplitLinks(@"看 https://v.douyin.com/a\_b\-c/复制此链接").Single() == "https://v.douyin.com/a_b-c/",
            "restore escapes inside short code before adjacent caption text");
        Check(Arguments.SplitLinks(caption + "\r\n" + shortLink + "复制此链接；分享【https://v.douyin.com/Next/】\nhttps://example.com/watch?v=2&list=3")
            .SequenceEqual(new[]{shortLink, "https://v.douyin.com/Next/", "https://example.com/watch?v=2&list=3"}), "mixed share texts, punctuation, bare URL and deduplication");
        Check(Arguments.SplitLinks("作品标题\nhttps://www.douyin.com/user/self?modal_id=123&showTab=like\n复制此链接").Single()
            == "https://www.douyin.com/user/self?modal_id=123&showTab=like", "multiline caption preserves work URL query");
        bool empty=false;try{Arguments.SplitLinks(" ;；\r\n ");}catch(ArgumentException){empty=true;}Check(empty,"empty batch rejected");
        var progress=new BatchJob(1,"https://example.com");progress.ResetDownload();
        progress.ApplyLine("__STREAMS__[{\"format_id\":\"v\"},{\"format_id\":\"a\"}]");
        progress.ApplyLine("__PROGRESS__{\"filename\":\"video\",\"downloaded_bytes\":100,\"total_bytes\":100,\"status\":\"finished\"}");
        double videoDone=progress.Snapshot().Progress;
        progress.ApplyLine("__PROGRESS__{\"filename\":\"audio\",\"downloaded_bytes\":25,\"total_bytes\":100,\"status\":\"downloading\"}");
        Check(videoDone==47.5&&progress.Snapshot().Progress>videoDone&&progress.Snapshot().Progress<100,"separate audio stream advances progress without resetting or finishing early");
        progress.SetState(JobState.Failed,"fixture failure");
        Check(BatchRunner.TotalProgress(new[]{progress.Snapshot(),new BatchJob(2,"https://example.com/b").Snapshot()})<50,"failed and waiting tasks are not counted as complete");
        var engine=new Engine(Path.GetFullPath("tools"));var runner=new BatchRunner(engine);
        var jobs=new[]{new BatchJob(1,origin+"/video.mp4?alias=one"),new BatchJob(2,origin+"/video.mp4?alias=two"),new BatchJob(3,"invalid link")};
        string folder=Path.GetFullPath(Path.Combine("test-output","batch-"+Guid.NewGuid().ToString("N")));Directory.CreateDirectory(folder);
        string cookie=Path.Combine(folder,"fixture-cookies.txt"),cookieText="# Netscape HTTP Cookie File\r\n127.0.0.1\tFALSE\t/\tFALSE\t0\tfixture\ttest\r\n";File.WriteAllText(cookie,cookieText);
        CheckSiteCookies(folder);
        await CheckDeferred(runner,origin,folder);
        await CheckGallery(engine,origin,folder);
        await CheckMixedSiteDownloads(runner,origin,folder);
        await runner.ParseAsync(jobs,"",cookie,CancellationToken.None);
        Check(jobs.Count(j=>j.Snapshot().State==JobState.Ready)==2&&jobs[2].Snapshot().State==JobState.Failed,"invalid link does not block valid parses");
        await runner.DownloadAsync(jobs,folder,"",cookie,"video",0,CancellationToken.None);
        var views=jobs.Select(j=>j.Snapshot()).ToArray();
        Check(views[0].State==JobState.Complete&&views[1].State==JobState.Complete&&File.Exists(views[0].File)&&File.Exists(views[1].File),"batch downloads and validates both local files");
        Check(views[0].File!=views[1].File,"same-title and same-id links have separate output files");
        Check(File.ReadAllText(cookie)==cookieText,"parallel processes preserve original Cookie file");
        Check(Math.Abs(BatchRunner.TotalProgress(views)-200.0/3)<0.01,"partial failure retains honest total progress");
        await runner.DownloadAsync(jobs,folder,"",cookie,"video",0,CancellationToken.None,"h265");
        Check(jobs.Take(2).All(j=>j.Snapshot().State==JobState.Complete&&j.Snapshot().File.EndsWith("[H265].mp4")&&File.Exists(j.Snapshot().File)),"parallel batch tasks each produce a separate HEVC MP4");
        Check(jobs[2].Snapshot().State==JobState.Failed&&Math.Abs(BatchRunner.TotalProgress(jobs.Select(j=>j.Snapshot()))-200.0/3)<0.01,"conversion completion preserves partial-failure aggregate state");
        var repeated=new[]{new BatchJob(1,origin+"/video.mp4"),new BatchJob(2,origin+"/video.mp4"),new BatchJob(3,"invalid link")};
        await runner.ParseAsync(repeated,"","",CancellationToken.None);
        await runner.DownloadAsync(repeated,folder,"","","video",0,CancellationToken.None);
        var single=repeated[0].Snapshot();
        Check(single.State==JobState.Complete && repeated[1].Snapshot().State==JobState.Duplicate &&
            repeated[2].Snapshot().State==JobState.Failed && File.Exists(single.File) &&
            !Path.GetFileName(single.File).StartsWith("[",StringComparison.Ordinal),
            "one selected video keeps its plain filename alongside a duplicate and a failed parse");
        await CheckRetry(runner,origin,folder,jobs);
        string linksFile=Path.Combine(folder,"links.txt");
        File.WriteAllText(linksFile,"视频链接 "+origin+"/video.mp4");
        Check(!SiteCookieFile.IsCookieDocument(linksFile) && SiteCookieFile.IsCookieDocument(cookie),
            "route UTF-8 link lists to text and Netscape documents to cookie binding");
        await CheckFormats(engine, runner, origin, folder);
        var slow=Enumerable.Range(0,5).Select(i=>new BatchJob(i+1,origin+"/slow-"+(char)('a'+i)+".mp4")).ToArray();
        await runner.ParseAsync(slow,"","",CancellationToken.None);
        Check(slow.All(j=>j.Media!=null),"five slow test media parsed");
        using(var client=new WebClient())client.DownloadString(origin+"/reset-metrics");
        var running=runner.DownloadAsync(slow,folder,"","","video",0,CancellationToken.None);
        bool queued=false;int max=0;
        while(!running.IsCompleted)
        {var state=slow.Select(j=>j.Snapshot()).ToArray();max=Math.Max(max,state.Count(v=>v.State==JobState.Downloading||v.State==JobState.Processing));queued|=state.Any(v=>v.State==JobState.Queued);await Task.Delay(50);}
        await running;
        double peak;using(var client=new WebClient())peak=Json.Number(Json.Parse(client.DownloadString(origin+"/metrics")),"peak");
        Check(peak>=2&&peak<=3&&max==3&&queued,"real overlapping HTTP downloads obey three-job limit and queue extra tasks");
        Check(slow.All(j=>j.Snapshot().State==JobState.Complete)&&BatchRunner.TotalProgress(slow.Select(j=>j.Snapshot()))==100,"all five files finish with 100 percent total");
        using(var cancel=new CancellationTokenSource())
        {
            string cancelFolder=Path.Combine(folder,"cancel");
            var active=runner.DownloadAsync(slow,cancelFolder,"","","video",0,cancel.Token);
            await Task.Delay(800);cancel.Cancel();bool canceled=false;
            try{await active;}catch(OperationCanceledException){canceled=true;}
            Check(canceled&&slow.All(j=>j.Snapshot().State==JobState.Canceled),"cancel stops running and queued tasks");
            Check(!Directory.GetFiles(cancelFolder,"*.mp4").Any(),"queued tasks do not produce completed files after cancel");
        }
        // One parsed task loses its source; the other should still complete.
        var mixed=new[]{new BatchJob(1,origin+"/missing.mp4"),new BatchJob(2,origin+"/video.mp4")};
        mixed[0].Parsed(MediaInfo.FromJson("{\"title\":\"missing\",\"formats\":[{\"ext\":\"mp4\"}]}",origin+"/missing.mp4"));
        await runner.ParseAsync(new[]{mixed[1]},"","",CancellationToken.None);
        await runner.DownloadAsync(mixed,folder,"","","video",0,CancellationToken.None);
        Check(mixed[0].Snapshot().State==JobState.Failed&&mixed[1].Snapshot().State==JobState.Complete,"download failure does not cancel other tasks");
    }

    static async Task CheckDeferred(BatchRunner runner,string origin,string folder)
    {
        string dest=BatchRunner.AuthorFolder(folder,"CON.txt.. ");
        Check(Path.GetDirectoryName(dest)==folder && Path.GetFileName(dest)=="_CON.txt","author folder stays inside base and cleans device names");
        var jobs=Enumerable.Range(0,5).Select(i=>BatchJob.FromAuthorWork(i+1,new AuthorWorkItem{Title="作者作品 "+i,
            Kind="video",Url=origin+"/slow-"+(char)('a'+i)+".mp4"})).ToArray();
        Check(jobs.All(j=>j.Media==null && j.DeferredParse) && jobs[0].Snapshot().Title=="作者作品 0","author tasks queued with titles and no initial parse");
        var run=runner.DownloadAsync(jobs,dest,"","","video",720,CancellationToken.None);
        bool overlaps=false;int peak=0;
        while(!run.IsCompleted){
            var states=jobs.Select(j=>j.Snapshot().State).ToArray();
            peak=Math.Max(peak,states.Count(s=>s==JobState.Parsing || s==JobState.Downloading || s==JobState.Processing));
            overlaps|=states.Contains(JobState.Queued) && states.Contains(JobState.Downloading);
            await Task.Delay(40);
        }
        await run;
        Check(peak==3 && overlaps && jobs.All(j=>j.Snapshot().State==JobState.Complete && File.Exists(j.Snapshot().File) &&
            Path.GetDirectoryName(j.Snapshot().File)==dest),"deferred parses flow straight into downloads in the same three slots");
        var twins=Enumerable.Range(1,2).Select(i=>BatchJob.FromAuthorWork(i,new AuthorWorkItem{Url=origin+"/video.mp4",Kind="video",Title="重复"})).ToArray();
        await runner.DownloadAsync(twins,dest,"","","video",0,CancellationToken.None);
        Check(twins.Count(j=>j.Snapshot().State==JobState.Duplicate)==1 && twins.Count(j=>j.Snapshot().State==JobState.Complete)==1,"concurrent author tasks deduplicate after resolving identity");
        string deepBase=Path.Combine(folder,new string('d',Math.Max(10,130-folder.Length)));
        string deepAuthor=BatchRunner.AuthorFolder(deepBase,new string('作',30));
        Check(deepAuthor.Length>120 && deepAuthor.Length<=BatchRunner.MaxAuthorDirectoryLength,"author folder supports deeper realistic paths within budget");
        var retryDeferred=new[]{
            BatchJob.FromAuthorWork(1,new AuthorWorkItem{Url=origin+"/video.mp4",Kind="video",Title="已完成"}),
            BatchJob.FromAuthorWork(2,new AuthorWorkItem{Url=origin+"/slow-a.mp4",Kind="video",Title="待重试"}),
            BatchJob.FromAuthorWork(3,new AuthorWorkItem{Url=origin+"/video.mp4",Kind="video",Title="重复待重试"})
        };
        await runner.DownloadAsync(new[]{retryDeferred[0]},deepAuthor,"","","video",0,CancellationToken.None);
        retryDeferred[1].SetState(JobState.Canceled,"已取消");
        retryDeferred[2].SetState(JobState.Canceled,"已取消");
        var prepared=await runner.PrepareRetryAsync(retryDeferred,new[]{retryDeferred[1],retryDeferred[2]},"",new string[0],CancellationToken.None,true);
        Check(prepared.Count==2 && prepared.All(j=>j.Media==null),"deferred author retry skips upfront full-batch parse");
        await runner.DownloadAsync(prepared,deepAuthor,"",new string[0],"video",0,CancellationToken.None,"original",true,true,new[]{retryDeferred[0].Media.Identity});
        Check(retryDeferred[1].Snapshot().State==JobState.Complete && File.Exists(retryDeferred[1].Snapshot().File) &&
            retryDeferred[2].Snapshot().State==JobState.Duplicate,"deferred retry resolves in slot and deduplicates against completed tasks");
        var resumedComplete=BatchJob.FromSession(retryDeferred[0].ToSessionEntry());
        var resumedPending=BatchJob.FromSession(new ResumeJobEntry{Number=2,Url=origin+"/slow-b.mp4",Title="续传作品",State="Pending",DeferredParse=true});
        Check(resumedComplete.Snapshot().State==JobState.Complete && resumedComplete.Snapshot().Progress==100 &&
            resumedPending.Snapshot().State==JobState.Canceled && resumedPending.DeferredParse,"session restore keeps completed files and queues pending items for deferred resume");
        await runner.DownloadAsync(new[]{resumedPending},deepAuthor,"",new string[0],"video",0,CancellationToken.None,"original",true,true);
        Check(resumedPending.Snapshot().State==JobState.Complete && File.Exists(resumedPending.Snapshot().File),"resumed pending item downloads cleanly");
    }
    static async Task CheckGallery(Engine engine,string origin,string folder)
    {
        var runner=new BatchRunner(engine,Path.GetFullPath("tests/gallery-http.cjs"));
        string cdn="https://fixture.douyinpic.com/"+new Uri(origin).Port+"/";
        string fixture=Path.GetFullPath("test-output/fixture");
        byte[] png=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+nmGQAAAAASUVORK5CYII=");
        File.WriteAllBytes(Path.Combine(fixture,"gallery.png"),png);
        Func<string,string[],BatchJob> make=(id,files)=>{
            var job=new BatchJob(1,"https://www.douyin.com/note/"+id);
            var assets=files.Select((f,i)=>new {index=f.EndsWith(".mp4")?Math.Max(1,i):i+1,kind=f.EndsWith(".mp4")?"live_video":"image",url=cdn+f,ext="jpg"}).ToArray();
            job.Parsed(MediaInfo.FromJson(Json.Serializer().Serialize(new {id=id,title="作品",extractor="douyin",formats=new object[0],_linkharbor_assets=assets}),job.Snapshot().Url,true));
            return job;
        };
        Func<BatchJob,CancellationToken,Task> run=(j,t)=>runner.DownloadAsync(new[]{j},folder,"","","video",0,t);
        var one=make("11",new[]{"gallery.png"});await run(one,CancellationToken.None);
        string image=one.Snapshot().File;
        Check(one.Snapshot().State==JobState.Complete && Path.GetFileName(image)=="作品 [11].png" && File.ReadAllBytes(image).SequenceEqual(png),"single original uses response MIME and matches source bytes");
        var timestamp=File.GetLastWriteTimeUtc(image);await run(one,CancellationToken.None);
        Check(one.Snapshot().State==JobState.Complete && File.GetLastWriteTimeUtc(image)==timestamp,"repeat keeps completed original");
        File.AppendAllText(image,"keep");await run(one,CancellationToken.None);
        Check(one.Snapshot().State==JobState.Failed && new FileInfo(image).Length>png.Length,"conflicting existing image is protected");
        string missing=Guid.NewGuid().ToString("N")+".png";
        var album=make("12",new[]{"gallery.png",missing,"video.mp4"});await run(album,CancellationToken.None);
        Check(album.Snapshot().CanRetry && !Directory.GetFiles(folder,"*.part",SearchOption.AllDirectories).Any(),"gallery error cleans partial files and remains retryable");
        File.WriteAllBytes(Path.Combine(fixture,missing),png);
        var targets=await runner.PrepareRetryAsync(new[]{album},new[]{album},"",new string[0],CancellationToken.None,true);
        await run(targets.Single(),CancellationToken.None);
        var view=album.Snapshot();
        Check(view.State==JobState.Complete && Directory.GetFiles(view.File).Select(Path.GetFileName).OrderBy(f=>f,StringComparer.Ordinal).SequenceEqual(new[]{"01.png","02-live.mp4","02.png"}) &&
            view.Bytes>png.Length && view.Progress==100,"gallery retry preserves photos, paired live video and byte progress");
        var jump=make("13",new[]{"gallery-redirect.png"});await run(jump,CancellationToken.None);
        Check(jump.Snapshot().State==JobState.Failed && jump.Snapshot().Message.Contains("HTTPS"),"redirect to unrelated CDN rejected");
        using(var cancel=new CancellationTokenSource()){
            var slow=make("14",new[]{"slow-a.mp4"});var active=run(slow,cancel.Token);
            for(int i=0;i<200&&!Directory.GetFiles(folder,"*.part",SearchOption.AllDirectories).Any()&&!active.IsCompleted;i++)await Task.Delay(25);
            cancel.Cancel();try{await active;}catch(OperationCanceledException){}
            Check(slow.Snapshot().State==JobState.Canceled && !Directory.GetFiles(folder,"*.part",SearchOption.AllDirectories).Any(),"cancel aborts active gallery transfer and removes .part");
        }
        Check(BatchRunner.PageAdapter(new Uri("https://t.bilibili.com/123"))=="gallery-sites.cjs" &&
            BatchRunner.PageAdapter(new Uri("https://www.bilibili.com/video/BV123"))==null &&
            !BatchRunner.GalleryFallback(new Uri("https://x.com/u/status/1"),"403 no video") &&
            !BatchRunner.GalleryFallback(new Uri("https://www.instagram.com/p/De6OBcWAeoV/"),"ERROR: This content isn't available to everyone") &&
            BatchRunner.GalleryFallback(new Uri("https://www.instagram.com/p/De6OBcWAeoV/"),"ERROR: [Instagram] De6OBcWAeoV: Video info extraction failed: curl: (35) BoringSSL SSL_connect: Connection closed abruptly") &&
            BatchRunner.GalleryFallback(new Uri("https://x.com/u/status/1"),"No video formats found"),"native video, TLS interruption and photo fallback routing");
        string scoped=Path.Combine(folder,"new-sites.txt");
        string[] domains={"weibo.cn","kuaishou.com","instagram.com","twitter.com","tiktok.com"};
        File.WriteAllLines(scoped,domains.Select(h=>"."+h+"\tTRUE\t/\tTRUE\t0\tfixture\t"+h).ToArray());
        var sources=SiteCookieFile.Load(new[]{scoped});
        Check(SiteCookieFile.SelectRows("x.com",sources).EndsWith("twitter.com") && SiteCookieFile.SelectRows("t.cn",sources).EndsWith("weibo.cn") &&
            SiteCookieFile.SelectRows("v.kuaishou.com",sources).EndsWith("kuaishou.com") && SiteCookieFile.SelectRows("vt.tiktok.com",sources).EndsWith("tiktok.com"),"multi-site jars remain scoped to their own families");
    }
    static async Task CheckRetry(BatchRunner runner,string origin,string folder,BatchJob[] jobs)
    {
        var complete=jobs[0].Snapshot();
        var cancelled=jobs[1];
        cancelled.SetState(JobState.Canceled,"test retry");
        var recovered=new BatchJob(4,origin+"/video.mp4?recovered");
        var duplicate=new BatchJob(5,complete.Url);
        recovered.SetState(JobState.Failed,"test reparse");
        duplicate.SetState(JobState.Failed,"test duplicate");
        var batch=jobs.Concat(new[]{recovered,duplicate}).ToList();
        var one=await runner.PrepareRetryAsync(batch,new[]{cancelled},"",new string[0],CancellationToken.None,true);
        Check(one.SequenceEqual(new[]{cancelled}) && recovered.Media==null,"single retry excludes other failed tasks");
        var subset=await runner.PrepareRetryAsync(batch,batch,"",new string[0],CancellationToken.None,true);
        Check(subset.SequenceEqual(new[]{cancelled,recovered}) && duplicate.Snapshot().State==JobState.Duplicate &&
            jobs[2].Snapshot().State==JobState.Failed,"retry reparses only missing media and deduplicates against completed jobs");
        await runner.DownloadAsync(subset,folder,"",new string[0],"video",0,CancellationToken.None,"original",true,true);
        var after=jobs[0].Snapshot();
        Check(subset.All(j=>j.Snapshot().State==JobState.Complete) && after.File==complete.File &&
            after.Progress==100 && after.CompletedUtc==complete.CompletedUtc,"retry subset preserves completed output and progress");

        var pending=Enumerable.Range(1,BatchRunner.ParallelLimit+1)
            .Select(i=>new BatchJob(i,origin+"/video.mp4?retry-cancel="+i)).ToList();
        foreach(var job in pending)job.SetState(JobState.Failed,"test interrupted retry");
        using(var cancel=new CancellationTokenSource())
        {
            var preparing=runner.PrepareRetryAsync(pending,pending,"",new string[0],cancel.Token,true);
            while(!preparing.IsCompleted && !pending.Any(j=>j.Snapshot().State==JobState.Ready))await Task.Delay(10);
            cancel.Cancel();
            bool stopped=false;
            try{await preparing;}catch(OperationCanceledException){stopped=true;}
            Check(stopped && pending.Any(j=>j.Media!=null) && pending.All(j=>j.Snapshot().CanRetry),
                "cancel during retry keeps parsed and queued tasks eligible for another retry");
        }
    }
    static async Task CheckFormats(Engine engine, BatchRunner runner, string origin, string folder)
    {
        var token = CancellationToken.None;
        string original = Path.GetFullPath("test-output/fixture/video.mp4");
        string av1Fixture = Path.GetFullPath("test-output/fixture/native-av1.mp4");
        string opusFixture = Path.GetFullPath("test-output/fixture/non-aac.webm");
        var av1 = await engine.RunTool("ffmpeg.exe", new List<string>{"-v","error","-y","-i",original,"-c:v","libaom-av1","-cpu-used","8","-crf","32","-b:v","0","-threads","2","-c:a","copy",av1Fixture}, token, null, false);
        Check(av1.Code==0,"native AV1 fixture created: "+av1.Error);
        var opus = await engine.RunTool("ffmpeg.exe", new List<string>{"-v","error","-y","-i",original,"-vn","-c:a","libopus",opusFixture}, token, null, false);
        Check(opus.Code==0,"non-AAC fixture created: "+opus.Error);

        var direct = new BatchJob(1, origin + "/video.mp4");
        var dash = new BatchJob(2, origin + "/manifest.mpd");
        var native = new BatchJob(3, origin + "/native-av1.mp4");
        var nonAac = new BatchJob(4, origin + "/non-aac.webm");
        await runner.ParseAsync(new[]{direct,dash,native,nonAac},"","",token);
        Check(new[]{direct,dash,native,nonAac}.All(j=>j.Media!=null),"all format fixtures parsed");

        var quickJobs = new[]{direct,dash};
        await runner.DownloadAsync(quickJobs,folder,"","","video",0,token,"mp4-copy");
        Check(quickJobs.All(j=>j.Snapshot().State==JobState.Complete),"quick MP4 accepts direct files and merges DASH tracks: "+dash.Snapshot().Message);
        Check(await MediaHash(engine, original, "v") == await MediaHash(engine, dash.Snapshot().File, "v") &&
              await MediaHash(engine, original, "a") == await MediaHash(engine, dash.Snapshot().File, "a"), "quick MP4 copies DASH H.264 and AAC packets unchanged");

        await runner.DownloadAsync(new[]{native,dash},folder,"","","video",0,token,"av1-copy");
        Check(native.Snapshot().State==JobState.Complete&&await MediaHash(engine,av1Fixture,"v")==await MediaHash(engine,native.Snapshot().File,"v"),"AV1 direct download preserves source packets");
        Check(dash.Snapshot().State==JobState.Failed&&dash.Snapshot().Message.Contains("AV1 · MP4 转码"),"missing native AV1 offers explicit conversion without starting it");
        await runner.DownloadAsync(new[]{dash},folder,"","","video",0,token,"av1");
        Check(dash.Snapshot().State==JobState.Complete&&dash.Snapshot().File.EndsWith("[AV1].mp4"),"explicit AV1 conversion produces validated MP4");

        await runner.DownloadAsync(new[]{dash,nonAac},folder,"","","m4a",0,token);
        Check(dash.Snapshot().State==JobState.Complete&&await MediaHash(engine,original,"a")==await MediaHash(engine,dash.Snapshot().File,"a"),"M4A preserves source AAC packets");
        Check(nonAac.Snapshot().State==JobState.Complete&&nonAac.Snapshot().File.EndsWith(".m4a"),"M4A converts a non-AAC source to validated AAC");
    }

    static void CheckSiteCookies(string folder)
    {
        // This test executable lives in test-output, with its own portable profile.
        string saved=AppPaths.BilibiliCookies;
        string url="https://www.bilibili.com/video/test";
        Directory.CreateDirectory(AppPaths.BrowserProfilePath);
        string first=Path.Combine(folder,"one.txt"),second=Path.Combine(folder,"two.txt");
        File.WriteAllText(first,"# Netscape HTTP Cookie File\n#HttpOnly_.youtube.com\tTRUE\t/\tTRUE\t0\tlogin\tfirst\n"+
            ".xiaohongshu.com\tTRUE\t/\tTRUE\t0\txhs\tone\nprivate.example.org\tFALSE\t/\tTRUE\t0\thost\tonly\n");
        File.WriteAllText(second,"# Netscape HTTP Cookie File\n#HttpOnly_.youtube.com\tTRUE\t/\tTRUE\t0\tlogin\tnewer\n"+
            ".bilibili.com\tTRUE\t/\tTRUE\t0\tauth\tbound\n.douyin.com\tTRUE\t/\tTRUE\t0\tdy\ttwo\n"+
            ".xiaohongshu.com\tTRUE\t/\tTRUE\t123\texpired\told\n");
        var sources=SiteCookieFile.Load(new[]{first,second,Path.Combine(folder,"moved.txt")});
        var sites=SiteCookieFile.ReadSites(second);
        Check(sites.Count==4 && sites["youtube.com"] && sites["bilibili.com"] && sites["douyin.com"] && !sites["xiaohongshu.com"],
            "manager lists domains including HttpOnly entries and distinguishes expired sites");
        var none=new List<SiteCookieFile>();
        Check(SiteCookieFile.SelectRows("youtu.be",sources)=="#HttpOnly_.youtube.com\tTRUE\t/\tTRUE\t0\tlogin\tnewer","short URL selects latest matching account and isolates cookie domains");
        Check(SiteCookieFile.SelectRows("xhslink.com",sources).EndsWith("\txhs\tone") && SiteCookieFile.SelectRows("www.iesdouyin.com",sources).EndsWith("\tdy\ttwo"),"expired, missing and nonmatching files do not shadow usable bindings");
        Check(SiteCookieFile.SelectRows("private.example.org",sources).EndsWith("\thost\tonly") &&
            SiteCookieFile.SelectRows("sub.private.example.org",sources)=="" && SiteCookieFile.SelectRows("youtube.com.example.org",sources)=="","generic domains respect host-only scope and domain boundaries");
        using(var empty=new BatchRunner.CookieCopy(url,none))Check(empty.Path=="","Bilibili works anonymously before login");
        using(var stream=new FileStream(saved,FileMode.CreateNew,FileAccess.Write))
        using(var writer=new StreamWriter(stream))writer.Write("# Netscape HTTP Cookie File\n.bilibili.com\tTRUE\t/\tTRUE\t0\tfixture\tsynthetic\n");
        try
        {
            string savedText=File.ReadAllText(saved),temporary;
            using(var longLink=new BatchRunner.CookieCopy(url,SiteCookieFile.Load(new[]{first})))
            using(var shortLink=new BatchRunner.CookieCopy("https://b23.tv/test",none))
            using(var explicitFile=new BatchRunner.CookieCopy(url,sources))
            using(var other=new BatchRunner.CookieCopy("https://bilibili.com.example.org/",sources))
            {
                temporary=longLink.Path;
                Check(File.ReadAllText(temporary)==savedText && File.ReadAllText(shortLink.Path)==savedText &&
                    temporary!=shortLink.Path && temporary!=saved,"Bilibili and b23 use separate task copies of the saved authorization");
                var args=Arguments.Parse("tools",url,"","");
                BatchRunner.SetConnection(args,url,true,temporary);
                Check(args[args.IndexOf("--cookies")+1]==temporary && !args.Contains("--cookies-from-browser"),"Bilibili authorization is passed as a Netscape jar");
                Check(other.Path=="" && File.ReadAllText(explicitFile.Path)=="# Netscape HTTP Cookie File\n.bilibili.com\tTRUE\t/\tTRUE\t0\tauth\tbound\n","matching external file wins and unrelated sites receive no Bilibili cookies");
                File.AppendAllText(temporary,"# updated by a task");
            }
            Check(!File.Exists(temporary) && File.ReadAllText(saved)==savedText,"task cleanup preserves the saved Bilibili authorization");
        }
        finally {File.Delete(saved);}
    }

    static async Task<string> MediaHash(Engine engine, string file, string stream)
    {
        var result = await engine.RunTool("ffmpeg.exe", new List<string>{"-v","error","-i",file,"-map","0:"+stream+":0","-c","copy","-f","hash","-"}, CancellationToken.None, null, true);
        if (result.Code!=0) throw new IOException(result.Error);
        return result.Output.Trim();
    }

    static async Task CheckMixedSiteDownloads(BatchRunner runner,string origin,string folder)
    {
        string peer=origin.Replace("127.0.0.1","127.0.0.2");
        var jobs=new[]{new BatchJob(1,origin+"/cookie-check.mp4"),new BatchJob(2,peer+"/cookie-check.mp4")};
        string[] files={Path.Combine(folder,"alpha.txt"),Path.Combine(folder,"beta.txt")};
        for(int i=0;i<jobs.Length;i++)
        {
            string host=new Uri(jobs[i].Snapshot().Url).Host;
            File.WriteAllText(files[i],"# Netscape HTTP Cookie File\n"+host+"\tFALSE\t/\tFALSE\t0\tfixture\t"+host+"\n");
        }
        await runner.ParseAsync(jobs,"",files,CancellationToken.None);
        Check(jobs.All(j=>j.Snapshot().State==JobState.Ready),"mixed-site batch parses both cookie-protected HTTP fixtures: "+String.Join(" | ",jobs.Select(j=>j.Snapshot().Message)));
        await runner.DownloadAsync(jobs,folder,"",files,"video",0,CancellationToken.None);
        Check(jobs.All(j=>j.Snapshot().State==JobState.Complete && File.Exists(j.Snapshot().File)),"both downloads send only the cookie for their own site");
    }
}
