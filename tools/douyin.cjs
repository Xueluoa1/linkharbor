'use strict';
const {domainMatches,safeMedia,cli}=require('./browser-media.cjs');
const sites=['douyin.com','iesdouyin.com'];
const {asset,networks,uploadDate}=require('./media-assets.cjs');
const cdns=networks.douyin;
function owns(raw){try{const u=new URL(raw);return ['https:','http:'].includes(u.protocol)&&domainMatches(u.hostname,sites)&&!u.username&&!u.password;}catch{return false;}}
function id(raw){
    if(!owns(raw))return '';
    const u=new URL(raw);
    const value=u.searchParams.get('modal_id')||u.pathname.match(/\/(?:share\/)?(?:video|note|slides)\/(\d+)(?:\/|$)/)?.[1]||'';
    return /^\d{1,20}$/.test(value)?value:'';
}
function normalize(raw){
    if(/^\d{1,20}$/.test(raw))return 'https://www.douyin.com/video/'+raw;
    if(!owns(raw))throw Error('请输入有效的抖音作品链接。');
    if(new URL(raw).searchParams.has('modal_id') && id(raw))return 'https://www.douyin.com/video/'+id(raw);
    return raw;
}
const key=w=>String(w?.aweme_id??w?.awemeId??'');
function downloadInfo(work,target,userAgent){
    if(!target || key(work)!==target)throw Error('返回的抖音作品与链接不一致。');
    if(work.status?.is_delete || work.status?.is_prohibited || work.status?.private_status>0)throw Error('作品已删除或访问受限。');
    const formats=[],assets=[],seen=new Set(), video=work.video||{};
    function add(addr,label,attrs={}){
        const urls=Array.isArray(addr)?addr:(addr?.url_list??addr?.urlList??(typeof addr==='string'?[addr]:[]));
        const valid=urls.map(u=>safeMedia(u,cdns)).filter(Boolean);
        const url=valid.find(u=>!new URL(u).pathname.includes('/playwm/'))||valid[0];
        if(!url||seen.has(url))return;
        seen.add(url);
        const f={format_id:label,url,ext:'mp4',width:addr.width||video.width||undefined,height:addr.height||video.height||undefined,...attrs};
        if(label!=='download' && new URL(url).pathname.includes('/playwm/')){
            const playback=new URL(url);
            playback.pathname=playback.pathname.replace('/playwm/','/play/');
            const candidate=safeMedia(playback.href,cdns);
            if(candidate&&!seen.has(candidate)){seen.add(candidate);formats.push({...f,url:candidate});}
            formats.push({...f,format_id:label+'-backup',preference:-10});
        }else formats.push(f);
    }
    if(!work.images?.length){
        for(const [index,rate] of (video.bit_rate||video.bitRateList||[]).entries()){
            if(rate.is_drm||rate.isDrm)continue;
            add(rate.play_addr||rate.playAddr,'video-'+index,{tbr:(rate.bit_rate||rate.bitRate)/1000||undefined,
                vcodec:rate.is_h265===1||rate.is_bytevc1===1||rate.isH265?'hev1':'avc1',acodec:'mp4a.40.2'});
        }
        add(video.play_addr_h264,'h264',{vcodec:'avc1'});
        add(video.play_addr_265,'h265',{vcodec:'hev1'});
        add(video.play_addr_bytevc1,'bytevc1',{vcodec:'hev1'});
        add(video.play_addr||video.playAddr,'play');
        if(!formats.length)add(video.download_addr||video.downloadAddr,'download');
    }else{
        for(const [i,img] of work.images.entries()){
            const urls=img.url_list||img.urlList||[];
            const rank=u=>{
                if(typeof u!=='string')return -1;
                if(/(?:~noop|\/original\/|image_type=original)/i.test(u))return Number.MAX_SAFE_INTEGER;
                const size=u.match(/(?:resize[:/_-]|[?&]w=)(\d+)/i);
                return size?Number(size[1]):0;
            };
            asset(assets,i+1,'image',[[...urls].sort((a,b)=>rank(b)-rank(a)),img.download_url_list],cdns);
            const live=img.video?.play_addr||img.video?.playAddr;
            asset(assets,i+1,'live_video',live?.url_list||live?.urlList,cdns);
        }
        add(work.music?.play_url||work.music?.playUrl,'music',{ext:'m4a',vcodec:'none'});
        if(!assets.length&&!formats.length)throw Error('静态图文未提供可用的原图或音轨。');
    }
    if(!formats.length&&!assets.length)throw Error('该作品未提供可用的视频或音频流。');
    formats.sort((a,b)=>(a.height||0)-(b.height||0)||(a.tbr||0)-(b.tbr||0));
    return {id:target,title:work.desc||('抖音作品 '+target),uploader:work.author?.nickname,upload_date:uploadDate(work.create_time||work.createTime)||undefined,duration:video.duration/1000||undefined,
        webpage_url:'https://www.douyin.com/'+(assets.length?'note/':'video/')+target,extractor:'douyin',extractor_key:'Douyin',formats,_linkharbor_assets:assets,
        http_headers:{Referer:'https://www.douyin.com/','User-Agent':userAgent}};
}
// Runs in the work page. Parse JSON only; streamed hydration payloads are not executable input.
function snapshot(target){
    const url=location.href;
    const id=target||location.pathname.match(/\/(?:share\/)?(?:video|note|slides)\/(\d+)/)?.[1];
    function find(root){
        const queue=[root],seen=new Set();
        for(let i=0;i<queue.length && i<12000;i++){
            let item=queue[i];
            if(typeof item==='string'){
                if(item.length>5e6||!item.includes(id))continue;
                try{item=JSON.parse(item)}catch{
                    if(item.includes('\n')){queue.push(...item.split('\n').slice(0,2000));continue;}
                    const brace=item.indexOf('{');
                    if(brace<0)continue;
                    try{item=JSON.parse(item.slice(brace))}catch{continue}
                }
            }
            if(!item||typeof item!=='object'||seen.has(item))continue;
            seen.add(item);
            if(String(item.aweme_id??item.awemeId)===id && (item.video||item.images))return item;
            for(const v of Object.values(item))if(v && (typeof v==='object'||typeof v==='string'&&v.includes(id)))queue.push(v);
        }
    }
    let render=document.getElementById('RENDER_DATA')?.textContent;
    if(render?.startsWith('%'))try{render=decodeURIComponent(render)}catch{}
    const item=id && (find(render)||find(window._ROUTER_DATA)||find(self.__pace_f));
    const text=document.body?.innerText?.slice(0,1500)||'';
    const blocked=/验证码|安全验证|请完成验证/.test(document.title)||/请完成下列验证|拖动滑块完成验证/.test(text)?
        '触发抖音网页验证，请在设置中绑定抖音 Cookie 或使用浏览器登录态后重试。':
        /作品已删除|当前作品不可见|登录后才能观看/.test(text)?'作品不可访问或需要登录。':'';
    return {url,item,blocked};
}
const adapter={domain:'douyin.com',normalize,owns,id,key,snapshot,info:downloadInfo,
    response:s=>{try{return owns(s)&&new URL(s).pathname==='/aweme/v1/web/aweme/detail/'}catch{return false}},
    items:j=>[j?.aweme_detail],apiError:j=>String(j?.status_msg||j?.filter_detail?.detail_msg||'').slice(0,180)};
if(require.main===module)cli(adapter);
module.exports={downloadInfo,id,normalize,snapshot};
