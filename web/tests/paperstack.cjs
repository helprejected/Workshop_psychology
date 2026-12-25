// Run with playwright-core on NODE_PATH. EVIDENCE optionally saves all four views.
const {chromium} = require('playwright-core')
const assert = require('node:assert/strict')
const path = require('node:path')

const days = [[], ['Send lab notes to Mia'], ['Finish history essay','Call Sam'],
  ['Book art studio','Check quiz date','Buy pencils'],
  ['Send final draft','Print camp photos','Reserve books','Pack lunch','Water basil','Email Joe'],
  ['Plan study group','Pick up photos','Buy milk','Post letters'],
  ['Return books','Print map','Clean desk','Sort notes','Call Kim']]

async function test(browser) {
  const page = await browser.newPage({colorScheme:'light',timezoneId:'America/Los_Angeles',reducedMotion:'reduce'})
  page.setDefaultTimeout(6000)
  await page.clock.setFixedTime(new Date('2026-10-07T19:00:00Z'))
  await page.route('**/*',route=>{
    const {pathname} = new URL(route.request().url())
    if(pathname.startsWith('/api/')) return route.fulfill({json:pathname==='/api/inbox'?[]:{ok:true}})
    return route.fulfill({path:path.join(__dirname,'..',pathname==='/'?'index.html':pathname)})
  })
  await page.addInitScript(days=>{
    if(location.search==='?busy') days[4].push('Extra meeting','Team check-in','Write minutes')
    const tasks = days.flatMap((titles,day)=>titles.map((title,i)=>({
      id:`${day}-${i}`,title,time:100-i,due:`2026-10-${String(5+day).padStart(2,'0')}`,
      priority:!i && day%2===0?'high':'medium',category:day===1?'request':i===1?'uncertain':'task',
    })))
    localStorage.setItem('murmur-v2',JSON.stringify({tasks,notes:[]}))
  },days)
  await page.goto('http://localhost/#week')
  await page.getByText('Inbox up to date').waitFor({state:'attached'})
  const blocks = page.locator('.week section')
  async function check(expected) {
    const actual = await blocks.evaluateAll(nodes=>nodes.map(el=>[
      el.firstElementChild.tagName,el.querySelectorAll('button[data-action=edit]').length,
      Number(el.dataset.load),el.querySelectorAll('.paper-stack').length,
      el.querySelectorAll('.paper-stack[aria-hidden=true] i').length,
    ]))
    assert.deepEqual(actual,expected.map(n=>['STRONG',n,Math.min(n,5),Number(n>0),Math.min(n,8)]))
    const aligned = await blocks.evaluateAll(nodes=>{
      const grid = document.querySelector('.week').getBoundingClientRect()
      return nodes.every((day,i)=>{
        const stack = day.querySelector('.paper-stack')
        if(!stack) return true
        const bounds = stack.getBoundingClientRect()
        const extra = stack.childElementCount===1 && document.documentElement.dataset.theme==='light'?2:0
        const height = stack.childElementCount*(innerWidth>900?5:4)+extra
        return bounds.height===height && bounds.top===day.getBoundingClientRect().bottom && bounds.bottom<=grid.bottom &&
          (innerWidth>900 || !nodes[i+1] || bounds.bottom<nodes[i+1].getBoundingClientRect().top)
      })
    })
    assert.ok(aligned,'stack height, placement and grid clearance')
  }
  for(const theme of ['light','dark']) {
    if(theme==='dark') await page.click('#theme')
    for(const width of [1366,390]) {
      await page.setViewportSize({width,height:900})
      await page.mouse.move(0,0)
      await check(days.map(day=>day.length))
      const result = await blocks.evaluateAll(nodes=>{
        const rgb = value=>value.match(/[\d.]+/g).map(Number)
        function luminance(color) {
          const [r,g,b] = rgb(color).map(v=>v<=10?v/3294.6:((v/255+.055)/1.055)**2.4)
          return .2126*r+.7152*g+.0722*b
        }
        function contrast(fg,bg) {
          const a=luminance(fg), b=luminance(bg)
          return (Math.max(a,b)+.05)/(Math.min(a,b)+.05)
        }
        const ratios = [], colors = [], errors = []
        nodes.forEach(day=>{
          const box = day.getBoundingClientRect(), style = getComputedStyle(day)
          ratios.push(contrast(getComputedStyle(day.firstElementChild).color,style.backgroundColor))
          colors.push(style.backgroundColor)
          for(const button of day.querySelectorAll('button')) {
            const paper = getComputedStyle(button,'::after')
            ratios.push(contrast(getComputedStyle(button).color,paper.backgroundColor))
            if(button.getBoundingClientRect().bottom>box.bottom) errors.push('clipped task')
          }
        })
        return {errors,overflow:document.documentElement.scrollWidth-innerWidth,contrast:Math.min(...ratios),colors}
      })
      assert.deepEqual(result.errors,[])
      assert.equal(result.overflow,0)
      assert.equal(new Set(result.colors).size,6)
      assert.equal(result.colors[4],result.colors[6])
      assert.ok(result.contrast>=4.5,`Contrast: ${result.contrast}`)
      console.log(`${theme} ${width}: min date/task contrast ${result.contrast.toFixed(2)}:1, no overflow or overlap`)
      const name = width===1366?'desktop':'mobile'
      if(process.env.EVIDENCE) await page.screenshot({path:path.join(process.env.EVIDENCE,`${name}-${theme}.png`),fullPage:true,animations:'disabled'})
    }
  }
  await page.click('[data-category=request]')
  await check([0,1,0,0,0,0,0])
  await page.click('.week button')
  assert.equal(await page.inputValue('#task-title'),days[1][0])
  await page.fill('#due','2026-10-07')
  await page.click('dialog .dark')
  await check([0,0,1,0,0,0,0])
  await page.click('[data-action=next]')
  await check(Array(7).fill(0))
  await page.click('[data-action=prev]')
  await page.click('[data-category=all]')
  await check([0,0,3,3,6,4,5])
  await page.goto('http://localhost/?busy#week')
  for(const width of [390,1366]) {
    await page.setViewportSize({width,height:900})
    await check([0,1,2,3,9,4,5])
  }
  await page.close()
}
chromium.launch({channel:'msedge'}).then(async browser=>{try{await test(browser)}finally{await browser.close()}}).catch(error=>{console.error(error);process.exitCode=1})
