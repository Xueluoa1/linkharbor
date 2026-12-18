'use strict';
const {cli}=require('./browser-media.cjs');
const {networks,firstUrl,asset,info,stateAdapter,findObjects}=require('./media-assets.cjs');
const cdns=networks.weibo;
const keys=p=>[p.idstr,p.id,p.mid,p.bid,p.mblogid,p.object_id,p.oid,p.page_info?.object_id].filter(Boolean).map(String);
function items(root){return findObjects(root,p=>p.pic_infos||p.pics||p.mix_media_info?.items?.length||p.page_info?.media_info || ((p.oid||p.object_id)&&p.urls));}
function postInfo(post,id,ua){
    if(!keys(post).includes(id))throw Error('返回的微博与链接不一致。');
    const media=post.page_info?.media_info||post,formats=[],assets=[];
    function add(values,label,meta={}){
        const url=firstUrl(values,cdns,true);
        if(url&&!formats.some(f=>f.url===url))formats.push({url,ext:'mp4',format_id:label,...meta});
    }
    function addMedia(m,prefix=''){
        if(!m||typeof m!=='object')return;
        for(const entry of m.playback_list||[]){
            const p=entry.play_info||entry;
            if(!p.drm)add(p.url,prefix+'play-'+formats.length,{width:p.width,height:p.height,tbr:p.bitrate/1000||undefined});
        }
        for(const field of ['mp4_720p_mp4','mp4_hd_mp4','stream_url_hd','stream_url'])add(m[field],prefix+field,field.includes('720p')?{height:720}:{});
        for(const [label,url] of Object.entries(m.urls||{}))add(url,prefix+label);
    }
    addMedia(media);
    if(post.page_info?.urls && media!==post.page_info)addMedia(post.page_info,'page-');
    const pictures=post.pic_infos?(post.pic_ids||Object.keys(post.pic_infos)).map(k=>post.pic_infos[k]):post.pics||[];
    let assetIdx=0;
    for(const pic of pictures){
        if(!pic)continue;
        assetIdx++;
        asset(assets,assetIdx,'image',[pic.largest,pic.mw2000,pic.original,pic.large,pic.url],cdns);
        const live=pic.video||pic.livephoto||pic.live_photo;
        asset(assets,assetIdx,'live_video',[live?.url,live?.stream_url,live?.play_url,live],cdns);
    }
    const mixItems=Array.isArray(post.mix_media_info?.items)?post.mix_media_info.items:[];
    const mixHasPic=mixItems.some(it=>it && (it.type==='pic' || it.data?.largest || it.data?.mw2000 || it.data?.original || it.data?.large));
    for(const [idx,entry] of mixItems.entries()){
        const d=entry?.data;
        if(!d)continue;
        if(entry.type==='video' || d.media_info){
            const vm=d.media_info||d;
            if(mixHasPic || pictures.length){
                assetIdx++;
                const playUrls=(vm.playback_list||[]).map(e=>e?.play_info||e).filter(p=>p&&!p.drm).map(p=>p.url);
                asset(assets,assetIdx,'live_video',[...playUrls,vm.mp4_720p_mp4,vm.mp4_hd_mp4,vm.stream_url_hd,vm.stream_url,Object.values(vm.urls||{})],cdns);
            }else{
                addMedia(vm,'mix'+idx+'-');
            }
        }else{
            assetIdx++;
            asset(assets,assetIdx,'image',[d.largest,d.mw2000,d.original,d.large,d.url],cdns);
            const live=d.video||d.livephoto||d.live_photo;
            asset(assets,assetIdx,'live_video',[live?.url,live?.stream_url,live?.play_url,live],cdns);
        }
    }
    return info('weibo',id,post.text_raw||post.status_title||post.text?.replace(/<[^>]*>/g,'')||post.title,ua,
        'https://weibo.com/detail/'+id,formats,assets,'https://weibo.com/',
        {uploader:post.user?.screen_name||post.screen_name,upload_date:post.created_at});
}
const adapter=stateAdapter({domain:['weibo.com','weibo.cn'],sites:['weibo.com','weibo.cn','t.cn'],
    short:url=>new URL(url).hostname==='t.cn',
    idOf:u=>u.searchParams.get('fid')||u.pathname.match(/^\/(?:tv\/show|detail|status|\d+)\/([\w:-]+)/)?.[1],
    keys,items,info:postInfo,response:u=>/statuses\/show|video\/show|component|statusDetail/i.test(u.pathname),
    roots:()=>[window.$render_data,window.__INITIAL_STATE__,window.__NEXT_DATA__]});
if(require.main===module)cli(adapter);
module.exports={adapter,postInfo};
