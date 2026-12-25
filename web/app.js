const $ = s => document.querySelector(s)
const icon = name => `<svg aria-hidden="true"><use href="assets/icons.svg#${name}"/></svg>`
const esc = text => String(text).replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;')
const id = () => crypto.randomUUID()
const priorities = ['high', 'medium', 'low']
const titleCase = s => s[0].toUpperCase() + s.slice(1)
const modal = $('#dialog'), menu = $('#menu'), toast = $('#toast')
document.querySelectorAll('[data-icon]').forEach(el => el.outerHTML = icon(el.dataset.icon))

const storageKey = 'murmur-v2'
const state = {tasks:[], notes:[], imported:[], reviewTime:'20:00', cooldown:7}
try {
  const previous = JSON.parse(localStorage.getItem(storageKey))
  if (Array.isArray(previous?.tasks) && Array.isArray(previous.notes)) Object.assign(state,previous)
} catch { notifyStorageError() }
function notifyStorageError() { toast.textContent='Browser storage unavailable.'; toast.hidden=false }
let timer, anchor, showDone=false, filter='all', weekOffset=0
const categories = {task:'Academic / Work', request:'Request', uncertain:'Uncertain'}
const category = value => Object.hasOwn(categories,value) ? value : 'uncertain'
const localDay = date => [date.getFullYear(),String(date.getMonth()+1).padStart(2,'0'),String(date.getDate()).padStart(2,'0')].join('-')
function dayFromNow(offset) {
  const date = new Date()
  date.setDate(date.getDate()+offset)
  return localDay(date)
}
const shortDate = day => new Date(day+'T12:00:00').toLocaleDateString('en-US',{weekday:'short',month:'short',day:'numeric'})
const getNote = key => state.notes.find(n => n.id === key)
const getTask = key => state.tasks.find(t => t.id === key)

