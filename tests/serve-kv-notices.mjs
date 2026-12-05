import fs from 'node:fs/promises';
import https from 'node:https';
import {isIP} from 'node:net';
import {randomBytes, randomUUID, createHash} from 'node:crypto';
import {join, resolve} from 'node:path';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';

const kv=resolve(process.argv[2]), output=resolve(process.argv[3]);
const address=process.env.BANJIAN_FIXTURE_ADDRESS || '127.0.0.1';
if(isIP(address)!==4 || !/^(127\.|10\.|172\.(1[6-9]|2\d|3[01])\.|192\.168\.)/.test(address))
 throw Error('Bind the fixture to loopback or an isolated private IPv4 interface.');
const entryCheck=process.argv.includes('--entry');
const expandedBoard=process.argv.includes('--expanded-board');
const homeworkHistory=process.argv.includes('--homework-history');
const homeworkEdit=process.argv.includes('--homework-edit');
const legacyKvOption=process.argv.indexOf('--legacy-kv',4);
const legacyKvArgument=legacyKvOption===-1 ? undefined : process.argv[legacyKvOption+1];
if(expandedBoard && (!entryCheck || address!=='127.0.0.1'))
 throw Error('The expanded receipt fixture requires --entry and a loopback HTTPS listener.');
if(homeworkHistory && address!=='127.0.0.1')throw Error('The homework history fixture requires loopback HTTPS.');
if(homeworkEdit && (!entryCheck || address!=='127.0.0.1' || expandedBoard || homeworkHistory))
 throw Error('The edit receipt fixture requires a separate --entry loopback HTTPS listener.');
if(legacyKvOption!==-1 && (!homeworkEdit || !legacyKvArgument || legacyKvArgument.startsWith('--')))
 throw Error('--legacy-kv requires a separate checkout path and the homework edit fixture.');
const chinaToday=new Date().toLocaleDateString('sv-SE',{timeZone:'Asia/Shanghai'});
const previousDate=new Date(Date.parse(chinaToday+'T00:00:00Z')-86_400_000).toISOString().slice(0,10);
const olderDate=new Date(Date.parse(chinaToday+'T00:00:00Z')-2*86_400_000).toISOString().slice(0,10);
const db=new URL(process.env.DATABASE_URL||'');
if(db.hostname!=='127.0.0.1'||!db.pathname.startsWith('/npclassworks_test_banjian_'))throw Error('Use an isolated loopback Banjian PostgreSQL database.');
const fromKv=path=>import(pathToFileURL(join(kv,path)).href);
const require=createRequire(join(kv,'package.json'));
const express=require('express'), bcrypt=require('bcrypt');
const {prisma}=await fromKv('utils/prisma.js');
const {generateTokenPair}=await fromKv('utils/jwt.js');
const {default:publications}=await fromKv('routes/v2/publications.js');
const {default:screens}=await fromKv('routes/v2/classroom-screens.js');
const {default:catalog}=await fromKv('routes/v2/academic-catalog.js');
const {default:errorHandler}=await fromKv('middleware/errorHandler.js');
let legacyScreens;
if(legacyKvArgument){
 const realCurrent=await fs.realpath(kv), realLegacy=await fs.realpath(legacyKvArgument);
 const canonical=path=>process.platform==='win32' ? path.toLowerCase() : path;
 if(canonical(realCurrent)===canonical(realLegacy))throw Error('The legacy KV checkout must differ from the current checkout.');
 ({default:legacyScreens}=await import(pathToFileURL(join(realLegacy,'routes/v2/classroom-screens.js')).href));
}

