'use strict';
const fs = require('node:fs');
const {setTimeout: delay} = require('node:timers/promises');
const {withProfile, withBrowser, configurePage, importedCookies, cookieJar} = require('./browser-media.cjs');
const {networks, firstUrl, asset, info} = require('./media-assets.cjs');

const cdns = networks.wechat;

function articleId(rawUrl) {
    try {
        const u = new URL(rawUrl);
        const m = u.pathname.match(/^\/s\/([\w-]+)/);
        if (m) return m[1];
        const sn = u.searchParams.get('sn');
        if (sn) return sn;
        const mid = u.searchParams.get('mid');
        const idx = u.searchParams.get('idx') || '1';
        if (mid) return mid + '_' + idx;
        const vid = u.searchParams.get('vid');
        if (vid) return vid;
    } catch {}
    return 'wechat';
}

function cleanImageUrl(raw) {
    if (typeof raw !== 'string') return '';
    let url = raw.trim().replace(/^http:/i, 'https:').replace(/^\/\//, 'https://');
    try {
        const u = new URL(url);
        if (u.searchParams.get('tp') === 'webp') u.searchParams.delete('tp');
        return u.href;
    } catch {
        return url;
    }
}

function articleInfo(data, id, pageUrl, ua) {
    const videos = Array.isArray(data.videos) ? data.videos : [];
    const images = Array.isArray(data.images) ? data.images : [];
    const audios = Array.isArray(data.audios) ? data.audios : [];
    const formats = [], assets = [];

    if (videos.length === 1 && images.length === 0) {
        const v = videos[0];
        const streams = Array.isArray(v.streams) ? v.streams : [];
        for (const [i, s] of streams.entries()) {
            const url = firstUrl(s?.url || s, cdns, true);
            if (!url || formats.some(f => f.url === url)) continue;
            const meta = {};
            if (Number(s?.width) > 0) meta.width = Number(s.width);
            if (Number(s?.height) > 0) meta.height = Number(s.height);
            if (Number(s?.filesize) > 0 && Number(v.duration) > 0) {
                meta.tbr = Math.round((Number(s.filesize) * 8) / (Number(v.duration) * 1000));
            }
            formats.push({url, ext: 'mp4', format_id: 'wx-' + (s?.format_id || i), ...meta});
        }
    } else {
        let idx = 0;
        for (const v of videos) {
            const streams = Array.isArray(v.streams) ? v.streams : [];
            const sorted = [...streams].sort((a, b) => (Number(b?.height) || 0) - (Number(a?.height) || 0) || (Number(b?.filesize) || 0) - (Number(a?.filesize) || 0));
            const best = firstUrl(sorted.map(s => s?.url || s), cdns, true);
            if (best) {
                idx++;
                asset(assets, idx, 'live_video', [best], cdns);
            }
        }
        for (const entry of images) {
            const rawImg = typeof entry === 'string' ? entry : entry?.url;
            const cleaned = cleanImageUrl(rawImg);
            if (!cleaned) continue;
            idx++;
            asset(assets, idx, 'image', [cleaned], cdns);
            if (entry && typeof entry === 'object' && entry.liveUrl) {
                asset(assets, idx, 'live_video', [entry.liveUrl], cdns);
            }
        }
    }

    for (const [i, audioUrl] of audios.entries()) {
        const url = firstUrl(audioUrl, cdns, true);
        if (url && !formats.some(f => f.url === url)) {
            formats.push({url, ext: 'mp3', vcodec: 'none', format_id: 'wx-voice-' + i});
        }
    }

    if (!formats.length && !assets.length && data.hasFinderCard) {
        throw Error('该文章内嵌的是微信视频号动态，网页端受微信加密保护，暂无法直接提取视频号流。');
    }

    const title = (data.title || '').replace(/\s+/g, ' ').trim();
    const author = (data.author || '').replace(/\s+/g, ' ').trim();
    return info('wechat', id, title || id, ua, pageUrl, formats, assets, 'https://mp.weixin.qq.com/', {
        uploader: author,
        upload_date: data.publishDate || ''
    });
}

async function extractInPage() {
    const bodyText = (document.body?.innerText || '').slice(0, 1200);
    if (/该内容已被发布者删除|此内容因违规无法查看|此内容发送失败无法查看|该公众号已被屏蔽/.test(bodyText)) {
        return {blocked: '该微信公众号文章已删除或无法访问。'};
    }
    if (/环境异常|完成验证后即可继续访问|请拖动下方滑块/.test(bodyText)) {
        return {blocked: '微信公众号要求安全验证，请稍后重试或绑定微信 Cookie。'};
    }
    const cgi = window.cgiData || {};
    const content = document.querySelector('#js_content, .rich_media_content');
    const title = (
        document.querySelector('#activity-name')?.textContent ||
        cgi.article_title ||
        cgi.title ||
        document.querySelector('meta[property="og:title"]')?.getAttribute('content') ||
        window.msg_title ||
        document.title || ''
    ).replace(/\s+/g, ' ').trim();
    const author = (
        document.querySelector('#js_name')?.textContent ||
        document.querySelector('.wx_follow_nickname, .rich_media_meta_nickname')?.textContent ||
        cgi.nick_name ||
        document.querySelector('meta[name="author"]')?.getAttribute('content') ||
        window.nickname || ''
    ).replace(/\s+/g, ' ').trim();

    let publishDate = cgi.ct || cgi.create_time || (document.querySelector('#publish_time')?.textContent || '').trim();
    if (!publishDate) {
        const html = document.documentElement?.innerHTML || '';
        const ctMatch = html.match(/(?:var\s+ct\s*=\s*|create_time\s*[:=]\s*)["']?(\d{10})["']?/);
        if (ctMatch) publishDate = Number(ctMatch[1]);
    }

    const htmlAll = document.documentElement?.innerHTML || '';
    const images = [];
    const seenImg = new Set();
    const picList = Array.isArray(window.picture_page_info_list) ? window.picture_page_info_list
        : (Array.isArray(cgi.picture_page_info_list) ? cgi.picture_page_info_list : []);
    for (const item of picList) {
        if (!item || typeof item !== 'object') continue;
        const src = String(item.cdn_url || item.watermark_info?.cdn_url || '').trim();
        if (!src || seenImg.has(src)) continue;
        seenImg.add(src);
        const liveList = Array.isArray(item.live_photo?.format_info) ? item.live_photo.format_info : [];
        const liveBest = [...liveList].sort((a, b) => (Number(b?.height) || 0) - (Number(a?.height) || 0) || (Number(b?.filesize) || 0) - (Number(a?.filesize) || 0))
            .find(f => f && f.url)?.url || '';
        images.push(liveBest ? {url: src, liveUrl: liveBest} : src);
    }
    if (!images.length && /picture_page_info_list/.test(htmlAll)) {
        const block = htmlAll.slice(htmlAll.indexOf('picture_page_info_list'));
        for (const m of block.matchAll(/cdn_url\s*:\s*(?:JsDecode\()?['"](https?:\/\/mmbiz\.qpic\.cn\/[^'"]+)['"]/g)) {
            const decoded = m[1].replace(/\\x26amp;|\\x26|&amp;/g, '&').replace(/\\\//g, '/');
            if (!seenImg.has(decoded)) { seenImg.add(decoded); images.push(decoded); }
            if (images.length >= 200) break;
        }
    }
    if (!images.length) {
        for (const img of (content || document).querySelectorAll('img')) {
            const src = (img.getAttribute('data-src') || img.getAttribute('src') || '').trim();
            if (!src || src.startsWith('data:') || !/^https?:\/\/|^\/\//i.test(src)) continue;
            if (!/qpic\.cn|qlogo\.cn|wx\.qq\.com/i.test(src)) continue;
            if (/wx_fmt=svg/i.test(src)) continue;
            if (/avatar|head_img/i.test(img.className || '')) continue;
            const dw = Number(img.getAttribute('data-w') || img.getAttribute('width') || 0);
            if (dw > 0 && dw < 40) continue;
            if (seenImg.has(src)) continue;
            seenImg.add(src);
            images.push(src);
        }
    }
    if (!images.length && content) {
        for (const el of content.querySelectorAll('[style*="background-image"]')) {
            const bg = el.getAttribute('style') || '';
            const m = bg.match(/url\(\s*['"]?(https?:\/\/mmbiz\.qpic\.cn\/[^'")\s]+)['"]?\s*\)/i);
            if (m && !/wx_fmt=svg/i.test(m[1]) && !seenImg.has(m[1])) {
                seenImg.add(m[1]);
                images.push(m[1]);
            }
        }
    }

    const vids = new Set();
    const videoSources = [cgi.video_page_info, window.video_page_info, window.__mp_video_info, cgi];
    for (const vs of videoSources) {
        if (!vs || typeof vs !== 'object') continue;
        if (vs.video_id) vids.add(String(vs.video_id));
        if (vs.vid) vids.add(String(vs.vid));
        if (Array.isArray(vs.video_ids)) for (const id of vs.video_ids) if (id) vids.add(String(id));
    }
    for (const el of document.querySelectorAll('[data-mpvid],[data-vid],iframe[data-src],iframe[src]')) {
        for (const attr of ['data-mpvid', 'data-vid', 'data-src', 'src']) {
            const val = el.getAttribute(attr) || '';
            const m = val.match(/(wxv_\d{12,})/);
            if (m) vids.add(m[1]);
        }
    }
    for (const m of htmlAll.matchAll(/\b(wxv_\d{12,})\b/g)) {
        vids.add(m[1]);
        if (vids.size >= 30) break;
    }

    const videos = [];
    const seenVideoUrl = new Set();
    for (const vs of videoSources) {
        const trans = vs?.mp_video_trans_info || vs?.url_info;
        if (Array.isArray(trans) && trans.length) {
            const streams = trans.filter(s => s && s.url && !seenVideoUrl.has(s.url)).map(s => ({
                url: s.url, width: Number(s.width) || 0, height: Number(s.height) || 0, filesize: Number(s.filesize) || 0, format_id: String(s.format_id || '')
            }));
            if (streams.length) {
                for (const s of streams) seenVideoUrl.add(s.url);
                videos.push({vid: String(vs.video_id || vs.vid || ''), duration: (Number(vs.duration_ms) || 0) / 1000, streams});
            }
        }
    }
    for (const vid of vids) {
        try {
            const resp = await fetch('/mp/videoplayer?action=get_mp_video_play_url&preview=0&vid=' + encodeURIComponent(vid), {credentials: 'include'});
            if (!resp.ok) continue;
            const json = await resp.json();
            const list = Array.isArray(json?.url_info) ? json.url_info : [];
            const streams = list.filter(s => s && s.url).map(s => ({
                url: s.url,
                width: Number(s.width) || 0,
                height: Number(s.height) || 0,
                filesize: Number(s.filesize) || 0,
                format_id: String(s.format_id || s.video_quality_level || '')
            }));
            if (streams.length) {
                for (const s of streams) seenVideoUrl.add(s.url);
                videos.push({vid, duration: (Number(list[0]?.duration_ms) || 0) / 1000, streams});
            }
        } catch {}
    }

    for (const vEl of document.querySelectorAll('video, video source')) {
        const src = (vEl.getAttribute('src') || vEl.currentSrc || '').trim();
        if (src && /^https?:\/\//i.test(src) && !seenVideoUrl.has(src)) {
            seenVideoUrl.add(src);
            videos.push({vid: '', duration: Number(vEl.duration) || 0, streams: [{url: src}]});
        }
    }

    const audios = [];
    const seenVoice = new Set();
    for (const el of document.querySelectorAll('mpvoice[voice_encode_fileid],mp-common-mpaudio[voice_encode_fileid],[voice_encode_fileid]')) {
        const fid = (el.getAttribute('voice_encode_fileid') || '').trim();
        if (fid && !seenVoice.has(fid)) {
            seenVoice.add(fid);
            audios.push('https://res.wx.qq.com/voice/getvoice?mediaid=' + encodeURIComponent(fid));
        }
    }
    const hasFinderCard = Boolean(document.querySelector('mp-common-videosnap,[data-export_id],[data-finder-export-id]') || /mp-common-videosnap|finder_export_id/.test(htmlAll));

    return {
        ready: Boolean(content || title || videos.length || images.length || audios.length),
        url: location.href,
        title,
        author,
        publishDate,
        images,
        videos,
        audios,
        hasFinderCard
    };
}

async function resolveWechat(url, root, proxy = '', cookies = '') {
    const id = articleId(url);
    return withProfile(root, cookies, 45000, (exe, profileDir, deadline) =>
        withBrowser(exe, profileDir, proxy, deadline, async (command, listen, active) => {
            const interceptedVideos = [];
            const playerReqs = new Set();
            listen(async ({method, params: p}) => {
                if (method === 'Network.responseReceived' && p.response.status === 200 && /\/mp\/videoplayer/i.test(p.response.url)) {
                    playerReqs.add(p.requestId);
                }
                if (method === 'Network.loadingFinished' && playerReqs.delete(p.requestId)) {
                    try {
                        const r = await command('Network.getResponseBody', {requestId: p.requestId});
                        const j = JSON.parse(r.base64Encoded ? Buffer.from(r.body, 'base64').toString('utf8') : r.body);
                        const list = Array.isArray(j?.url_info) ? j.url_info : [];
                        const streams = list.filter(s => s && s.url).map(s => ({
                            url: s.url, width: Number(s.width) || 0, height: Number(s.height) || 0, filesize: Number(s.filesize) || 0, format_id: String(s.format_id || '')
                        }));
                        if (streams.length) interceptedVideos.push({vid: '', duration: (Number(list[0]?.duration_ms) || 0) / 1000, streams});
                    } catch {}
                }
            });
            const ua = await configurePage(command, false);
            if (cookies && fs.existsSync(cookies)) {
                const rows = importedCookies(fs.readFileSync(cookies, 'utf8'), ['mp.weixin.qq.com', 'weixin.qq.com', 'qq.com']);
                if (rows.length) await command('Network.setCookies', {cookies: rows});
            }
            const nav = await command('Page.navigate', {url});
            if (nav.errorText && nav.errorText !== 'net::ERR_ABORTED') throw Error('打开微信公众号文章失败：' + nav.errorText);

            let lastData = null;
            for (let i = 0; i < 20 && active() && Date.now() < deadline - 1500; i++) {
                await delay(i === 0 ? 1200 : 750);
                try {
                    const evalRes = await command('Runtime.evaluate', {
                        expression: '(' + extractInPage.toString() + ')()',
                        awaitPromise: true,
                        returnByValue: true
                    });
                    const data = evalRes?.result?.value;
                    if (!data) continue;
                    if (data.blocked) throw Error(data.blocked);
                    if (interceptedVideos.length) {
                        const existing = new Set((data.videos || []).flatMap(v => (v.streams || []).map(s => s.url)));
                        for (const iv of interceptedVideos) {
                            if (iv.streams.some(s => !existing.has(s.url))) data.videos.push(iv);
                        }
                    }
                    if (data.ready && (data.videos.length || data.images.length || data.audios.length)) {
                        lastData = data;
                        break;
                    }
                    if (data.ready && i >= 4) {
                        lastData = data;
                        break;
                    }
                } catch (e) {
                    if (/已删除|安全验证|无法访问/.test(e.message)) throw e;
                }
            }
            if (!lastData) throw Error('未能读取微信公众号文章内容，请检查链接是否有效。');
            const out = articleInfo(lastData, id, lastData.url || url, ua);
            const urls = [...new Set([...out.formats, ...(out._linkharbor_assets || [])].map(f => f.url))];
            try {
                const jar = cookieJar((await command('Network.getCookies', {urls})).cookies, urls);
                if (jar) out._linkharbor_cookie_jar = jar;
            } catch {}
            return out;
        })
    );
}

if (require.main === module) {
    const [url, root, proxy = '', cookies = ''] = process.argv.slice(2);
    resolveWechat(url, root, proxy, cookies).then(res => console.log(JSON.stringify(res))).catch(e => {
        console.error(e.message);
        process.exitCode = 1;
    });
}

module.exports = {articleId, cleanImageUrl, articleInfo, resolveWechat};
