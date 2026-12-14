'use strict';

const $ = id => document.getElementById(id);
const fresh = () => ({sect:'cloud-spirit', side_job:null, init_phase:1, lin_xiaoyue:false,
  current_first_exchange:true, exchange_chances:1, priority_mode:'none', out_card:null,
  hand_cards:[], target_cards:[], events:[]});
const storageKey = 'yixian.exchange.session.v1';
const decks = {sect:'门派', side:'副职', generated:'生成'};
const actions = {exchange:'记录换牌', draw:'记录发牌 / 抽牌', breakthrough:'记录突破',
  seal:'封印', sever_phase:'斩断', switch_side_job:'换副职'};
let catalog, state = fresh(), result, tab = 'exchange', operation = 'seal', busy = false;
let timer, previewVersion = 0;
const pct = n => n > 0 && n < 0.0001 ? '<0.01%' : (n * 100).toFixed(2) + '%';
const phaseName = n => catalog.phase_labels[n - 1] || (n === 6 ? '返虚期' : '—');
const groupName = (list, id) => list.find(item => item.id === id)?.label || '无副职';

function node(tag, text, className) {
  const item = document.createElement(tag);
  if (text !== undefined) item.textContent = text;
  if (className) item.className = className;
  return item;
}
function toast(message) {
  $('toast').textContent = message;
  $('toast').hidden = false;
  clearTimeout(timer);
  timer = setTimeout(() => $('toast').hidden = true, 5000);
}
function options(select, items, chosen = '') {
  select.replaceChildren(...items.map(([value, label]) => new Option(label, value)));
  if (items.some(([value]) => String(value) === String(chosen))) select.value = chosen;
}
function button(label, fn, cls) {
  const b = node('button', label, cls);
  b.onclick = fn;
  return b;
}
async function request(payload) {
  const response = await fetch('/api/predict', {method:'POST', headers:{'Content-Type':'application/json'},
    body:JSON.stringify(payload)});
  const data = await response.json();
  if (!response.ok) throw new Error(data.error || '预测请求失败');
  return data;
}
async function apply(next, useReplayChances = false) {
  if (busy) return;
  busy = true;
  $('status').textContent = '正在计算…';
  document.querySelector('main').inert = true;
  try {
    let prediction = await request(next);
    if (useReplayChances && next.exchange_chances !== prediction.state_summary.replay_exchange_chances) {
      next.exchange_chances = prediction.state_summary.replay_exchange_chances;
      prediction = await request(next);
    }
    state = next;
    result = prediction;
    try { localStorage.setItem(storageKey, JSON.stringify(state)); } catch {}
  } catch (err) { toast(err.message); }
  finally {
    busy = false;
    document.querySelector('main').inert = false;
    if (result) render();
    else $('status').textContent = '读取失败';
  }
}
function change(key, value) { return apply({...state, [key]:value}); }
function cardOptions() {
  const s = result.state_summary;
  const names = new Map();
  for (const row of result.card_probs) {
    if (row.deck === 'generated') continue;
    const group = row.deck === 'sect' ? catalog.sects.find(v => v.id === s.sect)
      : catalog.side_jobs.find(v => v.id === s.side_job);
    if (group?.cards.some(c => c.name === row.name && c.phase <= s.phase))
      names.set(row.name, row.remaining);
  }
  for (const name of catalog.special_cards) if (!names.has(name)) names.set(name, null);
  return Array.from(names, ([name, n]) => [name, name + (n === null ? ' · 特殊' : ' · 余 ' + n)]);
}
function phaseOptions() { return catalog.phases.map(p => [p, phaseName(p)]); }
function field(id, title, items, selected) {
  const label = node('label', title);
  const select = node('select');
  select.id = id;
  options(select, items, selected);
  label.append(select);
  $('eventFields').append(label);
  return select;
}
function renderEvents() {
  const oldOut = $('eventOut')?.value, oldIn = $('eventIn')?.value;
  const oldValue = $('eventValue')?.value;
  const s = result.state_summary, cards = cardOptions();
  const kind = tab === 'other' ? operation : tab;
  document.querySelectorAll('[data-tab]').forEach(b => b.setAttribute('aria-pressed', b.dataset.tab === tab));
  $('eventFields').replaceChildren();
  ++previewVersion;
  if (tab === 'other') {
    field('op','操作',['seal','sever_phase','switch_side_job'].map(k => [k,actions[k]]),operation)
      .onchange = e => { operation = e.target.value; renderEvents(); };
  }
  if (kind === 'exchange') {
    const out = field('eventOut','换出牌',cards,oldOut ?? state.out_card);
    field('eventIn','换入牌',[['','未观察到换入牌'], ...cards],oldIn);
    out.onchange = () => { showTicket(); previewIncoming(); };
    previewIncoming(oldIn);
  } else if (kind === 'draw' || kind === 'seal') {
    field('eventValue',kind === 'draw' ? '抽到的牌' : '封印牌名',cards,oldValue);
  } else if (kind === 'switch_side_job') {
    field('eventValue','新副职',catalog.side_jobs.filter(v => v.id !== s.side_job).map(v => [v.id,v.label]),oldValue);
  } else {
    field('eventValue',kind === 'breakthrough' ? '突破至' : '斩断境界',
      phaseOptions().filter(([p]) => kind !== 'breakthrough' || p > s.phase),oldValue);
  }
  $('addEvent').textContent = actions[kind];
  $('addEvent').disabled = kind === 'breakthrough' && s.phase === 5 || kind === 'exchange' && !state.exchange_chances;
  showTicket();
}
function showTicket() {
  const tickets = catalog.special_cards.slice(-3);
  $('ticketLabel').hidden = ![state.out_card, $('eventOut')?.value, ...state.hand_cards].some(n => tickets.includes(n));
}
async function previewIncoming(selected) {
  const version = ++previewVersion, out = $('eventOut').value;
  try {
    const preview = out === state.out_card ? result : await request({...state, out_card:out, hand_cards:[], target_cards:[]});
    if (version !== previewVersion) return;
    const available = preview.card_probs.filter(row => row.order_prob > 0 || row.uniform_prob > 0);
    options($('eventIn'), [['','未观察到换入牌'], ...available.map(r => [r.name,
      r.name + (r.deck === 'generated' ? ' · 生成' : ' · 余 ' + r.remaining)])], selected);
  } catch (err) { if (version === previewVersion) toast(err.message); }
}
function eventText(e) {
  switch (e.type) {
    case 'new_round': return '进入下一轮';
    case 'exchange': return e.out_card + ' → ' + (e.in_card || '未观察');
    case 'draw': return '抽到 ' + e.card;
    case 'seal': return '封印 ' + e.card;
    case 'sever_phase': return '斩断 ' + phaseName(e.phase);
    case 'breakthrough': return '突破至' + phaseName(e.to_phase);
    case 'switch_side_job': return '转为' + groupName(catalog.side_jobs,e.new_side_job);
  }
}
function addEvent(e) {
  const next = {...state, events:[...state.events, e]};
  if (e.type === 'exchange') next.current_first_exchange = false;
  if (e.type === 'new_round') next.current_first_exchange = true;
  if (e.type === 'breakthrough') delete next.ticket_phase;
  apply(next, e.type === 'exchange');
}
function deleteEvent(index) {
  const events = state.events.filter((_, i) => i !== index);
  const latest = events.findLast(e => ['exchange','new_round'].includes(e.type));
  const first = ['exchange','new_round'].includes(state.events[index].type)
    ? latest?.type !== 'exchange' : state.current_first_exchange;
  const deleted = state.events[index];
  const next = {...state, events, current_first_exchange:first};
  if (deleted.type === 'exchange' && !state.events.slice(index + 1).some(e => e.type === 'exchange'))
    next.exchange_chances = deleted.exchange_chances ?? 1;
  apply(next);
}
function renderHistory() {
  $('count').textContent = state.events.length;
  $('undo').disabled = !state.events.length;
  $('reset').disabled = !state.events.length;
  $('history').replaceChildren();
  state.events.forEach((e,i) => {
    const li = node('li'), del = button('删除', () => deleteEvent(i));
    del.setAttribute('aria-label','删除第 ' + (i + 1) + ' 条流水');
    li.append(node('span',String(i+1).padStart(2,'0')),document.createTextNode(eventText(e)),del);
    $('history').prepend(li);
  });
  if (!state.events.length) $('history').append(node('li','尚无流水记录','empty'));
}
function metric(title, value, line, detail) {
  const item = node('div',undefined,'metric');
  item.append(node('b',title),node('strong',value),node('span',line),node('small',detail));
  return item;
}
function renderChart() {
  const s = result.state_summary;
  const deckMetric = (name,d) => {
    const m = metric(name,pct(d.selection_prob),'选堆率','累计 ' + d.cumulative_added + ' / 余 ' + d.remaining);
    m.title = '普通选堆率 ' + pct(d.ordinary_prob) + ' · 优先选堆率 ' + pct(d.priority_prob);
    return m;
  };
  const phase = result.phase_probs[s.phase-1];
  $('metrics').replaceChildren(deckMetric('门派堆',s.sect_deck),deckMetric('副职堆',s.side_deck),
    metric('当前境界出率',pct(phase.order_prob),'牌序模型','均匀 ' + pct(phase.uniform_prob)));
  $('chart').replaceChildren(...result.phase_probs.map(r => {
    const row = node('div',undefined,'chart-row'), tracks = node('div',undefined,'tracks'), values = node('output');
    for (const prob of [r.order_prob,r.uniform_prob]) {
      const bar = node('i');
      bar.style.width = 100 * prob + '%';
      tracks.append(bar);
      values.append(node('span',pct(prob)));
    }
    row.append(node('span',phaseName(r.phase)),tracks,values);
    return row;
  }));
}
function renderPool() {
  const filter = $('search').value.trim();
  const rows = result.card_probs.filter(r => r.name.includes(filter) &&
    (!$('deckFilter').value || r.deck === $('deckFilter').value) &&
    (!$('phaseFilter').value || r.phase === Number($('phaseFilter').value)));
  $('poolCount').textContent = rows.length;
  $('pool').replaceChildren(...rows.map(r => {
    const tr = node('tr'), name = node('td');
    if (state.out_card === r.name) tr.className = 'selected';
    name.append(button(r.name,() => change('out_card', r.name),'card-link'));
    const delta = Number((r.delta * 100).toFixed(3));
    tr.append(name,node('td',phaseName(r.phase)),node('td',decks[r.deck]),node('td',r.remaining),
      node('td',r.front_removed),node('td',pct(r.order_prob),'numeric jade'),node('td',pct(r.uniform_prob),'numeric'),
      node('td',(delta > 0 ? '+' : '') + delta.toFixed(3),'numeric ' + (delta > 0 ? 'up' : delta < 0 ? 'down' : '')));
    return tr;
  }));
  if (!rows.length) {
    const cell = node('td','没有符合筛选条件的牌','empty');
    cell.colSpan = 8;
    const tr = node('tr');
    tr.append(cell);
    $('pool').append(tr);
  }
}
function renderAdvice(cards) {
  for (const [key, prefix] of [['hand_cards','hand'],['target_cards','target']]) {
    const choices = new Map(cards);
    for (const row of result.card_probs) if (row.order_prob && !choices.has(row.name)) choices.set(row.name,row.name);
    options($(prefix+'Pick'),[['','＋ 添加牌'],...Array.from(choices).filter(([n]) => !state[key].includes(n))]);
    $(prefix+'Chips').replaceChildren(...state[key].map(n => {
      const b = button(n + ' ×',() => change(key,state[key].filter(v => v !== n)));
      b.setAttribute('aria-label','移除' + n);
      return b;
    }));
  }
  $('advice').replaceChildren(...result.hand_advice.map(r => {
    const tr = node('tr');
    tr.append(node('td',r.out_card),node('td',pct(r.target_probability),'numeric'),node('td',pct(r.current_phase_probability),'numeric'));
    return tr;
  }));
  $('adviceHint').textContent = result.hand_advice.length ? '' : state.exchange_chances
    ? '选入手牌和目标牌，即可比较各张手牌的换出收益。' : '剩余换牌次数为 0。';
}
function render() {
  const s = result.state_summary, cards = cardOptions();
  $('status').textContent = '第 ' + s.round + ' 轮 · ' + phaseName(s.phase);
  $('match').textContent = [groupName(catalog.sects,s.sect),groupName(catalog.side_jobs,s.side_job),phaseName(s.phase)].join('  /  ');
  for (const [id,value] of Object.entries({sect:state.sect,job:state.side_job || '',init:state.init_phase,
    chances:state.exchange_chances,mode:state.priority_mode,ticket:state.ticket_phase ?? s.phase})) $(id).value = value;
  $('lin').checked = state.lin_xiaoyue;
  $('first').checked = state.current_first_exchange;
  const extra = state.out_card && !cards.some(([n]) => n === state.out_card) ? [[state.out_card,state.out_card]] : [];
  options($('candidate'),[['','未指定换出牌'],...cards,...extra],state.out_card || '');
  renderEvents();
  renderHistory();
  renderChart();
  renderPool();
  renderAdvice(cards);
}
function wire() {
  for (const [id,key,parse] of [
    ['sect','sect',String],['job','side_job',v => v || null],['init','init_phase',Number],
    ['mode','priority_mode',String],['candidate','out_card',v => v || null],['ticket','ticket_phase',Number]
  ]) $(id).onchange = e => change(key,parse(e.target.value));
  $('chances').onchange = e => {
    if (e.target.value === '' || !e.target.checkValidity()) { toast('请输入非负整数'); render(); return; }
    change('exchange_chances',Number(e.target.value));
  };
  $('lin').onchange = e => change('lin_xiaoyue',e.target.checked);
  $('first').onchange = e => change('current_first_exchange',e.target.checked);
  for (const [id,key] of [['handPick','hand_cards'],['targetPick','target_cards']])
    $(id).onchange = e => { if (e.target.value) change(key,[...state[key],e.target.value]); };
  document.querySelectorAll('[data-tab]').forEach(b => b.onclick = () => { tab = b.dataset.tab; renderEvents(); });
  $('round').onclick = () => addEvent({type:'new_round'});
  $('undo').onclick = () => deleteEvent(state.events.length-1);
  $('reset').onclick = () => apply({...state,events:[],current_first_exchange:true});
  $('example').onclick = () => {
    const target = catalog.sects.find(v => v.id === 'cloud-spirit').cards.find(c => c.phase === 5 && c.in_initial_deck).name;
    apply({...fresh(),side_job:'musician',init_phase:5,current_first_exchange:false,out_card:'练笔',
      events:[{type:'exchange',out_card:target,in_card:null}],hand_cards:[target,'轻剑','练笔'],target_cards:[target]});
    $('search').value = target; $('deckFilter').value = ''; $('phaseFilter').value = '';
  };
  $('addEvent').onclick = () => {
    const type = tab === 'other' ? operation : tab, value = $('eventValue')?.value;
    const e = {type};
    if (type === 'exchange') Object.assign(e, {out_card:$('eventOut').value,in_card:$('eventIn').value || null,
      exchange_chances:state.exchange_chances,current_first_exchange:state.current_first_exchange,
      priority_mode:state.priority_mode,ticket_phase:state.ticket_phase ?? result.state_summary.phase});
    if (type === 'breakthrough') e.to_phase = Number(value);
    if (type === 'draw' || type === 'seal') e.card = value;
    if (type === 'sever_phase') e.phase = Number(value);
    if (type === 'switch_side_job') e.new_side_job = value;
    addEvent(e);
  };
  $('search').oninput = renderPool;
  $('deckFilter').onchange = $('phaseFilter').onchange = renderPool;
}
async function start() {
  try {
    const response = await fetch('/api/catalog');
    if (!response.ok) throw new Error('牌库读取失败，请刷新重试');
    catalog = await response.json();
    options($('sect'),catalog.sects.map(v => [v.id,v.label]));
    options($('job'),[['','无副职'],...catalog.side_jobs.map(v => [v.id,v.label])]);
    options($('init'),phaseOptions()); options($('ticket'),phaseOptions());
    options($('phaseFilter'),[['','全部境界'],...phaseOptions(),[6,'返虚期']]);
    wire();
    let saved;
    try { saved = JSON.parse(localStorage.getItem(storageKey)); } catch {}
    await apply(saved ? {...fresh(),...saved} : fresh());
    if (!result && saved) await apply(fresh());
  } catch (err) { $('status').textContent = '读取失败'; toast(err.message); }
}
start();

