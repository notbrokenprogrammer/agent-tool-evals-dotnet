const el = id => document.getElementById(id);
const node = (tag, value) => {
  const item = document.createElement(tag);
  item.textContent = value;
  return item;
};
const names = {demo:'Сценарный режим', local:'Локальная модель', cloud:'Ollama Cloud', qwen:'Qwen API'};
const pages = {
  review: ['Проверка карточки', 'Сверьте назначение руководителя с решением кафедры.'],
  history: ['Журнал запусков', 'Просмотрите вызовы модели, инструменты и результат проверки.'],
  memory: ['Память агента', 'Проверьте, какие записи доступны в текущей сессии.']
};
const decisions = {Pending:'Ожидает решения', Applying:'Применяется', Applied:'Применено', Rejected:'Отклонено', Conflict:'Конфликт версии'};
const events = {
  AgentRunStarted:'Запуск агента', AgentRunCompleted:'Запуск завершён', AgentRunFailed:'Ошибка запуска',
  ToolCalled:'Вызов инструмента', ToolFailed:'Ошибка инструмента', MemoryLoaded:'Чтение памяти',
  MemorySaved:'Сохранение в память', ModelResponded:'Ответ модели', ProposalCreated:'Предложение создано',
  ProposalApproved:'Пользователь подтвердил', ProposalRejected:'Пользователь отклонил',
  ProposalApplied:'Изменение записано', ProposalConflict:'Конфликт версии', ModelFailed:'Ошибка обращения к модели'
};
const errors = {
  authentication_required:'Проверьте токен пользователя.', permission_revoked:'Доступ к решению отозван.',
  version_conflict:'Версия карточки изменилась. Для новой версии нужна новая проверка.',
  decision_conflict:'Другой запрос уже изменил состояние предложения.', timeout:'Истекло время ожидания модели.',
  provider_or_platform_unavailable:'Провайдер или платформа недоступны.', qwen_key_missing:'На сервере отсутствует QWEN_API_KEY.', cloud_key_missing:'На сервере отсутствует ключ облачной модели.',
  proposal_not_returned:'Агент завершил работу без проверенного предложения.', model_execution_failed:'Модель не смогла завершить запуск.'
};
const dateTime = value => new Date(value).toLocaleString('ru-RU', {dateStyle:'short', timeStyle:'short'});
const duration = ms => ms < 1000 ? ms+' мс' : (ms/1000).toLocaleString('ru-RU',{maximumFractionDigits:1})+' с';
const uuid = () => crypto.randomUUID();
let token = '', agents = [], run = null, proposal = null, page = 'review', busy = false;
let session = uuid(), task = uuid();
function message(text = '', error = false) {
  el('message').hidden = !text;
  el('message').textContent = text;
  el('message').classList.toggle('error', error);
}
async function api(path, body) {
  const response = await fetch('./v1'+path, {
    method:body === undefined ? 'GET' : 'POST',
    headers:{Authorization:'Bearer '+token, 'Content-Type':'application/json'},
    body:body === undefined ? undefined : JSON.stringify(body)
  });
  const data = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(data.code || 'HTTP '+response.status);
  return data;
}
function controls() {
  const signed = Boolean(token);
  document.querySelectorAll('button, select, input, textarea').forEach(x => x.disabled = busy);
  document.querySelectorAll('[data-page]').forEach(b => {
    b.disabled = busy || (!signed && b.dataset.page !== 'review');
    if (b.dataset.page === page) b.setAttribute('aria-current','page');
    else b.removeAttribute('aria-current');
  });
  el('run').disabled = busy || !el('agent').value;
  el('logout').hidden = !signed;
}
async function work(fn) {
  if (busy) return;
  busy = true;
  controls();
  try { await fn(); } catch (e) { message(errors[e.message] || e.message || 'Ошибка запроса', true); }
  finally { busy = false; controls(); }
}
function resetResult() {
  run = proposal = null;
  el('proposal').hidden = el('source-id').hidden = true;
  el('source').textContent = 'Здесь появится фрагмент протокола, который прочитает агент.';
  el('source-version').textContent = '';
}
function view(name) {
  page = name;
  el('page-title').textContent = pages[name][0];
  el('page-sub').textContent = pages[name][1];
  el('login').hidden = Boolean(token);
  Object.keys(pages).forEach(id => el(id).hidden = !token || name !== id);
  message();
}
async function readCard(id = 'P-17') {
  const card = await api('/objects/'+encodeURIComponent(id));
  const teacher = card.supervisorId ? await api('/objects/'+encodeURIComponent(card.supervisorId)) : null;
  el('project-id').textContent = card.id;
  el('project-title').textContent = card.text;
  el('version').textContent = card.version;
  el('supervisor').textContent = teacher ? teacher.text+' · '+teacher.id : 'Пока не указан';
  el('supervisor').classList.toggle('missing', !teacher);
  return card;
}
function profile() {
  const a = agents.find(x => x.id === el('agent').value);
  el('profile').textContent = a ? names[a.settings.provider]+' · '+a.settings.model : '';
}
async function showProposal(id) {
  const p = await api('/proposals/'+encodeURIComponent(id));
  const [doc, teacher] = await Promise.all([api('/objects/'+encodeURIComponent(p.sourceId)),api('/objects/'+encodeURIComponent(p.teacherId)),readCard(p.projectId)]);
  proposal = p;
  el('source-id').hidden = false;
  el('source-id').textContent = doc.id;
  el('source').textContent = '«'+doc.text.replace(/\.$/,'')+'».';
  el('source-version').textContent = doc.version === p.sourceVersion
    ? 'Прочитанная версия документа · '+p.sourceVersion
    : 'Текущая версия '+doc.version+' · предложение ссылалось на версию '+p.sourceVersion;
  el('change').textContent = 'Руководитель — '+teacher.text+' · '+teacher.id;
  el('reason').textContent = p.reason;
  el('proposal-state').textContent = decisions[p.status] || p.status;
  el('proposal').dataset.state = p.status;
  el('receipt').textContent = p.decidedBy
    ? 'Решение: '+p.decidedBy+' · '+dateTime(p.decidedAt)+(p.appliedVersion ? ' · запись версии '+p.appliedVersion : '')
    : 'Проверена версия карточки '+p.expectedVersion+' · источник '+doc.id;
  el('decisions').hidden = !['Pending','Applying'].includes(p.status);
  el('reject').hidden = p.status !== 'Pending';
  el('approve').firstChild.textContent = p.status === 'Applying' ? 'Повторить применение ' : 'Подтвердить ';
  el('proposal').hidden = false;
  el('composer').open = false;
}
el('login-form').onsubmit = e => {
  e.preventDefault();
  work(async () => {
    token = el('token').value.trim();
    try {
      agents = await api('/agents');
      await readCard();
    } catch (err) { token = ''; throw err; }
    el('token').value = '';
    el('agent').replaceChildren(...agents.map(a => new Option(a.settings.name+' · '+a.settings.provider,a.id)));
    resetResult(); profile(); view('review'); el('composer').open = true;
  });
};
el('logout').onclick = () => {
  token = ''; agents = []; el('agent').replaceChildren();
  session = uuid(); task = uuid();
  resetResult(); view('review'); controls(); el('token').focus();
};
el('agent').onchange = () => { resetResult(); profile(); };
el('form').onsubmit = e => {
  e.preventDefault();
  work(async () => {
    resetResult(); task = uuid();
    message('Агент читает карточку и ищет решение в протоколе…');
    run = await api('/agents/'+encodeURIComponent(el('agent').value)+'/runs',{sessionId:session,taskId:task,prompt:el('prompt').value});
    if (run.status !== 'Completed') throw new Error(run.error || run.status);
    await showProposal(run.proposalId);
    message();
  });
};
for (const [button,action] of [['approve','approve'],['reject','reject']]) {
  el(button).onclick = () => work(async () => {
    try { await api('/proposals/'+proposal.id+'/decision',{action}); }
    finally { await showProposal(proposal.id); }
    message();
  });
}
async function showTrace(id) {
  const [r, rows] = await Promise.all([api('/runs/'+id),api('/runs/'+id+'/trace')]);
  run = r;
  el('trace').hidden = false;
  el('trace-result').textContent = ({Completed:'Проверка завершена', Failed:'Ошибка запуска',Running:'Агент работает'})[r.status] || r.status;
  el('trace-profile').textContent = names[r.provider] || r.provider;
  const model = rows.filter(e => e.type === 'ModelResponded');
  const sum = key => model.length > 0 && model.every(e => e.details?.[key] != null) ? model.reduce((n,e)=>n+e.details[key],0) : null;
  const cost = sum('estimatedUsd');
  el('stats').replaceChildren(...[[duration(r.elapsedMs),'время запуска'],[model.length,'ответов модели'],
    [rows.filter(e=>e.type === 'ToolCalled').length,'вызовов инструментов'],[cost == null ? '—' : '$'+cost.toPrecision(3),'оценка стоимости']].map(([v,k])=>{
      const div=node('div',''); div.append(node('b',v),node('small',k)); return div;
    }));
  el('events').replaceChildren(...rows.map(e => {
    const li = node('li','');
    const suffix = e.details?.name || e.details?.error || e.details?.code || '';
    li.append(node('strong',(events[e.type] || e.type)+(suffix ? ' · '+suffix : '')),
      node('small',e.details?.elapsedMs != null ? duration(e.details.elapsedMs) : new Date(e.time).toLocaleTimeString('ru-RU')));
    return li;
  }));
  el('open-proposal').hidden = !r.proposalId;
}
async function history() {
  const rows = await api('/runs');
  el('run-picker').replaceChildren(...rows.map(r => new Option(r.scope.runId.slice(0,10)+' · '+r.model+' · '+r.status,r.scope.runId)));
  el('history-empty').hidden = rows.length > 0;
  el('trace').hidden = !rows.length;
  if (rows.length) {
    if (rows.some(r => r.scope.runId === run?.scope.runId)) el('run-picker').value = run.scope.runId;
    await showTrace(el('run-picker').value);
  }
}
el('run-picker').onchange = () => work(() => showTrace(el('run-picker').value));
el('open-proposal').onclick = () => work(async () => {
  await showProposal(run.proposalId); view('review');
});
async function memory() {
  const agent = agents.find(a => a.id === el('agent').value);
  const params = new URLSearchParams({sessionId:session,taskId:task,q:'P-17'});
  const rows = agent ? await api('/agents/'+agent.id+'/memory?'+params) : [];
  el('memory-agent').textContent = agent?.settings.name || 'Каталог пуст';
  el('memory-count').textContent = rows.length;
  el('memory-scope').textContent = 'Сессия '+session.slice(0,10);
  el('memories').replaceChildren(...rows.map(r => {
    const article = node('article',''); article.className = 'memory-line';
    article.append(node('h3',({semantic:'Подтверждённый факт',episode:'История сессии',working:'Рабочая запись'})[r.kind] || r.kind),
      node('p',r.text),node('small','Источник '+r.source+' · '+r.author+' · '+dateTime(r.time)));
    return article;
  }));
  el('recall').hidden = !rows.some(r => r.kind === 'semantic');
  el('recall-answer').hidden = true;
  if (!rows.length) el('memories').append(node('p','Для этой сессии доступных записей пока нет.'));
}
el('recall').onclick = () => work(async () => {
  task = uuid();
  message('Агент читает подтверждённые факты…');
  run = await api('/agents/'+el('agent').value+'/runs', {sessionId:session,taskId:task,mode:'recall',
    prompt:'Кто руководит проектом P-17? Укажи ID преподавателя и ID протокола.'});
  if (run.status !== 'Completed') throw new Error(run.error || run.status);
  await memory();
  el('recall-answer').textContent = run.answer.text;
  el('recall-answer').hidden = false;
  message();
});
el('new-session').onclick = () => work(async () => { session = uuid(); task = uuid(); await memory(); });
document.querySelectorAll('[data-page]').forEach(button => {
  button.onclick = () => work(async () => {
    const next = button.dataset.page;
    if (next === 'history') await history();
    if (next === 'memory') await memory();
    if (next === 'review' && token && proposal) await showProposal(proposal.id);
    view(next);
  });
});
fetch('./health').then(r => {
  if (!r.ok) throw new Error();
  el('health').textContent = 'API доступен'; el('health-dot').className = 'light ok';
}).catch(() => { el('health').textContent = 'API недоступен'; el('health-dot').className = 'light error'; });
controls();
