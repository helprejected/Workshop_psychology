// Run with playwright-core on NODE_PATH; set EVIDENCE to save dashboard screenshots.
const {chromium} = require('playwright-core')
const assert = require('node:assert/strict')
const path = require('node:path')

async function test(browser) {
  const page = await browser.newPage({viewport:{width:1440,height:960},colorScheme:'light',timezoneId:'America/Los_Angeles'})
  page.setDefaultTimeout(6000)
  // Wednesday evening locally, already Thursday in UTC.
  await page.clock.setFixedTime(new Date('2026-08-13T01:00:00Z'))
  const tasks = [
    ['Finish history essay','high','12','today'],
    ['Plan study group','high','15','later'],
    ['Send lab notes to Mia','medium','11','overdue','request'],
    ['Check the quiz date','medium','14','soon','uncertain'],
    ['Return library books','low','13','soon'],
    ['Organize class notes','low','','undated'],
  ]
  await page.addInitScript(rows=>{
    const tasks = rows.map(([title,priority,day,,category='task'],i)=>({id:String(i),time:100-i,title,priority,category,due:day?'2026-08-'+day:''}))
    localStorage.setItem('murmur-v2',JSON.stringify({tasks,notes:[]}))
  },tasks)
  await page.route('**/*',route=>{
    const {pathname} = new URL(route.request().url())
    if(pathname.startsWith('/api/')) return route.fulfill({json:pathname==='/api/inbox'?[]:{ok:true}})
    return route.fulfill({path:path.join(__dirname,'..',pathname==='/'?'index.html':pathname)})
  })
  await page.goto('http://localhost/')
  await page.getByText('Inbox up to date').waitFor()
  const shot = async name=>{
    if(process.env.EVIDENCE) await page.screenshot({path:path.join(process.env.EVIDENCE,name+'.png'),fullPage:true,animations:'disabled'})
  }
  const card = i=>page.locator(`article[data-key="${i}"]`)
  for(const [i,[,priority,,stage]] of tasks.entries()) {
    assert.equal(await card(i).getAttribute('data-wear'),stage)
    const label = `Priority: ${priority[0].toUpperCase()+priority.slice(1)} — change priority`
    const control = card(i).getByRole('button',{name:label,exact:true})
    assert.equal(await control.getAttribute('title'),label)
    assert.equal(await control.locator('.marker use').getAttribute('href'),'assets/priority.svg#'+priority)
  }
  await shot('dashboard-light')
  await page.click('#theme')
  await shot('dashboard-dark')
  for(const theme of ['dark','light']) {
    for(const width of [1440,1024,761,640,521,390,320]) {
      await page.setViewportSize({width,height:900})
      assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth && [...document.querySelectorAll('.tile-bottom')].every(el=>{
        const [due,source,options] = [...el.children].map(c=>c.getBoundingClientRect())
        const article = el.closest('article')
        const edge = article.getBoundingClientRect().right-parseFloat(getComputedStyle(article,'::after').backgroundSize)
        return due.bottom<=source.top && source.right<=options.left && options.right<=edge && due.right<=edge
      })),`${width} ${theme}`)
      if(width===320) await shot('mobile-'+theme)
    }
    if(theme==='dark') await page.click('#theme')
  }
  await page.setViewportSize({width:1440,height:960})
  await page.click('[data-page=week]')
  await page.locator('.week').waitFor()
  for(const [i,[,priority,day,stage]] of tasks.entries()) {
    if(!day) continue
    const entry = page.locator(`.week button[data-key="${i}"]`)
    assert.equal(await entry.getAttribute('data-wear'),stage)
    assert.equal(await entry.locator('.marker').count(),priority==='high'?1:0)
  }
  await shot('week')
  await page.click('[data-page=tasks]')
  const marker = card(0).getByRole('button',{name:'Priority: High — change priority'})
  await marker.hover()
  await shot('hover-priority')
  await marker.press('Enter')
  const medium = page.locator('#menu button').filter({hasText:'Medium'})
  await medium.hover()
  await shot('hover-menu')
  await medium.click()
  await card(0).getByRole('button',{name:'Priority: Medium — change priority'}).waitFor()
  await card(0).locator('.tile-title').click()
  assert.equal(await page.inputValue('#importance'),'medium')
  await shot('edit')
  await page.click('#cancel')
  await page.click('#add')
  await shot('add')
  await page.click('#cancel')
  await page.close()
  console.log('Worn paper browser checks passed')
}
chromium.launch({channel:'msedge'}).then(async browser=>{try{await test(browser)}finally{await browser.close()}}).catch(error=>{console.error(error);process.exitCode=1})
