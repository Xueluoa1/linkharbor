'use strict';
const {cli}=require('./browser-media.cjs');
const {networks,firstUrl,asset,info,stateAdapter,findObjects}=require('./media-assets.cjs');
const cdns=networks.weibo;
const keys=p=>[p.idstr,p.id,p.mid,p.bid,p.mblogid,p.object_id,p.oid,p.page_info?.object_id].filter(Boolean).map(String);
function items(root){return findObjects(root,p=>p.pic_infos||p.pics||p.page_info?.media_info || ((p.oid||p.object_id)&&p.urls));}
function postInfo(post,id,ua){
    if(!keys(post).includes(id))throw Error('返回的微博与链接不一致。');
    const media=post.page_info?.media_info||post,formats=[],assets=[];
    function add(values,label,meta={}){
        const url=firstUrl(values,cdns,true);
        if(url&&!formats.some(f=>f.url===url))formats.push({url,ext:'mp4',format_id:label,...meta});
    }
    for(const entry of media.playback_list||[]){
        const p=entry.play_info||entry;
        if(!p.drm)add(p.url,'play-'+formats.length,{width:p.width,height:p.height,tbr:p.bitrate/1000||undefined});
    }
    for(const field of ['mp4_720p_mp4','mp4_hd_mp4','stream_url_hd','stream_url'])add(media[field],field,field.includes('720p')?{height:720}:{});
    for(const [label,url] of Object.entries(media.urls||{}))add(url,label);
    const pictures=post.pic_infos?(post.pic_ids||Object.keys(post.pic_infos)).map(k=>post.pic_infos[k]):post.pics||[];
    for(const [i,pic] of pictures.entries()){
        if(!pic)continue;
        asset(assets,i+1,'image',[pic.largest,pic.mw2000,pic.original,pic.large,pic.url],cdns);
        const live=pic.video||pic.livephoto||pic.live_photo;
        asset(assets,i+1,'live_video',[live?.url,live?.stream_url,live?.play_url,live],cdns);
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
