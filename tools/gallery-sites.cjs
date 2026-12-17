'use strict';
const {cli}=require('./browser-media.cjs');
const {networks,firstUrl,asset,info,owns,stateAdapter,findObjects}=require('./media-assets.cjs');
const definitions={
    bilibili:{
        sites:['bilibili.com'],
        idOf:u=>u.pathname.match(/\/(?:opus\/|read\/cv)(\d+)/)?.[1]||(/^t\.bilibili\.com$/.test(u.hostname)&&u.pathname.match(/^\/(\d+)/)?.[1]),
        keys:p=>[p.id_str,p.id,p.opus_id,p.cvid].filter(Boolean).map(String),
        items:root=>findObjects(root,p=>(p.modules||p.paragraphs||p.articleImages) && (p.id_str||p.opus_id||p.id||p.cvid)),
        roots:id=>{
            const images=document.querySelectorAll('.opus-module-content img,.opus-module-content__paragraph img,.article-holder img,article .article-content img');
            const img=[...images].map(i=>i.dataset.src||i.currentSrc||i.src);
            return [window.__INITIAL_STATE__,window.__NEXT_DATA__,img.length?{id,articleImages:img,title:document.title}:null];
        },
        response:u=>/dynamic|opus|article/i.test(u.pathname)
    },
    tiktok:{
        sites:['tiktok.com'],idOf:u=>u.pathname.match(/\/(?:photo|video)\/(\d+)/)?.[1],
        keys:p=>[String(p.id||p.aweme_id||'')],items:root=>findObjects(root,p=>p.imagePost||p.image_post_info),
        roots:()=>[window.SIGI_STATE,window.__UNIVERSAL_DATA_FOR_REHYDRATION__],response:u=>/item\/detail|aweme\/detail/.test(u.pathname)
    },
    twitter:{
        sites:['x.com','twitter.com'],idOf:u=>u.pathname.match(/\/status\/(\d+)/)?.[1],
        keys:p=>[String(p.rest_id||p.id_str||'')],items:root=>findObjects(root,p=>(p.rest_id||p.id_str)&&(p.legacy?.extended_entities||p.extended_entities)),
        roots:id=>{
            const tweet=[...document.querySelectorAll('article')].find(a=>[...a.querySelectorAll('time')].some(t=>t.closest('a')?.pathname.endsWith('/status/'+id)));
            const media=tweet?[...tweet.querySelectorAll('[data-testid="tweetPhoto"] img')]
                .filter(i=>i.closest('a')?.pathname.includes('/status/'+id+'/photo/'))
                .map(i=>({type:'photo',media_url_https:i.src})):[];
            return [window.__INITIAL_STATE__,media.length?{id_str:id,extended_entities:{media},full_text:tweet.querySelector('[data-testid="tweetText"]')?.innerText}:null];
        },response:u=>/TweetDetail|TweetResultByRestId/.test(u.pathname)
    },
    instagram:{
        sites:['instagram.com'],idOf:u=>u.pathname.match(/\/(?:p|reels?)\/([\w-]+)/i)?.[1],
        keys:p=>[p.shortcode,p.code].filter(Boolean),items:root=>findObjects(root,p=>(p.shortcode||p.code)&&(p.edge_sidecar_to_children||p.carousel_media||p.video_versions||p.video_url||p.display_url||p.image_versions2)),
        roots:()=>[window._sharedData,window.__initialData,...[...document.querySelectorAll('script[type="application/json"]')]
            .filter(s=>s.textContent.length<10000000 && /"(?:shortcode|code)"/.test(s.textContent) && /"(?:image_versions2|video_versions|carousel_media|display_url)"/.test(s.textContent))
            .map(s=>{try{return JSON.parse(s.textContent);}catch{return null;}})],
        response:u=>/graphql|\/media\/.*info/i.test(u.pathname)
    }
};
function galleryInfo(site,p,id,ua){
    const d=definitions[site],cdns=networks[site],assets=[],formats=[];
    if(!id||!d.keys(p).includes(id))throw Error('图集与当前作品不匹配。');
    let title=p.title||p.desc,uploader='',upload_date='';
    if(site==='bilibili'){
        const modules=p.modules||{}, body=modules.module_dynamic||modules.module_content||{};
        const paragraphs=p.paragraphs||body.paragraphs||(Array.isArray(modules)?
            modules.flatMap(m=>m.module_content?.paragraphs||[]):[]);
        const pictures=body.major?.draw?.items||body.major?.opus?.pics||p.articleImages||
            paragraphs.flatMap(paragraph=>paragraph.pic?.pics||paragraph.pics||[]);
        for(const [i,pic] of pictures.entries()){
            const value=firstUrl([pic.img_src,pic.url,pic.src,pic],['hdslb.com'],true);
            if(value){const url=new URL(value);url.pathname=url.pathname.replace(/@[^/]*$/,'');asset(assets,i+1,'image',url.href,cdns);}
            asset(assets,i+1,'live_video',[pic.live_url,pic.live?.url,pic.video?.url,pic.live?.play_url],cdns);
        }
        title=title||body.major?.opus?.title||body.desc?.text;
        const authorMod=Array.isArray(modules)?modules.find(m=>m.module_author)?.module_author:modules.module_author;
        uploader=authorMod?.name||p.author?.name||'';
        upload_date=authorMod?.pub_ts||p.publish_time||p.ctime||'';
    }else if(site==='twitter'){
        const tweet=p.legacy||p;
        for(const [i,pic] of (tweet.extended_entities?.media||[]).entries()){
            if(pic.type==='video'||pic.type==='animated_gif'||pic.video_info){
                const variants=(pic.video_info?.variants||[]).filter(v=>v.content_type==='video/mp4'||/\.mp4(?:$|\?)/i.test(v.url||''))
                    .sort((a,b)=>(a.bitrate||0)-(b.bitrate||0));
                for(const [j,v] of variants.entries()){
                    const url=firstUrl(v.url,cdns,true);
                    if(url && !formats.some(f=>f.url===url)){
                        const dim=url.match(/\/(\d{2,4})x(\d{2,4})\//);
                        formats.push({url,format_id:'video-'+i+'-'+j,ext:'mp4',
                            width:dim?Number(dim[1]):undefined,height:dim?Number(dim[2]):undefined,
                            tbr:v.bitrate?v.bitrate/1000:undefined});
                    }
                }
                continue;
            }
            const src=firstUrl(pic.media_url_https,['pbs.twimg.com']);
            if(pic.type!=='photo'||!src)continue;
            const u=new URL(src);
            if(!u.pathname.startsWith('/media/'))continue;
            u.pathname=u.pathname.replace(/:(?:small|medium|large|orig)$/,'');
            u.searchParams.set('name','orig');asset(assets,i+1,'image',u.href,cdns);
        }
        title=p.note_tweet?.note_tweet_results?.result?.text||tweet.full_text||title;
        const user=p.core?.user_results?.result||{};
        uploader=user.core?.name||user.legacy?.name||user.core?.screen_name||user.legacy?.screen_name||p.user?.name||'';
        upload_date=tweet.created_at||'';
    }else if(site==='tiktok'){
        const photos=(p.imagePost||p.image_post_info).images||[];
        photos.forEach((img,i)=>asset(assets,i+1,'image',[img.imageURL?.urlList,img.displayImage?.urlList,img.display_image?.url_list,img.owner_watermark_image?.url_list],cdns));
        const music=firstUrl([p.music?.playUrl,p.music?.play_url?.url_list],cdns,true);
        if(music)formats.push({url:music,format_id:'music',ext:'m4a',vcodec:'none'});
        uploader=p.author?.nickname||p.author?.uniqueId||'';
        upload_date=p.createTime||p.create_time||'';
    }else{
        const children=p.carousel_media||p.edge_sidecar_to_children?.edges?.map(e=>e.node)||[p];
        const singleVideo=children.length===1 && (children[0].video_versions?.length || children[0].video_url);
        if(singleVideo){
            const item=children[0];
            const videos=[...(item.video_versions||[])].sort((a,b)=>(a.height||0)-(b.height||0));
            for(const [i,v] of videos.entries()){
                const url=firstUrl(v.url,cdns,true);
                if(url && !formats.some(f=>f.url===url))
                    formats.push({url,format_id:'video-'+i,ext:'mp4',width:v.width,height:v.height});
            }
            const fallbackVideo=firstUrl(item.video_url,cdns,true);
            if(fallbackVideo && !formats.some(f=>f.url===fallbackVideo))
                formats.push({url:fallbackVideo,format_id:'video',ext:'mp4',width:item.dimensions?.width,height:item.dimensions?.height});
        }else{
            for(const [i,item] of children.entries()){
                const variants=[...(item.image_versions2?.candidates||[]),...(item.display_resources||[])]
                    .sort((a,b)=>(b.width||b.config_width||0)-(a.width||a.config_width||0));
                asset(assets,i+1,'image',[variants.map(v=>v.url||v.src),item.display_url],cdns);
                const clips=[...(item.video_versions||[])].sort((a,b)=>(b.height||0)-(a.height||0)).map(v=>v.url);
                asset(assets,i+1,'live_video',[clips,item.video_url],cdns);
            }
        }
        title=p.caption?.text||p.edge_media_to_caption?.edges?.[0]?.node?.text||title;
        uploader=p.user?.full_name||p.user?.username||p.owner?.full_name||p.owner?.username||'';
        upload_date=p.taken_at||p.taken_at_timestamp||'';
    }
    const referer='https://'+d.sites[0]+'/';
    const work={bilibili:'opus/',twitter:'i/status/',instagram:'p/',tiktok:'@_/photo/'}[site];
    return info(site,id,title,ua,referer+work+id,formats,assets,referer,{uploader,upload_date});
}
function adapterFor(url){
    const entry=Object.entries(definitions).find(([,d])=>owns(url,d.sites));
    if(!entry)throw Error('不支持的图集站点。');
    const [site,d]=entry;
    return stateAdapter({...d,domain:d.sites,info:(p,id,ua)=>galleryInfo(site,p,id,ua)});
}
if(require.main===module){try{cli(adapterFor(process.argv[2]));}catch(e){console.error(e.message);process.exitCode=1;}}
module.exports={galleryInfo,adapterFor};