const working=await prisma.school.create({data:{code:'BJ'+randomBytes(3).toString('hex').toUpperCase(),name:'班笺通知验收学校',teacherAuthMode:'LOCAL_PIN'}});
const admin=await prisma.account.create({data:{provider:'school-local',providerId:randomUUID(),localUsername:'banjian-manager',name:'教务处'}});
await prisma.schoolMember.create({data:{schoolId:working.id,accountId:admin.id,role:'OWNER'}});
const teacherToken=(await generateTokenPair(admin)).accessToken;
const term=await prisma.academicTerm.create({data:{schoolId:working.id,name:'班笺试验学期',academicYear:2099,semester:1,status:'ACTIVE'}});
const grade=await prisma.grade.create({data:{termId:term.id,code:'GRADE2',name:'高二'}});
const physics=await prisma.subject.create({data:{schoolId:working.id,code:'PHYSICS',name:'物理'}});
const math=await prisma.subject.create({data:{schoolId:working.id,code:'MATH',name:'数学'}});
const classroom=(code,name)=>prisma.workspace.create({data:{termId:term.id,gradeId:grade.id,code,name,type:'ADMIN_CLASS'}});
const room=await classroom('ROOM4','高二 4 班'), other=await classroom('ROOM5','高二 5 班');
const group=await prisma.workspace.create({data:{termId:term.id,gradeId:grade.id,subjectId:physics.id,code:'PH-A',name:'物理走班 A 组',type:'COURSE_GROUP'}});
const otherGroup=await prisma.workspace.create({data:{termId:term.id,gradeId:grade.id,subjectId:physics.id,code:'PH-B',name:'物理走班 B 组',type:'COURSE_GROUP'}});
await prisma.workspaceSourceClass.createMany({data:[
 {workspaceId:group.id,administrativeClassId:room.id},
 {workspaceId:otherGroup.id,administrativeClassId:other.id}
]});
await prisma.administrativeClassSubject.createMany({data:[
 {administrativeClassId:room.id,subjectId:physics.id,deliveryMode:'COURSE_GROUP'},
 {administrativeClassId:room.id,subjectId:math.id,deliveryMode:'ADMIN_CLASS'},
 {administrativeClassId:other.id,subjectId:math.id,deliveryMode:'ADMIN_CLASS'}
]});
const pin='361528', loginCode='BANJIAN-04';
const hash=value=>createHash('sha256').update(value).digest('hex');
const browserToken=randomBytes(32).toString('base64url');
const created=await prisma.classroomScreenBinding.create({data:{schoolId:working.id,administrativeClassId:room.id,name:'班笺试验屏',loginCode,pinHash:await bcrypt.hash(pin,10),tokenHash:hash(randomBytes(32)).toString(),createdByAccountId:admin.id}});
await prisma.classroomScreenBinding.create({data:{schoolId:working.id,administrativeClassId:room.id,name:'现有网页屏',loginCode:'WEB-04',pinHash:await bcrypt.hash(pin,10),tokenHash:hash(browserToken),deviceFingerprint:'existing-web-browser',createdByAccountId:admin.id}});

