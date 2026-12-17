'use strict';
const {cli}=require('./browser-media.cjs');
const {networks,firstUrl,asset,info,stateAdapter,findObjects}=require('./media-assets.cjs');
const cdns=networks.kuaishou;
const keys=p=>[p.id,p.photoId,p.photo_id,p.photoKey,p.shareId,p.shareToken].filter(Boolean).map(String);
function items(root){
    return findObjects(root,p=>(p.id||p.photoId||p.photo_id) &&
        (p.photoUrl||p.photoH265Url||p.adaptationSet||p.manifest||p.atlas||p.imageList||p.ext_params?.atlas));
}
function photoInfo(p,id,ua){
    if(!keys(p).includes(id))throw Error('返回的快手作品与链接不一致。');
    const formats=[],assets=[];
    function add(urls,label,meta={}){
        const url=firstUrl(urls,cdns,true);
        if(url&&!formats.some(f=>f.url===url))formats.push({url,format_id:label,ext:'mp4',...meta});
    }
    let manifest=p.manifest||p.manifestH265||{};
    if(typeof manifest==='string')try{manifest=JSON.parse(manifest);}catch{manifest={};}
    for(const set of [p.adaptationSet||manifest.adaptationSet||[]].flat()){
        for(const r of set.representation||[]){
            if(r.drm||r.has_drm)continue;
            add([r.url,r.backupUrl],'rate-'+formats.length,{width:r.width,height:r.height,tbr:(r.avgBitrate||r.maxBitrate)/1000||undefined,
                vcodec:/265|hev|hvc/i.test(r.codecs||set.codecs||r.url)?'hev1':'avc1'});
        }
    }
    add(p.photoUrl,'play',{width:p.width,height:p.height,vcodec:'avc1'});
    add(p.photoH265Url,'hevc',{width:p.width,height:p.height,vcodec:'hev1'});
    const atlas=p.atlas||p.ext_params?.atlas||p.imageList||[];
    const pics=Array.isArray(atlas)?atlas:atlas.list||atlas.images||atlas.atlas||[];
    const hosts=atlas.cdn||p.ext_params?.atlas?.cdn||[];
    for(const [i,img] of pics.entries()){
        const relative=typeof img==='string'?img:img.path;
        const mirrors=typeof relative==='string'&&!relative.includes('://')?[hosts].flat().map(h=>'https://'+String(h).replace(/^https?:\/\//,'').replace(/\/$/,'')+'/'+relative.replace(/^\/+/,'')):[];
        asset(assets,i+1,'image',[img.originUrl,img.url_list,img.url,img,mirrors],cdns);
    }
    if(assets.length){
        const music=p.music||p.soundTrack||{};
        add([music.audioUrls,music.url,music.playUrl,music.play_url?.url_list,p.musicUrl],'music',{ext:'m4a',vcodec:'none'});
    }
    return info('kuaishou',id,p.caption||p.title,ua,'https://www.kuaishou.com/short-video/'+id,formats,assets,'https://www.kuaishou.com/',
        {uploader:p.author?.name||p.user?.name||p.userName,upload_date:p.timestamp||p.createTime});
}
const adapter=stateAdapter({domain:['kuaishou.com','chenzhongtech.com'],sites:['kuaishou.com','chenzhongtech.com'],
    short:url=>{const u=new URL(url);return u.hostname==='v.kuaishou.com'||u.pathname.startsWith('/f/');},
    idOf:u=>u.searchParams.get('photoId')||u.pathname.match(/\/(?:short-video|(?:fw\/)?photo|f)\/([\w-]+)/)?.[1],
    keys,items,info:photoInfo,response:u=>/graphql|photo\/info|videoDetail/i.test(u.pathname),
    roots:()=>[window.__APOLLO_STATE__,window.INIT_STATE,window.__INITIAL_STATE__,window.__NEXT_DATA__]});
if(require.main===module)cli(adapter);
module.exports={adapter,photoInfo};