function save() {
  render()
  try { localStorage.setItem(storageKey, JSON.stringify(state)) }
  catch { notify('Storage full. Changes will be lost when you close this tab.') }
  publishCalendar()
}
function notify(message, action, fn) {
  clearTimeout(timer)
  toast.textContent = message
  if (action) {
    const button = document.createElement('button')
    button.textContent = action
    button.onclick = () => { toast.hidden = true; fn() }
    toast.append(button)
  }
  toast.hidden = false
  timer = setTimeout(() => toast.hidden = true, 5200)
}
function when(ms) {
  const date = new Date(ms), now = new Date(), yesterday = new Date()
  yesterday.setDate(now.getDate()-1)
  const day = now.toDateString() === date.toDateString() ? 'Today' : yesterday.toDateString() === date.toDateString() ? 'Yesterday' : date.toLocaleDateString('en-US',{month:'short',day:'numeric'})
  return `${day}, ${date.toLocaleTimeString('en-US',{hour:'numeric',minute:'2-digit'})}`
}
function urgency(due) {
  if (!due || localDay(new Date(due+'T12:00:00'))!==due) return 'undated'
  const today = dayFromNow(0)
  if (due < today) return 'overdue'
  if (due === today) return 'today'
  return due <= dayFromNow(2) ? 'soon' : 'later'
}
const marker = priority => `<svg class="marker" aria-hidden="true"><use href="assets/priority.svg#${priority}"/></svg>`
const priorityOf = value => priorities.includes(value) ? value : 'medium'
function badge(value) {
  const priority = priorityOf(value)
  return `<span class="priority ${priority}">${marker(priority)}${titleCase(priority)}</span>`
}
function taskRow(t) {
  const note = getNote(t.note)
  const stage = urgency(t.due), priority = priorityOf(t.priority)
  const label = `Priority: ${titleCase(priority)} — change priority`
  const source = note ? `<button class="source tile-source" data-action="note">${icon(note.file?'FileAudio2':'Mic')}<span>${esc(note.name)}</span></button>` : `<span class="source tile-source">${icon('Pencil')}Manual</span>`
  return `<article class="task-tile ${category(t.category??'task')} ${t.done?'done':''}" data-key="${esc(t.id)}" data-wear="${stage}">
    <div class="tile-top">
      ${t.pending?'':`<button class="check" role="checkbox" aria-checked="${!!t.done}" aria-label="${esc(t.title)}" data-action="check">${icon('Check')}</button>`}
      <span class="kind">${categories[category(t.category??'task')]}</span>
      <button class="icon-button" data-action="priority" aria-label="${label}" title="${label}" aria-expanded="false">${marker(priority)}</button>
    </div>
    <button class="title tile-title" data-action="edit" title="${esc(t.title)}">${esc(t.title)}</button>
    ${t.requester?`<p>From ${esc(t.requester)}</p>`:''}
    ${t.details?`<p dir="auto">${esc(t.details)}</p>`:''}
    <div class="tile-bottom">
      <strong class="${stage}">${stage==='undated'?'No date':`Due ${shortDate(t.due)}`}</strong>
      ${source}
      <button class="icon-button more tile-more" aria-label="Task options" data-action="more">${icon('Ellipsis')}</button>
    </div>
    ${t.pending?`<div class="decisions"><button class="button dark" data-action="accept">Accept</button><button class="text-button" data-action="reject">Reject</button><button class="button secondary" data-action="check">Done</button></div>`:''}
  </article>`
}
function noteRow(n) {
  const total = state.tasks.filter(t => t.note === n.id).length
  return `<button class="row history-row" data-action="view" data-key="${esc(n.id)}">
    <span class="capture-icon">${icon(n.file?'FileAudio2':'Mic')}</span>
    <div class="copy"><span class="title">${esc(n.name)}</span><p dir="auto">${esc(n.text)}</p>
    <div class="meta">${when(n.time)} · ${n.sample?'Sample note':'Note'}</div></div>
    <span class="capture-stats">${total} task${total===1?'':'s'}${icon('ChevronRight')}</span></button>`
}
function empty(symbol,title,text) {
  return `<div class="empty">${icon(symbol)}<h3>${title}</h3><p>${text}</p></div>`
}

