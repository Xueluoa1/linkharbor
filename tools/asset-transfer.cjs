'use strict';
const fs=require('node:fs');
// All production asset requests use HTTPS.
const https=require('node:https');
const net=require('node:net');
const tls=require('node:tls');
const dns=require('node:dns/promises');
const {once}=require('node:events');
const {pipeline}=require('node:stream/promises');
const {Transform}=require('node:stream');
const {setTimeout:delay}=require('node:timers/promises');
const {safeMedia,domainMatches}=require('./browser-media.cjs');
const {networks}=require('./media-assets.cjs');

function cookieHeader(rows,url){
    const list=[];
    for(let row of rows.split(/\r?\n/)){
        if(row.startsWith('#HttpOnly_'))row=row.slice(10);
        const [domain,subs,path,secure,expires,name,value]=row.split('\t');
        if(!value||!name||!path||!domain||domain.startsWith('#')||/[\x00-\x1f\x7f;]/.test(name+value))continue;
        const host=domain.replace(/^\./,'');
        if(subs==='TRUE'?!domainMatches(url.hostname,[host]):host!==url.hostname)continue;
        if(Number(expires)>0&&Number(expires)<=Date.now()/1000)continue;
        if(url.pathname!==path&&!url.pathname.startsWith(path.endsWith('/')?path:path+'/'))continue;
        if(secure==='TRUE'&&url.protocol!=='https:')continue;
        list.push([path.length,name+'='+value]);
    }
    return list.sort((a,b)=>b[0]-a[0]).map(v=>v[1]).join('; ');
}
// SOCKS CONNECT with TLS still authenticated against the original CDN host.
async function socksConnect(proxy,host,port,timeout,signal){
    const socket=net.connect({port:Number(proxy.port)||1080,host:proxy.hostname,signal});
    // A deadline can expire between SOCKS reads, for example during local DNS lookup.
    socket.on('error',()=>{});
    socket.setTimeout(timeout,()=>socket.destroy(Error('代理连接超时')));
    async function read(length){
        while(true){
            const chunk=socket.read(length);
            if(chunk)return chunk;
            if(socket.destroyed||socket.readableEnded)throw socket.errored||Error('SOCKS 代理已关闭');
            await new Promise((resolve,reject)=>{
                function clear(){for(const [name,fn] of events)socket.off(name,fn);}
                function ready(){clear();resolve();}
                function fail(e){clear();reject(e instanceof Error?e:Error('SOCKS 代理已关闭'));}
                const events=[['readable',ready],['error',fail],['end',fail],['close',fail]];
                for(const [name,fn] of events)socket.once(name,fn);
            });
        }
    }
    try{
        await once(socket,'connect');
        const portBytes=Buffer.from([port>>8,port&255]);
        if(proxy.protocol==='socks4:'){
            const {address}=await dns.lookup(host,{family:4});
            socket.write(Buffer.concat([Buffer.from([4,1]),portBytes,Buffer.from(address.split('.').map(Number)),Buffer.from([0])]));
            if((await read(8))[1]!==90)throw Error('SOCKS4 代理拒绝连接');
        }else{
            const user=Buffer.from(decodeURIComponent(proxy.username)),pass=Buffer.from(decodeURIComponent(proxy.password));
            socket.write(Buffer.from(user.length?[5,2,0,2]:[5,1,0]));
            const method=(await read(2))[1];
            if(method===2 && user.length&&user.length<=255&&pass.length<=255){
                socket.write(Buffer.concat([Buffer.from([1,user.length]),user,Buffer.from([pass.length]),pass]));
                if((await read(2))[1]!==0)throw Error('SOCKS5 代理认证失败');
            }else if(method!==0)throw Error('SOCKS5 认证方式不可用');
            const name=Buffer.from(host);
            const address=proxy.protocol==='socks5h:'?Buffer.concat([Buffer.from([3,name.length]),name]):
                Buffer.from([1,...(await dns.lookup(host,{family:4})).address.split('.').map(Number)]);
            socket.write(Buffer.concat([Buffer.from([5,1,0]),address,portBytes]));
            const reply=await read(4);
            if(reply[1]!==0)throw Error('SOCKS5 代理拒绝连接');
            const size=reply[3]===1?4:reply[3]===4?16:reply[3]===3?(await read(1))[0]:0;
            if(!size)throw Error('无效的 SOCKS5 代理响应');
            await read(size+2);
        }
        return tls.connect({socket,servername:host});
    }catch(e){socket.destroy();throw e;}
}
function createProxyAgent(address,timeout,signal){
    const proxy=address?new URL(address):null;
    if(!proxy)return new https.Agent();
    if(proxy.protocol==='http:'||proxy.protocol==='https:')return new https.Agent({proxyEnv:{HTTPS_PROXY:address}});
    if(!['socks4:','socks5:','socks5h:'].includes(proxy.protocol))throw Error('不支持的代理协议');
    const agent=new https.Agent();
    agent.createConnection=(options,done)=>{
        socksConnect(proxy,options.host,Number(options.port)||443,timeout,signal).then(socket=>done(null,socket),done);
    };
    return agent;
}
function requestHeaders(url,headers,{agent,timeout,signal}){
    return new Promise((resolve,reject)=>{
        const req=https.get(url,{headers,agent,timeout,signal},resolve);
        req.once('timeout',()=>req.destroy(Error('媒体请求超时')));
        req.once('error',reject);
    });
}
const redirectCodes=new Set([301,302,303,307,308]);
function redirectTarget(location,base,domains){
    if(typeof location!=='string'||!location||/[\x00-\x20\x7f\\]/.test(location))return null;
    try{return safeMedia(new URL(location,base).href,domains);}catch{return null;}
}
const documentTypes=new Set(['text/html','application/json','application/xml','text/plain']);
async function probeMedia({url,proxy,ua},openRequest=requestHeaders){
    const timeout=2500, controller=new AbortController();
    let timer,agent;
    try{
        agent=createProxyAgent(proxy,timeout,controller.signal);
        const headers={Range:'bytes=0-1',Referer:'https://www.xiaohongshu.com/','User-Agent':ua};
        const options={agent,timeout,signal:controller.signal};
        async function follow(){
            let address=safeMedia(url,networks.xiaohongshu);
            for(let hops=0;address && hops<=5;hops++){
                const res=await openRequest(new URL(address),headers,options);
                // Only the headers are needed, even if the CDN ignores the range and sends a full body.
                res.destroy();
                if(controller.signal.aborted)return false;
                if(!redirectCodes.has(res.statusCode)){
                    const type=(res.headers['content-type']||'').split(';',1)[0].trim().toLowerCase();
                    return (res.statusCode===200||res.statusCode===206) && !documentTypes.has(type);
                }
                address=redirectTarget(res.headers.location,address,networks.xiaohongshu);
            }
            return false;
        }
        // One budget includes DNS, proxy negotiation and all redirects.
        const deadline=new Promise(resolve=>{timer=setTimeout(()=>{controller.abort();resolve(false);},timeout);});
        return await Promise.race([follow(),deadline]);
    }catch{return false;}
    finally{clearTimeout(timer);agent?.destroy();}
}
const extensions={'image/jpeg':'jpg','image/png':'png','image/webp':'webp','image/gif':'gif','image/avif':'avif',
    'image/heic':'heic','image/heif':'heif','image/jxl':'jxl','video/mp4':'mp4','video/quicktime':'mov','video/webm':'webm'};
