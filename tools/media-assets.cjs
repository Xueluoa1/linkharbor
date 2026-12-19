'use strict';
const {safeMedia,domainMatches}=require('./browser-media.cjs');

const networks={
    douyin:['douyin.com','iesdouyin.com','douyinvod.com','douyinpic.com','bytecdn.cn','zjcdn.com','byteimg.com','amemv.com','snssdk.com'],
    xiaohongshu:['xhscdn.com','xiaohongshu.com','xhsimg.com'],
    kuaishou:['kwimgs.com','yximgs.com','kuaishou.com','chenzhongtech.com'],
    weibo:['weibocdn.com','sinaimg.cn','weibo.com','weibo.cn'],
    wechat:['qq.com','qpic.cn','qlogo.cn','gtimg.cn','weixin.qq.com'],
    bilibili:['hdslb.com','bilivideo.com','bilivideo.cn','bilibili.com'],
    tiktok:['tiktokcdn.com','tiktokcdn-us.com','tiktokcdn-eu.com','tiktok.com','tiktokv.com','muscdn.com','byteoversea.com','ibytedtos.com'],
    twitter:['pbs.twimg.com','video.twimg.com'],
    instagram:['cdninstagram.com','fbcdn.net','instagram.com']
};
function validUrl(value,domains,upgrade=false){
    if(typeof value!=='string')return null;
    if(upgrade)value=value.replace(/^http:/i,'https:').replace(/^\/\//,'https://');
    return safeMedia(value,domains);
}
function firstUrl(values,domains,upgrade=false){
    for(const value of [values].flat(Infinity)){
        const url=validUrl(typeof value==='object'?value?.url:value,domains,upgrade);
        if(url)return url;
    }
}
function asset(list,index,kind,values,domains){
    const url=firstUrl(values,domains,true);
    if(!url || list.some(a=>a.index===index && a.kind===kind))return;
    const parsed=new URL(url);
    const fmt=parsed.pathname.match(/\.(jpe?g|webp|png|avif|heic|gif)(?:$|[!@])/i)?.[1] ||
        (parsed.searchParams.get('wx_fmt')||'').match(/^(jpe?g|webp|png|avif|heic|gif)$/i)?.[1] || 'jpg';
    const ext=kind==='live_video'?'mp4':fmt.toLowerCase().replace('jpeg','jpg');
    list.push({index,kind,url,ext});
}
function owns(raw,domains){
    try{const u=new URL(raw);return ['https:','http:'].includes(u.protocol)&&!u.username&&!u.password&&domainMatches(u.hostname,domains);}
    catch{return false;}
}
function uploadDate(value){
    if(value==null||value==='')return '';
    if(typeof value==='string'){
        const s=value.trim();
        if(/^\d{8}$/.test(s))return s;
        const iso=s.match(/^(\d{4})-(\d{2})-(\d{2})(?:$|[T\s])/);
        if(iso)return iso[1]+iso[2]+iso[3];
        if(/^\d{9,13}$/.test(s))return uploadDate(Number(s));
        const parsed=Date.parse(s);
        if(!Number.isNaN(parsed))return uploadDate(parsed);
        return '';
    }
    if(typeof value==='number' && Number.isFinite(value) && value>0){
        const ms=value<1e12?value*1000:value;
        const d=new Date(ms);
        if(Number.isNaN(d.getTime()) || d.getFullYear()<2000 || d.getFullYear()>2100)return '';
        return String(d.getFullYear())+String(d.getMonth()+1).padStart(2,'0')+String(d.getDate()).padStart(2,'0');
    }
    return '';
}
function formatDate(value){
    const d=uploadDate(value);
    return d?d.slice(0,4)+'-'+d.slice(4,6)+'-'+d.slice(6,8):'';
}
function info(site,id,title,ua,page,formats,assets,referer,extra={}){
    if(!formats.length&&!assets.length)throw Error('此作品未提供可用的播放流或图集。');
    const out={id,title:title||id,extractor:site,extractor_key:site,webpage_url:page,formats,_linkharbor_assets:assets,
        http_headers:{Referer:referer,'User-Agent':ua}};
    if(extra.uploader)out.uploader=String(extra.uploader).trim();
    const date=uploadDate(extra.upload_date);
    if(date)out.upload_date=date;
    return out;
}
// Only walk JSON data associated with the requested post. Never evaluate embedded scripts.
function findObjects(root,predicate){
    const queue=[root],seen=new Set(),matches=[];
    for(let i=0;i<queue.length&&i<25000;i++){
        const obj=queue[i];
        if(!obj||typeof obj!=='object'||seen.has(obj))continue;
        seen.add(obj);
        if(predicate(obj))matches.push(obj);
        for(const child of Object.values(obj))if(child && typeof child==='object' && queue.length<30000)queue.push(child);
    }
    return matches;
}
function pageSnapshot(target,collect,keys,roots){
    const url=location.href;
    const text=(document.body?.innerText||'').slice(0,900);
    if(/请完成安全验证|登录后才能查看|account is private/i.test(text))return {url,blocked:'作品需要登录或验证，请在网站中确认访问权限。'};
    if(!target)return {url,canonical:document.querySelector('link[rel="canonical"]')?.href};
    const values=roots(target);
    for(const script of document.querySelectorAll('script[type="application/json"],script#__NEXT_DATA__,script#SIGI_STATE')){
        if(script.textContent.length>6000000 || !script.textContent.includes(target))continue;
        try{values.push(JSON.parse(script.textContent));}catch{}
    }
    for(const root of values){
        const item=collect(root).find(item=>keys(item).includes(target));
        if(item)return {url,item};
    }
    return {url,canonical:document.querySelector?.('link[rel="canonical"]')?.href};
}
function stateAdapter({domain,sites,idOf,keys,items,roots,info,response,short}){
    const ownsUrl=url=>owns(url,sites);
    return {domain,short,owns:ownsUrl,normalize(url){if(!ownsUrl(url))throw Error('无效的网站链接。');return url;},
        id:url=>ownsUrl(url)?idOf(new URL(url))||'':'',keys,key:item=>keys(item)[0],items,info,
        response:url=>ownsUrl(url)&&response(new URL(url)),apiError:()=>'',
        expression(target){
            return '(()=>{const findObjects='+findObjects.toString()+';return ('+pageSnapshot.toString()+')('+
                JSON.stringify(target)+','+items.toString()+','+keys.toString()+','+roots.toString()+')})()';
        }};
}
module.exports={networks,validUrl,firstUrl,asset,owns,info,findObjects,stateAdapter,uploadDate,formatDate};
