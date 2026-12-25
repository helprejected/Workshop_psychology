// Run with node and playwright-core on NODE_PATH. All requests are intercepted.
const {chromium}=require('playwright-core')
const assert=require('node:assert/strict')
const path=require('node:path')

async function test(browser) {
  const page=await browser.newPage({viewport:{width:1280,height:850}})
  page.setDefaultTimeout(8000)
  const errors=[], messages=[]
  page.on('pageerror',error=>errors.push(error))
  const due=new Date().toLocaleDateString('sv-SE')
  const task={title:'Read chapter five',priority:'High',category:'task',due}
  const attack='<img src=x onerror="window.injected=true">'
  const records=[{id:'1',createdAt:new Date().toISOString(),transcript:attack,items:[task,{...task,title:' READ chapter five. '},
    {title:'Send the photos',category:'request',requester:'Mia',priority:'Medium'},
    {title:'Check the room number',category:'uncertain',priority:'Low'}]}]
  await page.route('**/*',route=>{
    const url=new URL(route.request().url())
    if(url.pathname==='/api/inbox') return route.fulfill({json:records})
    if(url.pathname==='/api/calendar') return route.fulfill({json:{ok:true}})
    if(url.pathname==='/api/feedback') {
      messages.push(route.request().postDataJSON().message)
      return route.fulfill({json:{ok:true}})
    }
    return route.fulfill({path:path.join(__dirname,'..',url.pathname==='/'?'index.html':url.pathname)})
  })
  await page.goto('http://localhost/')
  const click=selector=>page.locator(selector).first().click()
  const cards=page.locator('article')
  await cards.first().waitFor()
  assert.equal(await cards.count(),3)
  if(process.env.EVIDENCE) await page.screenshot({path:path.join(process.env.EVIDENCE,'inbox.png')})
  await click('[data-action=accept]')
  await click('[data-category=request]')
  assert.equal(await cards.count(),1)
  await click('[data-action=reject]')
  await click('[data-category=all]')
  await click('.decisions [data-action=check]')
  await click('#add')
  await page.fill('#task-title','Manual task')
  await click('dialog .dark')
  assert.match(messages.at(-1),/0 to review, 1 accepted, 1 done, 1 rejected/)
  await click('[data-page=week]')
  await page.getByText(task.title).waitFor()
  await click('[data-page=review]')
  await page.getByText('Completed today · 1').waitFor()
  await click('[data-page=history]')
  await click('.history-row')
  assert.equal(await page.locator('.note').textContent(),attack)
  await click('#finish')
  await click('[data-page=tasks]')
  records.push({...records[0],id:'2',items:[records[0].items[2],{title:attack,category:'task',details:attack}]})
  await page.locator('.tile-title').getByText(attack).or(page.getByText(attack,{exact:true})).first().waitFor()
  await page.reload()
  await page.getByText('Inbox up to date').waitFor()
  assert.equal(await cards.count(),3)
  assert.equal(await page.locator('article img').count(),0)
  assert.equal(await page.evaluate(()=>window.injected),undefined)
  await page.getByText('Manual task').waitFor()
  await page.setViewportSize({width:360,height:780})
  assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth))
  if(process.env.EVIDENCE) await page.screenshot({path:path.join(process.env.EVIDENCE,'inbox-mobile.png'),fullPage:true})
  assert.deepEqual(errors,[])
  console.log('Inbox browser checks passed')
}
chromium.launch({channel:'msedge'}).then(async browser=>{try{await test(browser)}finally{await browser.close()}}).catch(error=>{console.error(error);process.exitCode=1})