const byPriority = (a,b) => priorities.indexOf(a.priority)-priorities.indexOf(b.priority) || b.time-a.time
const grid = items => `<div class="task-grid">${items.map(taskRow).join('')}</div>`
const group = (label,items) => `<h3 class="group">${label} · ${items.length}</h3>${items.length?grid(items):''}`
function weekTask(t) {
  const priority = priorityOf(t.priority)
  return `<button data-key="${esc(t.id)}" data-action="edit" data-wear="${urgency(t.due)}" title="Priority: ${titleCase(priority)}">
    <span>${t.pending?'Review: ':''}${esc(t.title)}</span>
    ${priority==='high'?marker(priority):''}
  </button>`
}
function calendar(items) {
  const start = weekOffset*7 - (new Date().getDay()+6)%7
  const today = dayFromNow(0)
  const days = Array.from({length:7},(_,i)=>{
    const day = dayFromNow(start+i)
    const tasks = items.filter(t=>t.due===day)
    const depth = Math.min(8,tasks.length), load = Math.min(5,depth)
    const stack = depth ? `<span class="paper-stack" aria-hidden="true">${'<i></i>'.repeat(depth)}</span>` : ''
    const status = day===today ? 'today' : load && day<today ? 'overdue' : ''
    return `<section class="${status}" data-load="${load}" style="--depth:${depth}"><strong>${shortDate(day)}</strong>${tasks.map(weekTask).join('')}${stack}</section>`
  })
  return `<div class="split"><button class="icon-button" aria-label="Previous week" data-action="prev">←</button><button data-action="today">This week</button><button class="icon-button" aria-label="Next week" data-action="next">→</button></div>
    <div class="week">${days.join('')}</div>`
}
function render() {
  if (anchor) closeMenu()
  const headings = {tasks:'My tasks',history:'Capture history',week:'Weekly calendar',review:'Daily review'}
  const page = Object.hasOwn(headings,location.hash.slice(1)) ? location.hash.slice(1) : 'tasks'
  const history = page==='history', review = page==='review'
  document.querySelectorAll('nav a').forEach(a => a.dataset.page === page ? a.setAttribute('aria-current','page') : a.removeAttribute('aria-current'))
  $('.hero').hidden = page!=='tasks'
  $('#tools').hidden = history || review
  $('#filters').hidden = history || review
  document.querySelectorAll('[data-category]').forEach(b=>b.setAttribute('aria-pressed',b.dataset.category===filter))
  const tasks = state.tasks.filter(t=>!t.rejectedAt && (review || filter==='all' || (t.category??'task')===filter)).sort(byPriority)
  const active = tasks.filter(t=>!t.done), done = tasks.filter(t=>t.done)
  const pending = active.filter(t=>t.pending), accepted = active.filter(t=>!t.pending)
  $('#heading').textContent = headings[page]
  $('#count').hidden = review || page==='week'
  $('#count').textContent = history ? state.notes.length : active.length
  const list = $('#list')
  if(history) list.innerHTML = state.notes.length ? `<div class="tasks">${state.notes.map(noteRow).join('')}</div>` : empty('AudioLines','No notes yet','Notes from your desktop buddy will appear here.')
  else if(page==='week') list.innerHTML = calendar(active)
  else if(review) list.innerHTML = `<p>${shortDate(dayFromNow(0))} · Daily review at ${esc(state.reviewTime)}</p>` +
    group('Due tomorrow',active.filter(t=>t.due===dayFromNow(1))) + group('Uncertain',pending.filter(t=>t.category==='uncertain')) +
    group('Awaiting review',pending.filter(t=>t.category!=='uncertain')) + group('Accepted',accepted) + group('Completed today',done.filter(t=>t.completedAt && localDay(new Date(t.completedAt))===dayFromNow(0)))
  else {
    $('#heading').textContent=pending.length?'To review':'My tasks'
    $('#count').textContent=pending.length || accepted.length
    const completed = `<button class="completed" data-action="done" aria-expanded="${showDone}">${icon(showDone?'ChevronDown':'ChevronRight')}Completed <span>${done.length}</span></button>`
    list.innerHTML = (pending.length ? grid(pending)+(accepted.length?group('My tasks',accepted):'') : accepted.length ? grid(accepted) : empty('CheckCheck','All caught up',filter==='all'?'Add a task or leave a voice note with your desktop buddy.':'No open tasks in this category.')) + (done.length ? completed : '') + (showDone ? grid(done) : '')
  }
  updateReview()
}
$('#filters').onclick=e=>{if(e.target.dataset.category){filter=e.target.dataset.category;render()}}
function closeMenu() {
  menu.hidden = true
  anchor?.setAttribute('aria-expanded','false')
  anchor = null
}
function popup(button, items) {
  if (anchor === button) return closeMenu()
  closeMenu()
  anchor = button
  button.setAttribute('aria-expanded','true')
  menu.replaceChildren()
  for (const [label,action,cls] of items) {
    const option = document.createElement('button')
    option.innerHTML = label
    option.className = cls ?? ''
    option.onclick = () => {closeMenu(); action()}
    menu.append(option)
  }
  menu.hidden = false
  const rect = button.getBoundingClientRect()
  menu.style.left = Math.max(10,rect.right-menu.offsetWidth)+'px'
  menu.style.top = (rect.bottom+menu.offsetHeight+12 < innerHeight ? rect.bottom+6 : rect.top-menu.offsetHeight-6)+'px'
  menu.firstElementChild.focus({preventScroll:true})
}
document.addEventListener('pointerdown',e => {if (!menu.contains(e.target) && !anchor?.contains(e.target)) closeMenu()})
window.addEventListener('keydown',e => {if (e.key==='Escape' && anchor) {anchor.focus();closeMenu()}})
window.addEventListener('resize',closeMenu)
window.addEventListener('hashchange',render)

