'use strict';
const test=require('node:test'),assert=require('node:assert/strict');
const dy=require('../tools/douyin.cjs'),xhs=require('../tools/xiaohongshu.cjs');
const {importedCookies,cookieJar,configurePage,saveBilibiliCookies,resolve}=require('../tools/browser-media.cjs');
const fs=require('node:fs'),path=require('node:path'),os=require('node:os');
const {spawn,execFileSync}=require('node:child_process');
const vm=require('node:vm');
const authors=require('../tools/author-works.cjs');
test('author lists keep published titles and use post text when no title exists',()=>{
    const cases=[
        ['douyin',{aweme_list:[{aweme_id:'11',item_title:'剪辑 <预告片>',desc:'分享文案'}]},'剪辑 <预告片>'],
        ['xiaohongshu',{notes:[{id:'a',note_card:{display_title:' ',desc:'正文里的内容'}}]},'正文里的内容'],
        ['xiaohongshu',{notes:[{id:'a',display_title:'外层标题',note_card:{type:'video'}}]},'外层标题'],
        ['kuaishou',{visionProfilePhotoList:{feeds:[{photo:{id:'a',caption:'a'},caption:'外层作品文案'}]}},'外层作品文案'],
        ['weibo',{list:[{idstr:'1',text:'<br>',title:{},page_info:{media_info:{},page_title:'公开的视频标题'}}]},'公开的视频标题'],
        ['weibo',{list:[{idstr:'2',text:'<b>图文 &amp; 正文</b>',pics:[{}]}]},'图文 & 正文'],
        ['douyin',{aweme_list:[{aweme_id:'11',desc:' '}]},'作品 11'],
    ];
    for(const [site,data,expected] of cases)assert.equal(authors.extract(site,data,'test').items[0].title,expected,site);
    const items=new Map();
    authors.merge(items,{id:'a',url:'https://example.com/a',title:'a'},1);
    authors.merge(items,{id:'a',url:'https://example.com/a',title:'补回标题'},1);
    assert.equal(items.get('a').title,'补回标题');
});
test('profile feed captions match visible X, Instagram and TikTok posts by ID',async()=>{
    const cases=[
        ['twitter','https://x.com/author','https://x.com/author/status/123','https://x.com/i/api/graphql/hash/UserMedia',
            {entries:[{rest_id:'123',legacy:{full_text:'简略文案'},note_tweet:{note_tweet_results:{result:{text:'完整长帖'}}}},
                {rest_id:'456',legacy:{full_text:'另一条帖子'}}]},'完整长帖'],
        ['instagram','https://www.instagram.com/author/','https://www.instagram.com/p/AbC/',
            'https://www.instagram.com/graphql/query/',{edges:[{node:{shortcode:'AbC',edge_media_to_caption:{edges:[{node:{text:'摄影笔记'}}]}}},
                {node:{code:'Another',caption:{text:'另一张照片'}}}]},'摄影笔记'],
        ['tiktok','https://www.tiktok.com/@author','https://www.tiktok.com/@author/photo/123',
            'https://www.tiktok.com/api/post/item_list/',{itemList:[{id:'123',imagePost:{title:'相册标题'},desc:'分享文案'},
                {id:'124',desc:'另一个视频'}]},'相册标题'],
    ];
    for(const [site,url,work,endpoint,data,title] of cases){
        let listener;
        async function command(method,params={}){
            if(method==='Browser.getVersion')return {userAgent:'Chrome/test'};
            if(method==='Page.navigate'){
                await listener({method:'Network.responseReceived',params:{requestId:'1',response:{url:endpoint,status:200}}});
                await listener({method:'Network.loadingFinished',params:{requestId:'1'}});
            }
            if(method==='Network.getResponseBody')return {body:JSON.stringify(data)};
            if(method==='Runtime.evaluate' && params.returnByValue)return {result:{value:{url,links:[{url:work,title:'封面文字'}],payloads:[],end:true}}};
            return {};
        }
        const page=await authors.collectPage(site,url,'',30,Date.now()+5000,command,fn=>{listener=fn;},()=>true,async()=>{});
        assert.deepEqual(page.items.map(i=>i.title),[title],site);
    }
});
test('Instagram initial grid uses the matching post caption, not its generated cover description',()=>{
    const profile='https://www.instagram.com/nasa/';
    const links=['abc','silent'].map(id=>({
        href:profile+'p/'+id+'/',pathname:'/nasa/p/'+id+'/',title:'',getAttribute:()=>null,closest:()=>null,
        querySelector:sel=>sel.includes('img')?{alt:'Video by NASA on December 06, 2026.'}:null,
        childElementCount:1,textContent:'200K',
    }));
    const list={querySelectorAll:()=>links};
    const document={title:'NASA',body:{innerText:''},querySelector:sel=>sel.includes('#app')?list:null,
        querySelectorAll:()=>[{textContent:JSON.stringify({items:[
            {code:'abc',caption:{text:'Hey, twin!'}},{code:'unlisted',caption:{text:'Other account'}},
        ]})}]};
    const page=vm.runInNewContext('('+authors.snapshot+')("instagram")',{document,window:{},URL,location:new URL(profile)});
    assert.deepEqual(Array.from(page.captions,row=>Array.from(row)),[['abc','Hey, twin!']]);
    assert.equal(authors.linkItem('instagram',page.links[1]).title,'作品 silent');
});
test('bundled yt-dlp preserves Bilibili space titles across flat playlist pages',()=>{
    const bundled=path.resolve(__dirname,'../tools');
    const output=execFileSync(path.join(bundled,'yt-dlp.exe'),[
        '--ignore-config','--no-plugin-dirs','--plugin-dirs',path.join(bundled,'catalog-plugins'),
        '--plugin-dirs',path.join(__dirname,'catalog-plugins'),'--flat-playlist','--dump-single-json',
        '--skip-download','--encoding','utf-8','--','linkharbor-fixture:42/video',
    ],{encoding:'utf8',windowsHide:true,timeout:15000});
    assert.deepEqual(JSON.parse(output).entries.map(row=>[row.id,row.title||null]),[
        ['BV1cHk6zzEXA','第一条 · 星叙'],['BV19ayzzfE7r',null],['BV1akynzgEbt','第三条 · 教程'],
    ]);
});
test('Bilibili browser fallback reads the card title next to the cover link',()=>{
    const url='https://www.bilibili.com/video/BV1cHk6zzEXA';
    const title='星叙 v1.4.5 更新';
    const label={getAttribute:name=>name==='title'?title:null,textContent:'星叙…'};
    const card={querySelector:selector=>selector.includes('.bili-video-card__title')?label:null};
    const cover={href:url,closest:selector=>selector.includes('.bili-video-card')?card:null};
    const list={querySelectorAll:()=>[cover]};
    const document={title:'作者的个人空间',body:{innerText:''},querySelector:selector=>selector.includes('#app')?list:null};
    const page=vm.runInNewContext('('+authors.snapshot+')("bilibili")',{
        window:{},document,location:new URL('https://space.bilibili.com/42/video'),
    });
    assert.equal(authors.linkItem('bilibili',page.links[0]).title,title);
});
test('author feeds distinguish Douyin videos and galleries and keep ready media',()=>{
    const video={aweme_id:'23',desc:'标题',video:{duration:2000,play_addr:{url_list:['https://v.douyinvod.com/play']}}};
    const gallery={aweme_id:'24',images:[{url_list:['https://p.douyinpic.com/img']}]};
    const page=authors.extract('douyin',{aweme_list:[video,gallery],has_more:0},'test');
    assert.deepEqual(page.items.map(i=>[i.kind,i.duration,i.url]),[
        ['video',2,'https://www.douyin.com/video/23'],['gallery',0,'https://www.douyin.com/note/24']]);
    assert.equal(JSON.parse(page.items[0].preResolvedInfoJson).id,'23'); assert.equal(page.ended,true);
});
test('Xiaohongshu author listings and DOM links preserve signed note links after deduplication',()=>{
    const item=authors.extract('xiaohongshu',{data:{notes:[{note_id:'abc',display_title:'笔记',type:'normal'}]}},'ua').items[0];
    const signed=authors.linkItem('xiaohongshu',{url:'https://www.xiaohongshu.com/user/profile/u/abc?xsec_token=%2B%2F%3D'});
    const list=new Map();authors.merge(list,item,120);authors.merge(list,signed,120);
    assert.equal(list.size,1);assert.equal(list.get('abc').url,'https://www.xiaohongshu.com/explore/abc?xsec_token=%2B%2F%3D&xsec_source=pc_user');
    const feed=authors.extract('xiaohongshu',{data:{notes:[{noteId:'abc',xsecToken:'+/=',noteCard:{type:'video'}}]}});
    assert.equal(feed.items[0].url,signed.url);assert.equal(feed.items[0].kind,'video');
    assert.equal(authors.linkItem('xiaohongshu',{url:'https://me:pw@www.xiaohongshu.com/explore/a'}),null);
});
test('Kuaishou, Weibo and Bilibili profile lists emit only supported media',()=>{
    const ks=authors.extract('kuaishou',{data:{visionProfilePhotoList:{feeds:[{photo:{id:'3xy',caption:'作品',duration:4500}}],pcursor:'no_more'}}});
    assert.equal(ks.items[0].url,'https://www.kuaishou.com/short-video/3xy');assert.equal(ks.items[0].duration,4.5);assert.equal(ks.ended,true);
    const wb=authors.extract('weibo',{data:{cards:[{mblog:{mblogid:'abc',text:'<b>标题</b>',pics:[{}]}},
        {mblog:{idstr:'22',text:'无媒体'}},{mblog:{idstr:'33',page_info:{media_info:{duration:4}}}}]}});
    assert.deepEqual(wb.items.map(w=>[w.title,w.kind,w.id]),[['标题','gallery','abc'],['作品 33','video','33']]);
    const bili=authors.extract('bilibili',{data:{list:{vlist:[{bvid:'BV1abc',length:'1:23',title:'作品'}]},page:{ps:10,pn:1,count:1}}});
    assert.equal(bili.items[0].duration,83);assert.equal(bili.items[0].url,'https://www.bilibili.com/video/BV1abc');assert.equal(bili.ended,true);
    assert.match(authors.notice(12,true),/12.*授权/);assert.match(authors.notice(0,true),/未能获取/);
    assert.equal(authors.profile('douyin',new URL('https://www.douyin.com/user/self?modal_id=42')),false);
    assert.equal(authors.profile('bilibili',new URL('https://m.bilibili.com/space/12345')),true);
    assert.equal(authors.profile('instagram',new URL('https://www.instagram.com/xiaofanqie00/reels/')),true);
    assert.equal(authors.profile('instagram',new URL('https://www.instagram.com/reels/DhALUUAz6nU/')),false);
    assert.equal(authors.profile('twitter',new URL('https://x.com/author/media')),true);
    assert.equal(authors.linkItem('instagram',{url:'https://www.instagram.com/xiaofanqie00/reel/DhALUUAz6nU/'})?.url,'https://www.instagram.com/reel/DhALUUAz6nU/');
    const xFeed=authors.extract('twitter',{data:{user:{result:{timeline:{instructions:[{entries:[
        {content:{itemContent:{tweet_results:{result:{rest_id:'901',core:{user_results:{result:{core:{name:'Elon Musk',screen_name:'elonmusk'}}}},
            legacy:{full_text:'Rocket launch https://t.co/abc',extended_entities:{media:[{type:'video',video_info:{duration_millis:15200}}]}}}}}}},
        {content:{itemContent:{tweet_results:{result:{rest_id:'902',core:{user_results:{result:{core:{name:'Elon Musk',screen_name:'elonmusk'}}}},
            legacy:{full_text:'Photo post https://t.co/xyz',extended_entities:{media:[{type:'photo',media_url_https:'https://pbs.twimg.com/media/p.jpg'}]}}}}}}},
        {content:{itemContent:{tweet_results:{result:{rest_id:'903',core:{user_results:{result:{core:{name:'Other',screen_name:'other'}}}},
            legacy:{full_text:'Other user video',extended_entities:{media:[{type:'video',video_info:{duration_millis:3000}}]}}}}}}},
        {content:{itemContent:{tweet_results:{result:{rest_id:'904',core:{user_results:{result:{core:{name:'Elon Musk',screen_name:'elonmusk'}}}},
            legacy:{full_text:'RT',retweeted_status_result:{result:{}},extended_entities:{media:[{type:'video'}]}}}}}}}
    ]}]}}}}},'ua','elonmusk');
    assert.equal(xFeed.authorName,'Elon Musk');
    assert.deepEqual(xFeed.items.map(i=>[i.id,i.kind,i.duration,i.title,i.url]),[
        ['901','video',15.2,'Rocket launch','https://x.com/elonmusk/status/901'],
        ['902','gallery',0,'Photo post','https://x.com/elonmusk/status/902']
    ]);
    const {uploadDate,formatDate}=require('../tools/media-assets.cjs');
    assert.equal(uploadDate('2026-12-17T08:00:00Z'),'20261217');
    assert.equal(formatDate('Thu Dec 17 12:00:00 +0800 2026'),'2026-12-17');
    assert.equal(dy.downloadInfo({aweme_id:'77',create_time:1797480000,author:{nickname:'作者A'},video:{play_addr:{url_list:['https://v.douyinvod.com/a']}}},'77','ua').upload_date,'20261217');
    const xMerged=new Map();
    authors.merge(xMerged,xFeed.items[0],10,true);
    authors.merge(xMerged,{id:'901',url:'https://x.com/elonmusk/status/901',title:'作品 901',kind:'gallery',duration:0},10,false);
    assert.equal(xMerged.get('901').kind,'video');
});

