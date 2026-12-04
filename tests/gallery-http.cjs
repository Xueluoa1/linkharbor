'use strict';
// Only the test runner injects this transport. Keep production URL, cookie and redirect validation active.
const {transfer}=require('../tools/asset-transfer.cjs');
const http=require('node:http'),fs=require('node:fs');
const spec=JSON.parse(fs.readFileSync(process.argv[2],'utf8'));
transfer(spec,(url,headers)=>new Promise((resolve,reject)=>{
    const m=url.pathname.match(/^\/(\d+)\/([\w.-]+)$/);
    if(url.hostname!=='fixture.douyinpic.com'||!m)return reject(Error('Invalid fixture address'));
    http.get({hostname:'127.0.0.1',port:Number(m[1]),path:'/'+m[2],headers},resolve).on('error',reject);
})).catch(e=>{console.error(e.message);process.exitCode=1;});
