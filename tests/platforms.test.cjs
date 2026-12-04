'use strict';
const test=require('node:test'),assert=require('node:assert/strict');
const dy=require('../tools/douyin.cjs'),xhs=require('../tools/xiaohongshu.cjs');
const {importedCookies,cookieJar,configurePage,saveBilibiliCookies,resolve}=require('../tools/browser-media.cjs');
const fs=require('node:fs'),path=require('node:path'),os=require('node:os');
const {spawn,execFileSync}=require('node:child_process');
const vm=require('node:vm');
test('page requests and both media adapters use the same browser UA',async ()=>{
    for(const product of ['HeadlessChrome/158.0','Chrome/158.0']){
        const calls=[];
        const ua=await configurePage(async (method,params)=>{
            calls.push({method,params});
            if(method==='Browser.getVersion')return {userAgent:'Mozilla/5.0 '+product+' Safari/537.36'};
        });
        assert.equal(ua,'Mozilla/5.0 Chrome/158.0 Safari/537.36');
        assert.deepEqual(calls.map(c=>c.method),['Browser.getVersion','Page.enable','Network.enable','Network.setUserAgentOverride']);
        assert.deepEqual(calls.at(-1).params,{userAgent:ua,acceptLanguage:'zh-CN,zh'});
        const dyInfo=dy.downloadInfo({aweme_id:'1',video:{play_addr:{url_list:['https://v.douyinvod.com/sample']}}},'1',ua);
        const xhsInfo=xhs.noteInfo({noteId:'1',video:{consumer:{originVideoKey:'sample'}}},'1',ua);
        assert.equal(dyInfo.http_headers['User-Agent'],ua);
        assert.equal(xhsInfo.http_headers['User-Agent'],ua);
    }
});
test('Bilibili export preserves cookie scope and drops expired, unrelated and partitioned entries',t=>{
    const dir=fs.mkdtempSync(path.join(os.tmpdir(),'linkharbor-cookie-test-'));
    const file=path.join(dir,'bilibili-cookies.txt');
    t.after(()=>fs.rmSync(dir,{recursive:true,force:true}));
    const session={domain:'.bilibili.com',path:'/',name:'fixture',value:'demo',expires:-1,httpOnly:true,secure:true};
    const future=Math.floor(Date.now()/1000)+3600;
    saveBilibiliCookies([session,{...session,domain:'api.bilibili.com',expires:future,path:'/video',httpOnly:false},
        {...session,expires:0},{...session,expires:future-7200},{...session,domain:'.notbilibili.com'},
        {...session,domain:'bilibili.com.example.org'},{...session,partitionKey:{}},{...session,value:'bad\nline'}],file);
    assert.equal(fs.readFileSync(file,'utf8'),'# Netscape HTTP Cookie File\n#HttpOnly_.bilibili.com\tTRUE\t/\tTRUE\t0\tfixture\tdemo\n'
        +'api.bilibili.com\tFALSE\t/video\tTRUE\t'+future+'\tfixture\tdemo\n');
    saveBilibiliCookies([{...session,domain:'.example.org'}],file);
    assert.equal(fs.existsSync(file),false);
});