function dialog(title,body,onClose=()=>modal.close()) {
  toast.hidden = true
  closeMenu()
  modal.innerHTML = `<div class="dialog-head"><h2 id="dialog-title">${esc(title)}</h2><button aria-label="Close" class="icon-button" id="close">${icon('X')}</button></div>${body}`
  $('#close').onclick = onClose
  modal.oncancel = e => {e.preventDefault();onClose()}
  modal.onclick = e => {if(e.target===modal) {
    const r=modal.getBoundingClientRect()
    if(e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom) onClose()
  }}
  if(!modal.open) modal.showModal()
  modal.scrollTop=0
}
function editTask(task, noteId) {
  const back = () => noteId ? viewNote(getNote(noteId)) : modal.close()
  dialog(task?'Edit task':'Add task',`<form>
    <label for="task-title">Task</label><input id="task-title" dir="auto" placeholder="What do you need to do?" required maxlength="500" autocomplete="off">
    <label for="importance">Priority</label><select id="importance">${priorities.map(p=>`<option value="${p}">${titleCase(p)}</option>`).join('')}</select>
    <label for="kind">Category</label><select id="kind">${Object.entries(categories).map(([key,label])=>`<option value="${key}">${label}</option>`).join('')}</select>
    <label for="requester">Requested by</label><input id="requester">
    <label for="due">Due date</label><input id="due" type="date">
    <label for="details">Details</label><textarea id="details"></textarea>
    <div class="dialog-actions">${task?'<button type="button" class="danger text-button left" id="delete">Delete</button>':''}<button class="button secondary" type="button" id="cancel">Cancel</button><button class="button dark">${task?'Save changes':'Add task'}</button></div></form>`,back)
  const input=$('#task-title')
  input.value=task?.title ?? ''
  input.focus()
  $('#importance').value=task?.priority ?? 'medium'
  $('#kind').value=task?.category ?? (filter==='all'?'task':filter)
  for(const field of ['requester','due','details']) $('#'+field).value=task?.[field] ?? ''
  $('#cancel').onclick=back
  if(task) $('#delete').onclick=()=>{modal.close();removeTask(task)}
  $('dialog form').onsubmit=e=>{
    e.preventDefault()
    if(!input.value.trim()) return input.focus()
    const changes={title:input.value.trim(),priority:$('#importance').value,category:$('#kind').value,requester:$('#requester').value.trim(),due:$('#due').value,details:$('#details').value.trim()}
    if(task) Object.assign(task,changes)
    else state.tasks.unshift({...changes,id:id(),time:Date.now(),note:noteId})
    save();back()
  }
}
function removeTask(t) {
  const index = state.tasks.indexOf(t)
  state.tasks.splice(index,1);save()
  notify('Task deleted','Undo',()=>{state.tasks.splice(index,0,t);save()})
}
$('#add').onclick=()=>editTask()
$('#list').onclick=e=>{
  const b=e.target.closest('[data-action]')
  if(!b) return
  const key=b.closest('[data-key]')?.dataset.key, t=getTask(key)
  switch(b.dataset.action) {
    case 'view': return viewNote(getNote(key))
    case 'done': showDone=!showDone;render();break
    case 'note': return viewNote(getNote(t.note))
    case 'prev': weekOffset--; return render()
    case 'next': weekOffset++; return render()
    case 'today': weekOffset=0; return render()
    case 'accept': case 'reject': case 'check': return decide(t,b.dataset.action)
    case 'edit': return editTask(t)
    case 'priority': return popup(b,priorities.map(p=>[badge(p)+(p===t.priority?icon('Check'):''),()=>{t.priority=p;save()}]))
    case 'more': return popup(b,[[icon('Pencil')+'Edit task',()=>editTask(t)],...(getNote(t.note)?[[icon('FileText')+'Transcript',()=>viewNote(getNote(t.note))]]:[]),[icon('Trash2')+'Delete',()=>removeTask(t),'danger']])
  }
}