const secondLogin='BANJIAN-05';
let secondCourseTarget;
if(entryCheck){
 for(const [code,name] of [['CHINESE','语文'],['ENGLISH','英语'],['CHEMISTRY','化学'],['HISTORY','历史']]){
  const subject=await prisma.subject.create({data:{schoolId:working.id,code,name}});
  await prisma.administrativeClassSubject.create({data:{administrativeClassId:room.id,subjectId:subject.id,deliveryMode:'ADMIN_CLASS'}});
 }
 secondCourseTarget=await prisma.workspace.create({data:{termId:term.id,gradeId:grade.id,
  subjectId:physics.id,code:'PH-C',name:'物理走班 C 组',type:'COURSE_GROUP'}});
 await prisma.workspaceSourceClass.create({data:{workspaceId:secondCourseTarget.id,administrativeClassId:room.id}});
 await prisma.administrativeClassSubject.create({data:{administrativeClassId:other.id,subjectId:physics.id,deliveryMode:'COURSE_GROUP'}});
 await prisma.classroomScreenBinding.create({data:{schoolId:working.id,administrativeClassId:other.id,
  name:'换绑验收屏',loginCode:secondLogin,pinHash:await bcrypt.hash(pin,10),tokenHash:hash(randomBytes(32)),createdByAccountId:admin.id}});
}
const extraGroups=[];
if(expandedBoard){
 for(let number=1;number<=20;number++){
  const code=String(number).padStart(2,'0');
  extraGroups.push(await prisma.workspace.create({data:{termId:term.id,gradeId:grade.id,subjectId:physics.id,
   code:'PH-X'+code,name:'物理走班扩展 '+code,type:'COURSE_GROUP'}}));
 }
 await prisma.workspaceSourceClass.createMany({data:extraGroups.map(workspace=>({
  workspaceId:workspace.id,administrativeClassId:room.id
 }))});
}
const expandedUrgentTitle='末个走班的紧急通知';
const expandedAssignmentTitle=index=>'扩展走班作业 '+String(index+1).padStart(2,'0');
const control=randomBytes(24).toString('hex');
let offline=false, feedGets=0, delayedPrevious=0, delayPrevious=false, actualNew, loseSubject=false, entryPosts=0, receiptReads=0;
let historyReads=0, historyWrites=0;
let historyPublicationId;
let editSeed, dropEditReplyFor, missNextEditLookup=false;
const editAttempts=[],editLookups=[];
let backend='current', legacySessions=0, legacyFeeds=0, currentSessions=0;
let legacySessionsWithoutEditCapability=0, currentSessionsWithEditCapability=0;
let nextHistoryBarrier=null, releaseHistory=null;
let receiptBarrier=null, releaseReceipt=null;
const app=express();
app.use(express.json());
if(homeworkEdit){
 app.use('/api/v2/classroom-screens/publication-edit-requests',(req,res,next)=>{
  if(offline)return res.status(503).json({success:false,code:'FIXTURE_OFFLINE'});
  if(req.method==='GET'){
   if(missNextEditLookup){
    missNextEditLookup=false;
    return res.status(404).json({success:false,code:'SCREEN_PUBLICATION_EDIT_RECEIPT_NOT_FOUND'});
   }
   editLookups.push(req.path.slice(1));
  }
  next();
 });
 app.use('/api/v2/classroom-screens/publications',(req,res,next)=>{
  if(req.method==='PATCH')editAttempts.push({publicationId:req.path.slice(1),requestId:req.body?.clientRequestId ?? null,
   targetIds:req.body?.targetWorkspaceIds ?? [],baseRevision:Number(req.get('If-Match')?.replace(/\"/g,''))});
  if(offline)return res.status(503).json({success:false,code:'FIXTURE_OFFLINE'});
  if(req.method!=='PATCH')return next();
  if(dropEditReplyFor && req.path===`/${dropEditReplyFor}`){
   const json=res.json.bind(res);
   res.json=payload=>{
    if(res.statusCode!==200 || payload.success!==true)return json(payload);
    dropEditReplyFor=undefined;
    res.setHeader('Content-Type','application/json');
    res.setHeader('Content-Length','50000');
    res.flushHeaders();
    res.write('{"success":true,');
    setTimeout(()=>res.destroy(),20);
    return res;
   };
  }
  next();
 });
}
if(homeworkHistory)app.use('/api/v2/classroom-screens/publications',(req,res,next)=>{
 if(req.method==='GET'){
  historyReads++;
  if(nextHistoryBarrier){
   const barrier=nextHistoryBarrier;
   nextHistoryBarrier=null;
   void barrier.then(()=>{if(!res.destroyed)next();});
   return;
  }
 }
 else if(req.method!=='HEAD' && req.method!=='OPTIONS')historyWrites++;
 next();
});
app.use('/api/v2/classroom-screens/feed',(req,res,next)=>{
 feedGets++;
 if(offline)return res.status(503).json({success:false,code:'FIXTURE_OFFLINE'});
 if(delayPrevious && req.query.boardDate===previousDate){
  delayPrevious=false;
  delayedPrevious++;
  setTimeout(()=>{if(!res.destroyed)next();},1500);
  return;
 }
 next();
});
app.use('/api/v2/classroom-screens/session',(_req,res,next)=>{
 if(offline)return res.status(503).json({success:false,code:'FIXTURE_OFFLINE'});
 if(!entryCheck){
  const json=res.json.bind(res);
  res.json=payload=>{
   if(payload.data)delete payload.data.publicationReceiptLookup;
   return json(payload);
  };
 }
 next();
});
app.use('/api/v2/classroom-screens/publication-requests',(req,res,next)=>{
 if(req.method==='GET')receiptReads++;
 if(offline)return res.status(503).json({success:false,code:'FIXTURE_OFFLINE'});
 if(req.method==='GET' && receiptBarrier){
  void receiptBarrier.then(()=>{if(!res.destroyed)next();});
  return;
 }
 next();
});
app.use('/api/v2/classroom-screens/publications',(req,res,next)=>{
 if(req.method!=='POST')return next();
 entryPosts++;
 if(offline)return res.status(503).json({success:false,code:'FIXTURE_OFFLINE'});
 if(loseSubject && req.body?.subjectId===physics.id){
  const json=res.json.bind(res);
  res.json=payload=>{
   if(res.statusCode!==201 || !payload.success)return json(payload);
   loseSubject=false;
   res.setHeader('Content-Type','application/json');
   res.setHeader('Content-Length','50000');
   res.flushHeaders();
   res.write('{"success":true,');
   setTimeout(()=>res.destroy(),20);
   return res;
  };
 }
 next();
});
app.use('/api/v2/catalog',catalog);
app.use('/api/v2/classroom-screens',(req,res,next)=>{
 const selectedBackend=backend;
 const selectedRouter=selectedBackend==='legacy' ? legacyScreens : screens;
 if(legacyScreens && req.method==='GET' && ['/session','/feed'].includes(req.path)){
  const path=req.path, json=res.json.bind(res);
  res.json=payload=>{
   if(res.statusCode===200 && payload?.success===true && payload.data){
    if(selectedBackend==='legacy'){
     if(path==='/session'){
      legacySessions++;
      if(!Object.hasOwn(payload.data,'publicationEditReceiptLookup'))legacySessionsWithoutEditCapability++;
     }else legacyFeeds++;
    }else if(path==='/session'){
     currentSessions++;
     if(payload.data.publicationEditReceiptLookup===true)currentSessionsWithEditCapability++;
    }
   }
   return json(payload);
  };
 }
 return selectedRouter(req,res,next);
});
app.use('/api/v2/publications',publications);
app.post('/__fixture/:op',async(req,res,next)=>{
 if(req.get('X-Fixture-Key')!==control)return res.sendStatus(403);
 try{
  switch(req.params.op){
   case 'offline':offline=true;break;
   case 'online':offline=false;break;
   case 'use-legacy-kv':
   case 'use-current-kv':
    if(!legacyScreens)return res.sendStatus(404);
    backend=req.params.op==='use-legacy-kv' ? 'legacy' : 'current';
    break;
   case 'lose-physics-response':loseSubject=true;break;
   case 'lose-edit-response':
    if(!editSeed)return res.sendStatus(404);
    dropEditReplyFor=editSeed.publicationId;
    break;
   case 'edit-receipt-missing-once':
    if(!editSeed)return res.sendStatus(404);
    missNextEditLookup=true;
    break;
   case 'lose-other-edit-response':
    if(!editSeed)return res.sendStatus(404);
    dropEditReplyFor=editSeed.otherPublicationId;
    break;
   case 'advance-edit-conflict':
    if(!editSeed)return res.sendStatus(404);
    await teacher('PATCH','/'+editSeed.conflictPublicationId,{
     content:editSeed.teacherBody,
     contentJson:{optionalContent:editSeed.teacherOptional,
      preparation:{text:editSeed.teacherBring,date:editSeed.teacherBringDate},submission:'交到讲台。'}
    },editSeed.baseRevision);
    break;
   case 'withdraw-edit-draft-original':
    if(!editSeed)return res.sendStatus(404);
    await teacher('POST','/'+editSeed.draftPublicationId+'/withdraw',{},1);
    break;
   case 'hold-receipt':
    if(!receiptBarrier)receiptBarrier=new Promise(resolve=>{releaseReceipt=resolve;});
    break;
   case 'release-receipt':
    releaseReceipt?.();
    receiptBarrier=releaseReceipt=null;
    break;
   case 'delay-previous':delayPrevious=true;break;
   case 'hold-next-history':
    if(!homeworkHistory||releaseHistory)return res.sendStatus(409);
    nextHistoryBarrier=new Promise(resolve=>{releaseHistory=resolve;});
    break;
   case 'release-history':
    if(!homeworkHistory)return res.sendStatus(404);
    releaseHistory?.();
    nextHistoryBarrier=releaseHistory=null;
    break;
   case 'new':actualNew=await publish('教务处临时提醒','今天放学前请带走桌面的个人物品。\n\n走读生从南门离校。','URGENT',[room.id]);break;
   case 'withdraw':await teacher('POST','/'+actualNew.id+'/withdraw',{},actualNew.revision);break;
    case 'ephemeral': {
     const short=await publish('即将到期的通知','只在失效前显示。','IMPORTANT',[room.id]);
     await prisma.publication.update({where:{id:short.id},data:{expiresAt:new Date(Date.now()+7000)}});
     break;
    }
    case 'revoke':await prisma.classroomScreenBinding.update({where:{id:created.id},data:{isActive:false}});break;
   case 'remove-original-target':{
    if(!expandedBoard)return res.sendStatus(404);
    const removed=await prisma.workspaceSourceClass.deleteMany({where:{workspaceId:group.id,administrativeClassId:room.id}});
    if(removed.count!==1)throw Error('The isolated original course target was not linked exactly once.');
    break;
   }
   case 'stats':break;
   default:return res.sendStatus(404);
  }
  const browser = await prisma.classroomScreenBinding.findUnique({where:{tokenHash:hash(browserToken)}});
  const writes=entryCheck ? await prisma.publication.findMany({where:{creationScreenBindingId:created.id},
   select:{creationRequestId:true,content:true,contentJson:true,boardDate:true,isCertified:true,targets:{select:{workspaceId:true}}}}) : [];
  const originalTargetLinked=expandedBoard
   ? await prisma.workspaceSourceClass.count({where:{workspaceId:group.id,administrativeClassId:room.id}})===1 : undefined;
  const history=homeworkHistory ? {
   reads:historyReads,writes:historyWrites,
   revisions:await prisma.publicationRevision.count({where:{publicationId:historyPublicationId}})
  } : undefined;
  let edit;
  if(editSeed){
   const receipts=await prisma.classroomScreenPublicationEditReceipt.findMany({where:{screenBindingId:created.id},
    select:{clientRequestId:true,originalPublicationId:true,publicationId:true,baseRevision:true,acceptedRevision:true,targetWorkspaceId:true}});
   const publicationIds=[editSeed.publicationId,editSeed.conflictPublicationId,editSeed.otherPublicationId,
    editSeed.draftPublicationId,...receipts.map(row=>row.publicationId)];
   const publications=await prisma.publication.findMany({where:{id:{in:publicationIds}},
    select:{id:true,content:true,revision:true,status:true,contentJson:true,targets:{select:{workspaceId:true}},_count:{select:{revisions:true}}}});
   edit={attempts:editAttempts,lookups:editLookups,receipts,publications};
  }
  res.json({feedGets,delayedPrevious,entryPosts,receiptReads,writes,originalTargetLinked,history,edit,
   backend,legacySessions,legacyFeeds,currentSessions,legacySessionsWithoutEditCapability,currentSessionsWithEditCapability,
   browserBindingIntact:browser?.isActive===true&&browser.deviceFingerprint==='existing-web-browser'});
 }catch(error){next(error)}
});
app.use(errorHandler);
const cert=join(output,'cert.pem');
const server=https.createServer({key:await fs.readFile(join(output,'key.pem')),cert:await fs.readFile(cert)},app);
await new Promise((ok,err)=>{server.once('error',err);server.listen(0,address,ok)});
const origin='https://'+address+':'+server.address().port;
const request=require('node:https').request;
const localCa=await fs.readFile(cert);
function teacher(method,path,body,revision){
 return new Promise((ok,fail)=>{
  const req=request(origin+'/api/v2/publications'+path,{method,ca:localCa,headers:{
   Authorization:'Bearer '+teacherToken,'Content-Type':'application/json',...(revision?{'If-Match':String(revision)}:{})
  }},res=>{
    let raw='';res.setEncoding('utf8');res.on('data',x=>raw+=x);res.on('end',()=>{
      const result=JSON.parse(raw);
      if(res.statusCode>=300||result.success!==true)fail(Error('Publisher '+res.statusCode+' '+result.code+' '+JSON.stringify(result.details ?? result.message)));else ok(result.data);
    });
  });
  req.on('error',fail);req.end(JSON.stringify(body));
 });
}
const publish=(title,content,priority,targetWorkspaceIds)=>teacher('POST','',{type:'NOTICE',status:'PUBLISHED',title,content,priority,targetWorkspaceIds});
const now=Date.now();
try{
 const adminNotice=await publish('教务处 · 明日交周练','明天第一节课前交齐周练。\n\n课代表请按科目交到年级办公室。','IMPORTANT',[room.id]);
 await publish('物理实验器材调整','物理走班 A 组请改到西侧实验室集合。','NORMAL',[group.id]);
 await publish('隔壁班专属通知','不应出现在四班。','URGENT',[other.id]);
 const expired=await publish('这条通知已经到期','不应显示。','NORMAL',[room.id]);
 await prisma.publication.update({where:{id:expired.id},data:{expiresAt:new Date(now-1000)}});
 const future=await publish('这条通知尚未到时间','不应显示。','NORMAL',[room.id]);
 await prisma.publication.update({where:{id:future.id},data:{publishAt:new Date(now+3600000),expiresAt:new Date(now+7200000)}});
 const assignment=(subject,targetWorkspaceIds,boardDate,title,content,contentJson, dueAt)=>teacher('POST','',
  {type:'ASSIGNMENT',status:'PUBLISHED',subjectId:subject.id,targetWorkspaceIds,boardDate,title,content,contentJson,dueAt});
 const longHomework='阅读实验步骤、按要求整理数据并比较三次观测结果。'.repeat(90)+'\n\n物理作业原文结尾。';
 const longNotice='请各位同学核对通知范围并按照班级分组确认携带物品。'.repeat(75)+'\n\n通知原文结尾。';
 const mathAssignment=await assignment(math,[room.id],chinaToday,'行政班数学','练习册第 82 页。',{
  optionalContent:'选做第 9 题。',preparation:{text:'直尺',date:chinaToday},submission:'交到讲台。'
 },new Date(Date.now()+86_400_000).toISOString());
 const historyTitle='走班物理实验';
 const historyOriginal='在表格里记录三次电压测量值。';
 const historyUpdated='在表格里记录五次电压测量值，并标出量程。';
 const physicsAssignment=await assignment(physics,homeworkEdit?[group.id,otherGroup.id]:[group.id],chinaToday,
  homeworkHistory||homeworkEdit?historyTitle:'走班物理长作业',homeworkHistory||homeworkEdit?historyOriginal:longHomework,
  homeworkEdit?{optionalContent:'选做比较两组读数。',preparation:{text:'电压表',date:chinaToday},submission:'交给物理老师。'}:undefined);
 const previousMath=await assignment(math,[room.id],previousDate,'前一日数学','前一天的练习，不能串到今天。');
 if(homeworkEdit){
  const draftOriginal='归纳上一单元的解题步骤。';
  const draftPublication=await assignment(math,[room.id],olderDate,'早两日数学',draftOriginal);
  editSeed={publicationId:physicsAssignment.id,conflictPublicationId:mathAssignment.id,otherCourseId:otherGroup.id,
   otherPublicationId:previousMath.id,otherOriginal:'前一天的练习，不能串到今天。',otherUpdated:'前一天数学补记：订正练习第 4 题。',
   draftPublicationId:draftPublication.id,draftOriginal,
   draftBody:'未发送：在方格纸上画出两种解法。',draftOptional:'选做讲义第 7 题。',draftBring:'方格纸和蓝笔',draftBringDate:chinaToday,
   title:historyTitle,original:historyOriginal,baseRevision:physicsAssignment.revision,
   updated:'只修改 A 组，请核对相邻两次读数。',teacherBody:'网页教师更新后的数学原文。',
   teacherOptional:'选做网页端补充的第 11 题。',teacherBring:'圆规和方格纸',
   teacherBringDate:new Date(Date.parse(chinaToday+'T00:00:00Z')+86_400_000).toISOString().slice(0,10)};
 }
 if(homeworkHistory){
  historyPublicationId=physicsAssignment.id;
  await teacher('PATCH','/'+physicsAssignment.id,{content:historyUpdated,correctionReason:'增加测量次数'},physicsAssignment.revision);
 }
 if(expandedBoard){
  for(const [index,workspace] of extraGroups.entries())
   await assignment(physics,[workspace.id],chinaToday,expandedAssignmentTitle(index),'该走班作业来自真实 PostgreSQL。');
  await publish(expandedUrgentTitle,'请最后一个走班查收本组紧急通知。','URGENT',[extraGroups.at(-1).id]);
 }
 await assignment(math,[other.id],chinaToday,'隔壁班数学','其他班的作业。');
 const forbiddenPhysics=homeworkEdit?physicsAssignment:
  await assignment(physics,[otherGroup.id],chinaToday,'走班 B 组物理','其他走班的作业。');
 await prisma.publication.update({where:{id:adminNotice.id},data:{content:'明天第一节课前交齐周练。\n\n课代表请按科目交到年级办公室。\n\n'+longNotice}});
 const expanded=expandedBoard ? {
  expectedWorkspaceIds:[room.id,group.id,secondCourseTarget.id,...extraGroups.map(workspace=>workspace.id)],
  expectedAssignmentTitles:['行政班数学','走班物理长作业',...extraGroups.map((_,index)=>expandedAssignmentTitle(index))],
  expectedUrgentTitle:expandedUrgentTitle
 } : {};
 const history=homeworkHistory?{publicationId:historyPublicationId,forbiddenId:forbiddenPhysics.id,title:historyTitle,
  original:historyOriginal,updated:historyUpdated}:undefined;
 await fs.writeFile(join(output,'fixture.json'),JSON.stringify({...expanded,history,edit:editSeed,origin,cert:'cert.pem',schoolCode:working.code,loginCode,pin,control,
  browserLoginCode:'WEB-04',today:chinaToday,secondLogin,roomId:room.id,courseId:group.id},null,2),{mode:0o600,flag:'wx'});
  console.log('READY: isolated real KV screen and publisher routes.');
}catch(error){server.close();await prisma.$disconnect();throw error;}
process.on('SIGINT',()=>server.close(()=>prisma.$disconnect()));