// Seed only synthetic cookies in a new disposable browser. Wait for a clean browser exit
// so the export command must reopen the profile and read the persisted cookies.
function seedFixture(exe,profile) {
    return new Promise((resolve,reject)=>{
        const child=spawn(exe,['--headless=new','--no-first-run','--no-default-browser-check','--disable-extensions',
            '--disable-background-networking','--disable-background-mode','--remote-debugging-pipe','--user-data-dir='+profile,'about:blank'],
            {windowsHide:true,stdio:['ignore','ignore','ignore','pipe','pipe']});
        let buffer='',seeded=false;
        const timer=setTimeout(()=>{child.kill();reject(Error('Fixture browser timed out'));},20000);
        function send(id,method,params={}){child.stdio[3].write(JSON.stringify({id,method,params})+'\0');}
        child.once('error',reject);
        child.stdio[3].on('error',reject);
        child.stdio[4].setEncoding('utf8').on('data',chunk=>{
            buffer+=chunk;
            let end;
            while((end=buffer.indexOf('\0'))>=0){
                const reply=JSON.parse(buffer.slice(0,end));buffer=buffer.slice(end+1);
                if(reply.id!==1)continue;
                seeded=!reply.error;
                send(2,'Browser.close');
            }
        });
        child.once('close',code=>{
            clearTimeout(timer);
            if(seeded && code===0)resolve();else reject(Error('Fixture browser failed to save test cookies'));
        });
        const entry={name:'fixture',value:'synthetic',path:'/',secure:true,httpOnly:true,expires:Math.floor(Date.now()/1000)+3600};
        send(1,'Storage.setCookies',{cookies:[{...entry,domain:'.bilibili.com'},{...entry,domain:'.example.org'}]});
    });
}
let hasBrowser=false;
for(const [name,relative] of [['chrome','Google/Chrome/Application/chrome.exe'],['edge','Microsoft/Edge/Application/msedge.exe']]){
    const exe=[process.env.ProgramFiles,process.env['ProgramFiles(x86)'],process.env.LOCALAPPDATA]
        .filter(Boolean).map(root=>path.join(root,relative)).find(file=>fs.existsSync(file));
    hasBrowser ||= Boolean(exe);
    test(name+' reopens its Bilibili profile and exports only fixture site cookies',{skip:exe?false:'browser not installed'},async t=>{
        const app=fs.mkdtempSync(path.join(os.tmpdir(),'linkharbor-browser-test-'));
        t.after(()=>fs.promises.rm(app,{recursive:true,force:true,maxRetries:12,retryDelay:250}));
        const root=path.join(app,'data','browser-profile'),profile=path.join(root,'bilibili',name);
        const file=path.join(root,'bilibili-cookies.txt'),script=path.join(app,'tools','browser-media.cjs');
        fs.mkdirSync(path.dirname(script),{recursive:true});fs.copyFileSync(require.resolve('../tools/browser-media.cjs'),script);
        fs.mkdirSync(profile,{recursive:true});
        const run=(dir,domain)=>execFileSync(process.execPath,[script,'--export-cookies',exe,dir,domain,file],
            {windowsHide:true,stdio:'pipe',timeout:30000});
        fs.writeFileSync(file,'obsolete fixture');
        run(profile,'.bilibili.com');
        assert.equal(fs.existsSync(file),false);
        await seedFixture(exe,profile);
        assert.equal(run(profile,'.bilibili.com').length,0);
        const rows=fs.readFileSync(file,'utf8').trimEnd().split('\n');
        assert.deepEqual(rows.slice(0,1),['# Netscape HTTP Cookie File']);
        assert.equal(rows.length,2);
        assert.match(rows[1],/^#HttpOnly_\.bilibili\.com\tTRUE\t\/\tTRUE\t\d+\tfixture\tsynthetic$/);
        assert.throws(()=>run(profile,'example.org'),/仅支持/);
        assert.throws(()=>run(root,'.bilibili.com'),/仅支持/);
    });
}
test('first page navigation sends the language and UA used for the media download',{skip:!hasBrowser},async t=>{
    const root=fs.mkdtempSync(path.join(os.tmpdir(),'linkharbor-header-test-'));
    t.after(()=>fs.promises.rm(root,{recursive:true,force:true,maxRetries:12,retryDelay:250}));
    let headers;
    const server=require('node:http').createServer((req,res)=>{
        if(req.url==='/sample')headers=req.headers;
        res.writeHead(200,{'Content-Type':'text/html'});res.end('<title>fixture</title>');
    });
    await new Promise((done,fail)=>server.once('error',fail).listen(0,'127.0.0.1',done));
    t.after(()=>new Promise(done=>{server.close(done);server.closeAllConnections();}));
    const url='http://127.0.0.1:'+server.address().port+'/sample';
    const site={normalize:s=>s,id:()=> 'sample',owns:s=>s===url,key:item=>item.id,response:()=>false,
        snapshot:()=>({url:location.href,item:{id:'sample'}}),
        info:(item,id,ua)=>({formats:[{url}],http_headers:{'User-Agent':ua}})};
    const info=await resolve(site,url,root);
    assert.match(headers['user-agent'],/Chrome\//);
    assert.doesNotMatch(headers['user-agent'],/HeadlessChrome/);
    assert.equal(headers['accept-language'],'zh-CN,zh;q=0.9');
    assert.equal(info.http_headers['User-Agent'],headers['user-agent']);
});
test('page hydration selects the requested work, detects verification and preserves the note token',()=>{
    const target='7710888906350251264',item={aweme_id:target,video:{width:720}};
    const context={location:new URL('https://www.douyin.com/video/'+target),self:{},window:{},
        document:{title:'',body:{innerText:''},getElementById:()=>null}};
    function inspect(){return vm.runInNewContext('('+dy.snapshot.toString()+')('+JSON.stringify(target)+')',context);}
    context.window._ROUTER_DATA={related:{aweme_id:'other',video:{}},detail:item};
    assert.equal(inspect().item.aweme_id,target);
    delete context.window._ROUTER_DATA;
    context.self.__pace_f=[[1,'12:'+JSON.stringify({detail:item})+'\n13:ignored']];
    assert.equal(inspect().item.aweme_id,target);
    context.self.__pace_f=[];context.document.title='安全验证';assert.match(inspect().blocked,/验证/);
    const url='https://www.xiaohongshu.com/explore/abc?xsec_token=x%2Bz';
    const snapshot=vm.runInNewContext('('+xhs.snapshot.toString()+')("abc")',{location:new URL(url),
        window:{__INITIAL_STATE__:{note:{noteDetailMap:{abc:{note:{title:'sample'}}}}}},document:{body:{innerText:''},querySelector:()=>null}});
    assert.equal(snapshot.item.noteId,'abc');assert.equal(snapshot.url,url);
});
test('Douyin selects clean playback, keeps an explicit backup, and pairs gallery photos with motion and music',()=>{
    const addr=(...url_list)=>({url_list});
    const root='https://v.douyinvod.com/';
    const detail=video=>dy.downloadInfo({aweme_id:'5',video},'5','ua');
    assert.deepEqual(detail({play_addr:addr(root+'playwm/1',root+'clean'),download_addr:addr(root+'download')}).formats.map(f=>f.url),[root+'clean']);
    assert.equal(detail({download_addr:addr(root+'download')}).formats[0].url,root+'download');
    assert.deepEqual(detail({play_addr:addr(root+'playwm/1')}).formats.map(f=>f.url),[root+'play/1',root+'playwm/1']);
    assert.equal(dy.id('https://www.iesdouyin.com/share/slides/5/'),'5');
    const d=dy.downloadInfo({aweme_id:'5',images:[{url_list:['https://p.douyinpic.com/2.jpg'],video:{play_addr:addr(root+'motion')}}],
        music:{play_url:addr(root+'song')}},'5','ua');
    assert.deepEqual(d._linkharbor_assets.map(a=>[a.index,a.kind]),[[1,'image'],[1,'live_video']]);
    assert.equal(d.formats[0].vcodec,'none');
});
const originUrl='https://sns-video-bd.xhscdn.com/orig';
const regionalUrl='https://sns-video-hw.xhscdn.com/region/video.mp4';
function probeFixture(responses){
    const calls=[],closed=[];
    return {calls,closed,openRequest:async(url,headers)=>{
        const index=calls.push({url:url.href,headers:{...headers}})-1;
        const [statusCode,fields]=responses[index];
        return {statusCode,headers:fields,destroy(){closed.push(index);}};
    }};
}
function videoNote(){
    return xhs.noteInfo({noteId:'abc',video:{originVideoKey:'orig',media:{stream:{
        h264:[{masterUrl:'https://x.xhscdn.com/play',width:1920,height:1080}]}}}},'abc','browser-UA');
}
test('Xiaohongshu keeps the original after CDN 302 and wildcard-CORS 206, discarding response bodies',async()=>{
    const info=videoNote(),original=info.formats[1];
    const fixture=probeFixture([[302,{location:regionalUrl}],[206,{'content-type':'video/mp4','access-control-allow-origin':'*'}]]);
    await xhs.finalize(info,{ua:'browser-UA',openRequest:fixture.openRequest});
    assert.equal(info.formats[1],original);assert.equal(original.preference,10);assert.equal(original.height,1080);
    assert.deepEqual(fixture.calls.map(c=>c.url),[originUrl,regionalUrl]);
    for(const call of fixture.calls)assert.deepEqual(call.headers,{Range:'bytes=0-1',Referer:'https://www.xiaohongshu.com/','User-Agent':'browser-UA'});
    assert.deepEqual(fixture.closed,[0,1]);
});
test('Xiaohongshu preserves the playback stream on unsafe redirects, denial, documents or network failure',async()=>{
    const cases=[
        ...['https://evil.example/video.mp4','http://sns-video-hw.xhscdn.com/v','https://user@a.xhscdn.com/v',
            '//xhscdn.com.example/v','/a\nb','https://[invalid',''].map(location=>[[302,{location}]]),
        [[403,{'content-type':'video/mp4'}]],[[302,{location:regionalUrl}],[404,{}]],
        ...['Text/HTML; charset=utf-8','application/json','application/xml','text/plain'].map(type=>[[200,{'content-type':type}]])
    ];
    for(const responses of cases){
        const info=videoNote(),fallback=info.formats[0],fixture=probeFixture(responses);
        await xhs.finalize(info,{ua:'browser-UA',openRequest:fixture.openRequest});
        assert.deepEqual(info.formats,[fallback]);
        assert.equal(fixture.calls.length,responses.length);
        assert.equal(fixture.closed.length,responses.length);
    }
    const info=videoNote();
    await xhs.finalize(info,{ua:'browser-UA',openRequest:async()=>{throw Error('connection reset');}});
    assert.deepEqual(info.formats.map(f=>f.format_id),['h264-0']);
});
test('media probe accepts five validated redirects including relative URLs and rejects a sixth',async()=>{
    const {probeMedia}=require('../tools/asset-transfer.cjs');
    const chain=[301,302,303,307,308].map((code,i)=>[code,{location:i===0?regionalUrl:'next'+i}]);
    for(const [status,ok] of [[200,true],[302,false]]){
        const fixture=probeFixture([...chain,[status,{'content-type':'video/mp4',location:'/sixth'}]]);
        assert.equal(await probeMedia({url:originUrl,ua:'ua'},fixture.openRequest),ok);
        assert.equal(fixture.calls.length,6);assert.deepEqual(fixture.closed,[0,1,2,3,4,5]);
        assert.equal(fixture.calls[5].url,'https://sns-video-hw.xhscdn.com/region/next4');
    }
    const denied=probeFixture([]);
    assert.equal(await probeMedia({url:'https://evil.example/',ua:'ua'},denied.openRequest),false);
    assert.equal(denied.calls.length,0);
});
test('media probe cancels a stalled SOCKS handshake within its overall deadline',async t=>{
    const {probeMedia}=require('../tools/asset-transfer.cjs');
    const net=require('node:net'),sockets=new Set();
    let connections=0;
    const server=net.createServer(socket=>{
        connections++;sockets.add(socket);socket.on('close',()=>sockets.delete(socket));socket.resume();
    });
    await new Promise((resolve,reject)=>server.once('error',reject).listen(0,'127.0.0.1',resolve));
    t.after(()=>new Promise(done=>{server.close(done);for(const s of sockets)s.destroy();}));
    const start=Date.now();
    assert.equal(await probeMedia({url:originUrl,proxy:'socks5h://127.0.0.1:'+server.address().port,ua:'ua'}),false);
    assert.equal(connections,1);assert.ok(Date.now()-start<5000);
});
test('Xiaohongshu photo notes keep original images and paired motion',()=>{
    const data=xhs.noteInfo({noteId:'abc',imageList:[{infoList:[{imageScene:'WB_PRV',url:'http://x.xhscdn.com/s'},{imageScene:'WB_DFT',url:'http://x.xhscdn.com/o'}],
        livePhoto:true,stream:{h265:[{masterUrl:'https://x.xhscdn.com/live'}]}},{urlDefault:'https://x.xhscdn.com/2'}]},'abc','ua');
    assert.deepEqual(data._linkharbor_assets.map(a=>[a.index,a.url.split('/').pop()]),[[1,'o'],[1,'live'],[2,'2']]);
});
test('Kuaishou and Weibo recognize short entries and final mobile, status and video IDs',()=>{
    const ks=require('../tools/kuaishou.cjs').adapter,wb=require('../tools/weibo.cjs').adapter;
    assert.equal(ks.short('https://v.kuaishou.com/abc'),true);
    assert.equal(ks.short('https://www.kuaishou.com/f/token'),true);
    assert.equal(ks.id('https://www.kuaishou.com/f/token'),'token');
    for(const url of ['https://www.kuaishou.com/short-video/3xabc','https://www.kuaishou.com/photo/3xabc',
        'https://v.chenzhongtech.com/fw/photo/3xabc','https://www.kuaishou.com/share?photoId=3xabc']){
        assert.equal(ks.short(url),false);assert.equal(ks.id(url),'3xabc');
    }
    assert.equal(wb.short('https://t.cn/abc'),true);
    assert.equal(wb.short('https://m.weibo.cn/detail/123'),false);
    assert.equal(wb.id('https://m.weibo.cn/detail/123'),'123');
    assert.equal(wb.id('https://video.weibo.com/show?fid=1034:456'),'1034:456');
});
test('browser follows the short share past a committed intermediate page to the final work',{skip:!hasBrowser},async t=>{
    const ks=require('../tools/kuaishou.cjs').adapter,wb=require('../tools/weibo.cjs').adapter;
    const root=fs.mkdtempSync(path.join(os.tmpdir(),'linkharbor-short-test-'));
    t.after(()=>fs.promises.rm(root,{recursive:true,force:true,maxRetries:8,retryDelay:150}));
    const server=require('node:http').createServer((req,res)=>{
        const [,site,step]=req.url.split('/');
        if(step==='entry'){res.writeHead(302,{Location:'/'+site+'/middle'});res.end();return;}
        res.setHeader('Content-Type','text/html');
        if(step==='middle')res.end('<script>setTimeout(()=>location.replace("final"),200)</script>');
        else res.end('<body data-id="final123">work</body>');
    });
    await new Promise((done,fail)=>server.once('error',fail).listen(0,'127.0.0.1',done));
    t.after(()=>new Promise(done=>{server.close(done);server.closeAllConnections();}));
    const base='http://127.0.0.1:'+server.address().port+'/';
    for(const [name,adapter,urls] of [
        ['ks',ks,['https://v.kuaishou.com/abc','https://www.kuaishou.com/f/token','https://v.chenzhongtech.com/fw/photo/final123']],
        ['wb',wb,['https://t.cn/abc','https://m.weibo.cn/status/111','https://weibo.com/123/final123']]
    ]){
        const entry=base+name+'/entry';
        const pages=new Map(['entry','middle','final'].map((step,i)=>[base+name+'/'+step,urls[i]]));
        const fixture={
            normalize:s=>s,owns:s=>pages.has(s),id:s=>pages.has(s)?adapter.id(pages.get(s)):'',
            short:s=>pages.has(s)&&adapter.short(pages.get(s)),response:()=>false,key:item=>item.id,
            snapshot:()=>({url:location.href,item:document.body?.dataset.id?{id:document.body.dataset.id}:null}),
            info:(_item,id)=>({id,formats:[{url:entry}]})
        };
        assert.equal((await resolve(fixture,entry,root)).id,'final123');
    }
});
test('Kuaishou and Weibo map representations and original photos',()=>{
    const ks=require('../tools/kuaishou.cjs'),wb=require('../tools/weibo.cjs');
    const k=ks.photoInfo({id:'a',adaptationSet:[{representation:[{url:'https://v.kwimgs.com/720',height:720,avgBitrate:800000}]}],
        photoH265Url:'https://v.yximgs.com/1080',imageList:[{url:'https://p.kwimgs.com/1'}]},'a','ua');
    assert.deepEqual(k.formats.map(f=>f.vcodec),['avc1','hev1']);assert.equal(k.formats[0].tbr,800);
    assert.equal(k._linkharbor_assets.length,1);
    const w=wb.postInfo({idstr:'1',page_info:{media_info:{playback_list:[{play_info:{url:'https://v.weibocdn.com/video',height:1080}}]}},
        pic_infos:{a:{largest:{url:'https://p.sinaimg.cn/original'},large:{url:'https://p.sinaimg.cn/thumb'},video:'https://v.weibocdn.com/live'}}},'1','ua');
    assert.equal(w.formats[0].height,1080);assert.deepEqual(w._linkharbor_assets.map(a=>a.url.split('/').pop()),['original','live']);
    assert.equal(w.http_headers.Referer,'https://weibo.com/');
    const state=vm.runInNewContext(ks.adapter.expression('a'),{location:{href:'https://www.kuaishou.com/short-video/a'},window:{INIT_STATE:{photo:{id:'a',photoUrl:'test'}}},document:{body:{},querySelectorAll:()=>[]}});
    assert.equal(state.item.id,'a');
});
test('Overseas photo posts, Bilibili originals and per-site cookie scope',()=>{
    const {galleryInfo}=require('../tools/gallery-sites.cjs');
    const urls=(site,obj,id)=>galleryInfo(site,obj,id,'ua')._linkharbor_assets.map(a=>a.url);
    assert.deepEqual(urls('bilibili',{id:'5',modules:{module_dynamic:{major:{draw:{items:[{src:'https://i0.hdslb.com/a.jpg@128w.webp'}]}}}}},'5'),['https://i0.hdslb.com/a.jpg']);
    const opus={id:'6',modules:[{module_author:{face:{url:'https://i0.hdslb.com/avatar.jpg',width:120}}},
        {module_content:{paragraphs:[{pic:{pics:[{url:'https://i0.hdslb.com/body.jpg@720w.webp',live_url:'https://v.bilivideo.com/motion.mp4'}]}}]}}]};
    assert.deepEqual(urls('bilibili',opus,'6'),['https://i0.hdslb.com/body.jpg','https://v.bilivideo.com/motion.mp4']);
    assert.deepEqual(urls('twitter',{rest_id:'2',legacy:{extended_entities:{media:[{type:'photo',media_url_https:'https://pbs.twimg.com/media/a.jpg'}]}}},'2'),['https://pbs.twimg.com/media/a.jpg?name=orig']);
    assert.deepEqual(urls('instagram',{code:'a',carousel_media:[{image_versions2:{candidates:[{width:640,url:'https://i.cdninstagram.com/s'},{width:1080,url:'https://i.cdninstagram.com/o'}]}}]},'a'),['https://i.cdninstagram.com/o']);
    const tik=galleryInfo('tiktok',{id:'1',imagePost:{images:[{imageURL:{urlList:['https://p.tiktokcdn.com/photo']}}]},music:{playUrl:'https://p.tiktokcdn.com/music'}},'1','ua');
    assert.equal(tik.formats[0].vcodec,'none');assert.equal(tik._linkharbor_assets.length,1);
    const {cookieHeader}=require('../tools/asset-transfer.cjs');
    const rows='.weibo.cn\tTRUE\t/a\tTRUE\t0\tok\t1\n.instagram.com\tTRUE\t/\tTRUE\t0\tother\t2';
    assert.equal(cookieHeader(rows,new URL('https://m.weibo.cn/a/b')),'ok=1');
    for(const host of ['m.weibo.cn/abc','weibo.cn.example/a','v.weibocdn.com/a'])assert.equal(cookieHeader(rows,new URL('https://'+host)),'');
    assert.equal(require('../tools/browser-media.cjs').safeMedia('https://p.sinaimg.cn/a\nb',['sinaimg.cn']),null);
});
test('Douyin deduplicates authorized playback qualities and maps codecs',()=>{
    const addr=h=>({height:h,width:1280,url_list:['https://v.douyinvod.com/'+h]});
    const video={bit_rate:[{bit_rate:900000,is_h265:1,play_addr:addr(1080)},{bit_rate:450000,play_addr:addr(720)}],play_addr:addr(720)};
    const info=dy.downloadInfo({aweme_id:'123',video_control:{allow_download:false},video},'123','testUA');
    assert.deepEqual(info.formats.map(f=>[f.height,f.vcodec,f.tbr]),[[720,'avc1',450],[1080,'hev1',900]]);
    assert.deepEqual(info.http_headers,{Referer:'https://www.douyin.com/','User-Agent':'testUA'});
    assert.throws(()=>dy.downloadInfo({aweme_id:'123',images:[{}]},'123','ua'),/静态图文/);
    assert.equal(dy.downloadInfo({aweme_id:'123',images:[{}],music:{play_url:addr(1)}},'123','ua').formats[0].vcodec,'none');
});
test('Netscape import and download cookies respect domain scope',()=>{
    const raw='#HttpOnly_.douyin.com\tTRUE\t/video\tTRUE\t0\tfixture\tvalue\n.evil.test\tTRUE\t/\tFALSE\t0\tnoise\t1';
    const list=importedCookies(raw,'douyin.com');
    assert.equal(list.length,1);assert.ok(list[0].httpOnly);
    assert.equal(cookieJar(list,['https://cdn.douyinvod.com/720']),'');
    assert.equal(cookieJar(list,['https://www.douyin.com/video/1']),raw.split('\n')[0]);
});
test('Xiaohongshu keeps query and identifies stream alternatives',()=>{
    const url='https://www.xiaohongshu.com/explore/abc?xsec_token=x%2Fz&xsec_source=share';
    assert.equal(xhs.normalize(url),url);assert.equal(xhs.id(url),'abc');
    const note={noteId:'abc',video:{media:{stream:{h264:[{masterUrl:'https://x.xhscdn.com/1',width:640}],
        h265:[{backupUrls:['https://x.xhscdn.com/2']}],av1:[{masterUrl:'https://x.xhscdn.com/3'}]}}}};
    assert.deepEqual(xhs.noteInfo(note,'abc','UA').formats.map(f=>f.vcodec),['avc1','hev1','av01']);
    assert.throws(()=>xhs.noteInfo(note,'def','UA'),/不一致/);
    assert.throws(()=>xhs.noteInfo({noteId:'abc'},'abc','UA','https://other.example/1'),/未提供/);
    assert.equal(xhs.noteInfo({noteId:'abc',video:{consumer:{originVideoKey:'a/b'}}},'abc','UA').formats[0].url,'https://sns-video-bd.xhscdn.com/a/b');
});
