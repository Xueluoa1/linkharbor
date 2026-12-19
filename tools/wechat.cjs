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
        for (const img of images) {
            const cleaned = cleanImageUrl(img);
            if (!cleaned) continue;
            idx++;
            asset(assets, idx, 'image', [cleaned], cdns);
        }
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
    const content = document.querySelector('#js_content, .rich_media_content');
    const title = (
        document.querySelector('#activity-name')?.textContent ||
        document.querySelector('meta[property="og:title"]')?.getAttribute('content') ||
        window.msg_title ||
        document.title || ''
    ).replace(/\s+/g, ' ').trim();
    const author = (
        document.querySelector('#js_name')?.textContent ||
        document.querySelector('.rich_media_meta_nickname')?.textContent ||
        document.querySelector('meta[name="author"]')?.getAttribute('content') ||
        window.nickname || ''
    ).replace(/\s+/g, ' ').trim();

    let publishDate = (document.querySelector('#publish_time')?.textContent || '').trim();
    if (!publishDate) {
        const html = document.documentElement?.innerHTML || '';
        const ctMatch = html.match(/(?:var\s+ct\s*=\s*|create_time\s*[:=]\s*)["']?(\d{10})["']?/);
        if (ctMatch) publishDate = Number(ctMatch[1]);
    }

    const images = [];
    const seenImg = new Set();
    for (const img of (content || document).querySelectorAll('img')) {
        const src = (img.getAttribute('data-src') || img.getAttribute('src') || '').trim();
        if (!src || src.startsWith('data:') || !/^https?:\/\/|^\/\//i.test(src)) continue;
        if (!/qpic\.cn|qlogo\.cn|wx\.qq\.com/i.test(src)) continue;
        if (/wx_fmt=svg/i.test(src)) continue;
        const dw = Number(img.getAttribute('data-w') || img.getAttribute('width') || 0);
        if (dw > 0 && dw < 40) continue;
        if (seenImg.has(src)) continue;
        seenImg.add(src);
        images.push(src);
    }

    const vids = new Set();
    for (const el of document.querySelectorAll('[data-mpvid],[data-vid],iframe[data-src],iframe[src]')) {
        for (const attr of ['data-mpvid', 'data-vid', 'data-src', 'src']) {
            const val = el.getAttribute(attr) || '';
            const m = val.match(/(wxv_\d{12,})/);
            if (m) vids.add(m[1]);
        }
    }
    const htmlAll = document.documentElement?.innerHTML || '';
    for (const m of htmlAll.matchAll(/\b(wxv_\d{12,})\b/g)) {
        vids.add(m[1]);
        if (vids.size >= 30) break;
    }

    const videos = [];
    const seenVideoUrl = new Set();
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

    return {
        ready: Boolean(content || title || videos.length || images.length),
        url: location.href,
        title,
        author,
        publishDate,
        images,
        videos
    };
}

async function resolveWechat(url, root, proxy = '', cookies = '') {
    const id = articleId(url);
    return withProfile(root, cookies, 45000, (exe, profileDir, deadline) =>
        withBrowser(exe, profileDir, proxy, deadline, async (command, listen, active) => {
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
                    if (data.ready && (data.videos.length || data.images.length)) {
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
