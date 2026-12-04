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
        sites:['instagram.com'],idOf:u=>u.pathname.match(/\/(?:p|reel)\/([\w-]+)/)?.[1],
        keys:p=>[p.shortcode,p.code].filter(Boolean),items:root=>findObjects(root,p=>(p.shortcode||p.code)&&(p.edge_sidecar_to_children||p.carousel_media||p.display_url||p.image_versions2)),
        roots:()=>[window._sharedData,window.__initialData],response:u=>/graphql|\/media\/.*info/.test(u.pathname)
    }
};
function galleryInfo(site,p,id,ua){
    const d=definitions[site],cdns=networks[site],assets=[],formats=[];
    if(!id||!d.keys(p).includes(id))throw Error('图集与当前作品不匹配。');
    let title=p.title||p.desc;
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
    }else if(site==='twitter'){
        const tweet=p.legacy||p;
        for(const [i,pic] of (tweet.extended_entities?.media||[]).entries()){
            const src=firstUrl(pic.media_url_https,['pbs.twimg.com']);
            if(pic.type!=='photo'||!src)continue;
            const u=new URL(src);
            if(!u.pathname.startsWith('/media/'))continue;
            u.pathname=u.pathname.replace(/:(?:small|medium|large|orig)$/,'');
            u.searchParams.set('name','orig');asset(assets,i+1,'image',u.href,cdns);
        }
        title=tweet.full_text||title;
    }else if(site==='tiktok'){
        const photos=(p.imagePost||p.image_post_info).images||[];
        photos.forEach((img,i)=>asset(assets,i+1,'image',[img.imageURL?.urlList,img.displayImage?.urlList,img.display_image?.url_list,img.owner_watermark_image?.url_list],cdns));
        const music=firstUrl([p.music?.playUrl,p.music?.play_url?.url_list],cdns,true);
        if(music)formats.push({url:music,format_id:'music',ext:'m4a',vcodec:'none'});
    }else{
        const children=p.carousel_media||p.edge_sidecar_to_children?.edges?.map(e=>e.node)||[p];
        for(const [i,item] of children.entries()){
            const variants=[...(item.image_versions2?.candidates||[]),...(item.display_resources||[])]
                .sort((a,b)=>(b.width||b.config_width||0)-(a.width||a.config_width||0));
            asset(assets,i+1,'image',[variants.map(v=>v.url||v.src),item.display_url],cdns);
        }
        title=p.caption?.text||p.edge_media_to_caption?.edges?.[0]?.node?.text||title;
    }
    const referer='https://'+d.sites[0]+'/';
    const work={bilibili:'opus/',twitter:'i/status/',instagram:'p/',tiktok:'@_/photo/'}[site];
    return info(site,id,title,ua,referer+work+id,formats,assets,referer);
}
function adapterFor(url){
    const entry=Object.entries(definitions).find(([,d])=>owns(url,d.sites));
    if(!entry)throw Error('不支持的图集站点。');
    const [site,d]=entry;
    return stateAdapter({...d,domain:d.sites,info:(p,id,ua)=>galleryInfo(site,p,id,ua)});
}
if(require.main===module){try{cli(adapterFor(process.argv[2]));}catch(e){console.error(e.message);process.exitCode=1;}}
module.exports={galleryInfo,adapterFor};
