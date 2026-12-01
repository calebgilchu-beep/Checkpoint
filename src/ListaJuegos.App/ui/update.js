/* Checkpoint — actualizador integrado. Consulta la última publicación en GitHub (solo la consulta: no se envía nada tuyo),
   descarga el archivo de este sistema, comprueba su SHA-256 y reinicia con la versión nueva.
   Se carga antes de app.js; usa sus funciones (S, h, $, Host, tr…) solo al llamar, nunca al cargar. */
'use strict';

const UPD = { info: null, busy: false };

const fmtMB = n => (n / 1048576).toFixed(n >= 10485760 ? 0 : 1).replace('.', ',') + ' MB';

/** Busca una versión nueva. manual = lo ha pedido la persona (siempre contesta); si no, es la búsqueda silenciosa del arranque. */
async function checkUpdate(manual = false) {
  let r;
  try { r = await Host.call('update.check', { manual }); }
  catch (err) { if (manual) throw err; return null; }
  UPD.info = r?.available ? r : null;
  return r;
}

/** Aviso al abrir la app: solo si hay una versión nueva y no hay un diálogo abierto. */
async function autoCheckUpdate() {
  if (!S.settings.updateCheck) return;
  const r = await checkUpdate(false);
  if (!r?.available) return;
  toast(tr('Hay una versión nueva de Checkpoint: {}.').replace('{}', r.version), { label: tr('Ver'), fn: () => openUpdate() });
}

/** Diálogo de actualización. Sin info previa, la busca. */
async function openUpdate() {
  const dlg = $('#dlgUpdate');
  dlg.replaceChildren(h('form', { method: 'dialog' },
    h('div', { class: 'dlg__head' }, h('h2', { id: 'updTitle' }, 'Actualizaciones')),
    h('div', { class: 'dlg__body' }, h('p', { class: 'lead', id: 'updLead', role: 'status' }, 'Buscando actualizaciones…')),
    h('div', { class: 'dlg__foot' }, h('button', { class: 'btn btn--secondary', type: 'button', onclick: () => dlg.close() }, 'Cerrar'))));
  if (!dlg.open) dlg.showModal();
  let r = UPD.info;
  if (!r) {
    try { r = await checkUpdate(true); }
    catch (err) { return paintUpdateError(dlg, err.message); }
  }
  paintUpdate(dlg, r);
}

function paintUpdateError(dlg, msg) {
  dlg.replaceChildren(h('form', { method: 'dialog' },
    h('div', { class: 'dlg__head' }, h('h2', { id: 'updTitle' }, 'Actualizaciones')),
    h('div', { class: 'dlg__body' }, h('p', { class: 'lead', id: 'updLead', role: 'alert' }, tr(msg)),
      h('a', { href: '#', class: 'link', onclick: ev => { ev.preventDefault(); Host.call('open.url', { url: 'https://github.com/calebgilchu-beep/Checkpoint/releases' }); } }, 'github.com/calebgilchu-beep/Checkpoint/releases')),
    h('div', { class: 'dlg__foot' },
      h('button', { class: 'btn btn--secondary', type: 'button', onclick: () => dlg.close() }, 'Cerrar'),
      h('button', { class: 'btn btn--primary', type: 'button', onclick: () => { UPD.info = null; openUpdate(); } }, 'Reintentar'))));
  dlg.querySelector('.btn--primary')?.focus();
}