function viewNote(n) {
  const tasks = state.tasks.filter(t=>t.note===n.id)
  dialog(n.name, `<div class="detail-meta">${when(n.time)}<b></b>${n.sample?'Sample note':'Note'}</div>
    <div class="note" dir="auto">${esc(n.text)}</div>
    <h3>Tasks (${tasks.length})</h3>
    ${tasks.map(t=>`<button class="extracted" data-id="${esc(t.id)}"><span dir="auto">${t.rejectedAt?'Rejected · ':t.done?'✓ ':t.pending?'To review · ':''}${esc(t.title)}</span>${badge(t.priority)}</button>`).join('') || '<p>No tasks here. You can add one from this note.</p>'}
    <div class="dialog-actions"><button id="remove" class="text-button danger left">Delete note</button><button id="from-note" class="button secondary">${icon('Plus')}Add task</button><button class="button dark" id="finish">Done</button></div>`)
  modal.querySelectorAll('[data-id]').forEach(b=>b.onclick=()=>editTask(getTask(b.dataset.id),n.id))
  $('#from-note').onclick=()=>editTask(null,n.id)
  $('#finish').onclick=()=>modal.close()
  $('#remove').onclick=()=>{
    state.notes=state.notes.filter(x=>x!==n);save();modal.close()
    notify('Note removed. Tasks kept.','Undo',()=>{state.notes.push(n);state.notes.sort((a,b)=>b.time-a.time);save()})
  }
}

function feedback() {
  const open=state.tasks.filter(t=>!t.rejectedAt && !t.done)
  const pending=open.filter(t=>t.pending).length
  const message=`${pending} to review, ${open.length-pending} accepted, ${state.tasks.filter(t=>t.done).length} done, ${state.tasks.filter(t=>t.rejectedAt).length} rejected.`
  fetch('/api/feedback',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({message})}).catch(()=>{})
}
function decide(t,action) {
  const before={pending:t.pending,done:t.done,completedAt:t.completedAt,rejectedAt:t.rejectedAt}
  t.pending=false
  if(action==='reject') t.rejectedAt=Date.now()
  if(action==='check') {
    t.done=!t.done
    t.completedAt=t.done?Date.now():null
  }
  save();feedback()
  notify(action==='reject'?'Suggestion rejected':action==='accept'?'Task accepted':t.done?'Task completed':'Task reopened','Undo',()=>{Object.assign(t,before);save();feedback()})
}

$('#settings').onclick=()=>{
  const samples=[...state.tasks,...state.notes].some(x=>x.sample)
  dialog('Settings',`<form>
    <label for="review-time">Daily review time</label><input id="review-time" type="time" required>
    <label for="cooldown">Hide repeated rejections for (days)</label><input id="cooldown" type="number" min="0" max="365" required>
    <div class="setting"><p>Tasks and review settings stay in this browser. Use the desktop buddy for voice capture.</p></div>
    ${samples?'<button type="button" class="text-button" id="clear">Remove sample data</button>':''}
    <div class="dialog-actions"><button class="button dark">Save changes</button></div></form>`)
  $('#review-time').value=state.reviewTime
  $('#cooldown').value=state.cooldown
  $('dialog form').onsubmit=e=>{
    e.preventDefault()
    state.reviewTime=$('#review-time').value
    state.cooldown=Number($('#cooldown').value)
    modal.close();save()
  }
  if(samples) $('#clear').onclick=()=>{
    for(const key of ['tasks','notes']) state[key]=state[key].filter(x=>!x.sample)
    modal.close();save()
  }
}
let displayedDay=dayFromNow(0)
function updateReview() {
  const now=new Date()
  const ready=now.toTimeString().slice(0,5)>=state.reviewTime
  $('#ready').hidden=!ready || location.hash==='#review'
  if(displayedDay!==localDay(now)) {displayedDay=localDay(now);render()}
}

