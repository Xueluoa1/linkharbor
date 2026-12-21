'use strict';
const fs = require('node:fs');
const {setTimeout: delay} = require('node:timers/promises');
const {withProfile, withBrowser, configurePage, importedCookies} = require('./browser-media.cjs');
const {formatDate} = require('./media-assets.cjs');
const {articleId} = require('./wechat.cjs');

function normalizeWechatArticleUrl(raw) {
    if (typeof raw !== 'string') return '';
    return raw.trim().replace(/&amp;/g, '&').replace(/^http:/i, 'https:');
}

function mapAlbumArticle(row) {
    if (!row || typeof row !== 'object') return null;
    const url = normalizeWechatArticleUrl(row.url);
    if (!url || !/^https:\/\/mp\.weixin\.qq\.com\//i.test(url)) return null;
    const id = articleId(url) || (row.msgid ? String(row.msgid) + '_' + (row.itemidx || '1') : '');
    if (!id) return null;
    const title = String(row.title || '').replace(/\s+/g, ' ').trim() || ('文章 ' + id);
    return {
        id,
        title,
        url,
        kind: 'gallery',
        duration: 0,
        publishDate: formatDate(Number(row.create_time) || row.create_time || '')
    };
}

function mapMpArticle(row) {
    if (!row || typeof row !== 'object') return null;
    const url = normalizeWechatArticleUrl(row.link || row.url);
    if (!url || !/^https:\/\/mp\.weixin\.qq\.com\//i.test(url)) return null;
    const id = articleId(url) || String(row.aid || '');
    if (!id) return null;
    const title = String(row.title || '').replace(/\s+/g, ' ').trim() || ('文章 ' + id);
    const kind = Number(row.item_show_type) === 5 ? 'video' : 'gallery';
    return {
        id,
        title,
        url,
        kind,
        duration: 0,
        publishDate: formatDate(Number(row.create_time || row.update_time) || '')
    };
}

async function collectAlbum(u, limit, deadline, command, active) {
    const biz = u.searchParams.get('__biz') || '';
    const albumId = u.searchParams.get('album_id') || '';
    if (!biz || !albumId) throw Error('微信公众号合集链接缺少 __biz 或 album_id 参数。');

    const nav = await command('Page.navigate', {url: u.href});
    if (nav.errorText && nav.errorText !== 'net::ERR_ABORTED') throw Error('打开微信公众号合集页失败：' + nav.errorText);
    await delay(1500);

    const pageInfo = (await command('Runtime.evaluate', {
        expression: `({
            author: (document.querySelector('#js_name,.album__author-name,.js_album_author_name')?.textContent || '').replace(/\\s+/g,' ').trim(),
            albumTitle: (document.querySelector('#js_tag_name,.album__label-title,h1')?.textContent || document.title || '').replace(/\\s+/g,' ').trim()
        })`,
        returnByValue: true
    })).result?.value || {};

    const items = new Map();
    let authorName = pageInfo.author || pageInfo.albumTitle || '微信公众号合集';
    let beginMsgId = '', beginItemIdx = '', ended = false, notice = '';

    while (active() && Date.now() < deadline - 2000 && items.size < limit) {
        const apiUrl = '/mp/appmsgalbum?action=getalbum&__biz=' + encodeURIComponent(biz) +
            '&album_id=' + encodeURIComponent(albumId) + '&count=20&f=json' +
            (beginMsgId ? '&begin_msgid=' + encodeURIComponent(beginMsgId) + '&begin_itemidx=' + encodeURIComponent(beginItemIdx || '1') : '');
        const resp = (await command('Runtime.evaluate', {
            expression: `(async () => {
                const r = await fetch(${JSON.stringify(apiUrl)}, {credentials: 'include'});
                return await r.json();
            })()`,
            awaitPromise: true,
            returnByValue: true
        })).result?.value;

        if (!resp || resp.base_resp?.ret !== 0) {
            if (!items.size) throw Error('获取公众号合集文章失败（ret=' + (resp?.base_resp?.ret ?? 'unknown') + '）。');
            notice = '部分合集文章未能继续加载，已保留当前已获取的作品。';
            break;
        }
        const album = resp.getalbum_resp || {};
        if (!pageInfo.author && album.base_info?.title) authorName = album.base_info.title;
        const list = Array.isArray(album.article_list) ? album.article_list : (album.article_list ? [album.article_list] : []);
        if (!list.length) { ended = true; break; }
        let added = 0;
        for (const row of list) {
            const item = mapAlbumArticle(row);
            if (item && !items.has(item.id) && items.size < limit) {
                items.set(item.id, item);
                added++;
            }
        }
        const last = list[list.length - 1];
        if (String(album.continue_flag) === '0' || !last?.msgid || added === 0) { ended = true; break; }
        beginMsgId = String(last.msgid);
        beginItemIdx = String(last.itemidx || '1');
        await delay(500);
    }

    return {
        platform: 'wechat',
        authorName,
        resolvedUrl: u.href,
        truncated: !ended && items.size >= limit,
        notice,
        items: [...items.values()]
    };
}

async function extractBizFromArticle(articleUrl, command) {
    const clean = articleUrl.replace(/#.*$/, '');
    const nav = await command('Page.navigate', {url: clean});
    if (nav.errorText && nav.errorText !== 'net::ERR_ABORTED') throw Error('打开公众号文章失败：' + nav.errorText);
    for (let i = 0; i < 8; i++) {
        await delay(i === 0 ? 1200 : 600);
        const res = (await command('Runtime.evaluate', {
            expression: `(() => {
                const cgi = window.cgiData || {};
                const html = document.documentElement?.innerHTML || '';
                let biz = cgi.biz || window.biz || '';
                if (!biz) {
                    const m = html.match(/var\\s+biz\\s*=\\s*["']([^"']+)["']/) || html.match(/__biz=([A-Za-z0-9=_-]+)/);
                    if (m) biz = m[1];
                }
                const author = (
                    document.querySelector('#js_name')?.textContent ||
                    document.querySelector('.wx_follow_nickname,.rich_media_meta_nickname')?.textContent ||
                    cgi.nick_name || window.nickname || ''
                ).replace(/\\s+/g, ' ').trim();
                return {biz: String(biz || '').trim(), author};
            })()`,
            returnByValue: true
        })).result?.value;
        if (res && (res.biz || res.author)) return res;
    }
    return {biz: '', author: ''};
}

async function collectByMpBackend(rawUrl, u, limit, deadline, command, active) {
    let fakeid = u.searchParams.get('__biz') || '';
    let authorName = '';

    if (!fakeid) {
        const meta = await extractBizFromArticle(rawUrl, command);
        fakeid = meta.biz;
        authorName = meta.author;
    }

    const nav = await command('Page.navigate', {url: 'https://mp.weixin.qq.com/'});
    if (nav.errorText && nav.errorText !== 'net::ERR_ABORTED') throw Error('打开微信公众平台失败：' + nav.errorText);

    let token = '';
    for (let i = 0; i < 12 && active(); i++) {
        await delay(650);
        const href = (await command('Runtime.evaluate', {expression: 'location.href', returnByValue: true})).result?.value || '';
        try {
            const cur = new URL(href);
            const t = cur.searchParams.get('token');
            if (t) { token = t; break; }
        } catch {}
    }

    if (!token) {
        throw Error('请先点击“网络与登录 → 网页登录授权 → 微信公众号”，使用你的微信公众平台账号扫码登录后再试。');
    }

    if (authorName || !fakeid) {
        if (!authorName && !fakeid) throw Error('未能从该链接识别到目标公众号信息，请粘贴一篇该公众号的文章链接重试。');
        if (authorName) {
            const searchUrl = '/cgi-bin/searchbiz?action=search_biz&begin=0&count=5&query=' +
                encodeURIComponent(authorName) + '&token=' + encodeURIComponent(token) + '&lang=zh_CN&f=json&ajax=1';
            const sr = (await command('Runtime.evaluate', {
                expression: `(async () => { const r = await fetch(${JSON.stringify(searchUrl)}, {credentials: 'include'}); return await r.json(); })()`,
                awaitPromise: true,
                returnByValue: true
            })).result?.value;
            const list = Array.isArray(sr?.list) ? sr.list : [];
            const matched = (fakeid && list.find(x => x.fakeid === fakeid)) ||
                list.find(x => x.nickname === authorName) || list[0];
            if (matched) {
                if (!fakeid) fakeid = matched.fakeid || '';
                if (matched.nickname) authorName = matched.nickname;
            }
        }
    }

    if (!fakeid) throw Error('未能识别该公众号的唯一标识（fakeid），请确认文章链接有效。');

    const items = new Map();
    let begin = 0, total = 0, ended = false, notice = '';

    while (active() && Date.now() < deadline - 2500 && items.size < limit) {
        const listUrl = '/cgi-bin/appmsg?action=list_ex&begin=' + begin + '&count=5&fakeid=' +
            encodeURIComponent(fakeid) + '&type=9&query=&token=' + encodeURIComponent(token) + '&lang=zh_CN&f=json&ajax=1';
        const resp = (await command('Runtime.evaluate', {
            expression: `(async () => { const r = await fetch(${JSON.stringify(listUrl)}, {credentials: 'include'}); return await r.json(); })()`,
            awaitPromise: true,
            returnByValue: true
        })).result?.value;

        const ret = resp?.base_resp?.ret;
        if (ret === 200003) {
            if (!items.size) throw Error('微信公众号登录已过期，请点击“网页登录授权 → 微信公众号”重新扫码登录。');
            notice = '微信公众号登录已过期，已保留当前已获取的 ' + items.size + ' 篇文章。';
            break;
        }
        if (ret === 200013) {
            if (!items.size) throw Error('触发微信公众平台频率限制，请稍等几分钟后再试。');
            notice = '触发微信公众平台频率限制，当前已获取前 ' + items.size + ' 篇文章，请稍后再试。';
            break;
        }
        if (ret !== 0) {
            if (!items.size) throw Error('微信公众平台返回错误（ret=' + (ret ?? 'unknown') + '），请确认已正常登录公众平台。');
            notice = '公众平台接口中止返回（ret=' + ret + '），已保留当前已获取的 ' + items.size + ' 篇文章。';
            break;
        }

        if (Number(resp.app_msg_cnt) > 0) total = Number(resp.app_msg_cnt);
        const list = Array.isArray(resp.app_msg_list) ? resp.app_msg_list : [];
        if (!list.length) { ended = true; break; }
        for (const row of list) {
            const item = mapMpArticle(row);
            if (item && !items.has(item.id) && items.size < limit) items.set(item.id, item);
        }
        begin += 5;
        if ((total > 0 && begin >= total) || list.length < 5) { ended = true; break; }
        await delay(1100);
    }

    return {
        platform: 'wechat',
        authorName: authorName || '微信公众号',
        resolvedUrl: rawUrl.replace(/#.*$/, ''),
        truncated: !ended && (items.size >= limit || (total > 0 && begin < total)),
        notice,
        items: [...items.values()]
    };
}

async function collectWechatAuthor(url, root, proxy = '', cookies = '', maxItems = 120) {
    const u = new URL(url);
    const unlimited = String(maxItems) === '0' || String(maxItems || '').toLowerCase() === 'all';
    const limit = unlimited ? Number.MAX_SAFE_INTEGER : Math.max(30, Math.floor(Number(maxItems) || 120));
    const isAlbum = /\/mp\/appmsgalbum/i.test(u.pathname);
    const budget = unlimited ? 1800000
        : (isAlbum ? Math.min(360000, Math.max(45000, 20000 + limit * 200))
        : Math.min(600000, Math.max(60000, 25000 + Math.ceil(limit / 5) * 1400)));

    return withProfile(root, cookies, budget, (exe, profileDir, deadline) =>
        withBrowser(exe, profileDir, proxy, deadline, async (command, listen, active) => {
            await configurePage(command, false);
            if (cookies && fs.existsSync(cookies)) {
                const rows = importedCookies(fs.readFileSync(cookies, 'utf8'), ['mp.weixin.qq.com', 'weixin.qq.com', 'qq.com']);
                if (rows.length) await command('Network.setCookies', {cookies: rows});
            }
            if (isAlbum) return collectAlbum(u, limit, deadline, command, active);
            return collectByMpBackend(url, u, limit, deadline, command, active);
        })
    );
}

if (require.main === module) {
    const [url, root, proxy = '', cookies = '', maxItems] = process.argv.slice(2);
    collectWechatAuthor(url, root, proxy, cookies, maxItems).then(res => process.stdout.write(JSON.stringify(res))).catch(e => {
        console.error(e.message);
        process.exitCode = 1;
    });
}

module.exports = {mapAlbumArticle, mapMpArticle, collectWechatAuthor};