function paintUpdate(dlg, r) {
  if (!r?.available) {
    dlg.replaceChildren(h('form', { method: 'dialog' },
      h('div', { class: 'dlg__head' }, h('h2', { id: 'updTitle' }, 'Actualizaciones')),
      h('div', { class: 'dlg__body' }, h('p', { class: 'lead', id: 'updLead', role: 'status' }, icon('circle-check', 'i i--sm'), ' ' + tr('Tienes la última versión ({}).').replace('{}', 'v' + (r?.current || $('#statusVer').textContent.replace(/^v/, ''))))),
      h('div', { class: 'dlg__foot' }, h('button', { class: 'btn btn--primary', type: 'button', id: 'updClose', onclick: () => dlg.close() }, 'Cerrar'))));
    $('#updClose').focus();
    return;
  }
  const how = { replace: 'Se descarga, se comprueba (SHA-256) y Checkpoint se reinicia con la versión nueva.', installer: 'Esta copia está instalada para todos los usuarios: se descargará el instalador y te pedirá permiso de administrador.', manual: 'Esta copia no se puede actualizar sola: se abrirá la página de la versión para descargarla.' }[r.mode];
  const bar = h('progress', { id: 'updBar', max: '100', value: '0', hidden: true, 'aria-label': 'Progreso de la descarga' });
  const state = h('p', { class: 'muted', id: 'updState', role: 'status', 'aria-live': 'polite' });
  const go = h('button', { class: 'btn btn--primary', type: 'button', id: 'updGo' }, icon('download'), r.mode === 'manual' ? 'Abrir la descarga' : r.mode === 'installer' ? 'Descargar e instalar' : 'Actualizar y reiniciar');
  const skip = h('button', { class: 'btn btn--ghost', type: 'button', onclick: async () => { await Host.call('update.skip', { version: r.version }); UPD.info = null; dlg.close(); toast('No se avisará de la versión {}.'.replace('{}', r.version)); } }, 'Omitir esta versión');
  const later = h('button', { class: 'btn btn--secondary', type: 'button', id: 'updLater', onclick: () => dlg.close() }, 'Más tarde');
  const notes = (r.notes || '').trim();
  dlg.replaceChildren(h('form', { method: 'dialog' },
    h('div', { class: 'dlg__head' }, h('h2', { id: 'updTitle' }, 'Hay una versión nueva')),
    h('div', { class: 'dlg__body' },
      h('p', { class: 'lead', id: 'updLead' }, tr('Checkpoint {} está disponible (tienes la {}).').replace('{}', 'v' + r.version).replace('{}', 'v' + r.current)),
      h('p', { class: 'hint' }, how, r.size ? ` (${fmtMB(r.size)})` : ''),
      notes ? h('details', { class: 'adv' }, h('summary', null, 'Novedades'), h('pre', { class: 'upd__notes', text: notes })) : null,
      bar, state),
    h('div', { class: 'dlg__foot' }, skip, h('span', { class: 'grow' }), later, go)));
  go.onclick = async () => {
    if (UPD.busy) return;
    if (r.mode !== 'manual' && !(await confirmDiscard())) return;
    UPD.busy = true; go.disabled = true; skip.disabled = true; later.disabled = true;
    bar.hidden = false;
    if (r.mode === 'manual') state.textContent = '';
    else state.textContent = tr('Descargando…');
    try {
      await Host.call('update.apply', { path: S.path || null });
      state.textContent = r.mode === 'manual' ? '' : tr('Reiniciando…');
      if (r.mode === 'manual') { bar.hidden = true; go.disabled = false; skip.disabled = false; later.disabled = false; UPD.busy = false; }
    } catch (err) {
      state.textContent = tr(err.message); state.setAttribute('role', 'alert');
      bar.hidden = true; go.disabled = false; skip.disabled = false; later.disabled = false; UPD.busy = false;
    }
  };
  go.focus();
}

function initUpdate() { Host.on('updateProgress', d => {
  const bar = $('#updBar'), st = $('#updState');
  if (!bar || !d.total) return;
  const pct = Math.min(100, Math.round(d.done * 100 / d.total));
  bar.value = pct;
  if (st) st.textContent = `${tr('Descargando…')} ${fmtMB(d.done)} / ${fmtMB(d.total)} (${pct} %)`;
}); }

/** Bloque de Ajustes › Actualizaciones. */
function updateSettings(st, setS, sw) {
  const cur = $('#statusVer').textContent;
  return [
    h('h3', { class: 'sub' }, 'Actualizaciones'),
    h('div', { class: 'setting' }, h('div', null, h('span', { style: 'font-weight:500' }, 'Versión instalada'), h('small', null, 'Busca la última versión publicada en GitHub. Solo se consulta: no se envía nada tuyo.')),
      h('span', { class: 'mono muted' }, cur), h('button', { class: 'btn btn--secondary btn--sm', id: 'btnCheckUpd', onclick: () => { $('#dlgSettings').close(); UPD.info = null; openUpdate(); } }, icon('refresh-cw', 'i i--sm'), 'Buscar actualizaciones')),
    h('div', { class: 'setting' }, h('div', null, h('label', { for: 'sUpdCheck', style: 'font-weight:500' }, 'Buscar al abrir Checkpoint'), h('small', { id: 'sUpdCheckD' }, 'Como mucho una vez cada 6 horas; si hay una versión nueva te lo dice, sin instalar nada por su cuenta.')),
      sw('sUpdCheck', st.updateCheck !== false, v => setS({ updateCheck: v })))
  ];
}