test('mobile Bilibili space landing from short share normalizes to desktop video tab',async()=>{
    const navigated=[];
    async function command(method,params={}){
        if(method==='Browser.getVersion')return {userAgent:'Chrome/test'};
        if(method==='Page.navigate'){navigated.push(params.url);return {};}
        if(method==='Runtime.evaluate'){
            if(!params.returnByValue)return {};
            const current=navigated.at(-1);
            if(current.includes('m.bilibili.com')||current==='https://b23.tv/up')
                return {result:{value:{url:'https://m.bilibili.com/space/98765',links:[],payloads:[]}}};
            return {result:{value:{url:'https://space.bilibili.com/98765/video',author:'测试UP主',end:true,
                links:[{url:'https://www.bilibili.com/video/BV1test',title:'移动端跳转视频',duration:'02:10'}],payloads:[]}}};
        }
        return {};
    }
    const catalog=await authors.collectPage('bilibili','https://b23.tv/up','',120,Date.now()+5000,command,()=>{},()=>true,async()=>{});
    assert.deepEqual(navigated,['https://b23.tv/up','https://space.bilibili.com/98765/video']);
    assert.equal(catalog.items.length,1);
    assert.equal(catalog.items[0].title,'移动端跳转视频');
});

test('author browser collection preserves partial results at verification and distinguishes single redirects',async()=>{
    const url='https://www.xiaohongshu.com/user/profile/123';
    async function run(pages,feed){
        let callback,at=0,scrolls=0;
        async function command(method,params={}){
            if(method==='Browser.getVersion')return {userAgent:'HeadlessChrome/test'};
            if(method==='Page.navigate' && feed){
                await callback({method:'Network.responseReceived',params:{requestId:'1',response:{url:'https://www.xiaohongshu.com/api/sns/web/v1/user_posted',status:200}}});
                await callback({method:'Network.loadingFinished',params:{requestId:'1'}});
            }
            if(method==='Network.getResponseBody')return {body:JSON.stringify(feed)};
            if(method==='Runtime.evaluate'){
                if(!params.returnByValue){scrolls++;return {};}
                return {result:{value:{url,links:[],payloads:[],...pages[Math.min(at++,pages.length-1)]}}};
            }
            return {};
        }
        const catalog=await authors.collectPage('xiaohongshu','https://xhslink.com/a','',120,Date.now()+5000,
            command,fn=>{callback=fn;},()=>true,async()=>{});
        return {catalog,scrolls};
    }
    const {catalog,scrolls}=await run([{}, {blocked:true}],{data:{notes:[{note_id:'abc',title:'笔记',type:'normal'}],has_more:true}});
    assert.equal(scrolls,1);assert.equal(catalog.items.length,1);assert.match(catalog.notice,/1.*登录/);
    await assert.rejects(run([{blocked:true}]),/未能获取公开作品/);
    const single=await run([{url:'https://www.xiaohongshu.com/explore/123?a=b'}]);
    assert.deepEqual(single.catalog,{redirectType:'single',resolvedUrl:'https://www.xiaohongshu.com/explore/123?a=b'});
    const idle=await run([{}]);assert.equal(idle.scrolls,4);
});
test('Douyin reports a verification prompt after cookie import and a delayed empty profile shell',async t=>{
    const url='https://www.douyin.com/user/test-author?from_tab_name=main';
    const dir=fs.mkdtempSync(path.join(os.tmpdir(),'linkharbor-cookie-test-'));
    t.after(()=>fs.rmSync(dir,{recursive:true,force:true}));
    const file=path.join(dir,'cookies.txt');
    fs.writeFileSync(file,'# Netscape HTTP Cookie File\n.douyin.com\tTRUE\t/\tTRUE\t0\ttest\tfixture\n');
    let imported=0,polls=0;
    async function command(method,params={}){
        if(method==='Browser.getVersion')return {userAgent:'Chrome/test'};
        if(method==='Network.setCookies')imported=params.cookies.length;
        if(method==='Runtime.evaluate' && params.returnByValue)
            return {result:{value:{url,links:[],payloads:[],blocked:++polls===8}}};
        return {};
    }
    await assert.rejects(authors.collectPage('douyin',url,file,120,Date.now()+10000,command,()=>{},()=>true,async()=>{}),
        e=>e.code==='DOUYIN_VERIFICATION_REQUIRED' && /已导入 1 条抖音 Cookie/.test(e.message));
    assert.equal(imported,1);
    assert.equal(polls,8);
});
test('manual Douyin verification resumes in the same tab and waits for the requested profile',async()=>{
    const url='https://www.douyin.com/user/test-author?from_tab_name=main';
    let polls=0,navigations=0,scrolls=0;
    const gateStates=[];
    const cards=[{url:'https://www.douyin.com/video/123',title:'作品的真实标题'}];
    async function command(method,params={}){
        if(method==='Browser.getVersion')return {userAgent:'Chrome/test'};
        if(method==='Page.navigate'){assert.equal(params.url,url);navigations++;}
        if(method==='Network.setUserAgentOverride')assert.fail('interactive browser should use its own identity');
        if(method==='Runtime.evaluate'){
            if(!params.returnByValue){scrolls++;return {};}
            polls++;
            const location=new URL(polls===1?'https://www.douyin.com/passport/login':polls===2?'https://www.douyin.com/user/other':url);
            if(polls>=5)return {result:{value:{url,links:cards,payloads:[],end:true}}};
            const document={body:{innerText:polls===3?'请完成安全验证':''},querySelectorAll:()=>[],querySelector:()=>null};
            const page=vm.runInNewContext(params.expression,{location,document,window:{},URL});
            gateStates.push(Boolean(page.blocked));
            return {result:{value:page}};
        }
        return {};
    }
    const catalog=await authors.collectPage('douyin',url,'',120,Date.now()+10000,command,()=>{},()=>true,async()=>{},true);
    assert.deepEqual(catalog.items.map(i=>[i.id,i.title]),[['123','作品的真实标题']]);
    assert.equal(navigations,1);
    assert.equal(scrolls,0);
    assert.deepEqual(gateStates,[true,true,true,false]);
    assert.equal(catalog.notice,'');
});
test('Douyin reads only the works panel after the verification iframe becomes hidden',()=>{
    const location=new URL('https://www.douyin.com/user/author');
    const card={href:'https://www.douyin.com/video/123',title:'作者作品',childElementCount:1,
        closest:()=>null,querySelector:()=>null,getAttribute:()=>null};
    let width=320,shown=true;
    const iframe={getBoundingClientRect:()=>({width,height:180}),checkVisibility:()=>shown};
    const list={querySelectorAll:()=>[card]};
    const document={body:{innerText:'',querySelectorAll:()=>[card,{...card,href:'https://www.douyin.com/video/987'}]},
        querySelectorAll:()=>[iframe],querySelector:s=>s==='[data-e2e="user-post-list"]'?list:null};
    function read(){return vm.runInNewContext('('+authors.snapshot+')("douyin")',{location,document,window:{},URL});}
    assert.equal(read().blocked,true);
    shown=false;
    assert.deepEqual(Array.from(read().links,l=>l.url),[card.href]);
    width=0;shown=true;
    assert.equal(read().blocked,false);
});
test('manual Douyin verification reports an expired wait and accepts an explicitly empty profile',async()=>{
    const url='https://www.douyin.com/user/test-author';
    const command=async (method,params={})=>{
        if(method==='Browser.getVersion')return {userAgent:'Chrome/test'};
        if(method==='Runtime.evaluate' && params.returnByValue)return {result:{value:{url,payloads:[],links:[],end:true}}};
        return {};
    };
    function run(deadline){return authors.collectPage('douyin',url,'',120,deadline,command,()=>{},()=>true,async()=>{},true);}
    await assert.rejects(run(Date.now()),/等待超时/);
    assert.deepEqual((await run(Date.now()+10000)).items,[]);
});
test('fallback lists recognize X, Instagram and TikTok works and reject unrelated destinations',()=>{
    for(const [site,url,id] of [['twitter','https://x.com/user/status/42','42'],
        ['instagram','https://www.instagram.com/user/reel/abc/','abc'],['tiktok','https://www.tiktok.com/@user/photo/11','11']]){
        assert.equal(authors.linkItem(site,{url}).id,id);
    }
    assert.equal(authors.linkItem('instagram',{url:'https://evil.example/p/abc/'}),null);
});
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
    const wMix=wb.postInfo({idstr:'2',text_raw:'混排测试',mix_media_info:{items:[
        {type:'pic',data:{largest:{url:'https://p.sinaimg.cn/mix1.jpg'}}},
        {type:'video',data:{media_info:{stream_url_hd:'https://v.weibocdn.com/mix2.mp4',duration:12}}}
    ]}},'2','ua');
    assert.deepEqual(wMix._linkharbor_assets.map(a=>[a.kind,a.url]),[
        ['image','https://p.sinaimg.cn/mix1.jpg'],
        ['live_video','https://v.weibocdn.com/mix2.mp4']
    ]);
    const wMixVid=wb.postInfo({idstr:'3',text_raw:'混排纯视频',mix_media_info:{items:[
        {type:'video',data:{media_info:{playback_list:[{play_info:{url:'https://v.weibocdn.com/only.mp4',height:720}}]}}}
    ]}},'3','ua');
    assert.equal(wMixVid.formats[0].url,'https://v.weibocdn.com/only.mp4');
    const wbMixExtract=authors.extract('weibo',{data:{since_id:'cursor2',list:[
        {mblogid:'m1',text_raw:'混排图文视频',mix_media_info:{items:[{type:'pic',data:{largest:{url:'https://p.sinaimg.cn/1.jpg'}}},{type:'video',data:{media_info:{duration:9}}}]}},
        {mblogid:'m2',text_raw:'混排纯视频',mix_media_info:{items:[{type:'video',data:{media_info:{duration:15}}}]}},
        {mblogid:'m3',text_raw:'仅pic_ids',pic_ids:['p1']},
        {mblogid:'m4',text_raw:'纯文字'}
    ]}});
    assert.deepEqual(wbMixExtract.items.map(i=>[i.id,i.kind]),[['m1','gallery'],['m2','video'],['m3','gallery']]);
    assert.equal(wbMixExtract.ended,false);assert.equal(wbMixExtract.progressed,true);
    const wbEnd=authors.extract('weibo',{data:{list:[{mblogid:'t1',text_raw:'纯文字'}],bottom_tips_visible:true,bottom_tips_text:'博主设置仅展示半年内微博'}});
    assert.equal(wbEnd.ended,true);assert.equal(wbEnd.progressed,true);
    assert.match(wbEnd.siteNotice,/仅展示半年内微博/);
    const wbBlocked=vm.runInNewContext('('+authors.snapshot+')("weibo")',{
        location:{href:'https://weibo.com/u/7026088257',pathname:'/u/7026088257'},
        window:{},document:{title:'@草莓拿铁z',body:{innerText:'前方有点拥堵，请登录后使用',querySelectorAll:()=>[]},querySelector:()=>null,querySelectorAll:()=>[]}
    });
    assert.equal(wbBlocked.blocked,true);
    const biliBlocked=vm.runInNewContext('('+authors.snapshot+')("bilibili")',{
        location:{href:'https://space.bilibili.com/946974/video',pathname:'/946974/video'},
        window:{},document:{title:'影视飓风',body:{innerText:'',querySelectorAll:()=>[]},querySelector:()=>null,
            querySelectorAll:sel=>sel.includes('bili-mini-login-wrapper')?[{getBoundingClientRect:()=>({width:400,height:300})}]:[]}
    });
    assert.equal(biliBlocked.blocked,true);
    const xTextOnly=authors.extract('twitter',{data:{entries:[{entryId:'tweet-1',content:{itemContent:{}}}]}},'ua','nasa');
    assert.equal(xTextOnly.items.length,0);assert.equal(xTextOnly.progressed,true);
    assert.equal(authors.linkItem('twitter',{url:'https://x.com/nasa/status/999',title:'Launch',publishDate:'2026-05-01T12:00:00.000Z'}).publishDate,'2026-05-01');
    const wx=require('../tools/wechat.cjs');
    assert.equal(wx.articleId('https://mp.weixin.qq.com/s/AbCdEf123456'),'AbCdEf123456');
    assert.equal(wx.articleId('https://mp.weixin.qq.com/s?__biz=MzA=&mid=100&idx=2&sn=xyz99'),'xyz99');
    assert.equal(wx.cleanImageUrl('http://mmbiz.qpic.cn/mmbiz_png/abc/640?wx_fmt=png&tp=webp'),'https://mmbiz.qpic.cn/mmbiz_png/abc/640?wx_fmt=png');
    const wxVid=wx.articleInfo({title:'公众号视频',author:'测试公众号',publishDate:1700000000,images:[],videos:[{duration:30,streams:[{url:'https://mpvideo.qpic.cn/v1.mp4',height:1080,filesize:12000000}]}]},'AbCdEf123456','https://mp.weixin.qq.com/s/AbCdEf123456','ua');
    assert.equal(wxVid.formats[0].height,1080);assert.equal(wxVid.uploader,'测试公众号');assert.equal(wxVid._linkharbor_assets.length,0);
    const wxMix=wx.articleInfo({title:'公众号图文视频',author:'测试公众号',publishDate:'2026-12-18',images:['https://mmbiz.qpic.cn/mmbiz_png/a/640?wx_fmt=png'],videos:[{streams:[{url:'https://mpvideo.qpic.cn/v2.mp4',height:720}]}]},'xyz99','https://mp.weixin.qq.com/s/xyz99','ua');
    assert.deepEqual(wxMix._linkharbor_assets.map(a=>[a.kind,a.ext]),[['live_video','mp4'],['image','png']]);
    const wxLive=wx.articleInfo({title:'小绿书实况',author:'测试公众号',images:[{url:'https://mmbiz.qpic.cn/sz_mmbiz_jpg/a/0?wx_fmt=jpeg',liveUrl:'https://mpvideo.qpic.cn/live.mp4'}],audios:['https://res.wx.qq.com/voice/getvoice?mediaid=MzA1']},'live1','https://mp.weixin.qq.com/s/live1','ua');
    assert.deepEqual(wxLive._linkharbor_assets.map(a=>[a.kind,a.ext]),[['image','jpg'],['live_video','mp4']]);
    assert.equal(wxLive.formats[0].ext,'mp3');assert.equal(wxLive.formats[0].vcodec,'none');
    assert.throws(()=>wx.articleInfo({title:'视频号',images:[],videos:[],audios:[],hasFinderCard:true},'f1','https://mp.weixin.qq.com/s/f1','ua'),/微信视频号/);
    const wxAuthor=require('../tools/wechat-author.cjs');
    const a1=wxAuthor.mapAlbumArticle({title:'合集文章1',url:'http://mp.weixin.qq.com/s?__biz=MzA=&amp;mid=1&amp;idx=1&amp;sn=abc123',create_time:1700000000,msgid:'1',itemidx:'1'});
    assert.equal(a1.id,'abc123');assert.equal(a1.url,'https://mp.weixin.qq.com/s?__biz=MzA=&mid=1&idx=1&sn=abc123');assert.equal(a1.publishDate,'2023-11-15');
    const m1=wxAuthor.mapMpArticle({aid:'9_1',title:'后台视频文章',link:'https://mp.weixin.qq.com/s/vidSlug01',create_time:1700000000,item_show_type:5});
    assert.equal(m1.id,'vidSlug01');assert.equal(m1.kind,'video');assert.equal(m1.publishDate,'2023-11-15');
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
    const xVideo=galleryInfo('twitter',{rest_id:'3',legacy:{full_text:'Video tweet',extended_entities:{media:[{type:'video',video_info:{variants:[
        {content_type:'application/x-mpegURL',url:'https://video.twimg.com/pl.m3u8'},
        {content_type:'video/mp4',bitrate:832000,url:'https://video.twimg.com/ext_tw_video/3/pu/vid/640x360/low.mp4'},
        {content_type:'video/mp4',bitrate:2176000,url:'https://video.twimg.com/ext_tw_video/3/pu/vid/1280x720/hd.mp4'}
    ]}}]}}},'3','ua');
    assert.deepEqual(xVideo.formats.map(f=>[f.height,f.url]),[
        [360,'https://video.twimg.com/ext_tw_video/3/pu/vid/640x360/low.mp4'],
        [720,'https://video.twimg.com/ext_tw_video/3/pu/vid/1280x720/hd.mp4']
    ]);
    assert.deepEqual(urls('instagram',{code:'a',carousel_media:[{image_versions2:{candidates:[{width:640,url:'https://i.cdninstagram.com/s'},{width:1080,url:'https://i.cdninstagram.com/o'}]}}]},'a'),['https://i.cdninstagram.com/o']);
    const igReel=galleryInfo('instagram',{code:'reel1',video_versions:[{height:720,width:406,url:'https://v.cdninstagram.com/720.mp4'},{height:1280,width:720,url:'https://v.cdninstagram.com/1280.mp4'}]},'reel1','ua');
    assert.deepEqual(igReel.formats.map(f=>[f.height,f.url]),[[720,'https://v.cdninstagram.com/720.mp4'],[1280,'https://v.cdninstagram.com/1280.mp4']]);
    assert.equal(igReel._linkharbor_assets.length,0);
    const igMixed=galleryInfo('instagram',{code:'mix1',carousel_media:[
        {image_versions2:{candidates:[{width:1080,url:'https://i.cdninstagram.com/p1.jpg'}]}},
        {image_versions2:{candidates:[{width:1080,url:'https://i.cdninstagram.com/p2.jpg'}]},video_versions:[{height:1080,url:'https://v.cdninstagram.com/v2.mp4'}]}
    ]},'mix1','ua');
    assert.deepEqual(igMixed._linkharbor_assets.map(a=>[a.index,a.kind,a.url]),[
        [1,'image','https://i.cdninstagram.com/p1.jpg'],
        [2,'image','https://i.cdninstagram.com/p2.jpg'],
        [2,'live_video','https://v.cdninstagram.com/v2.mp4']
    ]);
    const tik=galleryInfo('tiktok',{id:'1',imagePost:{images:[{imageURL:{urlList:['https://p.tiktokcdn.com/photo']}}]},music:{playUrl:'https://p.tiktokcdn.com/music'}},'1','ua');
    assert.equal(tik.formats[0].vcodec,'none');assert.equal(tik._linkharbor_assets.length,1);
    const {cookieHeader,transfer}=require('../tools/asset-transfer.cjs');
    const rows='.weibo.cn\tTRUE\t/a\tTRUE\t0\tok\t1\n.instagram.com\tTRUE\t/\tTRUE\t0\tother\t2';
    assert.equal(cookieHeader(rows,new URL('https://m.weibo.cn/a/b')),'ok=1');
    for(const host of ['m.weibo.cn/abc','weibo.cn.example/a','v.weibocdn.com/a'])assert.equal(cookieHeader(rows,new URL('https://'+host)),'');
    assert.equal(require('../tools/browser-media.cjs').safeMedia('https://p.sinaimg.cn/a\nb',['sinaimg.cn']),null);
});
test('asset transfer retries transient TLS disconnects and cleans up failed part file',async t=>{
    const {transfer}=require('../tools/asset-transfer.cjs');
    const {Readable}=require('node:stream');
    const dir=fs.mkdtempSync(path.join(os.tmpdir(),'linkharbor-retry-test-'));
    t.after(()=>fs.rmSync(dir,{recursive:true,force:true}));
    const part=path.join(dir,'temp.part'),dest=path.join(dir,'01');
    const png=Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+nmGQAAAAASUVORK5CYII=','base64');
    let calls=0;
    await transfer({site:'instagram',url:'https://i.cdninstagram.com/pic.png',kind:'image',part,dest},async()=>{
        if(++calls<3)throw Error('Client network socket disconnected before secure TLS connection was established');
        const stream=Readable.from([png]);
        stream.statusCode=200;
        stream.headers={'content-type':'image/png','content-length':String(png.length)};
        return stream;
    },0);
    assert.equal(calls,3);
    assert.equal(fs.readFileSync(part).equals(png),true);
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