function signature(data){
    const chars=data.toString('latin1');
    if(data[0]===255&&data[1]===216&&data[2]===255)return 'jpg';
    if(data.subarray(0,8).equals(Buffer.from('89504e470d0a1a0a','hex')))return 'png';
    if(/^GIF8[79]a/.test(chars))return 'gif';
    if(chars.startsWith('RIFF')&&chars.slice(8,12)==='WEBP')return 'webp';
    if(chars.slice(4,8)==='ftyp'){
        const brand=chars.slice(8,12);
        return /avi[fs]/.test(brand)?'avif':/hei[csx]|mif1|msf1/.test(brand)?'heic':brand==='qt  '?'mov':'mp4';
    }
    if(data.readUInt32BE(0)===0x1a45dfa3)return 'webm';
    if(data[0]===255&&data[1]===10||chars.slice(4,8)==='JXL ')return 'jxl';
    return '';
}
function isTransientTransferError(error){
    if(!error)return false;
    if(['ECONNRESET','ECONNREFUSED','ETIMEDOUT','EPIPE','EAI_AGAIN','ERR_STREAM_PREMATURE_CLOSE'].includes(error.code))return true;
    const msg=String(error.message||error);
    return /socket disconnected|TLS|SSL|socket hang up|aborted|Premature close|请求超时|连接超时|返回 HTTP (?:429|500|502|503|504)\b/i.test(msg);
}
async function transfer(spec,openRequest,retryDelay=400){
    const maxAttempts=4;
    for(let attempt=1;attempt<=maxAttempts;attempt++){
        try{
            return await transferOnce(spec,openRequest);
        }catch(error){
            fs.rmSync(spec.part,{force:true});
            if(attempt>=maxAttempts || !isTransientTransferError(error))throw error;
            if(retryDelay>0)await delay(retryDelay*attempt);
        }
    }
}
async function transferOnce(spec,openRequest){
    const domains=Object.hasOwn(networks,spec.site)?networks[spec.site]:[];
    const cookies=spec.cookieFile?fs.readFileSync(spec.cookieFile,'utf8'):'';
    const headers=Object.fromEntries(Object.entries(spec.headers||{}).filter(([k])=>['Referer','User-Agent'].includes(k)));
    const timeout=25000,agent=createProxyAgent(spec.proxy,timeout);
    const request=openRequest||requestHeaders;
    try{
        let address=spec.url;
        for(let jump=0;jump<8;jump++){
            if(!safeMedia(address,domains))throw Error('资源或跳转地址不属于本站 HTTPS 媒体域名');
            const url=new URL(address),cookie=cookieHeader(cookies,url);
            const res=await request(url,cookie?{...headers,Cookie:cookie}:headers,{agent,timeout});
            if(redirectCodes.has(res.statusCode)){
                res.destroy();
                address=redirectTarget(res.headers.location,url,domains);
                if(!address)throw Error('资源跳转地址不属于本站 HTTPS 媒体域名');
                continue;
            }
            if(res.statusCode!==200){res.destroy();throw Error('媒体服务器返回 HTTP '+res.statusCode);}
            const type=(res.headers['content-type']||'').split(';')[0].trim().toLowerCase();
            if(type&&!extensions[type]&&type!=='application/octet-stream'&&type!=='binary/octet-stream'){
                res.destroy();throw Error('收到非媒体响应 '+type);
            }
            const total=Number(res.headers['content-length'])||0;
            const existingExt=extensions[type];
            if(existingExt && total>0 && fs.existsSync(spec.dest+'.'+existingExt)){
                res.destroy();
                const filename=spec.dest+'.'+existingExt,stat=fs.lstatSync(filename);
                if(!stat.isFile()||stat.size!==total)throw Error('已有同名文件与源文件长度不符，已保留');
                const handle=await fs.promises.open(filename,'r'),buf=Buffer.alloc(64);
                let detected;
                try{const {bytesRead}=await handle.read(buf,0,64,0);detected=bytesRead>=8&&signature(buf.subarray(0,bytesRead));}
                finally{await handle.close();}
                if(!detected||(['mp4','mov','webm'].includes(detected)!==(spec.kind==='live_video')))throw Error('已有同名文件的媒体格式无效，已保留');
                console.log('existing '+existingExt+' '+total);return;
            }
            let bytes=0,last=0,head=Buffer.alloc(0);
            const count=new Transform({transform(chunk,encoding,done){
                bytes+=chunk.length;
                if(head.length<64)head=Buffer.concat([head,chunk.subarray(0,64-head.length)]);
                if(Date.now()-last>=150){console.log('progress '+bytes+' '+total);last=Date.now();}
                done(null,chunk);
            }});
            await pipeline(res,count,fs.createWriteStream(spec.part,{flags:'wx'}));
            const detected=head.length>=8?signature(head):'';
            if(!detected || total&&total!==bytes)throw Error('资源不完整或文件头不属于支持的媒体格式');
            const ext=extensions[type]||detected;
            const videoExt=e=>['mp4','mov','webm'].includes(e);
            if(videoExt(ext)!==(spec.kind==='live_video')||videoExt(detected)!==videoExt(ext))throw Error('媒体类型与图集条目不一致');
            console.log('saved '+ext+' '+bytes);return;
        }
        throw Error('媒体服务器重定向次数过多');
    }finally{agent.destroy();}
}
if(require.main===module)transfer(JSON.parse(fs.readFileSync(process.argv[2],'utf8'))).catch(e=>{console.error(e.message);process.exitCode=1;});
module.exports={transfer,cookieHeader,probeMedia};