const text=value=>typeof value==='string'?value.trim():''
const normalized=value=>text(value).normalize('NFKC').toLowerCase().replace(/\s+/g,' ').replace(/[.!?。！？]+$/u,'')
const fingerprint=t=>JSON.stringify([normalized(t.title),normalized(t.requester),t.due||''])
function importInbox(records) {
  const imported=new Set(state.imported)
  const known=new Set(state.tasks.filter(t=>!t.rejectedAt || Date.now()-t.rejectedAt<state.cooldown*86400000).map(fingerprint))
  for(const record of records) {
    const key=text(record?.id)
    if(!key || imported.has(key) || !Array.isArray(record.items)) continue
    const note={id:id(),name:'Voice note',time:Date.parse(record.createdAt)||Date.now(),text:text(record.transcript)}
    state.notes.push(note)
    imported.add(key)
    for(const item of record.items) {
      if(!text(item?.title)) continue
      const priority=text(item.priority).toLowerCase(), due=text(item.due)
      const task={id:id(),note:note.id,time:note.time,title:text(item.title),pending:true,
        priority:priorities.includes(priority)?priority:'medium',category:category(text(item.category)),
        due:/^\d{4}-\d\d-\d\d$/.test(due) && localDay(new Date(due+'T12:00:00'))===due?due:'',
        requester:text(item.requester),details:text(item.details)}
      const hash=fingerprint(task)
      if(known.has(hash)) continue
      known.add(hash)
      state.tasks.push(task)
    }
  }
  if(imported.size!==state.imported.length) {
    state.imported=[...imported]
    state.notes.sort((a,b)=>b.time-a.time)
    save()
  }
}
let calendarTimer
function calendarPayload() {
  const dueOf = t => {
    const due=text(t.due)
    return /^\d{4}-\d\d-\d\d$/.test(due) && localDay(new Date(due+'T12:00:00'))===due ? due : ''
  }
  return state.tasks
    .filter(t=>!t.pending && !t.done && !t.rejectedAt)
    .map(t=>{
      const title=text(t.title).slice(0,200)
      return {payload:{
        title,
        due:dueOf(t),
        priority:priorities.includes(t.priority)?t.priority:'medium',
        category:category(t.category),
        details:text(t.details).slice(0,600),
        requester:text(t.requester).slice(0,160),
      }, time:Number(t.time)||0}
    })
    .filter(x=>x.payload.title)
    .sort((a,b)=>a.payload.due&&b.payload.due?a.payload.due.localeCompare(b.payload.due)
      : a.payload.due?-1
      : b.payload.due?1
      : (b.time-a.time)
        || priorities.indexOf(a.payload.priority)-priorities.indexOf(b.payload.priority)
        || a.payload.title.localeCompare(b.payload.title))
    .map(x=>x.payload)
}
function publishCalendar() {
  clearTimeout(calendarTimer)
  calendarTimer=setTimeout(()=>{
    // Local buddy bridge: failures stay silent so dashboard behavior is unchanged.
    fetch('/api/calendar',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({tasks:calendarPayload()})}).catch(()=>{})
  },250)
}
async function poll() {
  try {
    const response=await fetch('/api/inbox',{cache:'no-store',signal:AbortSignal.timeout(10000)})
    if(!response.ok) throw Error()
    const records=await response.json()
    if(!Array.isArray(records)) throw Error()
    importInbox(records)
    $('#sync').textContent='Inbox up to date'
  } catch { $('#sync').textContent='Inbox offline · Retrying automatically' }
  setTimeout(poll,5000)
}
render()
publishCalendar()
setInterval(updateReview,15000)
poll()
