'use strict';
const {domainMatches,safeMedia,cli}=require('./browser-media.cjs');
const {probeMedia}=require('./asset-transfer.cjs');
const {asset,networks,uploadDate}=require('./media-assets.cjs');
const sites=['xiaohongshu.com','xhslink.com'], cdns=networks.xiaohongshu;
function owns(raw){try{const u=new URL(raw);return ['http:','https:'].includes(u.protocol)&&domainMatches(u.hostname,sites)&&!u.username&&!u.password;}catch{return false;}}
function normalize(raw){if(!owns(raw))throw Error('请输入有效的小红书分享链接。');return raw;}
function id(raw){return owns(raw)?(new URL(raw).pathname.match(/\/(?:explore|discovery\/item)\/([a-z0-9]+)(?:\/|$)/i)?.[1]||''):'';}
const key=note=>String(note?.noteId||note?.note_id||note?.id||'');
function noteInfo(note,target,userAgent,elementSrc){
    if(!target || key(note)!==target)throw Error('返回的笔记与分享链接不一致。');
    const formats=[],assets=[],seen=new Set();
    function add(values,label,attrs){
        const url=values.filter(v=>typeof v==='string').map(v=>safeMedia(v.replace(/^http:/i,'https:'),cdns)).find(Boolean);
        if(!url||seen.has(url))return;
        seen.add(url);formats.push({url,ext:'mp4',format_id:label,...attrs});
    }
    const stream=note.video?.media?.stream||{};
    for(const [codec,vcodec] of Object.entries({h264:'avc1',h265:'hev1',av1:'av01'})){
        for(const [i,f] of (stream[codec]||[]).entries()){
            if(f.has_drm||f.drm)continue;
            add([f.masterUrl||f.master_url,...(f.backupUrls||f.backup_urls||[])],codec+'-'+i,
                {width:f.width,height:f.height,tbr:(f.videoBitrate||f.video_bitrate)/1000||undefined,vcodec,acodec:'mp4a.40.2'});
        }
    }
    const origin=note.video?.consumer?.originVideoKey||note.video?.originVideoKey||note.video?.consumer?.origin_video_key;
    if(typeof origin==='string' && /^[\w./-]+$/.test(origin) && !origin.split('/').includes('..')){
        const url=safeMedia('https://sns-video-bd.xhscdn.com/'+origin.replace(/^\/+/,''),cdns);
        if(url)formats.push({url,format_id:'original',ext:'mp4',preference:10,
            width:Math.max(0,...formats.map(f=>f.width||0))||undefined,height:Math.max(0,...formats.map(f=>f.height||0))||undefined});
    }
    const photos=note.imageList||note.image_list||[];
    if(!formats.length && note.type!=='video' && photos.length){
        for(const [i,img] of photos.entries()){
            const variants=img.infoList||img.info_list||[];
            const scene=name=>variants.filter(x=>(x.imageScene||x.image_scene)===name).map(x=>x.url);
            asset(assets,i+1,'image',[scene('WB_DFT'),img.urlDefault,img.url_default,img.url,scene('WB_PRV'),img.urlPre],cdns);
            if(img.livePhoto||img.live_photo){
                const stream=img.stream||img.video?.media?.stream||{};
                const urls=[...(stream.h264||[]),...(stream.h265||[])].sort((a,b)=>(b.height||0)-(a.height||0))
                    .flatMap(v=>[v.masterUrl,v.master_url,v.backupUrls,v.backup_urls]);
                asset(assets,i+1,'live_video',urls,cdns);
            }
        }
    }else if(!formats.length)add([elementSrc],'html5',{});
    if(!formats.length&&!assets.length)throw Error('此笔记未提供可用的视频或原图。');
    return {id:target,title:note.title||note.desc||('小红书笔记 '+target),uploader:note.user?.nickname,
        upload_date:uploadDate(note.time||note.lastUpdateTime||note.last_update_time)||undefined,
        extractor:'xiaohongshu',extractor_key:'Xiaohongshu',webpage_url:'https://www.xiaohongshu.com/explore/'+target,formats,
        _linkharbor_assets:assets,http_headers:{Referer:'https://www.xiaohongshu.com/','User-Agent':userAgent}};
}
function snapshot(target){
    const url=location.href;
    const id=target||location.pathname.match(/\/(?:explore|discovery\/item)\/([a-z0-9]+)/i)?.[1];
    const entry=window.__INITIAL_STATE__?.note?.noteDetailMap?.[id];
    const item=entry?.note?{...entry.note,noteId:entry.note.noteId||id}:null;
    const text=document.body?.innerText?.slice(0,1800)||'';
    const blocked=/当前笔记暂时无法浏览|该笔记已被删除|请登录后查看|登录后查看完整|安全验证/.test(text)||/\/(?:404|website-login|captcha)(?:\/|$)/.test(location.pathname)?
        '小红书笔记不可访问或需要登录。请粘贴带完整分享参数的链接，或在设置中绑定小红书 Cookie。':'';
    return {url,item,blocked,video:item?document.querySelector('video')?.currentSrc:null};
}
async function finalize(info,{proxy,ua,openRequest}){
    const original=info.formats.find(f=>f.format_id==='original');
    if(!original||!info.formats.some(f=>f!==original))return;
    if(!await probeMedia({url:original.url,proxy,ua},openRequest))
        info.formats=info.formats.filter(f=>f!==original);
}
const adapter={domain:'xiaohongshu.com',normalize,owns,id,key,snapshot,info:noteInfo,finalize,
    response:s=>owns(s)&&new URL(s).pathname==='/api/sns/web/v1/feed',
    items:j=>(j?.data?.items||[]).map(i=>({...i.note_card,noteId:i.id||i.note_card?.note_id})),
    apiError:j=>j?.success===false?'小红书未返回笔记，请检查分享参数或网页登录状态。':''};
if(require.main===module)cli(adapter);
module.exports={noteInfo,normalize,id,snapshot,finalize};
