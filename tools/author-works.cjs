'use strict';
const fs = require('node:fs');
const {setTimeout: delay} = require('node:timers/promises');
const {withProfile, withBrowser, configurePage, importedCookies, cookieJar, domainMatches} = require('./browser-media.cjs');
const {downloadInfo} = require('./douyin.cjs');
const {findObjects, formatDate} = require('./media-assets.cjs');

const sites = {
    twitter: {domains:['x.com','twitter.com'],profile:/^\/[a-zA-Z0-9_]{1,15}(?:\/(?:media|with_replies|highlights))?\/?$/i,work:/^\/[\w]+\/status\/(\d+)/,api:/\/graphql\/[^/]+\/(?:UserTweets|UserMedia|UserTweetsAndReplies|UserOriginalsTimeline|UserVideoTimeline|UserHighlightsTweets)\/?$/i},
    instagram: {domains:['instagram.com'],profile:/^\/[\w.]+(?:\/(?:reels|tagged|channel))?\/?$/i,work:/^\/(?:[\w.]+\/)?(?:p|reels?)\/([\w-]+)/i,captionApi:/\/(?:(?:api\/)?graphql(?:\/query)?|api\/v1\/(?:feed\/user\/[^/]+|clips\/user))\/?$/i},
    tiktok: {domains:['tiktok.com'],profile:/^\/@[\w.-]+\/?$/i,work:/^\/@[^/]+\/(?:video|photo)\/(\d+)/,captionApi:/\/api\/post\/item_list\/?$/},
    douyin: {domains:['douyin.com','iesdouyin.com'], profile:/^\/(?:share\/)?user\/[^/]+\/?$/, work:/\/(?:video|note|slides)\/(\d+)/, api:/\/aweme\/v1\/web\/aweme\/post\/?$/},
    xiaohongshu: {domains:['xiaohongshu.com','xhslink.com'], profile:/^\/user\/profile\/[^/]+\/?$/, work:/\/(?:explore|discovery\/item|user\/profile\/[^/]+)\/([\w-]+)/, api:/\/api\/sns\/web\/v1\/user_posted\/?$/},
    kuaishou: {domains:['kuaishou.com','chenzhongtech.com'],profile:/^\/profile\/[^/]+\/?$/,work:/\/(?:short-video|(?:fw\/)?photo)\/([\w-]+)/,api:/\/graphql\/?$/},
    weibo: {domains:['weibo.com','weibo.cn','t.cn'],profile:/^\/(?:(?:u|profile)\/\d+|n\/[^/]+|[\w%.-]+)\/?$/,work:/^\/(?:detail|status|\d+|tv\/show)\/([\w:-]+)/,api:/\/(?:ajax\/(?:statuses\/mymblog|profile\/info)|api\/container\/getIndex)\/?$/},
    bilibili: {domains:['bilibili.com','b23.tv'],profile:/^\/\d+(?:\/(?:upload\/video|video|lists)(?:\/[\w-]+)?)?\/?$/,work:/\/video\/(BV[\da-zA-Z]+|av\d+)/i,api:/\/x\/(?:space\/wbi\/arc\/search|polymer\/web-space\/home\/seasons_series)\/?$/}
};
function cleanUrl(raw) {
    if(typeof raw!=='string'||/[\x00-\x20\x7f\\]/.test(raw)||!/^https?:\/\//i.test(raw)||/^https?:\/\/[^/?#]*@/i.test(raw))return null;
    try {const u=new URL(raw);return !u.username&&!u.password?u:null;}catch{return null;}
}
function which(url) {
    const u=cleanUrl(url);
    return u && Object.keys(sites).find(site=>domainMatches(u.hostname,sites[site].domains));
}
function profile(site,u) {
    if(['modal_id','bvid','photoId'].some(key=>u.searchParams.has(key)))return false;
    if(site==='twitter' && /^\/(?:i|home|explore|search|settings|login|logout|signup|account|messages|notifications|compose|intent|share|tos|privacy|about|help|jobs|download|hashtag|lists|bookmarks|communities|premium|grok)(?:\/|$)/i.test(u.pathname))return false;
    if(site==='instagram' && /^\/(?:p|reel|reels|stories|explore|accounts|direct|about|developer|developers|directory|legal|privacy|api|web|challenge|emails|terms|press|static)(?:\/|$)/i.test(u.pathname))return false;
    if(site==='bilibili')return (u.hostname==='space.bilibili.com' && sites[site].profile.test(u.pathname)) ||
        ((u.hostname==='m.bilibili.com' || u.hostname==='www.bilibili.com') && /^\/space\/\d+\/?$/i.test(u.pathname)) ||
        (u.hostname==='www.bilibili.com' && /^\/medialist\//i.test(u.pathname));
    if(['t.cn','v.douyin.com','v.kuaishou.com','xhslink.com'].includes(u.hostname))return false;
    if(site==='weibo' && /^\/(?:login|newlogin|home|hot|search|tv|ajax|settings|signup|detail|status|discover|message|messages|about)\/?$/i.test(u.pathname))return false;
    return sites[site].profile.test(u.pathname);
}
function seconds(value) {
    if(typeof value==='string' && /^\d+(?::\d{1,2}){1,2}$/.test(value))
        return value.split(':').reduce((n,v)=>n*60+Number(v),0);
    return Number(value)>0 && Number.isFinite(Number(value))?Number(value):0;
}
function caption(value) {
    if(typeof value!=='string')return '';
    return value.replace(/&nbsp;/g,' ').replace(/&amp;/g,'&')
        .replace(/&#39;/g,"'").replace(/&quot;/g,'"').replace(/\s+/g,' ').trim().slice(0,500);
}
function workTitle(id,...candidates) {
    for(const value of candidates){
        const title=caption(value);
        if(title && title!==String(id) && title!=='作品 '+id)return title;
    }
    return '';
}
function weiboText(html) {
    return typeof html==='string'?html.replace(/<[^>]*>/g,' '):'';
}
// Captions from the page's own feed may arrive before or after its visible cards.
// Only use this map to label a work already listed on the profile.
function feedMeta(site,data) {
    const meta=new Map();
    const put=(id,title,publishDate='',duration=0,authorName='')=>{
        if(!id || (!title && !publishDate && !duration && !authorName))return;
        const key=String(id),prev=meta.get(key)||{};
        meta.set(key,{
            title:prev.title||title||'',
            publishDate:prev.publishDate||publishDate||'',
            duration:prev.duration||duration||0,
            authorName:prev.authorName||authorName||''
        });
    };
    let records;
    if(site==='instagram'){
        records=findObjects(data,r=>(r.shortcode||r.code) && (r.caption||r.edge_media_to_caption||r.title||r.taken_at||r.taken_at_timestamp));
        for(const r of records){
            const id=r.shortcode||r.code;
            const title=workTitle(id,r.title,r.caption?.text,r.edge_media_to_caption?.edges?.[0]?.node?.text);
            const date=formatDate(r.taken_at||r.taken_at_timestamp||r.caption?.created_at);
            const fullName=caption(r.user?.full_name||r.owner?.full_name||'');
            put(id,title,date,seconds(r.video_duration),fullName);
        }
    }else if(site==='twitter'){
        records=findObjects(data,r=>r.rest_id && (r.note_tweet||r.legacy?.full_text));
        for(const r of records){
            const title=workTitle(r.rest_id,r.note_tweet?.note_tweet_results?.result?.text,r.legacy?.full_text);
            put(r.rest_id,title && !/^https?:\/\/t\.co\/\w+$/.test(title)?title:'',formatDate(r.legacy?.created_at));
        }
    }else if(site==='tiktok'){
        for(const r of data?.itemList||[]){
            if(!r?.id)continue;
            const title=workTitle(r.id,r.imagePost?.title,r.desc);
            put(r.id,title,formatDate(r.createTime),seconds(r.video?.duration),caption(r.author?.nickname||''));
        }
    }
    return meta;
}
function work(site,record,ua) {
    if(!record||typeof record!=='object')return null;
    let id,title,url,duration=0,kind='video',preResolvedInfoJson,publishDate='';
    switch(site) {
    case 'douyin':
        id=record.aweme_id||record.awemeId;
        title=workTitle(id,record.item_title,record.itemTitle,record.desc,record.title);
        if(!id||record.status?.is_delete||record.status?.is_prohibited||record.status?.private_status>0)return null;
        kind=record.images?.length?'gallery':'video';
        url='https://www.douyin.com/'+(kind==='gallery'?'note/':'video/')+id;
        duration=seconds(record.video?.duration)/1000;
        publishDate=formatDate(record.create_time||record.createTime);
        try {preResolvedInfoJson=JSON.stringify(downloadInfo(record,String(id),ua));}catch{/* List entries can omit playable streams. */}
        break;
    case 'xiaohongshu': {
        const note=record.noteCard||record.note_card||record;
        id=record.note_id||record.noteId||note.note_id||note.noteId||record.id||note.id;
        if(!id)return null;
        title=workTitle(id,note.display_title,note.displayTitle,note.title,record.display_title,record.displayTitle,
            record.title,note.desc,record.desc);
        kind=note.type==='video'?'video':'gallery';
        publishDate=formatDate(note.time||note.lastUpdateTime||record.time);
        const token=record.xsec_token||record.xsecToken||note.xsec_token||note.xsecToken;
        url='https://www.xiaohongshu.com/explore/'+id+(token?'?xsec_token='+encodeURIComponent(token)+'&xsec_source=pc_user':'');
        break;
    }
    case 'kuaishou': {
        const photo=record.photo||record;
        id=photo.photoId||photo.photo_id||photo.id;
        title=workTitle(id,photo.title,photo.caption,record.title,record.caption,photo.description,record.description);
        if(!id)return null;
        kind=(photo.atlas||photo.imageList?.length)?'gallery':'video';
        duration=seconds(photo.duration)/1000;publishDate=formatDate(photo.timestamp||photo.createTime);
        url='https://www.kuaishou.com/short-video/'+id;break;
    }
    case 'weibo': {
        record=record.mblog||record;
        id=record.mblogid||record.bid||record.idstr||record.id;
        const mixItems=Array.isArray(record.mix_media_info?.items)?record.mix_media_info.items:[];
        const mixVideo=mixItems.find(it=>it && (it.type==='video' || it.data?.media_info));
        const mixPic=mixItems.some(it=>it && (it.type==='pic' || it.data?.largest || it.data?.mw2000 || it.data?.original || it.data?.large));
        const hasPageVideo=Boolean(record.page_info?.media_info || ((record.page_info?.type==='video'||record.page_info?.object_type==='video') && record.page_info?.urls));
        const hasPics=Boolean(record.pics?.length || Object.keys(record.pic_infos||{}).length || record.pic_ids?.length || mixPic);
        if(!id || (!hasPageVideo && !mixVideo && !hasPics))return null;
        kind=(hasPageVideo || (mixVideo && !mixPic))?'video':'gallery';
        title=workTitle(id,record.status_title,record.text_raw,weiboText(record.text),record.page_info?.media_info?.video_title,
            record.page_info?.page_title,record.title?.text,record.title);
        duration=seconds(record.page_info?.media_info?.duration || mixVideo?.data?.media_info?.duration || mixVideo?.data?.duration);
        publishDate=formatDate(record.created_at);
        url='https://weibo.com/detail/'+id;break;
    }
    case 'bilibili':
        id=record.bvid;title=record.title;duration=seconds(record.length||record.duration);
        publishDate=formatDate(record.created||record.pubdate||record.ctime);
        url='https://www.bilibili.com/video/'+id;break;
    case 'twitter': {
        const legacy=record.legacy||{};
        if(legacy.retweeted_status_result)return null;
        id=record.rest_id||legacy.id_str;
        const media=legacy.extended_entities?.media||legacy.entities?.media||[];
        if(!id || !media.length)return null;
        const user=record.core?.user_results?.result||{};
        const screenName=user.core?.screen_name||user.legacy?.screen_name||record._profileHandle||'i';
        const video=media.find(m=>m.type==='video'||m.type==='animated_gif'||m.video_info);
        kind=video?'video':'gallery';
        duration=video?seconds(video.video_info?.duration_millis)/1000:0;
        publishDate=formatDate(legacy.created_at);
        const rawText=record.note_tweet?.note_tweet_results?.result?.text||legacy.full_text||'';
        const cleaned=rawText.replace(/https?:\/\/t\.co\/\w+/g,' ').trim();
        title=workTitle(id,cleaned);
        url='https://x.com/'+screenName+'/status/'+id;
        break;
    }
    }
    if(!id || !/^[\w-]+$/.test(String(id)) || !cleanUrl(url))return null;
    return {id:String(id),title:workTitle(id,title)||'作品 '+id,url,kind,duration:kind==='gallery'?0:duration,publishDate,preResolvedInfoJson};
}
function extract(site,data,ua,profileHandle='') {
    const d=data?.data||data||{};
    let rows=[],more,authorName,progressed=false;
    switch(site) {
    case 'douyin':
        rows=d.aweme_list||d.awemeList||[];more=d.has_more??d.hasMore;authorName=rows[0]?.author?.nickname;break;
    case 'xiaohongshu':
        rows=(d.notes||[]).flat(2);more=d.has_more??d.hasMore;
        authorName=rows[0]?.user?.nickname||rows[0]?.noteCard?.user?.nickname||rows[0]?.note_card?.user?.nickname;break;
    case 'kuaishou': {
        const page=d.visionProfilePhotoList||d.profilePhotoList||{};
        rows=page.feeds||page.photos||[];more=page.pcursor==null?undefined:page.pcursor!=='no_more';
        authorName=rows[0]?.author?.name;break;
    }
    case 'weibo':
        rows=d.list||[d.cards||[]].flat(2).flatMap(c=>c.card_group||[c]);
        more=d.has_more??d.hasMore;
        if(more==null && Array.isArray(d.list)){
            if(d.bottom_tips_visible || (!d.since_id && d.list.length===0))more=false;
            else if(d.since_id)more=true;
        }else if(more==null && d.cardlistInfo && 'since_id' in d.cardlistInfo){
            more=Boolean(d.cardlistInfo.since_id);
        }
        authorName=d.user?.screen_name||d.userInfo?.screen_name||rows[0]?.user?.screen_name||rows[0]?.mblog?.user?.screen_name;break;
    case 'bilibili':
        if(data && (data.code===-403 || data.code===-352 || data.code===-101))
            return {items:[],authorName,ended:true,progressed:false,blocked:true,siteNotice:''};
        rows=d.list?.vlist||d.archives||[...(d.items_lists?.seasons_list||[]),...(d.items_lists?.series_list||[])].flatMap(s=>s.archives||[]);
        if(d.page?.ps>0 && d.page?.pn>0)more=d.page.pn*d.page.ps<d.page.count;
        authorName=rows[0]?.author;break;
    case 'twitter': {
        const target=(profileHandle||'').toLowerCase();
        const tweets=findObjects(d,r=>r.rest_id && r.legacy && !r.legacy.retweeted_status_result &&
            (r.legacy.extended_entities?.media?.length || r.legacy.entities?.media?.length));
        rows=[];
        for(const t of tweets){
            const u=t.core?.user_results?.result||{};
            const handle=u.core?.screen_name||u.legacy?.screen_name||'';
            if(target && handle && handle.toLowerCase()!==target)continue;
            if(!authorName)authorName=u.core?.name||u.legacy?.name||handle;
            rows.push(profileHandle?{...t,_profileHandle:handle||profileHandle}:t);
        }
        progressed=rows.length>0 || findObjects(d,r=>r.entryId && r.content).length>0;
        break;
    }
    }
    const siteNotice=site==='weibo' && d.bottom_tips_visible && typeof d.bottom_tips_text==='string' && /仅展示|半年|权限|登录/.test(d.bottom_tips_text)
        ? '微博提示：'+d.bottom_tips_text.trim() : '';
    return {items:rows.map(r=>work(site,r,ua)).filter(Boolean),authorName,ended:more===false||more===0||more==='0',progressed:progressed||rows.length>0,siteNotice};
}
function linkItem(site,link) {
    const u=cleanUrl(link.url);
    if(!u||which(link.url)!==site)return null;
    const id=u.pathname.match(sites[site].work)?.[1] || (site==='douyin'?u.searchParams.get('modal_id'):null);
    if(!id||!/^[\w:-]+$/.test(id))return null;
    let url=u.href;
    if(site==='xiaohongshu'){
        const token=u.searchParams.get('xsec_token');
        url='https://www.xiaohongshu.com/explore/'+id+(token?'?xsec_token='+encodeURIComponent(token)+'&xsec_source=pc_user':'');
    }
    if(site==='instagram')url='https://www.instagram.com/'+(/\/reels?\//i.test(u.pathname)?'reel/':'p/')+id+'/';
    if(site==='twitter'){
        const user=u.pathname.split('/')[1]||'i';
        url='https://x.com/'+user+'/status/'+id;
    }
    const isGallery=site==='twitter'?Boolean(link.gallery):(/\/(?:note|slides|photo)\//.test(u.pathname)&&site!=='kuaishou'||Boolean(link.gallery));
    return {id,url,title:workTitle(id,link.title)||'作品 '+id,kind:isGallery?'gallery':'video',duration:seconds(link.duration),publishDate:formatDate(link.publishDate)};
}
function merge(items,row,limit,authoritative=false) {
    if(!row)return;
    const previous=items.get(row.id);
    if(!previous){if(items.size<limit)items.set(row.id,row);return;}
    if(!workTitle(row.id,previous.title) && workTitle(row.id,row.title))previous.title=row.title;
    if(authoritative){
        if(row.kind==='video'||row.kind==='gallery')previous.kind=row.kind;
    }else if(row.kind==='gallery' && !previous.duration){
        previous.kind='gallery';
    }
    if(!previous.duration)previous.duration=row.duration;
    if(!previous.publishDate && row.publishDate)previous.publishDate=row.publishDate;
    if(!previous.preResolvedInfoJson && row.preResolvedInfoJson)previous.preResolvedInfoJson=row.preResolvedInfoJson;
    if(!new URL(previous.url).searchParams.has('xsec_token') && new URL(row.url).searchParams.has('xsec_token'))previous.url=row.url;
}
function notice(count,blocked) {
    if(!blocked)return '';
    const help='可在“网络与登录”完成对应站点的网页登录授权或绑定 Cookie 后重试。';
    if(count)return '网页要求登录或验证，当前仅显示前 '+count+' 个作品。'+help;
    return '网页要求登录或验证，未能获取公开作品。'+help;
}

// Executed in the author tab. Only serialize the profile list slices, never the entire window.
function snapshot(site,knownCaptionIds=[],manualProfile='') {
    if(manualProfile){
        const path=location.pathname.match(/^\/(?:share\/)?user\/([^/]+)\/?$/);
        if(!/(^|\.)(douyin|iesdouyin)\.com$/.test(location.hostname) || !path || path[1]!==manualProfile ||
            new URL(location.href).searchParams.has('modal_id'))return {url:location.href,blocked:true};
    }
    const text=document.body?.innerText||'';
    const gateSelector='iframe[src*="captcha"],[role="dialog"] input[type="password"],#captcha-verify-image,[id*="captcha_container"]';
    // Douyin keeps its captcha iframe mounted, and Bilibili may keep login overlays in DOM.
    const isVisible=el=>{const rect=el.getBoundingClientRect();return rect.width>1 && rect.height>1 && (!el.checkVisibility || el.checkVisibility({visibilityProperty:true,opacityProperty:true}));};
    const gate=(site==='douyin'?[...(document.querySelectorAll?.(gateSelector)||[])].some(isVisible):!!document.querySelector?.(gateSelector)) ||
        (site==='bilibili' && [...(document.querySelectorAll?.('.bili-mini-login-wrapper,.login-panel-popover')||[])].some(isVisible));
    const blocked=/请完成安全验证|拖动滑块|请完成下列验证|登录后才能查看|登录后查看|登录后继续|请登录后使用|登录后查看更多/.test(text) ||
        /log in to (?:see|continue)|sign in to (?:see|continue)|verify to continue|drag the slider|this account is private|these posts are protected|此帐号为私密帐号/i.test(text) ||
        gate || /\/(?:login|passport|captcha|verify)(?:\/|$)/.test(location.pathname);
    if(site==='douyin' && blocked)return {url:location.href,blocked:true,links:[],payloads:[]};
    let payloads=[],author='';
    const user=window.__INITIAL_STATE__?.user;
    if(site==='xiaohongshu'&&user){
        const notes=user.notes?._value??user.notes?.value??user.notes;
        if(Array.isArray(notes))payloads.push({notes});
        const page=user.userPageData?._value||user.userPageData||{};
        author=page.basicInfo?.nickname;
    }
    if(site==='douyin'||site==='kuaishou'){
        const roots=site==='douyin'?[window._ROUTER_DATA,window.__pace_f]:[window.__APOLLO_STATE__,window.INIT_STATE,window.__INITIAL_STATE__];
        const render=document.querySelector('#RENDER_DATA');
        if(render)try{roots.push(JSON.parse(decodeURIComponent(render.textContent)));}catch{}
        const seen=new Set();
        for(let i=0;i<roots.length && i<12000;i++){
            let obj=roots[i];
            if(typeof obj==='string' && obj.length<4000000 && /aweme_list|awemeList|visionProfilePhotoList/.test(obj)){
                try{obj=JSON.parse(obj.replace(/^\d+:/,''));}catch{continue;}
            }
            if(!obj||typeof obj!=='object'||seen.has(obj))continue;
            seen.add(obj);
            if(obj.aweme_list||obj.awemeList||obj.visionProfilePhotoList){payloads.push(obj);continue;}
            if(site==='kuaishou'&&obj.feeds?.some?.(f=>f?.photo||f?.photoId)){payloads.push({visionProfilePhotoList:obj});continue;}
            for(const v of Object.values(obj))if(roots.length<15000 && v && (typeof v==='object'||typeof v==='string'&&v.length>30))roots.push(v);
        }
    }
    const list=site==='douyin'?document.querySelector('[data-e2e="user-post-list"]'):
        document.querySelector('[data-e2e="user-post-list"],.feeds-tab-container,.video-list,.video-list-container,main,[role="main"],#app')||document.body;
    const links=[];
    const titleSelectors={
        douyin:'[data-e2e="video-desc"],[data-e2e="video-title"],.title',
        xiaohongshu:'.footer .title,.title',
        kuaishou:'.photo-info-title,.video-info-title,.caption,.title',
        tiktok:'[data-e2e="user-post-item-desc"],[data-e2e="video-desc"]',
        instagram:'[data-testid="post-caption"]',
    };
    for(const a of list?.querySelectorAll('a[href]')||[]){
        if(a.closest('nav,header,footer,aside,[class*="recommend"]'))continue;
        const card=a.closest('[data-e2e="user-post-item"],section.note-item,.bili-video-card,.card-wrap,.video-card,.photo-card,li,article')||a;
        if(site==='bilibili'){
            const videoCard=a.closest('.bili-video-card,.small-item,.bili-video-card__wrap,.video-card')||card;
            const label=videoCard.querySelector('.bili-video-card__title,.bili-video-card__info--tit,.bili-video-card__info--tit a,a.title,.title');
            const title=label?.getAttribute('title')||label?.textContent.trim()||a.title||a.querySelector('img[alt]')?.alt||
                (a.childElementCount===0?a.textContent.trim():'');
            links.push({url:a.href,title,duration:videoCard.querySelector('.duration,.bili-video-card__stats__duration')?.textContent});
            continue;
        }
        if(site==='twitter'){
            const owner=location.pathname.split('/')[1]?.toLowerCase();
            if(a.pathname.split('/')[1]?.toLowerCase()!==owner)continue;
            const mediaHref=/\/status\/\d+\/(video|photo)\//i.exec(a.pathname);
            const time=a.querySelector('time');
            const hasVideo=Boolean(mediaHref?.[1]?.toLowerCase()==='video' || card.querySelector('video,[data-testid="videoPlayer"],[data-testid="videoComponent"],[data-testid="playButton"]'));
            const hasPhoto=Boolean(mediaHref?.[1]?.toLowerCase()==='photo' || card.querySelector('[data-testid="tweetPhoto"]'));
            if((!time && !mediaHref) || (!hasVideo && !hasPhoto))continue;
            links.push({url:a.href,title:card.querySelector('[data-testid="tweetText"]')?.textContent,
                publishDate:time?.getAttribute('datetime')||card.querySelector('time[datetime]')?.getAttribute('datetime')||'',
                gallery:!hasVideo});
            continue;
        }
        if(site==='weibo'){
            const video=card.querySelector('video,[class*="Video_box"],[class*="weibo-video"]');
            const photo=card.querySelector('[class*="picture"] img,.weibo-media img,.WB_media_wrap img,.weibo-og img');
            if(!video && !photo)continue;
            links.push({url:a.href,title:card.querySelector('.weibo-text,[class*="detail_wbtext"]')?.textContent||
                video?.getAttribute('title'),
                gallery:!video});
            continue;
        }
        if(site==='tiktok' && a.pathname.split('/')[1]?.toLowerCase()!==location.pathname.split('/')[1]?.toLowerCase())continue;
        if(site==='instagram' && !/^\/(?:[\w.]+\/)?(?:p|reels?)\/[\w-]+\/?$/i.test(a.pathname))continue;
        const label=titleSelectors[site] && card.querySelector(titleSelectors[site]);
        const imageAlt=site==='instagram'?null:a.querySelector('img[alt]')?.alt;
        const alternatives=[label?.getAttribute('title'),label?.textContent,a.title,a.getAttribute('aria-label'),imageAlt,
            a.childElementCount===0?a.textContent:''];
        const title=alternatives.map(s=>s?.trim()).find(s=>s && !/^(?:image|photo|video|reel|封面|图片|视频)$/i.test(s) &&
            !(site==='instagram' && /^(?:(?:Photo|Video) (?:by|shared by)|May be (?:an image|a photo) of)\s/i.test(s)));
        links.push({url:a.href,title,
            gallery:site==='instagram' && a.pathname.includes('/p/') && !card.querySelector('video,[aria-label="Video"]'),
            duration:card.querySelector('.duration,.bili-video-card__stats__duration')?.textContent});
        if(links.length>=50000)break;
    }
    const captions=[];
    if(site==='instagram'){
        const missing=new Set(links.map(link=>new URL(link.url).pathname.match(/\/(?:p|reels?)\/([\w-]+)/i)?.[1]).filter(Boolean));
        for(const id of knownCaptionIds)missing.delete(id);
        // The initial grid often ships captions in JSON before it makes any feed request.
        for(const script of document.querySelectorAll('script[type="application/json"]')){
            if(!missing.size)break;
            const raw=script.textContent;
            if(raw.length>12000000 || !/"(?:caption|edge_media_to_caption)"/.test(raw))continue;
            try{
                JSON.parse(raw,(_,record)=>{
                    const id=record?.code||record?.shortcode;
                    if(missing.has(id)){
                        const title=[record.title,record.caption?.text,record.edge_media_to_caption?.edges?.[0]?.node?.text]
                            .find(s=>typeof s==='string' && s.trim() && s.trim()!==id)||'';
                        const takenAt=record.taken_at||record.taken_at_timestamp||record.caption?.created_at||0;
                        if(title || takenAt){captions.push(takenAt?[id,title.slice(0,2000),takenAt]:[id,title.slice(0,2000)]);missing.delete(id);}
                    }
                    return record;
                });
            }catch{/* An incomplete script can be replaced during navigation. */}
        }
    }
    let safePayloads=[];
    try{safePayloads=JSON.parse(JSON.stringify(payloads, (k,v)=>k.startsWith('__v_')?undefined:v));}catch{}
    let domAuthor=author;
    if(!domAuthor && site==='instagram'){
        const og=document.querySelector?.('meta[property="og:title"]')?.getAttribute('content')||'';
        const m=og.match(/^(.+?)\s*\(@[\w.]+\)/);
        if(m && m[1].trim())domAuthor=m[1].trim();
    }
    if(!domAuthor && site==='twitter'){
        const spans=[...(document.querySelectorAll?.('[data-testid="UserName"] span')||[])].map(e=>e.textContent.trim()).filter(s=>s && !s.startsWith('@'));
        if(spans[0])domAuthor=spans[0];
    }
    if(!domAuthor && site==='tiktok'){
        domAuthor=document.querySelector?.('[data-e2e="user-subtitle"]')?.textContent||'';
    }
    if(!domAuthor){
        domAuthor=document.querySelector?.('#h-name,[data-e2e="user-title"],.user-name,.nickname,.nickname-text,header h2,h1')?.textContent||'';
    }
    return {url:location.href,author:domAuthor,
        title:document.title,blocked,links,captions,payloads:safePayloads,end:/没有更多作品|没有更多了|已到底了/.test(text) ||
            Boolean(site==='douyin' && /暂无作品|还没有发布作品|尚未发布作品/.test(text))};
}
function advance(site) {
    if(site==='douyin'){
        const list=document.querySelector('[data-e2e="user-post-list"]');
        for(let el=list?.querySelector('[data-e2e="scroll-list"]')||list;el;el=el.parentElement){
            if(el.scrollHeight>el.clientHeight+1 && /auto|scroll/.test(getComputedStyle(el).overflowY)){
                el.scrollTop=el.scrollHeight;return;
            }
        }
        window.scrollTo(0,document.documentElement.scrollHeight);
        return;
    }
    if(site==='bilibili'){
        const next=[...document.querySelectorAll('button,.be-pager-next,.vui_pagenation--btn,.pagination-btn')].find(e=>
            /^(下一页|下一頁|Next)$/i.test(e.textContent.trim())&&!e.disabled&&!e.classList.contains('disabled')&&e.getAttribute('aria-disabled')!=='true');
        if(next){next.click();return;}
    }
    if(site==='weibo'){
        const more=[...document.querySelectorAll('button,a,[role="button"]')].find(e=>
            /^(点击加载更多|加载更多|查看更多)$/.test(e.textContent.trim()) && e.offsetParent);
        if(more){more.click();return;}
        window.scrollTo(0,document.documentElement.scrollHeight);
        return;
    }
    if(site==='kuaishou'){
        let best=null,bestArea=0;
        for(const el of document.querySelectorAll('div,main,section')){
            if(el.scrollHeight<=el.clientHeight+50 || el.clientWidth<window.innerWidth*0.45)continue;
            const oy=getComputedStyle(el).overflowY;
            if(!/(auto|scroll)/.test(oy))continue;
            const area=el.clientWidth*el.clientHeight;
            if(area>bestArea){best=el;bestArea=area;}
        }
        if(best){best.scrollTop=best.scrollHeight;return;}
    }
    window.scrollTo(0,document.documentElement.scrollHeight);
}
async function collect(url,root,proxy,cookies,maxItems,manual=false) {
    const site=which(url);
    if(!site)throw Error('无法识别作者主页所属平台。');
    const unlimited=String(maxItems)==='0' || String(maxItems||'').toLowerCase()==='all';
    const limit=unlimited?Number.MAX_SAFE_INTEGER:Math.max(30,Math.floor(Number(maxItems)||120));
    if(manual && (site!=='douyin' || !profile(site,new URL(url))))throw Error('手动验证需要抖音作者主页链接。');
    const budget=manual?240000:(unlimited?1800000:Math.min(600000,Math.max(38000,20000+limit*240)));
    return withProfile(root,cookies,budget,(exe,profileDir,deadline)=>withBrowser(exe,profileDir,proxy,deadline,
        (command,listen,active)=>collectPage(site,url,cookies,limit,deadline,command,listen,active,delay,manual),manual));
}
async function collectPage(site,url,cookies,limit,deadline,command,listen,active,pause=delay,manual=false) {
    const items=new Map(),requests=new Set(),titles=new Map(),metaMap=new Map();
    const douyinProfile=site==='douyin' && profile(site,new URL(url))?new URL(url).pathname.replace(/\/$/,'').split('/').pop():'';
    const twitterHandle=site==='twitter'?new URL(url).pathname.split('/').filter(Boolean)[0]||'':'';
    const manualProfile=manual?douyinProfile:'';
    let author='',pageTitle='',resolved='',landing='',ended=false,blocked=false,apiBlocked=false,stale=0,previous=0,ua,overflow=false,normalized=false;
    let emptySpaPolls=0,imported=0,sawWorks=false,feedEvents=0,previousFeedEvents=0,inFlightPolls=0,siteNotice='';
    const metaCap=Math.min(200000,limit>=50000?200000:limit*4);
    function rememberMeta(id,entry){
        if(!entry)return;
        if(entry.title && (titles.size<metaCap || items.has(id) || titles.has(id)))titles.set(id,entry.title);
        if((entry.publishDate || entry.duration) && (metaMap.size<metaCap || items.has(id) || metaMap.has(id))){
            const prev=metaMap.get(id)||{};
            metaMap.set(id,{publishDate:prev.publishDate||entry.publishDate||'',duration:prev.duration||entry.duration||0});
        }
    }
    function rememberTitle(id,title){rememberMeta(id,{title});}
    function add(page,fromFeed=false,fromNetwork=false){
        if(!author && page.authorName)author=page.authorName;
        if(fromNetwork && page.progressed)feedEvents++;
        if(page.blocked)apiBlocked=true;
        if(!siteNotice && page.siteNotice)siteNotice=page.siteNotice;
        for(const row of page.items){
            if(items.size>=limit && !items.has(row.id))overflow=true;
            merge(items,row,limit,fromFeed);
            if(fromFeed && workTitle(row.id,row.title))rememberTitle(row.id,row.title);
        }
        if(page.ended)ended=true;
    }
    listen(async({method,params:p})=>{
        if(method==='Network.responseReceived' && p.response.status===200 && which(p.response.url)===site){
            const endpoint=new URL(p.response.url);
            if(manualProfile && endpoint.searchParams.get('sec_user_id')!==manualProfile)return;
            if(sites[site].api?.test(endpoint.pathname)||sites[site].captionApi?.test(endpoint.pathname))requests.add(p.requestId);
        }
        if(method==='Network.loadingFailed')requests.delete(p.requestId);
        if(method!=='Network.loadingFinished'||!requests.has(p.requestId))return;
        try{
            const r=await command('Network.getResponseBody',{requestId:p.requestId});
            const data=JSON.parse(r.base64Encoded?Buffer.from(r.body,'base64').toString('utf8'):r.body);
            if(sites[site].captionApi){
                const entries=feedMeta(site,data);
                if(entries.size)feedEvents++;
                for(const [id,entry] of entries){
                    rememberMeta(id,entry);
                    if(!author && entry.authorName)author=entry.authorName;
                }
            }else{
                add(extract(site,data,ua,twitterHandle),true,true);
                if(site==='twitter')for(const [id,entry] of feedMeta(site,data))rememberMeta(id,entry);
            }
        }catch{/* A redirect may discard an outstanding response. */}
        finally{requests.delete(p.requestId);}
    });
    ua=await configurePage(command,manual);
    if(cookies){
        const rows=importedCookies(fs.readFileSync(cookies,'utf8'),sites[site].domains);
        if(rows.length){await command('Network.setCookies',{cookies:rows});imported=rows.length;}
    }
    const result=await command('Page.navigate',{url});
    if(result.errorText&&result.errorText!=='net::ERR_ABORTED')throw Error('打开作者主页失败：'+result.errorText);
    const initialLoadDeadline=Date.now()+12000;
    while(active() && Date.now()<deadline-1800){
        let page;
        const known=site==='instagram'?[...titles.keys()]:[];
        try{page=(await command('Runtime.evaluate',{expression:'('+snapshot+')('+JSON.stringify(site)+','+JSON.stringify(known)+','+JSON.stringify(manualProfile)+')',returnByValue:true})).result.value;}catch{}
        if(manualProfile && page?.blocked){
            blocked=true;
            if(sawWorks)break;
            ended=false;stale=0;
            await pause(750);continue;
        }
        if(page?.blocked && (!which(page.url) || which(page.url)!==site)){blocked=true;break;}
        if(page && which(page.url)===site){
            const u=new URL(page.url);
            landing=u.href;
            if(!profile(site,u)){
                if(sites[site].work.test(u.pathname)||u.searchParams.has('modal_id') || u.searchParams.has('photoId') || u.searchParams.has('bvid') || /^t\.bilibili\.com$/.test(u.hostname) || /\/(?:opus\/|read\/cv)/.test(u.pathname))
                    return {redirectType:'single',resolvedUrl:u.href};
            }else{
                resolved=u.href;
                if(site==='bilibili'&&!normalized){
                    const mobileUid=(u.hostname==='m.bilibili.com'||u.hostname==='www.bilibili.com') && u.pathname.match(/^\/space\/(\d+)\/?$/i)?.[1];
                    if(mobileUid || (u.hostname==='space.bilibili.com' && /^\/\d+\/?$/.test(u.pathname))){
                        normalized=true;
                        const uid=mobileUid||u.pathname.replace(/\//g,'');
                        await command('Page.navigate',{url:'https://space.bilibili.com/'+uid+'/video'});continue;
                    }
                }
                author=author||caption(page.author);
                const candidateTitle=caption(page.title).split(/\s[-_·]\s/)[0];
                if(candidateTitle && candidateTitle.toLowerCase()!==site)pageTitle=pageTitle||candidateTitle;
                for(const data of page.payloads)add(extract(site,data,ua),true);
                for(const link of page.links){const item=linkItem(site,link);if(item)add({items:[item]});}
                for(const [id,value,takenAt] of page.captions||[]){
                    const title=workTitle(id,value);
                    const publishDate=formatDate(takenAt);
                    if(items.has(id) && (title || publishDate))rememberMeta(id,{title:!titles.has(id)?title:'',publishDate});
                }
            }
            if(page.blocked){blocked=true;break;}
            blocked=false;
            if(resolved){
                sawWorks=items.size>0;
                if(page.end||items.size>=limit)break;
                // The profile shell can render several seconds before either its cards or its verification prompt.
                if(douyinProfile && !sawWorks && (manual || Date.now()<initialLoadDeadline)){await pause(750);continue;}
                if(ended)break;
                if((site==='instagram'||site==='twitter'||site==='tiktok'||site==='weibo'||site==='xiaohongshu'||site==='kuaishou') && !items.size && !feedEvents && Date.now()<initialLoadDeadline && emptySpaPolls++<14){await pause(750);continue;}
                const moved=items.size!==previous || feedEvents!==previousFeedEvents;
                if(moved){stale=0;inFlightPolls=0;previous=items.size;previousFeedEvents=feedEvents;}
                else if(requests.size>0 && inFlightPolls++<10){/* Wait for in-flight feed response before counting stale. */}
                else{stale++;}
                if(stale>=(items.size?(site==='weibo'?5:4):5))break;
                await command('Runtime.evaluate',{expression:'('+advance+')('+JSON.stringify(site)+')'});
            }
        }
        await pause(750);
    }
    const isBlocked=blocked||apiBlocked;
    if(!sawWorks && manualProfile && Date.now()>=deadline-1800)throw Error('等待超时。请重新解析，在浏览器内完成验证并回到该作者的作品列表。');
    if(isBlocked && !items.size){
        if(douyinProfile && !manual){
            const error=Error((imported?'已导入 '+imported+' 条抖音 Cookie。':'')+'抖音仍要求在网页中登录或验证，尚未返回作品列表。');
            error.code='DOUYIN_VERIFICATION_REQUIRED';
            throw error;
        }
        throw Error(notice(0,true));
    }
    if(!resolved && landing && /^(?:v\.douyin\.com|xhslink\.com|b23\.tv|v\.kuaishou\.com|t\.cn|[vm]t?\.tiktok\.com)$/.test(new URL(url).hostname) && landing!==url)
        return {redirectType:'single',resolvedUrl:landing};
    if(!resolved)throw Error('未能打开作者主页。请检查分享链接或在“网络与登录”完成授权。');
    for(let i=0;requests.size && i<4 && active() && Date.now()<deadline-1000;i++)await pause(150);
    for(const [id,item] of items){
        if(titles.has(id))item.title=titles.get(id);
        const extra=metaMap.get(id);
        if(extra){
            if(!item.publishDate && extra.publishDate)item.publishDate=extra.publishDate;
            if(!item.duration && item.kind!=='gallery' && extra.duration)item.duration=extra.duration;
        }
    }
    const prepared=[...items.values()].filter(item=>item.preResolvedInfoJson);
    for(let i=0;i<prepared.length && active() && Date.now()<deadline-700;i+=32){
        const group=prepared.slice(i,i+32).map(item=>({item,info:JSON.parse(item.preResolvedInfoJson)}));
        const addresses=info=>[...info.formats,...(info._linkharbor_assets||[])].map(f=>f.url);
        const urls=[...new Set(group.flatMap(g=>addresses(g.info)))];
        try{
            const jar=(await command('Network.getCookies',{urls})).cookies;
            for(const {item,info} of group){const rows=cookieJar(jar,addresses(info));if(rows){info._linkharbor_cookie_jar=rows;item.preResolvedInfoJson=JSON.stringify(info);}}
        }catch{/* Bound site cookies still apply at download time. */}
    }
    // Keep the catalog within the C# JSON reader's limit. Oversized optional metadata is resolved in a download slot.
    let remaining=16000000;
    for(const item of items.values()){
        if(!item.preResolvedInfoJson)continue;
        const length=JSON.stringify(item.preResolvedInfoJson).length;
        if(length>remaining)delete item.preResolvedInfoJson;
        else remaining-=length;
    }
    const timedOut=Date.now()>=deadline-1800;
    return {platform:site,authorName:author||pageTitle||'作者',resolvedUrl:resolved,
        truncated:overflow||(!ended && (items.size>=limit || timedOut)),
        notice:notice(items.size,isBlocked)||siteNotice,items:[...items.values()]};
}
if(require.main===module){
    const [url,root,proxy='',cookies='',maxItems,mode]=process.argv.slice(2);
    collect(url,root,proxy,cookies,maxItems,mode==='--interactive').then(result=>process.stdout.write(JSON.stringify(result))).catch(e=>{
        console.error(e.message);process.exitCode=e.code==='DOUYIN_VERIFICATION_REQUIRED'?3:1;
    });
}
module.exports={collect,collectPage,extract,linkItem,merge,notice,profile,which,snapshot};
