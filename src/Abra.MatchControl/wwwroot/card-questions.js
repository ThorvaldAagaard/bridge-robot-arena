// What is a robot told about a card it does not know? Asked before a match is queued, and answered once: the answer is kept on
// this ABRA (POST /api/card-matches) and can be changed on the page Card matches. Used by the match page and by Card matches.
const cardEsc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));

// The choices for one robot: the names it says it reads, or "-" = nothing. A robot that lists none gets a field to write in.
function toldField(options, value, label) {
  if (!options) return `<input class="told" maxlength="60" value="${cardEsc(value === '' ? '-' : value ?? '')}" placeholder="a name it knows, or -" aria-label="${cardEsc(label)}">`;
  const same = (a, b) => a != null && b != null && a.toLowerCase() === b.toLowerCase();
  const listed = options.some(o => same(o, value));
  return `<select class="told" aria-label="${cardEsc(label)}"><option value=""${listed || value === '' ? '' : ' selected'} disabled>Choose…</option>`
    + `<option value="-"${value === '' ? ' selected' : ''}>Nothing</option>`
    + [...options].sort((a, b) => a.localeCompare(b, 'en', { sensitivity: 'base' })).map(o => `<option${same(o, value) ? ' selected' : ''}>${cardEsc(o)}</option>`).join('') + '</select>';
}
async function saveTold(reader, card, told) {
  const r = await fetch('/api/card-matches', { method: 'POST', body: new URLSearchParams({ reader, card, told }) });
  if (r.ok) return;
  let msg = await r.text();
  try { const j = JSON.parse(msg); msg = typeof j === 'string' ? j : j.detail || j.title || msg; } catch { }
  throw new Error(msg || r.statusText);
}

// Shows the questions among these readings in a dialog and saves the answers. True = go on, false = cancelled.
// answered: what somebody has answered already ({ 'reader\ncard': name or '-' }), shown as chosen.
function askCards(readings, answered = {}) {
  const open = readings.filter(r => r.asks);
  if (!open.length) return Promise.resolve(true);
  const dlg = document.createElement('dialog');
  dlg.className = 'ask-cards';
  dlg.setAttribute('aria-labelledby', 'askCardsTitle');
  const row = (r, i) => {
    const before = answered[`${r.reader}\n${r.card}`];
    return `<div class="q-row" data-i="${i}"><div><b>${cardEsc(r.reader)}</b> meets <b>${cardEsc(r.card)}</b><div class="note">played by ${cardEsc(r.opponent)}; it ${cardEsc(r.how)}${before ? '. Chosen in the request' : ''}</div></div>`
      + toldField(r.options, before === '-' ? '' : before ?? r.suggest, `What ${r.reader} is told about ${r.card}`) + '</div>';
  };
  dlg.innerHTML = `<form><h2 id="askCardsTitle">Which card should they be told?</h2>
    <p class="note">${open.length === 1 ? 'This robot does' : 'These robots do'} not know the card the opponents play. Choose the nearest one on the robot's own list, or Nothing. The answer is kept for the next match; you can change it on the page Card matches.</p>
    <div class="q-rows">${open.map(row).join('')}</div><div class="msg bad" role="alert"></div>
    <div class="buttons">${open.length > 1 ? '<button type="button" class="rest">Nothing for the rest</button>' : ''}<button type="button" class="cancel">Cancel</button><button class="resume go">Save and go on</button></div></form>`;
  document.body.append(dlg);
  return new Promise(done => {
    let result = false;
    const fields = () => [...dlg.querySelectorAll('.told')];
    dlg.querySelector('.cancel').onclick = () => dlg.close();
    const rest = dlg.querySelector('.rest');
    if (rest) rest.onclick = () => fields().filter(f => !f.value).forEach(f => f.value = '-');
    dlg.addEventListener('close', () => { dlg.remove(); done(result); });
    dlg.querySelector('form').onsubmit = async ev => {
      ev.preventDefault();
      const msg = dlg.querySelector('.msg'), go = dlg.querySelector('.go');
      const empty = fields().find(f => !f.value.trim());
      if (empty) { msg.textContent = 'Choose a card or Nothing for every robot.'; empty.focus(); return; }
      go.disabled = true; msg.textContent = '';
      try {
        for (const [i, f] of fields().entries()) await saveTold(open[i].reader, open[i].card, f.value.trim());
        result = true;
        dlg.close();
      } catch (e) { msg.textContent = e.message; go.disabled = false; }
    };
    dlg.showModal();
  });
}
